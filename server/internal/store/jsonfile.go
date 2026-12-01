package store

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"runtime"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"
)

// formatVersion is written into the file; a different value is refused so
// an old binary never rewrites data it does not understand.
const formatVersion = 1

const (
	lockWait  = 10 * time.Second
	lockStale = 30 * time.Second
)

// state is the whole file. Maps are keyed by record id.
type state struct {
	Version     int                   `json:"version"`
	Firms       map[string]Firm       `json:"firms"`
	Users       map[string]User       `json:"users"`
	EnrollCodes map[string]EnrollCode `json:"enroll_codes"`
	Devices     map[string]Device     `json:"devices"`
}

func newState() *state {
	return &state{
		Version:     formatVersion,
		Firms:       map[string]Firm{},
		Users:       map[string]User{},
		EnrollCodes: map[string]EnrollCode{},
		Devices:     map[string]Device{},
	}
}

// JSONFile stores everything in one JSON file.
//
// Every write takes a lock file (<path>.lock, O_EXCL), re-reads the file
// from disk, applies the change and replaces the file atomically (temp →
// fsync → rename → fsync dir). Reads reload the file when its size or
// modification time changed. So the running server and the admin CLI can
// both modify the same file without losing each other's updates.
//
// It is meant for the v1 scale (hundreds of firms); every write rewrites
// the whole file.
type JSONFile struct {
	path string

	mu      sync.Mutex
	cur     *state
	modTime time.Time
	size    int64
}

var _ Store = (*JSONFile)(nil)

// OpenJSONFile loads path (or starts empty if it does not exist). The
// directory must exist. A corrupt file is an error, never "start empty".
func OpenJSONFile(path string) (*JSONFile, error) {
	s := &JSONFile{path: path, cur: newState()}
	s.mu.Lock()
	defer s.mu.Unlock()
	if err := s.refreshLocked(); err != nil {
		return nil, err
	}
	return s, nil
}

// refreshLocked reloads the file if it changed on disk.
func (s *JSONFile) refreshLocked() error {
	fi, err := os.Stat(s.path)
	if errors.Is(err, os.ErrNotExist) {
		return nil
	}
	if err != nil {
		return fmt.Errorf("store: stat: %w", err)
	}
	if fi.ModTime().Equal(s.modTime) && fi.Size() == s.size {
		return nil
	}
	st, err := readState(s.path)
	if err != nil {
		return err
	}
	s.cur, s.modTime, s.size = st, fi.ModTime(), fi.Size()
	return nil
}

func readState(path string) (*state, error) {
	data, err := os.ReadFile(path)
	if errors.Is(err, os.ErrNotExist) {
		return newState(), nil
	}
	if err != nil {
		return nil, fmt.Errorf("store: read: %w", err)
	}
	st := newState()
	dec := json.NewDecoder(bytes.NewReader(data))
	dec.DisallowUnknownFields()
	if err := dec.Decode(st); err != nil {
		return nil, fmt.Errorf("store: %s is corrupt: %w", path, err)
	}
	if st.Version != formatVersion {
		return nil, fmt.Errorf("store: %s has unsupported version %d", path, st.Version)
	}
	// A null map in the file decodes to nil; normalize.
	if st.Firms == nil {
		st.Firms = map[string]Firm{}
	}
	if st.Users == nil {
		st.Users = map[string]User{}
	}
	if st.EnrollCodes == nil {
		st.EnrollCodes = map[string]EnrollCode{}
	}
	if st.Devices == nil {
		st.Devices = map[string]Device{}
	}
	return st, nil
}

// mutate runs fn on a fresh copy of the on-disk state and persists it.
// If fn or the write fails, nothing changes.
func (s *JSONFile) mutate(fn func(st *state) error) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	unlock, err := lockFile(s.path + ".lock")
	if err != nil {
		return err
	}
	defer unlock()
	st, err := readState(s.path)
	if err != nil {
		return err
	}
	if err := fn(st); err != nil {
		return err
	}
	if err := writeState(s.path, st); err != nil {
		return err
	}
	s.cur = st
	if fi, err := os.Stat(s.path); err == nil {
		s.modTime, s.size = fi.ModTime(), fi.Size()
	}
	return nil
}

// read runs fn on the current state (reloaded if the file changed).
func (s *JSONFile) read(fn func(st *state) error) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	if err := s.refreshLocked(); err != nil {
		return err
	}
	return fn(s.cur)
}

// lockFile takes an exclusive lock between processes. A lock older than
// lockStale is assumed to belong to a crashed process and is removed;
// a write never holds it for more than a few milliseconds.
func lockFile(path string) (func(), error) {
	deadline := time.Now().Add(lockWait)
	for {
		f, err := os.OpenFile(path, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0o600)
		if err == nil {
			_, _ = f.WriteString(strconv.Itoa(os.Getpid()))
			_ = f.Close()
			return func() { _ = os.Remove(path) }, nil
		}
		if !errors.Is(err, os.ErrExist) {
			return nil, fmt.Errorf("store: lock: %w", err)
		}
		if fi, serr := os.Stat(path); serr == nil && time.Since(fi.ModTime()) > lockStale {
			_ = os.Remove(path)
			continue
		}
		if time.Now().After(deadline) {
			return nil, fmt.Errorf("store: %s is locked by another process", path)
		}
		time.Sleep(5 * time.Millisecond)
	}
}

func writeState(path string, st *state) error {
	data, err := json.MarshalIndent(st, "", " ")
	if err != nil {
		return fmt.Errorf("store: marshal: %w", err)
	}
	dir := filepath.Dir(path)
	tmp, err := os.CreateTemp(dir, ".state-*.tmp")
	if err != nil {
		return fmt.Errorf("store: temp file: %w", err)
	}
	name := tmp.Name()
	ok := false
	defer func() {
		if !ok {
			_ = tmp.Close()
			_ = os.Remove(name)
		}
	}()
	if err := tmp.Chmod(0o600); err != nil {
		return fmt.Errorf("store: chmod: %w", err)
	}
	if _, err := tmp.Write(data); err != nil {
		return fmt.Errorf("store: write: %w", err)
	}
	if err := tmp.Sync(); err != nil {
		return fmt.Errorf("store: sync: %w", err)
	}
	if err := tmp.Close(); err != nil {
		return fmt.Errorf("store: close: %w", err)
	}
	if err := os.Rename(name, path); err != nil {
		return fmt.Errorf("store: rename: %w", err)
	}
	ok = true
	return syncDir(dir)
}

// syncDir makes the rename durable. Windows cannot fsync a directory;
// NTFS journals the rename instead.
func syncDir(dir string) error {
	if runtime.GOOS == "windows" {
		return nil
	}
	d, err := os.Open(dir)
	if err != nil {
		return fmt.Errorf("store: open dir: %w", err)
	}
	defer d.Close()
	if err := d.Sync(); err != nil {
		return fmt.Errorf("store: sync dir: %w", err)
	}
	return nil
}

// --- copies: callers must never alias the store's byte slices ---

func cloneUser(u User) User {
	u.Password.Salt = bytes.Clone(u.Password.Salt)
	u.Password.Hash = bytes.Clone(u.Password.Hash)
	u.TOTPSecret = bytes.Clone(u.TOTPSecret)
	return u
}

func cloneDevice(d Device) Device {
	d.SPKI = bytes.Clone(d.SPKI)
	if d.LastSeen != nil {
		t := *d.LastSeen
		d.LastSeen = &t
	}
	return d
}

func normEmail(e string) string { return strings.ToLower(strings.TrimSpace(e)) }

func emailTaken(st *state, email string) bool {
	for _, u := range st.Users {
		if u.Email == email {
			return true
		}
	}
	return false
}

func sortByCreated[T any](xs []T, key func(T) (time.Time, string)) {
	slices.SortFunc(xs, func(a, b T) int {
		ta, ia := key(a)
		tb, ib := key(b)
		if c := ta.Compare(tb); c != 0 {
			return c
		}
		return strings.Compare(ia, ib)
	})
}

// --- firms ---

func (s *JSONFile) CreateFirm(f Firm, owner User) error {
	owner.Email = normEmail(owner.Email)
	if f.ID == "" || owner.ID == "" || owner.FirmID != f.ID {
		return errors.New("store: invalid firm/owner ids")
	}
	return s.mutate(func(st *state) error {
		if _, ok := st.Firms[f.ID]; ok {
			return ErrConflict
		}
		if _, ok := st.Users[owner.ID]; ok || emailTaken(st, owner.Email) {
			return ErrConflict
		}
		st.Firms[f.ID] = f
		st.Users[owner.ID] = cloneUser(owner)
		return nil
	})
}

func (s *JSONFile) Firm(id string) (f Firm, err error) {
	err = s.read(func(st *state) error {
		var ok bool
		if f, ok = st.Firms[id]; !ok {
			return ErrNotFound
		}
		return nil
	})
	return f, err
}

func (s *JSONFile) Firms() (out []Firm, err error) {
	err = s.read(func(st *state) error {
		for _, f := range st.Firms {
			out = append(out, f)
		}
		return nil
	})
	sortByCreated(out, func(f Firm) (time.Time, string) { return f.CreatedAt, f.ID })
	return out, err
}

func (s *JSONFile) UpdateFirm(id string, fn func(*Firm) error) (f Firm, err error) {
	err = s.mutate(func(st *state) error {
		cur, ok := st.Firms[id]
		if !ok {
			return ErrNotFound
		}
		if err := fn(&cur); err != nil {
			return err
		}
		cur.ID = id
		st.Firms[id] = cur
		f = cur
		return nil
	})
	return f, err
}

// --- users ---

func (s *JSONFile) CreateUser(u User) error {
	u.Email = normEmail(u.Email)
	return s.mutate(func(st *state) error {
		if _, ok := st.Firms[u.FirmID]; !ok {
			return ErrNotFound
		}
		if _, ok := st.Users[u.ID]; ok || emailTaken(st, u.Email) {
			return ErrConflict
		}
		st.Users[u.ID] = cloneUser(u)
		return nil
	})
}

func (s *JSONFile) User(id string) (u User, err error) {
	err = s.read(func(st *state) error {
		cur, ok := st.Users[id]
		if !ok {
			return ErrNotFound
		}
		u = cloneUser(cur)
		return nil
	})
	return u, err
}

func (s *JSONFile) UserByEmail(email string) (u User, err error) {
	email = normEmail(email)
	err = s.read(func(st *state) error {
		for _, cur := range st.Users {
			if cur.Email == email {
				u = cloneUser(cur)
				return nil
			}
		}
		return ErrNotFound
	})
	return u, err
}

func (s *JSONFile) Users(firmID string) (out []User, err error) {
	err = s.read(func(st *state) error {
		for _, u := range st.Users {
			if u.FirmID == firmID {
				out = append(out, cloneUser(u))
			}
		}
		return nil
	})
	sortByCreated(out, func(u User) (time.Time, string) { return u.CreatedAt, u.ID })
	return out, err
}

func (s *JSONFile) UpdateUser(id string, fn func(*User) error) (u User, err error) {
	err = s.mutate(func(st *state) error {
		cur, ok := st.Users[id]
		if !ok {
			return ErrNotFound
		}
		firmID, email := cur.FirmID, cur.Email
		if err := fn(&cur); err != nil {
			return err
		}
		// Identity fields are immutable through updates.
		cur.ID, cur.FirmID, cur.Email = id, firmID, email
		st.Users[id] = cloneUser(cur)
		u = cloneUser(cur)
		return nil
	})
	return u, err
}

// --- enrollment codes ---

func (s *JSONFile) CreateEnrollCode(c EnrollCode) error {
	return s.mutate(func(st *state) error {
		if _, ok := st.Firms[c.FirmID]; !ok {
			return ErrNotFound
		}
		if _, ok := st.EnrollCodes[c.ID]; ok {
			return ErrConflict
		}
		for _, o := range st.EnrollCodes {
			if o.CodeHash == c.CodeHash {
				return ErrConflict
			}
		}
		st.EnrollCodes[c.ID] = c
		return nil
	})
}

func (s *JSONFile) EnrollCode(id string) (c EnrollCode, err error) {
	err = s.read(func(st *state) error {
		var ok bool
		if c, ok = st.EnrollCodes[id]; !ok {
			return ErrNotFound
		}
		return nil
	})
	return c, err
}

func (s *JSONFile) EnrollCodes(firmID string) (out []EnrollCode, err error) {
	err = s.read(func(st *state) error {
		for _, c := range st.EnrollCodes {
			if c.FirmID == firmID {
				out = append(out, c)
			}
		}
		return nil
	})
	sortByCreated(out, func(c EnrollCode) (time.Time, string) { return c.CreatedAt, c.ID })
	return out, err
}

func (s *JSONFile) UpdateEnrollCode(id string, fn func(*EnrollCode) error) (c EnrollCode, err error) {
	err = s.mutate(func(st *state) error {
		cur, ok := st.EnrollCodes[id]
		if !ok {
			return ErrNotFound
		}
		firmID, hash := cur.FirmID, cur.CodeHash
		if err := fn(&cur); err != nil {
			return err
		}
		cur.ID, cur.FirmID, cur.CodeHash = id, firmID, hash
		st.EnrollCodes[id] = cur
		c = cur
		return nil
	})
	return c, err
}

// --- devices ---

func (s *JSONFile) EnrollDevice(codeHash string, now time.Time, d Device) (out Device, err error) {
	err = s.mutate(func(st *state) error {
		var code EnrollCode
		found := false
		for _, c := range st.EnrollCodes {
			if c.CodeHash == codeHash {
				code, found = c, true
				break
			}
		}
		if !found || !code.Usable(now) {
			return ErrCodeInvalid
		}
		firm, ok := st.Firms[code.FirmID]
		if !ok || firm.Status != FirmActive {
			return ErrFirmInactive
		}
		if _, ok := st.Devices[d.ID]; ok {
			return ErrConflict
		}
		for _, o := range st.Devices {
			if o.SPKIHash == d.SPKIHash {
				return ErrConflict
			}
		}
		code.Uses++
		st.EnrollCodes[code.ID] = code
		d.FirmID, d.EnrollCodeID = code.FirmID, code.ID
		st.Devices[d.ID] = cloneDevice(d)
		out = cloneDevice(d)
		return nil
	})
	return out, err
}

func (s *JSONFile) Device(id string) (d Device, err error) {
	err = s.read(func(st *state) error {
		cur, ok := st.Devices[id]
		if !ok {
			return ErrNotFound
		}
		d = cloneDevice(cur)
		return nil
	})
	return d, err
}

func (s *JSONFile) Devices(firmID string) (out []Device, err error) {
	err = s.read(func(st *state) error {
		for _, d := range st.Devices {
			if d.FirmID == firmID {
				out = append(out, cloneDevice(d))
			}
		}
		return nil
	})
	sortByCreated(out, func(d Device) (time.Time, string) { return d.EnrolledAt, d.ID })
	return out, err
}

func (s *JSONFile) DeleteDevice(id string) error {
	return s.mutate(func(st *state) error {
		if _, ok := st.Devices[id]; !ok {
			return ErrNotFound
		}
		delete(st.Devices, id)
		return nil
	})
}
