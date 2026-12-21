using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using Mod.Core;
using ModKit;

namespace Mod.GiftCode
{
    /// <summary>
    /// Cầu nối TCP NDJSON 1-1 với Go QLTK Auto Nhập Code (127.0.0.1:20338), hoàn toàn trim-safe bằng Utf8JsonWriter.
    /// </summary>
    public sealed class GiftCodeBridge
    {
        private const string BrandTitle = "MOD X";
        private const string BrandTeam = "H TEAM";
        private const string BrandKey = "HX9#2026!HTEAM@MODX";

        private readonly object _writeLock = new object();
        private readonly ConcurrentQueue<string> _incoming = new ConcurrentQueue<string>();

        private volatile bool _running;
        private volatile bool _connected;
        private TcpClient _client;
        private StreamWriter _writer;
        private Thread _worker;
        private long _lastTelemMs;

        public bool IsConnected => _connected;

        public static string ComputeSessionSig(string accountId)
        {
            string s = BrandTitle + ":" + BrandTeam + ":" + BrandKey + ":GC:" + (accountId ?? "").Trim();
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < s.Length; i++)
            {
                h ^= (byte)s[i];
                h *= 1099511628211UL;
            }
            return h.ToString("x16");
        }

        public void Start()
        {
            if (_running || ModConfig.IpcPort <= 0) return;
            _running = true;
            _worker = new Thread(NetLoop) { IsBackground = true, Name = "GiftCodeBridge" };
            _worker.Start();
        }

        public void Stop()
        {
            _running = false;
            CloseConn();
        }

        private void CloseConn()
        {
            _connected = false;
            lock (_writeLock)
            {
                try { _writer?.Dispose(); } catch { }
                _writer = null;
                try { _client?.Close(); } catch { }
                _client = null;
            }
        }

        private void NetLoop()
        {
            while (_running)
            {
                try
                {
                    var cli = new TcpClient { NoDelay = true };
                    cli.Connect("127.0.0.1", ModConfig.IpcPort);
                    var ns = cli.GetStream();
                    var w = new StreamWriter(ns, new UTF8Encoding(false)) { AutoFlush = true };
                    var r = new StreamReader(ns, Encoding.UTF8);

                    lock (_writeLock) { _client = cli; _writer = w; _connected = true; }
                    SendHello();

                    while (_running && cli.Connected)
                    {
                        string line = r.ReadLine();
                        if (line == null) break;
                        if (line.Length > 0) _incoming.Enqueue(line);
                    }
                }
                catch { }
                finally { CloseConn(); }

                for (int i = 0; i < 20 && _running; i++) Thread.Sleep(100);
            }
        }

        private void SendLine(string json)
        {
            if (!_connected || string.IsNullOrEmpty(json)) return;
            lock (_writeLock)
            {
                if (!_connected || _writer == null) return;
                try { _writer.WriteLine(json); }
                catch { _connected = false; }
            }
        }

        private void SendHello()
        {
            string accId = ModConfig.AccountId ?? "";
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("type", "hello");
                w.WriteString("account_id", accId);
                w.WriteString("username", ModConfig.Username ?? "");
                w.WriteNumber("pid", Process.GetCurrentProcess().Id);
                w.WriteString("sig", ComputeSessionSig(accId));
                w.WriteEndObject();
            }
            SendLine(Encoding.UTF8.GetString(ms.ToArray()));
        }

        public void SendEvent(string kind, string message)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("type", "event");
                w.WriteString("account_id", ModConfig.AccountId ?? "");
                w.WriteString("username", ModConfig.Username ?? "");
                w.WriteStartObject("payload");
                w.WriteString("kind", kind ?? "log");
                w.WriteString("message", message ?? "");
                w.WriteEndObject();
                w.WriteEndObject();
            }
            SendLine(Encoding.UTF8.GetString(ms.ToArray()));
        }

        public void SendCaptcha(string reqId, byte[] pngBytes, string hint)
        {
            if (pngBytes == null || pngBytes.Length == 0) return;
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("type", "captcha_request");
                w.WriteString("account_id", ModConfig.AccountId ?? "");
                w.WriteString("username", ModConfig.Username ?? "");
                w.WriteStartObject("payload");
                w.WriteString("request_id", reqId ?? "");
                w.WriteString("image_b64", Convert.ToBase64String(pngBytes));
                w.WriteString("hint", hint ?? "");
                w.WriteEndObject();
                w.WriteEndObject();
            }
            SendLine(Encoding.UTF8.GetString(ms.ToArray()));
        }

        public void SendCodeResult(string code, string status, string message, int bagDelta)
        {
            Char me = GameOps.Me;
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("type", "code_result");
                w.WriteString("account_id", ModConfig.AccountId ?? "");
                w.WriteString("username", ModConfig.Username ?? "");
                w.WriteStartObject("payload");
                w.WriteNumber("char_id", me?.charID ?? 0);
                w.WriteString("char_name", me?.cName ?? "");
                w.WriteString("code", code ?? "");
                w.WriteString("status", status ?? GiftCodeRules.StatusError);
                w.WriteString("message", message ?? "");
                w.WriteNumber("bag_delta", bagDelta);
                w.WriteNumber("bag_free", GameOps.FreeBagSlots());
                w.WriteEndObject();
                w.WriteEndObject();
            }
            SendLine(Encoding.UTF8.GetString(ms.ToArray()));
        }

        public void SendAccountDone(int okCount, int usedCount, int failCount, bool bagFull, string reason)
        {
            Char me = GameOps.Me;
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("type", "account_done");
                w.WriteString("account_id", ModConfig.AccountId ?? "");
                w.WriteString("username", ModConfig.Username ?? "");
                w.WriteStartObject("payload");
                w.WriteNumber("char_id", me?.charID ?? 0);
                w.WriteString("char_name", me?.cName ?? "");
                w.WriteNumber("ok_count", okCount);
                w.WriteNumber("used_count", usedCount);
                w.WriteNumber("fail_count", failCount);
                w.WriteBoolean("bag_full", bagFull);
                w.WriteNumber("bag_free", GameOps.FreeBagSlots());
                w.WriteString("reason", reason ?? "");
                w.WriteEndObject();
                w.WriteEndObject();
            }
            SendLine(Encoding.UTF8.GetString(ms.ToArray()));
        }

        public void MaybeSendTelemetry(long nowMs, string fsmState, string statusText, string currentCode, int doneCodes, int totalCodes)
        {
            if (!_connected || nowMs - _lastTelemMs < 900L) return;
            _lastTelemMs = nowMs;

            Char me = GameOps.Me;
            int bagMax = me?.arrItemBag?.Length ?? 0;
            int bagFree = GameOps.FreeBagSlots();
            int bagUsed = System.Math.Max(0, bagMax - bagFree);

            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("type", "telemetry");
                w.WriteString("account_id", ModConfig.AccountId ?? "");
                w.WriteString("username", ModConfig.Username ?? "");
                w.WriteStartObject("payload");
                w.WriteNumber("char_id", me?.charID ?? 0);
                w.WriteString("char_name", me?.cName ?? "");
                w.WriteNumber("gender", me?.cgender ?? 0);
                w.WriteNumber("map_id", TileMap.mapID);
                w.WriteString("map_name", TileMap.mapName ?? "");
                w.WriteNumber("zone_id", TileMap.zoneID);
                w.WriteNumber("cx", me?.cx ?? 0);
                w.WriteNumber("cy", me?.cy ?? 0);
                w.WriteNumber("hp", me?.cHP ?? 0);
                w.WriteNumber("hp_max", me?.cHPFull ?? 0);
                w.WriteNumber("bag_used", bagUsed);
                w.WriteNumber("bag_max", bagMax);
                w.WriteNumber("bag_free", bagFree);
                w.WriteString("current_code", currentCode ?? "");
                w.WriteNumber("done_codes", doneCodes);
                w.WriteNumber("total_codes", totalCodes);
                w.WriteString("fsm_state", fsmState ?? "Idle");
                w.WriteString("status_text", statusText ?? "");
                w.WriteBoolean("paused", ModConfig.Paused);
                w.WriteBoolean("black_screen", EcoRender.Mode == EcoMode.Blackout);
                w.WriteString("active_proxy", MaskProxyLabel(ModConfig.ProxySpec));
                w.WriteEndObject();
                w.WriteEndObject();
            }
            SendLine(Encoding.UTF8.GetString(ms.ToArray()));
        }

        public static string MaskProxyLabel(string spec)
        {
            if (string.IsNullOrWhiteSpace(spec)) return "Mạng gốc";
            if (!ModProxy.TryParse(spec, out _, out string host, out int port, out string user, out _))
                return "Proxy";
            if (!string.IsNullOrEmpty(user))
            {
                int idx = user.IndexOf("-session-", StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    string tail = user.Substring(idx + 9);
                    int take = System.Math.Min(4, tail.Length);
                    return $"{host}:{port} [s:{tail.Substring(0, take)}]";
                }
            }
            return $"{host}:{port}";
        }

        public void DrainCommands(Action<string, JsonElement> handler)
        {
            int count = 0;
            while (count < 16 && _incoming.TryDequeue(out string line))
            {
                count++;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (doc.RootElement.TryGetProperty("cmd", out var cmdEl) && cmdEl.ValueKind == JsonValueKind.String)
                    {
                        string cmd = cmdEl.GetString() ?? "";
                        JsonElement data = doc.RootElement.TryGetProperty("data", out var d) ? d : default;
                        handler(cmd, data);
                    }
                }
                catch { }
            }
        }
    }
}
