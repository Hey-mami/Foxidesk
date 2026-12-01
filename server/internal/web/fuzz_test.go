package web

import (
	"encoding/base64"
	"strings"
	"testing"
	"unicode/utf8"

	"foxidesk/server/internal/ca"
)

// FuzzParseEnrollRequest: the unauthenticated enrollment decoder must never
// panic, and anything it accepts must satisfy the documented limits.
func FuzzParseEnrollRequest(f *testing.F) {
	nonce := base64.StdEncoding.EncodeToString(make([]byte, 32))
	f.Add([]byte(`{"code":"ABCD-EFGH-IJKL-MNOP","spki":"AAAA","nonce":"` + nonce + `","signature":"AAAA","name":"PC"}`))
	f.Add([]byte(`{"code":"abcd efgh ijkl mnop","spki":"","nonce":"","signature":""}`))
	f.Add([]byte(`{"code":1}`))
	f.Add([]byte(`{} {}`))
	f.Add([]byte(`{"name":"\u202e"}`))
	f.Add([]byte(``))
	f.Fuzz(func(t *testing.T, data []byte) {
		in, err := parseEnrollRequest(data)
		if err != nil {
			return
		}
		if len(in.codeHash) != 64 {
			t.Fatalf("code hash %q", in.codeHash)
		}
		if len(in.pop.nonce) != ca.NonceSize || len(in.pop.spki) == 0 || len(in.pop.spki) > 256 || len(in.pop.sig) == 0 || len(in.pop.sig) > 80 {
			t.Fatalf("limits: %d %d %d", len(in.pop.nonce), len(in.pop.spki), len(in.pop.sig))
		}
		if !utf8.ValidString(in.name) || utf8.RuneCountInString(in.name) > 64 || strings.TrimSpace(in.name) == "" {
			t.Fatalf("name %q", in.name)
		}
		if _, ok := cleanText(in.name, 1, 64); !ok {
			t.Fatalf("name not clean %q", in.name)
		}
	})
}

func TestNormalizeEnrollCode(t *testing.T) {
	for in, want := range map[string]string{
		"ABCD-EFGH-IJKL-MNOP": "ABCDEFGHIJKLMNOP",
		"abcd efgh ijkl mnop": "ABCDEFGHIJKLMNOP",
		"ABCD-EFGH-IJKL-MNO":  "",
		"ABCD-EFGH-IJKL-MNO1": "", // 1 is not base32
		"ABCD-EFGH-IJKL-MNOÇ": "",
	} {
		got, ok := normalizeEnrollCode(in)
		if got != want || ok != (want != "") {
			t.Errorf("%q → %q %v", in, got, ok)
		}
	}
	c, err := newEnrollCode()
	if err != nil {
		t.Fatal(err)
	}
	if _, ok := normalizeEnrollCode(c); !ok || len(c) != 19 {
		t.Fatalf("generated code %q", c)
	}
}
