package ca

import (
	"bytes"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/x509"
	"encoding/asn1"
	"errors"
	"os"
	"path/filepath"
	"runtime"
	"slices"
	"strings"
	"testing"
	"time"
)

var now = time.Date(2026, 12, 1, 12, 0, 0, 0, time.UTC)

func deviceKey(t *testing.T) (*ecdsa.PrivateKey, []byte) {
	t.Helper()
	k, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	spki, err := x509.MarshalPKIXPublicKey(&k.PublicKey)
	if err != nil {
		t.Fatal(err)
	}
	return k, spki
}

func sign(t *testing.T, k *ecdsa.PrivateKey, label string, nonce, spki []byte) []byte {
	t.Helper()
	d := sha256.Sum256(PoPMessage(label, nonce, spki))
	sig, err := ecdsa.SignASN1(rand.Reader, k, d[:])
	if err != nil {
		t.Fatal(err)
	}
	return sig
}

var info = TechInfo{TechID: "u-123", DisplayName: "Ali Yılmaz", FirmID: "f-9", FirmName: "X Bilişim Ltd. Şti.", FirmVerified: true}

func TestTechCertProfile(t *testing.T) {
	c, err := Generate(now)
	if err != nil {
		t.Fatal(err)
	}
	_, spki := deviceKey(t)
	cert, err := c.IssueTechCert(spki, info, now)
	if err != nil {
		t.Fatal(err)
	}
	if !cert.NotAfter.Equal(now.Add(24*time.Hour)) || !cert.NotBefore.Equal(now.Add(-5*time.Minute)) {
		t.Fatalf("validity %v – %v", cert.NotBefore, cert.NotAfter)
	}
	if cert.KeyUsage != x509.KeyUsageDigitalSignature || !slices.Equal(cert.ExtKeyUsage, []x509.ExtKeyUsage{x509.ExtKeyUsageClientAuth}) {
		t.Fatalf("usage %v %v", cert.KeyUsage, cert.ExtKeyUsage)
	}
	if cert.IsCA || !cert.BasicConstraintsValid {
		t.Fatal("basic constraints")
	}
	if !bytes.Equal(cert.RawSubjectPublicKeyInfo, spki) {
		t.Fatal("SPKI not the requested one")
	}
	if cert.Subject.CommonName != "Ali Yılmaz" || cert.Subject.Organization[0] != "X Bilişim Ltd. Şti." ||
		cert.Subject.OrganizationalUnit[0] != "f-9" || cert.Subject.SerialNumber != "u-123" {
		t.Fatalf("subject %v", cert.Subject)
	}
	if cert.SerialNumber.Sign() <= 0 || cert.SerialNumber.BitLen() < 64 {
		t.Fatal("weak serial")
	}
	// The policy OIDs are really encoded under the 2.25 UUID arc.
	var policyExt []byte
	for _, e := range cert.Extensions {
		if e.Id.Equal(asn1.ObjectIdentifier{2, 5, 29, 32}) {
			policyExt = e.Value
		}
	}
	if policyExt == nil {
		t.Fatal("no certificatePolicies extension")
	}
	for _, o := range []x509.OID{OIDPolicyTechCertV1, OIDPolicyFirmVerified} {
		raw, _ := o.MarshalBinary()
		if !bytes.Contains(policyExt, raw) {
			t.Fatalf("policy %v missing", o)
		}
	}
	if !strings.HasPrefix(OIDPolicyFirmVerified.String(), "2.25.2190462923984582157790991326519475900.") {
		t.Fatal(OIDPolicyFirmVerified.String())
	}

	id, err := VerifyTechCert(cert.Raw, c.Cert(), spki, now.Add(time.Hour))
	if err != nil {
		t.Fatal(err)
	}
	want := TechIdentity{TechID: "u-123", DisplayName: "Ali Yılmaz", FirmID: "f-9", FirmName: "X Bilişim Ltd. Şti.", FirmVerified: true, NotAfter: cert.NotAfter}
	if id != want {
		t.Fatalf("identity %+v", id)
	}
}

func TestUnverifiedFirmFlag(t *testing.T) {
	c, _ := Generate(now)
	_, spki := deviceKey(t)
	i := info
	i.FirmVerified = false
	cert, err := c.IssueTechCert(spki, i, now)
	if err != nil {
		t.Fatal(err)
	}
	id, err := VerifyTechCert(cert.Raw, c.Cert(), spki, now)
	if err != nil || id.FirmVerified {
		t.Fatalf("unverified firm: %+v %v", id, err)
	}
}

func TestVerifyTechCertRejects(t *testing.T) {
	c, _ := Generate(now)
	other, _ := Generate(now)
	_, spki := deviceKey(t)
	_, spki2 := deviceKey(t)
	cert, _ := c.IssueTechCert(spki, info, now)

	if _, err := VerifyTechCert(cert.Raw, c.Cert(), spki, now.Add(24*time.Hour+time.Second)); err == nil {
		t.Error("expired certificate accepted")
	}
	if _, err := VerifyTechCert(cert.Raw, c.Cert(), spki, now.Add(-10*time.Minute)); err == nil {
		t.Error("not-yet-valid certificate accepted")
	}
	if _, err := VerifyTechCert(cert.Raw, other.Cert(), spki, now); err == nil {
		t.Error("certificate of another CA accepted")
	}
	if _, err := VerifyTechCert(cert.Raw, c.Cert(), spki2, now); err == nil {
		t.Error("certificate for another TLS key accepted")
	}
	if _, err := VerifyTechCert(c.Cert().Raw, c.Cert(), c.Cert().RawSubjectPublicKeyInfo, now); err == nil {
		t.Error("CA certificate accepted as technician certificate")
	}
}

func TestIssueRefusesBadSPKI(t *testing.T) {
	c, _ := Generate(now)
	k384, _ := ecdsa.GenerateKey(elliptic.P384(), rand.Reader)
	spki384, _ := x509.MarshalPKIXPublicKey(&k384.PublicKey)
	_, good := deviceKey(t)
	for name, spki := range map[string][]byte{
		"p384":     spki384,
		"empty":    nil,
		"garbage":  []byte("not der"),
		"trailing": append(slices.Clone(good), 0),
	} {
		if _, err := c.IssueTechCert(spki, info, now); !errors.Is(err, ErrBadKey) {
			t.Errorf("%s: %v", name, err)
		}
	}
	if _, err := c.IssueTechCert(good, TechInfo{TechID: "x"}, now); err == nil {
		t.Error("incomplete info accepted")
	}
}

func TestVerifyPoP(t *testing.T) {
	k, spki := deviceKey(t)
	_, spki2 := deviceKey(t)
	nonce := bytes.Repeat([]byte{7}, NonceSize)
	sig := sign(t, k, LabelTechCert, nonce, spki)
	if err := VerifyPoP(LabelTechCert, nonce, spki, sig); err != nil {
		t.Fatal(err)
	}
	cases := map[string]error{
		"wrong label": VerifyPoP(LabelEnroll, nonce, spki, sig),
		"wrong nonce": VerifyPoP(LabelTechCert, bytes.Repeat([]byte{8}, NonceSize), spki, sig),
		"short nonce": VerifyPoP(LabelTechCert, nonce[:16], spki, sig),
		"other key":   VerifyPoP(LabelTechCert, nonce, spki2, sig),
		"empty sig":   VerifyPoP(LabelTechCert, nonce, spki, nil),
		"long sig":    VerifyPoP(LabelTechCert, nonce, spki, make([]byte, 100)),
	}
	for name, err := range cases {
		if err == nil {
			t.Errorf("%s accepted", name)
		}
	}
}

func TestLoadOrCreatePersistsAndChecksPerms(t *testing.T) {
	dir := t.TempDir()
	c1, err := LoadOrCreate(dir, nil, now)
	if err != nil {
		t.Fatal(err)
	}
	fi, _ := os.Stat(filepath.Join(dir, keyFile))
	if runtime.GOOS != "windows" && fi.Mode().Perm() != 0o600 {
		t.Fatalf("key mode %v", fi.Mode().Perm())
	}
	c2, err := LoadOrCreate(dir, nil, now.Add(time.Hour))
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(c1.Cert().Raw, c2.Cert().Raw) {
		t.Fatal("CA certificate changed on reload")
	}
	// Re-issue (cert deleted) keeps the key, so old leaf certs still chain.
	_, spki := deviceKey(t)
	leaf, _ := c1.IssueTechCert(spki, info, now)
	_ = os.Remove(filepath.Join(dir, certFile))
	c3, err := LoadOrCreate(dir, nil, now)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := VerifyTechCert(leaf.Raw, c3.Cert(), spki, now); err != nil {
		t.Fatalf("old leaf does not chain to re-issued CA cert: %v", err)
	}

	if runtime.GOOS == "windows" {
		t.Skip("POSIX permissions")
	}
	_ = os.Chmod(filepath.Join(dir, keyFile), 0o640)
	if _, err := LoadOrCreate(dir, nil, now); err == nil || !strings.Contains(err.Error(), "chmod 600") {
		t.Fatalf("loose key permissions accepted: %v", err)
	}
}
