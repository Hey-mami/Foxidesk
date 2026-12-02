package main

import (
	"net"
	"strings"
	"testing"
)

const testPin = "32f7ff1c9a0b4e5d8c7b6a5f4e3d2c1b0a9f8e7d6c5b4a39281706f5e4d3b051"

func ipnet(s string) net.Addr {
	ip, n, err := net.ParseCIDR(s)
	if err != nil {
		panic(err)
	}
	n.IP = ip
	return n
}

func TestFormatCode(t *testing.T) {
	cases := []struct {
		host string
		port int
		want string
	}{
		{"192.168.1.10", 8443, "FOXI1:192.168.1.10:8443:" + testPin},
		{"relay.firma.com.tr", 443, "FOXI1:relay.firma.com.tr:443:" + testPin},
		{"2001:db8::1", 8443, "FOXI1:[2001:db8::1]:8443:" + testPin},
		{"[2001:db8::1]", 8443, "FOXI1:[2001:db8::1]:8443:" + testPin},
	}
	for _, c := range cases {
		if got := formatCode(c.host, c.port, strings.ToUpper(testPin)); got != c.want {
			t.Errorf("formatCode(%q, %d) = %q, want %q", c.host, c.port, got, c.want)
		}
	}
}

func TestConnectionCodesFromInterfaces(t *testing.T) {
	addrs := []net.Addr{
		ipnet("127.0.0.1/8"),      // loopback: skipped
		ipnet("169.254.10.20/16"), // link-local: skipped
		ipnet("192.168.1.10/24"),  // LAN
		ipnet("10.0.0.5/8"),       // LAN
		ipnet("192.168.1.10/24"),  // duplicate: skipped
		ipnet("fe80::1/64"),       // IPv6 link-local: skipped
		ipnet("2001:db8::5/64"),   // IPv6: skipped (use -public-host)
		ipnet("203.0.113.7/24"),   // public IPv4
		&net.IPAddr{IP: net.ParseIP("172.16.0.9")},
	}
	got := connectionCodes("", 8443, testPin, addrs, "relay.firma.com.tr")
	want := []string{
		"Bağlantı kodu (LAN 192.168.1.10): FOXI1:192.168.1.10:8443:" + testPin,
		"Bağlantı kodu (LAN 10.0.0.5): FOXI1:10.0.0.5:8443:" + testPin,
		"Bağlantı kodu (IP 203.0.113.7): FOXI1:203.0.113.7:8443:" + testPin,
		"Bağlantı kodu (LAN 172.16.0.9): FOXI1:172.16.0.9:8443:" + testPin,
		"Bağlantı kodu (genel relay.firma.com.tr): FOXI1:relay.firma.com.tr:8443:" + testPin,
	}
	if len(got) != len(want) {
		t.Fatalf("got %d lines %v, want %d", len(got), got, len(want))
	}
	for i := range want {
		if got[i].String() != want[i] {
			t.Errorf("line %d = %q, want %q", i, got[i].String(), want[i])
		}
	}
}

func TestConnectionCodesSpecificListenAddress(t *testing.T) {
	addrs := []net.Addr{ipnet("192.168.1.10/24"), ipnet("10.0.0.5/8")}
	got := connectionCodes("10.0.0.5", 443, testPin, addrs, "")
	if len(got) != 1 || got[0].String() != "Bağlantı kodu (LAN 10.0.0.5): FOXI1:10.0.0.5:443:"+testPin {
		t.Fatalf("got %v", got)
	}
	// Unspecified listen address ("", "0.0.0.0", "::") means all interfaces.
	for _, h := range []string{"", "0.0.0.0", "::"} {
		if n := len(connectionCodes(h, 443, testPin, addrs, "")); n != 2 {
			t.Errorf("listen host %q: %d lines, want 2", h, n)
		}
	}
	// IPv6 public host is bracketed.
	got = connectionCodes("", 8443, testPin, nil, "2001:db8::1")
	if len(got) != 1 || got[0].Code != "FOXI1:[2001:db8::1]:8443:"+testPin {
		t.Fatalf("got %v", got)
	}
}

func TestNoUsableAddresses(t *testing.T) {
	if got := connectionCodes("", 8443, testPin, []net.Addr{ipnet("127.0.0.1/8")}, ""); len(got) != 0 {
		t.Fatalf("got %v", got)
	}
}

func TestListenPort(t *testing.T) {
	for in, want := range map[string]int{":8443": 8443, "0.0.0.0:443": 443, "[::]:1": 1, "127.0.0.1:65535": 65535} {
		if got, err := listenPort(in); err != nil || got != want {
			t.Errorf("listenPort(%q) = %d, %v; want %d", in, got, err, want)
		}
	}
	for _, in := range []string{"8443", ":0", ":x", ":70000"} {
		if _, err := listenPort(in); err == nil {
			t.Errorf("listenPort(%q): want error", in)
		}
	}
}

func TestValidPublicHost(t *testing.T) {
	for _, h := range []string{"relay.firma.com.tr", "localhost", "203.0.113.7", "2001:db8::1", "[2001:db8::1]", "r-1.example"} {
		if err := validPublicHost(h); err != nil {
			t.Errorf("validPublicHost(%q) = %v", h, err)
		}
	}
	for _, h := range []string{"", "[]", "-bad.example", "bad-.example", "a..b", "a b", "relay:443", "192.168.1", "fe80::1%eth0", "[relay.example]", "under_score.example"} {
		if err := validPublicHost(h); err == nil {
			t.Errorf("validPublicHost(%q): want error", h)
		}
	}
}
