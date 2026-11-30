package idstore

import (
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"testing"

	"foxidesk/relay/internal/proto"
)

func keyHash(i int) string {
	s := sha256.Sum256([]byte(fmt.Sprint(i)))
	return hex.EncodeToString(s[:])
}

func TestAssignStableAndPersistent(t *testing.T) {
	path := filepath.Join(t.TempDir(), "ids.json")
	s, err := Open(path, 0)
	if err != nil {
		t.Fatal(err)
	}
	id1, created, err := s.Assign(keyHash(1))
	if err != nil || !created || !proto.IsValidID(id1) {
		t.Fatalf("assign: %q %v %v", id1, created, err)
	}
	again, created, err := s.Assign(keyHash(1))
	if err != nil || created || again != id1 {
		t.Fatalf("same key got %q (created=%v)", again, created)
	}
	id2, _, err := s.Assign(keyHash(2))
	if err != nil || id2 == id1 {
		t.Fatalf("second key: %q %v", id2, err)
	}

	fi, err := os.Stat(path)
	if err != nil {
		t.Fatal(err)
	}
	if fi.Mode().Perm() != 0o600 {
		t.Errorf("ids.json mode = %v", fi.Mode().Perm())
	}

	re, err := Open(path, 0)
	if err != nil {
		t.Fatal(err)
	}
	if re.Len() != 2 {
		t.Fatalf("reloaded len = %d", re.Len())
	}
	if got, ok := re.Lookup(keyHash(1)); !ok || got != id1 {
		t.Fatalf("reloaded id = %q", got)
	}
	if got, _, _ := re.Assign(keyHash(2)); got != id2 {
		t.Fatalf("reloaded assign = %q", got)
	}
	// No temp files may be left behind.
	ents, _ := os.ReadDir(filepath.Dir(path))
	if len(ents) != 1 {
		t.Fatalf("dir has %d entries", len(ents))
	}
}

func TestOpenRejectsCorruptFiles(t *testing.T) {
	for name, content := range map[string]string{
		"garbage":  "{not json",
		"bad id":   `{"012345678":"` + keyHash(1) + `"}`,
		"bad hash": `{"123456789":"xyz"}`,
		"dup key":  `{"123456789":"` + keyHash(1) + `","223456789":"` + keyHash(1) + `"}`,
	} {
		t.Run(name, func(t *testing.T) {
			path := filepath.Join(t.TempDir(), "ids.json")
			if err := os.WriteFile(path, []byte(content), 0o600); err != nil {
				t.Fatal(err)
			}
			if _, err := Open(path, 0); err == nil {
				t.Fatal("corrupt file accepted")
			}
		})
	}
}

func TestFull(t *testing.T) {
	s, err := Open(filepath.Join(t.TempDir(), "ids.json"), 1)
	if err != nil {
		t.Fatal(err)
	}
	if _, _, err := s.Assign(keyHash(1)); err != nil {
		t.Fatal(err)
	}
	if _, _, err := s.Assign(keyHash(2)); !errors.Is(err, ErrFull) {
		t.Fatalf("err = %v, want ErrFull", err)
	}
	if _, _, err := s.Assign(keyHash(1)); err != nil {
		t.Fatal("existing key must still resolve when full")
	}
}

func TestPersistFailureRollsBack(t *testing.T) {
	dir := filepath.Join(t.TempDir(), "missing")
	s, err := Open(filepath.Join(dir, "ids.json"), 0)
	if err != nil {
		t.Fatal(err)
	}
	if _, _, err := s.Assign(keyHash(1)); err == nil {
		t.Fatal("write into missing dir succeeded")
	}
	if s.Len() != 0 {
		t.Fatal("failed assignment kept in memory")
	}
}

func TestInvalidKeyHash(t *testing.T) {
	s, err := Open(filepath.Join(t.TempDir(), "ids.json"), 0)
	if err != nil {
		t.Fatal(err)
	}
	if _, _, err := s.Assign("nothex"); err == nil {
		t.Fatal("invalid hash accepted")
	}
}
