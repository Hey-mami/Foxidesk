// Package auth holds the control plane's authentication primitives:
// PBKDF2 password hashes, TOTP (RFC 6238), login rate limiting and the
// server-side session store. Everything uses the Go standard library.
package auth

import (
	"crypto/pbkdf2"
	"crypto/rand"
	"crypto/sha256"
	"crypto/subtle"
	"errors"
	"fmt"
	"strings"
	"unicode/utf8"

	"foxidesk/server/internal/store"
)

const (
	// MinIterations is the OWASP 2023 recommendation for PBKDF2-HMAC-SHA256.
	MinIterations = 600_000
	passwordAlg   = "pbkdf2-sha256"
	saltLen       = 16
	hashLen       = 32

	// MinPasswordLen / MaxPasswordLen follow ASVS V2.1 (≥ 12, allow ≥ 64).
	MinPasswordLen = 12
	MaxPasswordLen = 256
)

// Password policy errors (Turkish text is chosen by the web layer).
var (
	ErrPasswordShort   = errors.New("auth: password too short")
	ErrPasswordLong    = errors.New("auth: password too long")
	ErrPasswordInvalid = errors.New("auth: password not valid UTF-8 / contains control characters")
	ErrPasswordIsEmail = errors.New("auth: password equals email")
)

// CheckPasswordPolicy validates a new password. Length counts characters,
// not bytes. No composition rules (ASVS 2.1.9).
func CheckPasswordPolicy(pw, email string) error {
	if !utf8.ValidString(pw) {
		return ErrPasswordInvalid
	}
	for _, r := range pw {
		if r < 0x20 || r == 0x7f {
			return ErrPasswordInvalid
		}
	}
	n := utf8.RuneCountInString(pw)
	if n < MinPasswordLen {
		return ErrPasswordShort
	}
	if len(pw) > MaxPasswordLen {
		return ErrPasswordLong
	}
	if email != "" && strings.EqualFold(strings.TrimSpace(pw), strings.TrimSpace(email)) {
		return ErrPasswordIsEmail
	}
	return nil
}

// HashPassword returns a new salted PBKDF2-SHA256 hash.
func HashPassword(pw string, iter int) (store.PasswordHash, error) {
	if iter <= 0 {
		return store.PasswordHash{}, errors.New("auth: iterations must be positive")
	}
	salt := make([]byte, saltLen)
	if _, err := rand.Read(salt); err != nil {
		return store.PasswordHash{}, fmt.Errorf("auth: salt: %w", err)
	}
	h, err := pbkdf2.Key(sha256.New, pw, salt, iter, hashLen)
	if err != nil {
		return store.PasswordHash{}, fmt.Errorf("auth: pbkdf2: %w", err)
	}
	return store.PasswordHash{Alg: passwordAlg, Iter: iter, Salt: salt, Hash: h}, nil
}

// VerifyPassword compares in constant time. Unknown parameters fail.
func VerifyPassword(pw string, h store.PasswordHash) bool {
	if h.Alg != passwordAlg || h.Iter <= 0 || len(h.Salt) == 0 || len(h.Hash) != hashLen {
		return false
	}
	got, err := pbkdf2.Key(sha256.New, pw, h.Salt, h.Iter, hashLen)
	if err != nil {
		return false
	}
	return subtle.ConstantTimeCompare(got, h.Hash) == 1
}

// DummyVerify burns the same CPU as a real verification. Called when the
// account does not exist so response time does not reveal valid emails.
func DummyVerify(pw string, iter int) {
	var salt [saltLen]byte
	_, _ = pbkdf2.Key(sha256.New, pw, salt[:], iter, hashLen)
}
