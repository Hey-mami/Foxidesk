package store

import (
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"testing"
	"time"
)

var t0 = time.Date(2026, 12, 1, 10, 0, 0, 0, time.UTC)

func open(t *testing.T, path string) *JSONFile {
	t.Helper()
	s, err := OpenJSONFile(path)
	if err != nil {
		t.Fatal(err)
	}
	return s
}

func seed(t *testing.T, s *JSONFile, firmID, email string) (Firm, User) {
	t.Helper()
	f := Firm{ID: firmID, Name: "Firma " + firmID, Status: FirmActive, CreatedAt: t0}
	u := User{ID: "u-" + firmID, FirmID: firmID, Email: email, DisplayName: "Sahip", Role: RoleOwner,
		Password: PasswordHash{Alg: "pbkdf2-sha256", Iter: 1, Salt: []byte("s"), Hash: []byte("h")}, CreatedAt: t0}
	if err := s.CreateFirm(f, u); err != nil {
		t.Fatal(err)
	}
	return f, u
}

func TestCreateReloadRoundTrip(t *testing.T) {
	path := filepath.Join(t.TempDir(), "state.json")
	s := open(t, path)
	seed(t, s, "f1", "Owner@Example.COM")
	if err := s.CreateEnrollCode(EnrollCode{ID: "c1", FirmID: "f1", CodeHash: "aa", MaxUses: 2, ExpiresAt: t0.Add(time.Hour)}); err != nil {
		t.Fatal(err)
	}
	if _, err := s.EnrollDevice("aa", t0, Device{ID: "d1", Name: "PC", SPKI: []byte{1, 2}, SPKIHash: "h1", EnrolledAt: t0}); err != nil {
		t.Fatal(err)
	}

	fi, err := os.Stat(path)
	if err != nil {
		t.Fatal(err)
	}
	if fi.Mode().Perm() != 0o600 {
		t.Fatalf("state file mode %v, want 0600", fi.Mode().Perm())
	}

	r := open(t, path)
	u, err := r.UserByEmail("owner@example.com")
	if err != nil || u.FirmID != "f1" || u.Email != "owner@example.com" {
		t.Fatalf("reload user: %+v %v", u, err)
	}
	c, err := r.EnrollCode("c1")
	if err != nil || c.Uses != 1 {
		t.Fatalf("reload code: %+v %v", c, err)
	}
	d, err := r.Device("d1")
	if err != nil || d.FirmID != "f1" || d.EnrollCodeID != "c1" || string(d.SPKI) != "\x01\x02" {
		t.Fatalf("reload device: %+v %v", d, err)
	}
}

func TestUniqueEmail(t *testing.T) {
	s := open(t, filepath.Join(t.TempDir(), "state.json"))
	seed(t, s, "f1", "a@example.com")
	err := s.CreateFirm(Firm{ID: "f2", Status: FirmActive}, User{ID: "u2", FirmID: "f2", Email: " A@example.com "})
	if !errors.Is(err, ErrConflict) {
		t.Fatalf("duplicate email: %v", err)
	}
	if _, err := s.Firm("f2"); !errors.Is(err, ErrNotFound) {
		t.Fatal("firm of failed signup must not exist")
	}
	if err := s.CreateUser(User{ID: "u3", FirmID: "f1", Email: "a@EXAMPLE.com"}); !errors.Is(err, ErrConflict) {
		t.Fatalf("duplicate email on CreateUser: %v", err)
	}
	if err := s.CreateUser(User{ID: "u4", FirmID: "nope", Email: "x@example.com"}); !errors.Is(err, ErrNotFound) {
		t.Fatalf("user in unknown firm: %v", err)
	}
}

func TestFailedUpdateChangesNothing(t *testing.T) {
	path := filepath.Join(t.TempDir(), "state.json")
	s := open(t, path)
	_, u := seed(t, s, "f1", "a@example.com")
	before, _ := os.ReadFile(path)

	boom := errors.New("boom")
	_, err := s.UpdateUser(u.ID, func(u *User) error {
		u.Disabled = true
		return boom
	})
	if !errors.Is(err, boom) {
		t.Fatal(err)
	}
	after, _ := os.ReadFile(path)
	if string(before) != string(after) {
		t.Fatal("file changed after failed update")
	}
	got, _ := s.User(u.ID)
	if got.Disabled {
		t.Fatal("memory changed after failed update")
	}
	// No temp or lock files left behind.
	ents, _ := os.ReadDir(filepath.Dir(path))
	for _, e := range ents {
		if e.Name() != "state.json" {
			t.Fatalf("leftover file %s", e.Name())
		}
	}
}

func TestUpdateCannotChangeIdentity(t *testing.T) {
	s := open(t, filepath.Join(t.TempDir(), "state.json"))
	_, u := seed(t, s, "f1", "a@example.com")
	seed(t, s, "f2", "b@example.com")
	got, err := s.UpdateUser(u.ID, func(u *User) error {
		u.FirmID, u.Email, u.DisplayName = "f2", "evil@example.com", "Yeni"
		return nil
	})
	if err != nil {
		t.Fatal(err)
	}
	if got.FirmID != "f1" || got.Email != "a@example.com" || got.DisplayName != "Yeni" {
		t.Fatalf("identity changed: %+v", got)
	}
}

func TestReturnedValuesDoNotAlias(t *testing.T) {
	s := open(t, filepath.Join(t.TempDir(), "state.json"))
	_, u := seed(t, s, "f1", "a@example.com")
	got, _ := s.User(u.ID)
	got.Password.Hash[0] = 'X'
	again, _ := s.User(u.ID)
	if again.Password.Hash[0] == 'X' {
		t.Fatal("caller mutated stored password hash")
	}
}

// Two handles on one file = server + admin CLI. Neither may lose the
// other's writes, and reads must see the other's writes.
func TestTwoProcessesSeeEachOther(t *testing.T) {
	path := filepath.Join(t.TempDir(), "state.json")
	srv := open(t, path)
	cli := open(t, path)
	seed(t, srv, "f1", "a@example.com")

	if _, err := cli.UpdateFirm("f1", func(f *Firm) error { f.Verified = true; return nil }); err != nil {
		t.Fatal(err)
	}
	// Make sure the mtime differs even on coarse file systems.
	future := time.Now().Add(2 * time.Second)
	_ = os.Chtimes(path, future, future)
	f, err := srv.Firm("f1")
	if err != nil || !f.Verified {
		t.Fatalf("server did not see CLI write: %+v %v", f, err)
	}

	var wg sync.WaitGroup
	for i := range 20 {
		wg.Add(1)
		go func() {
			defer wg.Done()
			h := srv
			if i%2 == 1 {
				h = cli
			}
			err := h.CreateUser(User{ID: fmt.Sprintf("t%d", i), FirmID: "f1", Email: fmt.Sprintf("t%d@example.com", i)})
			if err != nil {
				t.Error(err)
			}
		}()
	}
	wg.Wait()
	users, err := open(t, path).Users("f1")
	if err != nil || len(users) != 21 {
		t.Fatalf("lost updates: %d users, %v", len(users), err)
	}
}

func TestCorruptOrFutureFileIsRefused(t *testing.T) {
	dir := t.TempDir()
	bad := filepath.Join(dir, "bad.json")
	_ = os.WriteFile(bad, []byte("{not json"), 0o600)
	if _, err := OpenJSONFile(bad); err == nil || !strings.Contains(err.Error(), "corrupt") {
		t.Fatalf("corrupt file: %v", err)
	}
	future := filepath.Join(dir, "future.json")
	_ = os.WriteFile(future, []byte(`{"version":99}`), 0o600)
	if _, err := OpenJSONFile(future); err == nil {
		t.Fatal("future version accepted")
	}
}

func TestStaleLockIsRemoved(t *testing.T) {
	path := filepath.Join(t.TempDir(), "state.json")
	s := open(t, path)
	lock := path + ".lock"
	_ = os.WriteFile(lock, []byte("999999"), 0o600)
	old := time.Now().Add(-time.Minute)
	_ = os.Chtimes(lock, old, old)
	seed(t, s, "f1", "a@example.com")
	if _, err := os.Stat(lock); !errors.Is(err, os.ErrNotExist) {
		t.Fatal("lock not released")
	}
}

func TestEnrollDeviceRules(t *testing.T) {
	s := open(t, filepath.Join(t.TempDir(), "state.json"))
	seed(t, s, "f1", "a@example.com")
	mk := func(id, hash string, max int, exp time.Time) {
		t.Helper()
		if err := s.CreateEnrollCode(EnrollCode{ID: id, FirmID: "f1", CodeHash: hash, MaxUses: max, ExpiresAt: exp}); err != nil {
			t.Fatal(err)
		}
	}
	mk("once", "h-once", 1, t0.Add(time.Hour))
	mk("expired", "h-exp", 5, t0.Add(-time.Second))
	mk("revoked", "h-rev", 5, t0.Add(time.Hour))
	_, _ = s.UpdateEnrollCode("revoked", func(c *EnrollCode) error { c.Revoked = true; return nil })

	dev := func(n int) Device { return Device{ID: fmt.Sprintf("d%d", n), SPKIHash: fmt.Sprintf("k%d", n)} }
	if _, err := s.EnrollDevice("h-once", t0, dev(1)); err != nil {
		t.Fatal(err)
	}
	for _, tc := range []struct {
		hash string
		want error
	}{
		{"h-once", ErrCodeInvalid}, // used up
		{"h-exp", ErrCodeInvalid},
		{"h-rev", ErrCodeInvalid},
		{"unknown", ErrCodeInvalid},
	} {
		if _, err := s.EnrollDevice(tc.hash, t0, dev(2)); !errors.Is(err, tc.want) {
			t.Errorf("%s: got %v want %v", tc.hash, err, tc.want)
		}
	}

	mk("multi", "h-multi", 5, t0.Add(time.Hour))
	d := dev(3)
	d.SPKIHash = "k1" // same key as d1
	if _, err := s.EnrollDevice("h-multi", t0, d); !errors.Is(err, ErrConflict) {
		t.Fatalf("duplicate SPKI: %v", err)
	}
	if c, _ := s.EnrollCode("multi"); c.Uses != 0 {
		t.Fatal("failed enrollment consumed a use")
	}

	_, _ = s.UpdateFirm("f1", func(f *Firm) error { f.Status = FirmSuspended; return nil })
	if _, err := s.EnrollDevice("h-multi", t0, dev(4)); !errors.Is(err, ErrFirmInactive) {
		t.Fatalf("suspended firm: %v", err)
	}
}
