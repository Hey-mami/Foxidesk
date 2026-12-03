package seal

import (
	"bytes"
	"encoding/pem"
	"errors"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
)

var testPass = []byte("correct horse battery staple 42")

func TestEncryptedKeyRoundTripAndTamper(t *testing.T) {
	plain := bytes.Repeat([]byte{0x30, 0x81}, 60)
	file, err := EncryptKey(plain, testPass, "ca-key", MinKeyIterations)
	if err != nil {
		t.Fatal(err)
	}
	if !IsEncryptedKeyPEM(file) || bytes.Contains(file, plain) {
		t.Fatal("not an encrypted PEM")
	}
	got, err := DecryptKey(file, testPass, "ca-key")
	if err != nil || !bytes.Equal(got, plain) {
		t.Fatalf("round trip: %v", err)
	}

	// Wrong passphrase / wrong purpose label → ErrDecrypt.
	if _, err := DecryptKey(file, []byte("wrong passphrase 1234567"), "ca-key"); !errors.Is(err, ErrDecrypt) {
		t.Fatalf("wrong passphrase: %v", err)
	}
	if _, err := DecryptKey(file, testPass, "update-key"); !errors.Is(err, ErrDecrypt) {
		t.Fatalf("wrong purpose: %v", err)
	}
	// Every byte of the body is authenticated (header via AAD, ct via tag).
	block, _ := pem.Decode(file)
	// (Sampled positions: each attempt costs a full 600k-iteration PBKDF2.)
	n := len(block.Bytes)
	for _, i := range []int{0, 3, 4, 8, 9, 12, 25, 26, 37, 40, n - 17, n - 1} {
		b := bytes.Clone(block.Bytes)
		b[i] ^= 0x01
		f := pem.EncodeToMemory(&pem.Block{Type: PEMType, Bytes: b})
		if _, err := DecryptKey(f, testPass, "ca-key"); err == nil {
			t.Fatalf("flipped byte %d accepted", i)
		}
	}
	// Downgrade attempts: other version, fewer iterations.
	b := bytes.Clone(block.Bytes)
	b[3] = 1
	if _, err := DecryptKey(pem.EncodeToMemory(&pem.Block{Type: PEMType, Bytes: b}), testPass, "ca-key"); !errors.Is(err, ErrFormat) {
		t.Fatalf("version 1 body: %v", err)
	}
	b = bytes.Clone(block.Bytes)
	b[5], b[6], b[7], b[8] = 0, 0, 0x03, 0xe8 // 1000 iterations
	if _, err := DecryptKey(pem.EncodeToMemory(&pem.Block{Type: PEMType, Bytes: b}), testPass, "ca-key"); !errors.Is(err, ErrFormat) {
		t.Fatalf("low iteration count: %v", err)
	}
	// Plaintext v1 PEM is not silently accepted.
	if _, err := DecryptKey(pem.EncodeToMemory(&pem.Block{Type: "PRIVATE KEY", Bytes: plain}), testPass, "ca-key"); !errors.Is(err, ErrFormat) {
		t.Fatalf("plaintext PEM: %v", err)
	}
}

func TestEncryptKeyRefusesWeakParameters(t *testing.T) {
	if _, err := EncryptKey([]byte{1}, []byte("short"), "ca-key", MinKeyIterations); !errors.Is(err, ErrPassphrase) {
		t.Fatalf("short passphrase: %v", err)
	}
	if _, err := EncryptKey([]byte{1}, testPass, "ca-key", 100_000); err == nil {
		t.Fatal("100k iterations accepted")
	}
}

func TestDataKeyRecords(t *testing.T) {
	k1, _ := NewDataKey(bytes.Repeat([]byte{1}, 32))
	k2, _ := NewDataKey(bytes.Repeat([]byte{2}, 32))
	secret := []byte("12345678901234567890")
	ct, err := k1.Seal("totp", "us_a", secret)
	if err != nil || bytes.Contains(ct, secret) {
		t.Fatalf("seal: %v", err)
	}
	ct2, _ := k1.Seal("totp", "us_a", secret)
	if bytes.Equal(ct, ct2) {
		t.Fatal("nonce reused")
	}
	if pt, err := k1.Open("totp", "us_a", ct); err != nil || !bytes.Equal(pt, secret) {
		t.Fatalf("open: %v", err)
	}
	// AAD binds the user id: a secret copied to another user does not open.
	if _, err := k1.Open("totp", "us_b", ct); !errors.Is(err, ErrDecrypt) {
		t.Fatalf("other user: %v", err)
	}
	if _, err := k1.Open("other", "us_a", ct); !errors.Is(err, ErrDecrypt) {
		t.Fatalf("other purpose: %v", err)
	}
	if _, err := k2.Open("totp", "us_a", ct); !errors.Is(err, ErrWrongDataKey) {
		t.Fatalf("other key: %v", err)
	}
	for i := range ct {
		b := bytes.Clone(ct)
		b[i] ^= 0x80
		if _, err := k1.Open("totp", "us_a", b); err == nil {
			t.Fatalf("flipped byte %d accepted", i)
		}
	}
	if _, err := k1.Open("totp", "us_a", ct[:10]); !errors.Is(err, ErrFormat) {
		t.Fatalf("short: %v", err)
	}
}

func TestSecretFiles(t *testing.T) {
	dir := t.TempDir()
	p := filepath.Join(dir, "data-key")
	k, err := CreateDataKeyFile(p)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := CreateDataKeyFile(p); err == nil {
		t.Fatal("existing data key overwritten")
	}
	k2, err := LoadDataKey(p)
	if err != nil || k2.ID() != k.ID() {
		t.Fatalf("reload: %v", err)
	}
	pass := filepath.Join(dir, "ca-pass")
	_ = os.WriteFile(pass, []byte("passphrase from file 123\n"), 0o600)
	if b, err := ReadSecretFile(pass); err != nil || string(b) != "passphrase from file 123" {
		t.Fatalf("pass file: %q %v", b, err)
	}
	bad := filepath.Join(dir, "bad-key")
	_ = os.WriteFile(bad, []byte("not base64!"), 0o600)
	if _, err := LoadDataKey(bad); err == nil {
		t.Fatal("bad data key accepted")
	}
	if runtime.GOOS == "windows" {
		t.Skip("POSIX permissions")
	}
	_ = os.Chmod(pass, 0o640)
	if _, err := ReadSecretFile(pass); err == nil || !strings.Contains(err.Error(), "chmod 600") {
		t.Fatalf("group-readable passphrase accepted: %v", err)
	}
	_ = os.Chmod(p, 0o644)
	if _, err := LoadDataKey(p); err == nil {
		t.Fatal("world-readable data key accepted")
	}
}

// FuzzParseSealedKey: the binary parser never panics, never accepts
// out-of-range parameters, and what it accepts re-marshals to the input.
func FuzzParseSealedKey(f *testing.F) {
	file, err := EncryptKey(bytes.Repeat([]byte{7}, 138), testPass, "ca-key", MinKeyIterations)
	if err != nil {
		f.Fatal(err)
	}
	block, _ := pem.Decode(file)
	f.Add(block.Bytes)
	f.Add([]byte("FXK"))
	f.Add([]byte("FXK\x02\x01\x00\x09\x27\xc0\x10"))
	f.Add([]byte{})
	f.Fuzz(func(t *testing.T, b []byte) {
		sk, err := parseSealedKey(b)
		if err != nil {
			return
		}
		if sk.iter < MinKeyIterations || sk.iter > MaxKeyIterations || len(sk.salt) < minSaltLen ||
			len(sk.nonce) != gcmNonceLen || len(sk.ct) < gcmTagLen+1 || len(sk.ct) > gcmTagLen+maxKeyPlain {
			t.Fatalf("out-of-range parameters accepted: %d %d %d", sk.iter, len(sk.salt), len(sk.ct))
		}
		if !bytes.Equal(sk.marshal(), b) {
			t.Fatal("parse/marshal mismatch")
		}
	})
}
