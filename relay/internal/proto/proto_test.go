package proto

import (
	"bytes"
	"errors"
	"io"
	"strings"
	"testing"
)

func TestReadLineLimits(t *testing.T) {
	tests := []struct {
		name    string
		in      string
		want    string
		wantErr error
	}{
		{"simple", "abc\n", "abc", nil},
		{"crlf", "abc\r\n", "abc", nil},
		{"empty line", "\n", "", nil},
		{"exactly max incl newline", strings.Repeat("a", MaxLine-1) + "\n", strings.Repeat("a", MaxLine-1), nil},
		{"one over max", strings.Repeat("a", MaxLine) + "\n", "", ErrLineTooLong},
		{"5 KB", strings.Repeat("a", 5*1024) + "\n", "", ErrLineTooLong},
		{"no newline at EOF", "abc", "", io.ErrUnexpectedEOF},
		{"clean EOF", "", "", io.EOF},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			br := NewReader(strings.NewReader(tt.in))
			got, err := ReadLine(br)
			if !errors.Is(err, tt.wantErr) {
				t.Fatalf("err = %v, want %v", err, tt.wantErr)
			}
			if err == nil && string(got) != tt.want {
				t.Fatalf("got %q, want %q", got, tt.want)
			}
		})
	}
}

func TestReadLineLeavesRestBuffered(t *testing.T) {
	br := NewReader(strings.NewReader("{\"t\":\"x\"}\nRAW"))
	if _, err := ReadLine(br); err != nil {
		t.Fatal(err)
	}
	rest, _ := io.ReadAll(br)
	if string(rest) != "RAW" {
		t.Fatalf("rest = %q", rest)
	}
}

func TestParse(t *testing.T) {
	ok := []string{
		`{"t":"connect","v":1,"id":"482913075"}`,
		`{"t":"ping"}`,
		`{"t":"join","v":1,"sid":"00112233445566778899aabbccddeeff","extra":{"a":[1,2]}}`,
	}
	for _, s := range ok {
		if _, err := Parse([]byte(s)); err != nil {
			t.Errorf("Parse(%s) = %v", s, err)
		}
	}
	bad := []string{``, `null`, `[]`, `{}`, `{"t":""}`, `{"t":1}`, `{"t":"x","v":"1"}`, `{"t":"x","v":1.5}`, `{"t":"x"`, `"t"`}
	for _, s := range bad {
		if _, err := Parse([]byte(s)); !errors.Is(err, ErrBadRequest) {
			t.Errorf("Parse(%s) = %v, want ErrBadRequest", s, err)
		}
	}
}

func TestCheckVersion(t *testing.T) {
	cases := map[string]error{
		`{"t":"x","v":1}`: nil,
		`{"t":"x","v":2}`: ErrVersion,
		`{"t":"x","v":0}`: ErrVersion,
		`{"t":"x"}`:       ErrBadRequest,
	}
	for in, want := range cases {
		m, err := Parse([]byte(in))
		if err != nil {
			t.Fatal(err)
		}
		if got := m.CheckVersion(); !errors.Is(got, want) {
			t.Errorf("%s: got %v want %v", in, got, want)
		}
	}
	if CodeFor(ErrVersion) != CodeVersion || CodeFor(ErrBadRequest) != CodeBadRequest {
		t.Error("CodeFor mapping")
	}
}

func TestValidators(t *testing.T) {
	ids := map[string]bool{
		"482913075": true, "100000000": true, "999999999": true,
		"082913075": false, "48291307": false, "4829130755": false, "48291307a": false, "": false, "４82913075": false,
	}
	for s, want := range ids {
		if IsValidID(s) != want {
			t.Errorf("IsValidID(%q) != %v", s, want)
		}
	}
	sids := map[string]bool{
		"00112233445566778899aabbccddeeff":  true,
		"00112233445566778899AABBCCDDEEFF":  false,
		"00112233445566778899aabbccddeef":   false,
		"00112233445566778899aabbccddeefg":  false,
		"00112233445566778899aabbccddeeff0": false,
	}
	for s, want := range sids {
		if IsValidSid(s) != want {
			t.Errorf("IsValidSid(%q) != %v", s, want)
		}
	}
}

func TestDecodeB64Limits(t *testing.T) {
	m := &Message{Sig: "AAAA"}
	if b, err := m.DecodeSig(); err != nil || len(b) != 3 {
		t.Fatalf("decode: %v %v", b, err)
	}
	for _, s := range []string{"", "!!!!", "AAA", strings.Repeat("A", 200)} {
		m := &Message{Sig: s, Pub: s}
		if _, err := m.DecodeSig(); err == nil {
			t.Errorf("DecodeSig(%q) accepted", s)
		}
	}
	m = &Message{Pub: strings.Repeat("A", 1000)}
	if _, err := m.DecodePub(); err == nil {
		t.Error("oversized pub accepted")
	}
}

func TestEncode(t *testing.T) {
	got := Encode(Error(CodeOffline))
	if !bytes.Equal(got, []byte(`{"t":"error","code":"offline"}`+"\n")) {
		t.Fatalf("got %s", got)
	}
	got = Encode(&Message{T: TypeIncoming, Sid: "ab"})
	if string(got) != `{"t":"incoming","sid":"ab"}`+"\n" {
		t.Fatalf("got %s", got)
	}
}

// FuzzHandshakeLine feeds arbitrary bytes through the line reader, the
// parser and every validator. It must never panic, and anything accepted
// must satisfy the documented invariants.
func FuzzHandshakeLine(f *testing.F) {
	for _, s := range []string{
		`{"t":"register","v":1,"pub":"MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE"}` + "\n",
		`{"t":"proof","sig":"MEUCIQ=="}` + "\n",
		`{"t":"connect","v":1,"id":"482913075"}` + "\n",
		`{"t":"join","v":1,"sid":"00112233445566778899aabbccddeeff"}` + "\n",
		`{"t":"ping"}` + "\r\n",
		"\n",
		`{"t":"x","v":1e999}` + "\n",
	} {
		f.Add([]byte(s))
	}
	f.Fuzz(func(t *testing.T, data []byte) {
		br := NewReader(bytes.NewReader(data))
		for {
			line, err := ReadLine(br)
			if err != nil {
				return
			}
			if len(line) >= MaxLine {
				t.Fatalf("line of %d bytes accepted", len(line))
			}
			m, err := Parse(line)
			if err != nil {
				continue
			}
			if m.T == "" {
				t.Fatal("empty type accepted")
			}
			if err := m.CheckVersion(); err == nil && *m.V != Version {
				t.Fatal("wrong version accepted")
			}
			if IsValidID(m.ID) && (len(m.ID) != 9 || m.ID[0] == '0') {
				t.Fatalf("bad id accepted: %q", m.ID)
			}
			if IsValidSid(m.Sid) && len(m.Sid) != 32 {
				t.Fatalf("bad sid accepted: %q", m.Sid)
			}
			if b, err := m.DecodePub(); err == nil && (len(b) == 0 || len(b) > maxPubLen) {
				t.Fatal("pub size limit")
			}
			if b, err := m.DecodeSig(); err == nil && (len(b) == 0 || len(b) > maxSigLen) {
				t.Fatal("sig size limit")
			}
			// Re-encoding what we parsed must never fail or panic.
			_ = Encode(m)
		}
	})
}
