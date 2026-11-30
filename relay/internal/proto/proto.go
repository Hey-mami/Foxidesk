// Package proto implements the line-JSON relay handshake of docs/protocol.md §2.
//
// Everything that arrives from the network is hostile: lines are bounded,
// fields are validated by format and size before anything else looks at them,
// and parse errors never echo input back (so nothing from a client can end up
// in a log line through an error string).
package proto

import (
	"bufio"
	"encoding/base64"
	"encoding/json"
	"errors"
	"io"
)

// Version is the only handshake protocol version this relay speaks.
const Version = 1

// MaxLine is the maximum handshake line size in bytes, including the trailing '\n'.
const MaxLine = 4096

// Message types (the "t" field).
const (
	TypeRegister   = "register"
	TypeChallenge  = "challenge"
	TypeProof      = "proof"
	TypeRegistered = "registered"
	TypePing       = "ping"
	TypePong       = "pong"
	TypeIncoming   = "incoming"
	TypeConnect    = "connect"
	TypeJoin       = "join"
	TypePaired     = "paired"
	TypeError      = "error"
)

// Error codes sent in {"t":"error","code":...}.
const (
	CodeVersion     = "version"
	CodeBadRequest  = "bad_request"
	CodeOffline     = "offline"
	CodeRateLimited = "rate_limited"
	CodeTimeout     = "timeout"
	CodeBusy        = "busy"
)

// Size limits for decoded binary fields. They are far above what a valid
// message needs but keep attackers from making us parse large blobs.
const (
	// A P-256 SPKI DER is 91 bytes; allow some slack for odd but valid encodings.
	maxPubLen = 256
	// A DER ECDSA P-256 signature is at most 72 bytes.
	maxSigLen = 80
	// ChallengeLen is the size of the random register challenge.
	ChallengeLen = 32
)

// Errors returned by ReadLine and Parse. They intentionally carry no input data.
var (
	ErrLineTooLong = errors.New("proto: line too long")
	ErrBadRequest  = errors.New("proto: bad request")
	ErrVersion     = errors.New("proto: unsupported version")
)

// NewReader returns a reader whose buffer is exactly MaxLine bytes, so that
// ReadLine can enforce the limit without ever allocating more.
func NewReader(r io.Reader) *bufio.Reader {
	return bufio.NewReaderSize(r, MaxLine)
}

// ReadLine reads one '\n'-terminated line from br, which must come from
// NewReader. The returned slice (without the '\n' and an optional '\r')
// is only valid until the next read on br.
//
// A line that does not fit into MaxLine bytes yields ErrLineTooLong; the
// caller must then close the connection (the stream cannot be resynchronised).
func ReadLine(br *bufio.Reader) ([]byte, error) {
	if br.Size() != MaxLine {
		// Defensive: a bigger buffer would silently raise the limit.
		return nil, errors.New("proto: reader buffer must be MaxLine bytes")
	}
	line, err := br.ReadSlice('\n')
	switch {
	case errors.Is(err, bufio.ErrBufferFull):
		return nil, ErrLineTooLong
	case err != nil:
		if errors.Is(err, io.EOF) && len(line) > 0 {
			// A partial line at EOF is a truncated message, not a clean close.
			return nil, io.ErrUnexpectedEOF
		}
		return nil, err
	}
	line = line[:len(line)-1]
	if n := len(line); n > 0 && line[n-1] == '\r' {
		line = line[:n-1]
	}
	return line, nil
}

// Message is the union of all handshake fields. Unknown JSON fields are ignored.
type Message struct {
	T    string `json:"t"`
	V    *int   `json:"v,omitempty"`
	Pub  string `json:"pub,omitempty"`
	N    string `json:"n,omitempty"`
	Sig  string `json:"sig,omitempty"`
	ID   string `json:"id,omitempty"`
	Sid  string `json:"sid,omitempty"`
	Code string `json:"code,omitempty"`
}

// Parse decodes one handshake line. It only checks that the line is a JSON
// object with a string "t"; per-type validation is done by the Validate*
// helpers so that each state of the handshake decides what it accepts.
func Parse(line []byte) (*Message, error) {
	var m Message
	if err := json.Unmarshal(line, &m); err != nil {
		return nil, ErrBadRequest
	}
	if m.T == "" {
		return nil, ErrBadRequest
	}
	return &m, nil
}

// CheckVersion enforces the mandatory "v" field on the first line of a
// connection. A missing field is malformed; a different number is a version
// mismatch so that newer clients get a meaningful answer.
func (m *Message) CheckVersion() error {
	if m.V == nil {
		return ErrBadRequest
	}
	if *m.V != Version {
		return ErrVersion
	}
	return nil
}

// IsValidID reports whether s is a 9-digit decimal ID whose first digit is 1-9.
func IsValidID(s string) bool {
	if len(s) != 9 || s[0] < '1' || s[0] > '9' {
		return false
	}
	for i := 1; i < len(s); i++ {
		if s[i] < '0' || s[i] > '9' {
			return false
		}
	}
	return true
}

// IsValidSid reports whether s is exactly 32 lowercase hex characters.
func IsValidSid(s string) bool {
	return isLowerHex(s, 32)
}

// IsValidKeyHash reports whether s is a lowercase hex SHA-256 (64 chars).
func IsValidKeyHash(s string) bool {
	return isLowerHex(s, 64)
}

func isLowerHex(s string, n int) bool {
	if len(s) != n {
		return false
	}
	for i := 0; i < len(s); i++ {
		c := s[i]
		if (c < '0' || c > '9') && (c < 'a' || c > 'f') {
			return false
		}
	}
	return true
}

// DecodePub returns the raw SPKI DER bytes of a register message.
// Only the size and base64 form are checked here; key parsing is the caller's job.
func (m *Message) DecodePub() ([]byte, error) {
	return decodeB64(m.Pub, maxPubLen)
}

// DecodeSig returns the raw DER signature of a proof message.
func (m *Message) DecodeSig() ([]byte, error) {
	return decodeB64(m.Sig, maxSigLen)
}

// decodeB64 decodes standard padded base64 and rejects empty or oversized values.
// The encoded-length check happens before decoding so we never allocate for junk.
func decodeB64(s string, maxLen int) ([]byte, error) {
	if s == "" || len(s) > base64.StdEncoding.EncodedLen(maxLen) {
		return nil, ErrBadRequest
	}
	b, err := base64.StdEncoding.Strict().DecodeString(s)
	if err != nil || len(b) == 0 || len(b) > maxLen {
		return nil, ErrBadRequest
	}
	return b, nil
}

// Encode renders m as a single line terminated by '\n'.
func Encode(m *Message) []byte {
	b, err := json.Marshal(m)
	if err != nil {
		// Message only has string/int fields; Marshal cannot fail.
		panic("proto: marshal: " + err.Error())
	}
	return append(b, '\n')
}

// Error builds an error message for code.
func Error(code string) *Message { return &Message{T: TypeError, Code: code} }

// CodeFor maps a parse/validation error to the error code sent to the client.
func CodeFor(err error) string {
	if errors.Is(err, ErrVersion) {
		return CodeVersion
	}
	return CodeBadRequest
}
