package web

import (
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"strings"
	"time"

	"foxidesk/server/internal/auth"
	"foxidesk/server/internal/store"
)

// actor is the authenticated caller, loaded fresh from the store on every
// request (so disabling a user or suspending a firm takes effect at once).
type actor struct {
	user  store.User
	firm  store.Firm
	token string
	sess  auth.Session
}

func (a *actor) isOwner() bool { return a.user.Role == store.RoleOwner }

// Login outcome codes; also used as API error codes.
const (
	codeOK            = ""
	codeRateLimited   = "rate_limited"
	codeLocked        = "locked"
	codeInvalid       = "invalid_credentials"
	codeDisabled      = "account_disabled"
	codeFirmSuspended = "firm_suspended"
	codeUnauthorized  = "unauthorized"
)

type loginResult struct {
	user  store.User
	code  string
	until time.Time // lockout end for codeLocked
}

// lockKey is the lockout key of an email: a hash, so arbitrary input
// cannot blow up memory, normalized like the store's emails.
func lockKey(email string) string {
	h := sha256.Sum256([]byte(strings.ToLower(strings.TrimSpace(email))))
	return hex.EncodeToString(h[:16])
}

// loadActor checks that uid may still act: user exists and is enabled,
// firm exists and is active.
func (s *Server) loadActor(uid string) (*actor, string) {
	u, err := s.st.User(uid)
	if err != nil || u.Disabled {
		return nil, codeUnauthorized
	}
	f, err := s.st.Firm(u.FirmID)
	if err != nil {
		return nil, codeUnauthorized
	}
	if f.Status != store.FirmActive {
		return nil, codeFirmSuspended
	}
	return &actor{user: u, firm: f}, codeOK
}

// checkPassword is step 1 of every login. It applies the per-IP limit and
// the per-account lockout, and spends the same PBKDF2 time for unknown
// emails as for known ones.
func (s *Server) checkPassword(ip, email, pw string) loginResult {
	now := s.now()
	if !s.loginIP.Allow(ip, now) {
		s.log.Warn("login_rate_limited", "ip", ip)
		return loginResult{code: codeRateLimited}
	}
	key := lockKey(email)
	if until, locked := s.lockout.Locked(key, now); locked {
		s.log.Warn("login_locked", "ip", ip)
		return loginResult{code: codeLocked, until: until}
	}
	u, err := s.st.UserByEmail(email)
	if err != nil {
		auth.DummyVerify(pw, s.cfg.PBKDF2Iter)
		s.loginFailed(key, ip, "", "password", now)
		return loginResult{code: codeInvalid}
	}
	if !auth.VerifyPassword(pw, u.Password) {
		s.loginFailed(key, ip, u.ID, "password", now)
		return loginResult{code: codeInvalid}
	}
	if u.Disabled {
		s.log.Warn("login_refused", "reason", "disabled", "user_id", u.ID, "ip", ip)
		return loginResult{code: codeDisabled}
	}
	if _, code := s.loadActor(u.ID); code != codeOK {
		s.log.Warn("login_refused", "reason", code, "user_id", u.ID, "ip", ip)
		return loginResult{code: codeFirmSuspended}
	}
	return loginResult{user: u}
}

func (s *Server) loginFailed(key, ip, uid, step string, now time.Time) {
	until := s.lockout.Failure(key, now)
	s.log.Warn("login_failed", "step", step, "user_id", uid, "ip", ip, "locked", !until.IsZero())
}

var errTOTP = errors.New("totp mismatch")

// checkTOTP is step 2: the code must verify and must not reuse a step;
// the check and the lastStep update happen in one atomic store update.
func (s *Server) checkTOTP(ip string, u store.User, code string) loginResult {
	now := s.now()
	if !s.loginIP.Allow(ip, now) {
		s.log.Warn("login_rate_limited", "ip", ip)
		return loginResult{code: codeRateLimited}
	}
	key := lockKey(u.Email)
	if until, locked := s.lockout.Locked(key, now); locked {
		return loginResult{code: codeLocked, until: until}
	}
	nu, err := s.st.UpdateUser(u.ID, func(cur *store.User) error {
		if !cur.TOTPEnabled || cur.Disabled {
			return errTOTP
		}
		step, ok := auth.VerifyTOTP(cur.TOTPSecret, code, now, cur.TOTPLastStep)
		if !ok {
			return errTOTP
		}
		cur.TOTPLastStep = step
		return nil
	})
	if err != nil {
		if !errors.Is(err, errTOTP) {
			s.log.Error("totp_update_failed", "user_id", u.ID, "err", err.Error())
		}
		s.loginFailed(key, ip, u.ID, "totp", now)
		return loginResult{code: codeInvalid}
	}
	s.lockout.Success(key)
	return loginResult{user: nu}
}
