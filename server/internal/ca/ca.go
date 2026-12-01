// Package ca is the control plane's technician certificate authority
// (threat-model B-1). It issues short-lived X.509 certificates that bind a
// technician's device key (SPKI) to the technician and the firm, so a host
// can show "verified firm X — technician Y" instead of trusting a 6-digit
// code alone. Profile and host-side validation: docs/control-plane.md.
package ca

import (
	"bytes"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/x509"
	"crypto/x509/pkix"
	"encoding/hex"
	"encoding/pem"
	"errors"
	"fmt"
	"math/big"
	"os"
	"path/filepath"
	"slices"
	"time"

	"foxidesk/server/internal/brand"
	"foxidesk/server/internal/keyfile"
)

const (
	keyFile  = "ca-key.pem"
	certFile = "ca-cert.pem"

	caLifetime    = 10 * 365 * 24 * time.Hour
	caRenewBefore = 365 * 24 * time.Hour

	// TechCertLifetime: short enough that no revocation list is needed
	// (YOL-HARITASI 6.2). A disabled technician cannot get a new one.
	TechCertLifetime = 24 * time.Hour
	// clockSkew backdates NotBefore so hosts with a slow clock accept it.
	clockSkew = 5 * time.Minute
)

// OID arc: 2.25.<UUID 01a5de29-0a84-4344-9b0b-7fb845afbebc as integer>
// (ITU-T X.667, usable without registration). Sub-arcs:
//
//	.1.1    technician certificate profile v1 (always present)
//	.1.2.0  firm NOT verified by the platform
//	.1.2.1  firm verified by the platform
//
// They are carried as certificate policy OIDs (RFC 5280 §4.2.1.4) because
// a UUID arc does not fit asn1.ObjectIdentifier's int components; x509.OID
// supports arbitrary arcs for policies.
const OIDArc = "2.25.2190462923984582157790991326519475900"

var (
	OIDPolicyTechCertV1     = mustOID(OIDArc + ".1.1")
	OIDPolicyFirmUnverified = mustOID(OIDArc + ".1.2.0")
	OIDPolicyFirmVerified   = mustOID(OIDArc + ".1.2.1")
)

func mustOID(s string) x509.OID {
	o, err := x509.ParseOID(s)
	if err != nil {
		panic(err)
	}
	return o
}

// CA holds the signing key and the self-signed CA certificate.
type CA struct {
	key  *ecdsa.PrivateKey
	cert *x509.Certificate
}

// Cert returns the CA certificate (hosts embed it).
func (c *CA) Cert() *x509.Certificate { return c.cert }

// CertPEM returns the CA certificate as PEM.
func (c *CA) CertPEM() []byte {
	return pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: c.cert.Raw})
}

// SPKIHashHex is hex SHA-256 of the CA public key (for logs and docs).
func (c *CA) SPKIHashHex() string {
	h := sha256.Sum256(c.cert.RawSubjectPublicKeyInfo)
	return hex.EncodeToString(h[:])
}

// LoadOrCreate loads the CA from dir, creating key and certificate on
// first start. A key readable by group/others is refused (same rule as the
// relay's TLS key): a leaked CA key lets anyone mint "verified firm"
// certificates.
func LoadOrCreate(dir string, now time.Time) (*CA, error) {
	if err := os.MkdirAll(dir, 0o700); err != nil {
		return nil, fmt.Errorf("ca: state dir: %w", err)
	}
	key, err := keyfile.LoadOrCreate(filepath.Join(dir, keyFile))
	if err != nil {
		return nil, err
	}
	cert, err := loadOrCreateCert(filepath.Join(dir, certFile), key, now)
	if err != nil {
		return nil, err
	}
	return &CA{key: key, cert: cert}, nil
}

// Generate creates an in-memory CA (tests).
func Generate(now time.Time) (*CA, error) {
	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		return nil, fmt.Errorf("ca: generate key: %w", err)
	}
	cert, err := issueCA(key, now)
	if err != nil {
		return nil, err
	}
	return &CA{key: key, cert: cert}, nil
}

func caSubject() pkix.Name {
	return pkix.Name{CommonName: brand.ProductName + " Teknisyen CA", Organization: []string{brand.ProductName}}
}

func randomSerial() (*big.Int, error) {
	s, err := rand.Int(rand.Reader, new(big.Int).Lsh(big.NewInt(1), 127))
	if err != nil {
		return nil, fmt.Errorf("ca: serial: %w", err)
	}
	return s.Add(s, big.NewInt(1)), nil // never zero
}

func issueCA(key *ecdsa.PrivateKey, now time.Time) (*x509.Certificate, error) {
	serial, err := randomSerial()
	if err != nil {
		return nil, err
	}
	tmpl := &x509.Certificate{
		SerialNumber:          serial,
		Subject:               caSubject(),
		NotBefore:             now.Add(-time.Hour),
		NotAfter:              now.Add(caLifetime),
		KeyUsage:              x509.KeyUsageCertSign,
		ExtKeyUsage:           []x509.ExtKeyUsage{x509.ExtKeyUsageClientAuth},
		BasicConstraintsValid: true,
		IsCA:                  true,
		MaxPathLenZero:        true,
	}
	der, err := x509.CreateCertificate(rand.Reader, tmpl, tmpl, &key.PublicKey, key)
	if err != nil {
		return nil, fmt.Errorf("ca: create CA certificate: %w", err)
	}
	return x509.ParseCertificate(der)
}

// TechInfo is what the certificate says about its holder.
type TechInfo struct {
	TechID       string
	DisplayName  string
	FirmID       string
	FirmName     string
	FirmVerified bool
}

// IssueTechCert signs a 24 h client certificate over spki (which must be
// a canonical P-256 SPKI whose possession the caller has already proven).
func (c *CA) IssueTechCert(spki []byte, info TechInfo, now time.Time) (*x509.Certificate, error) {
	pub, err := ParseDeviceSPKI(spki)
	if err != nil {
		return nil, err
	}
	if info.TechID == "" || info.DisplayName == "" || info.FirmID == "" || info.FirmName == "" {
		return nil, errors.New("ca: incomplete technician info")
	}
	serial, err := randomSerial()
	if err != nil {
		return nil, err
	}
	verified := OIDPolicyFirmUnverified
	if info.FirmVerified {
		verified = OIDPolicyFirmVerified
	}
	tmpl := &x509.Certificate{
		SerialNumber: serial,
		Subject: pkix.Name{
			CommonName:         info.DisplayName,
			Organization:       []string{info.FirmName},
			OrganizationalUnit: []string{info.FirmID},
			SerialNumber:       info.TechID,
		},
		NotBefore:             now.Add(-clockSkew),
		NotAfter:              now.Add(TechCertLifetime),
		KeyUsage:              x509.KeyUsageDigitalSignature,
		ExtKeyUsage:           []x509.ExtKeyUsage{x509.ExtKeyUsageClientAuth},
		BasicConstraintsValid: true,
		IsCA:                  false,
		Policies:              []x509.OID{OIDPolicyTechCertV1, verified},
	}
	der, err := x509.CreateCertificate(rand.Reader, tmpl, c.cert, pub, c.key)
	if err != nil {
		return nil, fmt.Errorf("ca: create technician certificate: %w", err)
	}
	return x509.ParseCertificate(der)
}

// TechIdentity is what a host shows after VerifyTechCert succeeds.
type TechIdentity struct {
	TechID       string
	DisplayName  string
	FirmID       string
	FirmName     string
	FirmVerified bool
	NotAfter     time.Time
}

// VerifyTechCert is the reference implementation of the host-side check
// in docs/control-plane.md §5. tlsClientSPKI is the SPKI DER of the
// certificate the peer actually used in the inner TLS handshake.
func VerifyTechCert(der []byte, caCert *x509.Certificate, tlsClientSPKI []byte, now time.Time) (TechIdentity, error) {
	leaf, err := x509.ParseCertificate(der)
	if err != nil {
		return TechIdentity{}, fmt.Errorf("ca: parse: %w", err)
	}
	roots := x509.NewCertPool()
	roots.AddCert(caCert)
	if _, err := leaf.Verify(x509.VerifyOptions{
		Roots:       roots,
		CurrentTime: now,
		KeyUsages:   []x509.ExtKeyUsage{x509.ExtKeyUsageClientAuth},
	}); err != nil {
		return TechIdentity{}, fmt.Errorf("ca: chain: %w", err)
	}
	if leaf.IsCA || leaf.KeyUsage&x509.KeyUsageDigitalSignature == 0 {
		return TechIdentity{}, errors.New("ca: wrong key usage")
	}
	if _, err := ParseDeviceSPKI(leaf.RawSubjectPublicKeyInfo); err != nil {
		return TechIdentity{}, err
	}
	if !bytes.Equal(leaf.RawSubjectPublicKeyInfo, tlsClientSPKI) {
		return TechIdentity{}, errors.New("ca: certificate is for another key than the TLS peer")
	}
	has := func(o x509.OID) bool { return slices.ContainsFunc(leaf.Policies, o.Equal) }
	if !has(OIDPolicyTechCertV1) {
		return TechIdentity{}, errors.New("ca: not a technician certificate")
	}
	v, u := has(OIDPolicyFirmVerified), has(OIDPolicyFirmUnverified)
	if v == u {
		return TechIdentity{}, errors.New("ca: ambiguous firm verification policy")
	}
	s := leaf.Subject
	if s.CommonName == "" || len(s.Organization) != 1 || len(s.OrganizationalUnit) != 1 || s.SerialNumber == "" {
		return TechIdentity{}, errors.New("ca: incomplete subject")
	}
	return TechIdentity{
		TechID:       s.SerialNumber,
		DisplayName:  s.CommonName,
		FirmID:       s.OrganizationalUnit[0],
		FirmName:     s.Organization[0],
		FirmVerified: v,
		NotAfter:     leaf.NotAfter,
	}, nil
}

// loadOrCreateCert keeps the CA certificate while it belongs to key and
// is valid for at least caRenewBefore; otherwise it re-issues it with the
// same key and subject, so certificates already issued still chain.
func loadOrCreateCert(path string, key *ecdsa.PrivateKey, now time.Time) (*x509.Certificate, error) {
	if data, err := os.ReadFile(path); err == nil {
		if block, _ := pem.Decode(data); block != nil && block.Type == "CERTIFICATE" {
			if c, err := x509.ParseCertificate(block.Bytes); err == nil {
				pub, ok := c.PublicKey.(*ecdsa.PublicKey)
				if ok && pub.Equal(&key.PublicKey) && c.IsCA &&
					!now.Before(c.NotBefore) && now.Add(caRenewBefore).Before(c.NotAfter) {
					return c, nil
				}
			}
		}
	}
	c, err := issueCA(key, now)
	if err != nil {
		return nil, err
	}
	if err := keyfile.WriteAtomic(path, pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: c.Raw}), 0o644); err != nil {
		return nil, fmt.Errorf("ca: write certificate: %w", err)
	}
	return c, nil
}
