// Package ratelimit provides the small, dependency-free limiters the relay
// needs: a keyed token bucket ("N events per window") and a keyed
// concurrency counter ("at most N at the same time").
package ratelimit

import (
	"net"
	"sync"
	"time"
)

// Limiter is a keyed token bucket. Each key may burst up to Limit events and
// then regains Limit tokens per Window, continuously. Idle keys are swept
// lazily so the map cannot grow without bound from one-off keys.
type Limiter struct {
	limit  float64
	window time.Duration
	now    func() time.Time

	mu        sync.Mutex
	buckets   map[string]*bucket
	lastSweep time.Time
}

type bucket struct {
	tokens float64
	last   time.Time
}

// New returns a limiter allowing limit events per window per key.
// limit <= 0 disables the limiter (Allow always returns true).
func New(limit int, window time.Duration) *Limiter {
	return newWithClock(limit, window, time.Now)
}

func newWithClock(limit int, window time.Duration, now func() time.Time) *Limiter {
	return &Limiter{
		limit:   float64(limit),
		window:  window,
		now:     now,
		buckets: make(map[string]*bucket),
	}
}

// Allow consumes one token for key and reports whether it was available.
func (l *Limiter) Allow(key string) bool {
	if l.limit <= 0 || l.window <= 0 {
		return true
	}
	now := l.now()
	l.mu.Lock()
	defer l.mu.Unlock()
	l.sweepLocked(now)

	b, ok := l.buckets[key]
	if !ok {
		b = &bucket{tokens: l.limit, last: now}
		l.buckets[key] = b
	}
	b.refill(now, l.limit, l.window)
	if b.tokens < 1 {
		return false
	}
	b.tokens--
	return true
}

func (b *bucket) refill(now time.Time, limit float64, window time.Duration) {
	elapsed := now.Sub(b.last)
	if elapsed <= 0 {
		return
	}
	b.tokens += limit * float64(elapsed) / float64(window)
	if b.tokens > limit {
		b.tokens = limit
	}
	b.last = now
}

// sweepLocked drops buckets that have fully refilled: forgetting them is
// equivalent to keeping a full bucket. Runs at most once per window, so the
// amortised cost per Allow stays O(1).
func (l *Limiter) sweepLocked(now time.Time) {
	if now.Sub(l.lastSweep) < l.window {
		return
	}
	l.lastSweep = now
	for k, b := range l.buckets {
		if now.Sub(b.last) >= l.window {
			delete(l.buckets, k)
		}
	}
}

// Len returns the number of tracked keys (for tests and metrics).
func (l *Limiter) Len() int {
	l.mu.Lock()
	defer l.mu.Unlock()
	return len(l.buckets)
}

// Counter limits concurrent holders per key.
type Counter struct {
	max int
	mu  sync.Mutex
	n   map[string]int
}

// NewCounter returns a counter allowing max concurrent holders per key.
// max <= 0 disables the limit.
func NewCounter(max int) *Counter {
	return &Counter{max: max, n: make(map[string]int)}
}

// Acquire takes a slot for key; every successful Acquire must be paired with Release.
func (c *Counter) Acquire(key string) bool {
	c.mu.Lock()
	defer c.mu.Unlock()
	if c.max > 0 && c.n[key] >= c.max {
		return false
	}
	c.n[key]++
	return true
}

// Release returns a slot for key. Keys at zero are deleted to bound the map.
func (c *Counter) Release(key string) {
	c.mu.Lock()
	defer c.mu.Unlock()
	if c.n[key] <= 1 {
		delete(c.n, key)
		return
	}
	c.n[key]--
}

// Count returns the current number of holders for key.
func (c *Counter) Count(key string) int {
	c.mu.Lock()
	defer c.mu.Unlock()
	return c.n[key]
}

// KeyForAddr turns a remote address into a rate-limit key. IPv4 addresses
// are used as-is; IPv6 addresses are truncated to their /64 because a single
// subscriber usually owns a whole /64 and could otherwise rotate addresses
// to escape every per-IP limit.
func KeyForAddr(addr net.Addr) string {
	ip := addrIP(addr)
	if ip == nil {
		return "unknown"
	}
	if v4 := ip.To4(); v4 != nil {
		return v4.String()
	}
	return ip.Mask(net.CIDRMask(64, 128)).String() + "/64"
}

// IPString returns the bare IP of addr for logging.
func IPString(addr net.Addr) string {
	if ip := addrIP(addr); ip != nil {
		return ip.String()
	}
	return "unknown"
}

func addrIP(addr net.Addr) net.IP {
	switch a := addr.(type) {
	case *net.TCPAddr:
		return a.IP
	case nil:
		return nil
	}
	host, _, err := net.SplitHostPort(addr.String())
	if err != nil {
		return nil
	}
	return net.ParseIP(host)
}
