package web

import (
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/x509"
	"encoding/base64"
	"net/http"
	"slices"
	"strings"
	"testing"
	"time"

	"foxidesk/server/internal/ca"
	"foxidesk/server/internal/store"
)

func TestTechCertIssuance(t *testing.T) {
	e := newEnv(t, nil)
	owner := e.signup("Örnek Bilişim Ltd.", "Ayşe Kaya", "ayse@a.test")
	tech := e.addTech(owner, "Tekin Usta", "tekin@a.test")
	tok := e.login(tech)
	dev := newDevKey(t)
	issuedAt := e.clock.Now()

	resp, out := e.techCert(tok, dev)
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("tech-cert: %d %v", resp.StatusCode, out)
	}
	der, _ := base64.StdEncoding.DecodeString(out["certificate"].(string))
	cert, err := x509.ParseCertificate(der)
	if err != nil {
		t.Fatal(err)
	}
	// Plain crypto/x509 verification against the CA.
	roots := x509.NewCertPool()
	roots.AddCert(e.ca.Cert())
	if _, err := cert.Verify(x509.VerifyOptions{Roots: roots, CurrentTime: issuedAt, KeyUsages: []x509.ExtKeyUsage{x509.ExtKeyUsageClientAuth}}); err != nil {
		t.Fatalf("verify: %v", err)
	}
	if _, err := cert.Verify(x509.VerifyOptions{Roots: roots, CurrentTime: issuedAt, KeyUsages: []x509.ExtKeyUsage{x509.ExtKeyUsageServerAuth}}); err == nil {
		t.Fatal("certificate usable for serverAuth")
	}
	if !cert.NotAfter.Equal(issuedAt.Add(24 * time.Hour)) {
		t.Fatalf("NotAfter %v, want issued+24h", cert.NotAfter)
	}
	if cert.Subject.CommonName != "Tekin Usta" || cert.Subject.Organization[0] != "Örnek Bilişim Ltd." ||
		cert.Subject.OrganizationalUnit[0] != owner.firmID || cert.Subject.SerialNumber != tech.userID {
		t.Fatalf("subject %v", cert.Subject)
	}
	if !slices.ContainsFunc(cert.Policies, ca.OIDPolicyFirmUnverified.Equal) || slices.ContainsFunc(cert.Policies, ca.OIDPolicyFirmVerified.Equal) {
		t.Fatal("unverified firm must carry the unverified policy only")
	}
	if out["firm_verified"] != false {
		t.Fatal("response firm_verified")
	}
	id, err := ca.VerifyTechCert(der, e.ca.Cert(), dev.spki, issuedAt)
	if err != nil || id.FirmVerified || id.TechID != tech.userID {
		t.Fatalf("reference validation: %+v %v", id, err)
	}
	if _, err := ca.VerifyTechCert(der, e.ca.Cert(), dev.spki, issuedAt.Add(24*time.Hour+time.Second)); err == nil {
		t.Fatal("expired cert accepted")
	}

	// Platform admin verifies the firm (CLI writes the store) → next cert says verified.
	if _, err := e.st.UpdateFirm(owner.firmID, func(f *store.Firm) error { f.Verified = true; return nil }); err != nil {
		t.Fatal(err)
	}
	resp, out = e.techCert(tok, dev)
	if resp.StatusCode != http.StatusOK || out["firm_verified"] != true {
		t.Fatalf("verified firm: %d %v", resp.StatusCode, out)
	}
	der, _ = base64.StdEncoding.DecodeString(out["certificate"].(string))
	if id, err := ca.VerifyTechCert(der, e.ca.Cert(), dev.spki, e.clock.Now()); err != nil || !id.FirmVerified {
		t.Fatalf("verified flag: %+v %v", id, err)
	}
}

func TestTechCertProofFailures(t *testing.T) {
	e := newEnv(t, nil)
	a := e.signup("A Ltd", "Ali", "ali@a.test")
	b := e.signup("B Ltd", "Banu", "banu@b.test")
	tokA, tokB := e.login(a), e.login(b)
	dev, other := newDevKey(t), newDevKey(t)
	post := func(tok string, spki, nonce, sig string) (int, string) {
		resp, out := e.api("POST", "/api/v1/tech-cert", tok, map[string]string{"spki": spki, "nonce": nonce, "signature": sig})
		s, _ := out["error"].(string)
		return resp.StatusCode, s
	}
	enc := base64.StdEncoding.EncodeToString

	n := e.techCertNonce(tokA)
	if st, code := post(tokA, dev.spkiB64(), enc(n), other.sign(ca.LabelTechCert, n)); st != http.StatusForbidden || code != "bad_proof" {
		t.Errorf("signature by another key: %d %s", st, code)
	}
	// The nonce was consumed by the failed attempt.
	if st, code := post(tokA, dev.spkiB64(), enc(n), dev.sign(ca.LabelTechCert, n)); st != http.StatusForbidden || code != "bad_nonce" {
		t.Errorf("nonce reuse: %d %s", st, code)
	}
	n = e.techCertNonce(tokA)
	if st, code := post(tokA, dev.spkiB64(), enc(n), dev.sign(ca.LabelEnroll, n)); st != http.StatusForbidden || code != "bad_proof" {
		t.Errorf("wrong label: %d %s", st, code)
	}
	// Another user's nonce (other firm) is not accepted.
	nB := e.techCertNonce(tokB)
	if st, code := post(tokA, dev.spkiB64(), enc(nB), dev.sign(ca.LabelTechCert, nB)); st != http.StatusForbidden || code != "bad_nonce" {
		t.Errorf("foreign nonce: %d %s", st, code)
	}
	// Made-up nonce.
	fake := make([]byte, 32)
	if st, _ := post(tokA, dev.spkiB64(), enc(fake), dev.sign(ca.LabelTechCert, fake)); st != http.StatusForbidden {
		t.Errorf("fake nonce: %d", st)
	}
	// Expired nonce.
	n = e.techCertNonce(tokA)
	e.clock.Advance(5 * time.Minute)
	if st, code := post(tokA, dev.spkiB64(), enc(n), dev.sign(ca.LabelTechCert, n)); st != http.StatusForbidden || code != "bad_nonce" {
		t.Errorf("expired nonce: %d %s", st, code)
	}
	// Not a P-256 key.
	k384, _ := ecdsa.GenerateKey(elliptic.P384(), rand.Reader)
	spki384, _ := x509.MarshalPKIXPublicKey(&k384.PublicKey)
	n = e.techCertNonce(tokA)
	if st, code := post(tokA, enc(spki384), enc(n), dev.sign(ca.LabelTechCert, n)); st != http.StatusForbidden || code != "bad_proof" {
		t.Errorf("P-384: %d %s", st, code)
	}
	// Malformed input.
	for name, body := range map[string][3]string{
		"bad base64":  {"!!!", enc(n), "AA=="},
		"short nonce": {dev.spkiB64(), enc(n[:8]), "AA=="},
		"empty sig":   {dev.spkiB64(), enc(n), ""},
	} {
		if st, _ := post(tokA, body[0], body[1], body[2]); st != http.StatusBadRequest {
			t.Errorf("%s: %d", name, st)
		}
	}
	// Unauthenticated.
	if resp, _ := e.api("GET", "/api/v1/tech-cert/nonce", "", nil); resp.StatusCode != http.StatusUnauthorized {
		t.Error("nonce without token")
	}
	// Outstanding nonces per user are capped.
	for range 5 {
		e.techCertNonce(tokA)
	}
	if resp, _ := e.api("GET", "/api/v1/tech-cert/nonce", tokA, nil); resp.StatusCode != http.StatusTooManyRequests {
		t.Error("nonce cap not applied")
	}
}

func TestTechCertRefusedForDisabledOrSuspended(t *testing.T) {
	e := newEnv(t, nil)
	owner := e.signup("A Ltd", "Ali", "ali@a.test")
	tech := e.addTech(owner, "Tekin", "tekin@a.test")
	tok := e.login(tech)
	dev := newDevKey(t)
	n := e.techCertNonce(tok)

	// Disabled directly in the store (as if by another server process):
	// the token is refused on the next request even though it was not revoked.
	if _, err := e.st.UpdateUser(tech.userID, func(u *store.User) error { u.Disabled = true; return nil }); err != nil {
		t.Fatal(err)
	}
	resp, _ := e.api("POST", "/api/v1/tech-cert", tok, map[string]string{
		"spki": dev.spkiB64(), "nonce": base64.StdEncoding.EncodeToString(n), "signature": dev.sign(ca.LabelTechCert, n),
	})
	if resp.StatusCode != http.StatusUnauthorized {
		t.Fatalf("disabled technician got %d", resp.StatusCode)
	}

	ownerTok := e.login(owner)
	if _, err := e.st.UpdateFirm(owner.firmID, func(f *store.Firm) error { f.Status = store.FirmSuspended; return nil }); err != nil {
		t.Fatal(err)
	}
	resp, out := e.api("GET", "/api/v1/tech-cert/nonce", ownerTok, nil)
	if resp.StatusCode != http.StatusForbidden || out["error"] != "firm_suspended" {
		t.Fatalf("suspended firm: %d %v", resp.StatusCode, out)
	}
	if resp, _ := owner.b.get("/konsol"); resp.StatusCode != http.StatusForbidden {
		t.Fatalf("suspended firm console: %d", resp.StatusCode)
	}
	resp, out = e.api("POST", "/api/v1/auth/login", "", map[string]string{"email": owner.email, "password": owner.password, "totp": e.code(owner.secret)})
	if resp.StatusCode != http.StatusForbidden || out["error"] != "firm_suspended" {
		t.Fatalf("suspended login: %d %v", resp.StatusCode, out)
	}
}

func TestDeviceEnrollment(t *testing.T) {
	e := newEnv(t, nil)
	owner := e.signup("A Ltd", "Ali", "ali@a.test")
	tok := e.login(owner)
	single := e.newCode(owner, "1", "1")
	multi := e.newCode(owner, "3", "1")
	dev1, dev2, dev3 := newDevKey(t), newDevKey(t), newDevKey(t)

	resp, out := e.enroll(single, dev1)
	if resp.StatusCode != http.StatusOK || out["firm_id"] != owner.firmID || out["firm_name"] != "A Ltd" || out["firm_verified"] != false {
		t.Fatalf("enroll: %d %v", resp.StatusCode, out)
	}
	devID := out["device_id"].(string)
	resp, out = e.api("GET", "/api/v1/devices/"+devID, tok, nil)
	if resp.StatusCode != http.StatusOK || out["name"] != "Muhasebe PC" || out["last_seen"] != nil {
		t.Fatalf("device: %d %v", resp.StatusCode, out)
	}
	if _, page := owner.b.get("/cihazlar"); !strings.Contains(page, "Muhasebe PC") {
		t.Fatal("device not in console list")
	}

	check := func(name, code string, d devKey, wantStatus int, wantErr string) {
		t.Helper()
		resp, out := e.enroll(code, d)
		if got, _ := out["error"].(string); resp.StatusCode != wantStatus || got != wantErr {
			t.Errorf("%s: %d %v, want %d %s", name, resp.StatusCode, out, wantStatus, wantErr)
		}
	}
	check("used single-use code", single, dev2, http.StatusForbidden, "invalid_code")
	check("unknown code", "AAAA-BBBB-CCCC-DDDD", dev2, http.StatusForbidden, "invalid_code")
	check("same key twice", multi, dev1, http.StatusConflict, "already_enrolled")
	// Lower case and spaces are fine.
	low := []byte(multi)
	for i := range low {
		if low[i] >= 'A' && low[i] <= 'Z' {
			low[i] += 'a' - 'A'
		}
	}
	check("lower-case code", string(low), dev2, http.StatusOK, "")

	// Wrong proof of possession.
	_, nout := e.api("GET", "/api/v1/devices/enroll/nonce", "", nil)
	n := b64nonce(t, nout)
	resp, out = e.api("POST", "/api/v1/devices/enroll", "", map[string]string{
		"code": multi, "spki": dev3.spkiB64(), "nonce": base64.StdEncoding.EncodeToString(n), "signature": dev3.sign(ca.LabelTechCert, n),
	})
	if resp.StatusCode != http.StatusForbidden || out["error"] != "bad_proof" {
		t.Errorf("wrong label: %d %v", resp.StatusCode, out)
	}
	resp, out = e.api("POST", "/api/v1/devices/enroll", "", map[string]string{
		"code": multi, "spki": dev3.spkiB64(), "nonce": base64.StdEncoding.EncodeToString(n), "signature": dev3.sign(ca.LabelEnroll, n),
	})
	if resp.StatusCode != http.StatusForbidden || out["error"] != "bad_nonce" {
		t.Errorf("nonce reuse after failure: %d %v", resp.StatusCode, out)
	}

	// Revoked code.
	codes, _ := e.st.EnrollCodes(owner.firmID)
	var multiID string
	for _, c := range codes {
		if c.MaxUses == 3 {
			multiID = c.ID
		}
	}
	resp, _ = owner.b.postForm("/kayit-kodlari", "/kayit-kodlari/"+multiID+"/iptal", nil)
	wantRedirect(t, resp, "/kayit-kodlari")
	check("revoked code", multi, dev3, http.StatusForbidden, "invalid_code")

	// Expired code.
	exp := e.newCode(owner, "5", "1")
	e.clock.Advance(24 * time.Hour)
	check("expired code", exp, dev3, http.StatusForbidden, "invalid_code")

	if ds, _ := e.st.Devices(owner.firmID); len(ds) != 2 {
		t.Fatalf("%d devices, want 2", len(ds))
	}

	// Enrollment endpoints are rate limited per IP.
	e2 := newEnv(t, func(c *Config) { c.EnrollPerIP = 2 })
	e2.api("GET", "/api/v1/devices/enroll/nonce", "", nil)
	e2.api("GET", "/api/v1/devices/enroll/nonce", "", nil)
	if resp, _ := e2.api("GET", "/api/v1/devices/enroll/nonce", "", nil); resp.StatusCode != http.StatusTooManyRequests {
		t.Error("enroll nonce not rate limited")
	}
}
