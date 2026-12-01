package ca

import (
	"bytes"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/sha256"
	"crypto/x509"
	"errors"
)

// Proof-of-possession labels. The signed message is
// label || nonce || spki (byte concatenation; label is ASCII, nonce is
// NonceSize bytes, spki is the canonical DER), hashed with SHA-256 and
// signed with ECDSA P-256, signature in ASN.1 DER.
const (
	LabelTechCert = "foxidesk-techcert-v1"
	LabelEnroll   = "foxidesk-enroll-v1"
	NonceSize     = 32
	maxSPKILen    = 256
	maxSigLen     = 80 // P-256 DER signatures are at most 72 bytes
)

// ErrBadKey: the SPKI is not a canonical ECDSA P-256 key.
var ErrBadKey = errors.New("ca: not a canonical ECDSA P-256 SPKI")

// ErrBadProof: the PoP signature does not verify.
var ErrBadProof = errors.New("ca: proof of possession failed")

// ParseDeviceSPKI accepts exactly a canonical P-256 SubjectPublicKeyInfo
// (the format .NET ExportSubjectPublicKeyInfo and Go produce; see
// docs/protocol.md §2.1). Non-canonical encodings are refused so one key
// always has one SPKI hash.
func ParseDeviceSPKI(der []byte) (*ecdsa.PublicKey, error) {
	if len(der) == 0 || len(der) > maxSPKILen {
		return nil, ErrBadKey
	}
	pub, err := x509.ParsePKIXPublicKey(der)
	if err != nil {
		return nil, ErrBadKey
	}
	ek, ok := pub.(*ecdsa.PublicKey)
	if !ok || ek.Curve != elliptic.P256() {
		return nil, ErrBadKey
	}
	again, err := x509.MarshalPKIXPublicKey(ek)
	if err != nil || !bytes.Equal(again, der) {
		return nil, ErrBadKey
	}
	return ek, nil
}

// PoPMessage builds label || nonce || spki.
func PoPMessage(label string, nonce, spki []byte) []byte {
	m := make([]byte, 0, len(label)+len(nonce)+len(spki))
	m = append(m, label...)
	m = append(m, nonce...)
	return append(m, spki...)
}

// VerifyPoP checks that the holder of spki's private key signed
// label || nonce || spki.
func VerifyPoP(label string, nonce, spki, sig []byte) error {
	pub, err := ParseDeviceSPKI(spki)
	if err != nil {
		return err
	}
	if len(nonce) != NonceSize || len(sig) == 0 || len(sig) > maxSigLen {
		return ErrBadProof
	}
	digest := sha256.Sum256(PoPMessage(label, nonce, spki))
	if !ecdsa.VerifyASN1(pub, digest[:], sig) {
		return ErrBadProof
	}
	return nil
}
