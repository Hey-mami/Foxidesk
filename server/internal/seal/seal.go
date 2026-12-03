// Package seal encrypts secrets at rest with standard-library primitives
// only (no own cryptography, PLAN.md §5 rule 3):
//
//   - Passphrase-wrapped private keys (the technician CA key): PBKDF2-
//     HMAC-SHA256 (≥ 600 000 iterations, random salt) derives an AES-256
//     key; AES-256-GCM encrypts the PKCS#8 DER. Versioned binary format in
//     a PEM block; the AAD binds the format version, the KDF parameters
//     and a purpose label, so a key file cannot be swapped for another
//     purpose's file encrypted with the same passphrase.
//   - Record encryption with a server data key (TOTP secrets): AES-256-GCM
//     with a 32-byte random key from a file or a systemd credential; the
//     AAD binds a purpose label and the record id (user id), so a
//     ciphertext copied to another user's record does not decrypt.
//
// Formats: docs/control-plane.md §6.1.
package seal

import (
	"bytes"
	"crypto/aes"
	"crypto/cipher"
	"crypto/pbkdf2"
	"crypto/rand"
	"crypto/sha256"
	"encoding/binary"
	"encoding/pem"
	"errors"
	"fmt"
)

// Passphrase-wrapped key format (version 2; version 1 is the historical
// plaintext PKCS#8 PEM "PRIVATE KEY"):
//
//	magic   "FXK"            3 bytes
//	version 0x02             1 byte
//	kdf     0x01             1 byte  (PBKDF2-HMAC-SHA256)
//	iter    uint32 BE        4 bytes (MinKeyIterations..MaxKeyIterations)
//	saltLen uint8            1 byte  (16..64)
//	salt                     saltLen bytes
//	nonce                    12 bytes
//	ct                       AES-256-GCM(PKCS#8 DER) incl. 16-byte tag
//
// AAD = "foxidesk-encrypted-key\x00" ‖ purpose ‖ "\x00" ‖ header, where
// header is every byte before ct.
const (
	PEMType = "FOXIDESK ENCRYPTED PRIVATE KEY"

	keyMagic   = "FXK"
	KeyVersion = 2
	kdfPBKDF2  = 1

	// MinKeyIterations is the OWASP 2023 value for PBKDF2-HMAC-SHA256.
	MinKeyIterations = 600_000
	// MaxKeyIterations bounds the CPU a (corrupt) file can make us spend.
	MaxKeyIterations = 20_000_000
	keySaltLen       = 16
	minSaltLen       = 16
	maxSaltLen       = 64
	gcmNonceLen      = 12
	gcmTagLen        = 16
	// maxKeyPlain: a P-256 PKCS#8 DER is ~138 bytes; leave room for others.
	maxKeyPlain = 4096

	// MinPassphraseLen: the passphrase is the only thing protecting the CA
	// key on disk, so it must be machine-generated (README: openssl rand).
	MinPassphraseLen = 16
	maxPassphraseLen = 1024
)

// Errors. ErrDecrypt covers wrong passphrase, wrong purpose and tampering:
// GCM cannot (and must not) tell them apart.
var (
	ErrFormat     = errors.New("seal: not a valid encrypted key")
	ErrDecrypt    = errors.New("seal: wrong passphrase or damaged/altered key file")
	ErrPassphrase = errors.New("seal: passphrase must be 16–1024 bytes")
)

// sealedKey is the parsed binary body (without the PEM armor).
type sealedKey struct {
	iter  uint32
	salt  []byte
	nonce []byte
	ct    []byte
}

func (k *sealedKey) header() []byte {
	h := make([]byte, 0, 10+len(k.salt)+len(k.nonce))
	h = append(h, keyMagic...)
	h = append(h, KeyVersion, kdfPBKDF2)
	h = binary.BigEndian.AppendUint32(h, k.iter)
	h = append(h, byte(len(k.salt)))
	h = append(h, k.salt...)
	h = append(h, k.nonce...)
	return h
}

func (k *sealedKey) marshal() []byte { return append(k.header(), k.ct...) }

// parseSealedKey parses the binary body. It never allocates more than the
// input size and checks every length before slicing (fuzzed).
func parseSealedKey(b []byte) (*sealedKey, error) {
	const fixed = 3 + 1 + 1 + 4 + 1
	if len(b) < fixed || string(b[:3]) != keyMagic {
		return nil, ErrFormat
	}
	if b[3] != KeyVersion {
		return nil, fmt.Errorf("%w: unsupported version %d", ErrFormat, b[3])
	}
	if b[4] != kdfPBKDF2 {
		return nil, fmt.Errorf("%w: unsupported KDF %d", ErrFormat, b[4])
	}
	iter := binary.BigEndian.Uint32(b[5:9])
	if iter < MinKeyIterations || iter > MaxKeyIterations {
		return nil, fmt.Errorf("%w: iteration count %d out of range", ErrFormat, iter)
	}
	saltLen := int(b[9])
	if saltLen < minSaltLen || saltLen > maxSaltLen {
		return nil, ErrFormat
	}
	rest := b[fixed:]
	if len(rest) < saltLen+gcmNonceLen+gcmTagLen+1 || len(rest) > saltLen+gcmNonceLen+gcmTagLen+maxKeyPlain {
		return nil, ErrFormat
	}
	return &sealedKey{
		iter:  iter,
		salt:  bytes.Clone(rest[:saltLen]),
		nonce: bytes.Clone(rest[saltLen : saltLen+gcmNonceLen]),
		ct:    bytes.Clone(rest[saltLen+gcmNonceLen:]),
	}, nil
}

func keyAAD(purpose string, header []byte) []byte {
	aad := []byte("foxidesk-encrypted-key\x00" + purpose + "\x00")
	return append(aad, header...)
}

func checkPassphrase(pass []byte) error {
	if len(pass) < MinPassphraseLen || len(pass) > maxPassphraseLen {
		return ErrPassphrase
	}
	return nil
}

func keyAEAD(pass, salt []byte, iter uint32) (cipher.AEAD, error) {
	k, err := pbkdf2.Key(sha256.New, string(pass), salt, int(iter), 32)
	if err != nil {
		return nil, fmt.Errorf("seal: pbkdf2: %w", err)
	}
	block, err := aes.NewCipher(k)
	if err != nil {
		return nil, err
	}
	return cipher.NewGCM(block)
}

// EncryptKey wraps a PKCS#8 DER private key under pass and returns the
// PEM file content. purpose (e.g. "ca-key") is bound into the AAD.
func EncryptKey(pkcs8 []byte, pass []byte, purpose string, iter int) ([]byte, error) {
	if err := checkPassphrase(pass); err != nil {
		return nil, err
	}
	if iter < MinKeyIterations || iter > MaxKeyIterations {
		return nil, fmt.Errorf("seal: iterations must be %d..%d", MinKeyIterations, MaxKeyIterations)
	}
	if len(pkcs8) == 0 || len(pkcs8) > maxKeyPlain {
		return nil, errors.New("seal: key size out of range")
	}
	sk := &sealedKey{iter: uint32(iter), salt: make([]byte, keySaltLen), nonce: make([]byte, gcmNonceLen)}
	if _, err := rand.Read(sk.salt); err != nil {
		return nil, err
	}
	if _, err := rand.Read(sk.nonce); err != nil {
		return nil, err
	}
	aead, err := keyAEAD(pass, sk.salt, sk.iter)
	if err != nil {
		return nil, err
	}
	sk.ct = aead.Seal(nil, sk.nonce, pkcs8, keyAAD(purpose, sk.header()))
	return pem.EncodeToMemory(&pem.Block{Type: PEMType, Bytes: sk.marshal()}), nil
}

// IsEncryptedKeyPEM reports whether data is a PEM block of PEMType.
func IsEncryptedKeyPEM(data []byte) bool {
	b, _ := pem.Decode(data)
	return b != nil && b.Type == PEMType
}

// DecryptKey unwraps a file written by EncryptKey and returns the PKCS#8
// DER. A wrong passphrase, a different purpose or any modified byte
// yields ErrDecrypt.
func DecryptKey(data []byte, pass []byte, purpose string) ([]byte, error) {
	if err := checkPassphrase(pass); err != nil {
		return nil, err
	}
	block, rest := pem.Decode(data)
	if block == nil || block.Type != PEMType || len(block.Headers) != 0 || len(bytes.TrimSpace(rest)) != 0 {
		return nil, ErrFormat
	}
	sk, err := parseSealedKey(block.Bytes)
	if err != nil {
		return nil, err
	}
	aead, err := keyAEAD(pass, sk.salt, sk.iter)
	if err != nil {
		return nil, err
	}
	pt, err := aead.Open(nil, sk.nonce, sk.ct, keyAAD(purpose, sk.header()))
	if err != nil {
		return nil, ErrDecrypt
	}
	return pt, nil
}
