package server

import "time"

// Config holds every tunable of the relay. The defaults mirror
// docs/protocol.md §2; tests shrink the timeouts so they run fast.
type Config struct {
	// HandshakeTimeout bounds TLS handshake plus all handshake lines (§2: 10 s).
	HandshakeTimeout time.Duration
	// PendingTimeout is how long a viewer waits for the host to join (§2.4: 15 s).
	PendingTimeout time.Duration
	// ControlIdle closes a host control connection that sent no line (§2.1: 90 s).
	ControlIdle time.Duration
	// SessionIdle closes a paired session with no bytes in either direction (§2.4: 30 min).
	SessionIdle time.Duration
	// WriteTimeout bounds each handshake/control write so a stalled peer
	// cannot pin a goroutine forever.
	WriteTimeout time.Duration
	// ShutdownGrace is how long Shutdown waits for paired sessions.
	ShutdownGrace time.Duration

	// RateWindow is the window of the per-minute limits below.
	RateWindow time.Duration
	// ConnPerIP: new connections per IP per window (§2.4: 30).
	ConnPerIP int
	// ConnectPerIP: viewer connect requests per IP per window (§2.4: 10).
	ConnectPerIP int
	// ConnectPerID: viewer connect requests per target ID per window (§2.4: 5).
	ConnectPerID int
	// MaxConnsPerIP: concurrent connections per IP (§2.4: 50).
	MaxConnsPerIP int
	// MaxPendingPerHost caps waiting viewers per host; beyond it viewers get "busy".
	MaxPendingPerHost int
}

// DefaultConfig returns the production values from docs/protocol.md.
func DefaultConfig() Config {
	return Config{
		HandshakeTimeout:  10 * time.Second,
		PendingTimeout:    15 * time.Second,
		ControlIdle:       90 * time.Second,
		SessionIdle:       30 * time.Minute,
		WriteTimeout:      10 * time.Second,
		ShutdownGrace:     30 * time.Second,
		RateWindow:        time.Minute,
		ConnPerIP:         30,
		ConnectPerIP:      10,
		ConnectPerID:      5,
		MaxConnsPerIP:     50,
		MaxPendingPerHost: 8,
	}
}

// idleCheckInterval is how often the idle watchdog of a paired session
// looks at the activity clock. A fraction of SessionIdle keeps the
// overshoot small without waking up often.
func (c *Config) idleCheckInterval() time.Duration {
	d := c.SessionIdle / 10
	if d > time.Minute {
		d = time.Minute
	}
	if d < 10*time.Millisecond {
		d = 10 * time.Millisecond
	}
	return d
}
