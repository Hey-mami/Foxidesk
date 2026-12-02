package server

import (
	"bytes"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/x509"
	"encoding/base64"
	"encoding/hex"
	"errors"
	"sync"
	"time"

	"foxidesk/relay/internal/idstore"
	"foxidesk/relay/internal/proto"
)

// registerContext is the domain separation prefix of the register signature.
const registerContext = "foxidesk-register-v1"

// hostCtl is a registered host control connection.
type hostCtl struct {
	id string
	c  *conn
	wm sync.Mutex // serialises writes: pong (control loop) vs incoming (viewer goroutines)
}

func (h *hostCtl) send(m *proto.Message) error {
	h.wm.Lock()
	defer h.wm.Unlock()
	return h.c.writeMsg(m)
}

// handleRegister runs §2.1: challenge/proof, ID assignment, then the
// control loop until the host goes away.
func (s *Server) handleRegister(c *conn, m *proto.Message) {
	pub, keyHash, err := parseHostKey(m)
	if err != nil {
		s.rejectHandshake(c, err)
		return
	}

	var nonce [proto.ChallengeLen]byte
	if _, err := rand.Read(nonce[:]); err != nil {
		s.log.Error("rand_failed", "err", err.Error())
		return
	}
	ch := &proto.Message{T: proto.TypeChallenge, N: base64.StdEncoding.EncodeToString(nonce[:])}
	if err := c.writeMsg(ch); err != nil {
		s.log.Info("handshake_failed", "ip", c.ip, "code", "write_failed")
		return
	}

	proof, err := c.readMsg()
	if err != nil {
		s.rejectHandshake(c, err)
		return
	}
	if proof.T != proto.TypeProof {
		s.rejectHandshake(c, proto.ErrBadRequest)
		return
	}
	sig, err := proof.DecodeSig()
	if err != nil || !ecdsa.VerifyASN1(pub, s.registerDigest(nonce[:]), sig) {
		c.sendError(proto.CodeBadRequest)
		s.log.Warn("handshake_failed", "ip", c.ip, "code", "bad_signature")
		return
	}

	if _, known := s.ids.Lookup(keyHash); !known {
		// Per-IP first, so one address cannot drain the global budget alone.
		if !s.newIDIP.Allow(c.key) || !s.newIDGlobal.Allow("") {
			c.sendError(proto.CodeRateLimited)
			s.log.Warn("handshake_failed", "ip", c.ip, "code", "new_id_rate_limited")
			return
		}
	}
	id, created, err := s.ids.Assign(keyHash)
	if err != nil {
		if errors.Is(err, idstore.ErrFull) {
			c.sendError(proto.CodeBusy)
		}
		s.log.Error("id_assign_failed", "ip", c.ip, "err", err.Error())
		return
	}
	h := &hostCtl{id: id, c: c}
	if err := s.activateHost(h); err != nil {
		s.log.Info("handshake_failed", "ip", c.ip, "id", id, "code", "write_failed")
		return
	}
	s.log.Info("host_registered", "ip", c.ip, "id", id, "new_id", created)

	reason := s.controlLoop(h)
	s.deactivateHost(h)
	s.log.Info("host_closed", "ip", c.ip, "id", id, "code", reason,
		"duration_ms", time.Since(c.start).Milliseconds())
}

// parseHostKey validates the register message's key: it must be a P-256
// ECDSA SPKI in canonical DER, so that one key has exactly one hash and
// therefore exactly one ID.
func parseHostKey(m *proto.Message) (*ecdsa.PublicKey, string, error) {
	der, err := m.DecodePub()
	if err != nil {
		return nil, "", err
	}
	k, err := x509.ParsePKIXPublicKey(der)
	if err != nil {
		return nil, "", proto.ErrBadRequest
	}
	pub, ok := k.(*ecdsa.PublicKey)
	if !ok || pub.Curve != elliptic.P256() {
		return nil, "", proto.ErrBadRequest
	}
	canon, err := x509.MarshalPKIXPublicKey(pub)
	if err != nil || !bytes.Equal(canon, der) {
		return nil, "", proto.ErrBadRequest
	}
	sum := sha256.Sum256(der)
	return pub, hex.EncodeToString(sum[:]), nil
}

// registerDigest is SHA-256("foxidesk-register-v1" || n || relayPin).
// Binding the relay pin stops a malicious relay from replaying a host's
// proof against another relay.
func (s *Server) registerDigest(nonce []byte) []byte {
	h := sha256.New()
	h.Write([]byte(registerContext))
	h.Write(nonce)
	h.Write(s.pin[:])
	return h.Sum(nil)
}

// activateHost sends "registered" and publishes h as the host for its ID,
// closing any older control connection for the same ID (newest wins: it
// proved possession of the same key). The write happens under the host's
// write lock so no "incoming" can overtake "registered".
//
// h is published BEFORE "registered" is written (S3-10): once the host reads
// "registered" it may hand its ID to a viewer at once, and that viewer's
// connect must find the host. Publishing afterwards left a window in which
// the connect got "offline". Holding h.wm across both steps still keeps any
// "incoming" (host.send) behind "registered".
func (s *Server) activateHost(h *hostCtl) error {
	h.wm.Lock()
	defer h.wm.Unlock()
	// The handshake deadline ends here; from now on the idle rule applies.
	_ = h.c.raw.SetDeadline(time.Time{})
	s.mu.Lock()
	old := s.hosts[h.id]
	s.hosts[h.id] = h
	s.mu.Unlock()
	if err := h.c.writeMsg(&proto.Message{T: proto.TypeRegistered, ID: h.id}); err != nil {
		// Undo: the older connection (if any) stays the host for this ID.
		s.mu.Lock()
		if s.hosts[h.id] == h {
			if old != nil {
				s.hosts[h.id] = old
			} else {
				delete(s.hosts, h.id)
			}
		}
		s.mu.Unlock()
		return err
	}
	if old != nil {
		s.log.Info("host_replaced", "ip", old.c.ip, "id", h.id)
		_ = old.c.raw.Close()
	}
	return nil
}

func (s *Server) deactivateHost(h *hostCtl) {
	s.mu.Lock()
	if s.hosts[h.id] == h {
		delete(s.hosts, h.id)
	}
	s.mu.Unlock()
}

func (s *Server) lookupHost(id string) *hostCtl {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.hosts[id]
}

// controlLoop answers pings and closes after ControlIdle without a line.
// It returns a short reason code for the log.
func (s *Server) controlLoop(h *hostCtl) string {
	for {
		if err := h.c.tls.SetReadDeadline(time.Now().Add(s.cfg.ControlIdle)); err != nil {
			return "closed"
		}
		m, err := h.c.readMsg()
		switch {
		case errors.Is(err, proto.ErrLineTooLong):
			return "line_too_long"
		case errors.Is(err, proto.ErrBadRequest):
			_ = h.send(proto.Error(proto.CodeBadRequest))
			return proto.CodeBadRequest
		case isTimeout(err):
			return "idle"
		case err != nil:
			return "closed"
		}
		if m.T != proto.TypePing {
			_ = h.send(proto.Error(proto.CodeBadRequest))
			return proto.CodeBadRequest
		}
		if err := h.send(&proto.Message{T: proto.TypePong}); err != nil {
			return "write_failed"
		}
	}
}
