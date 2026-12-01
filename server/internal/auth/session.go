package auth

import (
	"crypto/rand"
	"crypto/sha256"
	"encoding/base64"
	"errors"
	"sync"
	"time"
)

// Kind separates browser sessions (cookie) from app access tokens
// (Authorization: Bearer). A token of one kind is never accepted as the other.
type Kind int

const (
	KindWeb Kind = iota + 1
	KindAPI
)

// Stage of a web login. Only StageFull grants access to firm data.
type Stage int

const (
	StageNeedTOTP   Stage = iota + 1 // password ok, TOTP code pending
	StageNeedEnroll                  // password ok, TOTP not set up yet
	StageFull
)

// Session is server-side state behind a random token.
type Session struct {
	Kind     Kind
	Stage    Stage
	UserID   string
	CSRF     string // per-session CSRF token (web)
	Created  time.Time
	LastSeen time.Time
	// PendingSecret is the TOTP secret shown during enrollment; it is only
	// written to the user record after a correct code.
	PendingSecret []byte
	// Attempts counts wrong TOTP codes in this pre-auth session.
	Attempts int
}

// SessionConfig holds lifetimes.
type SessionConfig struct {
	WebIdle     time.Duration // full web session: idle timeout
	WebAbsolute time.Duration // full web session: absolute lifetime
	PreAuth     time.Duration // NeedTOTP / NeedEnroll: absolute lifetime
	APIToken    time.Duration // API access token: absolute lifetime
	MaxSessions int
}

// DefaultSessionConfig: 30 min idle / 12 h absolute, 10 min to finish 2FA,
// 15 min access tokens.
func DefaultSessionConfig() SessionConfig {
	return SessionConfig{
		WebIdle:     30 * time.Minute,
		WebAbsolute: 12 * time.Hour,
		PreAuth:     10 * time.Minute,
		APIToken:    15 * time.Minute,
		MaxSessions: 100_000,
	}
}

// ErrTooManySessions is returned when the store is full of live sessions.
var ErrTooManySessions = errors.New("auth: too many sessions")

// Sessions is an in-memory session store. Tokens are kept only as their
// SHA-256, so a memory dump does not contain usable tokens and map lookups
// do not compare secrets. A restart logs everybody out (by design for v1).
type Sessions struct {
	cfg SessionConfig

	mu sync.Mutex
	m  map[[32]byte]*Session
}

// NewSessions creates an empty store.
func NewSessions(cfg SessionConfig) *Sessions {
	return &Sessions{cfg: cfg, m: map[[32]byte]*Session{}}
}

// RandomToken returns 32 random bytes, base64url without padding.
func RandomToken() (string, error) {
	var b [32]byte
	if _, err := rand.Read(b[:]); err != nil {
		return "", err
	}
	return base64.RawURLEncoding.EncodeToString(b[:]), nil
}

func tokenKey(tok string) [32]byte { return sha256.Sum256([]byte(tok)) }

// ExpiresAt is when s ends if unused from now on.
func (st *Sessions) ExpiresAt(s *Session) time.Time {
	switch {
	case s.Kind == KindAPI:
		return s.Created.Add(st.cfg.APIToken)
	case s.Stage != StageFull:
		return s.Created.Add(st.cfg.PreAuth)
	default:
		abs, idle := s.Created.Add(st.cfg.WebAbsolute), s.LastSeen.Add(st.cfg.WebIdle)
		if idle.Before(abs) {
			return idle
		}
		return abs
	}
}

// New stores s and returns its token.
func (st *Sessions) New(s Session, now time.Time) (string, error) {
	tok, err := RandomToken()
	if err != nil {
		return "", err
	}
	if s.Kind == KindWeb {
		if s.CSRF, err = RandomToken(); err != nil {
			return "", err
		}
	}
	s.Created, s.LastSeen = now, now
	st.mu.Lock()
	defer st.mu.Unlock()
	if len(st.m) >= st.cfg.MaxSessions {
		st.sweepLocked(now)
		if len(st.m) >= st.cfg.MaxSessions {
			return "", ErrTooManySessions
		}
	}
	st.m[tokenKey(tok)] = &s
	return tok, nil
}

// Get returns a copy of the live session for tok and refreshes its idle
// timer. Expired sessions are deleted.
func (st *Sessions) Get(tok string, kind Kind, now time.Time) (Session, bool) {
	if tok == "" {
		return Session{}, false
	}
	k := tokenKey(tok)
	st.mu.Lock()
	defer st.mu.Unlock()
	s, ok := st.m[k]
	if !ok || s.Kind != kind {
		return Session{}, false
	}
	if !now.Before(st.ExpiresAt(s)) {
		delete(st.m, k)
		return Session{}, false
	}
	s.LastSeen = now
	return *s, true
}

// Update changes a live session in place.
func (st *Sessions) Update(tok string, fn func(*Session)) bool {
	st.mu.Lock()
	defer st.mu.Unlock()
	s, ok := st.m[tokenKey(tok)]
	if ok {
		fn(s)
	}
	return ok
}

// Delete removes tok.
func (st *Sessions) Delete(tok string) {
	st.mu.Lock()
	defer st.mu.Unlock()
	delete(st.m, tokenKey(tok))
}

// DeleteUser removes every session and token of userID except keep
// (pass "" to remove all). Used on disable and password change.
func (st *Sessions) DeleteUser(userID, keep string) {
	kk := tokenKey(keep)
	st.mu.Lock()
	defer st.mu.Unlock()
	for k, s := range st.m {
		if s.UserID == userID && (keep == "" || k != kk) {
			delete(st.m, k)
		}
	}
}

// Sweep removes expired sessions.
func (st *Sessions) Sweep(now time.Time) {
	st.mu.Lock()
	defer st.mu.Unlock()
	st.sweepLocked(now)
}

func (st *Sessions) sweepLocked(now time.Time) {
	for k, s := range st.m {
		if !now.Before(st.ExpiresAt(s)) {
			delete(st.m, k)
		}
	}
}

// Len returns the number of stored sessions (tests, metrics).
func (st *Sessions) Len() int {
	st.mu.Lock()
	defer st.mu.Unlock()
	return len(st.m)
}
