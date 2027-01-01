use rand::Rng;
use std::fmt;
use std::io;
use std::net::Ipv4Addr;
use std::sync::OnceLock;
use std::time::Duration;
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::TcpStream;
use tokio::sync::Semaphore;
use tokio::time::timeout;

use crate::fresh_dns::{
    apply_tcp_keepalive, invalidate_dns_cache, resolve_cached, resolve_target_for_proxy_async,
};
#[cfg(test)]
use crate::fresh_dns::cached_dns_entry_count;

const MAX_CONCURRENT_DIALS: usize = 36;

static DIAL_SEM: OnceLock<Semaphore> = OnceLock::new();

fn dial_semaphore() -> &'static Semaphore {
    DIAL_SEM.get_or_init(|| Semaphore::new(MAX_CONCURRENT_DIALS))
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum ProxyKind {
    Direct,
    Socks5,
    Http,
}

#[derive(Clone)]
pub struct ProxyConfig {
    pub kind: ProxyKind,
    pub host: String,
    pub port: u16,
    pub username: String,
    pub password: String,
}

impl fmt::Debug for ProxyConfig {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "Proxy({:?} {}:{})", self.kind, self.host, self.port)
    }
}

impl ProxyConfig {
    pub fn direct() -> Self {
        Self {
            kind: ProxyKind::Direct,
            host: String::new(),
            port: 0,
            username: String::new(),
            password: String::new(),
        }
    }

    /// Parse `socks5://user:pass@host:port`, `http://...`, or `host:port[:user:pass]`.
    pub fn parse(raw: &str) -> Result<Self, String> {
        let s = raw.trim();
        if s.is_empty() || s.eq_ignore_ascii_case("home") || s.eq_ignore_ascii_case("direct") {
            return Ok(Self::direct());
        }
        let (kind, rest) = if let Some(r) = s.strip_prefix("socks5://").or_else(|| s.strip_prefix("socks5h://")).or_else(|| s.strip_prefix("socks://")) {
            (ProxyKind::Socks5, r)
        } else if let Some(r) = s.strip_prefix("http://").or_else(|| s.strip_prefix("https://")) {
            (ProxyKind::Http, r)
        } else if s.contains("://") {
            return Err("unsupported proxy scheme".into());
        } else {
            (ProxyKind::Http, s)
        };
        let rest = rest.split('/').next().unwrap_or(rest).trim();

        if let Some(at) = rest.rfind('@') {
            let auth = &rest[..at];
            let hp = &rest[at + 1..];
            let (host, port_s) = hp.rsplit_once(':').ok_or("missing proxy port")?;
            let port: u16 = port_s.parse().map_err(|_| "invalid proxy port")?;
            let (user, pass) = auth.split_once(':').unwrap_or((auth, ""));
            return Ok(Self {
                kind,
                host: host.trim().to_string(),
                port,
                username: user.to_string(),
                password: pass.to_string(),
            });
        }

        let parts: Vec<&str> = rest.split(':').collect();
        if parts.len() == 2 {
            let port: u16 = parts[1].parse().map_err(|_| "invalid proxy port")?;
            return Ok(Self {
                kind,
                host: parts[0].trim().to_string(),
                port,
                username: String::new(),
                password: String::new(),
            });
        }
        if parts.len() >= 4 {
            let port: u16 = parts[1].parse().map_err(|_| "invalid proxy port")?;
            return Ok(Self {
                kind,
                host: parts[0].trim().to_string(),
                port,
                username: parts[2].to_string(),
                password: parts[3..].join(":"),
            });
        }
        Err("unrecognized proxy format".into())
    }

    pub fn is_sticky_template(&self) -> bool {
        self.kind != ProxyKind::Direct
            && (self.username.contains("-session-")
                || self.username.contains("_session_")
                || self.username.contains("{session}"))
    }

    pub fn with_session_id(&self, sid: &str) -> Self {
        if !self.is_sticky_template() || sid.is_empty() {
            return self.clone();
        }
        let mut out = self.clone();
        if let Some(idx) = out.username.find("-session-") {
            let start = idx + "-session-".len();
            let end = out.username[start..]
                .find(|c: char| !c.is_ascii_alphanumeric())
                .map(|o| start + o)
                .unwrap_or(out.username.len());
            out.username.replace_range(start..end, sid);
        } else if let Some(idx) = out.username.find("_session_") {
            let start = idx + "_session_".len();
            let end = out.username[start..]
                .find(|c: char| !c.is_ascii_alphanumeric())
                .map(|o| start + o)
                .unwrap_or(out.username.len());
            out.username.replace_range(start..end, sid);
        } else if out.username.contains("{session}") {
            out.username = out.username.replace("{session}", sid);
        }
        out
    }

    pub fn masked_label(&self) -> String {
        if self.kind == ProxyKind::Direct {
            return "Direct".to_string();
        }
        if let Some(idx) = self.username.find("-session-") {
            let start = idx + "-session-".len();
            let tail = &self.username[start..];
            let sid: String = tail.chars().take_while(|c| c.is_ascii_alphanumeric()).take(4).collect();
            return format!("{}:{} [s:{}]", self.host, self.port, sid);
        }
        format!("{}:{}", self.host, self.port)
    }

    pub fn format_uri(&self) -> String {
        let scheme = match self.kind {
            ProxyKind::Direct => return String::new(),
            ProxyKind::Socks5 => "socks5",
            ProxyKind::Http => "http",
        };
        if self.username.is_empty() {
            format!("{}://{}:{}", scheme, self.host, self.port)
        } else {
            format!("{}://{}:{}@{}:{}", scheme, self.username, self.password, self.host, self.port)
        }
    }

    /// Widen overly-narrow sticky geo filters (`-state-...` / `-city-...`) back to `-country-XX`
    /// in memory when local city residential peers are exhausted (e.g. HTTP 502 Bad Gateway under 100 threads).
    /// Remains 100% fail-closed (never touches user files or falls back to Direct).
    pub fn strip_sticky_city_filter(&self) -> Self {
        if !self.is_sticky_template() {
            return self.clone();
        }
        let mut out = self.clone();
        for key in ["-state-", "-city-", "-region-"] {
            while let Some(idx) = out.username.find(key) {
                let after = idx + key.len();
                let end = out.username[after..]
                    .find('-')
                    .map(|o| after + o)
                    .unwrap_or(out.username.len());
                out.username.replace_range(idx..end, "");
            }
        }
        out
    }

    pub fn resolve_initial_sticky(&self) -> Self {
        if self.is_sticky_template() && self.username.contains("{session}") {
            self.with_session_id(&random_session_id())
        } else {
            self.clone()
        }
    }
}

pub fn random_session_id() -> String {
    const ALPHABET: &[u8] = b"abcdefghijklmnopqrstuvwxyz0123456789";
    let mut rng = rand::thread_rng();
    let mut s = String::with_capacity(8);
    for _ in 0..8 {
        let idx = rng.gen_range(0..ALPHABET.len());
        s.push(ALPHABET[idx] as char);
    }
    s
}

/// Connect to target through Direct / SOCKS5 / HTTP CONNECT (strict fail-closed,
/// DNS-cached, and globally bounded by `MAX_CONCURRENT_DIALS` to protect home router NAT).
pub async fn connect_tcp(
    proxy: &ProxyConfig,
    target_host: &str,
    target_port: u16,
    connect_timeout: Duration,
) -> io::Result<TcpStream> {
    let _permit = timeout(Duration::from_secs(45), dial_semaphore().acquire())
        .await
        .map_err(|_| io::Error::new(io::ErrorKind::TimedOut, "dial queue timeout"))?
        .map_err(|_| io::Error::new(io::ErrorKind::Other, "dial semaphore closed"))?;

    let res = timeout(connect_timeout, async {
        match proxy.kind {
            ProxyKind::Direct => {
                let addr = resolve_cached(target_host, target_port).await?;
                let s = match TcpStream::connect(addr).await {
                    Ok(s) => s,
                    Err(e) => {
                        invalidate_dns_cache(target_host);
                        return Err(e);
                    }
                };
                let _ = s.set_nodelay(true);
                let _ = apply_tcp_keepalive(&s);
                Ok(s)
            }
            ProxyKind::Socks5 => {
                let addr = resolve_cached(proxy.host.as_str(), proxy.port).await?;
                let mut s = match TcpStream::connect(addr).await {
                    Ok(s) => s,
                    Err(e) => {
                        invalidate_dns_cache(proxy.host.as_str());
                        return Err(e);
                    }
                };
                let _ = s.set_nodelay(true);
                let _ = apply_tcp_keepalive(&s);
                let dial_target = resolve_target_for_proxy_async(target_host, target_port).await;
                if let Err(e) = socks5_handshake(&mut s, proxy, &dial_target, target_port).await {
                    invalidate_dns_cache(target_host);
                    return Err(e);
                }
                Ok(s)
            }
            ProxyKind::Http => {
                let addr = resolve_cached(proxy.host.as_str(), proxy.port).await?;
                let mut s = match TcpStream::connect(addr).await {
                    Ok(s) => s,
                    Err(e) => {
                        invalidate_dns_cache(proxy.host.as_str());
                        return Err(e);
                    }
                };
                let _ = s.set_nodelay(true);
                let _ = apply_tcp_keepalive(&s);
                let dial_target = resolve_target_for_proxy_async(target_host, target_port).await;
                if let Err(e) = http_connect_handshake(&mut s, proxy, &dial_target, target_port).await {
                    invalidate_dns_cache(target_host);
                    return Err(e);
                }
                Ok(s)
            }
        }
    })
    .await;
    match res {
        Ok(Ok(s)) => Ok(s),
        Ok(Err(e)) => Err(e),
        Err(_) => {
            invalidate_dns_cache(target_host);
            Err(io::Error::new(io::ErrorKind::TimedOut, "proxy/target connect timeout"))
        }
    }
}

async fn socks5_handshake(
    s: &mut TcpStream,
    proxy: &ProxyConfig,
    target_host: &str,
    target_port: u16,
) -> io::Result<()> {
    let has_auth = !proxy.username.is_empty();
    if has_auth {
        s.write_all(&[0x05, 0x02, 0x00, 0x02]).await?;
    } else {
        s.write_all(&[0x05, 0x01, 0x00]).await?;
    }
    let mut resp = [0u8; 2];
    s.read_exact(&mut resp).await?;
    if resp[0] != 0x05 {
        return Err(io::Error::new(io::ErrorKind::InvalidData, "not SOCKS5"));
    }
    if resp[1] == 0x02 {
        let u = proxy.username.as_bytes();
        let p = proxy.password.as_bytes();
        if u.len() > 255 || p.len() > 255 {
            return Err(io::Error::new(io::ErrorKind::InvalidInput, "SOCKS5 auth too long"));
        }
        let mut auth = Vec::with_capacity(3 + u.len() + p.len());
        auth.push(0x01);
        auth.push(u.len() as u8);
        auth.extend_from_slice(u);
        auth.push(p.len() as u8);
        auth.extend_from_slice(p);
        s.write_all(&auth).await?;
        s.read_exact(&mut resp).await?;
        if resp[1] != 0x00 {
            return Err(io::Error::new(io::ErrorKind::PermissionDenied, format!("SOCKS5 auth rejected ({})", resp[1])));
        }
    } else if resp[1] != 0x00 {
        return Err(io::Error::new(io::ErrorKind::PermissionDenied, format!("SOCKS5 unsupported method {}", resp[1])));
    }

    let mut req = if let Ok(v4) = target_host.parse::<Ipv4Addr>() {
        let mut r = Vec::with_capacity(10);
        r.extend_from_slice(&[0x05, 0x01, 0x00, 0x01]);
        r.extend_from_slice(&v4.octets());
        r.extend_from_slice(&target_port.to_be_bytes());
        r
    } else {
        let hb = target_host.as_bytes();
        if hb.len() > 255 {
            return Err(io::Error::new(io::ErrorKind::InvalidInput, "target host too long"));
        }
        let mut r = Vec::with_capacity(7 + hb.len());
        r.extend_from_slice(&[0x05, 0x01, 0x00, 0x03, hb.len() as u8]);
        r.extend_from_slice(hb);
        r.extend_from_slice(&target_port.to_be_bytes());
        r
    };
    s.write_all(&req).await?;
    req.clear();

    let mut hdr = [0u8; 4];
    s.read_exact(&mut hdr).await?;
    if hdr[0] != 0x05 || hdr[1] != 0x00 {
        return Err(io::Error::new(io::ErrorKind::ConnectionRefused, format!("SOCKS5 connect rep=0x{:02x}", hdr[1])));
    }
    match hdr[3] {
        0x01 => {
            let mut b = [0u8; 6];
            s.read_exact(&mut b).await?;
        }
        0x03 => {
            let mut lb = [0u8; 1];
            s.read_exact(&mut lb).await?;
            let mut b = vec![0u8; lb[0] as usize + 2];
            s.read_exact(&mut b).await?;
        }
        0x04 => {
            let mut b = [0u8; 18];
            s.read_exact(&mut b).await?;
        }
        other => {
            return Err(io::Error::new(io::ErrorKind::InvalidData, format!("SOCKS5 bad atyp {}", other)));
        }
    }
    Ok(())
}

async fn http_connect_handshake(
    s: &mut TcpStream,
    proxy: &ProxyConfig,
    target_host: &str,
    target_port: u16,
) -> io::Result<()> {
    let mut req = format!(
        "CONNECT {}:{} HTTP/1.1\r\nHost: {}:{}\r\nProxy-Connection: Keep-Alive\r\n",
        target_host, target_port, target_host, target_port
    );
    if !proxy.username.is_empty() {
        let cred = format!("{}:{}", proxy.username, proxy.password);
        req.push_str("Proxy-Authorization: Basic ");
        req.push_str(&base64_encode(cred.as_bytes()));
        req.push_str("\r\n");
    }
    req.push_str("\r\n");
    s.write_all(req.as_bytes()).await?;

    let mut buf = Vec::with_capacity(256);
    let mut byte = [0u8; 1];
    while buf.len() < 4096 {
        s.read_exact(&mut byte).await?;
        buf.push(byte[0]);
        if buf.len() >= 4 && &buf[buf.len() - 4..] == b"\r\n\r\n" {
            break;
        }
    }
    let head = String::from_utf8_lossy(&buf);
    let first = head.lines().next().unwrap_or("");
    if !first.contains(" 200") {
        return Err(io::Error::new(io::ErrorKind::ConnectionRefused, format!("HTTP CONNECT failed: {}", first)));
    }
    Ok(())
}

fn base64_encode(input: &[u8]) -> String {
    const T: &[u8] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut out = String::with_capacity((input.len() + 2) / 3 * 4);
    for chunk in input.chunks(3) {
        let b0 = chunk[0] as u32;
        let b1 = if chunk.len() > 1 { chunk[1] as u32 } else { 0 };
        let b2 = if chunk.len() > 2 { chunk[2] as u32 } else { 0 };
        let n = (b0 << 16) | (b1 << 8) | b2;
        out.push(T[((n >> 18) & 0x3F) as usize] as char);
        out.push(T[((n >> 12) & 0x3F) as usize] as char);
        out.push(if chunk.len() > 1 { T[((n >> 6) & 0x3F) as usize] as char } else { '=' });
        out.push(if chunk.len() > 2 { T[(n & 0x3F) as usize] as char } else { '=' });
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn sticky_rotation_replaces_only_session_token() {
        let p = ProxyConfig::parse("socks5://user1-country-VN-time-60-session-xk1fadbn:pw123@proxy.example.com:9696").unwrap();
        assert_eq!(p.kind, ProxyKind::Socks5);
        assert!(p.is_sticky_template());
        let r = p.with_session_id("abcd9876");
        assert_eq!(r.username, "user1-country-VN-time-60-session-abcd9876");
        assert_eq!(r.password, "pw123");
        assert_eq!(r.masked_label(), "proxy.example.com:9696 [s:abcd]");

        let city = ProxyConfig::parse(
            "http://demo123456-country-VN-state-Hai_Phong-city-Haiphong-time-10-session-abcd1234:demopass@proxy.example.com:9696",
        )
        .unwrap();
        let wide = city.strip_sticky_city_filter().with_session_id("zzzz1111");
        assert_eq!(wide.username, "demo123456-country-VN-time-10-session-zzzz1111");
        assert_eq!(wide.password, "demopass");
    }

    #[tokio::test]
    async fn resolve_cached_handles_ip_literal_and_caches_localhost() {
        let ip = resolve_cached("127.0.0.1", 14445).await.unwrap();
        assert_eq!(ip.port(), 14445);
        assert!(ip.is_ipv4());

        let lh = resolve_cached("localhost", 20278).await.unwrap();
        assert_eq!(lh.port(), 20278);
        assert!(cached_dns_entry_count() >= 1);
    }
}
