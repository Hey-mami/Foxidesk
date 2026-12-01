// Package web is the control plane's HTTP layer: the JSON API used by the
// desktop app (/api/v1/...) and the server-rendered Turkish web console.
//
// Every handler that touches firm data goes through apiAuth/webAuth, which
// load the caller's user and firm fresh from the store on every request,
// and then compares the resource's FirmID with the caller's. A mismatch is
// answered exactly like a missing resource (404), so ids of other tenants
// cannot be probed. tenant_test.go calls every registered route as a user
// of another firm.
package web

import (
	"context"
	"crypto/hmac"
	"crypto/rand"
	"crypto/sha256"
	"encoding/base64"
	"encoding/hex"
	"errors"
	"fmt"
	"html/template"
	"log/slog"
	"net/http"
	"net/netip"
	"strings"
	"sync"
	"time"
	"unicode"
	"unicode/utf8"

	"foxidesk/server/internal/auth"
	"foxidesk/server/internal/ca"
	"foxidesk/server/internal/store"
)

// Config holds every tunable. Tests shrink PBKDF2Iter and timeouts.
type Config struct {
	PBKDF2Iter int
	Sessions   auth.SessionConfig
	Lockout    auth.LockoutConfig

	RateWindow     time.Duration // window of the per-IP limits below
	LoginPerIP     int           // login attempts (web + API, password and TOTP steps)
	SignupPerIP    int           // firm signups
	EnrollPerIP    int           // device enrollment attempts and enrollment nonces
	CertPerUser    int           // technician certificate nonces per user
	MaxLimiterKeys int

	NonceTTL      time.Duration
	MaxNonces     int
	NoncesPerUser int

	MaxTOTPAttempts int   // wrong codes per pre-auth web session before it is dropped
	MaxBodyBytes    int64 // request body cap (JSON and forms)

	MaxUsersPerFirm int
	MaxCodesPerFirm int // stored codes incl. used/expired (owner can revoke)
	CodeMaxUses     int
	CodeMaxDays     int
}

// DefaultConfig returns production values.
func DefaultConfig() Config {
	return Config{
		PBKDF2Iter:      auth.MinIterations,
		Sessions:        auth.DefaultSessionConfig(),
		Lockout:         auth.DefaultLockout(),
		RateWindow:      10 * time.Minute,
		LoginPerIP:      30,
		SignupPerIP:     5,
		EnrollPerIP:     30,
		CertPerUser:     30,
		MaxLimiterKeys:  100_000,
		NonceTTL:        5 * time.Minute,
		MaxNonces:       20_000,
		NoncesPerUser:   5,
		MaxTOTPAttempts: 5,
		MaxBodyBytes:    16 << 10,
		MaxUsersPerFirm: 200,
		MaxCodesPerFirm: 200,
		CodeMaxUses:     1000,
		CodeMaxDays:     30,
	}
}

// Server is the HTTP handler set.
type Server struct {
	cfg Config
	st  store.Store
	ca  *ca.CA
	log *slog.Logger

	clockMu sync.RWMutex
	clock   func() time.Time

	sessions *auth.Sessions
	lockout  *auth.Lockout
	loginIP  *auth.Window
	signupIP *auth.Window
	enrollIP *auth.Window
	certUser *auth.Window
	nonces   *nonceStore

	csrfKey []byte
	pages   map[string]*template.Template
	mux     *http.ServeMux
	routes  []string
}

// New builds the server and registers all routes.
func New(cfg Config, st store.Store, c *ca.CA, log *slog.Logger) (*Server, error) {
	if cfg.PBKDF2Iter <= 0 {
		return nil, errors.New("web: PBKDF2Iter must be positive")
	}
	key := make([]byte, 32)
	if _, err := rand.Read(key); err != nil {
		return nil, err
	}
	pages, err := loadPages()
	if err != nil {
		return nil, err
	}
	s := &Server{
		cfg:      cfg,
		st:       st,
		ca:       c,
		log:      log,
		clock:    time.Now,
		sessions: auth.NewSessions(cfg.Sessions),
		lockout:  auth.NewLockout(cfg.Lockout),
		loginIP:  auth.NewWindow(cfg.LoginPerIP, cfg.RateWindow, cfg.MaxLimiterKeys),
		signupIP: auth.NewWindow(cfg.SignupPerIP, cfg.RateWindow, cfg.MaxLimiterKeys),
		enrollIP: auth.NewWindow(cfg.EnrollPerIP, cfg.RateWindow, cfg.MaxLimiterKeys),
		certUser: auth.NewWindow(cfg.CertPerUser, cfg.RateWindow, cfg.MaxLimiterKeys),
		nonces:   newNonceStore(cfg.MaxNonces, cfg.NoncesPerUser),
		csrfKey:  key,
		pages:    pages,
		mux:      http.NewServeMux(),
	}
	s.registerAPI()
	s.registerConsole()
	return s, nil
}

// SetClock replaces the time source (tests).
func (s *Server) SetClock(f func() time.Time) {
	s.clockMu.Lock()
	defer s.clockMu.Unlock()
	s.clock = f
}

func (s *Server) now() time.Time {
	s.clockMu.RLock()
	defer s.clockMu.RUnlock()
	return s.clock()
}

// Routes lists every registered pattern (tenant_test.go checks that each
// one is covered by the cross-tenant matrix).
func (s *Server) Routes() []string { return append([]string(nil), s.routes...) }

func (s *Server) handle(pattern string, h http.HandlerFunc) {
	s.routes = append(s.routes, pattern)
	s.mux.HandleFunc(pattern, h)
}

// Handler returns the root handler with security headers and logging.
func (s *Server) Handler() http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		start := time.Now()
		h := w.Header()
		h.Set("Content-Security-Policy", "default-src 'none'; style-src 'self'; img-src 'self'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'")
		h.Set("X-Content-Type-Options", "nosniff")
		h.Set("Referrer-Policy", "no-referrer")
		h.Set("X-Frame-Options", "DENY")
		h.Set("Cross-Origin-Opener-Policy", "same-origin")
		h.Set("Cross-Origin-Resource-Policy", "same-origin")
		h.Set("Cache-Control", "no-store")
		if r.TLS != nil {
			h.Set("Strict-Transport-Security", "max-age=63072000; includeSubDomains")
		}
		r.Body = http.MaxBytesReader(w, r.Body, s.cfg.MaxBodyBytes)
		sw := &statusWriter{ResponseWriter: w, status: http.StatusOK}
		s.mux.ServeHTTP(sw, r)
		// Metadata only: never the query string, body, cookies or headers.
		s.log.Debug("http_request", "method", r.Method, "route", r.Pattern, "status", sw.status,
			"ip", clientIP(r), "ms", time.Since(start).Milliseconds())
	})
}

type statusWriter struct {
	http.ResponseWriter
	status int
}

func (w *statusWriter) WriteHeader(code int) {
	w.status = code
	w.ResponseWriter.WriteHeader(code)
}

// Sweep drops expired sessions, nonces and limiter entries.
func (s *Server) Sweep() {
	now := s.now()
	s.sessions.Sweep(now)
	s.nonces.sweep(now)
	s.lockout.Sweep(now)
	for _, w := range []*auth.Window{s.loginIP, s.signupIP, s.enrollIP, s.certUser} {
		w.Sweep(now)
	}
}

// RunJanitor calls Sweep every minute until ctx ends.
func (s *Server) RunJanitor(ctx context.Context) {
	t := time.NewTicker(time.Minute)
	defer t.Stop()
	for {
		select {
		case <-ctx.Done():
			return
		case <-t.C:
			s.Sweep()
		}
	}
}

// clientIP is the TCP peer, grouped per auth.IPKey. X-Forwarded-For is
// deliberately ignored: the server is deployed without a reverse proxy.
func clientIP(r *http.Request) string {
	ap, err := netip.ParseAddrPort(r.RemoteAddr)
	if err != nil {
		return "unknown"
	}
	return auth.IPKey(ap.Addr())
}

// newID returns prefix + 32 hex chars (128 random bits).
func newID(prefix string) (string, error) {
	b := make([]byte, 16)
	if _, err := rand.Read(b); err != nil {
		return "", err
	}
	return prefix + hex.EncodeToString(b), nil
}

// cleanText validates a user-supplied name: valid UTF-8, no control or
// format characters (this blocks bidi overrides that could spoof the
// host's consent dialog, which shows these names), length in runes.
func cleanText(s string, minLen, maxLen int) (string, bool) {
	s = strings.TrimSpace(s)
	if !utf8.ValidString(s) {
		return "", false
	}
	for _, r := range s {
		if unicode.Is(unicode.Cc, r) || unicode.Is(unicode.Cf, r) || r == utf8.RuneError {
			return "", false
		}
	}
	n := utf8.RuneCountInString(s)
	if n < minLen || n > maxLen {
		return "", false
	}
	return s, true
}

// cleanEmail does a conservative syntax check (no display names, no
// spaces, one @, dot in the domain) and lower-cases the address.
func cleanEmail(s string) (string, bool) {
	s = strings.ToLower(strings.TrimSpace(s))
	if len(s) < 3 || len(s) > 254 {
		return "", false
	}
	at := strings.IndexByte(s, '@')
	if at <= 0 || at != strings.LastIndexByte(s, '@') || at == len(s)-1 {
		return "", false
	}
	if !strings.Contains(s[at+1:], ".") {
		return "", false
	}
	for _, r := range s {
		if r <= ' ' || r == 0x7f || r == '<' || r == '>' || r == '"' || r == '\\' || r == ',' || r == ';' || r >= 0x80 {
			return "", false
		}
	}
	return s, true
}

// --- nonces (proof-of-possession challenges) ---

var errNoncesFull = errors.New("web: too many outstanding nonces")

type nonceEntry struct {
	purpose string
	userID  string // "" for unauthenticated enrollment nonces
	expires time.Time
}

type nonceStore struct {
	max, perUser int

	mu       sync.Mutex
	m        map[string]nonceEntry
	perUserN map[string]int
}

func newNonceStore(max, perUser int) *nonceStore {
	return &nonceStore{max: max, perUser: perUser, m: map[string]nonceEntry{}, perUserN: map[string]int{}}
}

func (n *nonceStore) issue(purpose, userID string, now time.Time, ttl time.Duration) ([]byte, time.Time, error) {
	b := make([]byte, ca.NonceSize)
	if _, err := rand.Read(b); err != nil {
		return nil, time.Time{}, err
	}
	n.mu.Lock()
	defer n.mu.Unlock()
	if len(n.m) >= n.max {
		n.sweepLocked(now)
	}
	if len(n.m) >= n.max || (userID != "" && n.perUserN[userID] >= n.perUser) {
		n.sweepLocked(now)
		if len(n.m) >= n.max || (userID != "" && n.perUserN[userID] >= n.perUser) {
			return nil, time.Time{}, errNoncesFull
		}
	}
	exp := now.Add(ttl)
	n.m[string(b)] = nonceEntry{purpose: purpose, userID: userID, expires: exp}
	if userID != "" {
		n.perUserN[userID]++
	}
	return b, exp, nil
}

// consume removes and accepts the nonce only if it exists, is unexpired
// and was issued for the same purpose and user.
func (n *nonceStore) consume(nonce []byte, purpose, userID string, now time.Time) bool {
	n.mu.Lock()
	defer n.mu.Unlock()
	e, ok := n.m[string(nonce)]
	if !ok || e.purpose != purpose || e.userID != userID {
		return false
	}
	n.deleteLocked(string(nonce), e)
	return now.Before(e.expires)
}

func (n *nonceStore) deleteLocked(k string, e nonceEntry) {
	delete(n.m, k)
	if e.userID != "" {
		if n.perUserN[e.userID]--; n.perUserN[e.userID] <= 0 {
			delete(n.perUserN, e.userID)
		}
	}
}

func (n *nonceStore) sweep(now time.Time) {
	n.mu.Lock()
	defer n.mu.Unlock()
	n.sweepLocked(now)
}

func (n *nonceStore) sweepLocked(now time.Time) {
	for k, e := range n.m {
		if !now.Before(e.expires) {
			n.deleteLocked(k, e)
		}
	}
}

// --- anonymous CSRF (signup and login forms, before any session) ---

const preCookie = "__Host-fd_pre"

// preCSRF derives the form token from the pre-session cookie, so the
// server needs no state for anonymous visitors.
func (s *Server) preCSRF(cookie string) string {
	m := hmac.New(sha256.New, s.csrfKey)
	m.Write([]byte("pre-csrf:" + cookie))
	return base64.RawURLEncoding.EncodeToString(m.Sum(nil))
}

// ensurePreCookie returns the anonymous form token, setting the cookie
// if the visitor has none.
func (s *Server) ensurePreCookie(w http.ResponseWriter, r *http.Request) (string, error) {
	if c, err := r.Cookie(preCookie); err == nil && len(c.Value) == 43 {
		return s.preCSRF(c.Value), nil
	}
	tok, err := auth.RandomToken()
	if err != nil {
		return "", err
	}
	http.SetCookie(w, &http.Cookie{Name: preCookie, Value: tok, Path: "/", MaxAge: 3600,
		Secure: true, HttpOnly: true, SameSite: http.SameSiteStrictMode})
	return s.preCSRF(tok), nil
}

func (s *Server) checkPreCSRF(r *http.Request) bool {
	c, err := r.Cookie(preCookie)
	if err != nil || c.Value == "" {
		return false
	}
	return hmac.Equal([]byte(s.preCSRF(c.Value)), []byte(r.PostFormValue("csrf")))
}

func fmtRetry(until, now time.Time) string {
	d := until.Sub(now).Round(time.Second)
	if d < time.Second {
		d = time.Second
	}
	return fmt.Sprintf("%d", int(d.Seconds()))
}
