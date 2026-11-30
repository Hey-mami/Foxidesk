package certs

import (
	"crypto/sha256"
	"os"
	"path/filepath"
	"testing"
	"time"
)

func TestLoadOrCreateStablePin(t *testing.T) {
	dir := filepath.Join(t.TempDir(), "state")
	now := time.Now()
	a, err := LoadOrCreate(dir, now)
	if err != nil {
		t.Fatal(err)
	}
	if len(a.PinHex()) != 64 {
		t.Fatalf("pin %q", a.PinHex())
	}
	if a.Pin != sha256.Sum256(a.Cert.Leaf.RawSubjectPublicKeyInfo) {
		t.Fatal("pin is not SHA-256(SPKI)")
	}
	fi, err := os.Stat(filepath.Join(dir, keyFile))
	if err != nil {
		t.Fatal(err)
	}
	if fi.Mode().Perm() != 0o600 {
		t.Fatalf("key mode %v", fi.Mode().Perm())
	}

	b, err := LoadOrCreate(dir, now)
	if err != nil {
		t.Fatal(err)
	}
	if a.Pin != b.Pin {
		t.Fatal("pin changed on reload")
	}

	// Near expiry the certificate is re-issued with the same key: same pin.
	later := now.Add(certLifetime - time.Hour)
	c, err := LoadOrCreate(dir, later)
	if err != nil {
		t.Fatal(err)
	}
	if c.Pin != a.Pin {
		t.Fatal("pin changed on renewal")
	}
	if !c.Cert.Leaf.NotAfter.After(later.Add(renewBefore)) {
		t.Fatal("certificate not renewed")
	}
}

func TestRejectsLooseKeyPermissions(t *testing.T) {
	dir := t.TempDir()
	if _, err := LoadOrCreate(dir, time.Now()); err != nil {
		t.Fatal(err)
	}
	if err := os.Chmod(filepath.Join(dir, keyFile), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err := LoadOrCreate(dir, time.Now()); err == nil {
		t.Fatal("group/world-readable key accepted")
	}
}
