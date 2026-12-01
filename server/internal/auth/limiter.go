package auth

import (
	"net/netip"
	"sync"
	"time"
)

// IPKey groups addresses the way an attacker usually owns them: one IPv4
// address, or one IPv6 /64.
func IPKey(addr netip.Addr) string {
	addr = addr.Unmap()
	if addr.Is6() {
		p, _ := addr.Prefix(64)
		return p.String()
	}
	return addr.String()
}

// Window is a fixed-window counter per key ("at most Max events per
// Period"). The number of tracked keys is capped; when full, unknown keys
// are refused, which fails closed under a flood.
type Window struct {
	Max     int
	Period  time.Duration
	MaxKeys int

	mu sync.Mutex
	m  map[string]*windowEntry
}

type windowEntry struct {
	start time.Time
	n     int
}

// NewWindow returns a limiter for max events per period.
func NewWindow(max int, period time.Duration, maxKeys int) *Window {
	return &Window{Max: max, Period: period, MaxKeys: maxKeys, m: map[string]*windowEntry{}}
}

// Allow counts one event for key and reports whether it is within limits.
func (w *Window) Allow(key string, now time.Time) bool {
	w.mu.Lock()
	defer w.mu.Unlock()
	e, ok := w.m[key]
	if !ok || now.Sub(e.start) >= w.Period {
		if !ok && len(w.m) >= w.MaxKeys {
			w.sweepLocked(now)
			if len(w.m) >= w.MaxKeys {
				return false
			}
		}
		e = &windowEntry{start: now}
		w.m[key] = e
	}
	e.n++
	return e.n <= w.Max
}

// Sweep drops expired windows.
func (w *Window) Sweep(now time.Time) {
	w.mu.Lock()
	defer w.mu.Unlock()
	w.sweepLocked(now)
}

func (w *Window) sweepLocked(now time.Time) {
	for k, e := range w.m {
		if now.Sub(e.start) >= w.Period {
			delete(w.m, k)
		}
	}
}

// LockoutConfig tunes per-account lockout.
type LockoutConfig struct {
	// FreeFailures: failures allowed before the first lockout.
	FreeFailures int
	// BaseLockout is the first lockout; each further failure doubles it.
	BaseLockout time.Duration
	// MaxLockout caps the lockout (a permanent lockout would let anyone
	// lock a technician out of work by guessing wrong on purpose).
	MaxLockout time.Duration
	// Forget resets the failure counter after this long without failures.
	Forget time.Duration
	// MaxKeys caps memory; when full, the oldest-idle entries are dropped.
	MaxKeys int
}

// DefaultLockout: 5 free failures, then 1, 2, 4 … 60 minutes.
func DefaultLockout() LockoutConfig {
	return LockoutConfig{FreeFailures: 5, BaseLockout: time.Minute, MaxLockout: time.Hour, Forget: 24 * time.Hour, MaxKeys: 100_000}
}

// Lockout tracks failed logins per account key (the lower-cased email,
// also for emails that do not exist, so lockout behaviour does not reveal
// which accounts exist).
type Lockout struct {
	cfg LockoutConfig

	mu sync.Mutex
	m  map[string]*lockEntry
}

type lockEntry struct {
	failures int
	last     time.Time
	until    time.Time
}

// NewLockout creates a lockout tracker.
func NewLockout(cfg LockoutConfig) *Lockout {
	return &Lockout{cfg: cfg, m: map[string]*lockEntry{}}
}

// Locked reports whether key is locked at now and until when.
func (l *Lockout) Locked(key string, now time.Time) (time.Time, bool) {
	l.mu.Lock()
	defer l.mu.Unlock()
	e, ok := l.m[key]
	if !ok || !now.Before(e.until) {
		return time.Time{}, false
	}
	return e.until, true
}

// Failure records a failed attempt and returns the lockout end (zero if
// the key is not locked yet).
func (l *Lockout) Failure(key string, now time.Time) time.Time {
	l.mu.Lock()
	defer l.mu.Unlock()
	e, ok := l.m[key]
	if ok && now.Sub(e.last) > l.cfg.Forget {
		e.failures = 0
	}
	if !ok {
		if len(l.m) >= l.cfg.MaxKeys {
			l.evictLocked(now)
		}
		e = &lockEntry{}
		l.m[key] = e
	}
	e.failures++
	e.last = now
	over := e.failures - l.cfg.FreeFailures
	if over < 0 {
		return time.Time{}
	}
	d := l.cfg.BaseLockout
	for i := 0; i < over && d < l.cfg.MaxLockout; i++ {
		d *= 2
	}
	d = min(d, l.cfg.MaxLockout)
	e.until = now.Add(d)
	return e.until
}

// Success clears the key's failures.
func (l *Lockout) Success(key string) {
	l.mu.Lock()
	defer l.mu.Unlock()
	delete(l.m, key)
}

// Sweep drops entries that are neither locked nor remembered any more.
func (l *Lockout) Sweep(now time.Time) {
	l.mu.Lock()
	defer l.mu.Unlock()
	for k, e := range l.m {
		if !now.Before(e.until) && now.Sub(e.last) > l.cfg.Forget {
			delete(l.m, k)
		}
	}
}

func (l *Lockout) evictLocked(now time.Time) {
	for k, e := range l.m {
		if !now.Before(e.until) {
			delete(l.m, k)
		}
	}
	// Still full: everything is locked. Drop one arbitrary entry so the
	// map stays bounded; that account loses at most its remaining lockout.
	if len(l.m) >= l.cfg.MaxKeys {
		for k := range l.m {
			delete(l.m, k)
			break
		}
	}
}
