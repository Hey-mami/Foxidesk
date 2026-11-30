package ratelimit

import (
	"net"
	"sync"
	"testing"
	"time"
)

type fakeClock struct{ t time.Time }

func (c *fakeClock) now() time.Time      { return c.t }
func (c *fakeClock) add(d time.Duration) { c.t = c.t.Add(d) }

func TestLimiterBurstAndRefill(t *testing.T) {
	clk := &fakeClock{t: time.Unix(1000, 0)}
	l := newWithClock(10, time.Minute, clk.now)
	for i := 0; i < 10; i++ {
		if !l.Allow("a") {
			t.Fatalf("event %d denied", i+1)
		}
	}
	if l.Allow("a") {
		t.Fatal("11th event allowed")
	}
	if !l.Allow("b") {
		t.Fatal("keys must be independent")
	}
	clk.add(6 * time.Second) // 10/min → one token per 6 s
	if !l.Allow("a") {
		t.Fatal("token not refilled")
	}
	if l.Allow("a") {
		t.Fatal("refilled more than one token")
	}
	clk.add(time.Hour)
	for i := 0; i < 10; i++ {
		if !l.Allow("a") {
			t.Fatal("bucket must cap at limit, then allow a full burst")
		}
	}
	if l.Allow("a") {
		t.Fatal("bucket exceeded limit")
	}
}

func TestLimiterSweep(t *testing.T) {
	clk := &fakeClock{t: time.Unix(1000, 0)}
	l := newWithClock(5, time.Minute, clk.now)
	for _, k := range []string{"a", "b", "c"} {
		l.Allow(k)
	}
	if l.Len() != 3 {
		t.Fatalf("len = %d", l.Len())
	}
	clk.add(2 * time.Minute)
	l.Allow("d")
	if l.Len() != 1 {
		t.Fatalf("idle keys not swept: len = %d", l.Len())
	}
}

func TestLimiterDisabled(t *testing.T) {
	l := New(0, time.Minute)
	for i := 0; i < 1000; i++ {
		if !l.Allow("x") {
			t.Fatal("disabled limiter denied")
		}
	}
}

func TestLimiterConcurrent(t *testing.T) {
	l := New(100, time.Hour)
	var wg sync.WaitGroup
	var mu sync.Mutex
	allowed := 0
	for i := 0; i < 8; i++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			for j := 0; j < 50; j++ {
				if l.Allow("k") {
					mu.Lock()
					allowed++
					mu.Unlock()
				}
			}
		}()
	}
	wg.Wait()
	if allowed != 100 {
		t.Fatalf("allowed = %d, want 100", allowed)
	}
}

func TestCounter(t *testing.T) {
	c := NewCounter(2)
	for i := 0; i < 2; i++ {
		if !c.Acquire("a") {
			t.Fatalf("acquire %d under limit failed", i+1)
		}
	}
	if c.Acquire("a") {
		t.Fatal("acquire over limit succeeded")
	}
	c.Release("a")
	if !c.Acquire("a") {
		t.Fatal("slot not released")
	}
	c.Release("a")
	c.Release("a")
	if c.Count("a") != 0 || len(c.n) != 0 {
		t.Fatal("zero entries must be deleted")
	}
}

func TestKeyForAddr(t *testing.T) {
	cases := map[string]string{
		"192.0.2.7:443":            "192.0.2.7",
		"[2001:db8:1:2:3:4:5:6]:1": "2001:db8:1:2::/64",
		"[::ffff:192.0.2.7]:1":     "192.0.2.7",
	}
	for in, want := range cases {
		a, err := net.ResolveTCPAddr("tcp", in)
		if err != nil {
			t.Fatal(err)
		}
		if got := KeyForAddr(a); got != want {
			t.Errorf("KeyForAddr(%s) = %s, want %s", in, got, want)
		}
	}
	if KeyForAddr(nil) != "unknown" {
		t.Error("nil addr")
	}
	if IPString(&net.TCPAddr{IP: net.ParseIP("2001:db8::1")}) != "2001:db8::1" {
		t.Error("IPString")
	}
}
