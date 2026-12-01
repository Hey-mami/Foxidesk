package web

import (
	"net/http"
	"net/url"
	"strings"
	"testing"
	"time"

	"foxidesk/server/internal/auth"
	"foxidesk/server/internal/store"
)

func TestSignupTOTPEnrollLoginFlow(t *testing.T) {
	e := newEnv(t, nil)
	b := e.browser()

	// Security headers on every page.
	resp, _ := b.get("/giris")
	h := resp.Header
	for k, want := range map[string]string{
		"X-Content-Type-Options":    "nosniff",
		"Referrer-Policy":           "no-referrer",
		"X-Frame-Options":           "DENY",
		"Strict-Transport-Security": "max-age=63072000; includeSubDomains",
		"Cache-Control":             "no-store",
	} {
		if h.Get(k) != want {
			t.Errorf("%s = %q, want %q", k, h.Get(k), want)
		}
	}
	csp := h.Get("Content-Security-Policy")
	if !strings.Contains(csp, "frame-ancestors 'none'") || !strings.Contains(csp, "default-src 'none'") || strings.Contains(csp, "unsafe-inline") {
		t.Errorf("CSP %q", csp)
	}

	// Signup.
	resp, _ = b.postForm("/kayit", "/kayit", url.Values{
		"firm": {"Örnek Bilişim Ltd."}, "name": {"Ayşe Kaya"}, "email": {"Ayse@Example.com"},
		"password": {testPassword}, "password2": {testPassword},
	})
	wantRedirect(t, resp, "/giris?m=kayit")
	u, err := e.st.UserByEmail("ayse@example.com")
	if err != nil || u.Role != store.RoleOwner || u.TOTPEnabled || u.Password.Iter != 1000 {
		t.Fatalf("owner after signup: %+v %v", u, err)
	}
	f, _ := e.st.Firm(u.FirmID)
	if f.Name != "Örnek Bilişim Ltd." || f.Verified || f.Status != store.FirmActive {
		t.Fatalf("firm %+v", f)
	}

	// Without TOTP the console is not reachable: password → enrollment.
	resp, _ = b.postForm("/giris", "/giris", url.Values{"email": {"ayse@example.com"}, "password": {testPassword}})
	wantRedirect(t, resp, "/2fa-kurulum")
	preCookie := cookieFrom(resp, sessionCookie)
	if preCookie == nil || !preCookie.HttpOnly || !preCookie.Secure || preCookie.SameSite != http.SameSiteStrictMode || preCookie.Path != "/" {
		t.Fatalf("session cookie attributes: %+v", preCookie)
	}
	resp, _ = b.get("/konsol")
	wantRedirect(t, resp, "/giris?m=zaman")

	_, page := b.get("/2fa-kurulum")
	if !strings.Contains(page, "otpauth://totp/FoxiDesk:ayse@example.com?") {
		t.Fatal("otpauth URI not shown")
	}
	secret := decodeTOTPSecret(t, pageSecret(t, page))
	resp, body := b.postForm("/2fa-kurulum", "/2fa-kurulum", url.Values{"code": {"000000"}})
	if resp.StatusCode != http.StatusUnauthorized || !strings.Contains(body, "Kod hatalı") {
		t.Fatalf("wrong enrollment code: %d", resp.StatusCode)
	}
	resp, _ = b.postForm("/2fa-kurulum", "/2fa-kurulum", url.Values{"code": {e.code(secret)}})
	wantRedirect(t, resp, "/konsol")
	full := cookieFrom(resp, sessionCookie)
	if full == nil || full.Value == preCookie.Value {
		t.Fatal("session token not rotated after 2FA")
	}
	_, page = b.get("/konsol")
	if !strings.Contains(page, "Örnek Bilişim Ltd.") || !strings.Contains(page, "Doğrulanmamış firma") {
		t.Fatal("dashboard content")
	}
	if u, _ := e.st.User(u.ID); !u.TOTPEnabled || string(u.TOTPSecret) != string(secret) {
		t.Fatal("TOTP not stored")
	}

	// Logout, then a normal login asks for the TOTP code.
	resp, _ = b.postForm("/konsol", "/cikis", nil)
	wantRedirect(t, resp, "/giris?m=cikis")
	resp, _ = b.get("/konsol")
	wantRedirect(t, resp, "/giris?m=zaman")

	resp, _ = b.postForm("/giris", "/giris", url.Values{"email": {"ayse@example.com"}, "password": {testPassword}})
	wantRedirect(t, resp, "/giris/2fa")
	resp, _ = b.postForm("/giris/2fa", "/giris/2fa", url.Values{"code": {e.code(secret)}})
	wantRedirect(t, resp, "/konsol")
	resp, _ = b.get("/konsol")
	if resp.StatusCode != http.StatusOK {
		t.Fatal("console after login")
	}
}

func cookieFrom(resp *http.Response, name string) *http.Cookie {
	for _, c := range resp.Cookies() {
		if c.Name == name {
			return c
		}
	}
	return nil
}

func TestWrongAndReplayedTOTP(t *testing.T) {
	// Account lockout is tested separately; here it must not interfere.
	e := newEnv(t, func(c *Config) { c.Lockout.FreeFailures = 100 })
	a := e.signup("A Ltd", "Ali", "ali@a.test")

	// API: wrong code.
	resp, out := e.api("POST", "/api/v1/auth/login", "", map[string]string{"email": a.email, "password": a.password, "totp": "123456"})
	if resp.StatusCode != http.StatusUnauthorized || out["error"] != "invalid_credentials" {
		t.Fatalf("wrong totp: %d %v", resp.StatusCode, out)
	}
	// API: a code works once…
	code := e.code(a.secret)
	resp, _ = e.api("POST", "/api/v1/auth/login", "", map[string]string{"email": a.email, "password": a.password, "totp": code})
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("first use: %d", resp.StatusCode)
	}
	// …and never again, even 20 s later inside the same window.
	e.clock.Advance(20 * time.Second)
	resp, out = e.api("POST", "/api/v1/auth/login", "", map[string]string{"email": a.email, "password": a.password, "totp": code})
	if resp.StatusCode != http.StatusUnauthorized {
		t.Fatalf("replayed totp: %d %v", resp.StatusCode, out)
	}
	// Web: the same replayed code is refused too.
	b := e.browser()
	resp, _ = b.postForm("/giris", "/giris", url.Values{"email": {a.email}, "password": {a.password}})
	wantRedirect(t, resp, "/giris/2fa")
	resp, _ = b.postForm("/giris/2fa", "/giris/2fa", url.Values{"code": {code}})
	if resp.StatusCode != http.StatusUnauthorized {
		t.Fatalf("web replay: %d", resp.StatusCode)
	}
	// Five wrong codes drop the pre-auth session.
	for range 4 {
		b.postForm("/giris/2fa", "/giris/2fa", url.Values{"code": {"000000"}})
	}
	resp, _ = b.get("/giris/2fa")
	wantRedirect(t, resp, "/giris?m=zaman")
}

func TestLockoutAndIPLimit(t *testing.T) {
	e := newEnv(t, nil)
	a := e.signup("A Ltd", "Ali", "ali@a.test")
	try := func(email, pw string) (int, string) {
		resp, out := e.api("POST", "/api/v1/auth/login", "", map[string]string{"email": email, "password": pw, "totp": e.code(a.secret)})
		s, _ := out["error"].(string)
		return resp.StatusCode, s
	}
	for i := range 5 {
		if st, _ := try(a.email, "yanlış parola 123456"); st != http.StatusUnauthorized {
			t.Fatalf("failure %d: %d", i, st)
		}
	}
	// Locked now: even the right password is refused, with Retry-After.
	if st, code := try(a.email, a.password); st != http.StatusTooManyRequests || code != "locked" {
		t.Fatalf("locked: %d %s", st, code)
	}
	// Web shows the same lockout.
	b := e.browser()
	resp, body := b.postForm("/giris", "/giris", url.Values{"email": {a.email}, "password": {a.password}})
	if resp.StatusCode != http.StatusTooManyRequests || !strings.Contains(body, "kilitli") {
		t.Fatalf("web lockout: %d", resp.StatusCode)
	}
	// Increasing delay: after the first lockout ends, one more failure locks for 2 min.
	e.clock.Advance(2 * time.Minute)
	if st, _ := try(a.email, "yanlış parola 123456"); st != http.StatusUnauthorized {
		t.Fatal("after lockout")
	}
	e.clock.Advance(60 * time.Second) // try() also advances 30 s
	if st, code := try(a.email, a.password); st != http.StatusTooManyRequests || code != "locked" {
		t.Fatalf("second lockout should be longer: %d %s", st, code)
	}
	e.clock.Advance(2 * time.Minute)
	if st, code := try(a.email, a.password); st != http.StatusOK {
		t.Fatalf("after second lockout: %d %s", st, code)
	}

	// Unknown emails lock the same way (no account enumeration).
	for range 5 {
		try("yok@a.test", "yanlış parola 123456")
	}
	if st, code := try("yok@a.test", "yanlış parola 123456"); st != http.StatusTooManyRequests || code != "locked" {
		t.Fatalf("unknown email lockout: %d %s", st, code)
	}

	// Per-IP limit.
	e2 := newEnv(t, func(c *Config) { c.LoginPerIP = 3 })
	for i := range 3 {
		resp, _ := e2.api("POST", "/api/v1/auth/login", "", map[string]string{"email": "x@a.test", "password": "p", "totp": "1"})
		if resp.StatusCode != http.StatusUnauthorized {
			t.Fatalf("attempt %d: %d", i, resp.StatusCode)
		}
	}
	resp, out := e2.api("POST", "/api/v1/auth/login", "", map[string]string{"email": "z@a.test", "password": "p", "totp": "1"})
	if resp.StatusCode != http.StatusTooManyRequests || out["error"] != "rate_limited" {
		t.Fatalf("IP limit: %d %v", resp.StatusCode, out)
	}
}

func TestCSRFRequired(t *testing.T) {
	e := newEnv(t, nil)
	a := e.signup("A Ltd", "Ali", "ali@a.test")
	other := e.signup("B Ltd", "Banu", "banu@b.test")
	otherToken := other.b.csrf("/konsol")

	anon := e.browser()
	anon.get("/giris") // has the pre-session cookie, but sends no token
	for _, tc := range []struct {
		name string
		b    *browser
		path string
		form url.Values
	}{
		{"signup", anon, "/kayit", url.Values{"firm": {"X"}, "name": {"X"}, "email": {"x@x.test"}, "password": {testPassword}, "password2": {testPassword}}},
		{"login", anon, "/giris", url.Values{"email": {a.email}, "password": {a.password}}},
		{"create tech", a.b, "/teknisyenler", url.Values{"name": {"T"}, "email": {"t@a.test"}}},
		{"create code", a.b, "/kayit-kodlari", url.Values{"uses": {"1"}, "days": {"1"}}},
		{"password", a.b, "/parola", url.Values{"current": {a.password}, "password": {"yeni parola 12345"}, "password2": {"yeni parola 12345"}}},
		{"logout", a.b, "/cikis", nil},
	} {
		for _, token := range []string{"", otherToken, "x"} {
			f := url.Values{}
			for k, v := range tc.form {
				f[k] = v
			}
			if token != "" {
				f.Set("csrf", token)
			}
			resp, _ := tc.b.post(tc.path, f)
			if resp.StatusCode != http.StatusForbidden {
				t.Errorf("%s with csrf %q: %d, want 403", tc.name, token, resp.StatusCode)
			}
		}
	}
	if users, _ := e.st.Users(a.firmID); len(users) != 1 {
		t.Fatal("technician created without CSRF token")
	}
	if resp, _ := a.b.get("/konsol"); resp.StatusCode != http.StatusOK {
		t.Fatal("logout happened without CSRF token")
	}
}

func TestSessionExpiry(t *testing.T) {
	e := newEnv(t, nil)
	a := e.signup("A Ltd", "Ali", "ali@a.test")

	// Idle: 29 min of use keeps the session alive, 30 min of silence ends it.
	for range 3 {
		e.clock.Advance(29 * time.Minute)
		if resp, _ := a.b.get("/konsol"); resp.StatusCode != http.StatusOK {
			t.Fatal("session expired while in use")
		}
	}
	e.clock.Advance(30 * time.Minute)
	resp, _ := a.b.get("/konsol")
	wantRedirect(t, resp, "/giris?m=zaman")

	// Absolute: 12 h even if used every 20 min.
	b := e.browser()
	resp, _ = b.postForm("/giris", "/giris", url.Values{"email": {a.email}, "password": {a.password}})
	wantRedirect(t, resp, "/giris/2fa")
	resp, _ = b.postForm("/giris/2fa", "/giris/2fa", url.Values{"code": {e.code(a.secret)}})
	wantRedirect(t, resp, "/konsol")
	expired := false
	for i := 0; i < 40 && !expired; i++ {
		e.clock.Advance(20 * time.Minute)
		resp, _ = b.get("/konsol")
		expired = resp.StatusCode != http.StatusOK
		if expired && i < 34 {
			t.Fatalf("expired early after %d min", (i+1)*20)
		}
	}
	if !expired {
		t.Fatal("absolute lifetime not enforced")
	}

	// Pre-auth session: 10 minutes to enter the code.
	b2 := e.browser()
	b2.postForm("/giris", "/giris", url.Values{"email": {a.email}, "password": {a.password}})
	e.clock.Advance(10 * time.Minute)
	resp, _ = b2.get("/giris/2fa")
	wantRedirect(t, resp, "/giris?m=zaman")

	// API token: 15 minutes, no idle refresh.
	tok := e.login(a)
	e.clock.Advance(14 * time.Minute)
	if resp, _ := e.api("GET", "/api/v1/me", tok, nil); resp.StatusCode != http.StatusOK {
		t.Fatal("token expired early")
	}
	e.clock.Advance(time.Minute)
	if resp, _ := e.api("GET", "/api/v1/me", tok, nil); resp.StatusCode != http.StatusUnauthorized {
		t.Fatal("token not expired after 15 min")
	}
	// A web cookie value is never accepted as a bearer token and vice versa.
	webTok := ""
	for _, c := range a.b.c.Jar.Cookies(mustURL(e.ts.URL)) {
		if c.Name == sessionCookie {
			webTok = c.Value
		}
	}
	if resp, _ := e.api("GET", "/api/v1/me", webTok, nil); resp.StatusCode != http.StatusUnauthorized {
		t.Fatal("web session accepted as API token")
	}
}

func mustURL(s string) *url.URL {
	u, _ := url.Parse(s)
	return u
}

func TestAPILoginRequirements(t *testing.T) {
	e := newEnv(t, nil)
	a := e.signup("A Ltd", "Ali", "ali@a.test")

	// Owner-created technician: TOTP not enrolled yet.
	_, body := a.b.postForm("/teknisyenler", "/teknisyenler", url.Values{"name": {"Tekin"}, "email": {"tekin@a.test"}})
	temp := pageSecret(t, body)
	resp, out := e.api("POST", "/api/v1/auth/login", "", map[string]string{"email": "tekin@a.test", "password": temp, "totp": "000000"})
	if resp.StatusCode != http.StatusForbidden || out["error"] != "totp_enrollment_required" {
		t.Fatalf("un-enrolled: %d %v", resp.StatusCode, out)
	}
	// After TOTP enrollment but before replacing the temporary password.
	tech := &account{email: "tekin@a.test", password: temp, b: e.browser()}
	e.firstLogin(tech)
	resp, _ = tech.b.get("/konsol")
	wantRedirect(t, resp, "/parola")
	resp, out = e.api("POST", "/api/v1/auth/login", "", map[string]string{"email": tech.email, "password": temp, "totp": e.code(tech.secret)})
	if resp.StatusCode != http.StatusForbidden || out["error"] != "password_change_required" {
		t.Fatalf("temp password: %d %v", resp.StatusCode, out)
	}

	// Strict JSON.
	for name, raw := range map[string]string{
		"unknown field": `{"email":"a","password":"b","totp":"1","admin":true}`,
		"trailing":      `{"email":"a","password":"b","totp":"1"} {}`,
		"not object":    `[]`,
	} {
		req, _ := http.NewRequest("POST", e.ts.URL+"/api/v1/auth/login", strings.NewReader(raw))
		req.Header.Set("Content-Type", "application/json")
		resp, err := e.ts.Client().Do(req)
		if err != nil {
			t.Fatal(err)
		}
		resp.Body.Close()
		if resp.StatusCode != http.StatusBadRequest {
			t.Errorf("%s: %d", name, resp.StatusCode)
		}
	}
	req, _ := http.NewRequest("POST", e.ts.URL+"/api/v1/auth/login", strings.NewReader(`{}`))
	req.Header.Set("Content-Type", "text/plain")
	if resp, _ := e.ts.Client().Do(req); resp.StatusCode != http.StatusBadRequest {
		t.Error("non-JSON content type accepted")
	}

	// Logout revokes the token.
	tok := e.login(a)
	if resp, _ := e.api("POST", "/api/v1/auth/logout", tok, nil); resp.StatusCode != http.StatusNoContent {
		t.Fatal("logout")
	}
	if resp, _ := e.api("GET", "/api/v1/me", tok, nil); resp.StatusCode != http.StatusUnauthorized {
		t.Fatal("token valid after logout")
	}
}

func TestDisableRevokesAccess(t *testing.T) {
	e := newEnv(t, nil)
	owner := e.signup("A Ltd", "Ali", "ali@a.test")
	tech := e.addTech(owner, "Tekin", "tekin@a.test")
	tok := e.login(tech)

	resp, _ := owner.b.postForm("/teknisyenler", "/teknisyenler/"+tech.userID+"/devre-disi", nil)
	wantRedirect(t, resp, "/teknisyenler")
	if resp, _ := e.api("GET", "/api/v1/me", tok, nil); resp.StatusCode != http.StatusUnauthorized {
		t.Fatal("disabled technician's token still valid")
	}
	if resp, _ := tech.b.get("/konsol"); resp.StatusCode != http.StatusSeeOther {
		t.Fatal("disabled technician's web session still valid")
	}
	resp, out := e.api("POST", "/api/v1/auth/login", "", map[string]string{"email": tech.email, "password": tech.password, "totp": e.code(tech.secret)})
	if resp.StatusCode != http.StatusForbidden || out["error"] != "account_disabled" {
		t.Fatalf("disabled login: %d %v", resp.StatusCode, out)
	}
	// The owner cannot be disabled (not even by themselves).
	resp, _ = owner.b.postForm("/teknisyenler", "/teknisyenler/"+owner.userID+"/devre-disi", nil)
	if resp.StatusCode != http.StatusForbidden {
		t.Fatalf("owner disabled: %d", resp.StatusCode)
	}
	// Re-enable.
	owner.b.postForm("/teknisyenler", "/teknisyenler/"+tech.userID+"/etkinlestir", nil)
	e.login(tech)
}

func TestTechnicianCannotUseOwnerPages(t *testing.T) {
	e := newEnv(t, nil)
	owner := e.signup("A Ltd", "Ali", "ali@a.test")
	tech := e.addTech(owner, "Tekin", "tekin@a.test")
	tok := e.login(tech)
	for _, p := range []string{"/teknisyenler", "/kayit-kodlari"} {
		if resp, _ := tech.b.get(p); resp.StatusCode != http.StatusForbidden {
			t.Errorf("GET %s as technician: %d", p, resp.StatusCode)
		}
	}
	csrf := tech.b.csrf("/konsol")
	for _, p := range []string{"/teknisyenler", "/kayit-kodlari", "/teknisyenler/" + owner.userID + "/devre-disi"} {
		if resp, _ := tech.b.post(p, url.Values{"csrf": {csrf}, "name": {"X"}, "email": {"x@a.test"}, "uses": {"1"}, "days": {"1"}}); resp.StatusCode != http.StatusForbidden {
			t.Errorf("POST %s as technician: %d", p, resp.StatusCode)
		}
	}
	if resp, _ := e.api("GET", "/api/v1/technicians", tok, nil); resp.StatusCode != http.StatusForbidden {
		t.Error("technician list via API")
	}
	// Technicians may see the device list.
	if resp, _ := tech.b.get("/cihazlar"); resp.StatusCode != http.StatusOK {
		t.Error("technician device list")
	}
}

func TestPasswordChange(t *testing.T) {
	e := newEnv(t, nil)
	a := e.signup("A Ltd", "Ali", "ali@a.test")
	tok := e.login(a)
	other := e.browser()
	other.postForm("/giris", "/giris", url.Values{"email": {a.email}, "password": {a.password}})
	other.postForm("/giris/2fa", "/giris/2fa", url.Values{"code": {e.code(a.secret)}})

	resp, _ := a.b.postForm("/parola", "/parola", url.Values{"current": {"yanlış"}, "password": {"yeni bir parola 1"}, "password2": {"yeni bir parola 1"}})
	if resp.StatusCode != http.StatusUnauthorized {
		t.Fatal("wrong current password accepted")
	}
	resp, _ = a.b.postForm("/parola", "/parola", url.Values{"current": {a.password}, "password": {"kısa"}, "password2": {"kısa"}})
	if resp.StatusCode != http.StatusBadRequest {
		t.Fatal("short password accepted")
	}
	resp, _ = a.b.postForm("/parola", "/parola", url.Values{"current": {a.password}, "password": {"yeni bir parola 1"}, "password2": {"yeni bir parola 1"}})
	if resp.StatusCode != http.StatusOK {
		t.Fatal("password change")
	}
	if resp, _ := a.b.get("/konsol"); resp.StatusCode != http.StatusOK {
		t.Fatal("current session lost")
	}
	if resp, _ := other.get("/konsol"); resp.StatusCode == http.StatusOK {
		t.Fatal("other session kept after password change")
	}
	if resp, _ := e.api("GET", "/api/v1/me", tok, nil); resp.StatusCode != http.StatusUnauthorized {
		t.Fatal("API token kept after password change")
	}
	a.password = "yeni bir parola 1"
	e.login(a)
}

func TestSignupValidation(t *testing.T) {
	e := newEnv(t, nil)
	e.signup("A Ltd", "Ali", "ali@a.test")
	b := e.browser()
	base := url.Values{"firm": {"B Ltd"}, "name": {"Banu"}, "email": {"banu@b.test"}, "password": {testPassword}, "password2": {testPassword}}
	for name, mod := range map[string]func(url.Values){
		"duplicate email": func(v url.Values) { v.Set("email", "ALI@a.test") },
		"bad email":       func(v url.Values) { v.Set("email", "banu at b") },
		"mismatch":        func(v url.Values) { v.Set("password2", "başka parola 123") },
		"short":           func(v url.Values) { v.Set("password", "kısa"); v.Set("password2", "kısa") },
		"bidi in name":    func(v url.Values) { v.Set("name", "Ali\u202eİlay") },
		"control in firm": func(v url.Values) { v.Set("firm", "B\x00Ltd") },
	} {
		v := url.Values{}
		for k, x := range base {
			v[k] = x
		}
		mod(v)
		resp, _ := b.postForm("/kayit", "/kayit", v)
		if resp.StatusCode < 400 {
			t.Errorf("%s accepted: %d", name, resp.StatusCode)
		}
	}
	firms, _ := e.st.Firms()
	if len(firms) != 1 {
		t.Fatalf("%d firms", len(firms))
	}
}

func TestLogsContainNoSecrets(t *testing.T) {
	e := newEnv(t, nil)
	owner := e.signup("A Ltd", "Ali", "ali@a.test")
	_, body := owner.b.postForm("/teknisyenler", "/teknisyenler", url.Values{"name": {"Tekin"}, "email": {"tekin@a.test"}})
	temp := pageSecret(t, body)
	tok := e.login(owner)
	code := e.newCode(owner, "1", "1")
	e.enroll(code, newDevKey(t))
	e.techCert(tok, newDevKey(t))
	e.api("POST", "/api/v1/auth/login", "", map[string]string{"email": owner.email, "password": "yanlış parola 123", "totp": "123456"})

	logs := e.logs.String()
	if !strings.Contains(logs, `"msg":"login_ok"`) || !strings.Contains(logs, `"msg":"tech_cert_issued"`) {
		t.Fatal("expected events missing")
	}
	norm, _ := normalizeEnrollCode(code)
	for name, secret := range map[string]string{
		"password":      testPassword,
		"wrong pw":      "yanlış parola 123",
		"temp password": temp,
		"access token":  tok,
		"totp secret":   strings.ReplaceAll(auth.TOTPSecretText(owner.secret), " ", ""),
		"enroll code":   code,
		"enroll norm":   norm,
		"email":         owner.email,
	} {
		if strings.Contains(logs, secret) {
			t.Errorf("%s appears in logs", name)
		}
	}
}
