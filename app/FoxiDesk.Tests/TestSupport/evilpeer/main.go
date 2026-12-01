// evilpeer: güvenlik testlerinde "saldırgan" TLS ucu (yalnızca test; yalnızca standart kütüphane).
//
// Saldırgan tarafı .NET/SChannel ile çalıştırınca Windows'ta saldırganın KENDİ sertifika zincirini
// kurması (lsass) da AIA adresine istek atar ve ölçümü kirletir. Go'nun crypto/tls'i hiçbir zaman
// AIA indirmediği için ölçülen her istek kurban (FoxiDesk) tarafından gelmiş olur.
//
//	evilpeer -mode server -cert c.pem -key k.pem   → "port N" yazar, tek bağlantı kabul eder
//	evilpeer -mode client -addr 127.0.0.1:N -cert c.pem -key k.pem
//
// El sıkışmadan sonra karşı taraf kapatana (ya da stdin kapanana) kadar bağlantıyı açık tutar.
package main

import (
	"crypto/tls"
	"flag"
	"fmt"
	"io"
	"net"
	"os"
)

func main() {
	mode := flag.String("mode", "", "server|client")
	addr := flag.String("addr", "", "client: bağlanılacak adres")
	certFile := flag.String("cert", "", "sertifika (PEM)")
	keyFile := flag.String("key", "", "özel anahtar (PEM)")
	flag.Parse()

	cert, err := tls.LoadX509KeyPair(*certFile, *keyFile)
	if err != nil {
		fail(err)
	}
	cfg := &tls.Config{
		MinVersion: tls.VersionTLS12,
		// Saldırgan rolü: karşı tarafın sertifikasını doğrulamaz; yalnızca kendi sertifikasını sunar.
		InsecureSkipVerify: true,
		ServerName:         "foxidesk-peer",
		Certificates:       []tls.Certificate{cert},
		ClientAuth:         tls.RequestClientCert,
		GetClientCertificate: func(*tls.CertificateRequestInfo) (*tls.Certificate, error) {
			return &cert, nil
		},
	}

	var conn *tls.Conn
	switch *mode {
	case "server":
		l, err := net.Listen("tcp", "127.0.0.1:0")
		if err != nil {
			fail(err)
		}
		fmt.Printf("port %d\n", l.Addr().(*net.TCPAddr).Port)
		c, err := l.Accept()
		if err != nil {
			fail(err)
		}
		_ = l.Close()
		conn = tls.Server(c, cfg)
	case "client":
		c, err := net.Dial("tcp", *addr)
		if err != nil {
			fail(err)
		}
		conn = tls.Client(c, cfg)
	default:
		fail(fmt.Errorf("bilinmeyen mod %q", *mode))
	}

	if err := conn.Handshake(); err != nil {
		fmt.Printf("handshake error: %v\n", err)
		os.Exit(0)
	}
	fmt.Println("handshake ok")
	go func() { _, _ = io.Copy(io.Discard, os.Stdin); _ = conn.Close() }()
	_, _ = io.Copy(io.Discard, conn)
	fmt.Println("closed")
}

func fail(err error) {
	fmt.Fprintln(os.Stderr, "evilpeer:", err)
	os.Exit(2)
}
