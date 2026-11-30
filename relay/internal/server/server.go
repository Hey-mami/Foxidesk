// Package server is the FoxiDesk relay: it authenticates hosts, pairs a
// viewer connection with a host data connection and then copies raw bytes
// between them. It never inspects, stores or logs the relayed bytes; only
// metadata (IP, ID, session ID, byte counts, durations, error codes).
package server

import (
	"bufio"
	"context"
	"crypto/tls"
	"errors"
	"log/slog"
	"net"
	"sync"
	"sync/atomic"
	"time"

	"foxidesk/relay/internal/certs"
	"foxidesk/relay/internal/idstore"
	"foxidesk/relay/internal/proto"
	"foxidesk/relay/internal/ratelimit"
)

// ErrServerClosed is returned by Serve after Shutdown.
var ErrServerClosed = errors.New("server: closed")

// Server is the relay. Create it with New, run it with Serve, stop it with Shutdown.
type Server struct {
	cfg    Config
	tlsCfg *tls.Config
	pin    [32]byte
	ids    *idstore.Store
	log    *slog.Logger

	connRate     *ratelimit.Limiter // new connections per IP
	connectIP    *ratelimit.Limiter // viewer connects per IP
	connectID    *ratelimit.Limiter // viewer connects per target ID
	concurrentIP *ratelimit.Counter // open connections per IP
	newIDIP      *ratelimit.Limiter // new IDs per IP
	newIDGlobal  *ratelimit.Limiter // new IDs overall (single key)

	quit chan struct{} // closed by Shutdown
	wg   sync.WaitGroup

	mu         sync.Mutex
	closed     bool
	listener   net.Listener
	conns      map[*conn]struct{}
	hosts      map[string]*hostCtl // id -> current control connection
	pending    map[string]*pending // sid -> waiting viewer
	pendingCnt map[string]int      // id -> number of waiting viewers
}

// New creates a relay server.
func New(cfg Config, ident *certs.Identity, ids *idstore.Store, log *slog.Logger) *Server {
	return &Server{
		cfg: cfg,
		tlsCfg: &tls.Config{
			MinVersion:   tls.VersionTLS12,
			Certificates: []tls.Certificate{ident.Cert},
		},
		pin:          ident.Pin,
		ids:          ids,
		log:          log,
		connRate:     ratelimit.New(cfg.ConnPerIP, cfg.RateWindow),
		connectIP:    ratelimit.New(cfg.ConnectPerIP, cfg.RateWindow),
		connectID:    ratelimit.New(cfg.ConnectPerID, cfg.RateWindow),
		concurrentIP: ratelimit.NewCounter(cfg.MaxConnsPerIP),
		newIDIP:      ratelimit.New(cfg.NewIDPerIP, cfg.NewIDWindow),
		newIDGlobal:  ratelimit.New(cfg.NewIDGlobal, cfg.NewIDWindow),
		quit:         make(chan struct{}),
		conns:        make(map[*conn]struct{}),
		hosts:        make(map[string]*hostCtl),
		pending:      make(map[string]*pending),
		pendingCnt:   make(map[string]int),
	}
}

// conn is one accepted client connection.
type conn struct {
	raw     net.Conn
	tls     *tls.Conn
	br      *bufio.Reader // bounded line reader; also the byte source after pairing
	ip      string        // for logs
	key     string        // rate-limit key (IP or IPv6 /64)
	paired  atomic.Bool   // true once raw byte copying started
	start   time.Time
	writeTO time.Duration
}

// writeMsg sends one handshake line with a bounded write deadline.
// Callers that share a conn between goroutines must serialise calls.
func (c *conn) writeMsg(m *proto.Message) error {
	if err := c.tls.SetWriteDeadline(time.Now().Add(c.writeTO)); err != nil {
		return err
	}
	_, err := c.tls.Write(proto.Encode(m))
	return err
}

// sendError writes an error line; failures are ignored because the
// connection is about to be closed anyway.
func (c *conn) sendError(code string) {
	_ = c.writeMsg(proto.Error(code))
}

// readMsg reads and parses one handshake line.
func (c *conn) readMsg() (*proto.Message, error) {
	line, err := proto.ReadLine(c.br)
	if err != nil {
		return nil, err
	}
	return proto.Parse(line)
}

// Serve accepts connections on ln (plain TCP; TLS is added here) until
// Shutdown is called. It always closes ln.
func (s *Server) Serve(ln net.Listener) error {
	s.mu.Lock()
	if s.closed {
		s.mu.Unlock()
		_ = ln.Close()
		return ErrServerClosed
	}
	s.listener = ln
	// Holding a count while accepting makes the wg.Add calls below legal
	// even while Shutdown is already in wg.Wait.
	s.wg.Add(1)
	s.mu.Unlock()
	defer s.wg.Done()

	var backoff time.Duration
	for {
		raw, err := ln.Accept()
		if err != nil {
			if s.isClosed() {
				return ErrServerClosed
			}
			// EMFILE, ECONNABORTED etc. are transient: back off instead of
			// spinning or giving up.
			backoff = nextBackoff(backoff)
			s.log.Error("accept_error", "err", err.Error())
			if !s.sleep(backoff) {
				return ErrServerClosed
			}
			continue
		}
		backoff = 0
		s.admit(raw)
	}
}

func nextBackoff(d time.Duration) time.Duration {
	if d == 0 {
		return 5 * time.Millisecond
	}
	if d *= 2; d > time.Second {
		d = time.Second
	}
	return d
}

// sleep waits d or until shutdown; it reports false on shutdown.
func (s *Server) sleep(d time.Duration) bool {
	t := time.NewTimer(d)
	defer t.Stop()
	select {
	case <-t.C:
		return true
	case <-s.quit:
		return false
	}
}

func (s *Server) isClosed() bool {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.closed
}

// admit applies the per-IP connection limits before spending any CPU on
// TLS, then starts the connection goroutine. Over-limit connections are
// closed without a TLS handshake: answering them would cost more than the
// attacker pays to open them.
func (s *Server) admit(raw net.Conn) {
	addr := raw.RemoteAddr()
	key := ratelimit.KeyForAddr(addr)
	ip := ratelimit.IPString(addr)

	if !s.concurrentIP.Acquire(key) {
		s.log.Warn("conn_rejected", "ip", ip, "code", "too_many_conns")
		_ = raw.Close()
		return
	}
	if !s.connRate.Allow(key) {
		s.concurrentIP.Release(key)
		s.log.Warn("conn_rejected", "ip", ip, "code", proto.CodeRateLimited)
		_ = raw.Close()
		return
	}

	c := &conn{
		raw:     raw,
		tls:     tls.Server(raw, s.tlsCfg),
		ip:      ip,
		key:     key,
		start:   time.Now(),
		writeTO: s.cfg.WriteTimeout,
	}
	c.br = proto.NewReader(c.tls)

	s.mu.Lock()
	if s.closed {
		s.mu.Unlock()
		s.concurrentIP.Release(key)
		_ = raw.Close()
		return
	}
	if s.cfg.MaxConns > 0 && len(s.conns) >= s.cfg.MaxConns {
		s.mu.Unlock()
		s.concurrentIP.Release(key)
		_ = raw.Close()
		s.log.Warn("conn_rejected", "ip", ip, "code", "too_many_conns_total")
		return
	}
	s.conns[c] = struct{}{}
	s.wg.Add(1)
	s.mu.Unlock()

	go func() {
		defer s.wg.Done()
		defer s.forget(c)
		s.handle(c)
	}()
}

// forget closes c and releases its bookkeeping.
func (s *Server) forget(c *conn) {
	_ = c.tls.Close()
	_ = c.raw.Close() // tls.Close may skip closing raw if the handshake never ran
	s.mu.Lock()
	delete(s.conns, c)
	s.mu.Unlock()
	s.concurrentIP.Release(c.key)
}

// handle runs the handshake and dispatches on the first message type.
func (s *Server) handle(c *conn) {
	// One deadline for TLS handshake plus first line(s) (§2: 10 s total).
	_ = c.raw.SetDeadline(time.Now().Add(s.cfg.HandshakeTimeout))

	ctx, cancel := context.WithTimeout(context.Background(), s.cfg.HandshakeTimeout)
	err := c.tls.HandshakeContext(ctx)
	cancel()
	if err != nil {
		// Scanners and wrong-pin clients end up here; keep it at debug.
		s.log.Debug("tls_failed", "ip", c.ip)
		return
	}

	m, err := c.readMsg()
	if err != nil {
		s.rejectHandshake(c, err)
		return
	}
	if err := m.CheckVersion(); err != nil {
		s.rejectHandshake(c, err)
		return
	}
	switch m.T {
	case proto.TypeRegister:
		s.handleRegister(c, m)
	case proto.TypeConnect:
		s.handleConnect(c, m)
	case proto.TypeJoin:
		s.handleJoin(c, m)
	default:
		s.rejectHandshake(c, proto.ErrBadRequest)
	}
}

// rejectHandshake answers a broken handshake with an error code (unless the
// stream itself is broken) and logs only the code.
func (s *Server) rejectHandshake(c *conn, err error) {
	code := proto.CodeFor(err)
	switch {
	case errors.Is(err, proto.ErrLineTooLong):
		code = "line_too_long" // log only; the stream is unusable, just close
	case errors.Is(err, proto.ErrBadRequest), errors.Is(err, proto.ErrVersion):
		c.sendError(code)
	default:
		code = "read_failed" // EOF, timeout, reset
	}
	s.log.Info("handshake_failed", "ip", c.ip, "code", code)
}

// Shutdown stops accepting, closes everything that is not a paired session
// immediately, waits for paired sessions until ctx is done and then
// force-closes the rest.
func (s *Server) Shutdown(ctx context.Context) error {
	s.mu.Lock()
	if s.closed {
		s.mu.Unlock()
		return ErrServerClosed
	}
	s.closed = true
	close(s.quit)
	if s.listener != nil {
		_ = s.listener.Close()
	}
	for c := range s.conns {
		if !c.paired.Load() {
			_ = c.raw.Close()
		}
	}
	s.mu.Unlock()

	done := make(chan struct{})
	go func() { s.wg.Wait(); close(done) }()
	select {
	case <-done:
		return nil
	case <-ctx.Done():
	}

	s.mu.Lock()
	n := len(s.conns)
	for c := range s.conns {
		_ = c.raw.Close()
	}
	s.mu.Unlock()
	s.log.Warn("shutdown_forced", "sessions", n)
	<-done
	return ctx.Err()
}
