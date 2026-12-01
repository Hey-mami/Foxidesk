// foxidesk-sign: güncelleme manifest'i imzalama aracı (Faz 8, S3-3).
//
// Bu araç YALNIZCA çevrimdışı imza makinesinde çalıştırılır (PLAN.md §5 kural 8, docs/release.md).
// Anahtar CI'a, sunucuya veya repoya asla girmez. Araç anahtar malzemesini hiçbir zaman ekrana yazmaz;
// yalnızca açık anahtarı (SPKI) ve anahtar kimliğini (keyId) gösterir.
//
// Komutlar:
//
//	keygen -out <yol>                         yeni ECDSA P-256 anahtarı (PKCS#8 PEM, 0600)
//	sign   -key <yol> -manifest <dosya>       <dosya>.sig üretir
//	verify -pub <spki base64> -manifest <dosya> [-sig <dosya.sig>]
//	hash   <dosya>                            boyut + SHA-256 (manifest'e yazmak için)
//
// Yalnızca Go standart kütüphanesi kullanılır (ADR-006).
package main

import (
	"bytes"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/x509"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"encoding/pem"
	"errors"
	"flag"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"regexp"
	"runtime"
	"strings"
)

// İstemcideki sınırlarla aynı (app/FoxiDesk.Core/Update/UpdateChecker.cs).
const (
	maxManifestSize = 64 * 1024
	maxSigSize      = 4 * 1024
	maxKeyFileSize  = 16 * 1024
)

func main() {
	os.Exit(run(os.Args[1:], os.Stdout, os.Stderr))
}

const usage = `kullanım:
  foxidesk-sign keygen -out <anahtar.pem>
  foxidesk-sign sign   -key <anahtar.pem> -manifest <manifest.json> [-out <manifest.json.sig>]
  foxidesk-sign verify -pub <spki base64> -manifest <manifest.json> [-sig <manifest.json.sig>]
  foxidesk-sign hash   <dosya>
`

func run(args []string, stdout, stderr io.Writer) int {
	if len(args) == 0 {
		fmt.Fprint(stderr, usage)
		return 2
	}
	var err error
	switch args[0] {
	case "keygen":
		fs := flag.NewFlagSet("keygen", flag.ContinueOnError)
		fs.SetOutput(stderr)
		out := fs.String("out", "", "yeni özel anahtar dosyası (repo DIŞINDA)")
		if fs.Parse(args[1:]) != nil {
			return 2
		}
		if *out == "" || fs.NArg() != 0 {
			fmt.Fprint(stderr, usage)
			return 2
		}
		var spki, keyID string
		spki, keyID, err = keygen(*out)
		if err == nil {
			fmt.Fprintf(stdout, "Özel anahtar yazıldı: %s (izin 0600)\n", *out)
			fmt.Fprintf(stdout, "keyId: %s\n", keyID)
			fmt.Fprintf(stdout, "Açık anahtar (SPKI, base64): %s\n", spki)
		}
	case "sign":
		fs := flag.NewFlagSet("sign", flag.ContinueOnError)
		fs.SetOutput(stderr)
		key := fs.String("key", "", "özel anahtar dosyası")
		manifest := fs.String("manifest", "", "manifest.json")
		out := fs.String("out", "", "imza dosyası (varsayılan: <manifest>.sig)")
		if fs.Parse(args[1:]) != nil {
			return 2
		}
		if *key == "" || *manifest == "" || fs.NArg() != 0 {
			fmt.Fprint(stderr, usage)
			return 2
		}
		if *out == "" {
			*out = *manifest + ".sig"
		}
		var keyID string
		keyID, err = signManifest(*key, *manifest, *out)
		if err == nil {
			fmt.Fprintf(stdout, "İmza yazıldı: %s (keyId %s)\n", *out, keyID)
		}
	case "verify":
		fs := flag.NewFlagSet("verify", flag.ContinueOnError)
		fs.SetOutput(stderr)
		pub := fs.String("pub", "", "açık anahtar (SPKI, base64)")
		manifest := fs.String("manifest", "", "manifest.json")
		sig := fs.String("sig", "", "imza dosyası (varsayılan: <manifest>.sig)")
		if fs.Parse(args[1:]) != nil {
			return 2
		}
		if *pub == "" || *manifest == "" || fs.NArg() != 0 {
			fmt.Fprint(stderr, usage)
			return 2
		}
		if *sig == "" {
			*sig = *manifest + ".sig"
		}
		err = verifyFiles(*pub, *manifest, *sig)
		if err == nil {
			fmt.Fprintln(stdout, "İmza GEÇERLİ.")
		}
	case "hash":
		if len(args) != 2 {
			fmt.Fprint(stderr, usage)
			return 2
		}
		var size int64
		var sum string
		size, sum, err = hashFile(args[1])
		if err == nil {
			fmt.Fprintf(stdout, "\"name\": %q, \"size\": %d, \"sha256\": %q\n", filepath.Base(args[1]), size, sum)
		}
	default:
		fmt.Fprint(stderr, usage)
		return 2
	}
	if err != nil {
		fmt.Fprintf(stderr, "HATA: %v\n", err)
		return 1
	}
	return 0
}

// ───────────────────────────── keygen ─────────────────────────────

func keygen(out string) (spkiB64, keyID string, err error) {
	abs, err := filepath.Abs(out)
	if err != nil {
		return "", "", err
	}
	if dir, ok := insideGitTree(filepath.Dir(abs)); ok {
		return "", "", fmt.Errorf("anahtar bir git çalışma ağacının içine yazılamaz (%s); repo dışında bir yol seçin", dir)
	}
	if _, err := os.Lstat(abs); err == nil {
		return "", "", fmt.Errorf("%s zaten var; üzerine yazılmaz", out)
	}
	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		return "", "", err
	}
	der, err := x509.MarshalPKCS8PrivateKey(key)
	if err != nil {
		return "", "", err
	}
	spki, err := x509.MarshalPKIXPublicKey(&key.PublicKey)
	if err != nil {
		return "", "", err
	}
	if err := os.MkdirAll(filepath.Dir(abs), 0o700); err != nil {
		return "", "", err
	}
	// O_EXCL: arada biri dosyayı oluşturduysa (veya sembolik bağ koyduysa) başarısız ol.
	f, err := os.OpenFile(abs, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0o600)
	if err != nil {
		return "", "", err
	}
	werr := pem.Encode(f, &pem.Block{Type: "PRIVATE KEY", Bytes: der})
	if werr == nil {
		werr = f.Sync()
	}
	if cerr := f.Close(); werr == nil {
		werr = cerr
	}
	clear(der)
	if werr != nil {
		_ = os.Remove(abs)
		return "", "", werr
	}
	return base64.StdEncoding.EncodeToString(spki), keyIDOf(spki), nil
}

// insideGitTree dir veya üst dizinlerinden birinde .git (dizin ya da dosya — worktree) varsa o dizini döner.
func insideGitTree(dir string) (string, bool) {
	for {
		if _, err := os.Lstat(filepath.Join(dir, ".git")); err == nil {
			return dir, true
		}
		parent := filepath.Dir(dir)
		if parent == dir {
			return "", false
		}
		dir = parent
	}
}

// keyIDOf: SHA-256(SPKI DER) ilk 8 bayt, küçük harf hex.
func keyIDOf(spki []byte) string {
	h := sha256.Sum256(spki)
	return hex.EncodeToString(h[:8])
}

// ───────────────────────────── sign ─────────────────────────────

type sigFile struct {
	KeyID string `json:"keyId"`
	Sig   string `json:"sig"`
}

func loadPrivateKey(path string) (*ecdsa.PrivateKey, error) {
	abs, err := filepath.Abs(path)
	if err != nil {
		return nil, err
	}
	if dir, ok := insideGitTree(filepath.Dir(abs)); ok {
		return nil, fmt.Errorf("anahtar bir git çalışma ağacının içinde (%s); repo dışına taşıyın", dir)
	}
	fi, err := os.Stat(abs)
	if err != nil {
		return nil, err
	}
	if !fi.Mode().IsRegular() {
		return nil, errors.New("anahtar normal bir dosya değil")
	}
	if runtime.GOOS != "windows" && fi.Mode().Perm()&0o077 != 0 {
		return nil, fmt.Errorf("anahtar dosyası başkalarınca okunabilir (izin %04o); önce: chmod 600 %s", fi.Mode().Perm(), path)
	}
	data, err := readLimited(abs, maxKeyFileSize)
	if err != nil {
		return nil, err
	}
	defer clear(data)
	block, rest := pem.Decode(data)
	if block == nil || block.Type != "PRIVATE KEY" || len(bytes.TrimSpace(rest)) != 0 {
		return nil, errors.New("anahtar dosyası tek bir PKCS#8 \"PRIVATE KEY\" PEM bloğu değil")
	}
	defer clear(block.Bytes)
	k, err := x509.ParsePKCS8PrivateKey(block.Bytes)
	if err != nil {
		return nil, errors.New("anahtar ayrıştırılamadı (PKCS#8 değil)")
	}
	ek, ok := k.(*ecdsa.PrivateKey)
	if !ok || ek.Curve != elliptic.P256() {
		return nil, errors.New("anahtar ECDSA P-256 değil")
	}
	return ek, nil
}

func signManifest(keyPath, manifestPath, outPath string) (string, error) {
	key, err := loadPrivateKey(keyPath)
	if err != nil {
		return "", err
	}
	raw, err := readLimited(manifestPath, maxManifestSize)
	if err != nil {
		return "", err
	}
	if err := checkManifest(raw); err != nil {
		return "", fmt.Errorf("manifest geçersiz, imzalanmadı: %w", err)
	}
	spki, err := x509.MarshalPKIXPublicKey(&key.PublicKey)
	if err != nil {
		return "", err
	}
	digest := sha256.Sum256(raw)
	sig, err := ecdsa.SignASN1(rand.Reader, key, digest[:])
	if err != nil {
		return "", err
	}
	// Kendi imzamızı doğrula (bozuk donanım/bellek hatasına karşı).
	if !ecdsa.VerifyASN1(&key.PublicKey, digest[:], sig) {
		return "", errors.New("üretilen imza doğrulanamadı")
	}
	keyID := keyIDOf(spki)
	out, err := json.Marshal(sigFile{KeyID: keyID, Sig: base64.StdEncoding.EncodeToString(sig)})
	if err != nil {
		return "", err
	}
	out = append(out, '\n')
	if err := writeFileAtomic(outPath, out, 0o644); err != nil {
		return "", err
	}
	return keyID, nil
}

// manifest şeması (docs/release.md). İmzalamadan önce yaygın hataları yakalar; istemci ayrıca doğrular.
type manifest struct {
	Schema     int    `json:"schema"`
	Product    string `json:"product"`
	Channel    string `json:"channel"`
	Version    string `json:"version"`
	MinVersion string `json:"minVersion"`
	Released   string `json:"released"`
	Notes      string `json:"notes"`
	Files      []struct {
		Name   string `json:"name"`
		URL    string `json:"url"`
		Size   int64  `json:"size"`
		SHA256 string `json:"sha256"`
	} `json:"files"`
}

var (
	semverRe = regexp.MustCompile(`^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?$`)
	hexRe    = regexp.MustCompile(`^[0-9a-f]{64}$`)
	nameRe   = regexp.MustCompile(`^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$`)
)

func checkManifest(raw []byte) error {
	var m manifest
	dec := json.NewDecoder(bytes.NewReader(raw))
	dec.DisallowUnknownFields()
	if err := dec.Decode(&m); err != nil {
		return fmt.Errorf("JSON: %w", err)
	}
	if dec.More() {
		return errors.New("JSON'dan sonra fazladan veri")
	}
	switch {
	case m.Schema != 1:
		return errors.New("schema 1 olmalı")
	case strings.TrimSpace(m.Product) == "":
		return errors.New("product boş")
	case m.Channel != "stable" && m.Channel != "beta":
		return errors.New("channel stable veya beta olmalı")
	case !semverRe.MatchString(m.Version):
		return errors.New("version SemVer değil")
	case m.MinVersion != "" && !semverRe.MatchString(m.MinVersion):
		return errors.New("minVersion SemVer değil")
	case m.Released == "":
		return errors.New("released boş")
	case len(m.Files) == 0:
		return errors.New("files boş")
	}
	for i, f := range m.Files {
		switch {
		case !nameRe.MatchString(f.Name) || strings.Contains(f.Name, ".."):
			return fmt.Errorf("files[%d].name geçersiz", i)
		case !strings.HasPrefix(f.URL, "https://"):
			return fmt.Errorf("files[%d].url https olmalı", i)
		case f.Size <= 0:
			return fmt.Errorf("files[%d].size pozitif olmalı", i)
		case !hexRe.MatchString(f.SHA256):
			return fmt.Errorf("files[%d].sha256 64 küçük harf hex olmalı", i)
		}
	}
	return nil
}

// ───────────────────────────── verify ─────────────────────────────

func verifyFiles(pubB64, manifestPath, sigPath string) error {
	raw, err := readLimited(manifestPath, maxManifestSize)
	if err != nil {
		return err
	}
	sigData, err := readLimited(sigPath, maxSigSize)
	if err != nil {
		return err
	}
	return verify(pubB64, raw, sigData)
}

func verify(pubB64 string, manifestRaw, sigData []byte) error {
	spki, err := base64.StdEncoding.DecodeString(strings.TrimSpace(pubB64))
	if err != nil {
		return errors.New("açık anahtar base64 değil")
	}
	pk, err := x509.ParsePKIXPublicKey(spki)
	if err != nil {
		return errors.New("açık anahtar SPKI değil")
	}
	pub, ok := pk.(*ecdsa.PublicKey)
	if !ok || pub.Curve != elliptic.P256() {
		return errors.New("açık anahtar ECDSA P-256 değil")
	}
	var s sigFile
	dec := json.NewDecoder(bytes.NewReader(sigData))
	dec.DisallowUnknownFields()
	if err := dec.Decode(&s); err != nil {
		return errors.New("imza dosyası JSON değil")
	}
	if s.KeyID != keyIDOf(spki) {
		return fmt.Errorf("imza başka bir anahtarla atılmış (keyId %q)", s.KeyID)
	}
	sig, err := base64.StdEncoding.DecodeString(s.Sig)
	if err != nil {
		return errors.New("imza base64 değil")
	}
	digest := sha256.Sum256(manifestRaw)
	if !ecdsa.VerifyASN1(pub, digest[:], sig) {
		return errors.New("imza GEÇERSİZ")
	}
	return nil
}

// ───────────────────────────── hash ─────────────────────────────

func hashFile(path string) (int64, string, error) {
	f, err := os.Open(path)
	if err != nil {
		return 0, "", err
	}
	defer f.Close()
	h := sha256.New()
	n, err := io.Copy(h, f)
	if err != nil {
		return 0, "", err
	}
	return n, hex.EncodeToString(h.Sum(nil)), nil
}

// ───────────────────────────── yardımcılar ─────────────────────────────

func readLimited(path string, max int64) ([]byte, error) {
	f, err := os.Open(path)
	if err != nil {
		return nil, err
	}
	defer f.Close()
	data, err := io.ReadAll(io.LimitReader(f, max+1))
	if err != nil {
		return nil, err
	}
	if int64(len(data)) > max {
		return nil, fmt.Errorf("%s çok büyük (en fazla %d bayt)", filepath.Base(path), max)
	}
	return data, nil
}

func writeFileAtomic(path string, data []byte, perm os.FileMode) error {
	tmp, err := os.CreateTemp(filepath.Dir(path), ".foxidesk-sign-*")
	if err != nil {
		return err
	}
	name := tmp.Name()
	_, werr := tmp.Write(data)
	if werr == nil {
		werr = tmp.Chmod(perm)
	}
	if werr == nil {
		werr = tmp.Sync()
	}
	if cerr := tmp.Close(); werr == nil {
		werr = cerr
	}
	if werr == nil {
		werr = os.Rename(name, path)
	}
	if werr != nil {
		_ = os.Remove(name)
	}
	return werr
}
