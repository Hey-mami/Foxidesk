package seal

import (
	"bytes"
	"crypto/aes"
	"crypto/cipher"
	"crypto/rand"
	"crypto/sha256"
	"encoding/base64"
	"errors"
	"fmt"
	"os"
	"path/filepath"
)

// DataKeyLen is the AES-256 key size.
const DataKeyLen = 32

// Record format (version 1):
//
//	version 0x01  1 byte
//	keyID         4 bytes (first 4 bytes of SHA-256("foxidesk-data-key-id\x00" ‖ key))
//	nonce         12 bytes (random)
//	ct            AES-256-GCM ciphertext incl. 16-byte tag
//
// AAD = "foxidesk-record-v1\x00" ‖ purpose ‖ "\x00" ‖ recordID ‖ "\x00" ‖ version ‖ keyID.
const (
	recordVersion = 1
	recordHdrLen  = 1 + 4 + gcmNonceLen
)

// ErrWrongDataKey: the record was sealed with another data key (key id
// mismatch). Startup reports it instead of failing every login later.
var ErrWrongDataKey = errors.New("seal: record was encrypted with a different data key")

// DataKey encrypts small records (TOTP secrets) at rest.
type DataKey struct {
	aead cipher.AEAD
	id   [4]byte
}

// NewDataKey builds a DataKey from 32 raw bytes.
func NewDataKey(raw []byte) (*DataKey, error) {
	if len(raw) != DataKeyLen {
		return nil, fmt.Errorf("seal: data key must be %d bytes", DataKeyLen)
	}
	block, err := aes.NewCipher(raw)
	if err != nil {
		return nil, err
	}
	aead, err := cipher.NewGCM(block)
	if err != nil {
		return nil, err
	}
	h := sha256.Sum256(append([]byte("foxidesk-data-key-id\x00"), raw...))
	k := &DataKey{aead: aead}
	copy(k.id[:], h[:4])
	return k, nil
}

// ID is the hex key id (not secret; for logs).
func (k *DataKey) ID() string { return fmt.Sprintf("%x", k.id) }

func recordAAD(purpose, recordID string, hdr []byte) []byte {
	aad := []byte("foxidesk-record-v1\x00" + purpose + "\x00" + recordID + "\x00")
	return append(aad, hdr...)
}

// Seal encrypts plain for (purpose, recordID).
func (k *DataKey) Seal(purpose, recordID string, plain []byte) ([]byte, error) {
	if purpose == "" || recordID == "" {
		return nil, errors.New("seal: purpose and record id are required")
	}
	out := make([]byte, recordHdrLen, recordHdrLen+len(plain)+gcmTagLen)
	out[0] = recordVersion
	copy(out[1:5], k.id[:])
	if _, err := rand.Read(out[5:recordHdrLen]); err != nil {
		return nil, err
	}
	return k.aead.Seal(out, out[5:recordHdrLen], plain, recordAAD(purpose, recordID, out[:5])), nil
}

// Open decrypts a record sealed for (purpose, recordID).
func (k *DataKey) Open(purpose, recordID string, sealed []byte) ([]byte, error) {
	if len(sealed) < recordHdrLen+gcmTagLen || sealed[0] != recordVersion {
		return nil, ErrFormat
	}
	if !bytes.Equal(sealed[1:5], k.id[:]) {
		return nil, ErrWrongDataKey
	}
	pt, err := k.aead.Open(nil, sealed[5:recordHdrLen], sealed[recordHdrLen:], recordAAD(purpose, recordID, sealed[:5]))
	if err != nil {
		return nil, ErrDecrypt
	}
	return pt, nil
}

// --- secret files (passphrase, data key) ---

const maxSecretFile = 4096

// ReadSecretFile reads a small secret file (passphrase or data key).
// Like private keys it must not be accessible by group/others (0600 or
// 0400; systemd credentials are 0400). One trailing newline is removed.
func ReadSecretFile(path string) ([]byte, error) {
	fi, err := os.Stat(path)
	if err != nil {
		return nil, fmt.Errorf("seal: %w", err)
	}
	if !fi.Mode().IsRegular() {
		return nil, fmt.Errorf("seal: %s is not a regular file", path)
	}
	if fi.Mode().Perm()&0o077 != 0 {
		return nil, fmt.Errorf("seal: %s must not be accessible by group/others (chmod 600)", path)
	}
	if fi.Size() > maxSecretFile {
		return nil, fmt.Errorf("seal: %s is too large", path)
	}
	b, err := os.ReadFile(path)
	if err != nil {
		return nil, fmt.Errorf("seal: %w", err)
	}
	b = bytes.TrimSuffix(b, []byte("\n"))
	b = bytes.TrimSuffix(b, []byte("\r"))
	return b, nil
}

// LoadDataKey reads a data key file: base64 (standard) of 32 random bytes,
// e.g. `head -c 32 /dev/urandom | base64 > data-key`.
func LoadDataKey(path string) (*DataKey, error) {
	b, err := ReadSecretFile(path)
	if err != nil {
		return nil, err
	}
	raw, err := base64.StdEncoding.Strict().DecodeString(string(bytes.TrimSpace(b)))
	if err != nil || len(raw) != DataKeyLen {
		return nil, fmt.Errorf("seal: %s must contain base64 of %d random bytes", path, DataKeyLen)
	}
	return NewDataKey(raw)
}

// CreateDataKeyFile writes a new random data key file (mode 0600,
// O_EXCL: never overwrites). Used for development state directories and
// by `admin gen-data-key`.
func CreateDataKeyFile(path string) (*DataKey, error) {
	raw := make([]byte, DataKeyLen)
	if _, err := rand.Read(raw); err != nil {
		return nil, err
	}
	if err := writeExcl(path, []byte(base64.StdEncoding.EncodeToString(raw)+"\n")); err != nil {
		return nil, err
	}
	return NewDataKey(raw)
}

// writeExcl creates path with mode 0600 (fails if it exists), writes and
// fsyncs data, and fsyncs the directory. On error nothing is left behind.
func writeExcl(path string, data []byte) error {
	f, err := os.OpenFile(path, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0o600)
	if err != nil {
		return fmt.Errorf("seal: create %s: %w", path, err)
	}
	_, werr := f.Write(data)
	if werr == nil {
		werr = f.Sync()
	}
	if cerr := f.Close(); werr == nil {
		werr = cerr
	}
	if werr != nil {
		_ = os.Remove(path)
		return fmt.Errorf("seal: write %s: %w", path, werr)
	}
	if d, err := os.Open(filepath.Dir(path)); err == nil {
		_ = d.Sync()
		_ = d.Close()
	}
	return nil
}

// WriteFileExcl is writeExcl for other packages (encrypted CA key).
func WriteFileExcl(path string, data []byte) error { return writeExcl(path, data) }
