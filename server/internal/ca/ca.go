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
	"foxidesk/server/internal/seal"
)

const (
	keyFile    = "ca-key.pem" // v1: plaintext PKCS#8 (development only)
	encKeyFile = "ca-key.enc" // v2: passphrase-encrypted (seal.EncryptKey)
	certFile   = "ca-cert.pem"

	// KeyPurpose is the AAD label of the encrypted CA key file.
	KeyPurpose = "foxidesk-technician-ca-key"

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
// first start (PLAN.md §5 rule 8: the CA key is a crown jewel).
//
// With a passphrase the key lives in ca-key.enc (AES-256-GCM under a
// PBKDF2-SHA256 key, seal.EncryptKey). A plaintext ca-key.pem next to it,
// or instead of it, is refused: migration happens only through the
// explicit `admin encrypt-ca` command (EncryptKeyFile).
//
// pass == nil is development mode: plaintext ca-key.pem, refused when
// readable by group/others; an existing ca-key.enc is then an error.
func LoadOrCreate(dir string, pass []byte, now time.Time) (*CA, error) {
	if err := os.MkdirAll(dir, 0o700); err != nil {
		return nil, fmt.Errorf("ca: state dir: %w", err)
	}
	plainPath, encPath := filepath.Join(dir, keyFile), filepath.Join(dir, encKeyFile)
	plainExists, encExists := exists(plainPath), exists(encPath)
	var key *ecdsa.PrivateKey
	var err error
	switch {
	case plainExists && encExists:
		return nil, fmt.Errorf("ca: both %s and %s exist; after checking that the encrypted key works, securely delete the plaintext one", keyFile, encKeyFile)
	case pass == nil && encExists:
		return nil, fmt.Errorf("ca: %s is encrypted; give the passphrase with -ca-pass-file or the systemd credential ca-pass", encKeyFile)
	case pass == nil:
		key, err = keyfile.LoadOrCreate(plainPath)
	case plainExists:
		return nil, fmt.Errorf("ca: %s is a plaintext (v1) key; encrypt it first: foxidesk-server admin encrypt-ca -state %s -ca-pass-file <file>", keyFile, dir)
	case encExists:
		key, err = loadEncrypted(encPath, pass)
	default:
		key, err = createEncrypted(encPath, pass)
	}
	if err != nil {
		return nil, err
	}
	cert, err := loadOrCreateCert(filepath.Join(dir, certFile), key, now)
	if err != nil {
		return nil, err
	}
	return &CA{key: key, cert: cert}, nil
}

func exists(p string) bool {
	_, err := os.Lstat(p)
	return err == nil
}

func parseP256PKCS8(der []byte) (*ecdsa.PrivateKey, error) {
	k, err := x509.ParsePKCS8PrivateKey(der)
	if err != nil {
		return nil, fmt.Errorf("ca: parse key: %w", err)
	}
	ek, ok := k.(*ecdsa.PrivateKey)
	if !ok || ek.Curve != elliptic.P256() {
		return nil, errors.New("ca: CA key is not ECDSA P-256")
	}
	return ek, nil
}

func loadEncrypted(path string, pass []byte) (*ecdsa.PrivateKey, error) {
	if err := keyfile.CheckPerm(path); err != nil {
		return nil, err
	}
	data, err := os.ReadFile(path)
	if err != nil {
		return nil, fmt.Errorf("ca: read key: %w", err)
	}
	der, err := seal.DecryptKey(data, pass, KeyPurpose)
	if err != nil {
		return nil, fmt.Errorf("ca: %s: %w", path, err)
	}
	return parseP256PKCS8(der)
}

func sealKey(key *ecdsa.PrivateKey, pass []byte) ([]byte, error) {
	der, err := x509.MarshalPKCS8PrivateKey(key)
	if err != nil {
		return nil, fmt.Errorf("ca: marshal key: %w", err)
	}
	return seal.EncryptKey(der, pass, KeyPurpose, seal.MinKeyIterations)
}

func createEncrypted(path string, pass []byte) (*ecdsa.PrivateKey, error) {
	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		return nil, fmt.Errorf("ca: generate key: %w", err)
	}
	data, err := sealKey(key, pass)
	if err != nil {
		return nil, err
	}
	if err := seal.WriteFileExcl(path, data); err != nil {
		return nil, err
	}
	return key, nil
}

// EncryptKeyFile is `admin encrypt-ca`: it encrypts the plaintext v1 key
// in dir into ca-key.enc, checks that the new file decrypts to the same
// key, and only then removes ca-key.pem. The public key (and so the CA
// certificate embedded in hosts) does not change. Returns the hex
// SHA-256 of the CA SPKI.
//
// Removing the file does not erase old disk blocks, snapshots or backups:
// docs/control-plane.md §6.1 lists what to do with them.
func EncryptKeyFile(dir string, pass []byte) (string, error) {
	plainPath, encPath := filepath.Join(dir, keyFile), filepath.Join(dir, encKeyFile)
	if exists(encPath) {
		return "", fmt.Errorf("ca: %s already exists", encPath)
	}
	if !exists(plainPath) {
		return "", fmt.Errorf("ca: %s not found", plainPath)
	}
	if err := keyfile.CheckPerm(plainPath); err != nil {
		return "", err
	}
	data, err := os.ReadFile(plainPath)
	if err != nil {
		return "", fmt.Errorf("ca: read key: %w", err)
	}
	block, _ := pem.Decode(data)
	if block == nil || block.Type != "PRIVATE KEY" {
		return "", fmt.Errorf("ca: %s is not a PKCS#8 PEM key", plainPath)
	}
	key, err := parseP256PKCS8(block.Bytes)
	if err != nil {
		return "", err
	}
	sealed, err := sealKey(key, pass)
	if err != nil {
		return "", err
	}
	if err := seal.WriteFileExcl(encPath, sealed); err != nil {
		return "", err
	}
	back, err := loadEncrypted(encPath, pass)
	if err != nil || !back.Equal(key) {
		_ = os.Remove(encPath)
		return "", fmt.Errorf("ca: verification of %s failed: %v", encPath, err)
	}
	if err := os.Remove(plainPath); err != nil {
		return "", fmt.Errorf("ca: encrypted key written, but removing %s failed (remove it by hand): %w", plainPath, err)
	}
	der, _ := x509.MarshalPKIXPublicKey(&key.PublicKey)
	h := sha256.Sum256(der)
	return hex.EncodeToString(h[:]), nil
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
	return VerifyTechCertChain(der, nil, caCert, tlsClientSPKI, now)
}

// MaxIntermediates / maxCertDER bound what a peer can make the host parse.
const (
	MaxIntermediates = 1
	maxCertDER       = 4096
)

// VerifyTechCertChain is VerifyTechCert for the offline-root model
// (docs/control-plane.md §5.1): root (embedded in hosts, key offline) →
// issuing intermediate (online, short-lived, sent by the viewer next to
// the leaf) → technician certificate. intermediates may be empty (today's
// single-level CA). Path length constraints are enforced by x509 (a
// pathlen:0 root accepts no intermediate); the intermediate's validity
// and EKU nesting (clientAuth) are checked like the leaf's.
func VerifyTechCertChain(der []byte, intermediates [][]byte, root *x509.Certificate, tlsClientSPKI []byte, now time.Time) (TechIdentity, error) {
	if len(der) > maxCertDER || len(intermediates) > MaxIntermediates {
		return TechIdentity{}, errors.New("ca: certificate chain too large")
	}
	leaf, err := x509.ParseCertificate(der)
	if err != nil {
		return TechIdentity{}, fmt.Errorf("ca: parse: %w", err)
	}
	pool := x509.NewCertPool()
	for _, d := range intermediates {
		if len(d) > maxCertDER {
			return TechIdentity{}, errors.New("ca: certificate chain too large")
		}
		ic, err := x509.ParseCertificate(d)
		if err != nil {
			return TechIdentity{}, fmt.Errorf("ca: parse intermediate: %w", err)
		}
		if !ic.IsCA || ic.KeyUsage&x509.KeyUsageCertSign == 0 {
			return TechIdentity{}, errors.New("ca: intermediate is not a CA")
		}
		pool.AddCert(ic)
	}
	roots := x509.NewCertPool()
	roots.AddCert(root)
	if _, err := leaf.Verify(x509.VerifyOptions{
		Roots:         roots,
		Intermediates: pool,
		CurrentTime:   now,
		KeyUsages:     []x509.ExtKeyUsage{x509.ExtKeyUsageClientAuth},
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
