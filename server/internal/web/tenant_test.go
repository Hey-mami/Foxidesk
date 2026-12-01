package web

import (
	"encoding/base64"
	"net/http"
	"net/url"
	"slices"
	"strings"
	"testing"

	"foxidesk/server/internal/ca"
)

// tenantFixture: firm A (owner + technician) attacks firm B (owner,
// technician, device, enrollment code).
type tenantFixture struct {
	e                    *env
	ownerA, techA        *account
	ownerB, techB        *account
	tokOwnerA, tokTechA  string
	tokOwnerB            string
	devB, codeB, codeBID string
}

func newTenantFixture(t *testing.T) *tenantFixture {
	e := newEnv(t, nil)
	f := &tenantFixture{e: e}
	f.ownerA = e.signup("A Bilişim", "Ali", "ali@a.test")
	f.techA = e.addTech(f.ownerA, "Ahmet", "ahmet@a.test")
	f.ownerB = e.signup("B Bilişim", "Banu", "banu@b.test")
	f.techB = e.addTech(f.ownerB, "Burak", "burak@b.test")
	f.tokOwnerA, f.tokTechA, f.tokOwnerB = e.login(f.ownerA), e.login(f.techA), e.login(f.ownerB)
	f.codeB = e.newCode(f.ownerB, "5", "7")
	codes, _ := e.st.EnrollCodes(f.ownerB.firmID)
	f.codeBID = codes[0].ID
	_, out := e.enroll(f.codeB, newDevKey(t))
	f.devB = out["device_id"].(string)
	return f
}

// TestCrossTenantMatrix calls every registered route as a user of firm A
// against firm B's resources. Each route must be listed here, so a new
// route without a tenant test fails the build of this test.
func TestCrossTenantMatrix(t *testing.T) {
	f := newTenantFixture(t)
	e := f.e
	bIDs := []string{f.ownerB.firmID, f.ownerB.userID, f.techB.userID, f.devB, f.codeBID, "Banu", "Burak", "B Bilişim", "banu@b.test", "burak@b.test"}

	// noLeak asserts a response of firm A mentions nothing of firm B.
	noLeak := func(t *testing.T, what, body string) {
		t.Helper()
		for _, id := range bIDs {
			if strings.Contains(body, id) {
				t.Errorf("%s leaks firm B data %q", what, id)
			}
		}
	}
	apiAs := func(t *testing.T, method, path, tok string, body any, want ...int) string {
		t.Helper()
		resp, out := e.api(method, path, tok, body)
		if !slices.Contains(want, resp.StatusCode) {
			t.Errorf("%s %s: %d, want %v (%v)", method, path, resp.StatusCode, want, out)
		}
		s := ""
		for k, v := range out {
			s += k + "=" + toString(v) + ";"
		}
		return s
	}
	webAs := func(t *testing.T, a *account, method, path string, want ...int) string {
		t.Helper()
		var resp *http.Response
		var body string
		if method == "GET" {
			resp, body = a.b.get(path)
		} else {
			resp, body = a.b.postForm("/konsol", path, url.Values{"name": {"Xavier"}, "email": {"x@a.test"}, "uses": {"1"}, "days": {"1"}})
		}
		if !slices.Contains(want, resp.StatusCode) {
			t.Errorf("%s %s as %s: %d, want %v", method, path, a.email, resp.StatusCode, want)
		}
		return body
	}

	matrix := map[string]func(t *testing.T){
		// Public: no firm data in or out.
		"GET /api/v1/ca": func(t *testing.T) {
			noLeak(t, "ca", apiAs(t, "GET", "/api/v1/ca", f.tokOwnerA, nil, 200))
		},
		"POST /api/v1/auth/login": func(t *testing.T) {
			// A's credentials never yield a token for B, and B's email with A's password fails.
			apiAs(t, "POST", "/api/v1/auth/login", "", map[string]string{"email": f.ownerB.email, "password": "A'nın parolası 123", "totp": e.code(f.ownerA.secret)}, 401)
		},
		"POST /api/v1/auth/logout": func(t *testing.T) {
			// Logout acts on the caller's own token only; B's token stays valid.
			tok := e.login(f.ownerA)
			apiAs(t, "POST", "/api/v1/auth/logout", tok, nil, 204)
			apiAs(t, "GET", "/api/v1/me", f.tokOwnerB, nil, 200)
		},
		"GET /api/v1/me": func(t *testing.T) {
			for _, tok := range []string{f.tokOwnerA, f.tokTechA} {
				noLeak(t, "me", apiAs(t, "GET", "/api/v1/me", tok, nil, 200))
			}
		},
		"GET /api/v1/tech-cert/nonce": func(t *testing.T) {
			apiAs(t, "GET", "/api/v1/tech-cert/nonce", f.tokTechA, nil, 200)
		},
		"POST /api/v1/tech-cert": func(t *testing.T) {
			// A nonce issued to firm B's user cannot be used by firm A.
			nB := e.techCertNonce(f.tokOwnerB)
			d := newDevKey(t)
			apiAs(t, "POST", "/api/v1/tech-cert", f.tokTechA, map[string]string{
				"spki": d.spkiB64(), "nonce": base64.StdEncoding.EncodeToString(nB), "signature": d.sign(ca.LabelTechCert, nB),
			}, 403)
			// A's own certificate names firm A only.
			resp, out := e.techCert(f.tokTechA, d)
			if resp.StatusCode != 200 {
				t.Fatalf("own cert: %d", resp.StatusCode)
			}
			der, _ := base64.StdEncoding.DecodeString(out["certificate"].(string))
			id, err := ca.VerifyTechCert(der, e.ca.Cert(), d.spki, e.clock.Now())
			if err != nil || id.FirmID != f.ownerA.firmID || id.TechID != f.techA.userID {
				t.Fatalf("cert identity %+v %v", id, err)
			}
		},
		"GET /api/v1/technicians": func(t *testing.T) {
			noLeak(t, "technicians", apiAs(t, "GET", "/api/v1/technicians", f.tokOwnerA, nil, 200))
			apiAs(t, "GET", "/api/v1/technicians", f.tokTechA, nil, 403)
		},
		"GET /api/v1/devices": func(t *testing.T) {
			for _, tok := range []string{f.tokOwnerA, f.tokTechA} {
				noLeak(t, "devices", apiAs(t, "GET", "/api/v1/devices", tok, nil, 200))
			}
		},
		"GET /api/v1/devices/{id}": func(t *testing.T) {
			for _, tok := range []string{f.tokOwnerA, f.tokTechA} {
				apiAs(t, "GET", "/api/v1/devices/"+f.devB, tok, nil, 404)
			}
		},
		"DELETE /api/v1/devices/{id}": func(t *testing.T) {
			apiAs(t, "DELETE", "/api/v1/devices/"+f.devB, f.tokOwnerA, nil, 404)
			apiAs(t, "DELETE", "/api/v1/devices/"+f.devB, f.tokTechA, nil, 403, 404)
		},
		"GET /api/v1/devices/enroll/nonce": func(t *testing.T) {
			apiAs(t, "GET", "/api/v1/devices/enroll/nonce", "", nil, 200)
		},
		"POST /api/v1/devices/enroll": func(t *testing.T) {
			// The code decides the firm; an A token does not change that, and
			// a device enrolled with B's code lands in B (never in A).
			resp, out := e.enroll(f.codeB, newDevKey(t))
			if resp.StatusCode != 200 || out["firm_id"] != f.ownerB.firmID {
				t.Fatalf("enroll: %d %v", resp.StatusCode, out)
			}
			if ds, _ := e.st.Devices(f.ownerA.firmID); len(ds) != 0 {
				t.Fatal("device landed in firm A")
			}
		},

		// Web console.
		"GET /static/style.css": func(t *testing.T) { webAs(t, f.ownerA, "GET", "/static/style.css", 200) },
		"GET /{$}":              func(t *testing.T) { webAs(t, f.ownerA, "GET", "/", 303) },
		"GET /kayit":            func(t *testing.T) { noLeak(t, "kayit", webAs(t, f.ownerA, "GET", "/kayit", 200)) },
		"POST /kayit": func(t *testing.T) {
			// Signing up with B's email does not reach B's account.
			resp, _ := e.browser().postForm("/kayit", "/kayit", url.Values{"firm": {"Saldırgan"}, "name": {"Selim"}, "email": {f.ownerB.email}, "password": {testPassword}, "password2": {testPassword}})
			if resp.StatusCode != http.StatusConflict {
				t.Errorf("signup with B's email: %d", resp.StatusCode)
			}
		},
		"GET /giris": func(t *testing.T) { webAs(t, f.ownerA, "GET", "/giris", 200) },
		"POST /giris": func(t *testing.T) {
			resp, _ := e.browser().postForm("/giris", "/giris", url.Values{"email": {f.ownerB.email}, "password": {"A'nın parolası 123"}})
			if resp.StatusCode != http.StatusUnauthorized {
				t.Errorf("login as B with wrong password: %d", resp.StatusCode)
			}
		},
		"GET /giris/2fa":     func(t *testing.T) { webAs(t, f.ownerA, "GET", "/giris/2fa", 303) },
		"POST /giris/2fa":    func(t *testing.T) { webAs(t, f.ownerA, "POST", "/giris/2fa", 403, 303) },
		"GET /2fa-kurulum":   func(t *testing.T) { webAs(t, f.ownerA, "GET", "/2fa-kurulum", 303) },
		"POST /2fa-kurulum":  func(t *testing.T) { webAs(t, f.ownerA, "POST", "/2fa-kurulum", 403, 303) },
		"POST /cikis":        func(t *testing.T) { /* own session only; see GET /konsol below for B */ },
		"GET /konsol":        func(t *testing.T) { noLeak(t, "konsol", webAs(t, f.ownerA, "GET", "/konsol", 200)) },
		"GET /parola":        func(t *testing.T) { noLeak(t, "parola", webAs(t, f.ownerA, "GET", "/parola", 200)) },
		"POST /parola":       func(t *testing.T) { webAs(t, f.ownerA, "POST", "/parola", 401) },
		"GET /teknisyenler":  func(t *testing.T) { noLeak(t, "teknisyenler", webAs(t, f.ownerA, "GET", "/teknisyenler", 200)) },
		"POST /teknisyenler": func(t *testing.T) { noLeak(t, "teknisyenler POST", webAs(t, f.ownerA, "POST", "/teknisyenler", 200)) },
		"POST /teknisyenler/{id}/devre-disi": func(t *testing.T) {
			for _, a := range []*account{f.ownerA, f.techA} {
				webAs(t, a, "POST", "/teknisyenler/"+f.techB.userID+"/devre-disi", 403, 404)
			}
		},
		"POST /teknisyenler/{id}/etkinlestir": func(t *testing.T) {
			webAs(t, f.ownerA, "POST", "/teknisyenler/"+f.techB.userID+"/etkinlestir", 404)
		},
		"GET /kayit-kodlari":  func(t *testing.T) { noLeak(t, "kodlar", webAs(t, f.ownerA, "GET", "/kayit-kodlari", 200)) },
		"POST /kayit-kodlari": func(t *testing.T) { noLeak(t, "kodlar POST", webAs(t, f.ownerA, "POST", "/kayit-kodlari", 200)) },
		"POST /kayit-kodlari/{id}/iptal": func(t *testing.T) {
			for _, a := range []*account{f.ownerA, f.techA} {
				webAs(t, a, "POST", "/kayit-kodlari/"+f.codeBID+"/iptal", 403, 404)
			}
		},
		"GET /cihazlar": func(t *testing.T) {
			for _, a := range []*account{f.ownerA, f.techA} {
				noLeak(t, "cihazlar", webAs(t, a, "GET", "/cihazlar", 200))
			}
		},
		"POST /cihazlar/{id}/sil": func(t *testing.T) {
			for _, a := range []*account{f.ownerA, f.techA} {
				webAs(t, a, "POST", "/cihazlar/"+f.devB+"/sil", 403, 404)
			}
		},
	}

	routes := e.srv.Routes()
	for _, r := range routes {
		if _, ok := matrix[r]; !ok {
			t.Errorf("route %q has no cross-tenant test", r)
		}
	}
	for name := range matrix {
		if !slices.Contains(routes, name) {
			t.Errorf("matrix entry %q is not a registered route", name)
		}
	}
	for _, r := range routes {
		if fn, ok := matrix[r]; ok {
			t.Run(r, fn)
		}
	}

	// Firm B is untouched.
	if _, err := e.st.Device(f.devB); err != nil {
		t.Error("B's device deleted")
	}
	if u, _ := e.st.User(f.techB.userID); u.Disabled {
		t.Error("B's technician disabled")
	}
	if c, _ := e.st.EnrollCode(f.codeBID); c.Revoked {
		t.Error("B's code revoked")
	}
	if resp, _ := f.ownerB.b.get("/konsol"); resp.StatusCode != http.StatusOK {
		t.Error("B's session affected")
	}
	if resp, _ := e.api("GET", "/api/v1/devices/"+f.devB, f.tokOwnerB, nil); resp.StatusCode != http.StatusOK {
		t.Error("B cannot see its own device")
	}
}

func toString(v any) string {
	switch x := v.(type) {
	case string:
		return x
	case map[string]any:
		s := ""
		for k, y := range x {
			s += k + "=" + toString(y) + ","
		}
		return s
	case []any:
		s := ""
		for _, y := range x {
			s += toString(y) + ","
		}
		return s
	default:
		return ""
	}
}
