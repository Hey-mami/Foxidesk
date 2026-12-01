// Package devtls provides the server's HTTPS identity when no -tls-cert /
// -tls-key is given: a self-signed ECDSA P-256 certificate whose SPKI pin
// is printed at startup (same idea as the relay). Production deployments
// should use a certificate from a public CA so browsers trust the console.
package devtls

import (
	"crypto/ecdsa"
	"crypto/rand"
	"crypto/sha256"
	"crypto/tls"
	"crypto/x509"
	"crypto/x509/pkix"
	"encoding/hex"
	"encoding/pem"
	"fmt"
	"math/big"
	"net"
	"os"
	"path/filepath"
	"time"

	"foxidesk/server/internal/brand"
	"foxidesk/server/internal/keyfile"
)

const (
	keyFile      = "tls-key.pem"
	certFile     = "tls-cert.pem"
	certLifetime = 365 * 24 * time.Hour
	renewBefore  = 30 * 24 * time.Hour
)

// LoadOrCreate returns the dev TLS certificate from dir and its SPKI pin
// (hex SHA-256). The key is kept; the certificate is re-issued when
// missing or close to expiry, so the pin does not change.
func LoadOrCreate(dir string, now time.Time) (tls.Certificate, string, error) {
	if err := os.MkdirAll(dir, 0o700); err != nil {
		return tls.Certificate{}, "", fmt.Errorf("devtls: state dir: %w", err)
	}
	key, err := keyfile.LoadOrCreate(filepath.Join(dir, keyFile))
	if err != nil {
		return tls.Certificate{}, "", err
	}
	path := filepath.Join(dir, certFile)
	der, ok := usable(path, key, now)
	if !ok {
		if der, err = issue(key, now); err != nil {
			return tls.Certificate{}, "", err
		}
		if err := keyfile.WriteAtomic(path, pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: der}), 0o644); err != nil {
			return tls.Certificate{}, "", fmt.Errorf("devtls: write certificate: %w", err)
		}
	}
	leaf, err := x509.ParseCertificate(der)
	if err != nil {
		return tls.Certificate{}, "", err
	}
	pin := sha256.Sum256(leaf.RawSubjectPublicKeyInfo)
	return tls.Certificate{Certificate: [][]byte{der}, PrivateKey: key, Leaf: leaf}, hex.EncodeToString(pin[:]), nil
}

func usable(path string, key *ecdsa.PrivateKey, now time.Time) ([]byte, bool) {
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
	if !ok || !pub.Equal(&key.PublicKey) || now.Before(c.NotBefore) || now.Add(renewBefore).After(c.NotAfter) {
		return nil, false
	}
	return block.Bytes, true
}

func issue(key *ecdsa.PrivateKey, now time.Time) ([]byte, error) {
	serial, err := rand.Int(rand.Reader, new(big.Int).Lsh(big.NewInt(1), 127))
	if err != nil {
		return nil, err
	}
	tmpl := &x509.Certificate{
		SerialNumber:          serial,
		Subject:               pkix.Name{CommonName: brand.ProductName + " server (dev)"},
		DNSNames:              []string{"localhost"},
		IPAddresses:           []net.IP{net.IPv4(127, 0, 0, 1), net.IPv6loopback},
		NotBefore:             now.Add(-time.Hour),
		NotAfter:              now.Add(certLifetime),
		KeyUsage:              x509.KeyUsageDigitalSignature,
		ExtKeyUsage:           []x509.ExtKeyUsage{x509.ExtKeyUsageServerAuth},
		BasicConstraintsValid: true,
	}
	der, err := x509.CreateCertificate(rand.Reader, tmpl, tmpl, &key.PublicKey, key)
	if err != nil {
		return nil, fmt.Errorf("devtls: create certificate: %w", err)
	}
	return der, nil
}
