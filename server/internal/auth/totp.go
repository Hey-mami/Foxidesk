package auth

import (
	"crypto/hmac"
	"crypto/rand"
	"crypto/sha1"
	"crypto/subtle"
	"encoding/base32"
	"encoding/binary"
	"fmt"
	"hash"
	"net/url"
	"strings"
	"time"
)

// TOTP parameters (RFC 6238 defaults; every authenticator app supports them).
const (
	TOTPPeriod     = 30 // seconds
	TOTPDigits     = 6
	TOTPSkew       = 1  // accept ±1 step for clock drift
	TOTPSecretSize = 20 // 160 bits, RFC 4226 §4 recommendation
)

var b32 = base32.StdEncoding.WithPadding(base32.NoPadding)

// HOTP is RFC 4226 §5.3 with a pluggable hash (RFC 6238 §1.2 allows
// SHA-256/512; we use SHA-1 in production and the others only to check
// the RFC 6238 Appendix B vectors).
func HOTP(key []byte, counter uint64, digits int, h func() hash.Hash) string {
	mac := hmac.New(h, key)
	var c [8]byte
	binary.BigEndian.PutUint64(c[:], counter)
	mac.Write(c[:])
	sum := mac.Sum(nil)
	off := sum[len(sum)-1] & 0x0f
	bin := (uint32(sum[off])&0x7f)<<24 | uint32(sum[off+1])<<16 | uint32(sum[off+2])<<8 | uint32(sum[off+3])
	mod := uint32(1)
	for range digits {
		mod *= 10
	}
	return fmt.Sprintf("%0*d", digits, bin%mod)
}

// TOTPStep is the RFC 6238 time step T for t.
func TOTPStep(t time.Time) int64 { return t.Unix() / TOTPPeriod }

// TOTPCode returns the 6-digit SHA-1 code for t.
func TOTPCode(secret []byte, t time.Time) string {
	return HOTP(secret, uint64(TOTPStep(t)), TOTPDigits, sha1.New)
}

// VerifyTOTP checks code against steps now-1..now+1 that are strictly
// after lastStep (a code of an already-used step is a replay). It returns
// the matched step, which the caller must store as the new lastStep in
// the same atomic update.
func VerifyTOTP(secret []byte, code string, now time.Time, lastStep int64) (int64, bool) {
	code = NormalizeTOTP(code)
	if len(code) != TOTPDigits || len(secret) == 0 {
		return 0, false
	}
	cur := TOTPStep(now)
	matched, ok := int64(0), false
	for s := cur - TOTPSkew; s <= cur+TOTPSkew; s++ {
		if s <= lastStep || s < 0 {
			continue
		}
		want := HOTP(secret, uint64(s), TOTPDigits, sha1.New)
		if subtle.ConstantTimeCompare([]byte(want), []byte(code)) == 1 && !ok {
			matched, ok = s, true
		}
	}
	return matched, ok
}

// NormalizeTOTP removes spaces users type ("123 456"). Anything that is
// not exactly TOTPDigits ASCII digits afterwards will not verify.
func NormalizeTOTP(code string) string {
	code = strings.ReplaceAll(strings.TrimSpace(code), " ", "")
	for i := 0; i < len(code); i++ {
		if code[i] < '0' || code[i] > '9' {
			return ""
		}
	}
	return code
}

// NewTOTPSecret returns a random 160-bit secret.
func NewTOTPSecret() ([]byte, error) {
	s := make([]byte, TOTPSecretSize)
	if _, err := rand.Read(s); err != nil {
		return nil, fmt.Errorf("auth: totp secret: %w", err)
	}
	return s, nil
}

// TOTPSecretText is the base32 secret users type into an authenticator,
// grouped in fours for readability.
func TOTPSecretText(secret []byte) string {
	s := b32.EncodeToString(secret)
	var b strings.Builder
	for i := 0; i < len(s); i += 4 {
		if i > 0 {
			b.WriteByte(' ')
		}
		b.WriteString(s[i:min(i+4, len(s))])
	}
	return b.String()
}

// TOTPURI is the Key Uri Format understood by authenticator apps:
// otpauth://totp/Issuer:account?secret=...&issuer=...&algorithm=SHA1&digits=6&period=30
func TOTPURI(issuer, account string, secret []byte) string {
	q := url.Values{}
	q.Set("secret", b32.EncodeToString(secret))
	q.Set("issuer", issuer)
	q.Set("algorithm", "SHA1")
	q.Set("digits", fmt.Sprint(TOTPDigits))
	q.Set("period", fmt.Sprint(TOTPPeriod))
	label := url.PathEscape(issuer) + ":" + url.PathEscape(account)
	return "otpauth://totp/" + label + "?" + q.Encode()
}
