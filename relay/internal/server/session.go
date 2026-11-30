package server

import (
	"crypto/rand"
	"encoding/hex"
	"errors"
	"net"
	"time"

	"foxidesk/relay/internal/proto"
)

// pending is a viewer waiting for the host's data connection (§2.2–2.3).
type pending struct {
	sid string
	id  string
	// joined receives the host data connection. Buffered so that the
	// joiner never blocks while holding s.mu.
	joined chan *conn
	// released is closed by the viewer goroutine when the session is over;
	// the joiner's goroutine waits on it so the host data connection stays
	// accounted for (wg, per-IP counter) for the whole session.
	released chan struct{}
}

// handleConnect runs the viewer side: rate limits, host lookup, incoming
// notification, wait for join, then the byte pipe.
func (s *Server) handleConnect(c *conn, m *proto.Message) {
	id := m.ID
	if !proto.IsValidID(id) {
		s.rejectConnect(c, "", proto.CodeBadRequest)
		return
	}
	// Check the IP bucket first so a flood from one IP does not also drain
	// the target's bucket and lock out legitimate viewers of that host.
	if !s.connectIP.Allow(c.key) || !s.connectID.Allow(id) {
		s.rejectConnect(c, id, proto.CodeRateLimited)
		return
	}
	host := s.lookupHost(id)
	if host == nil {
		s.rejectConnect(c, id, proto.CodeOffline)
		return
	}
	p, code := s.addPending(id)
	if p == nil {
		s.rejectConnect(c, id, code)
		return
	}
	defer close(p.released)

	if err := host.send(&proto.Message{T: proto.TypeIncoming, Sid: p.sid}); err != nil {
		if s.removePending(p) {
			s.rejectConnect(c, id, proto.CodeOffline)
			return
		}
		// The host managed to join anyway; carry on with the session.
	}
	s.log.Info("connect", "ip", c.ip, "id", id, "sid", p.sid)

	h, code := s.waitJoin(p)
	if h == nil {
		if code != "" {
			c.sendError(code)
		}
		s.log.Info("connect_failed", "ip", c.ip, "id", id, "sid", p.sid, "code", or(code, "shutdown"))
		return
	}
	s.runSession(p, c, h)
}

func (s *Server) rejectConnect(c *conn, id, code string) {
	c.sendError(code)
	s.log.Info("connect_failed", "ip", c.ip, "id", id, "code", code)
}

// addPending registers a new waiting viewer for id, or returns the error code.
func (s *Server) addPending(id string) (*pending, string) {
	sid, err := newSid()
	if err != nil {
		s.log.Error("rand_failed", "err", err.Error())
		return nil, proto.CodeBusy
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.cfg.MaxPendingPerHost > 0 && s.pendingCnt[id] >= s.cfg.MaxPendingPerHost {
		return nil, proto.CodeBusy
	}
	if _, dup := s.pending[sid]; dup {
		// 128 random bits never collide in practice; be safe anyway.
		return nil, proto.CodeBusy
	}
	p := &pending{sid: sid, id: id, joined: make(chan *conn, 1), released: make(chan struct{})}
	s.pending[sid] = p
	s.pendingCnt[id]++
	return p, ""
}

// removePending deletes p if it is still waiting. It returns false when a
// joiner already claimed it, in which case p.joined holds the host conn.
func (s *Server) removePending(p *pending) bool {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.removePendingLocked(p)
}

func (s *Server) removePendingLocked(p *pending) bool {
	if s.pending[p.sid] != p {
		return false
	}
	delete(s.pending, p.sid)
	if s.pendingCnt[p.id] <= 1 {
		delete(s.pendingCnt, p.id)
	} else {
		s.pendingCnt[p.id]--
	}
	return true
}

// waitJoin waits for the host data connection. On failure it returns nil
// and the error code for the viewer ("" when the relay is shutting down).
func (s *Server) waitJoin(p *pending) (*conn, string) {
	t := time.NewTimer(s.cfg.PendingTimeout)
	defer t.Stop()
	select {
	case h := <-p.joined:
		return h, ""
	case <-t.C:
		if s.removePending(p) {
			return nil, proto.CodeTimeout
		}
	case <-s.quit:
		if s.removePending(p) {
			return nil, ""
		}
	}
	// Lost the race against a joiner: it has already sent the conn.
	return <-p.joined, ""
}

// handleJoin hands a host data connection to the waiting viewer and then
// stays alive (holding the conn's accounting) until the session ends.
func (s *Server) handleJoin(c *conn, m *proto.Message) {
	if !proto.IsValidSid(m.Sid) {
		s.rejectJoin(c, proto.CodeBadRequest)
		return
	}
	s.mu.Lock()
	p := s.pending[m.Sid]
	if p == nil || !s.removePendingLocked(p) {
		s.mu.Unlock()
		s.rejectJoin(c, proto.CodeBadRequest)
		return
	}
	p.joined <- c // buffered, never blocks
	s.mu.Unlock()
	<-p.released
}

func (s *Server) rejectJoin(c *conn, code string) {
	c.sendError(code)
	s.log.Info("join_failed", "ip", c.ip, "code", code)
}

// runSession sends "paired" to both sides and copies bytes until one side
// closes, the session idles out or the relay shuts down.
func (s *Server) runSession(p *pending, v, h *conn) {
	v.paired.Store(true)
	h.paired.Store(true)
	start := time.Now()

	for _, c := range []*conn{h, v} {
		if err := c.writeMsg(&proto.Message{T: proto.TypePaired}); err != nil {
			s.log.Info("session_end", "id", p.id, "sid", p.sid, "code", "write_failed")
			return
		}
	}
	// Past the handshake: no deadlines; idleness is watched per session.
	_ = v.raw.SetDeadline(time.Time{})
	_ = h.raw.SetDeadline(time.Time{})
	s.log.Info("session_paired", "ip", v.ip, "id", p.id, "sid", p.sid)

	res := pipe(v, h, s.cfg.SessionIdle, s.cfg.idleCheckInterval())
	s.log.Info("session_end",
		"ip", v.ip, "id", p.id, "sid", p.sid,
		"bytes_up", res.up, "bytes_down", res.down,
		"duration_ms", time.Since(start).Milliseconds(),
		"code", res.reason)
}

func newSid() (string, error) {
	var b [16]byte
	if _, err := rand.Read(b[:]); err != nil {
		return "", err
	}
	return hex.EncodeToString(b[:]), nil
}

func isTimeout(err error) bool {
	var ne net.Error
	return errors.As(err, &ne) && ne.Timeout()
}

func or(a, b string) string {
	if a != "" {
		return a
	}
	return b
}
