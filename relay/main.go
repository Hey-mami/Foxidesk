// Command foxidesk-relay is the FoxiDesk relay server (docs/protocol.md §2).
//
// It pairs a viewer with a host and copies bytes between them. The bytes are
// end-to-end encrypted by the inner TLS (§3); the relay only sees metadata.
package main

import (
	"context"
	"errors"
	"flag"
	"fmt"
	"log/slog"
	"net"
	"os"
	"os/signal"
	"path/filepath"
	"syscall"
	"time"

	"foxidesk/relay/internal/certs"
	"foxidesk/relay/internal/idstore"
	"foxidesk/relay/internal/server"
)

// maxIDs caps ids.json so key-generating clients cannot fill the disk.
const maxIDs = 5_000_000

func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, "foxidesk-relay:", err)
		os.Exit(1)
	}
}

func run() error {
	addr := flag.String("addr", ":8443", "listen address (production: :443)")
	stateDir := flag.String("state", "./state", "state directory (key, certificate, ids.json)")
	logLevel := flag.String("log-level", "info", "log level: debug, info, warn, error")
	publicHost := flag.String("public-host", "", "also print a connection code for this DNS name or public IP")
	flag.Parse()

	if *publicHost != "" {
		if err := validPublicHost(*publicHost); err != nil {
			return err
		}
	}

	log, err := newLogger(*logLevel)
	if err != nil {
		return err
	}

	ident, err := certs.LoadOrCreate(*stateDir, time.Now())
	if err != nil {
		return err
	}
	ids, err := idstore.Open(filepath.Join(*stateDir, "ids.json"), maxIDs)
	if err != nil {
		return err
	}
	// Printed on stdout so operators can copy it into the client config.
	fmt.Printf("Relay SPKI SHA-256 pin: %s\n", ident.PinHex())

	ln, err := net.Listen("tcp", *addr)
	if err != nil {
		return err
	}
	printCodes(*addr, ln.Addr(), ident.PinHex(), *publicHost)
	srv := server.New(server.DefaultConfig(), ident, ids, log)
	log.Info("relay_started", "addr", ln.Addr().String(), "pin", ident.PinHex(), "ids", ids.Len())

	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	serveErr := make(chan error, 1)
	go func() { serveErr <- srv.Serve(ln) }()

	select {
	case err := <-serveErr:
		return err
	case <-ctx.Done():
	}
	stop() // a second signal now kills the process the default way
	log.Info("relay_stopping")
	sctx, cancel := context.WithTimeout(context.Background(), server.DefaultConfig().ShutdownGrace)
	defer cancel()
	if err := srv.Shutdown(sctx); err != nil && !errors.Is(err, context.DeadlineExceeded) {
		return err
	}
	if err := <-serveErr; err != nil && !errors.Is(err, server.ErrServerClosed) {
		return err
	}
	log.Info("relay_stopped")
	return nil
}

// printCodes prints one "Bağlantı kodu (...)" line per usable address
// (docs/protocol.md §6), after the pin line.
func printCodes(flagAddr string, bound net.Addr, pinHex, publicHost string) {
	port, err := listenPort(bound.String())
	if err != nil {
		return
	}
	listenHost, _, _ := net.SplitHostPort(flagAddr)
	addrs, err := net.InterfaceAddrs()
	if err != nil {
		addrs = nil
	}
	lines := connectionCodes(listenHost, port, pinHex, addrs, publicHost)
	for _, l := range lines {
		fmt.Println(l.String())
	}
	if len(lines) == 0 {
		fmt.Println("Bağlantı kodu: yerel ağ adresi bulunamadı; -public-host <ad veya IP> ile verin.")
	}
}

// newLogger returns a JSON slog logger whose keys match docs/protocol.md
// §2.5: "ts" for the time and "event" for the message.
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
