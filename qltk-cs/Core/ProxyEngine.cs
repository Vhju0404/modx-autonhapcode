using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ModX.AutoNhapCode.Models;

namespace ModX.AutoNhapCode.Core
{
    /// <summary>
    /// Engine Proxy + Fresh UDP:53 DNS (1.1.1.1 / 8.8.8.8, cache &lt;=15s) + Sticky Session (-session-xxxx)
    /// đồng bộ 1-1 với Rust `fresh_dns.rs` và C# Client `FreshDnsResolver.cs`.
    /// </summary>
    public static class ProxyEngine
    {
        private const int MinTtlSec = 5;
        private const int MaxTtlSec = 15;
        private const string SessionAlphabet = "abcdefghijklmnopqrstuvwxyz0123456789";

        private static readonly IPEndPoint[] PublicDns =
        {
            new IPEndPoint(IPAddress.Parse("1.1.1.1"), 53),
            new IPEndPoint(IPAddress.Parse("8.8.8.8"), 53)
        };

        private static readonly Regex ReDashSession = new Regex(@"(-session-)([a-z0-9]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ReUnderscoreSession = new Regex(@"(_session_)([a-z0-9]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RePlaceholderSess = new Regex(@"\{session\}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private sealed class DnsEntry { public IPAddress[] Addrs; public long ExpiresTicks; }
        private static readonly ConcurrentDictionary<string, DnsEntry> DnsCache = new ConcurrentDictionary<string, DnsEntry>(StringComparer.OrdinalIgnoreCase);
        private static int _rr;
        private static int _txId = 0x514C;

        public static bool IsPublicFqdn(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            string h = host.Trim().TrimEnd('.');
            if (h.Length == 0 || h.Length > 253 || IPAddress.TryParse(h, out _)) return false;
            if (!h.Contains('.')) return false;
            string low = h.ToLowerInvariant();
            return low != "localhost" && !low.EndsWith(".localhost", StringComparison.Ordinal) && !low.EndsWith(".local", StringComparison.Ordinal);
        }

        public static void InvalidateDns(string host)
        {
            string key = (host ?? "").Trim().TrimEnd('.').ToLowerInvariant();
            if (key.Length > 0) DnsCache.TryRemove(key, out _);
        }

        public static byte[] BuildDnsAQuery(string host, ushort txId)
        {
            string trimmed = (host ?? "").Trim().TrimEnd('.');
            if (trimmed.Length == 0 || trimmed.Length > 253) return null;
            var pkt = new List<byte>(trimmed.Length + 24)
            {
                (byte)(txId >> 8), (byte)(txId & 0xFF),
                0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
            };
            foreach (var lb in trimmed.Split('.'))
            {
                byte[] b = Encoding.ASCII.GetBytes(lb);
                if (b.Length == 0 || b.Length > 63 || b.Length != lb.Length) return null;
                foreach (byte c in b) if (c >= 0x80) return null;
                pkt.Add((byte)b.Length);
                pkt.AddRange(b);
            }
            pkt.AddRange(new byte[] { 0x00, 0x00, 0x01, 0x00, 0x01 });
            return pkt.ToArray();
        }

        private static int SkipDnsName(byte[] buf, int len, int pos)
        {
            for (int steps = 0; pos < len && steps < 64; steps++)
            {
                byte b = buf[pos];
                if (b == 0) return pos + 1;
                if ((b & 0xC0) == 0xC0) return (pos + 2 <= len) ? pos + 2 : -1;
                if ((b & 0xC0) != 0) return -1;
                pos += 1 + b;
            }
            return -1;
        }

        public static List<IPAddress> ParseDnsAResponse(byte[] buf, int len, ushort expectedTxId, out uint minTtl)
        {
            minTtl = MaxTtlSec;
            var res = new List<IPAddress>();
            if (buf == null || len < 12 || len > buf.Length) return res;
            ushort tx = (ushort)((buf[0] << 8) | buf[1]);
            ushort fl = (ushort)((buf[2] << 8) | buf[3]);
            if (tx != expectedTxId || (fl & 0x8000) == 0 || (fl & 0x000F) != 0) return res;
            int qd = (buf[4] << 8) | buf[5], an = (buf[6] << 8) | buf[7];
            if (qd > 16 || an <= 0 || an > 64) return res;
            int pos = 12;
            for (int i = 0; i < qd; i++)
            {
                int nx = SkipDnsName(buf, len, pos);
                if (nx < 0 || nx + 4 > len) return res;
                pos = nx + 4;
            }
            uint bestTtl = uint.MaxValue;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < an; i++)
            {
                int nx = SkipDnsName(buf, len, pos);
                if (nx < 0 || nx + 10 > len) break;
                ushort rtype = (ushort)((buf[nx] << 8) | buf[nx + 1]);
                ushort rclass = (ushort)((buf[nx + 2] << 8) | buf[nx + 3]);
                uint ttl = ((uint)buf[nx + 4] << 24) | ((uint)buf[nx + 5] << 16) | ((uint)buf[nx + 6] << 8) | buf[nx + 7];
                int rdlen = (buf[nx + 8] << 8) | buf[nx + 9];
                int start = nx + 10;
                if (start + rdlen > len) break;
                if (rtype == 1 && rclass == 1 && rdlen == 4)
                {
                    byte[] ipb = { buf[start], buf[start + 1], buf[start + 2], buf[start + 3] };
                    if (ipb[0] != 0 || ipb[1] != 0 || ipb[2] != 0 || ipb[3] != 0)
                    {
                        var ip = new IPAddress(ipb);
                        if (seen.Add(ip.ToString())) { res.Add(ip); if (ttl < bestTtl) bestTtl = ttl; }
                    }
                }
                pos = start + rdlen;
            }
            if (res.Count > 0 && bestTtl != uint.MaxValue) minTtl = bestTtl;
            return res;
        }

        public static string ResolveTargetForProxy(string targetHost)
        {
            if (!IsPublicFqdn(targetHost)) return targetHost;
            string key = targetHost.Trim().TrimEnd('.').ToLowerInvariant();
            long now = DateTime.UtcNow.Ticks;
            if (DnsCache.TryGetValue(key, out var ent) && ent.Addrs.Length > 0 && now < ent.ExpiresTicks)
                return ent.Addrs[(Interlocked.Increment(ref _rr) & 0x7FFFFFFF) % ent.Addrs.Length].ToString();

            ushort tx = (ushort)(Interlocked.Increment(ref _txId) & 0xFFFF);
            if (tx == 0) tx = 1;
            byte[] q = BuildDnsAQuery(key, tx);
            if (q == null) return targetHost;
            try
            {
                using var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                sock.SendTimeout = 800;
                sock.ReceiveTimeout = 1200;
                sock.Bind(new IPEndPoint(IPAddress.Any, 0));
                byte[] buf = new byte[512];
                foreach (var ep in PublicDns)
                {
                    try
                    {
                        sock.SendTo(q, ep);
                        for (int tries = 0; tries < 4; tries++)
                        {
                            EndPoint rem = new IPEndPoint(IPAddress.Any, 0);
                            int n = sock.ReceiveFrom(buf, ref rem);
                            if (rem is not IPEndPoint rip || !rip.Address.Equals(ep.Address) || rip.Port != 53) continue;
                            var ips = ParseDnsAResponse(buf, n, tx, out uint ttl);
                            if (ips.Count > 0)
                            {
                                int clamped = (int)Math.Clamp(ttl, (uint)MinTtlSec, (uint)MaxTtlSec);
                                if (DnsCache.Count > 128) DnsCache.Clear();
                                DnsCache[key] = new DnsEntry { Addrs = ips.ToArray(), ExpiresTicks = DateTime.UtcNow.Ticks + clamped * TimeSpan.TicksPerSecond };
                                return ips[(Interlocked.Increment(ref _rr) & 0x7FFFFFFF) % ips.Count].ToString();
                            }
                            break;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return targetHost;
        }

        public static bool IsStickyTemplate(string username)
        {
            string u = (username ?? "").Trim();
            return u.Length > 0 && (ReDashSession.IsMatch(u) || ReUnderscoreSession.IsMatch(u) || RePlaceholderSess.IsMatch(u));
        }

        public static string NewSessionId()
        {
            byte[] raw = RandomNumberGenerator.GetBytes(8);
            var sb = new StringBuilder(8);
            foreach (byte b in raw) sb.Append(SessionAlphabet[b % SessionAlphabet.Length]);
            return sb.ToString();
        }

        public static ProxyItem WithStickySession(ProxyItem item, string sessionId)
        {
            string sid = (sessionId ?? "").Trim().ToLowerInvariant();
            if (item == null || sid.Length == 0 || !IsStickyTemplate(item.Username)) return item;
            var cp = new ProxyItem
            {
                ID = item.ID, Raw = item.Raw, Type = item.Type, Host = item.Host, Port = item.Port,
                Username = item.Username, Password = item.Password, Status = item.Status, PingMs = item.PingMs, LastCheckAt = item.LastCheckAt
            };
            if (ReDashSession.IsMatch(cp.Username)) cp.Username = ReDashSession.Replace(cp.Username, "${1}" + sid);
            else if (ReUnderscoreSession.IsMatch(cp.Username)) cp.Username = ReUnderscoreSession.Replace(cp.Username, "${1}" + sid);
            else if (RePlaceholderSess.IsMatch(cp.Username)) cp.Username = RePlaceholderSess.Replace(cp.Username, sid);
            cp.Raw = FormatForClient(cp);
            return cp;
        }

        public static string StickyLabel(ProxyItem item)
        {
            if (item == null) return "";
            var m = ReDashSession.Match(item.Username ?? "");
            if (!m.Success) m = ReUnderscoreSession.Match(item.Username ?? "");
            if (!m.Success) return $"{item.Host}:{item.Port}";
            string s = m.Groups[2].Value;
            if (s.Length > 4) s = s.Substring(0, 4);
            return $"{item.Host}:{item.Port} [s:{s}]";
        }

        public static string FormatForClient(ProxyItem p)
        {
            if (p == null || string.IsNullOrEmpty(p.Host) || p.Port <= 0) return "home";
            return string.IsNullOrEmpty(p.Username) ? $"{p.Host}:{p.Port}" : $"{p.Host}:{p.Port}:{p.Username}:{p.Password}";
        }

        public static string FormatProxyUri(string raw, string proxyType)
        {
            string s = (raw ?? "").Trim();
            if (s.Length == 0 || s.Equals("home", StringComparison.OrdinalIgnoreCase) || s.Equals("direct", StringComparison.OrdinalIgnoreCase))
                return "";
            string low = s.ToLowerInvariant();
            if (low.StartsWith("http://") || low.StartsWith("https://") || low.StartsWith("socks5://")) return s;
            string scheme = string.Equals((proxyType ?? "").Trim(), "socks5", StringComparison.OrdinalIgnoreCase) ? "socks5" : "http";
            string[] parts = s.Split(':');
            if (parts.Length == 2) return $"{scheme}://{parts[0]}:{parts[1]}";
            if (parts.Length >= 4)
            {
                string u = Uri.EscapeDataString(parts[2]);
                string pw = Uri.EscapeDataString(string.Join(":", parts, 3, parts.Length - 3));
                return $"{scheme}://{u}:{pw}@{parts[0]}:{parts[1]}";
            }
            return $"{scheme}://{s}";
        }

        public static bool TryParseLine(string raw, string defaultType, out ProxyItem item, out bool explicitType, out string error)
        {
            item = null; explicitType = false; error = "";
            string line = new string((raw ?? "").Where(c => c != '\u200b' && c != '\ufeff' && c != '\r' && c != '"' && c != '\'').ToArray()).Trim();
            if (line.Length == 0 || line.StartsWith("#")) { error = "dòng trống"; return false; }

            string pType = string.Equals((defaultType ?? "").Trim(), "socks5", StringComparison.OrdinalIgnoreCase) ? "socks5" : "http";
            string work = line.TrimEnd('/');
            string low = work.ToLowerInvariant();
            if (low.StartsWith("socks5h://")) { pType = "socks5"; explicitType = true; work = work.Substring(10); }
            else if (low.StartsWith("socks5://")) { pType = "socks5"; explicitType = true; work = work.Substring(9); }
            else if (low.StartsWith("socks://")) { pType = "socks5"; explicitType = true; work = work.Substring(8); }
            else if (low.StartsWith("https://")) { pType = "http"; explicitType = true; work = work.Substring(8); }
            else if (low.StartsWith("http://")) { pType = "http"; explicitType = true; work = work.Substring(7); }
            else if (low.StartsWith("socks5 ") || low.StartsWith("socks5|") || low.StartsWith("socks5\t")) { pType = "socks5"; explicitType = true; work = work.Substring(7).Trim(); }
            else if (low.StartsWith("http ") || low.StartsWith("http|") || low.StartsWith("http\t")) { pType = "http"; explicitType = true; work = work.Substring(5).Trim(); }

            string host = "", user = "", pass = "";
            int port = 0;

            if (work.Contains('@'))
            {
                int at = work.LastIndexOf('@');
                string left = work.Substring(0, at).Trim();
                string right = work.Substring(at + 1).Trim();
                if (TrySplitHostPort(right, out host, out port)) (user, pass) = SplitCred(left);
                else if (TrySplitHostPort(left, out host, out port)) (user, pass) = SplitCred(right);
                else { error = "sai định dạng host:port"; return false; }
            }
            else
            {
                var fields = work.Split(new[] { ':', '|', ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                if (fields.Count >= 3)
                {
                    string f0 = fields[0].ToLowerInvariant();
                    if (f0 == "socks5" || f0 == "socks") { pType = "socks5"; explicitType = true; fields.RemoveAt(0); }
                    else if (f0 == "http" || f0 == "https") { pType = "http"; explicitType = true; fields.RemoveAt(0); }
                }
                if (fields.Count < 2) { error = "sai định dạng proxy"; return false; }
                if (TryValidPort(fields[1], out port) && LooksLikeHost(fields[0]))
                {
                    host = fields[0].Trim();
                    if (fields.Count >= 3) user = fields[2].Trim();
                    if (fields.Count >= 4) pass = string.Join(":", fields.Skip(3)).Trim();
                }
                else if (fields.Count >= 4 && TryValidPort(fields[fields.Count - 1], out port) && LooksLikeHost(fields[fields.Count - 2]))
                {
                    host = fields[fields.Count - 2].Trim();
                    user = fields[0].Trim();
                    pass = string.Join(":", fields.Skip(1).Take(fields.Count - 3)).Trim();
                }
                else { error = "port hoặc host không hợp lệ"; return false; }
            }

            if (!LooksLikeHost(host)) { error = "host/IP proxy không hợp lệ"; return false; }
            item = new ProxyItem { Raw = line, Type = pType, Host = host, Port = port, Username = user, Password = pass, Status = "unknown" };
            return true;
        }

        private static bool TryValidPort(string s, out int port) => int.TryParse((s ?? "").Trim(), out port) && port > 0 && port <= 65535;
        private static bool LooksLikeHost(string h)
        {
            h = (h ?? "").Trim();
            if (h.Length == 0 || h.IndexOfAny(new[] { ' ', '\t', '/', '\\' }) >= 0) return false;
            return IPAddress.TryParse(h, out _) || h.Contains('.') || h.Equals("localhost", StringComparison.OrdinalIgnoreCase);
        }
        private static bool TrySplitHostPort(string s, out string host, out int port)
        {
            host = ""; port = 0;
            var p = s.Split(new[] { ':', '|', ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length != 2 || !TryValidPort(p[1], out port) || !LooksLikeHost(p[0])) return false;
            host = p[0].Trim();
            return true;
        }
        private static (string u, string p) SplitCred(string s)
        {
            int idx = s.IndexOfAny(new[] { ':', '|', ',', ';' });
            return idx >= 0 ? (s.Substring(0, idx).Trim(), s.Substring(idx + 1).Trim()) : (s.Trim(), "");
        }

        public static async Task<(bool ok, long pingMs)> CheckOneAsync(ProxyItem p, string targetHost, int targetPort, int timeoutMs, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Math.Max(2000, timeoutMs));
            try
            {
                using var tcp = new TcpClient();
                tcp.NoDelay = true;
                await tcp.ConnectAsync(p.Host, p.Port, cts.Token);
                using var ns = tcp.GetStream();
                string dialTarget = ResolveTargetForProxy(targetHost);
                bool ok = string.Equals(p.Type, "socks5", StringComparison.OrdinalIgnoreCase)
                    ? await HandshakeSocks5Async(ns, p, dialTarget, targetPort, cts.Token)
                    : await HandshakeHttpAsync(ns, p, dialTarget, targetPort, cts.Token);
                if (!ok) { InvalidateDns(targetHost); return (false, 0); }
                return (true, sw.ElapsedMilliseconds);
            }
            catch
            {
                InvalidateDns(targetHost);
                return (false, 0);
            }
        }

        private static async Task<bool> HandshakeHttpAsync(NetworkStream ns, ProxyItem p, string targetHost, int targetPort, CancellationToken ct)
        {
            var sb = new StringBuilder();
            sb.Append($"CONNECT {targetHost}:{targetPort} HTTP/1.1\r\nHost: {targetHost}:{targetPort}\r\n");
            if (!string.IsNullOrEmpty(p.Username))
            {
                string auth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{p.Username}:{p.Password}"));
                sb.Append($"Proxy-Authorization: Basic {auth}\r\n");
            }
            sb.Append("Proxy-Connection: Keep-Alive\r\n\r\n");
            byte[] req = Encoding.ASCII.GetBytes(sb.ToString());
            await ns.WriteAsync(req, ct);
            byte[] one = new byte[1];
            var hdr = new List<byte>(256);
            while (hdr.Count < 4096)
            {
                int r = await ns.ReadAsync(one, ct);
                if (r <= 0) return false;
                hdr.Add(one[0]);
                int n = hdr.Count;
                if (n >= 4 && hdr[n - 4] == '\r' && hdr[n - 3] == '\n' && hdr[n - 2] == '\r' && hdr[n - 1] == '\n') break;
            }
            string first = Encoding.ASCII.GetString(hdr.ToArray()).Split('\n')[0];
            return first.Contains(" 200");
        }

        private static async Task<bool> HandshakeSocks5Async(NetworkStream ns, ProxyItem p, string targetHost, int targetPort, CancellationToken ct)
        {
            bool hasAuth = !string.IsNullOrEmpty(p.Username);
            byte[] greet = hasAuth ? new byte[] { 0x05, 0x02, 0x00, 0x02 } : new byte[] { 0x05, 0x01, 0x00 };
            await ns.WriteAsync(greet, ct);
            byte[] resp = await ReadExactAsync(ns, 2, ct);
            if (resp == null || resp[0] != 0x05) return false;
            if (resp[1] == 0x02)
            {
                byte[] u = Encoding.UTF8.GetBytes(p.Username ?? ""), pw = Encoding.UTF8.GetBytes(p.Password ?? "");
                if (u.Length > 255 || pw.Length > 255) return false;
                byte[] auth = new byte[3 + u.Length + pw.Length];
                auth[0] = 0x01; auth[1] = (byte)u.Length; Buffer.BlockCopy(u, 0, auth, 2, u.Length);
                auth[2 + u.Length] = (byte)pw.Length; Buffer.BlockCopy(pw, 0, auth, 3 + u.Length, pw.Length);
                await ns.WriteAsync(auth, ct);
                byte[] ar = await ReadExactAsync(ns, 2, ct);
                if (ar == null || ar[1] != 0x00) return false;
            }
            else if (resp[1] != 0x00) return false;

            byte[] req;
            if (IPAddress.TryParse(targetHost, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] ipb = ip.GetAddressBytes();
                req = new byte[] { 0x05, 0x01, 0x00, 0x01, ipb[0], ipb[1], ipb[2], ipb[3], (byte)(targetPort >> 8), (byte)(targetPort & 0xFF) };
            }
            else
            {
                byte[] hb = Encoding.ASCII.GetBytes(targetHost);
                if (hb.Length > 255) return false;
                req = new byte[7 + hb.Length];
                req[0] = 0x05; req[1] = 0x01; req[2] = 0x00; req[3] = 0x03; req[4] = (byte)hb.Length;
                Buffer.BlockCopy(hb, 0, req, 5, hb.Length);
                req[5 + hb.Length] = (byte)(targetPort >> 8);
                req[6 + hb.Length] = (byte)(targetPort & 0xFF);
            }
            await ns.WriteAsync(req, ct);
            byte[] head = await ReadExactAsync(ns, 4, ct);
            if (head == null || head[0] != 0x05 || head[1] != 0x00) return false;
            int rest = head[3] == 0x01 ? 6 : head[3] == 0x04 ? 18 : ((await ReadExactAsync(ns, 1, ct))?[0] ?? 0) + 2;
            return await ReadExactAsync(ns, rest, ct) != null;
        }

        private static async Task<byte[]> ReadExactAsync(NetworkStream ns, int count, CancellationToken ct)
        {
            byte[] buf = new byte[count];
            int off = 0;
            while (off < count)
            {
                int n = await ns.ReadAsync(buf.AsMemory(off, count - off), ct);
                if (n <= 0) return null;
                off += n;
            }
            return buf;
        }

        public static async Task<List<ProxyItem>> CheckBatchAsync(List<ProxyItem> list, string targetHost, int targetPort, int concurrency, CancellationToken ct)
        {
            var outList = list.Select(p => new ProxyItem
            {
                ID = p.ID, Raw = p.Raw, Type = p.Type, Host = p.Host, Port = p.Port,
                Username = p.Username, Password = p.Password, Status = p.Status, PingMs = p.PingMs, LastCheckAt = p.LastCheckAt
            }).ToList();
            using var sem = new SemaphoreSlim(Math.Max(1, concurrency));
            var tasks = outList.Select(async cur =>
            {
                await sem.WaitAsync(ct);
                try
                {
                    var (ok, ping) = await CheckOneAsync(cur, targetHost, targetPort, 8000, ct);
                    if (!ok && IsStickyTemplate(cur.Username))
                        (ok, ping) = await CheckOneAsync(WithStickySession(cur, NewSessionId()), targetHost, targetPort, 8000, ct);
                    if (!ok && TryParseLine(cur.Raw, cur.Type, out _, out bool exp, out _) && !exp)
                    {
                        string altType = string.Equals(cur.Type, "socks5", StringComparison.OrdinalIgnoreCase) ? "http" : "socks5";
                        var alt = new ProxyItem { Host = cur.Host, Port = cur.Port, Username = cur.Username, Password = cur.Password, Type = altType };
                        var (ok2, ping2) = await CheckOneAsync(alt, targetHost, targetPort, 8000, ct);
                        if (!ok2 && IsStickyTemplate(alt.Username))
                            (ok2, ping2) = await CheckOneAsync(WithStickySession(alt, NewSessionId()), targetHost, targetPort, 8000, ct);
                        if (ok2) { cur.Type = altType; ok = true; ping = ping2; }
                    }
                    cur.LastCheckAt = AppConstants.NowMs();
                    cur.Status = ok ? "live" : "die";
                    cur.PingMs = ok ? ping : 0;
                }
                finally { sem.Release(); }
            });
            await Task.WhenAll(tasks);
            return outList;
        }
    }
}
