// Package idstore keeps the persistent "ID → hex(SHA-256(SPKI))" mapping
// described in docs/protocol.md §2.1. The same key always gets the same ID
// and an ID, once given out, is never reassigned to another key.
package idstore

import (
	"crypto/rand"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"math/big"
	"os"
	"path/filepath"
	"runtime"
	"sync"

	"foxidesk/relay/internal/proto"
)

// ErrFull is returned when the store reached its configured capacity.
var ErrFull = errors.New("idstore: full")

// maxAttempts bounds collision retries. With 9e8 possible IDs this is only
// reachable if the store is nearly full or the random source is broken.
const maxAttempts = 64

// Store is safe for concurrent use.
type Store struct {
	path string
	max  int
	rand io.Reader

	mu    sync.Mutex
	byID  map[string]string // id -> key hash
	byKey map[string]string // key hash -> id
}

// Open loads path if it exists, or starts empty. max <= 0 means unlimited.
// A corrupt file is an error rather than silently starting empty, because
// that would hand existing hosts' IDs to new keys.
func Open(path string, max int) (*Store, error) {
	s := &Store{
		path:  path,
		max:   max,
		rand:  rand.Reader,
		byID:  make(map[string]string),
		byKey: make(map[string]string),
	}
	data, err := os.ReadFile(path)
	if errors.Is(err, os.ErrNotExist) {
		return s, nil
	}
	if err != nil {
		return nil, fmt.Errorf("idstore: read: %w", err)
	}
	var m map[string]string
	if err := json.Unmarshal(data, &m); err != nil {
		return nil, fmt.Errorf("idstore: %s is corrupt: %w", path, err)
	}
	for id, key := range m {
		if !proto.IsValidID(id) || !proto.IsValidKeyHash(key) {
			return nil, fmt.Errorf("idstore: %s has an invalid entry", path)
		}
		if _, dup := s.byKey[key]; dup {
			return nil, fmt.Errorf("idstore: %s maps one key to two IDs", path)
		}
		s.byID[id] = key
		s.byKey[key] = id
	}
	return s, nil
}

// Len returns the number of stored IDs.
func (s *Store) Len() int {
	s.mu.Lock()
	defer s.mu.Unlock()
	return len(s.byID)
}

// Lookup returns the ID bound to keyHash, if any.
func (s *Store) Lookup(keyHash string) (string, bool) {
	s.mu.Lock()
	defer s.mu.Unlock()
	id, ok := s.byKey[keyHash]
	return id, ok
}

// Assign returns the ID bound to keyHash, creating and persisting a new
// random one if needed. created reports whether a new ID was minted.
func (s *Store) Assign(keyHash string) (id string, created bool, err error) {
	if !proto.IsValidKeyHash(keyHash) {
		return "", false, errors.New("idstore: invalid key hash")
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	if id, ok := s.byKey[keyHash]; ok {
		return id, false, nil
	}
	if s.max > 0 && len(s.byID) >= s.max {
		return "", false, ErrFull
	}
	id, err = s.newIDLocked()
	if err != nil {
		return "", false, err
	}
	s.byID[id] = keyHash
	s.byKey[keyHash] = id
	if err := s.saveLocked(); err != nil {
		// Roll back so memory never claims an ID that is not on disk.
		delete(s.byID, id)
		delete(s.byKey, keyHash)
		return "", false, err
	}
	return id, true, nil
}

// span is the number of valid IDs: 100000000..999999999.
var span = big.NewInt(900_000_000)

func (s *Store) newIDLocked() (string, error) {
	for range maxAttempts {
		n, err := rand.Int(s.rand, span)
		if err != nil {
			return "", fmt.Errorf("idstore: random: %w", err)
		}
		id := fmt.Sprintf("%d", n.Int64()+100_000_000)
		if _, taken := s.byID[id]; !taken {
			return id, nil
		}
	}
	return "", errors.New("idstore: could not find a free ID")
}

// saveLocked writes the whole map atomically: temp file in the same
// directory → fsync → rename → fsync directory. A crash at any point leaves
// either the old or the new file, never a torn one.
func (s *Store) saveLocked() error {
	data, err := json.MarshalIndent(s.byID, "", " ")
	if err != nil {
		return fmt.Errorf("idstore: marshal: %w", err)
	}
	dir := filepath.Dir(s.path)
	tmp, err := os.CreateTemp(dir, ".ids-*.tmp")
	if err != nil {
		return fmt.Errorf("idstore: temp file: %w", err)
	}
	tmpName := tmp.Name()
	ok := false
	defer func() {
		if !ok {
			_ = tmp.Close()
			_ = os.Remove(tmpName)
		}
	}()
	if err := tmp.Chmod(0o600); err != nil {
		return fmt.Errorf("idstore: chmod: %w", err)
	}
	if _, err := tmp.Write(data); err != nil {
		return fmt.Errorf("idstore: write: %w", err)
	}
	if err := tmp.Sync(); err != nil {
		return fmt.Errorf("idstore: sync: %w", err)
	}
	if err := tmp.Close(); err != nil {
		return fmt.Errorf("idstore: close: %w", err)
	}
	if err := os.Rename(tmpName, s.path); err != nil {
		return fmt.Errorf("idstore: rename: %w", err)
	}
	ok = true
	return syncDir(dir)
}

// syncDir makes the rename durable. Errors are returned because losing the
// rename after a crash would lose freshly assigned IDs.
//
// Windows does not support flushing a directory handle (Sync returns
// "Access is denied"); there os.Rename uses MoveFileEx(MOVEFILE_REPLACE_EXISTING),
// and NTFS journals the metadata change, so the directory flush is skipped.
func syncDir(dir string) error {
	if runtime.GOOS == "windows" {
		return nil
	}
	d, err := os.Open(dir)
	if err != nil {
		return fmt.Errorf("idstore: open dir: %w", err)
	}
	defer d.Close()
	if err := d.Sync(); err != nil {
		return fmt.Errorf("idstore: sync dir: %w", err)
	}
	return nil
}
