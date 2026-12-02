package server

import (
	"bufio"
	"bytes"
	"context"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/tls"
	"crypto/x509"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log/slog"
	"net"
	"path/filepath"
	"strings"
	"sync"
	"testing"
	"time"

	"foxidesk/relay/internal/certs"
	"foxidesk/relay/internal/idstore"
	"foxidesk/relay/internal/proto"
)

// ---- test relay ----

type syncBuffer struct {
	mu sync.Mutex
	b  bytes.Buffer
}

func (s *syncBuffer) Write(p []byte) (int, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.b.Write(p)
}

func (s *syncBuffer) String() string {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.b.String()
}

type testRelay struct {
	t    *testing.T
	srv  *Server
	addr string
	pin  [32]byte
	logs *syncBuffer
	done chan error
	once sync.Once
}

func testConfig() Config {
	c := DefaultConfig()
	c.HandshakeTimeout = 2 * time.Second
	c.PendingTimeout = 2 * time.Second
	c.WriteTimeout = 2 * time.Second
	c.ConnPerIP = 1000
	c.MaxConnsPerIP = 1000
	c.ConnectPerIP = 1000
	c.ConnectPerID = 1000
	c.NewIDPerIP = 1000
	c.NewIDGlobal = 1000
	return c
}

var (
	identOnce sync.Once
	ident     *certs.Identity
)

func testIdentity(t *testing.T) *certs.Identity {
	identOnce.Do(func() {
		var err error
		ident, err = certs.Generate(time.Now())
		if err != nil {
			panic(err)
		}
	})
	return ident
}

// startRelay runs a relay on 127.0.0.1:0 with ids.json in stateDir.
func startRelay(t *testing.T, cfg Config, stateDir string) *testRelay {
	t.Helper()
	ids, err := idstore.Open(filepath.Join(stateDir, "ids.json"), 0)
	if err != nil {
		t.Fatal(err)
	}
	logs := &syncBuffer{}
	log := slog.New(slog.NewJSONHandler(logs, &slog.HandlerOptions{Level: slog.LevelDebug}))
	id := testIdentity(t)
	srv := New(cfg, id, ids, log)
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	r := &testRelay{t: t, srv: srv, addr: ln.Addr().String(), pin: id.Pin, logs: logs, done: make(chan error, 1)}
	go func() { r.done <- srv.Serve(ln) }()
	t.Cleanup(r.stop)
	return r
}

// stop shuts the relay down; Shutdown returning means every connection
// goroutine has exited, so this doubles as a goroutine-leak check.
func (r *testRelay) stop() { r.once.Do(r.doStop) }

func (r *testRelay) doStop() {
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	err := r.srv.Shutdown(ctx)
	if err != nil && !errors.Is(err, ErrServerClosed) {
		r.t.Errorf("shutdown: %v", err)
	}
	select {
	case err := <-r.done:
		if !errors.Is(err, ErrServerClosed) {
			r.t.Errorf("serve: %v", err)
		}
	case <-time.After(5 * time.Second):
		r.t.Error("Serve did not return")
	}
}

// waitLog polls the log for a line containing all parts.
func (r *testRelay) waitLog(parts ...string) string {
	r.t.Helper()
	deadline := time.Now().Add(5 * time.Second)
	for time.Now().Before(deadline) {
		for _, line := range strings.Split(r.logs.String(), "\n") {
			ok := line != ""
			for _, p := range parts {
				ok = ok && strings.Contains(line, p)
			}
			if ok {
				return line
			}
		}
		time.Sleep(10 * time.Millisecond)
	}
	r.t.Fatalf("no log line with %q; logs:\n%s", parts, r.logs.String())
	return ""
}

// ---- test client ----

type client struct {
	t  *testing.T
	c  *tls.Conn
	br *bufio.Reader
}

func (r *testRelay) dial() *client {
	r.t.Helper()
	c, err := r.dialErr()
	if err != nil {
		r.t.Fatal(err)
	}
	return c
}

func (r *testRelay) dialErr() (*client, error) {
	pin := r.pin
	cfg := &tls.Config{
		MinVersion: tls.VersionTLS12,
		// The relay is verified by SPKI pin, exactly like the real client.
		InsecureSkipVerify: true,
		VerifyConnection: func(cs tls.ConnectionState) error {
			if len(cs.PeerCertificates) == 0 || sha256.Sum256(cs.PeerCertificates[0].RawSubjectPublicKeyInfo) != pin {
				return errors.New("pin mismatch")
			}
			return nil
		},
	}
	d := &net.Dialer{Timeout: 5 * time.Second}
	c, err := tls.DialWithDialer(d, "tcp", r.addr, cfg)
	if err != nil {
		return nil, err
	}
	_ = c.SetDeadline(time.Now().Add(10 * time.Second))
	cl := &client{t: r.t, c: c, br: proto.NewReader(c)}
	r.t.Cleanup(func() { _ = c.Close() })
	return cl, nil
}

func (c *client) sendRaw(s string) {
	c.t.Helper()
	if _, err := c.c.Write([]byte(s)); err != nil {
		c.t.Fatal(err)
	}
}

func (c *client) send(m map[string]any) {
	c.t.Helper()
	b, err := json.Marshal(m)
	if err != nil {
		c.t.Fatal(err)
	}
	c.sendRaw(string(b) + "\n")
}

func (c *client) recvErr() (*proto.Message, error) {
	line, err := proto.ReadLine(c.br)
	if err != nil {
		return nil, err
	}
	return proto.Parse(line)
}

func (c *client) recv() *proto.Message {
	c.t.Helper()
	m, err := c.recvErr()
	if err != nil {
		c.t.Fatalf("recv: %v", err)
	}
	return m
}

func (c *client) expect(typ string) *proto.Message {
	c.t.Helper()
	m := c.recv()
	if m.T != typ {
		c.t.Fatalf("got %+v, want type %q", m, typ)
	}
	return m
}

func (c *client) expectError(code string) {
	c.t.Helper()
	m := c.expect(proto.TypeError)
	if m.Code != code {
		c.t.Fatalf("error code %q, want %q", m.Code, code)
	}
}

// expectClosed asserts the relay closes the stream without sending anything.
func (c *client) expectClosed() {
	c.t.Helper()
	_ = c.c.SetReadDeadline(time.Now().Add(5 * time.Second))
	var b [1]byte
	n, err := c.br.Read(b[:])
	if n != 0 || err == nil || isTimeout(err) {
		c.t.Fatalf("expected close, got n=%d err=%v", n, err)
	}
}

// ---- simulated host ----

type hostKey struct {
	priv *ecdsa.PrivateKey
	spki []byte
}

func newHostKey(t *testing.T) *hostKey {
	t.Helper()
	k, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	spki, err := x509.MarshalPKIXPublicKey(&k.PublicKey)
	if err != nil {
		t.Fatal(err)
	}
	return &hostKey{priv: k, spki: spki}
}

func (k *hostKey) sign(t *testing.T, n []byte, pin [32]byte) []byte {
	t.Helper()
	h := sha256.New()
	h.Write([]byte("foxidesk-register-v1"))
	h.Write(n)
	h.Write(pin[:])
	sig, err := ecdsa.SignASN1(rand.Reader, k.priv, h.Sum(nil))
	if err != nil {
		t.Fatal(err)
	}
	return sig
}

// register performs §2.1 and returns the control client and the ID.
func (r *testRelay) register(k *hostKey) (*client, string) {
	r.t.Helper()
	c := r.dial()
	c.send(map[string]any{"t": "register", "v": 1, "pub": base64.StdEncoding.EncodeToString(k.spki)})
	ch := c.expect(proto.TypeChallenge)
	n, err := base64.StdEncoding.DecodeString(ch.N)
	if err != nil || len(n) != 32 {
		r.t.Fatalf("challenge: %v len=%d", err, len(n))
	}
	c.send(map[string]any{"t": "proof", "sig": base64.StdEncoding.EncodeToString(k.sign(r.t, n, r.pin))})
	m := c.expect(proto.TypeRegistered)
	if !proto.IsValidID(m.ID) {
		r.t.Fatalf("invalid id %q", m.ID)
	}
	// The control conn lives long; clear the client-side deadline.
	_ = c.c.SetDeadline(time.Time{})
	return c, m.ID
}

// pair runs a full connect/incoming/join and returns viewer and host data clients.
func (r *testRelay) pair(ctl *client, id string) (viewer, data *client, sid string) {
	r.t.Helper()
	viewer = r.dial()
	viewer.send(map[string]any{"t": "connect", "v": 1, "id": id})
	_ = ctl.c.SetReadDeadline(time.Now().Add(5 * time.Second))
	in := ctl.expect(proto.TypeIncoming)
	if !proto.IsValidSid(in.Sid) {
		r.t.Fatalf("bad sid %q", in.Sid)
	}
	data = r.dial()
	data.send(map[string]any{"t": "join", "v": 1, "sid": in.Sid})
	data.expect(proto.TypePaired)
	viewer.expect(proto.TypePaired)
	_ = viewer.c.SetDeadline(time.Time{})
	_ = data.c.SetDeadline(time.Time{})
	return viewer, data, in.Sid
}

// ---- tests ----

func TestPairAndRelay1MiB(t *testing.T) {
	r := startRelay(t, testConfig(), t.TempDir())
	ctl, id := r.register(newHostKey(t))
	viewer, data, sid := r.pair(ctl, id)

	const size = 1 << 20
	marker := []byte("SECRET-PAYLOAD-MARKER")
	up := make([]byte, size)
	down := make([]byte, size)
	_, _ = rand.Read(up)
	_, _ = rand.Read(down)
	copy(up[1000:], marker)
	copy(down[5000:], marker)

	// Both directions at once: proves the pipe is truly full duplex.
	var wg sync.WaitGroup
	errs := make(chan error, 4)
	transfer := func(src, dst *client, payload []byte) {
		wg.Add(2)
		go func() {
			defer wg.Done()
			_, err := src.c.Write(payload)
			errs <- err
		}()
		go func() {
			defer wg.Done()
			got := make([]byte, len(payload))
			_, err := io.ReadFull(dst.br, got)
			if err == nil && !bytes.Equal(got, payload) {
				err = errors.New("payload corrupted")
			}
			errs <- err
		}()
	}
	transfer(viewer, data, up)
	transfer(data, viewer, down)
	wg.Wait()
	close(errs)
	for err := range errs {
		if err != nil {
			t.Fatal(err)
		}
	}

	// Closing one side must close the other.
	_ = viewer.c.Close()
	data.expectClosed()

	line := r.waitLog(`"msg":"session_end"`, sid)
	for _, want := range []string{
		fmt.Sprintf(`"bytes_up":%d`, size),
		fmt.Sprintf(`"bytes_down":%d`, size),
		`"duration_ms":`,
	} {
		if !strings.Contains(line, want) {
			t.Errorf("session_end log %s lacks %s", line, want)
		}
	}
	if strings.Contains(r.logs.String(), string(marker)) {
		t.Fatal("payload bytes appeared in the log")
	}
}

func TestHostReconnectKeepsID(t *testing.T) {
	dir := t.TempDir()
	k := newHostKey(t)
	r := startRelay(t, testConfig(), dir)
	ctl1, id1 := r.register(k)

	ctl2, id2 := r.register(k)
	if id2 != id1 {
		t.Fatalf("reconnect got %s, want %s", id2, id1)
	}
	// Newest registration wins: the old control connection is closed.
	ctl1.expectClosed()
	r.waitLog("host_replaced", id1)

	// The new control conn is the live one: it gets the incoming.
	v, _, sid := r.pair(ctl2, id1)
	_ = v.c.Close()
	r.waitLog("session_end", sid)

	// A different key gets a different ID.
	_, other := r.register(newHostKey(t))
	if other == id1 {
		t.Fatal("two keys share an ID")
	}

	// After a relay restart the same key still maps to the same ID.
	r.stop()
	r2 := startRelay(t, testConfig(), dir)
	_, id3 := r2.register(k)
	if id3 != id1 {
		t.Fatalf("after restart got %s, want %s", id3, id1)
	}
}

func TestWrongSignatureRejected(t *testing.T) {
	r := startRelay(t, testConfig(), t.TempDir())
	k := newHostKey(t)
	c := r.dial()
	c.send(map[string]any{"t": "register", "v": 1, "pub": base64.StdEncoding.EncodeToString(k.spki)})
	ch := c.expect(proto.TypeChallenge)
	n, _ := base64.StdEncoding.DecodeString(ch.N)
	// Signed over the wrong relay pin (replay from another relay).
	var otherPin [32]byte
	c.send(map[string]any{"t": "proof", "sig": base64.StdEncoding.EncodeToString(k.sign(t, n, otherPin))})
	c.expectError(proto.CodeBadRequest)
	c.expectClosed()
	r.waitLog("bad_signature")

	// Signature by a different key than the announced pub.
	c = r.dial()
	c.send(map[string]any{"t": "register", "v": 1, "pub": base64.StdEncoding.EncodeToString(k.spki)})
	ch = c.expect(proto.TypeChallenge)
	n, _ = base64.StdEncoding.DecodeString(ch.N)
	c.send(map[string]any{"t": "proof", "sig": base64.StdEncoding.EncodeToString(newHostKey(t).sign(t, n, r.pin))})
	c.expectError(proto.CodeBadRequest)
}

func TestRegisterRejectsBadKeys(t *testing.T) {
	r := startRelay(t, testConfig(), t.TempDir())
	p384, err := ecdsa.GenerateKey(elliptic.P384(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	spki384, _ := x509.MarshalPKIXPublicKey(&p384.PublicKey)
	for name, pub := range map[string]string{
		"p384":    base64.StdEncoding.EncodeToString(spki384),
		"garbage": base64.StdEncoding.EncodeToString([]byte("not a key")),
		"not b64": "@@@",
		"missing": "",
	} {
		t.Run(name, func(t *testing.T) {
			c := r.dial()
			c.send(map[string]any{"t": "register", "v": 1, "pub": pub})
			c.expectError(proto.CodeBadRequest)
		})
	}
}

func TestOversizedLineCloses(t *testing.T) {
	r := startRelay(t, testConfig(), t.TempDir())
	c := r.dial()
	c.sendRaw(`{"t":"connect","v":1,"id":"` + strings.Repeat("1", 5*1024) + `"}` + "\n")
	c.expectClosed()
	r.waitLog("line_too_long")

	// The same limit applies on an established control connection.
	ctl, _ := r.register(newHostKey(t))
	ctl.sendRaw(strings.Repeat("x", proto.MaxLine+1))
	ctl.expectClosed()
}

func TestVersionAndBadFirstLine(t *testing.T) {
	r := startRelay(t, testConfig(), t.TempDir())
	c := r.dial()
	c.send(map[string]any{"t": "connect", "v": 2, "id": "123456789"})
	c.expectError(proto.CodeVersion)
	c.expectClosed()

	for _, line := range []string{
		`{"t":"connect","id":"123456789"}`,
		`{"t":"hello","v":1}`,
		`{"t":"connect","v":1,"id":"012345678"}`,
		`not json`,
	} {
		c := r.dial()
		c.sendRaw(line + "\n")
		c.expectError(proto.CodeBadRequest)
		c.expectClosed()
	}
}

// S3-10: a host may hand out its ID the moment it reads "registered"; a
// connect sent right then must find the host (it used to get "offline"
// because the host was published only after "registered" was written).
func TestConnectRightAfterRegisteredFindsHost(t *testing.T) {
	r := startRelay(t, testConfig(), t.TempDir())
	for i := 0; i < 20; i++ {
		ctl, id := r.register(newHostKey(t))
		viewer, data, _ := r.pair(ctl, id)
		_ = viewer.c.Close()
		_ = data.c.Close()
		_ = ctl.c.Close()
	}
}

func TestOffline(t *testing.T) {
	r := startRelay(t, testConfig(), t.TempDir())
	c := r.dial()
	c.send(map[string]any{"t": "connect", "v": 1, "id": "123456789"})
	c.expectError(proto.CodeOffline)

	// A host that disconnected is offline again.
	ctl, id := r.register(newHostKey(t))
	_ = ctl.c.Close()
	r.waitLog("host_closed", id)
	c = r.dial()
	c.send(map[string]any{"t": "connect", "v": 1, "id": id})
	c.expectError(proto.CodeOffline)
}

func TestTimeoutWhenHostNeverJoins(t *testing.T) {
	cfg := testConfig()
	cfg.PendingTimeout = 200 * time.Millisecond
	r := startRelay(t, cfg, t.TempDir())
	ctl, id := r.register(newHostKey(t))

	v := r.dial()
	v.send(map[string]any{"t": "connect", "v": 1, "id": id})
	in := ctl.expect(proto.TypeIncoming)
	v.expectError(proto.CodeTimeout)

	// A late join for the expired sid is rejected.
	d := r.dial()
	d.send(map[string]any{"t": "join", "v": 1, "sid": in.Sid})
	d.expectError(proto.CodeBadRequest)
}

func TestUnknownSid(t *testing.T) {
	r := startRelay(t, testConfig(), t.TempDir())
	for _, sid := range []string{"00112233445566778899aabbccddeeff", "nothex", ""} {
		d := r.dial()
		d.send(map[string]any{"t": "join", "v": 1, "sid": sid})
		d.expectError(proto.CodeBadRequest)
		d.expectClosed()
	}
}

func TestSidIsSingleUse(t *testing.T) {
	r := startRelay(t, testConfig(), t.TempDir())
	ctl, id := r.register(newHostKey(t))
	_, _, sid := r.pair(ctl, id)
	d := r.dial()
	d.send(map[string]any{"t": "join", "v": 1, "sid": sid})
	d.expectError(proto.CodeBadRequest)
}

func TestConnectRateLimits(t *testing.T) {
	cfg := testConfig()
	cfg.ConnectPerIP = 10
	cfg.ConnectPerID = 5
	r := startRelay(t, cfg, t.TempDir())

	// Per target ID: the 6th connect to the same ID is limited.
	for i := 0; i < 5; i++ {
		c := r.dial()
		c.send(map[string]any{"t": "connect", "v": 1, "id": "123456789"})
		c.expectError(proto.CodeOffline)
	}
	c := r.dial()
	c.send(map[string]any{"t": "connect", "v": 1, "id": "123456789"})
	c.expectError(proto.CodeRateLimited)

	// Per IP: 6 connects used so far; 4 more to other IDs pass, the 11th fails.
	for i := 0; i < 4; i++ {
		c := r.dial()
		c.send(map[string]any{"t": "connect", "v": 1, "id": fmt.Sprintf("2%08d", i)})
		c.expectError(proto.CodeOffline)
	}
	c = r.dial()
	c.send(map[string]any{"t": "connect", "v": 1, "id": "300000000"})
	c.expectError(proto.CodeRateLimited)
	r.waitLog("connect_failed", proto.CodeRateLimited)
}

func TestConnectionRateLimit(t *testing.T) {
	cfg := testConfig()
	cfg.ConnPerIP = 3
	r := startRelay(t, cfg, t.TempDir())
	for i := 0; i < 3; i++ {
		r.dial()
	}
	// The 4th connection is dropped before TLS.
	if _, err := r.dialErr(); err == nil {
		t.Fatal("4th connection was accepted")
	}
	r.waitLog("conn_rejected", proto.CodeRateLimited)
}

func TestConcurrentConnectionCap(t *testing.T) {
	cfg := testConfig()
	cfg.MaxConnsPerIP = 2
	r := startRelay(t, cfg, t.TempDir())
	a := r.dial()
	r.dial()
	if _, err := r.dialErr(); err == nil {
		t.Fatal("3rd concurrent connection was accepted")
	}
	// Freeing a slot lets a new connection in.
	_ = a.c.Close()
	deadline := time.Now().Add(5 * time.Second)
	for {
		if _, err := r.dialErr(); err == nil {
			break
		}
		if time.Now().After(deadline) {
			t.Fatal("slot never released")
		}
		time.Sleep(20 * time.Millisecond)
	}
}

func TestBusy(t *testing.T) {
	cfg := testConfig()
	cfg.MaxPendingPerHost = 1
	r := startRelay(t, cfg, t.TempDir())
	ctl, id := r.register(newHostKey(t))
	v1 := r.dial()
	v1.send(map[string]any{"t": "connect", "v": 1, "id": id})
	ctl.expect(proto.TypeIncoming)
	v2 := r.dial()
	v2.send(map[string]any{"t": "connect", "v": 1, "id": id})
	v2.expectError(proto.CodeBusy)
}

func TestControlKeepaliveAndIdle(t *testing.T) {
	cfg := testConfig()
	cfg.ControlIdle = 300 * time.Millisecond
	r := startRelay(t, cfg, t.TempDir())
	ctl, id := r.register(newHostKey(t))
	for i := 0; i < 3; i++ {
		time.Sleep(150 * time.Millisecond)
		ctl.send(map[string]any{"t": "ping"})
		ctl.expect(proto.TypePong)
	}
	ctl.expectClosed()
	r.waitLog("host_closed", id, `"code":"idle"`)
}

func TestControlRejectsUnknownMessage(t *testing.T) {
	r := startRelay(t, testConfig(), t.TempDir())
	ctl, _ := r.register(newHostKey(t))
	ctl.send(map[string]any{"t": "connect", "v": 1, "id": "123456789"})
	ctl.expectError(proto.CodeBadRequest)
	ctl.expectClosed()
}

func TestSessionIdleTimeout(t *testing.T) {
	cfg := testConfig()
	cfg.SessionIdle = 300 * time.Millisecond
	r := startRelay(t, cfg, t.TempDir())
	ctl, id := r.register(newHostKey(t))
	v, d, sid := r.pair(ctl, id)

	// Traffic in one direction only keeps the session alive.
	for i := 0; i < 4; i++ {
		time.Sleep(150 * time.Millisecond)
		v.sendRaw("k")
		var b [1]byte
		if _, err := io.ReadFull(d.br, b[:]); err != nil {
			t.Fatalf("session died while active: %v", err)
		}
	}
	v.expectClosed()
	d.expectClosed()
	r.waitLog("session_end", sid, `"code":"idle"`)
}

func TestShutdownWaitsThenForcesSessions(t *testing.T) {
	r := startRelay(t, testConfig(), t.TempDir())
	ctl, id := r.register(newHostKey(t))
	v, d, _ := r.pair(ctl, id)

	ctx, cancel := context.WithTimeout(context.Background(), 200*time.Millisecond)
	defer cancel()
	start := time.Now()
	err := r.srv.Shutdown(ctx)
	if !errors.Is(err, context.DeadlineExceeded) {
		t.Fatalf("shutdown err = %v", err)
	}
	if time.Since(start) < 200*time.Millisecond {
		t.Fatal("shutdown did not wait for the paired session")
	}
	ctl.expectClosed()
	v.expectClosed()
	d.expectClosed()
	r.waitLog("shutdown_forced")
}

func TestHandshakeTimeout(t *testing.T) {
	cfg := testConfig()
	cfg.HandshakeTimeout = 200 * time.Millisecond
	r := startRelay(t, cfg, t.TempDir())
	c := r.dial()
	c.expectClosed() // never sent a line

	// Raw TCP that never starts TLS is cut too.
	raw, err := net.Dial("tcp", r.addr)
	if err != nil {
		t.Fatal(err)
	}
	defer raw.Close()
	_ = raw.SetReadDeadline(time.Now().Add(5 * time.Second))
	if _, err := raw.Read(make([]byte, 1)); err == nil || isTimeout(err) {
		t.Fatalf("raw conn not closed: %v", err)
	}
}

// registerExpectError runs §2.1 up to the proof and expects an error code.
func (r *testRelay) registerExpectError(k *hostKey, code string) {
	r.t.Helper()
	c := r.dial()
	c.send(map[string]any{"t": "register", "v": 1, "pub": base64.StdEncoding.EncodeToString(k.spki)})
	ch := c.expect(proto.TypeChallenge)
	n, _ := base64.StdEncoding.DecodeString(ch.N)
	c.send(map[string]any{"t": "proof", "sig": base64.StdEncoding.EncodeToString(k.sign(r.t, n, r.pin))})
	c.expectError(code)
	c.expectClosed()
}

// S1-4: minting new IDs is rate limited per IP; known keys are not affected.
func TestNewIDRateLimitPerIP(t *testing.T) {
	cfg := testConfig()
	cfg.NewIDPerIP = 2
	r := startRelay(t, cfg, t.TempDir())
	known := newHostKey(t)
	ctl, id := r.register(known)
	_ = ctl.c.Close()
	r.register(newHostKey(t))
	r.registerExpectError(newHostKey(t), proto.CodeRateLimited)
	r.waitLog("handshake_failed", "new_id_rate_limited")
	if n := r.srv.ids.Len(); n != 2 {
		t.Fatalf("ids.json has %d entries, want 2", n)
	}
	// A host whose key already has an ID can always come back.
	_, again := r.register(known)
	if again != id {
		t.Fatalf("known key got %s, want %s", again, id)
	}
}

// S1-4: a global budget stops many addresses from growing ids.json quickly.
func TestNewIDRateLimitGlobal(t *testing.T) {
	cfg := testConfig()
	cfg.NewIDGlobal = 1
	r := startRelay(t, cfg, t.TempDir())
	r.register(newHostKey(t))
	r.registerExpectError(newHostKey(t), proto.CodeRateLimited)
}

// S1-4: total open connections are capped over all IPs (botnet / fd exhaustion).
func TestGlobalConnectionCap(t *testing.T) {
	cfg := testConfig()
	cfg.MaxConns = 2
	r := startRelay(t, cfg, t.TempDir())
	r.dial()
	r.dial()
	if _, err := r.dialErr(); err == nil {
		t.Fatal("3rd connection was accepted")
	}
	r.waitLog("conn_rejected", "too_many_conns_total")
}

// S1-4: client-controlled strings never reach the log (log injection,
// content leakage). Only validated IDs/sids and fixed codes are logged.
func TestUntrustedStringsAreNeverLogged(t *testing.T) {
	r := startRelay(t, testConfig(), t.TempDir())
	const marker = "EVIL-MARKER"
	for _, m := range []map[string]any{
		{"t": "connect", "v": 1, "id": marker + "\n{\"event\":\"forged\"}"},
		{"t": "join", "v": 1, "sid": marker},
		{"t": "register", "v": 1, "pub": marker},
		{"t": marker, "v": 1},
		{"t": "connect", "v": 2, "id": marker},
	} {
		c := r.dial()
		c.send(m)
		_, _ = c.recvErr()
	}
	c := r.dial()
	c.sendRaw(`{"t":"connect","v":1,"id":"` + marker + strings.Repeat("x", 5000) + "\n")
	r.waitLog("handshake_failed", "line_too_long")
	r.waitLog("join_failed")
	if strings.Contains(r.logs.String(), marker) || strings.Contains(r.logs.String(), "forged") {
		t.Fatalf("untrusted input reached the log:\n%s", r.logs.String())
	}
}
