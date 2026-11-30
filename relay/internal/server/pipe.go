package server

import (
	"sync"
	"sync/atomic"
	"time"
)

// copyBufSize is the per-direction copy buffer. Fixed size: memory per
// session is bounded regardless of what peers send.
const copyBufSize = 32 * 1024

type pipeResult struct {
	up, down int64 // viewer→host, host→viewer
	reason   string
}

// pipe copies bytes in both directions between viewer v and host h. The
// relay never looks at the bytes; it only counts them. When either side
// ends, both are closed. A watchdog closes both when no byte moved in
// either direction for idle (a per-conn read deadline would wrongly kill a
// session where only one direction is active, e.g. a static screen while
// the viewer types).
func pipe(v, h *conn, idle, check time.Duration) pipeResult {
	var lastActive atomic.Int64
	lastActive.Store(time.Now().UnixNano())

	var closeOnce sync.Once
	var reason atomic.Value
	closeBoth := func(why string) {
		closeOnce.Do(func() {
			reason.Store(why)
			_ = v.tls.Close()
			_ = h.tls.Close()
		})
	}

	var res pipeResult
	var wg sync.WaitGroup
	wg.Add(2)
	go func() {
		defer wg.Done()
		res.up = copyCounting(h, v, &lastActive)
		closeBoth("viewer_closed")
	}()
	go func() {
		defer wg.Done()
		res.down = copyCounting(v, h, &lastActive)
		closeBoth("host_closed")
	}()

	stop := make(chan struct{})
	watchDone := make(chan struct{})
	go func() {
		defer close(watchDone)
		idleWatch(&lastActive, idle, check, stop, func() {
			closeBoth("idle")
			// tls.Close may wait on a blocked write; the raw close
			// guarantees both copy goroutines return promptly.
			_ = v.raw.Close()
			_ = h.raw.Close()
		})
	}()

	wg.Wait()
	close(stop)
	<-watchDone
	res.reason, _ = reason.Load().(string)
	return res
}

// idleWatch calls onIdle once when lastActive is older than idle.
func idleWatch(lastActive *atomic.Int64, idle, check time.Duration, stop <-chan struct{}, onIdle func()) {
	t := time.NewTicker(check)
	defer t.Stop()
	for {
		select {
		case <-stop:
			return
		case now := <-t.C:
			if now.UnixNano()-lastActive.Load() >= int64(idle) {
				onIdle()
				return
			}
		}
	}
}

// copyCounting copies from src's reader (which may hold bytes buffered
// during the handshake) to dst and returns the number of bytes written.
// A plain loop instead of io.Copy keeps the activity clock exact and
// avoids ReaderFrom/WriterTo fast paths that would bypass it.
func copyCounting(dst, src *conn, lastActive *atomic.Int64) int64 {
	buf := make([]byte, copyBufSize)
	var total int64
	for {
		n, rerr := src.br.Read(buf)
		if n > 0 {
			lastActive.Store(time.Now().UnixNano())
			w, werr := dst.tls.Write(buf[:n])
			total += int64(w)
			if werr != nil {
				return total
			}
			lastActive.Store(time.Now().UnixNano())
		}
		if rerr != nil {
			// EOF, reset, or closed by the other direction/watchdog: all end the session.
			return total
		}
	}
}
