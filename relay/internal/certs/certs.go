// Package certs loads or creates the relay's self-signed TLS identity.
//
// Clients pin the SPKI (public key), not the certificate, so the private key
// is the long-lived identity. The certificate is just a wrapper: when it is
// missing or close to expiry it is re-issued with the same key and the pin
// stays unchanged.
package certs

import (
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/tls"
	"crypto/x509"
	"crypto/x509/pkix"
	"encoding/hex"
	"encoding/pem"
	"errors"
	"fmt"
	"math/big"
	"os"
	"path/filepath"
	"time"
)

const (
	keyFile  = "relay-key.pem"
	certFile = "relay-cert.pem"

	certLifetime = 5 * 365 * 24 * time.Hour
	renewBefore  = 30 * 24 * time.Hour
)

// Identity is the relay's TLS certificate plus its SPKI pin.
type Identity struct {
	Cert tls.Certificate
	// Pin is SHA-256 over the certificate's SubjectPublicKeyInfo DER.
	Pin [32]byte
}

// PinHex returns the pin as 64 lowercase hex characters (docs/protocol.md §2).
func (id *Identity) PinHex() string { return hex.EncodeToString(id.Pin[:]) }

// LoadOrCreate loads the identity from dir, creating the directory, key
// and certificate as needed. now is injected for tests.
func LoadOrCreate(dir string, now time.Time) (*Identity, error) {
	if err := os.MkdirAll(dir, 0o700); err != nil {
		return nil, fmt.Errorf("certs: state dir: %w", err)
	}
	key, err := loadOrCreateKey(filepath.Join(dir, keyFile))
	if err != nil {
		return nil, err
	}
	certDER, err := loadOrCreateCert(filepath.Join(dir, certFile), key, now)
	if err != nil {
		return nil, err
	}
	return newIdentity(key, certDER)
}

// Generate creates an in-memory identity (used by tests).
func Generate(now time.Time) (*Identity, error) {
	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		return nil, fmt.Errorf("certs: generate key: %w", err)
	}
	der, err := issue(key, now)
	if err != nil {
		return nil, err
	}
	return newIdentity(key, der)
}

func newIdentity(key *ecdsa.PrivateKey, certDER []byte) (*Identity, error) {
	leaf, err := x509.ParseCertificate(certDER)
	if err != nil {
		return nil, fmt.Errorf("certs: parse certificate: %w", err)
	}
	return &Identity{
		Cert: tls.Certificate{Certificate: [][]byte{certDER}, PrivateKey: key, Leaf: leaf},
		Pin:  sha256.Sum256(leaf.RawSubjectPublicKeyInfo),
	}, nil
}

func loadOrCreateKey(path string) (*ecdsa.PrivateKey, error) {
	data, err := os.ReadFile(path)
	if errors.Is(err, os.ErrNotExist) {
		return createKey(path)
	}
	if err != nil {
		return nil, fmt.Errorf("certs: read key: %w", err)
	}
	if err := checkKeyPerm(path); err != nil {
		return nil, err
	}
	block, _ := pem.Decode(data)
	if block == nil || block.Type != "PRIVATE KEY" {
		return nil, fmt.Errorf("certs: %s is not a PKCS#8 PEM key", path)
	}
	k, err := x509.ParsePKCS8PrivateKey(block.Bytes)
	if err != nil {
		return nil, fmt.Errorf("certs: parse key: %w", err)
	}
	ek, ok := k.(*ecdsa.PrivateKey)
	if !ok || ek.Curve != elliptic.P256() {
		return nil, fmt.Errorf("certs: %s is not an ECDSA P-256 key", path)
	}
	return ek, nil
}

// checkKeyPerm refuses a private key readable by group/others: a leaked
// relay key lets an attacker impersonate the relay to pinned clients.
func checkKeyPerm(path string) error {
	fi, err := os.Stat(path)
	if err != nil {
		return fmt.Errorf("certs: stat key: %w", err)
	}
	if fi.Mode().Perm()&0o077 != 0 {
		return fmt.Errorf("certs: %s must not be accessible by group/others (chmod 600)", path)
	}
	return nil
}

func createKey(path string) (*ecdsa.PrivateKey, error) {
	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		return nil, fmt.Errorf("certs: generate key: %w", err)
	}
	der, err := x509.MarshalPKCS8PrivateKey(key)
	if err != nil {
		return nil, fmt.Errorf("certs: marshal key: %w", err)
	}
	// O_EXCL: never overwrite an existing key, even in a race.
	f, err := os.OpenFile(path, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0o600)
	if err != nil {
		return nil, fmt.Errorf("certs: create key: %w", err)
	}
	werr := pem.Encode(f, &pem.Block{Type: "PRIVATE KEY", Bytes: der})
	if werr == nil {
		werr = f.Sync()
	}
	if cerr := f.Close(); werr == nil {
		werr = cerr
	}
	if werr != nil {
		_ = os.Remove(path)
		return nil, fmt.Errorf("certs: write key: %w", werr)
	}
	return key, nil
}

// loadOrCreateCert returns a certificate for key that is valid at now for
// at least renewBefore, issuing a new one if the file is missing, belongs
// to another key, or is about to expire.
func loadOrCreateCert(path string, key *ecdsa.PrivateKey, now time.Time) ([]byte, error) {
	if der, ok := loadUsableCert(path, key, now); ok {
		return der, nil
	}
	der, err := issue(key, now)
	if err != nil {
		return nil, err
	}
	pemBytes := pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: der})
	if err := writeAtomic(path, pemBytes, 0o644); err != nil {
		return nil, fmt.Errorf("certs: write certificate: %w", err)
	}
	return der, nil
}

func loadUsableCert(path string, key *ecdsa.PrivateKey, now time.Time) ([]byte, bool) {
	data, err := os.ReadFile(path)
	if err != nil {
		return nil, false
	}
	block, _ := pem.Decode(data)
	if block == nil || block.Type != "CERTIFICATE" {
		return nil, false
	}
	c, err := x509.ParseCertificate(block.Bytes)
	if err != nil {
		return nil, false
	}
	pub, ok := c.PublicKey.(*ecdsa.PublicKey)
	if !ok || !pub.Equal(&key.PublicKey) {
		return nil, false
	}
	if now.Before(c.NotBefore) || now.Add(renewBefore).After(c.NotAfter) {
		return nil, false
	}
	return block.Bytes, true
}

func issue(key *ecdsa.PrivateKey, now time.Time) ([]byte, error) {
	serial, err := rand.Int(rand.Reader, new(big.Int).Lsh(big.NewInt(1), 127))
	if err != nil {
		return nil, fmt.Errorf("certs: serial: %w", err)
	}
	tmpl := &x509.Certificate{
		SerialNumber:          serial,
		Subject:               pkix.Name{CommonName: "relay"},
		NotBefore:             now.Add(-time.Hour), // tolerate small client clock skew
		NotAfter:              now.Add(certLifetime),
		KeyUsage:              x509.KeyUsageDigitalSignature,
		ExtKeyUsage:           []x509.ExtKeyUsage{x509.ExtKeyUsageServerAuth},
		BasicConstraintsValid: true,
	}
	der, err := x509.CreateCertificate(rand.Reader, tmpl, tmpl, &key.PublicKey, key)
	if err != nil {
		return nil, fmt.Errorf("certs: create certificate: %w", err)
	}
	return der, nil
}

func writeAtomic(path string, data []byte, mode os.FileMode) error {
	tmp, err := os.CreateTemp(filepath.Dir(path), ".cert-*.tmp")
	if err != nil {
		return err
	}
	name := tmp.Name()
	err = tmp.Chmod(mode)
	if err == nil {
		_, err = tmp.Write(data)
	}
	if err == nil {
		err = tmp.Sync()
	}
	if cerr := tmp.Close(); err == nil {
		err = cerr
	}
	if err == nil {
		err = os.Rename(name, path)
	}
	if err != nil {
		_ = os.Remove(name)
	}
	return err
}
