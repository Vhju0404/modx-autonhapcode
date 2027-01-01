package proxy

import (
	"encoding/binary"
	"net"
	"testing"
)

func TestFreshDNSPublicFQDNAndWireRoundtrip(t *testing.T) {
	if !IsPublicFQDN("dragonsuper3.teamobi.com") || !IsPublicFQDN("dragon7.teamobi.com") {
		t.Fatalf("expected public FQDNs to return true")
	}
	for _, skip := range []string{"", "localhost", "127.0.0.1", "125.212.212.1", "::1", "mybox.local", "intranet"} {
		if IsPublicFQDN(skip) {
			t.Fatalf("IsPublicFQDN(%q) should be false", skip)
		}
	}

	q := BuildDNSAQuery("dragonsuper3.teamobi.com", 0xABCD)
	if len(q) < 16 || q[0] != 0xAB || q[1] != 0xCD {
		t.Fatalf("invalid DNS query packet: %x", q)
	}

	resp := append([]byte(nil), q...)
	resp[2], resp[3] = 0x81, 0x80
	resp[6], resp[7] = 0x00, 0x01
	resp = append(resp, 0xC0, 0x0C, 0x00, 0x01, 0x00, 0x01)
	var ttlBuf [4]byte
	binary.BigEndian.PutUint32(ttlBuf[:], 300)
	resp = append(resp, ttlBuf[:]...)
	resp = append(resp, 0x00, 0x04, 125, 212, 212, 1)

	ips, ttl := ParseDNSAResponse(resp, 0xABCD)
	if len(ips) != 1 || ips[0].String() != "125.212.212.1" || ttl != 300 {
		t.Fatalf("unexpected parsed DNS response: ips=%v ttl=%d", ips, ttl)
	}
	if badIPs, _ := ParseDNSAResponse(resp, 0x1111); len(badIPs) != 0 {
		t.Fatalf("mismatched txID must be rejected, got %v", badIPs)
	}

	host := "unit-invalidate.example.invalid"
	picked := dnsCacheStore(host, []net.IP{net.IPv4(10, 20, 30, 40).To4()}, 10)
	if picked == nil || picked.String() != "10.20.30.40" {
		t.Fatalf("unexpected cached IP: %v", picked)
	}
	if got := dnsCacheLookup(host); got == nil || got.String() != "10.20.30.40" {
		t.Fatalf("expected cache hit, got %v", got)
	}
	InvalidateDNS(host)
	if got := dnsCacheLookup(host); got != nil {
		t.Fatalf("expected cache miss after InvalidateDNS, got %v", got)
	}
}
