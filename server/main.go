// Command foxidesk-server is the FoxiDesk control plane (PLAN.md Faz 6):
// firm and technician accounts, mandatory TOTP, device enrollment and the
// technician certificate authority. See docs/control-plane.md.
//
//	foxidesk-server [-addr :9443] [-state ./state] [-tls-cert f -tls-key f] [-log-level info]
//	foxidesk-server admin <list-firms|verify-firm|unverify-firm|suspend-firm|activate-firm> [-state dir] [firm-id]
//
// Platform administration is CLI-only on purpose: there is no web
// superuser account that could be phished.
package main

import (
	"context"
	"crypto/sha256"
	"crypto/tls"
	"crypto/x509"
	"encoding/hex"
	"errors"
	"flag"
	"fmt"
	"io"
	"log"
	"log/slog"
	"net"
	"net/http"
	"os"
	"os/signal"
	"path/filepath"
	"syscall"
	"text/tabwriter"
	"time"

	"foxidesk/server/internal/ca"
	"foxidesk/server/internal/devtls"
	"foxidesk/server/internal/keyfile"
	"foxidesk/server/internal/store"
	"foxidesk/server/internal/web"
)

const stateFile = "state.json"

func main() {
	var err error
	if len(os.Args) > 1 && os.Args[1] == "admin" {
		err = runAdmin(os.Args[2:], os.Stdout)
	} else {
		err = runServer(os.Args[1:])
	}
	if err != nil {
		fmt.Fprintln(os.Stderr, "foxidesk-server:", err)
		os.Exit(1)
	}
}

func runServer(args []string) error {
	fs := flag.NewFlagSet("foxidesk-server", flag.ContinueOnError)
	addr := fs.String("addr", ":9443", "listen address (production: :443)")
	stateDir := fs.String("state", "./state", "state directory (CA key, state.json, dev TLS key)")
	certPath := fs.String("tls-cert", "", "TLS certificate chain (PEM); empty = self-signed dev certificate")
	keyPath := fs.String("tls-key", "", "TLS private key (PEM)")
	logLevel := fs.String("log-level", "info", "log level: debug, info, warn, error")
	if err := fs.Parse(args); err != nil {
		return err
	}
	if fs.NArg() != 0 {
		return fmt.Errorf("unexpected argument %q (admin commands: foxidesk-server admin ...)", fs.Arg(0))
	}
	logger, err := newLogger(*logLevel)
	if err != nil {
		return err
	}
	if err := os.MkdirAll(*stateDir, 0o700); err != nil {
		return err
	}
	now := time.Now()

	authority, err := ca.LoadOrCreate(*stateDir, nil, now) // TODO S3-8: -ca-pass-file / LoadCredential
	if err != nil {
		return err
	}
	st, err := store.OpenJSONFile(filepath.Join(*stateDir, stateFile))
	if err != nil {
		return err
	}

	var cert tls.Certificate
	switch {
	case *certPath == "" && *keyPath == "":
		var pin string
		cert, pin, err = devtls.LoadOrCreate(*stateDir, now)
		if err != nil {
			return err
		}
		fmt.Printf("Dev TLS certificate (self-signed). SPKI SHA-256 pin: %s\n", pin)
	case *certPath != "" && *keyPath != "":
		if err := keyfile.CheckPerm(*keyPath); err != nil {
			return err
		}
		if cert, err = tls.LoadX509KeyPair(*certPath, *keyPath); err != nil {
			return fmt.Errorf("tls: %w", err)
		}
	default:
		return errors.New("-tls-cert and -tls-key must be given together")
	}
	fmt.Printf("Technician CA SPKI SHA-256: %s\n", authority.SPKIHashHex())

	srv, err := web.New(web.DefaultConfig(), st, authority, logger)
	if err != nil {
		return err
	}
	hs := &http.Server{
		Handler: srv.Handler(),
		TLSConfig: &tls.Config{
			MinVersion:   tls.VersionTLS12,
			Certificates: []tls.Certificate{cert},
		},
		ReadHeaderTimeout: 10 * time.Second,
		ReadTimeout:       30 * time.Second,
		WriteTimeout:      30 * time.Second,
		IdleTimeout:       120 * time.Second,
		MaxHeaderBytes:    16 << 10,
		// TLS handshake noise from scanners goes to debug, not stderr.
		ErrorLog: log.New(slogWriter{logger}, "", 0),
	}
	ln, err := net.Listen("tcp", *addr)
	if err != nil {
		return err
	}
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	go srv.RunJanitor(ctx)

	logger.Info("server_started", "addr", ln.Addr().String(), "ca_spki_sha256", authority.SPKIHashHex(), "tls_spki_sha256", spkiHash(cert))
	serveErr := make(chan error, 1)
	go func() { serveErr <- hs.ServeTLS(ln, "", "") }()
	select {
	case err := <-serveErr:
		return err
	case <-ctx.Done():
	}
	stop()
	logger.Info("server_stopping")
	sctx, cancel := context.WithTimeout(context.Background(), 15*time.Second)
	defer cancel()
	if err := hs.Shutdown(sctx); err != nil {
		return err
	}
	if err := <-serveErr; err != nil && !errors.Is(err, http.ErrServerClosed) {
		return err
	}
	logger.Info("server_stopped")
	return nil
}

func spkiHash(c tls.Certificate) string {
	if len(c.Certificate) == 0 {
		return ""
	}
	leaf, err := x509.ParseCertificate(c.Certificate[0])
	if err != nil {
		return ""
	}
	h := sha256.Sum256(leaf.RawSubjectPublicKeyInfo)
	return hex.EncodeToString(h[:])
}

type slogWriter struct{ l *slog.Logger }

func (w slogWriter) Write(p []byte) (int, error) {
	w.l.Debug("http_server_error", "detail", string(p))
	return len(p), nil
}

// newLogger returns a JSON slog logger with the relay's key names
// ("ts", "event"), so both services can share log tooling.
func newLogger(level string) (*slog.Logger, error) {
	var lv slog.Level
	if err := lv.UnmarshalText([]byte(level)); err != nil {
		return nil, fmt.Errorf("invalid -log-level %q", level)
	}
	h := slog.NewJSONHandler(os.Stdout, &slog.HandlerOptions{
		Level: lv,
		ReplaceAttr: func(groups []string, a slog.Attr) slog.Attr {
			if len(groups) == 0 {
				switch a.Key {
				case slog.TimeKey:
					a.Key = "ts"
				case slog.MessageKey:
					a.Key = "event"
				}
			}
			return a
		},
	})
	return slog.New(h), nil
}

// --- platform admin CLI ---

func runAdmin(args []string, out io.Writer) error {
	usage := errors.New("usage: foxidesk-server admin <list-firms|verify-firm|unverify-firm|suspend-firm|activate-firm> [-state dir] [firm-id]")
	if len(args) == 0 {
		return usage
	}
	cmd := args[0]
	fs := flag.NewFlagSet("admin "+cmd, flag.ContinueOnError)
	stateDir := fs.String("state", "./state", "state directory")
	if err := fs.Parse(args[1:]); err != nil {
		return err
	}
	path := filepath.Join(*stateDir, stateFile)
	if _, err := os.Stat(path); err != nil {
		return fmt.Errorf("%s: %w", path, err)
	}
	st, err := store.OpenJSONFile(path)
	if err != nil {
		return err
	}

	if cmd == "list-firms" {
		if fs.NArg() != 0 {
			return usage
		}
		firms, err := st.Firms()
		if err != nil {
			return err
		}
		tw := tabwriter.NewWriter(out, 0, 4, 2, ' ', 0)
		fmt.Fprintln(tw, "ID\tDURUM\tDOĞRULANMIŞ\tKULLANICI\tCİHAZ\tOLUŞTURULMA\tAD")
		for _, f := range firms {
			users, _ := st.Users(f.ID)
			devs, _ := st.Devices(f.ID)
			fmt.Fprintf(tw, "%s\t%s\t%v\t%d\t%d\t%s\t%s\n", f.ID, f.Status, f.Verified, len(users), len(devs),
				f.CreatedAt.UTC().Format(time.DateOnly), f.Name)
		}
		return tw.Flush()
	}

	var change func(*store.Firm)
	switch cmd {
	case "verify-firm":
		change = func(f *store.Firm) { f.Verified = true }
	case "unverify-firm":
		change = func(f *store.Firm) { f.Verified = false }
	case "suspend-firm":
		change = func(f *store.Firm) { f.Status = store.FirmSuspended }
	case "activate-firm":
		change = func(f *store.Firm) { f.Status = store.FirmActive }
	default:
		return usage
	}
	if fs.NArg() != 1 {
		return usage
	}
	f, err := st.UpdateFirm(fs.Arg(0), func(f *store.Firm) error { change(f); return nil })
	if errors.Is(err, store.ErrNotFound) {
		return fmt.Errorf("firm %q not found", fs.Arg(0))
	}
	if err != nil {
		return err
	}
	fmt.Fprintf(out, "%s: durum=%s doğrulanmış=%v (%s)\n", f.ID, f.Status, f.Verified, f.Name)
	if cmd == "verify-firm" {
		fmt.Fprintln(out, "Not: mevcut teknisyen sertifikaları en geç 24 saatte yenilenir; yenileri doğrulanmış olarak çıkar.")
	}
	return nil
}
