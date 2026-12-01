package devtls

import (
	"os"
	"path/filepath"
	"runtime"
	"testing"
	"time"
)

func TestPinStableAcrossRenewal(t *testing.T) {
	dir := t.TempDir()
	now := time.Now()
	_, pin1, err := LoadOrCreate(dir, now)
	if err != nil {
		t.Fatal(err)
	}
	_ = os.Remove(filepath.Join(dir, certFile))
	c, pin2, err := LoadOrCreate(dir, now)
	if err != nil {
		t.Fatal(err)
	}
	if pin1 != pin2 || len(pin1) != 64 {
		t.Fatalf("pin changed: %s %s", pin1, pin2)
	}
	if err := c.Leaf.VerifyHostname("localhost"); err != nil {
		t.Fatal(err)
	}
	if runtime.GOOS == "windows" {
		return
	}
	_ = os.Chmod(filepath.Join(dir, keyFile), 0o644)
	if _, _, err := LoadOrCreate(dir, now); err == nil {
		t.Fatal("world-readable key accepted")
	}
}
