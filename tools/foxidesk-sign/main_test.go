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
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
)

const testManifest = `{"schema":1,"product":"FoxiDesk","channel":"stable","version":"0.2.0","minVersion":"0.1.0",` +
	`"released":"2026-12-01T10:00:00Z","notes":"Test","files":[{"name":"FoxiDesk.App.exe",` +
	`"url":"https://example.invalid/FoxiDesk.App.exe","size":3,` +
	`"sha256":"ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"}]}`

// newKey bir test anahtarı üretir ve SPKI base64 değerini döner.
func newKey(t *testing.T) (dir, keyPath, pub string) {
	t.Helper()
	dir = t.TempDir()
	if _, ok := insideGitTree(dir); ok {
		t.Skip("geçici dizin bir git ağacının içinde")
	}
	keyPath = filepath.Join(dir, "k", "update.pem")
	var err error
	pub, _, err = keygen(keyPath)
	if err != nil {
		t.Fatal(err)
	}
	return dir, keyPath, pub
}

func writeManifest(t *testing.T, dir, content string) string {
	t.Helper()
	p := filepath.Join(dir, "manifest.json")
	if err := os.WriteFile(p, []byte(content), 0o644); err != nil {
		t.Fatal(err)
	}
	return p
}

func TestKeygenSignVerifyRoundTrip(t *testing.T) {
	dir, keyPath, pub := newKey(t)
	if runtime.GOOS != "windows" {
		fi, err := os.Stat(keyPath)
		if err != nil {
			t.Fatal(err)
		}
		if fi.Mode().Perm() != 0o600 {
			t.Fatalf("anahtar izni %o, 0600 bekleniyordu", fi.Mode().Perm())
		}
	}
	m := writeManifest(t, dir, testManifest)
	keyID, err := signManifest(keyPath, m, m+".sig")
	if err != nil {
		t.Fatal(err)
	}
	spki, _ := base64.StdEncoding.DecodeString(pub)
	h := sha256.Sum256(spki)
	if keyID != hex.EncodeToString(h[:8]) || len(keyID) != 16 {
		t.Fatalf("keyId %q", keyID)
	}
	if err := verifyFiles(pub, m, m+".sig"); err != nil {
		t.Fatal(err)
	}
	// İmza dosyası beklenen JSON sarmalayıcısı.
	var s sigFile
	data, _ := os.ReadFile(m + ".sig")
	if err := json.Unmarshal(data, &s); err != nil || s.KeyID != keyID || s.Sig == "" {
		t.Fatalf("imza dosyası: %s", data)
	}
}

func TestVerifyDetectsTamper(t *testing.T) {
	dir, keyPath, pub := newKey(t)
	m := writeManifest(t, dir, testManifest)
	if _, err := signManifest(keyPath, m, m+".sig"); err != nil {
		t.Fatal(err)
	}
	raw, _ := os.ReadFile(m)
	sig, _ := os.ReadFile(m + ".sig")
	for i := range raw {
		tampered := bytes.Clone(raw)
		tampered[i] ^= 0x01
		if verify(pub, tampered, sig) == nil {
			t.Fatalf("%d. bayt değişikliği yakalanmadı", i)
		}
	}
	// Sona eklenen boşluk da imzayı bozar (ham baytlar imzalanır, kanonikleştirme yok).
	if verify(pub, append(bytes.Clone(raw), ' '), sig) == nil {
		t.Fatal("eklenen bayt yakalanmadı")
	}
	// İmzanın kendisi bozulursa.
	var s sigFile
	_ = json.Unmarshal(sig, &s)
	b, _ := base64.StdEncoding.DecodeString(s.Sig)
	b[len(b)-1] ^= 0x01
	s.Sig = base64.StdEncoding.EncodeToString(b)
	bad, _ := json.Marshal(s)
	if verify(pub, raw, bad) == nil {
		t.Fatal("bozuk imza kabul edildi")
	}
}

func TestVerifyRejectsOtherKey(t *testing.T) {
	dir, keyPath, _ := newKey(t)
	_, _, otherPub := newKey(t)
	m := writeManifest(t, dir, testManifest)
	if _, err := signManifest(keyPath, m, m+".sig"); err != nil {
		t.Fatal(err)
	}
	if err := verifyFiles(otherPub, m, m+".sig"); err == nil || !strings.Contains(err.Error(), "keyId") {
		t.Fatalf("başka anahtar kabul edildi: %v", err)
	}
}

func TestVerifyRejectsWrongCurve(t *testing.T) {
	k, _ := ecdsa.GenerateKey(elliptic.P384(), rand.Reader)
	spki, _ := x509.MarshalPKIXPublicKey(&k.PublicKey)
	err := verify(base64.StdEncoding.EncodeToString(spki), []byte(testManifest), []byte(`{"keyId":"00","sig":"AA=="}`))
	if err == nil || !strings.Contains(err.Error(), "P-256") {
		t.Fatalf("P-384 kabul edildi: %v", err)
	}
}

func TestKeygenRefusesOverwrite(t *testing.T) {
	_, keyPath, _ := newKey(t)
	before, _ := os.ReadFile(keyPath)
	if _, _, err := keygen(keyPath); err == nil {
		t.Fatal("var olan anahtarın üzerine yazıldı")
	}
	after, _ := os.ReadFile(keyPath)
	if !bytes.Equal(before, after) {
		t.Fatal("anahtar değişti")
	}
}

func TestKeygenRefusesInsideGitTree(t *testing.T) {
	dir := t.TempDir()
	if err := os.Mkdir(filepath.Join(dir, ".git"), 0o700); err != nil {
		t.Fatal(err)
	}
	p := filepath.Join(dir, "sub", "key.pem")
	if _, _, err := keygen(p); err == nil || !strings.Contains(err.Error(), "git") {
		t.Fatalf("git ağacında anahtar üretildi: %v", err)
	}
	if _, err := os.Stat(p); err == nil {
		t.Fatal("dosya oluşturuldu")
	}
	// Worktree'lerde .git bir dosyadır.
	dir2 := t.TempDir()
	_ = os.WriteFile(filepath.Join(dir2, ".git"), []byte("gitdir: x\n"), 0o644)
	if _, _, err := keygen(filepath.Join(dir2, "key.pem")); err == nil {
		t.Fatal("worktree'de anahtar üretildi")
	}
}

func TestSignRefusesReadableKey(t *testing.T) {
	if runtime.GOOS == "windows" {
		t.Skip("Unix izinleri")
	}
	dir, keyPath, _ := newKey(t)
	m := writeManifest(t, dir, testManifest)
	for _, mode := range []os.FileMode{0o640, 0o604, 0o644} {
		if err := os.Chmod(keyPath, mode); err != nil {
			t.Fatal(err)
		}
		if _, err := signManifest(keyPath, m, m+".sig"); err == nil {
			t.Fatalf("izin %o ile imzalandı", mode)
		}
	}
	if _, err := os.Stat(m + ".sig"); err == nil {
		t.Fatal("imza dosyası yazıldı")
	}
}

func TestSignRefusesNonP256Key(t *testing.T) {
	dir := t.TempDir()
	k, _ := ecdsa.GenerateKey(elliptic.P384(), rand.Reader)
	der, _ := x509.MarshalPKCS8PrivateKey(k)
	p := filepath.Join(dir, "p384.pem")
	_ = os.WriteFile(p, pem.EncodeToMemory(&pem.Block{Type: "PRIVATE KEY", Bytes: der}), 0o600)
	m := writeManifest(t, dir, testManifest)
	if _, err := signManifest(p, m, m+".sig"); err == nil {
		t.Fatal("P-384 anahtarla imzalandı")
	}
}

func TestSignRejectsInvalidManifest(t *testing.T) {
	dir, keyPath, _ := newKey(t)
	cases := map[string]string{
		"json":     `{"schema":1,`,
		"schema":   strings.Replace(testManifest, `"schema":1`, `"schema":2`, 1),
		"channel":  strings.Replace(testManifest, `"stable"`, `"nightly"`, 1),
		"version":  strings.Replace(testManifest, `"0.2.0"`, `"v0.2"`, 1),
		"http":     strings.Replace(testManifest, `https://`, `http://`, 1),
		"name":     strings.Replace(testManifest, `"FoxiDesk.App.exe"`, `"../evil.exe"`, 1),
		"sha":      strings.Replace(testManifest, `ba7816bf`, `BA7816BF`, 1),
		"unknown":  strings.Replace(testManifest, `"schema":1`, `"schema":1,"extra":true`, 1),
		"trailing": testManifest + `{}`,
	}
	for name, c := range cases {
		m := writeManifest(t, dir, c)
		if _, err := signManifest(keyPath, m, m+".sig"); err == nil {
			t.Errorf("%s: geçersiz manifest imzalandı", name)
		}
	}
	big := writeManifest(t, dir, testManifest+strings.Repeat(" ", maxManifestSize))
	if _, err := signManifest(keyPath, big, big+".sig"); err == nil {
		t.Error("64 KiB'tan büyük manifest imzalandı")
	}
}

func TestHash(t *testing.T) {
	p := filepath.Join(t.TempDir(), "f.bin")
	_ = os.WriteFile(p, []byte("abc"), 0o644)
	n, sum, err := hashFile(p)
	if err != nil || n != 3 || sum != "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad" {
		t.Fatalf("%d %s %v", n, sum, err)
	}
}

func TestRunNeverPrintsPrivateKey(t *testing.T) {
	dir := t.TempDir()
	if _, ok := insideGitTree(dir); ok {
		t.Skip("geçici dizin bir git ağacının içinde")
	}
	keyPath := filepath.Join(dir, "key.pem")
	var out, errb bytes.Buffer
	if code := run([]string{"keygen", "-out", keyPath}, &out, &errb); code != 0 {
		t.Fatalf("keygen %d: %s", code, errb.String())
	}
	m := writeManifest(t, dir, testManifest)
	if code := run([]string{"sign", "-key", keyPath, "-manifest", m}, &out, &errb); code != 0 {
		t.Fatalf("sign %d: %s", code, errb.String())
	}
	pemData, _ := os.ReadFile(keyPath)
	block, _ := pem.Decode(pemData)
	all := out.String() + errb.String()
	if strings.Contains(all, "PRIVATE") || strings.Contains(all, base64.StdEncoding.EncodeToString(block.Bytes)[:40]) {
		t.Fatal("özel anahtar çıktıya yazıldı")
	}
	pub := ""
	for _, line := range strings.Split(out.String(), "\n") {
		if i := strings.Index(line, "base64): "); i >= 0 {
			pub = line[i+len("base64): "):]
		}
	}
	out.Reset()
	if code := run([]string{"verify", "-pub", pub, "-manifest", m}, &out, &errb); code != 0 {
		t.Fatalf("verify %d: %s", code, errb.String())
	}
	if code := run([]string{"bogus"}, &out, &errb); code != 2 {
		t.Fatal("bilinmeyen komut")
	}
}
