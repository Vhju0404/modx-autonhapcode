//! Fresh-DNS resolver & Win2012R2-safe TCP KeepAlive for rotating TeaMobi servers
//! (e.g. Super 3 `dragonsuper3.teamobi.com`, TTL 300s).
//!
//! Uses zero-dependency RFC 1035 A-record queries over UDP:53 directly to Cloudflare (`1.1.1.1`)
//! and Google (`8.8.8.8`) with a short singleflight cache (`<= 15s`), instant invalidation on
//! connect/handshake failure, automatic OS DNS fallback, and Winsock2 `SIO_KEEPALIVE_VALS` (15s/5s).

use std::collections::HashMap;
use std::io;
use std::net::{IpAddr, Ipv4Addr, SocketAddr, UdpSocket};
use std::sync::atomic::{AtomicU16, AtomicUsize, Ordering};
use std::sync::{OnceLock, RwLock};
use std::time::{Duration, Instant};

use tokio::net::{lookup_host, TcpStream};
use tokio::sync::Mutex as AsyncMutex;

const DNS_MIN_TTL_SECS: u32 = 5;
const DNS_MAX_TTL_SECS: u32 = 15;
const UDP_DNS_READ_TIMEOUT: Duration = Duration::from_millis(1_200);
const UDP_DNS_WRITE_TIMEOUT: Duration = Duration::from_millis(800);

const PUBLIC_DNS_SERVERS: [SocketAddr; 2] = [
    SocketAddr::new(IpAddr::V4(Ipv4Addr::new(1, 1, 1, 1)), 53),
    SocketAddr::new(IpAddr::V4(Ipv4Addr::new(8, 8, 8, 8)), 53),
];

struct DnsCacheEntry {
    addrs: Vec<SocketAddr>,
    expires_at: Instant,
}

static DNS_CACHE: OnceLock<RwLock<HashMap<(String, u16), DnsCacheEntry>>> = OnceLock::new();
static DNS_RESOLVE_LOCK: OnceLock<AsyncMutex<()>> = OnceLock::new();
static DNS_RR: AtomicUsize = AtomicUsize::new(0);
static DNS_TX_ID: AtomicU16 = AtomicU16::new(0x5A4E);

fn dns_cache() -> &'static RwLock<HashMap<(String, u16), DnsCacheEntry>> {
    DNS_CACHE.get_or_init(|| RwLock::new(HashMap::new()))
}

/// Enable OS-level TCP KeepAlive (`15s` idle / `5s` probe interval) using pure Winsock2 `WSAIoctl`
/// (`ws2_32.dll`, Win 2000 – Win 11, 100% Win Server 2012 R2 `msvcrt.dll` compatible).
#[cfg(windows)]
pub fn apply_tcp_keepalive(stream: &TcpStream) -> io::Result<()> {
    use std::ffi::c_void;
    use std::os::windows::io::AsRawSocket;

    #[repr(C)]
    struct TcpKeepAlive {
        onoff: u32,
        keepalivetime: u32,
        keepaliveinterval: u32,
    }

    const SIO_KEEPALIVE_VALS: u32 = 0x9800_0004;

    #[link(name = "ws2_32")]
    extern "system" {
        fn WSAIoctl(
            s: usize,
            dw_io_control_code: u32,
            lpv_in_buffer: *const c_void,
            cb_in_buffer: u32,
            lpv_out_buffer: *mut c_void,
            cb_out_buffer: u32,
            lpcb_bytes_returned: *mut u32,
            lp_overlapped: *mut c_void,
            lp_completion_routine: *mut c_void,
        ) -> i32;
    }

    let cfg = TcpKeepAlive {
        onoff: 1,
        keepalivetime: 15_000,
        keepaliveinterval: 5_000,
    };
    let mut bytes_ret: u32 = 0;
    let rc = unsafe {
        WSAIoctl(
            stream.as_raw_socket() as usize,
            SIO_KEEPALIVE_VALS,
            &cfg as *const TcpKeepAlive as *const c_void,
            std::mem::size_of::<TcpKeepAlive>() as u32,
            std::ptr::null_mut(),
            0,
            &mut bytes_ret,
            std::ptr::null_mut(),
            std::ptr::null_mut(),
        )
    };
    if rc == 0 {
        Ok(())
    } else {
        Err(io::Error::last_os_error())
    }
}

#[cfg(not(windows))]
pub fn apply_tcp_keepalive(_stream: &TcpStream) -> io::Result<()> {
    Ok(())
}

/// Returns `true` when `host` is a public FQDN suitable for external UDP:53 DNS lookup
/// (excludes literal IPs, `localhost`, single-label LAN names, and `.local`).
pub fn is_public_fqdn(host: &str) -> bool {
    let h = host.trim().trim_end_matches('.');
    if h.is_empty() || h.len() > 253 || h.parse::<IpAddr>().is_ok() {
        return false;
    }
    if !h.contains('.') {
        return false;
    }
    let low = h.to_ascii_lowercase();
    !(low == "localhost" || low.ends_with(".localhost") || low.ends_with(".local"))
}

/// Immediately evict cached IP records for `host` (called on TCP connect or `-27` handshake failure).
pub fn invalidate_dns_cache(host: &str) {
    let needle = host.trim().trim_end_matches('.').to_ascii_lowercase();
    if needle.is_empty() {
        return;
    }
    if let Ok(mut guard) = dns_cache().write() {
        guard.retain(|(h, _), _| h != &needle);
    }
}

#[cfg(test)]
pub fn cached_dns_entry_count() -> usize {
    dns_cache().read().map(|g| g.len()).unwrap_or(0)
}

fn cache_lookup(host_low: &str, port: u16) -> Option<SocketAddr> {
    let guard = dns_cache().read().ok()?;
    let entry = guard.get(&(host_low.to_string(), port))?;
    if entry.addrs.is_empty() || Instant::now() >= entry.expires_at {
        return None;
    }
    let idx = DNS_RR.fetch_add(1, Ordering::Relaxed) % entry.addrs.len();
    Some(entry.addrs[idx])
}

fn cache_store(host_low: String, port: u16, addrs: Vec<SocketAddr>, ttl_secs: u32) -> SocketAddr {
    let pick = addrs[DNS_RR.fetch_add(1, Ordering::Relaxed) % addrs.len()];
    let clamped = ttl_secs.clamp(DNS_MIN_TTL_SECS, DNS_MAX_TTL_SECS);
    let expires_at = Instant::now() + Duration::from_secs(clamped as u64);
    if let Ok(mut guard) = dns_cache().write() {
        if guard.len() > 128 {
            guard.clear();
        }
        guard.insert((host_low, port), DnsCacheEntry { addrs, expires_at });
    }
    pick
}

/// Build an RFC 1035 standard A-record DNS query (`RD=1`, `QTYPE=A`, `QCLASS=IN`).
pub fn build_a_query(host: &str, tx_id: u16) -> Option<Vec<u8>> {
    let trimmed = host.trim().trim_end_matches('.');
    if trimmed.is_empty() || trimmed.len() > 253 {
        return None;
    }
    let mut pkt = Vec::with_capacity(trimmed.len() + 24);
    pkt.extend_from_slice(&tx_id.to_be_bytes());
    pkt.extend_from_slice(&[0x01, 0x00]); // standard query, RD=1
    pkt.extend_from_slice(&[0x00, 0x01]); // QDCOUNT=1
    pkt.extend_from_slice(&[0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
    for label in trimmed.split('.') {
        let lb = label.as_bytes();
        if lb.is_empty() || lb.len() > 63 || !lb.iter().all(|b| b.is_ascii()) {
            return None;
        }
        pkt.push(lb.len() as u8);
        pkt.extend_from_slice(lb);
    }
    pkt.push(0x00);
    pkt.extend_from_slice(&[0x00, 0x01]); // QTYPE=A
    pkt.extend_from_slice(&[0x00, 0x01]); // QCLASS=IN
    Some(pkt)
}

fn skip_dns_name(buf: &[u8], mut pos: usize) -> Option<usize> {
    let mut steps = 0usize;
    while pos < buf.len() && steps < 64 {
        let b = buf[pos];
        if b == 0 {
            return Some(pos + 1);
        }
        if (b & 0xC0) == 0xC0 {
            return if pos + 2 <= buf.len() { Some(pos + 2) } else { None };
        }
        if (b & 0xC0) != 0 {
            return None;
        }
        pos = pos.checked_add(1)?.checked_add(b as usize)?;
        steps += 1;
    }
    None
}

/// Parse IPv4 `A` records and their TTLs from a DNS wire response.
pub fn parse_a_response(buf: &[u8], expected_tx_id: u16) -> Vec<(Ipv4Addr, u32)> {
    if buf.len() < 12 {
        return Vec::new();
    }
    let tx_id = u16::from_be_bytes([buf[0], buf[1]]);
    let flags = u16::from_be_bytes([buf[2], buf[3]]);
    if tx_id != expected_tx_id || (flags & 0x8000) == 0 || (flags & 0x000F) != 0 {
        return Vec::new();
    }
    let qd_count = u16::from_be_bytes([buf[4], buf[5]]) as usize;
    let an_count = u16::from_be_bytes([buf[6], buf[7]]) as usize;
    if qd_count > 16 || an_count == 0 || an_count > 64 {
        return Vec::new();
    }

    let mut pos = 12usize;
    for _ in 0..qd_count {
        let Some(next) = skip_dns_name(buf, pos) else {
            return Vec::new();
        };
        if next + 4 > buf.len() {
            return Vec::new();
        }
        pos = next + 4;
    }

    let mut out = Vec::new();
    for _ in 0..an_count {
        let Some(next) = skip_dns_name(buf, pos) else {
            break;
        };
        if next + 10 > buf.len() {
            break;
        }
        let rtype = u16::from_be_bytes([buf[next], buf[next + 1]]);
        let rclass = u16::from_be_bytes([buf[next + 2], buf[next + 3]]);
        let ttl = u32::from_be_bytes([buf[next + 4], buf[next + 5], buf[next + 6], buf[next + 7]]);
        let rdlen = u16::from_be_bytes([buf[next + 8], buf[next + 9]]) as usize;
        let rdata_start = next + 10;
        let Some(rdata_end) = rdata_start.checked_add(rdlen) else {
            break;
        };
        if rdata_end > buf.len() {
            break;
        }
        if rtype == 1 && rclass == 1 && rdlen == 4 {
            let ip = Ipv4Addr::new(
                buf[rdata_start],
                buf[rdata_start + 1],
                buf[rdata_start + 2],
                buf[rdata_start + 3],
            );
            if !ip.is_unspecified() && !out.iter().any(|(e, _)| e == &ip) {
                out.push((ip, ttl));
            }
        }
        pos = rdata_end;
    }
    out
}

/// Query public UDP DNS (`1.1.1.1:53`, then `8.8.8.8:53`) directly, bypassing stale Windows/ISP cache.
pub fn query_udp_dns_a_sync(host: &str) -> Option<(Vec<Ipv4Addr>, u32)> {
    let tx_id = DNS_TX_ID.fetch_add(1, Ordering::Relaxed).wrapping_add(1);
    let query = build_a_query(host, tx_id)?;
    let sock = UdpSocket::bind("0.0.0.0:0").ok()?;
    let _ = sock.set_write_timeout(Some(UDP_DNS_WRITE_TIMEOUT));
    let _ = sock.set_read_timeout(Some(UDP_DNS_READ_TIMEOUT));

    let mut buf = [0u8; 512];
    for server in PUBLIC_DNS_SERVERS {
        if sock.send_to(&query, server).is_err() {
            continue;
        }
        for _ in 0..4 {
            let Ok((n, src)) = sock.recv_from(&mut buf) else {
                break;
            };
            if src != server {
                continue;
            }
            let recs = parse_a_response(&buf[..n], tx_id);
            if !recs.is_empty() {
                let min_ttl = recs.iter().map(|&(_, t)| t).min().unwrap_or(DNS_MAX_TTL_SECS);
                let ips: Vec<Ipv4Addr> = recs.into_iter().map(|(ip, _)| ip).collect();
                return Some((ips, min_ttl));
            }
            break;
        }
    }
    None
}

/// Resolve `(host, port)` asynchronously via `<= 15s` singleflight cache + fresh UDP:53 DNS
/// (`1.1.1.1` / `8.8.8.8`), falling back to OS DNS if UDP:53 is unreachable.
pub async fn resolve_cached(host: &str, port: u16) -> io::Result<SocketAddr> {
    if let Ok(ip) = host.trim().parse::<IpAddr>() {
        return Ok(SocketAddr::new(ip, port));
    }
    let host_low = host.trim().trim_end_matches('.').to_ascii_lowercase();
    if let Some(hit) = cache_lookup(&host_low, port) {
        return Ok(hit);
    }
    let _single = DNS_RESOLVE_LOCK
        .get_or_init(|| AsyncMutex::new(()))
        .lock()
        .await;
    if let Some(hit) = cache_lookup(&host_low, port) {
        return Ok(hit);
    }

    if is_public_fqdn(&host_low) {
        let h_clone = host_low.clone();
        if let Ok(Some((ips, ttl))) =
            tokio::task::spawn_blocking(move || query_udp_dns_a_sync(&h_clone)).await
        {
            let addrs: Vec<SocketAddr> = ips
                .into_iter()
                .map(|ip| SocketAddr::new(IpAddr::V4(ip), port))
                .collect();
            return Ok(cache_store(host_low, port, addrs, ttl));
        }
    }

    let resolved: Vec<SocketAddr> = lookup_host((host, port)).await?.collect();
    if resolved.is_empty() {
        return Err(io::Error::new(
            io::ErrorKind::AddrNotAvailable,
            "DNS returned no addresses",
        ));
    }
    let mut ipv4: Vec<SocketAddr> = resolved.iter().copied().filter(|a| a.is_ipv4()).collect();
    let addrs = if !ipv4.is_empty() {
        ipv4.shrink_to_fit();
        ipv4
    } else {
        resolved
    };
    Ok(cache_store(host_low, port, addrs, DNS_MAX_TTL_SECS))
}

/// Resolve a public FQDN target into its fresh IPv4 before sending it to a Proxy
/// so residential/ISP proxy DNS caches can NEVER trap rotating servers like Super 3.
pub async fn resolve_target_for_proxy_async(target_host: &str, target_port: u16) -> String {
    if !is_public_fqdn(target_host) {
        return target_host.to_string();
    }
    match resolve_cached(target_host, target_port).await {
        Ok(SocketAddr::V4(v4)) => v4.ip().to_string(),
        _ => target_host.to_string(),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use tokio::net::TcpListener;

    #[test]
    fn public_fqdn_filter_skips_localhost_and_literals() {
        assert!(is_public_fqdn("dragonsuper3.teamobi.com"));
        assert!(is_public_fqdn("dragon7.teamobi.com"));
        assert!(!is_public_fqdn("localhost"));
        assert!(!is_public_fqdn("127.0.0.1"));
        assert!(!is_public_fqdn("125.212.212.1"));
        assert!(!is_public_fqdn("::1"));
        assert!(!is_public_fqdn("mybox.local"));
    }

    #[test]
    fn dns_wire_query_and_compressed_a_response_roundtrip() {
        let q = build_a_query("dragonsuper3.teamobi.com", 0xABCD).expect("valid query");
        assert_eq!(&q[0..2], &[0xAB, 0xCD]);
        assert_eq!(&q[q.len() - 4..], &[0x00, 0x01, 0x00, 0x01]);

        let mut resp = q.clone();
        resp[2] = 0x81;
        resp[3] = 0x80;
        resp[6] = 0x00;
        resp[7] = 0x01;
        resp.extend_from_slice(&[0xC0, 0x0C]);
        resp.extend_from_slice(&[0x00, 0x01, 0x00, 0x01]);
        resp.extend_from_slice(&300u32.to_be_bytes());
        resp.extend_from_slice(&[0x00, 0x04]);
        resp.extend_from_slice(&[125, 212, 212, 1]);

        let recs = parse_a_response(&resp, 0xABCD);
        assert_eq!(recs, vec![(Ipv4Addr::new(125, 212, 212, 1), 300)]);
        assert!(parse_a_response(&resp, 0x1111).is_empty());
    }

    #[test]
    fn cache_store_lookup_and_instant_invalidation() {
        let host = "unit-invalidate.example.invalid";
        let addr = SocketAddr::new(IpAddr::V4(Ipv4Addr::new(10, 20, 30, 40)), 17001);
        let picked = cache_store(host.into(), 17001, vec![addr], 10);
        assert_eq!(picked, addr);
        assert_eq!(cache_lookup(host, 17001), Some(addr));
        invalidate_dns_cache(host);
        assert_eq!(cache_lookup(host, 17001), None);
    }

    #[tokio::test]
    async fn apply_tcp_keepalive_succeeds_on_loopback_socket() {
        let ln = TcpListener::bind("127.0.0.1:0").await.unwrap();
        let addr = ln.local_addr().unwrap();
        let accept = tokio::spawn(async move { ln.accept().await });
        let client = TcpStream::connect(addr).await.unwrap();
        apply_tcp_keepalive(&client).expect("WSAIoctl SIO_KEEPALIVE_VALS must succeed");
        let _ = accept.await;
    }
}
