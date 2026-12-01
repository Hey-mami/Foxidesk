// Package store defines the control plane's data model and the storage
// interface. The only implementation today is a JSON file (jsonfile.go);
// SQLite can replace it later behind the same interface (needs an ADR,
// see docs/control-plane.md).
package store

import (
	"errors"
	"time"
)

var (
	// ErrNotFound: no record with that id/key.
	ErrNotFound = errors.New("store: not found")
	// ErrConflict: a unique field (email, device SPKI) is already taken.
	ErrConflict = errors.New("store: conflict")
	// ErrCodeInvalid: enrollment code unknown, revoked, expired or used up.
	// One error for all cases so callers cannot leak which one it was.
	ErrCodeInvalid = errors.New("store: enrollment code invalid")
	// ErrFirmInactive: the firm is suspended.
	ErrFirmInactive = errors.New("store: firm inactive")
)

// FirmStatus is "active" or "suspended" (platform admin CLI).
type FirmStatus string

const (
	FirmActive    FirmStatus = "active"
	FirmSuspended FirmStatus = "suspended"
)

// Role of a user inside its firm.
type Role string

const (
	RoleOwner      Role = "owner"
	RoleTechnician Role = "technician"
)

// Firm is a customer company (tenant).
type Firm struct {
	ID        string     `json:"id"`
	Name      string     `json:"name"` // legal name, shown in technician certificates
	Status    FirmStatus `json:"status"`
	Verified  bool       `json:"verified"` // set by the platform admin only
	CreatedAt time.Time  `json:"created_at"`
}

// PasswordHash is a PBKDF2 hash with its parameters, so the iteration
// count can be raised later without invalidating old hashes.
type PasswordHash struct {
	Alg  string `json:"alg"` // "pbkdf2-sha256"
	Iter int    `json:"iter"`
	Salt []byte `json:"salt"`
	Hash []byte `json:"hash"`
}

// User is a firm owner or technician.
type User struct {
	ID                 string       `json:"id"`
	FirmID             string       `json:"firm_id"`
	Email              string       `json:"email"` // lower-cased, unique over all firms
	DisplayName        string       `json:"display_name"`
	Role               Role         `json:"role"`
	Password           PasswordHash `json:"password"`
	MustChangePassword bool         `json:"must_change_password,omitempty"`
	TOTPSecret         []byte       `json:"totp_secret,omitempty"`
	TOTPEnabled        bool         `json:"totp_enabled"`
	// TOTPLastStep is the last accepted 30 s step; codes of this or an
	// earlier step are refused (no reuse inside the window).
	TOTPLastStep int64     `json:"totp_last_step"`
	Disabled     bool      `json:"disabled"`
	CreatedAt    time.Time `json:"created_at"`
}

// EnrollCode lets a host device join a firm. Only the SHA-256 of the
// code is stored; the plain code is shown once to the owner.
type EnrollCode struct {
	ID        string    `json:"id"`
	FirmID    string    `json:"firm_id"`
	CodeHash  string    `json:"code_hash"` // hex SHA-256 of the normalized code
	Label     string    `json:"label"`
	MaxUses   int       `json:"max_uses"`
	Uses      int       `json:"uses"`
	ExpiresAt time.Time `json:"expires_at"`
	Revoked   bool      `json:"revoked"`
	CreatedBy string    `json:"created_by"`
	CreatedAt time.Time `json:"created_at"`
}

// Usable reports whether the code may enroll one more device at now.
func (c *EnrollCode) Usable(now time.Time) bool {
	return !c.Revoked && c.Uses < c.MaxUses && now.Before(c.ExpiresAt)
}

// Device is a host enrolled into a firm.
type Device struct {
	ID           string     `json:"id"`
	FirmID       string     `json:"firm_id"`
	Name         string     `json:"name"`
	SPKI         []byte     `json:"spki"`      // canonical P-256 SubjectPublicKeyInfo DER
	SPKIHash     string     `json:"spki_hash"` // hex SHA-256(SPKI), unique
	EnrolledAt   time.Time  `json:"enrolled_at"`
	LastSeen     *time.Time `json:"last_seen,omitempty"` // placeholder until relay reports presence
	EnrollCodeID string     `json:"enroll_code_id"`
}

// Store is the persistence interface. Implementations must be safe for
// concurrent use. Update* callbacks run atomically: no other write can
// happen between reading the record and storing the callback's result.
// A callback error aborts the update and is returned unchanged.
type Store interface {
	CreateFirm(f Firm, owner User) error
	Firm(id string) (Firm, error)
	Firms() ([]Firm, error)
	UpdateFirm(id string, fn func(*Firm) error) (Firm, error)

	CreateUser(u User) error
	User(id string) (User, error)
	UserByEmail(email string) (User, error)
	Users(firmID string) ([]User, error)
	UpdateUser(id string, fn func(*User) error) (User, error)

	CreateEnrollCode(c EnrollCode) error
	EnrollCode(id string) (EnrollCode, error)
	EnrollCodes(firmID string) ([]EnrollCode, error)
	UpdateEnrollCode(id string, fn func(*EnrollCode) error) (EnrollCode, error)

	// EnrollDevice atomically consumes one use of the code with codeHash
	// and stores d bound to the code's firm (d.FirmID and d.EnrollCodeID
	// are filled in). Errors: ErrCodeInvalid, ErrFirmInactive, ErrConflict
	// (SPKI already enrolled).
	EnrollDevice(codeHash string, now time.Time, d Device) (Device, error)
	Device(id string) (Device, error)
	Devices(firmID string) ([]Device, error)
	DeleteDevice(id string) error
}
