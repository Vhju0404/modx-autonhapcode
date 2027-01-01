package proxy

import (
	"encoding/binary"
	"net"
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

const (
	dnsMinTTLSecs = 5
	dnsMaxTTLSecs = 15
	dnsMaxEntries = 128
)

var (
	publicDNSAddrs = []string{"1.1.1.1:53", "8.8.8.8:53"}

	dnsCacheMu sync.RWMutex
	dnsCache   = make(map[string]dnsCacheEntry)
	dnsRR      uint64
	dnsTxID    uint32 = 0x4E52
)

type dnsCacheEntry struct {
	ips       []net.IP
	expiresAt time.Time
}

// IsPublicFQDN trả về true với tên miền công khai cần tra UDP:53 trực tiếp
// (loại IP literal, localhost, tên LAN không có dấu chấm, .local).
func IsPublicFQDN(host string) bool {
	h := strings.TrimSuffix(strings.TrimSpace(host), ".")
	if h == "" || len(h) > 253 {
		return false
	}
	if net.ParseIP(h) != nil {
		return false
	}
	if !strings.Contains(h, ".") {
		return false
	}
	low := strings.ToLower(h)
	return low != "localhost" && !strings.HasSuffix(low, ".localhost") && !strings.HasSuffix(low, ".local")
}

// InvalidateDNS xóa cache DNS ngay lập tức khi kết nối/handshake lỗi.
func InvalidateDNS(host string) {
	key := strings.ToLower(strings.TrimSuffix(strings.TrimSpace(host), "."))
	if key == "" {
		return
	}
	dnsCacheMu.Lock()
	delete(dnsCache, key)
	dnsCacheMu.Unlock()
}

// BuildDNSAQuery dựng gói truy vấn RFC 1035 bản ghi A (RD=1, QTYPE=A, QCLASS=IN).
func BuildDNSAQuery(host string, txID uint16) []byte {
	trimmed := strings.TrimSuffix(strings.TrimSpace(host), ".")
	if trimmed == "" || len(trimmed) > 253 {
		return nil
	}
	pkt := make([]byte, 0, len(trimmed)+24)
	pkt = append(pkt, byte(txID>>8), byte(txID&0xFF))
	pkt = append(pkt, 0x01, 0x00) // standard query, RD=1
	pkt = append(pkt, 0x00, 0x01) // QDCOUNT=1
	pkt = append(pkt, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00)
	labels := strings.Split(trimmed, ".")
	for _, lb := range labels {
		if len(lb) == 0 || len(lb) > 63 {
			return nil
		}
		for i := 0; i < len(lb); i++ {
			if lb[i] >= 0x80 {
				return nil
			}
		}
		pkt = append(pkt, byte(len(lb)))
		pkt = append(pkt, lb...)
	}
	pkt = append(pkt, 0x00, 0x00, 0x01, 0x00, 0x01)
	return pkt
}

func skipDNSName(buf []byte, pos int) int {
	for steps := 0; pos < len(buf) && steps < 64; steps++ {
		b := buf[pos]
		if b == 0 {
			return pos + 1
		}
		if (b & 0xC0) == 0xC0 {
			if pos+2 <= len(buf) {
				return pos + 2
			}
			return -1
		}
		if (b & 0xC0) != 0 {
			return -1
		}
		pos += 1 + int(b)
	}
	return -1
}

// ParseDNSAResponse giải mã danh sách IPv4 A-record + minTTL từ gói DNS trả về.
func ParseDNSAResponse(buf []byte, expectedTxID uint16) ([]net.IP, uint32) {
	if len(buf) < 12 {
		return nil, dnsMaxTTLSecs
	}
	txID := binary.BigEndian.Uint16(buf[0:2])
	flags := binary.BigEndian.Uint16(buf[2:4])
	if txID != expectedTxID || (flags&0x8000) == 0 || (flags&0x000F) != 0 {
		return nil, dnsMaxTTLSecs
	}
	qdCount := int(binary.BigEndian.Uint16(buf[4:6]))
	anCount := int(binary.BigEndian.Uint16(buf[6:8]))
	if qdCount > 16 || anCount <= 0 || anCount > 64 {
		return nil, dnsMaxTTLSecs
	}
	pos := 12
	for i := 0; i < qdCount; i++ {
		next := skipDNSName(buf, pos)
		if next < 0 || next+4 > len(buf) {
			return nil, dnsMaxTTLSecs
		}
		pos = next + 4
	}
	var out []net.IP
	seen := make(map[string]bool)
	bestTTL := uint32(0xFFFFFFFF)
	for i := 0; i < anCount; i++ {
		next := skipDNSName(buf, pos)
		if next < 0 || next+10 > len(buf) {
			break
		}
		rtype := binary.BigEndian.Uint16(buf[next : next+2])
		rclass := binary.BigEndian.Uint16(buf[next+2 : next+4])
		ttl := binary.BigEndian.Uint32(buf[next+4 : next+8])
		rdlen := int(binary.BigEndian.Uint16(buf[next+8 : next+10]))
		rdataStart := next + 10
		rdataEnd := rdataStart + rdlen
		if rdataEnd > len(buf) {
			break
		}
		if rtype == 1 && rclass == 1 && rdlen == 4 {
			ip := net.IPv4(buf[rdataStart], buf[rdataStart+1], buf[rdataStart+2], buf[rdataStart+3]).To4()
			if ip != nil && !ip.IsUnspecified() && !seen[ip.String()] {
				seen[ip.String()] = true
				out = append(out, ip)
				if ttl < bestTTL {
					bestTTL = ttl
				}
			}
		}
		pos = rdataEnd
	}
	if len(out) == 0 || bestTTL == 0xFFFFFFFF {
		return out, dnsMaxTTLSecs
	}
	return out, bestTTL
}

// QueryUDPDNSASync truy vấn trực tiếp 1.1.1.1:53 và 8.8.8.8:53 bỏ qua cache Windows/ISP.
func QueryUDPDNSASync(host string) ([]net.IP, uint32) {
	txID := uint16(atomic.AddUint32(&dnsTxID, 1) & 0xFFFF)
	if txID == 0 {
		txID = 1
	}
	query := BuildDNSAQuery(host, txID)
	if len(query) == 0 {
		return nil, dnsMaxTTLSecs
	}
	pc, err := net.ListenPacket("udp4", ":0")
	if err != nil {
		return nil, dnsMaxTTLSecs
	}
	defer pc.Close()

	buf := make([]byte, 512)
	for _, srv := range publicDNSAddrs {
		raddr, err := net.ResolveUDPAddr("udp4", srv)
		if err != nil {
			continue
		}
		_ = pc.SetDeadline(time.Now().Add(1200 * time.Millisecond))
		if _, err := pc.WriteTo(query, raddr); err != nil {
			continue
		}
		for tries := 0; tries < 4; tries++ {
			n, from, err := pc.ReadFrom(buf)
			if err != nil {
				break
			}
			uFrom, ok := from.(*net.UDPAddr)
			if !ok || !uFrom.IP.Equal(raddr.IP) || uFrom.Port != 53 {
				continue
			}
			ips, ttl := ParseDNSAResponse(buf[:n], txID)
			if len(ips) > 0 {
				return ips, ttl
			}
			break
		}
	}
	return nil, dnsMaxTTLSecs
}

func dnsCacheLookup(hostLow string) net.IP {
	now := time.Now()
	dnsCacheMu.RLock()
	entry, ok := dnsCache[hostLow]
	dnsCacheMu.RUnlock()
	if !ok || len(entry.ips) == 0 || !now.Before(entry.expiresAt) {
		return nil
	}
	idx := atomic.AddUint64(&dnsRR, 1) % uint64(len(entry.ips))
	return entry.ips[idx]
}

func dnsCacheStore(hostLow string, ips []net.IP, ttlSecs uint32) net.IP {
	if len(ips) == 0 {
		return nil
	}
	clamped := int(ttlSecs)
	if clamped < dnsMinTTLSecs {
		clamped = dnsMinTTLSecs
	}
	if clamped > dnsMaxTTLSecs {
		clamped = dnsMaxTTLSecs
	}
	exp := time.Now().Add(time.Duration(clamped) * time.Second)
	dnsCacheMu.Lock()
	if len(dnsCache) >= dnsMaxEntries {
		dnsCache = make(map[string]dnsCacheEntry)
	}
	dnsCache[hostLow] = dnsCacheEntry{ips: ips, expiresAt: exp}
	dnsCacheMu.Unlock()
	idx := atomic.AddUint64(&dnsRR, 1) % uint64(len(ips))
	return ips[idx]
}

// ResolveTargetForProxy phân giải FQDN công khai sang IPv4 tươi trước khi đưa qua Proxy,
// ngăn cache DNS cũ phía ISP/Proxy làm kẹt máy chủ xoay IP như Super 3.
func ResolveTargetForProxy(targetHost string) string {
	if !IsPublicFQDN(targetHost) {
		return targetHost
	}
	hostLow := strings.ToLower(strings.TrimSuffix(strings.TrimSpace(targetHost), "."))
	if ip := dnsCacheLookup(hostLow); ip != nil {
		return ip.String()
	}
	if ips, ttl := QueryUDPDNSASync(hostLow); len(ips) > 0 {
		if picked := dnsCacheStore(hostLow, ips, ttl); picked != nil {
			return picked.String()
		}
	}
	return targetHost
}
