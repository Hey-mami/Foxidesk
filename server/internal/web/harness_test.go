package web

import (
	"bytes"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/x509"
	"encoding/base32"
	"encoding/base64"
	"encoding/json"
	"html"
	"io"
	"log/slog"
	"net/http"
	"net/http/cookiejar"
	"net/http/httptest"
	"net/url"
	"path/filepath"
	"regexp"
	"strings"
	"sync"
	"testing"
	"time"

	"foxidesk/server/internal/auth"
	"foxidesk/server/internal/ca"
	"foxidesk/server/internal/store"
)

// --- environment ---

type fakeClock struct {
	mu sync.Mutex
	t  time.Time
}

func (c *fakeClock) Now() time.Time {
	c.mu.Lock()
	defer c.mu.Unlock()
	return c.t
}

func (c *fakeClock) Advance(d time.Duration) {
	c.mu.Lock()
	defer c.mu.Unlock()
	c.t = c.t.Add(d)
}

type syncBuf struct {
	mu sync.Mutex
	b  bytes.Buffer
}

func (s *syncBuf) Write(p []byte) (int, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.b.Write(p)
}

func (s *syncBuf) String() string {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.b.String()
}

type env struct {
	t     *testing.T
	srv   *Server
	ts    *httptest.Server
	st    *store.JSONFile
	ca    *ca.CA
	clock *fakeClock
	logs  *syncBuf
}

func testConfig() Config {
	cfg := DefaultConfig()
	cfg.PBKDF2Iter = 1000 // production value is tested in package auth
	cfg.LoginPerIP = 10_000
	cfg.SignupPerIP = 10_000
	cfg.EnrollPerIP = 10_000
	cfg.CertPerUser = 10_000
	return cfg
}

func newEnv(t *testing.T, mod func(*Config)) *env {
	t.Helper()
	cfg := testConfig()
	if mod != nil {
		mod(&cfg)
	}
	st, err := store.OpenJSONFile(filepath.Join(t.TempDir(), "state.json"))
	if err != nil {
		t.Fatal(err)
	}
	clock := &fakeClock{t: time.Date(2026, 12, 1, 9, 0, 0, 0, time.UTC)}
	c, err := ca.Generate(clock.Now())
	if err != nil {
		t.Fatal(err)
	}
	logs := &syncBuf{}
	log := slog.New(slog.NewJSONHandler(logs, &slog.HandlerOptions{Level: slog.LevelDebug}))
	srv, err := New(cfg, st, c, log)
	if err != nil {
		t.Fatal(err)
	}
	srv.SetClock(clock.Now)
	ts := httptest.NewTLSServer(srv.Handler())
	t.Cleanup(ts.Close)
	return &env{t: t, srv: srv, ts: ts, st: st, ca: c, clock: clock, logs: logs}
}

// --- browser (cookie jar, no automatic redirects) ---

type browser struct {
	e *env
	c *http.Client
}

func (e *env) browser() *browser {
	jar, _ := cookiejar.New(nil)
	c := e.ts.Client()
	cc := *c
	cc.Jar = jar
	cc.CheckRedirect = func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }
	return &browser{e: e, c: &cc}
}

func (b *browser) do(req *http.Request) (*http.Response, string) {
	b.e.t.Helper()
	resp, err := b.c.Do(req)
	if err != nil {
		b.e.t.Fatal(err)
	}
	defer resp.Body.Close()
	body, _ := io.ReadAll(resp.Body)
	return resp, string(body)
}

func (b *browser) get(path string) (*http.Response, string) {
	b.e.t.Helper()
	req, _ := http.NewRequest(http.MethodGet, b.e.ts.URL+path, nil)
	return b.do(req)
}

func (b *browser) post(path string, form url.Values) (*http.Response, string) {
	b.e.t.Helper()
	req, _ := http.NewRequest(http.MethodPost, b.e.ts.URL+path, strings.NewReader(form.Encode()))
	req.Header.Set("Content-Type", "application/x-www-form-urlencoded")
	return b.do(req)
}

var csrfRe = regexp.MustCompile(`name="csrf" value="([^"]+)"`)

// csrf loads path and returns the page's CSRF token.
func (b *browser) csrf(path string) string {
	b.e.t.Helper()
	resp, body := b.get(path)
	m := csrfRe.FindStringSubmatch(body)
	if resp.StatusCode != http.StatusOK || m == nil {
		b.e.t.Fatalf("GET %s: %d, no csrf token", path, resp.StatusCode)
	}
	return html.UnescapeString(m[1])
}

// postForm posts with the CSRF token of the page at csrfPage.
func (b *browser) postForm(csrfPage, path string, form url.Values) (*http.Response, string) {
	b.e.t.Helper()
	if form == nil {
		form = url.Values{}
	}
	form.Set("csrf", b.csrf(csrfPage))
	return b.post(path, form)
}

func wantRedirect(t *testing.T, resp *http.Response, to string) {
	t.Helper()
	if resp.StatusCode != http.StatusSeeOther || resp.Header.Get("Location") != to {
		t.Fatalf("want 303 → %s, got %d → %s", to, resp.StatusCode, resp.Header.Get("Location"))
	}
}

var secretRe = regexp.MustCompile(`class="secret">([^<]+)<`)

func pageSecret(t *testing.T, body string) string {
	t.Helper()
	m := secretRe.FindStringSubmatch(body)
	if m == nil {
		t.Fatal("no secret on page")
	}
	return html.UnescapeString(m[1])
}

func decodeTOTPSecret(t *testing.T, text string) []byte {
	t.Helper()
	b, err := base32.StdEncoding.WithPadding(base32.NoPadding).DecodeString(strings.ReplaceAll(text, " ", ""))
	if err != nil {
		t.Fatal(err)
	}
	return b
}

// code returns a TOTP code for a fresh step (advancing the clock so the
// previous code of this user is not reused).
func (e *env) code(secret []byte) string {
	e.clock.Advance(auth.TOTPPeriod * time.Second)
	return auth.TOTPCode(secret, e.clock.Now())
}

// --- accounts ---

type account struct {
	email, password string
	secret          []byte
	userID, firmID  string
	b               *browser // logged-in web session
}

const testPassword = "doğru at pil zımba 42"

// signup creates a firm and its owner and completes the first login
// (TOTP enrollment) in the browser.
func (e *env) signup(firm, name, email string) *account {
	e.t.Helper()
	b := e.browser()
	resp, body := b.postForm("/kayit", "/kayit", url.Values{
		"firm": {firm}, "name": {name}, "email": {email}, "password": {testPassword}, "password2": {testPassword},
	})
	if resp.StatusCode != http.StatusSeeOther {
		e.t.Fatalf("signup: %d %s", resp.StatusCode, body)
	}
	a := &account{email: email, password: testPassword, b: b}
	e.firstLogin(a)
	return a
}

// firstLogin logs in with password and enrolls TOTP.
func (e *env) firstLogin(a *account) {
	e.t.Helper()
	resp, body := a.b.postForm("/giris", "/giris", url.Values{"email": {a.email}, "password": {a.password}})
	if resp.StatusCode != http.StatusSeeOther || resp.Header.Get("Location") != "/2fa-kurulum" {
		e.t.Fatalf("login: %d %s %s", resp.StatusCode, resp.Header.Get("Location"), body)
	}
	_, page := a.b.get("/2fa-kurulum")
	a.secret = decodeTOTPSecret(e.t, pageSecret(e.t, page))
	resp, _ = a.b.postForm("/2fa-kurulum", "/2fa-kurulum", url.Values{"code": {e.code(a.secret)}})
	if resp.StatusCode != http.StatusSeeOther {
		e.t.Fatalf("totp enroll: %d", resp.StatusCode)
	}
	u, err := e.st.UserByEmail(a.email)
	if err != nil {
		e.t.Fatal(err)
	}
	a.userID, a.firmID = u.ID, u.FirmID
}

// addTech creates a technician as owner, then logs in as the technician,
// enrolls TOTP and replaces the temporary password.
func (e *env) addTech(owner *account, name, email string) *account {
	e.t.Helper()
	resp, body := owner.b.postForm("/teknisyenler", "/teknisyenler", url.Values{"name": {name}, "email": {email}})
	if resp.StatusCode != http.StatusOK {
		e.t.Fatalf("create tech: %d %s", resp.StatusCode, body)
	}
	a := &account{email: email, password: pageSecret(e.t, body), b: e.browser()}
	e.firstLogin(a)
	resp, _ = a.b.postForm("/parola", "/parola", url.Values{"current": {a.password}, "password": {testPassword}, "password2": {testPassword}})
	if resp.StatusCode != http.StatusOK {
		e.t.Fatalf("change password: %d", resp.StatusCode)
	}
	a.password = testPassword
	return a
}

// --- JSON API ---

func (e *env) api(method, path, token string, body any) (*http.Response, map[string]any) {
	e.t.Helper()
	var rd io.Reader
	if body != nil {
		data, _ := json.Marshal(body)
		rd = bytes.NewReader(data)
	}
	req, _ := http.NewRequest(method, e.ts.URL+path, rd)
	if body != nil {
		req.Header.Set("Content-Type", "application/json")
	}
	if token != "" {
		req.Header.Set("Authorization", "Bearer "+token)
	}
	resp, err := e.ts.Client().Do(req)
	if err != nil {
		e.t.Fatal(err)
	}
	defer resp.Body.Close()
	var out map[string]any
	data, _ := io.ReadAll(resp.Body)
	_ = json.Unmarshal(data, &out)
	return resp, out
}

func (e *env) login(a *account) string {
	e.t.Helper()
	resp, out := e.api("POST", "/api/v1/auth/login", "", map[string]string{"email": a.email, "password": a.password, "totp": e.code(a.secret)})
	if resp.StatusCode != http.StatusOK {
		e.t.Fatalf("api login %s: %d %v", a.email, resp.StatusCode, out)
	}
	return out["access_token"].(string)
}

// --- device keys and proofs ---

type devKey struct {
	k    *ecdsa.PrivateKey
	spki []byte
}

func newDevKey(t *testing.T) devKey {
	t.Helper()
	k, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	spki, _ := x509.MarshalPKIXPublicKey(&k.PublicKey)
	return devKey{k: k, spki: spki}
}

func (d devKey) sign(label string, nonce []byte) string {
	h := sha256.Sum256(ca.PoPMessage(label, nonce, d.spki))
	sig, _ := ecdsa.SignASN1(rand.Reader, d.k, h[:])
	return base64.StdEncoding.EncodeToString(sig)
}

func (d devKey) spkiB64() string { return base64.StdEncoding.EncodeToString(d.spki) }

func b64nonce(t *testing.T, out map[string]any) []byte {
	t.Helper()
	s, _ := out["nonce"].(string)
	n, err := base64.StdEncoding.DecodeString(s)
	if err != nil || len(n) != 32 {
		t.Fatalf("bad nonce %v", out)
	}
	return n
}

func (e *env) techCertNonce(token string) []byte {
	e.t.Helper()
	resp, out := e.api("GET", "/api/v1/tech-cert/nonce", token, nil)
	if resp.StatusCode != http.StatusOK {
		e.t.Fatalf("nonce: %d %v", resp.StatusCode, out)
	}
	return b64nonce(e.t, out)
}

func (e *env) techCert(token string, d devKey) (*http.Response, map[string]any) {
	e.t.Helper()
	n := e.techCertNonce(token)
	return e.api("POST", "/api/v1/tech-cert", token, map[string]string{
		"spki": d.spkiB64(), "nonce": base64.StdEncoding.EncodeToString(n), "signature": d.sign(ca.LabelTechCert, n),
	})
}

// newCode creates an enrollment code in the owner's console.
func (e *env) newCode(owner *account, uses, days string) string {
	e.t.Helper()
	resp, body := owner.b.postForm("/kayit-kodlari", "/kayit-kodlari", url.Values{"label": {"test"}, "uses": {uses}, "days": {days}})
	if resp.StatusCode != http.StatusOK {
		e.t.Fatalf("new code: %d %s", resp.StatusCode, body)
	}
	return pageSecret(e.t, body)
}

func (e *env) enroll(code string, d devKey) (*http.Response, map[string]any) {
	e.t.Helper()
	resp, out := e.api("GET", "/api/v1/devices/enroll/nonce", "", nil)
	if resp.StatusCode != http.StatusOK {
		e.t.Fatalf("enroll nonce: %d", resp.StatusCode)
	}
	n := b64nonce(e.t, out)
	return e.api("POST", "/api/v1/devices/enroll", "", map[string]string{
		"code": code, "spki": d.spkiB64(), "nonce": base64.StdEncoding.EncodeToString(n),
		"signature": d.sign(ca.LabelEnroll, n), "name": "Muhasebe PC",
	})
}
