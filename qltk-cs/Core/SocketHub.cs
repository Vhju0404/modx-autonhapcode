using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ModX.AutoNhapCode.Models;

namespace ModX.AutoNhapCode.Core
{
    public sealed class TelemetryPayload
    {
        [JsonPropertyName("char_id")] public int CharID { get; set; }
        [JsonPropertyName("char_name")] public string CharName { get; set; } = "";
        [JsonPropertyName("gender")] public int Gender { get; set; }
        [JsonPropertyName("map_id")] public int MapID { get; set; }
        [JsonPropertyName("map_name")] public string MapName { get; set; } = "";
        [JsonPropertyName("zone_id")] public int ZoneID { get; set; }
        [JsonPropertyName("cx")] public int CX { get; set; }
        [JsonPropertyName("cy")] public int CY { get; set; }
        [JsonPropertyName("hp")] public long HP { get; set; }
        [JsonPropertyName("hp_max")] public long HPMax { get; set; }
        [JsonPropertyName("bag_used")] public int BagUsed { get; set; }
        [JsonPropertyName("bag_max")] public int BagMax { get; set; }
        [JsonPropertyName("bag_free")] public int BagFree { get; set; }
        [JsonPropertyName("gems_green")] public int GemsGreen { get; set; }
        [JsonPropertyName("gems_pink")] public int GemsPink { get; set; }
        [JsonPropertyName("monthly_box_count")] public int MonthlyBoxCount { get; set; }
        [JsonPropertyName("current_code")] public string CurrentCode { get; set; } = "";
        [JsonPropertyName("done_codes")] public int DoneCodes { get; set; }
        [JsonPropertyName("total_codes")] public int TotalCodes { get; set; }
        [JsonPropertyName("fsm_state")] public string FSMState { get; set; } = "";
        [JsonPropertyName("status_text")] public string StatusText { get; set; } = "";
        [JsonPropertyName("paused")] public bool Paused { get; set; }
        [JsonPropertyName("black_screen")] public bool BlackScreen { get; set; }
        [JsonPropertyName("active_proxy")] public string ActiveProxy { get; set; } = "";
    }

    public sealed class CodeResultPayload
    {
        [JsonPropertyName("char_id")] public int CharID { get; set; }
        [JsonPropertyName("char_name")] public string CharName { get; set; } = "";
        [JsonPropertyName("code")] public string Code { get; set; } = "";
        [JsonPropertyName("status")] public string Status { get; set; } = "";
        [JsonPropertyName("message")] public string Message { get; set; } = "";
        [JsonPropertyName("bag_delta")] public int BagDelta { get; set; }
        [JsonPropertyName("bag_free")] public int BagFree { get; set; }
    }

    public sealed class MonthlyBoxResultPayload
    {
        [JsonPropertyName("char_id")] public int CharID { get; set; }
        [JsonPropertyName("char_name")] public string CharName { get; set; } = "";
        [JsonPropertyName("opened")] public int Opened { get; set; }
        [JsonPropertyName("green_gain")] public int GreenGain { get; set; }
        [JsonPropertyName("pink_gain")] public int PinkGain { get; set; }
        [JsonPropertyName("gems_green")] public int GemsGreen { get; set; }
        [JsonPropertyName("gems_pink")] public int GemsPink { get; set; }
        [JsonPropertyName("remaining")] public int Remaining { get; set; }
        [JsonPropertyName("unlocked_fan_cung")] public bool UnlockedFanCung { get; set; }
        [JsonPropertyName("bag_free")] public int BagFree { get; set; }
        [JsonPropertyName("message")] public string Message { get; set; } = "";
    }

    public sealed class AccountDonePayload
    {
        [JsonPropertyName("char_id")] public int CharID { get; set; }
        [JsonPropertyName("char_name")] public string CharName { get; set; } = "";
        [JsonPropertyName("ok_count")] public int OkCount { get; set; }
        [JsonPropertyName("used_count")] public int UsedCount { get; set; }
        [JsonPropertyName("fail_count")] public int FailCount { get; set; }
        [JsonPropertyName("bag_full")] public bool BagFull { get; set; }
        [JsonPropertyName("bag_free")] public int BagFree { get; set; }
        [JsonPropertyName("gems_green")] public int GemsGreen { get; set; }
        [JsonPropertyName("gems_pink")] public int GemsPink { get; set; }
        [JsonPropertyName("monthly_box_count")] public int MonthlyBoxCount { get; set; }
        [JsonPropertyName("reason")] public string Reason { get; set; } = "";
    }

    public sealed class EventPayload
    {
        [JsonPropertyName("kind")] public string Kind { get; set; } = "";
        [JsonPropertyName("message")] public string Message { get; set; } = "";
    }

    public sealed class CaptchaPayload
    {
        [JsonPropertyName("request_id")] public string RequestID { get; set; } = "";
        [JsonPropertyName("image_b64")] public string ImageB64 { get; set; } = "";
        [JsonPropertyName("hint")] public string Hint { get; set; } = "";
    }

    /// <summary>
    /// Socket TCP NDJSON Hub (127.0.0.1:20338) tương thích 100% với Rust `nro-swarm.exe` và C# `NroClient250.exe`.
    /// </summary>
    public sealed class SocketHub : IDisposable
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        private sealed class ClientConn
        {
            public readonly TcpClient Tcp;
            public readonly NetworkStream Stream;
            public readonly SemaphoreSlim WriteLock = new SemaphoreSlim(1, 1);
            public ClientConn(TcpClient tcp) { Tcp = tcp; Stream = tcp.GetStream(); }

            public async Task SendJsonAsync(object payload)
            {
                byte[] bytes = Utf8NoBom.GetBytes(JsonSerializer.Serialize(payload) + "\n");
                await WriteLock.WaitAsync();
                try
                {
                    using var cts = new CancellationTokenSource(5000);
                    await Stream.WriteAsync(bytes, cts.Token);
                    await Stream.FlushAsync(cts.Token);
                }
                finally { WriteLock.Release(); }
            }
        }

        private readonly int _port;
        private TcpListener _listener;
        private CancellationTokenSource _cts;
        private readonly ConcurrentDictionary<string, ClientConn> _clients = new ConcurrentDictionary<string, ClientConn>(StringComparer.Ordinal);

        public Func<string, string, int, string, bool> CanAcceptHello { get; set; }
        public Action<string, string, int, string> OnHello { get; set; }
        public Action<string, TelemetryPayload> OnTelemetry { get; set; }
        public Action<string, CodeResultPayload> OnCodeResult { get; set; }
        public Action<string, MonthlyBoxResultPayload> OnMonthlyBoxResult { get; set; }
        public Action<string, AccountDonePayload> OnAccountDone { get; set; }
        public Action<string, EventPayload> OnEvent { get; set; }
        public Action<string, CaptchaPayload> OnCaptcha { get; set; }
        public Action<string> OnDisconnect { get; set; }

        public int Port { get; private set; }

        public SocketHub(int port) { _port = port > 0 ? port : AppConstants.DefaultSocketPort; Port = _port; }

        public static string ComputeSessionSig(string accountId)
        {
            string s = $"MOD X:H TEAM:HX9#2026!HTEAM@MODX:GC:{(accountId ?? "").Trim()}";
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < s.Length; i++)
            {
                h ^= s[i];
                h *= 1099511628211UL;
            }
            return h.ToString("x16");
        }

        public void Start()
        {
            _cts = new CancellationTokenSource();
            _listener = new TcpListener(IPAddress.Loopback, _port);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var tcp = await _listener.AcceptTcpClientAsync(ct);
                    tcp.NoDelay = true;
                    _ = Task.Run(() => ServeClientAsync(tcp, ct));
                }
                catch { if (ct.IsCancellationRequested) break; }
            }
        }

        private async Task ServeClientAsync(TcpClient tcp, CancellationToken ct)
        {
            var cc = new ClientConn(tcp);
            string accountId = "";
            bool registered = false;
            try
            {
                using var sr = new StreamReader(cc.Stream, Utf8NoBom, false, 65536, leaveOpen: true);
                while (!ct.IsCancellationRequested)
                {
                    string line = await sr.ReadLineAsync(ct);
                    if (line == null) break;
                    if (line.Length == 0) continue;

                    using JsonDocument doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    string type = root.TryGetProperty("type", out var tEl) ? (tEl.GetString() ?? "") : "";
                    if (type == "hello")
                    {
                        string aid = root.TryGetProperty("account_id", out var aEl) ? (aEl.GetString() ?? "") : "";
                        string user = root.TryGetProperty("username", out var uEl) ? (uEl.GetString() ?? "") : "";
                        int pid = root.TryGetProperty("pid", out var pEl) && pEl.TryGetInt32(out int pv) ? pv : 0;
                        string sig = root.TryGetProperty("sig", out var sEl) ? (sEl.GetString() ?? "") : "";
                        if (string.IsNullOrEmpty(aid)) return;
                        if (CanAcceptHello != null && !CanAcceptHello(aid, user, pid, sig))
                        {
                            try { await cc.SendJsonAsync(new { cmd = "exit", data = new { reason = "rejected_hello" } }); } catch { }
                            return;
                        }
                        accountId = aid;
                        if (_clients.TryGetValue(accountId, out var old) && !ReferenceEquals(old, cc))
                            try { old.Tcp.Close(); } catch { }
                        _clients[accountId] = cc;
                        registered = true;
                        OnHello?.Invoke(aid, user, pid, sig);
                        continue;
                    }
                    if (!registered) continue;
                    if (!root.TryGetProperty("payload", out var payload)) continue;
                    string rawP = payload.GetRawText();
                    switch (type)
                    {
                        case "telemetry":
                            var tele = JsonSerializer.Deserialize<TelemetryPayload>(rawP, JsonOpts);
                            if (tele != null) OnTelemetry?.Invoke(accountId, tele);
                            break;
                        case "code_result":
                            var cr = JsonSerializer.Deserialize<CodeResultPayload>(rawP, JsonOpts);
                            if (cr != null) OnCodeResult?.Invoke(accountId, cr);
                            break;
                        case "monthly_box_result":
                            var mb = JsonSerializer.Deserialize<MonthlyBoxResultPayload>(rawP, JsonOpts);
                            if (mb != null) OnMonthlyBoxResult?.Invoke(accountId, mb);
                            break;
                        case "account_done":
                            var ad = JsonSerializer.Deserialize<AccountDonePayload>(rawP, JsonOpts);
                            if (ad != null) OnAccountDone?.Invoke(accountId, ad);
                            break;
                        case "event":
                            var ev = JsonSerializer.Deserialize<EventPayload>(rawP, JsonOpts);
                            if (ev != null) OnEvent?.Invoke(accountId, ev);
                            break;
                        case "captcha_request":
                            var cp = JsonSerializer.Deserialize<CaptchaPayload>(rawP, JsonOpts);
                            if (cp != null) OnCaptcha?.Invoke(accountId, cp);
                            break;
                    }
                }
            }
            catch { }
            finally
            {
                if (registered && !string.IsNullOrEmpty(accountId))
                {
                    if (_clients.TryGetValue(accountId, out var cur) && ReferenceEquals(cur, cc))
                    {
                        _clients.TryRemove(accountId, out _);
                        OnDisconnect?.Invoke(accountId);
                    }
                }
                try { tcp.Close(); } catch { }
            }
        }

        public bool IsConnected(string accountId) => !string.IsNullOrEmpty(accountId) && _clients.ContainsKey(accountId);

        public void Send(string accountId, string cmd, object data = null)
        {
            if (string.IsNullOrEmpty(accountId) || !_clients.TryGetValue(accountId, out var cc)) return;
            object msg = data == null ? (object)new { cmd } : new { cmd, data };
            _ = Task.Run(async () => { try { await cc.SendJsonAsync(msg); } catch { } });
        }

        public void Broadcast(string cmd, object data = null)
        {
            object msg = data == null ? (object)new { cmd } : new { cmd, data };
            foreach (var cc in _clients.Values)
                _ = Task.Run(async () => { try { await cc.SendJsonAsync(msg); } catch { } });
        }

        public void Dispose()
        {
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Stop(); } catch { }
            foreach (var cc in _clients.Values) try { cc.Tcp.Close(); } catch { }
            _clients.Clear();
        }
    }
}
