using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ModX.AutoNhapCode.Models;

namespace ModX.AutoNhapCode.Core
{
    public sealed class CaptchaSolveResult
    {
        public string Answer { get; set; } = "";
        public string SampleID { get; set; } = "";
        public long LatencyMs { get; set; }
        public string Error { get; set; } = "";
    }

    public sealed class CaptchaCheckResult
    {
        public bool Alive { get; set; }
        public string Status { get; set; } = "error";
        public string Message { get; set; } = "";
        public string Detail { get; set; } = "";
        public long LatencyMs { get; set; }
    }

    public static class CaptchaService
    {
        public const string DefaultApiUrl = "https://antibug.online/api/solve-text";
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(16) };
        private static readonly Regex ReNonAlnum = new Regex(@"[^0-9A-Za-z]", RegexOptions.Compiled);
        private static readonly Regex ReSha256 = new Regex(@"^[0-9a-fA-F]{64}$", RegexOptions.Compiled);

        static CaptchaService()
        {
            Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ModX-HTeam-Auto/2.0");
        }

        public static string EffectiveUrl(string raw) => string.IsNullOrWhiteSpace(raw) ? DefaultApiUrl : raw.Trim();
        public static bool IsValidSampleId(string id) => !string.IsNullOrWhiteSpace(id) && ReSha256.IsMatch(id.Trim());

        public static string Sha256Base64Bytes(string rawB64)
        {
            string s = (rawB64 ?? "").Trim();
            if (s.Length == 0) return "";
            if (s.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                int idx = s.IndexOf(',');
                if (idx >= 0) s = s.Substring(idx + 1);
            }
            s = s.Replace("\r", "").Replace("\n", "").Replace(" ", "");
            try
            {
                byte[] decoded = Convert.FromBase64String(s);
                return Convert.ToHexString(SHA256.HashData(decoded)).ToLowerInvariant();
            }
            catch { return ""; }
        }

        public static (string ans, string err) ParseAnswer(string raw)
        {
            string t = (raw ?? "").Trim();
            if (t.Length == 0) return ("", "phản hồi rỗng");
            string low = t.ToLowerInvariant();
            if (low.StartsWith("false|")) return ("", t.Substring(6).Trim());
            if (t.StartsWith("ERROR_", StringComparison.Ordinal)) return ("", t);
            string extracted = "";
            if (low.StartsWith("true|")) extracted = t.Substring(5).Trim();
            else if (low.StartsWith("ok|")) extracted = t.Substring(3).Trim();
            else if (t.StartsWith("{"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(t);
                    var r = doc.RootElement;
                    if ((r.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.False)
                        || (r.TryGetProperty("success", out var suEl) && suEl.ValueKind == JsonValueKind.False))
                        return ("", FirstErrText(r) ?? "máy chủ báo giải thất bại");
                    foreach (var k in new[] { "captcha", "text", "data", "result" })
                    {
                        if (r.TryGetProperty(k, out var el) && el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                        { extracted = el.GetString().Trim(); break; }
                    }
                    if (extracted.Length == 0) { string em = FirstErrText(r); if (!string.IsNullOrEmpty(em)) return ("", em); }
                }
                catch { extracted = t; }
            }
            else extracted = t;

            string clean = ReNonAlnum.Replace(extracted, "");
            if (clean.Length < 3 || clean.Length > 10)
                return ("", $"mã trả về không hợp lệ ({(t.Length > 60 ? t.Substring(0, 60) + "..." : t)})");
            return (clean, "");
        }

        private static string FirstErrText(JsonElement r)
        {
            foreach (var k in new[] { "error", "message", "errorDescription", "errorCode" })
                if (r.TryGetProperty(k, out var el) && el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                    return el.GetString().Trim();
            return null;
        }

        public static async Task<CaptchaSolveResult> SolveBase64Async(string rawUrl, string apiKey, string pngB64, CancellationToken ct)
        {
            string target = EffectiveUrl(rawUrl);
            if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
                return new CaptchaSolveResult { Error = "URL API Captcha không hợp lệ" };
            string img = (pngB64 ?? "").Trim();
            if (img.Length == 0) return new CaptchaSolveResult { Error = "thiếu dữ liệu ảnh captcha" };
            string key = (apiKey ?? "").Trim();

            var pairs = new List<KeyValuePair<string, string>>
            {
                new("captcha", img), new("image", img)
            };
            if (key.Length > 0) pairs.Add(new("key", key));

            using var req = new HttpRequestMessage(HttpMethod.Post, target) { Content = new FormUrlEncodedContent(pairs) };
            if (key.Length > 0) req.Headers.TryAddWithoutValidation("X-API-Key", key);

            var sw = Stopwatch.StartNew();
            try
            {
                using var resp = await Http.SendAsync(req, ct);
                string body = (await resp.Content.ReadAsStringAsync(ct)).Trim();
                long ms = sw.ElapsedMilliseconds;
                var (ans, errReason) = ParseAnswer(body);
                if ((int)resp.StatusCode >= 400)
                    return new CaptchaSolveResult { LatencyMs = ms, Error = $"HTTP {(int)resp.StatusCode}: {(string.IsNullOrEmpty(errReason) ? body : errReason)}" };
                if (string.IsNullOrEmpty(ans))
                    return new CaptchaSolveResult { LatencyMs = ms, Error = string.IsNullOrEmpty(errReason) ? "không nhận được mã captcha" : errReason };

                string sid = "";
                if (resp.Headers.TryGetValues("X-Sample-Id", out var vals)) sid = (vals.FirstOrDefault() ?? "").Trim().ToLowerInvariant();
                if (!IsValidSampleId(sid) && body.StartsWith("{"))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(body);
                        if (doc.RootElement.TryGetProperty("sample_id", out var se) && se.ValueKind == JsonValueKind.String)
                            sid = (se.GetString() ?? "").Trim().ToLowerInvariant();
                    }
                    catch { }
                }
                if (!IsValidSampleId(sid)) sid = "";
                return new CaptchaSolveResult { Answer = ans, SampleID = sid, LatencyMs = ms };
            }
            catch (Exception ex)
            {
                return new CaptchaSolveResult { LatencyMs = sw.ElapsedMilliseconds, Error = "Lỗi mạng Captcha: " + ex.Message };
            }
        }

        public static async Task SendFeedbackAsync(string rawSolveUrl, string apiKey, string sampleId, bool ok, string predicted, string imgB64)
        {
            string sid = (sampleId ?? "").Trim().ToLowerInvariant();
            string key = (apiKey ?? "").Trim();
            if (!IsValidSampleId(sid) || key.Length == 0) return;
            if (!Uri.TryCreate(EffectiveUrl(rawSolveUrl), UriKind.Absolute, out var u)) return;
            string fbUrl = $"{u.Scheme}://{u.Authority}/api/feedback";
            var map = new Dictionary<string, object> { ["sample_id"] = sid, ["ok"] = ok };
            if (!ok)
            {
                if (!string.IsNullOrWhiteSpace(predicted)) map["predicted"] = predicted.Trim();
                if (!string.IsNullOrWhiteSpace(imgB64) && imgB64.Length <= 88000) map["image_base64"] = imgB64.Trim();
            }
            try
            {
                using var cts = new CancellationTokenSource(6000);
                using var req = new HttpRequestMessage(HttpMethod.Post, fbUrl)
                {
                    Content = new StringContent(JsonSerializer.Serialize(map), Encoding.UTF8, "application/json")
                };
                req.Headers.TryAddWithoutValidation("X-API-Key", key);
                using var resp = await Http.SendAsync(req, cts.Token);
            }
            catch { }
        }

        public static async Task<CaptchaCheckResult> CheckKeyAsync(string rawUrl, string apiKey, CancellationToken ct)
        {
            string target = EffectiveUrl(rawUrl);
            if (!Uri.TryCreate(target, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https"))
                return new CaptchaCheckResult { Status = "error", Message = "Link API phải bắt đầu bằng http:// hoặc https://" };
            string origin = $"{u.Scheme}://{u.Authority}";
            string key = (apiKey ?? "").Trim();
            var sw = Stopwatch.StartNew();
            try
            {
                if (key.Length == 0)
                {
                    using var resp = await Http.GetAsync(origin + "/api/health", ct);
                    string body = await resp.Content.ReadAsStringAsync(ct);
                    if (resp.IsSuccessStatusCode && body.Contains("require_key"))
                    {
                        using var doc = JsonDocument.Parse(body);
                        bool reqKey = doc.RootElement.TryGetProperty("require_key", out var rk) && rk.ValueKind == JsonValueKind.True;
                        bool ready = doc.RootElement.TryGetProperty("ready", out var rd) && rd.ValueKind == JsonValueKind.True;
                        if (!reqKey && ready)
                            return new CaptchaCheckResult { Alive = true, Status = "alive", Message = $"Server sống · Không yêu cầu Key ({sw.ElapsedMilliseconds}ms)", LatencyMs = sw.ElapsedMilliseconds };
                        return new CaptchaCheckResult { Status = "dead", Message = "Chưa nhập API Key (server đang bắt buộc key)", LatencyMs = sw.ElapsedMilliseconds };
                    }
                    return new CaptchaCheckResult { Status = "error", Message = "Chưa nhập API Key để kiểm tra" };
                }

                // Tầng 1: /api/key-info (antibug.online)
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{origin}/api/key-info?key={Uri.EscapeDataString(key)}");
                req.Headers.TryAddWithoutValidation("X-API-Key", key);
                using var r1 = await Http.SendAsync(req, ct);
                string b1 = await r1.Content.ReadAsStringAsync(ct);
                if (b1.TrimStart().StartsWith("{"))
                {
                    using var doc = JsonDocument.Parse(b1);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("ok", out var okEl))
                    {
                        if (okEl.ValueKind != JsonValueKind.True)
                            return new CaptchaCheckResult { Status = "dead", Message = "Key ngủm: " + (FirstErrText(root) ?? $"HTTP {(int)r1.StatusCode}"), LatencyMs = sw.ElapsedMilliseconds };
                        bool enabled = !root.TryGetProperty("enabled", out var en) || en.ValueKind != JsonValueKind.False;
                        bool expired = root.TryGetProperty("expired", out var ex) && ex.ValueKind == JsonValueKind.True;
                        int daily = root.TryGetProperty("daily_limit", out var dl) && dl.TryGetInt32(out int d) ? d : 0;
                        int used = root.TryGetProperty("today_used", out var tu) && tu.TryGetInt32(out int us) ? us : 0;
                        string detail = daily > 0 ? $"Hôm nay {used}/{daily}" : $"Hôm nay {used}/∞";
                        if (!enabled) return new CaptchaCheckResult { Status = "dead", Message = "Key đã bị khóa", Detail = detail, LatencyMs = sw.ElapsedMilliseconds };
                        if (expired) return new CaptchaCheckResult { Status = "dead", Message = "Key đã hết hạn", Detail = detail, LatencyMs = sw.ElapsedMilliseconds };
                        if (daily > 0 && used >= daily) return new CaptchaCheckResult { Status = "dead", Message = "Key đã hết lượt hôm nay", Detail = detail, LatencyMs = sw.ElapsedMilliseconds };
                        return new CaptchaCheckResult { Alive = true, Status = "alive", Message = $"Key sống ({sw.ElapsedMilliseconds}ms)", Detail = detail, LatencyMs = sw.ElapsedMilliseconds };
                    }
                }
                return new CaptchaCheckResult { Alive = r1.IsSuccessStatusCode, Status = r1.IsSuccessStatusCode ? "alive" : "dead", Message = $"HTTP {(int)r1.StatusCode} ({sw.ElapsedMilliseconds}ms)", LatencyMs = sw.ElapsedMilliseconds };
            }
            catch (Exception ex)
            {
                return new CaptchaCheckResult { Status = "error", Message = "Lỗi kiểm tra Captcha: " + ex.Message, LatencyMs = sw.ElapsedMilliseconds };
            }
        }
    }

    public static class TelegramNotifier
    {
        private const string Header = "MOD X · H TEAM — Auto Nhập Code (GiftCode)";
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };

        public static async Task SendAsync(string token, string chatId, string server, string title, string detail)
        {
            token = (token ?? "").Trim();
            chatId = (chatId ?? "").Trim();
            if (token.Length == 0 || chatId.Length == 0) throw new InvalidOperationException("Chưa cấu hình Bot Token hoặc Chat ID");
            string html = $"<b>{WebUtility.HtmlEncode(Header)}</b>\n<b>{WebUtility.HtmlEncode(title)}</b> [{WebUtility.HtmlEncode(server)}]\n{WebUtility.HtmlEncode(detail)}";
            var payload = new Dictionary<string, object>
            {
                ["chat_id"] = chatId, ["text"] = html, ["parse_mode"] = "HTML", ["disable_web_page_preview"] = true
            };
            using var resp = await Http.PostAsync($"https://api.telegram.org/bot{token}/sendMessage",
                new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"));
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"Telegram trả về mã {(int)resp.StatusCode}");
        }
    }

    public sealed class UpdateInfo
    {
        public string LatestTag { get; set; } = "";
        public string DownloadUrl { get; set; } = "";
        public string Notes { get; set; } = "";
        public string SizeMB { get; set; } = "";
    }

    public static class UpdateChecker
    {
        public const string PortalBootstrapUrl = "https://antibug.online/api/bootstrap";
        public const string PortalDirectDlUrl = "https://antibug.online/dl/auto-nhap-code";
        public const string GithubLatestApiUrl = "https://api.github.com/repos/Vhju0404/modx-autonhapcode/releases/latest";
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(7) };

        static UpdateChecker()
        {
            Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) ModX-Updater/1.1");
        }

        public static bool TryParseSemver(string raw, out (int maj, int min, int pat) v)
        {
            v = (0, 0, 0);
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim().TrimStart('v', 'V');
            int cut = s.IndexOfAny(new[] { '-', '+', ' ' });
            if (cut >= 0) s = s.Substring(0, cut);
            string[] parts = s.Split('.');
            if (parts.Length == 0 || !int.TryParse(parts[0], out int maj)) return false;
            int min = parts.Length > 1 && int.TryParse(parts[1], out int m) ? m : 0;
            int pat = parts.Length > 2 && int.TryParse(parts[2], out int p) ? p : 0;
            v = (maj, min, pat);
            return true;
        }

        public static bool IsNewerVersion(string currentVer, string remoteTag)
        {
            if (!TryParseSemver(currentVer, out var c) || !TryParseSemver(remoteTag, out var r)) return false;
            return r.CompareTo(c) > 0;
        }

        public static UpdateInfo ParsePortalBootstrap(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("tools", out var tools) || tools.ValueKind != JsonValueKind.Array) return null;
                foreach (var t in tools.EnumerateArray())
                {
                    if (!t.TryGetProperty("id", out var idEl) || idEl.GetString() != "auto-nhap-code") continue;
                    string tag = t.TryGetProperty("latestVersion", out var lv) ? lv.GetString() : (t.TryGetProperty("fallbackVersion", out var fv) ? fv.GetString() : "");
                    if (string.IsNullOrWhiteSpace(tag)) return null;
                    string dl = PortalDirectDlUrl;
                    string sz = "";
                    if (t.TryGetProperty("latestAsset", out var la) && la.ValueKind == JsonValueKind.Object)
                    {
                        if (la.TryGetProperty("downloadUrl", out var du) && (du.GetString() ?? "").StartsWith("https://")) dl = du.GetString();
                        if (la.TryGetProperty("sizeMB", out var sm) && sm.TryGetDouble(out double d)) sz = $"{d:0.00} MB";
                    }
                    string notes = t.TryGetProperty("tagline", out var tl) ? (tl.GetString() ?? "") : "";
                    return new UpdateInfo { LatestTag = tag.Trim(), DownloadUrl = dl, Notes = notes.Trim(), SizeMB = sz };
                }
            }
            catch { }
            return null;
        }

        public static UpdateInfo ParseGithubRelease(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                string tag = r.TryGetProperty("tag_name", out var tn) ? (tn.GetString() ?? "").Trim() : "";
                if (tag.Length == 0) return null;
                string dl = PortalDirectDlUrl, sz = "";
                if (r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in assets.EnumerateArray())
                    {
                        string name = a.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                        string url = a.TryGetProperty("browser_download_url", out var u) ? (u.GetString() ?? "") : "";
                        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && url.StartsWith("https://"))
                        {
                            dl = url;
                            if (a.TryGetProperty("size", out var sb) && sb.TryGetInt64(out long bytes)) sz = $"{bytes / (1024.0 * 1024.0):0.00} MB";
                            break;
                        }
                    }
                }
                string notes = r.TryGetProperty("name", out var nm) ? (nm.GetString() ?? "").Trim() : "";
                return new UpdateInfo { LatestTag = tag, DownloadUrl = dl, Notes = notes, SizeMB = sz };
            }
            catch { }
            return null;
        }

        public static async Task<UpdateInfo> CheckForUpdateAsync(string currentVer = AppConstants.AppSemver)
        {
            UpdateInfo info = null;
            try
            {
                string body = await Http.GetStringAsync(PortalBootstrapUrl);
                info = ParsePortalBootstrap(body);
            }
            catch { }
            if (info == null)
            {
                try
                {
                    string body = await Http.GetStringAsync(GithubLatestApiUrl);
                    info = ParseGithubRelease(body);
                }
                catch { }
            }
            return (info != null && IsNewerVersion(currentVer, info.LatestTag)) ? info : null;
        }

        public static void SpawnUpdaterDetached(string baseDir, UpdateInfo info)
        {
            string exe = Path.Combine(baseDir, "update.exe");
            if (!File.Exists(exe)) throw new FileNotFoundException("Không tìm thấy file update.exe cùng thư mục QLTK!");
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = baseDir,
                UseShellExecute = false,
                CreateNoWindow = false
            };
            psi.ArgumentList.Add("--pid"); psi.ArgumentList.Add(Environment.ProcessId.ToString());
            psi.ArgumentList.Add("--dir"); psi.ArgumentList.Add(baseDir);
            psi.ArgumentList.Add("--relaunch"); psi.ArgumentList.Add("ModX_HTeam_AutoNhapCode.exe");
            if (info != null)
            {
                if (!string.IsNullOrEmpty(info.DownloadUrl) && info.DownloadUrl.StartsWith("https://"))
                { psi.ArgumentList.Add("--url"); psi.ArgumentList.Add(info.DownloadUrl); }
                if (!string.IsNullOrEmpty(info.LatestTag))
                { psi.ArgumentList.Add("--version"); psi.ArgumentList.Add(info.LatestTag); }
            }
            Process.Start(psi);
        }
    }
}
