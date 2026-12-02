package main

import (
	"errors"
	"fmt"
	"net"
	"strconv"
	"strings"
)

// Bağlantı kodu (docs/protocol.md §6): FOXI1:<host>:<port>:<64 hex pin>.
// The code carries only the relay address and its public SPKI pin; it is not
// a secret. It is printed so operators can hand one line to end users.

const codePrefix = "FOXI1:"

// formatCode returns the connection code for host (IPv4, DNS name or IPv6).
func formatCode(host string, port int, pinHex string) string {
	h := strings.TrimSuffix(strings.TrimPrefix(host, "["), "]")
	if strings.Contains(h, ":") {
		h = "[" + h + "]"
	}
	return codePrefix + h + ":" + strconv.Itoa(port) + ":" + strings.ToLower(pinHex)
}

// codeLine is one printed line: label + code.
type codeLine struct {
	Label string
	Code  string
}

func (c codeLine) String() string {
	return fmt.Sprintf("Bağlantı kodu (%s): %s", c.Label, c.Code)
}

// listenPort returns the port of the -addr flag value (":8443" → 8443).
func listenPort(addr string) (int, error) {
	_, p, err := net.SplitHostPort(addr)
	if err != nil {
		return 0, err
	}
	n, err := strconv.Atoi(p)
	if err != nil || n < 1 || n > 65535 {
		return 0, fmt.Errorf("invalid port in %q", addr)
	}
	return n, nil
}

// validPublicHost reports whether h is usable as the host of a code: an IP
// address (IPv6 with or without brackets) or a DNS name.
func validPublicHost(h string) error {
	inner := strings.TrimSuffix(strings.TrimPrefix(h, "["), "]")
	if inner == "" {
		return errors.New("empty -public-host")
	}
	if ip := net.ParseIP(inner); ip != nil {
		if strings.Contains(inner, "%") {
			return fmt.Errorf("invalid -public-host %q: zone not allowed", h)
		}
		return nil
	}
	if inner != h || len(h) > 253 {
		return fmt.Errorf("invalid -public-host %q", h)
	}
	allDigits := true
	for _, label := range strings.Split(h, ".") {
		if label == "" || len(label) > 63 || label[0] == '-' || label[len(label)-1] == '-' {
			return fmt.Errorf("invalid -public-host %q", h)
		}
		for _, r := range label {
			switch {
			case r >= 'a' && r <= 'z', r >= 'A' && r <= 'Z', r == '-':
				allDigits = false
			case r >= '0' && r <= '9':
			default:
				return fmt.Errorf("invalid -public-host %q", h)
			}
		}
	}
	if allDigits {
		return fmt.Errorf("invalid -public-host %q: not an IP address", h)
	}
	return nil
}

// connectionCodes builds one line per usable address.
//
//   - listenHost: host part of -addr; if it is a specific IP only that IP is
//     offered (the relay listens nowhere else).
//   - addrs: interface addresses (net.InterfaceAddrs in production, injected
//     in tests). Loopback, link-local, unspecified and multicast addresses
//     are skipped; IPv6 interface addresses are skipped as well (temporary
//     addresses change often; use -public-host for IPv6).
//   - publicHost: optional DNS name / public IP (-public-host).
func connectionCodes(listenHost string, port int, pinHex string, addrs []net.Addr, publicHost string) []codeLine {
	var out []codeLine
	seen := map[string]bool{}
	add := func(label, host string) {
		if seen[host] {
			return
		}
		seen[host] = true
		out = append(out, codeLine{Label: label, Code: formatCode(host, port, pinHex)})
	}

	if ip := net.ParseIP(listenHost); ip != nil && !ip.IsUnspecified() {
		add(addrLabel(ip)+" "+ip.String(), ip.String())
		addrs = nil
	}
	for _, a := range addrs {
		var ip net.IP
		switch v := a.(type) {
		case *net.IPNet:
			ip = v.IP
		case *net.IPAddr:
			ip = v.IP
		default:
			continue
		}
		v4 := ip.To4()
		if v4 == nil || v4.IsLoopback() || v4.IsLinkLocalUnicast() || v4.IsUnspecified() || v4.IsMulticast() {
			continue
		}
		add(addrLabel(v4)+" "+v4.String(), v4.String())
	}
	if publicHost != "" {
		add("genel "+publicHost, publicHost)
	}
	return out
}

func addrLabel(ip net.IP) string {
	if ip.IsPrivate() {
		return "LAN"
	}
	return "IP"
}
