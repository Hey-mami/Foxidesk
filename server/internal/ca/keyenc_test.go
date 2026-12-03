package ca

import (
	"bytes"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/x509"
	"crypto/x509/pkix"
	"errors"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"foxidesk/server/internal/seal"
)

var caPass = []byte("ca passphrase for tests 0123456789")

func TestEncryptedCAKeyLifecycle(t *testing.T) {
	dir := t.TempDir()
	c1, err := LoadOrCreate(dir, caPass, now)
	if err != nil {
		t.Fatal(err)
	}
	data, err := os.ReadFile(filepath.Join(dir, encKeyFile))
	if err != nil || !seal.IsEncryptedKeyPEM(data) {
		t.Fatalf("encrypted key file: %v", err)
	}
	if _, err := os.Stat(filepath.Join(dir, keyFile)); !errors.Is(err, os.ErrNotExist) {
		t.Fatal("plaintext key written next to the encrypted one")
	}
	c2, err := LoadOrCreate(dir, caPass, now.Add(time.Hour))
	if err != nil || !bytes.Equal(c1.Cert().Raw, c2.Cert().Raw) {
		t.Fatalf("reload: %v", err)
	}
	if _, err := LoadOrCreate(dir, []byte("a different passphrase 12345"), now); !errors.Is(err, seal.ErrDecrypt) {
		t.Fatalf("wrong passphrase: %v", err)
	}
	if _, err := LoadOrCreate(dir, nil, now); err == nil || !strings.Contains(err.Error(), "ca-pass") {
		t.Fatalf("encrypted key without passphrase: %v", err)
	}
}

func TestPlaintextCAKeyMigratesOnlyExplicitly(t *testing.T) {
	dir := t.TempDir()
	c1, err := LoadOrCreate(dir, nil, now) // v1 plaintext (development)
	if err != nil {
		t.Fatal(err)
	}
	// A passphrase does not silently migrate or ignore the plaintext key.
	if _, err := LoadOrCreate(dir, caPass, now); err == nil || !strings.Contains(err.Error(), "admin encrypt-ca") {
		t.Fatalf("plaintext key with passphrase: %v", err)
	}
	if _, err := EncryptKeyFile(dir, []byte("short")); err == nil {
		t.Fatal("short passphrase accepted")
	}
	hash, err := EncryptKeyFile(dir, caPass)
	if err != nil || hash != c1.SPKIHashHex() {
		t.Fatalf("encrypt-ca: %q %v", hash, err)
	}
	if _, err := os.Stat(filepath.Join(dir, keyFile)); !errors.Is(err, os.ErrNotExist) {
		t.Fatal("plaintext key kept")
	}
	if _, err := EncryptKeyFile(dir, caPass); err == nil {
		t.Fatal("second encrypt-ca accepted")
	}
	c2, err := LoadOrCreate(dir, caPass, now)
	if err != nil || !bytes.Equal(c1.Cert().Raw, c2.Cert().Raw) {
		t.Fatalf("after migration the CA must be unchanged: %v", err)
	}
	// Both files present (e.g. plaintext restored from a backup) → refuse.
	_ = os.WriteFile(filepath.Join(dir, keyFile), []byte("x"), 0o600)
	if _, err := LoadOrCreate(dir, caPass, now); err == nil || !strings.Contains(err.Error(), "both") {
		t.Fatalf("both key files: %v", err)
	}
}

// --- intermediate CA readiness (docs/control-plane.md §5.1) ---

func newTestCA(t *testing.T, parent *CA, pathLen int, lifetime time.Duration, isCA bool) *CA {
	t.Helper()
	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	serial, _ := randomSerial()
	tmpl := &x509.Certificate{
		SerialNumber:          serial,
		Subject:               pkix.Name{CommonName: "Test CA", Organization: []string{"Test"}},
		NotBefore:             now.Add(-time.Hour),
		NotAfter:              now.Add(lifetime),
		KeyUsage:              x509.KeyUsageCertSign,
		ExtKeyUsage:           []x509.ExtKeyUsage{x509.ExtKeyUsageClientAuth},
		BasicConstraintsValid: true,
		IsCA:                  isCA,
		MaxPathLen:            pathLen,
		MaxPathLenZero:        pathLen == 0,
	}
	if !isCA {
		tmpl.KeyUsage = x509.KeyUsageDigitalSignature
	}
	pk, pc := key, tmpl
	if parent != nil {
		pk, pc = parent.key, parent.cert
		tmpl.Subject.CommonName = "Test issuing CA"
	}
	der, err := x509.CreateCertificate(rand.Reader, tmpl, pc, &key.PublicKey, pk)
	if err != nil {
		t.Fatal(err)
	}
	cert, _ := x509.ParseCertificate(der)
	return &CA{key: key, cert: cert}
}

func TestVerifyTechCertChainWithIntermediate(t *testing.T) {
	root := newTestCA(t, nil, 1, 20*365*24*time.Hour, true)
	inter := newTestCA(t, root, 0, 90*24*time.Hour, true)
	_, spki := deviceKey(t)
	leaf, err := inter.IssueTechCert(spki, info, now)
	if err != nil {
		t.Fatal(err)
	}
	chain := [][]byte{inter.Cert().Raw}

	id, err := VerifyTechCertChain(leaf.Raw, chain, root.Cert(), spki, now)
	if err != nil || id.TechID != info.TechID || !id.FirmVerified {
		t.Fatalf("root→intermediate→leaf: %+v %v", id, err)
	}
	// Without the intermediate the leaf does not chain to the root.
	if _, err := VerifyTechCertChain(leaf.Raw, nil, root.Cert(), spki, now); err == nil {
		t.Fatal("leaf accepted without intermediate")
	}
	// Leaf outlives an expired intermediate → refused.
	if _, err := VerifyTechCertChain(leaf.Raw, chain, root.Cert(), spki, now.Add(91*24*time.Hour)); err == nil {
		t.Fatal("expired intermediate accepted")
	}
	// Today's root profile (pathlen:0) must not accept an intermediate:
	// the offline root has to be a new certificate with pathlen:1.
	root0 := newTestCA(t, nil, 0, 10*365*24*time.Hour, true)
	inter0 := newTestCA(t, root0, 0, 90*24*time.Hour, true)
	leaf0, _ := inter0.IssueTechCert(spki, info, now)
	if _, err := VerifyTechCertChain(leaf0.Raw, [][]byte{inter0.Cert().Raw}, root0.Cert(), spki, now); err == nil {
		t.Fatal("intermediate under a pathlen:0 root accepted")
	}
	// An intermediate that is itself pathlen:0 cannot have a sub-CA.
	sub := newTestCA(t, inter, 0, 30*24*time.Hour, true)
	leafSub, _ := sub.IssueTechCert(spki, info, now)
	if _, err := VerifyTechCertChain(leafSub.Raw, [][]byte{inter.Cert().Raw}, root.Cert(), spki, now); err == nil {
		t.Fatal("too long chain accepted")
	}
	// A non-CA "intermediate" (e.g. another technician certificate).
	notCA := newTestCA(t, root, -1, 30*24*time.Hour, false)
	if _, err := VerifyTechCertChain(leaf.Raw, [][]byte{notCA.Cert().Raw}, root.Cert(), spki, now); err == nil {
		t.Fatal("non-CA intermediate accepted")
	}
	// Bounds: at most one intermediate.
	if _, err := VerifyTechCertChain(leaf.Raw, [][]byte{inter.Cert().Raw, inter.Cert().Raw}, root.Cert(), spki, now); err == nil {
		t.Fatal("two intermediates accepted")
	}
	// All leaf checks still apply through the chain (key binding).
	_, other := deviceKey(t)
	if _, err := VerifyTechCertChain(leaf.Raw, chain, root.Cert(), other, now); err == nil {
		t.Fatal("leaf for another TLS key accepted")
	}
}
