package auth

import (
	"crypto/sha1"
	"crypto/sha256"
	"crypto/sha512"
	"errors"
	"hash"
	"net/netip"
	"net/url"
	"strings"
	"testing"
	"time"
)

// RFC 6238 Appendix B: 8-digit codes, seeds are ASCII "1234567890" repeated
// to 20 (SHA-1), 32 (SHA-256) and 64 (SHA-512) bytes.
func TestTOTPRFC6238Vectors(t *testing.T) {
	seed := func(n int) []byte { return []byte(strings.Repeat("1234567890", 7)[:n]) }
	algs := []struct {
		name string
		h    func() hash.Hash
		key  []byte
	}{
		{"SHA1", sha1.New, seed(20)},
		{"SHA256", sha256.New, seed(32)},
		{"SHA512", sha512.New, seed(64)},
	}
	vectors := []struct {
		t    int64
		want [3]string
	}{
		{59, [3]string{"94287082", "46119246", "90693936"}},
		{1111111109, [3]string{"07081804", "68084774", "25091201"}},
		{1111111111, [3]string{"14050471", "67062674", "99943326"}},
		{1234567890, [3]string{"89005924", "91819424", "93441116"}},
		{2000000000, [3]string{"69279037", "90698825", "38618901"}},
		{20000000000, [3]string{"65353130", "77737706", "47863826"}},
	}
	for _, v := range vectors {
		for i, a := range algs {
			step := TOTPStep(time.Unix(v.t, 0))
			if got := HOTP(a.key, uint64(step), 8, a.h); got != v.want[i] {
				t.Errorf("T=%d %s: got %s want %s", v.t, a.name, got, v.want[i])
			}
		}
		// The production 6-digit SHA-1 code is the last 6 digits.
		if got := TOTPCode(seed(20), time.Unix(v.t, 0)); got != v.want[0][2:] {
			t.Errorf("T=%d TOTPCode: got %s want %s", v.t, got, v.want[0][2:])
		}
	}
}

func TestVerifyTOTPWindowAndReplay(t *testing.T) {
	secret := []byte("12345678901234567890")
	now := time.Unix(1234567890, 0)
	step := TOTPStep(now)
	code := func(s int64) string { return TOTPCode(secret, time.Unix(s*TOTPPeriod, 0)) }

	for _, d := range []int64{-1, 0, 1} {
		got, ok := VerifyTOTP(secret, code(step+d), now, 0)
		if !ok || got != step+d {
			t.Errorf("offset %d: ok=%v step=%d", d, ok, got)
		}
	}
	for _, d := range []int64{-2, 2} {
		if _, ok := VerifyTOTP(secret, code(step+d), now, 0); ok {
			t.Errorf("offset %d accepted", d)
		}
	}
	// Replay: the same code with lastStep = its step is refused, also later in the window.
	if _, ok := VerifyTOTP(secret, code(step), now, step); ok {
		t.Fatal("replayed code accepted")
	}
	if _, ok := VerifyTOTP(secret, code(step), now.Add(29*time.Second), step); ok {
		t.Fatal("replayed code accepted later in window")
	}
	// An older code after a newer one was used is refused too.
	if _, ok := VerifyTOTP(secret, code(step-1), now, step); ok {
		t.Fatal("older code accepted after newer one")
	}
	if _, ok := VerifyTOTP(secret, " "+code(step)[:3]+" "+code(step)[3:], now, 0); !ok {
		t.Fatal("code with spaces refused")
	}
	for _, bad := range []string{"", "12345", "1234567", "12a456", "１２３４５６"} {
		if _, ok := VerifyTOTP(secret, bad, now, 0); ok {
			t.Errorf("%q accepted", bad)
		}
	}
}

func TestTOTPURI(t *testing.T) {
	secret := []byte("12345678901234567890")
	u, err := url.Parse(TOTPURI("FoxiDesk", "ali@example.com", secret))
	if err != nil {
		t.Fatal(err)
	}
	q := u.Query()
	if u.Scheme != "otpauth" || u.Host != "totp" || q.Get("secret") != "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ" ||
		q.Get("issuer") != "FoxiDesk" || q.Get("digits") != "6" || q.Get("period") != "30" || q.Get("algorithm") != "SHA1" {
		t.Fatalf("bad uri %s", u)
	}
	if u.Path != "/FoxiDesk:ali@example.com" {
		t.Fatalf("label %q", u.Path)
	}
	if got := TOTPSecretText(secret); got != "GEZD GNBV GY3T QOJQ GEZD GNBV GY3T QOJQ" {
		t.Fatalf("secret text %q", got)
	}
}

func TestPasswordHashing(t *testing.T) {
	h, err := HashPassword("doğru-at-pil-zımba", 1000)
	if err != nil {
		t.Fatal(err)
	}
	if h.Iter != 1000 || len(h.Salt) != 16 || len(h.Hash) != 32 {
		t.Fatalf("bad hash params %+v", h)
	}
	if !VerifyPassword("doğru-at-pil-zımba", h) {
		t.Fatal("correct password refused")
	}
	if VerifyPassword("dogru-at-pil-zimba", h) {
		t.Fatal("wrong password accepted")
	}
	h2, _ := HashPassword("doğru-at-pil-zımba", 1000)
	if string(h2.Salt) == string(h.Salt) || string(h2.Hash) == string(h.Hash) {
		t.Fatal("salt not random")
	}
	bad := h
	bad.Alg = "md5"
	if VerifyPassword("doğru-at-pil-zımba", bad) {
		t.Fatal("unknown algorithm accepted")
	}
}

func TestProductionIterationCount(t *testing.T) {
	if MinIterations < 600_000 {
		t.Fatal("PBKDF2 iterations below OWASP minimum")
	}
	if testing.Short() {
		t.Skip("slow")
	}
	h, err := HashPassword("bir-uzun-parola-123", MinIterations)
	if err != nil || !VerifyPassword("bir-uzun-parola-123", h) || h.Iter != MinIterations {
		t.Fatal("full-strength hash failed")
	}
}

func TestPasswordPolicy(t *testing.T) {
	cases := map[string]error{
		"kısa":                   ErrPasswordShort,
		"onikikarakter":          nil,
		"ğüşıöçğüşıöç":           nil, // 12 runes, 24 bytes
		strings.Repeat("a", 257): ErrPasswordLong,
		"parola\x00ile-sifir":    ErrPasswordInvalid,
		"ali@example.com":        ErrPasswordIsEmail,
		string([]byte{0xff, 0xfe, 'a'}) + "aaaaaaaaaaaa": ErrPasswordInvalid,
	}
	for pw, want := range cases {
		if err := CheckPasswordPolicy(pw, "ALI@example.com"); !errors.Is(err, want) {
			t.Errorf("%q: got %v want %v", pw, err, want)
		}
	}
}

func TestLockoutGrowsAndResets(t *testing.T) {
	l := NewLockout(LockoutConfig{FreeFailures: 3, BaseLockout: time.Minute, MaxLockout: 10 * time.Minute, Forget: time.Hour, MaxKeys: 10})
	now := time.Unix(1000, 0)
	for i := range 2 {
		if !l.Failure("a", now).IsZero() {
			t.Fatalf("locked after %d failures", i+1)
		}
	}
	until := l.Failure("a", now)
	if until != now.Add(time.Minute) {
		t.Fatalf("first lockout %v", until.Sub(now))
	}
	if _, locked := l.Locked("a", now.Add(59*time.Second)); !locked {
		t.Fatal("not locked")
	}
	if _, locked := l.Locked("a", now.Add(time.Minute)); locked {
		t.Fatal("still locked after lockout")
	}
	var last time.Duration
	for _, want := range []time.Duration{2, 4, 8, 10, 10} {
		last = l.Failure("a", now).Sub(now)
		if last != want*time.Minute {
			t.Fatalf("lockout %v want %v", last, want*time.Minute)
		}
	}
	if _, locked := l.Locked("b", now); locked {
		t.Fatal("other key locked")
	}
	l.Success("a")
	if _, locked := l.Locked("a", now); locked {
		t.Fatal("success did not clear")
	}
}

func TestWindow(t *testing.T) {
	w := NewWindow(2, time.Minute, 2)
	now := time.Unix(0, 0)
	for i, want := range []bool{true, true, false} {
		if got := w.Allow("a", now); got != want {
			t.Fatalf("event %d: %v", i+1, got)
		}
	}
	if !w.Allow("a", now.Add(time.Minute)) {
		t.Fatal("window did not reset")
	}
	if !w.Allow("b", now.Add(time.Minute)) {
		t.Fatal("second key refused")
	}
	if w.Allow("c", now.Add(time.Minute)) {
		t.Fatal("key cap not applied (must fail closed)")
	}
}

func TestIPKey(t *testing.T) {
	if got := IPKey(netip.MustParseAddr("2001:db8:1:2:3:4:5:6")); got != "2001:db8:1:2::/64" {
		t.Fatal(got)
	}
	if got := IPKey(netip.MustParseAddr("::ffff:192.0.2.1")); got != "192.0.2.1" {
		t.Fatal(got)
	}
}

func TestSessionsExpiry(t *testing.T) {
	cfg := SessionConfig{WebIdle: 10 * time.Minute, WebAbsolute: time.Hour, PreAuth: 5 * time.Minute, APIToken: 15 * time.Minute, MaxSessions: 3}
	st := NewSessions(cfg)
	now := time.Unix(0, 0)

	web, _ := st.New(Session{Kind: KindWeb, Stage: StageFull, UserID: "u"}, now)
	// Idle expiry is refreshed by use…
	for i := 1; i <= 5; i++ {
		if _, ok := st.Get(web, KindWeb, now.Add(time.Duration(i)*9*time.Minute)); !ok {
			t.Fatalf("session expired while in use (%d)", i)
		}
	}
	// …but not past the absolute lifetime.
	if _, ok := st.Get(web, KindWeb, now.Add(time.Hour)); ok {
		t.Fatal("absolute expiry not applied")
	}
	web2, _ := st.New(Session{Kind: KindWeb, Stage: StageFull, UserID: "u"}, now)
	if _, ok := st.Get(web2, KindWeb, now.Add(10*time.Minute)); ok {
		t.Fatal("idle expiry not applied")
	}
	pre, _ := st.New(Session{Kind: KindWeb, Stage: StageNeedTOTP, UserID: "u"}, now)
	if _, ok := st.Get(pre, KindWeb, now.Add(5*time.Minute)); ok {
		t.Fatal("pre-auth expiry not applied")
	}
	api, _ := st.New(Session{Kind: KindAPI, Stage: StageFull, UserID: "u"}, now)
	if _, ok := st.Get(api, KindWeb, now); ok {
		t.Fatal("API token accepted as web session")
	}
	if s, ok := st.Get(api, KindAPI, now); !ok || s.CSRF != "" {
		t.Fatal("API token")
	}
	if _, ok := st.Get(api, KindAPI, now.Add(15*time.Minute)); ok {
		t.Fatal("API token expiry not applied")
	}
}

func TestSessionsCapAndDeleteUser(t *testing.T) {
	st := NewSessions(SessionConfig{WebIdle: time.Hour, WebAbsolute: time.Hour, PreAuth: time.Hour, APIToken: time.Hour, MaxSessions: 2})
	now := time.Unix(0, 0)
	a, _ := st.New(Session{Kind: KindWeb, Stage: StageFull, UserID: "u"}, now)
	b, _ := st.New(Session{Kind: KindAPI, Stage: StageFull, UserID: "u"}, now)
	if _, err := st.New(Session{Kind: KindWeb, UserID: "v"}, now); !errors.Is(err, ErrTooManySessions) {
		t.Fatal("cap not applied")
	}
	st.DeleteUser("u", a)
	if _, ok := st.Get(a, KindWeb, now); !ok {
		t.Fatal("kept session removed")
	}
	if _, ok := st.Get(b, KindAPI, now); ok {
		t.Fatal("other session kept")
	}
	if _, err := st.New(Session{Kind: KindWeb, UserID: "v"}, now); err != nil {
		t.Fatal(err)
	}
}
