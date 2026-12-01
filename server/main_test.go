package main

import (
	"bytes"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"foxidesk/server/internal/store"
)

func TestAdminCommands(t *testing.T) {
	dir := t.TempDir()
	st, err := store.OpenJSONFile(filepath.Join(dir, stateFile))
	if err != nil {
		t.Fatal(err)
	}
	now := time.Now()
	if err := st.CreateFirm(store.Firm{ID: "fm_1", Name: "A Bilişim", Status: store.FirmActive, CreatedAt: now},
		store.User{ID: "us_1", FirmID: "fm_1", Email: "a@a.test", Role: store.RoleOwner, CreatedAt: now}); err != nil {
		t.Fatal(err)
	}

	run := func(args ...string) (string, error) {
		var out bytes.Buffer
		err := runAdmin(append(args[:1:1], append([]string{"-state", dir}, args[1:]...)...), &out)
		return out.String(), err
	}
	if out, err := run("list-firms"); err != nil || !strings.Contains(out, "fm_1") || !strings.Contains(out, "A Bilişim") {
		t.Fatalf("list: %q %v", out, err)
	}
	if _, err := run("verify-firm", "fm_1"); err != nil {
		t.Fatal(err)
	}
	if _, err := run("suspend-firm", "fm_1"); err != nil {
		t.Fatal(err)
	}
	// The running server's store handle sees the CLI's changes.
	f, err := st.Firm("fm_1")
	if err != nil || !f.Verified || f.Status != store.FirmSuspended {
		t.Fatalf("after CLI: %+v %v", f, err)
	}
	if _, err := run("activate-firm", "fm_1"); err != nil {
		t.Fatal(err)
	}
	if _, err := run("verify-firm", "fm_nope"); err == nil || !strings.Contains(err.Error(), "not found") {
		t.Fatalf("unknown firm: %v", err)
	}
	if _, err := run("drop-database"); err == nil {
		t.Fatal("unknown command accepted")
	}
	if err := runAdmin([]string{"list-firms", "-state", t.TempDir()}, &bytes.Buffer{}); err == nil {
		t.Fatal("missing state file accepted (would create an empty store)")
	}
}
