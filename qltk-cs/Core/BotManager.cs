using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ModX.AutoNhapCode.Models;

namespace ModX.AutoNhapCode.Core
{
    /// <summary>
    /// Điều phối viên trung tâm: SocketHub IPC, Rust Swarm IOCP, C# Client, Batch xoay vòng,
    /// Proxy Sticky fail-closed và Captcha latest-wins + feedback.
    /// </summary>
    public sealed partial class BotManager : IDisposable
    {
        private const int MaxLogs = 400;
        private const int MaxHomeConcurrent = 4;
        private const int MaxBatchFailRounds = 5;

        private readonly VaultStore _store;
        private readonly string _baseDir;
        private readonly string _runtimeDir;
        private readonly Action _onChange;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();

        private readonly SocketHub _hub;
        private readonly SwarmDaemon _swarm;

        private readonly object _mu = new object();
        private readonly Dictionary<string, AccountRuntime> _runtimes = new Dictionary<string, AccountRuntime>();
        private readonly Dictionary<string, bool> _desiredRun = new Dictionary<string, bool>();
        private readonly Dictionary<string, ulong> _sessionGen = new Dictionary<string, ulong>();
        private readonly Dictionary<string, long> _batchCooldownUntil = new Dictionary<string, long>();
        private readonly Dictionary<string, int> _batchFailRounds = new Dictionary<string, int>();
        private readonly Dictionary<string, DateTime> _lastLaunchByIP = new Dictionary<string, DateTime>();
        private readonly List<LogEntry> _logs = new List<LogEntry>();
        private readonly ConcurrentDictionary<string, string> _stickySessions = new ConcurrentDictionary<string, string>();

        private bool _batchRunning;
        private bool _batchHeadless;
        private bool _batchMonthlyBoxOnly;
        private HashSet<string> _batchScopeIds;
        private readonly HashSet<string> _batchMonthlyDoneIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> _activeMonthlyOnly = new Dictionary<string, bool>(StringComparer.Ordinal);
        private string _batchScopeLabel = "";
        private long _manualStartGen;

        // Captcha gate (latest-wins + feedback)
        private readonly object _capMu = new object();
        private readonly HashSet<string> _capInFlight = new HashSet<string>();
        private readonly Dictionary<string, CaptchaPayload> _capPending = new Dictionary<string, CaptchaPayload>();
        private readonly Dictionary<string, DateTime> _capLastAt = new Dictionary<string, DateTime>();
        private readonly Dictionary<string, string> _capLastReq = new Dictionary<string, string>();
        private readonly Dictionary<string, string> _capLastImgHash = new Dictionary<string, string>();
        private readonly Dictionary<string, DateTime> _capLastWarn = new Dictionary<string, DateTime>();
        private sealed class PendingFb { public string SampleID, Predicted, ImageB64, ApiUrl, ApiKey; public DateTime SolvedAt; }
        private readonly Dictionary<string, PendingFb> _capFb = new Dictionary<string, PendingFb>();

        public VaultStore Store => _store;
        public int HubPort => _hub.Port;

        public BotManager(VaultStore store, string baseDir, Action onChange)
        {
            _store = store;
            _baseDir = baseDir;
            _runtimeDir = System.IO.Path.Combine(store.DataDir, "runtime");
            _onChange = onChange;
            _swarm = new SwarmDaemon(OnSwarmSessionStopped, OnSwarmCrash);
            _hub = new SocketHub(store.GetSettings().SocketPort)
            {
                CanAcceptHello = CanAcceptHello,
                OnHello = OnHello,
                OnTelemetry = OnTelemetry,
                OnCodeResult = OnCodeResult,
                OnMonthlyBoxResult = OnMonthlyBoxResult,
                OnAccountDone = OnAccountDone,
                OnEvent = OnEvent,
                OnCaptcha = OnCaptcha,
                OnDisconnect = OnDisconnect
            };
        }

        public void Start()
        {
            _hub.Start();
            _ = Task.Run(() => SupervisorLoopAsync(_cts.Token));
            _ = Task.Run(() => BatchLoopAsync(_cts.Token));
            AddLog("info", "", "", $"Socket IPC sẵn sàng tại 127.0.0.1:{_hub.Port}");
        }

        public void NotifyUI() => _onChange?.Invoke();

        public async Task StartAccountAsync(string accountId, bool? headlessOverride = null, bool openMonthlyBoxOnly = false)
        {
            if (!_store.TryGetAccountWithPassword(accountId, out var acc))
                throw new InvalidOperationException("Không tìm thấy tài khoản");
            if (!_store.TryResolveServer(acc.Server, out var sv))
                throw new InvalidOperationException($"Không tìm thấy máy chủ {acc.Server}");

            var cfg = _store.GetSettings();
            var pending = openMonthlyBoxOnly
                ? new List<string>()
                : GiftCodeHelper.PendingCodesForAccount(cfg.GiftCodes, acc, cfg.SkipAlreadyHandled);
            if (!openMonthlyBoxOnly && pending.Count == 0)
            {
                var app = GiftCodeHelper.ApplicableCodesForServer(cfg.GiftCodes, acc.Server);
                if (app.Count == 0) throw new InvalidOperationException($"Chưa có mã quà tặng nào áp dụng cho {sv.Name}");
                throw new InvalidOperationException($"Tài khoản {acc.Username} đã xử lý hết {app.Count} mã (bấm Reset mã nếu muốn chạy lại)");
            }

            var (pxRaw, pxType, pxLabel, ipBucket) = ResolveProxyForAccount(acc, cfg);
            bool headless = headlessOverride ?? cfg.Headless;
            long now = AppConstants.NowMs();
            ulong myGen;

            lock (_mu)
            {
                if (_runtimes.TryGetValue(accountId, out var cur) && cur.Running) return;
                _sessionGen.TryGetValue(accountId, out var g);
                myGen = g + 1;
                _sessionGen[accountId] = myGen;
                _desiredRun[accountId] = true;
                _activeMonthlyOnly[accountId] = openMonthlyBoxOnly;
                _runtimes[accountId] = new AccountRuntime
                {
                    AccountID = accountId, Running = true, Headless = headless, Connected = false,
                    FSMState = "Launching", StatusText = openMonthlyBoxOnly ? "Đang vào mở Hòm Nạp ĐT..." : "Đang khởi chạy...",
                    TotalCodes = pending.Count, ActiveProxy = pxLabel,
                    StartedAt = now, LastHeartbeat = now, BlackScreen = cfg.BlackScreen
                };
            }
            NotifyUI();

            TimeSpan wait = ReserveSameIPSlot(ipBucket);
            if (wait > TimeSpan.Zero)
            {
                try { await Task.Delay(wait, _cts.Token); } catch { return; }
            }

            lock (_mu)
            {
                if (!_desiredRun.GetValueOrDefault(accountId) || _sessionGen.GetValueOrDefault(accountId) != myGen) return;
            }

            int pid = 0;
            IntPtr hwnd = IntPtr.Zero;
            string title = "";
            Exception launchErr = null;
            try
            {
                if (headless)
                {
                    var req = new
                    {
                        op = "start",
                        account_id = acc.ID,
                        username = acc.Username,
                        password = acc.Password,
                        server = acc.Server,
                        host = sv.Host,
                        port = sv.Port,
                        proxy = ProxyEngine.FormatProxyUri(pxRaw, pxType),
                        hub_port = _hub.Port,
                        pending_codes = pending,
                        open_monthly_box_only = openMonthlyBoxOnly,
                        settings = cfg
                    };
                    pid = await Task.Run(() => _swarm.StartSession(cfg.GameExePath, _baseDir, req));
                }
                else
                {
                    string alias = AliasForAccount(acc.ID);
                    (pid, hwnd, title) = await Task.Run(() => ClientLauncher.StartVisibleGame(
                        _baseDir, _runtimeDir, acc, sv, pending, cfg, pxRaw, pxType, _hub.Port, alias, openMonthlyBoxOnly));
                }
            }
            catch (Exception ex) { launchErr = ex; }

            lock (_mu)
            {
                if (!_desiredRun.GetValueOrDefault(accountId) || _sessionGen.GetValueOrDefault(accountId) != myGen)
                {
                    if (launchErr == null)
                    {
                        if (headless) _swarm.StopSession(accountId);
                        else if (pid > 0) Win32Helper.KillProcess(pid);
                    }
                    return;
                }
                var rt = _runtimes[accountId];
                if (launchErr != null)
                {
                    _desiredRun[accountId] = false;
                    rt.Running = false; rt.Connected = false; rt.FSMState = "Error";
                    rt.StatusText = launchErr.Message; rt.LastError = launchErr.Message;
                }
                else
                {
                    rt.PID = pid; rt.HWND = hwnd; rt.WindowTitle = title;
                    rt.StatusText = "Đang kết nối vào game...";
                    rt.LastHeartbeat = AppConstants.NowMs();
                }
            }

            if (launchErr != null)
            {
                AddLog("err", accountId, acc.Username, "Lỗi mở tab: " + launchErr.Message);
                NotifyUI();
                throw launchErr;
            }

            string jobDesc = openMonthlyBoxOnly ? "Mở Hòm Nạp ĐT + Quét Ngọc" : $"{pending.Count} mã chờ";
            AddLog("info", accountId, acc.Username, $"Đã mở [{(headless ? "Ẩn Rust" : "Hiện Rust")}] ({sv.Name} · {jobDesc})");
            if (!headless && cfg.AutoArrangeWindows)
                _ = Task.Run(async () => { await Task.Delay(1200); ArrangeWindows(); });
            NotifyUI();
        }

        public void StartAccountsStaggered(IReadOnlyList<string> ids, bool? headlessOverride, bool openMonthlyBoxOnly = false)
        {
            if (ids == null || ids.Count == 0) return;
            long myGen = Interlocked.Increment(ref _manualStartGen);
            var list = ids.ToList();
            int stagger = Math.Max(300, _store.GetSettings().StaggerMs);
            _ = Task.Run(async () =>
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (_cts.IsCancellationRequested || Interlocked.Read(ref _manualStartGen) != myGen) return;
                    try { await StartAccountAsync(list[i], headlessOverride, openMonthlyBoxOnly); }
                    catch (Exception ex) { AddLog("warn", list[i], "", ex.Message); }
                    if (i + 1 < list.Count)
                    {
                        try { await Task.Delay(stagger, _cts.Token); } catch { return; }
                    }
                }
            });
        }

        public void StopAccount(string accountId, string reason = "Dừng thủ công")
        {
            int pid = 0; bool headless = false;
            lock (_mu)
            {
                _desiredRun[accountId] = false;
                _sessionGen[accountId] = _sessionGen.GetValueOrDefault(accountId) + 1;
                if (_runtimes.TryGetValue(accountId, out var rt))
                {
                    pid = rt.PID; headless = rt.Headless;
                    rt.Running = false; rt.Connected = false; rt.Paused = false;
                    rt.PID = 0; rt.HWND = IntPtr.Zero; rt.FSMState = "Stopped";
                    rt.StatusText = string.IsNullOrWhiteSpace(reason) ? "Đã dừng" : reason;
                }
            }
            _hub.Send(accountId, "exit", new { reason });
            if (headless) _swarm.StopSession(accountId);
            else if (pid > 0) _ = Task.Run(async () => { await Task.Delay(350); if (Win32Helper.IsProcessAlive(pid)) Win32Helper.KillProcess(pid); });
            NotifyUI();
        }

        public void StopAll()
        {
            StopBatch();
            Interlocked.Increment(ref _manualStartGen);
            List<string> ids;
            lock (_mu) { ids = _runtimes.Where(kv => kv.Value.Running || _desiredRun.GetValueOrDefault(kv.Key)).Select(kv => kv.Key).ToList(); }
            foreach (var id in ids) StopAccount(id, "Dừng toàn bộ");
        }

        public static List<string> SelectAccountIdsByRange(IReadOnlyList<AccountRow> rows, int fromStt, int toStt)
        {
            var result = new List<string>();
            if (rows == null || rows.Count == 0) return result;
            int lo = Math.Clamp(fromStt, 1, rows.Count);
            int hi = toStt <= 0 ? rows.Count : Math.Clamp(toStt, 1, rows.Count);
            if (lo > hi) (lo, hi) = (hi, lo);
            for (int i = lo - 1; i < hi; i++)
                if (rows[i]?.Account != null) result.Add(rows[i].Account.ID);
            return result;
        }

        private static bool IsAccountInBatchScope(Account a, HashSet<string> scopeIds)
        {
            if (a == null || !a.Enabled) return false;
            if (scopeIds != null && scopeIds.Count > 0 && !scopeIds.Contains(a.ID)) return false;
            return true;
        }

        public void StartBatch(bool headless, IReadOnlyCollection<string> scopeIds = null, string scopeLabel = null, int? maxTabsOverride = null, bool openMonthlyBoxOnly = false)
        {
            var cfg = _store.GetSettings();
            if (maxTabsOverride.HasValue)
            {
                int mt = Math.Clamp(maxTabsOverride.Value, 1, 200);
                if (cfg.MaxTabs != mt)
                {
                    cfg.MaxTabs = mt;
                    if (mt >= 50 && cfg.StaggerMs > 300) cfg.StaggerMs = 250;
                    cfg = _store.SaveSettings(cfg);
                }
            }
            if (!openMonthlyBoxOnly && cfg.GiftCodes.Count == 0)
                throw new InvalidOperationException("Chưa nhập mã quà tặng nào ở mục Danh Sách Mã Quà Tặng");
            HashSet<string> scope = (scopeIds != null && scopeIds.Count > 0)
                ? new HashSet<string>(scopeIds, StringComparer.Ordinal)
                : null;
            int pend = openMonthlyBoxOnly
                ? _store.GetAccounts().Count(a => IsAccountInBatchScope(a, scope))
                : _store.GetAccounts().Count(a => IsAccountInBatchScope(a, scope) && GiftCodeHelper.PendingCodesForAccount(cfg.GiftCodes, a, cfg.SkipAlreadyHandled).Count > 0);
            if (pend == 0)
                throw new InvalidOperationException(openMonthlyBoxOnly
                    ? "Không có tài khoản nào đang bật trong phạm vi chọn để mở Hòm Nạp ĐT"
                    : "Không có tài khoản nào trong phạm vi chọn còn mã chờ nhập (bấm Reset Mã Lỗi hoặc kiểm tra dải STT)");
            string label = !string.IsNullOrWhiteSpace(scopeLabel)
                ? scopeLabel.Trim()
                : (scope != null ? $"{scope.Count} acc đã chọn" : "Toàn bộ");
            lock (_mu)
            {
                _batchRunning = true; _batchHeadless = headless; _batchMonthlyBoxOnly = openMonthlyBoxOnly;
                _batchScopeIds = scope;
                _batchScopeLabel = openMonthlyBoxOnly ? $"Hòm ĐT · {label}" : label;
                _batchMonthlyDoneIds.Clear();
                _batchCooldownUntil.Clear(); _batchFailRounds.Clear();
            }
            string modeLabel = openMonthlyBoxOnly ? "Mở Hòm Nạp ĐT + Quét Ngọc" : (headless ? "Chạy Ẩn Rust" : "Chạy Hiện Rust");
            AddLog("ok", "", "", $"Bắt đầu xoay vòng [{label}] — {pend} acc ({modeLabel} · tối đa {cfg.MaxTabs} luồng)");
            NotifyUI();
        }

        public void StopBatch()
        {
            bool was;
            lock (_mu) { was = _batchRunning; _batchRunning = false; _batchMonthlyBoxOnly = false; _batchScopeIds = null; _batchScopeLabel = ""; _batchMonthlyDoneIds.Clear(); }
            if (was) { AddLog("warn", "", "", "Đã tắt chế độ xoay vòng Batch"); NotifyUI(); }
        }

        public void BroadcastConfig()
        {
            var cfg = _store.GetSettings();
            foreach (var a in _store.GetAccounts())
            {
                if (!_hub.IsConnected(a.ID)) continue;
                bool mbOnly;
                lock (_mu) { mbOnly = _activeMonthlyOnly.GetValueOrDefault(a.ID); }
                var pending = mbOnly ? new List<string>() : GiftCodeHelper.PendingCodesForAccount(cfg.GiftCodes, a, cfg.SkipAlreadyHandled);
                _hub.Send(a.ID, "config_sync", new { pending_codes = pending, open_monthly_box_only = mbOnly, settings = cfg });
            }
        }

        public void NotifyResetCodes(IEnumerable<string> ids, bool all)
        {
            lock (_mu)
            {
                if (all) { _batchCooldownUntil.Clear(); _batchFailRounds.Clear(); }
                else foreach (var id in ids ?? Array.Empty<string>()) { _batchCooldownUntil.Remove(id); _batchFailRounds.Remove(id); }
            }
            if (all) _hub.Broadcast("reset_codes");
            else foreach (var id in ids ?? Array.Empty<string>()) _hub.Send(id, "reset_codes");
        }

        public int ArrangeWindows()
        {
            var cfg = _store.GetSettings();
            var hwnds = new List<IntPtr>();
            lock (_mu)
            {
                foreach (var rt in _runtimes.Values)
                {
                    if (!rt.Running || rt.Headless) continue;
                    if (rt.HWND == IntPtr.Zero && rt.PID > 0) rt.HWND = Win32Helper.FindMainWindowByPid(rt.PID);
                    if (rt.HWND != IntPtr.Zero) hwnds.Add(rt.HWND);
                }
            }
            Win32Helper.ArrangeGrid(hwnds, cfg.WindowWidth, cfg.WindowHeight);
            return hwnds.Count;
        }

        public void ApplyPrivacyMode(bool on)
        {
            foreach (var a in _store.GetAccounts())
            {
                _store.TryResolveServer(a.Server, out var sv);
                string title = $"MODX-CODE | {(on ? AliasForAccount(a.ID) : a.Username)} | {(sv?.Name ?? a.Server)}";
                IntPtr hwnd = IntPtr.Zero;
                lock (_mu)
                {
                    if (_runtimes.TryGetValue(a.ID, out var rt) && rt.Running && !rt.Headless)
                    {
                        rt.WindowTitle = title;
                        if (rt.HWND == IntPtr.Zero && rt.PID > 0) rt.HWND = Win32Helper.FindMainWindowByPid(rt.PID);
                        hwnd = rt.HWND;
                    }
                }
                if (hwnd != IntPtr.Zero) Win32Helper.SetWindowTitle(hwnd, title);
            }
        }

        private string AliasForAccount(string accountId)
        {
            var accs = _store.GetAccounts();
            int idx = accs.FindIndex(a => a.ID == accountId);
            return idx >= 0 ? $"Acc #{idx + 1:00}" : "Acc ***";
        }

        private (ProxyItem item, bool hasProxy, string suffix) ResolveBaseProxy(Account acc, Settings cfg)
        {
            string cp = (acc.CustomProxy ?? "").Trim();
            if (cp.Length > 0 && !cp.Equals("home", StringComparison.OrdinalIgnoreCase) && !cp.Equals("direct", StringComparison.OrdinalIgnoreCase))
            {
                if (!ProxyEngine.TryParseLine(cp, "http", out var parsed, out _, out var err))
                    throw new InvalidOperationException($"Proxy riêng sai định dạng (chặn fail-closed): {err}");
                return (parsed, true, "(riêng)");
            }
            string pid = (acc.ProxyID ?? "").Trim();
            if (pid.Equals("home", StringComparison.OrdinalIgnoreCase) || pid.Equals("direct", StringComparison.OrdinalIgnoreCase))
                return (null, false, "Mạng gốc");

            var proxies = _store.GetProxies();
            if (proxies.Count == 0)
            {
                if (pid.Length > 0 && !pid.Equals("auto", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Không tìm thấy proxy {pid} (chặn fail-closed)");
                return (null, false, "Mạng gốc");
            }
            if (pid.Length > 0 && !pid.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                var found = proxies.FirstOrDefault(p => p.ID == pid);
                if (found != null && found.Status != "die") return (found, true, "");
                if (!cfg.AutoRotateProxy)
                    throw new InvalidOperationException(found != null ? $"Proxy {found.Raw} đang DIE (chặn fail-closed)" : $"Không tìm thấy proxy {pid}");
            }
            var live = proxies.Where(p => p.Status != "die").ToList();
            if (live.Count == 0) throw new InvalidOperationException("Tất cả proxy trong kho đều DIE (chặn fail-closed)");
            int maxPer = cfg.MaxAccPerProxy > 0 ? cfg.MaxAccPerProxy : 5;
            var accs = _store.GetAccounts();
            int accIdx = Math.Max(0, accs.FindIndex(a => a.ID == acc.ID));
            return (live[(accIdx / maxPer) % live.Count], true, "");
        }

        private (string raw, string ptype, string label, string bucket) ResolveProxyForAccount(Account acc, Settings cfg)
        {
            var (item, hasProxy, suffix) = ResolveBaseProxy(acc, cfg);
            if (!hasProxy || item == null) return ("", "", "Mạng gốc", "home");
            if (ProxyEngine.IsStickyTemplate(item.Username))
            {
                string sid = _stickySessions.GetOrAdd(acc.ID, _ => ProxyEngine.NewSessionId());
                var outPx = ProxyEngine.WithStickySession(item, sid);
                string lbl = ProxyEngine.StickyLabel(outPx) + (string.IsNullOrEmpty(suffix) ? "" : " " + suffix);
                return (ProxyEngine.FormatForClient(outPx), outPx.Type, lbl, "sticky:" + acc.ID);
            }
            string staticLbl = $"{item.Host}:{item.Port}" + (string.IsNullOrEmpty(suffix) ? "" : " " + suffix);
            return (ProxyEngine.FormatForClient(item), item.Type, staticLbl, $"{item.Host}:{item.Port}".ToLowerInvariant());
        }

        private string IpBucketForBatch(Account acc, Settings cfg)
        {
            try
            {
                var (item, has, _) = ResolveBaseProxy(acc, cfg);
                if (!has || item == null) return "home";
                return ProxyEngine.IsStickyTemplate(item.Username) ? "sticky:" + acc.ID : $"{item.Host}:{item.Port}".ToLowerInvariant();
            }
            catch { return "home"; }
        }

        private TimeSpan ReserveSameIPSlot(string bucket)
        {
            string key = string.IsNullOrWhiteSpace(bucket) ? "home" : bucket.ToLowerInvariant();
            lock (_mu)
            {
                var now = DateTime.UtcNow;
                var slot = now;
                if (_lastLaunchByIP.TryGetValue(key, out var prev) && prev.AddMilliseconds(1200) > now)
                    slot = prev.AddMilliseconds(1200);
                _lastLaunchByIP[key] = slot;
                return slot > now ? slot - now : TimeSpan.Zero;
            }
        }

        private bool CanAcceptHello(string aid, string user, int pid, string sig)
        {
            if (!string.IsNullOrEmpty(sig) && sig != SocketHub.ComputeSessionSig(aid)) return false;
            lock (_mu) { return _desiredRun.GetValueOrDefault(aid); }
        }

        private void OnHello(string aid, string user, int pid, string sig)
        {
            IntPtr hwnd = IntPtr.Zero; string title = ""; bool visible = false;
            lock (_mu)
            {
                if (!_desiredRun.GetValueOrDefault(aid)) { _hub.Send(aid, "exit", new { reason = "not_desired" }); return; }
                if (!_runtimes.TryGetValue(aid, out var rt)) { rt = new AccountRuntime { AccountID = aid }; _runtimes[aid] = rt; }
                rt.Running = true; rt.Connected = true; rt.LastHeartbeat = AppConstants.NowMs(); rt.StatusText = "Đã kết nối IPC";
                if (pid > 0 && !rt.Headless)
                {
                    rt.PID = pid;
                    if (rt.HWND == IntPtr.Zero) rt.HWND = Win32Helper.FindMainWindowByPid(pid);
                }
                hwnd = rt.HWND; title = rt.WindowTitle; visible = !rt.Headless;
            }
            if (visible && hwnd != IntPtr.Zero && !string.IsNullOrEmpty(title)) Win32Helper.SetWindowTitle(hwnd, title);
            if (_store.TryGetAccountWithPassword(aid, out var acc))
            {
                bool mbOnly;
                lock (_mu) { mbOnly = _activeMonthlyOnly.GetValueOrDefault(aid); }
                var cfg = _store.GetSettings();
                var pend = mbOnly ? new List<string>() : GiftCodeHelper.PendingCodesForAccount(cfg.GiftCodes, acc, cfg.SkipAlreadyHandled);
                _hub.Send(aid, "config_sync", new { pending_codes = pend, open_monthly_box_only = mbOnly, settings = cfg });
            }
            AddLog("info", aid, user, "Client đã kết nối IPC");
            NotifyUI();
        }

        private void OnTelemetry(string aid, TelemetryPayload t)
        {
            lock (_mu)
            {
                if (!_desiredRun.GetValueOrDefault(aid) || !_runtimes.TryGetValue(aid, out var rt) || !rt.Running) return;
                rt.Connected = true; rt.CharID = t.CharID; rt.CharName = t.CharName; rt.Gender = t.Gender;
                rt.MapID = t.MapID; rt.MapName = t.MapName; rt.ZoneID = t.ZoneID; rt.CX = t.CX; rt.CY = t.CY;
                rt.HP = t.HP; rt.HPMax = t.HPMax; rt.BagUsed = t.BagUsed; rt.BagMax = t.BagMax; rt.BagFree = t.BagFree;
                rt.GemsGreen = t.GemsGreen; rt.GemsPink = t.GemsPink; rt.MonthlyBoxCount = t.MonthlyBoxCount; rt.HasGemsSnapshot = true;
                rt.CurrentCode = t.CurrentCode; rt.DoneCodes = t.DoneCodes;
                if (t.TotalCodes > 0) rt.TotalCodes = t.TotalCodes;
                rt.FSMState = t.FSMState;
                if (!string.IsNullOrWhiteSpace(t.StatusText)) rt.StatusText = t.StatusText;
                rt.Paused = t.Paused; rt.BlackScreen = t.BlackScreen;
                if (!string.IsNullOrWhiteSpace(t.ActiveProxy)) rt.ActiveProxy = t.ActiveProxy;
                rt.LastHeartbeat = AppConstants.NowMs();
            }
            NotifyUI();
        }

        private void OnCodeResult(string aid, CodeResultPayload r)
        {
            var (acc, ok) = _store.RecordCodeResult(aid, r.CharID, r.CharName, r.Code, r.Status, r.Message, r.BagDelta, r.BagFree);
            string norm = GiftCodeHelper.NormalizeGiftCodeStatus(r.Status);
            string lvl = norm == AppConstants.CodeStatusOK ? "ok" : norm == AppConstants.CodeStatusUsed ? "warn" : "err";
            string msg = $"Code [{r.Code}] -> {norm.ToUpperInvariant()}";
            if (!string.IsNullOrWhiteSpace(r.Message)) msg += " · " + r.Message.Trim();
            if (r.BagDelta > 0) msg += $" (+{r.BagDelta} vật phẩm)";
            AddLog(lvl, aid, ok ? acc.Username : aid, msg);
            NotifyUI();
        }

        private void OnMonthlyBoxResult(string aid, MonthlyBoxResultPayload r)
        {
            var (acc, ok) = _store.RecordMonthlyBoxResult(aid, r);
            lock (_mu)
            {
                _batchMonthlyDoneIds.Add(aid);
                if (_runtimes.TryGetValue(aid, out var rt))
                {
                    rt.GemsGreen = r.GemsGreen; rt.GemsPink = r.GemsPink; rt.MonthlyBoxCount = r.Remaining; rt.HasGemsSnapshot = true;
                }
            }
            string lvl = r.Opened > 0 ? "ok" : "info";
            AddLog(lvl, aid, ok ? acc.Username : aid, string.IsNullOrWhiteSpace(r.Message)
                ? $"Hòm Nạp ĐT: mở {r.Opened} (+{r.PinkGain} Hồng) · Kho {r.GemsGreen} X / {r.GemsPink} H"
                : r.Message);
            NotifyUI();
        }

        private void OnAccountDone(string aid, AccountDonePayload d)
        {
            string note = string.IsNullOrWhiteSpace(d.Reason) ? $"Xong: {d.OkCount} OK · {d.UsedCount} Đã dùng · {d.FailCount} Lỗi" : d.Reason.Trim();
            _store.MarkAccountDone(aid, d.CharID, d.CharName, d.BagFull, d.BagFree, note, d.GemsGreen, d.GemsPink, d.MonthlyBoxCount);
            bool wasMonthlyOnly, batchActive;
            lock (_mu)
            {
                wasMonthlyOnly = _activeMonthlyOnly.GetValueOrDefault(aid);
                batchActive = _batchRunning;
                if (wasMonthlyOnly) _batchMonthlyDoneIds.Add(aid);
            }
            _store.TryGetAccountWithPassword(aid, out var acc);
            var cfg = _store.GetSettings();
            if (!wasMonthlyOnly && d.FailCount > 0 && acc != null && GiftCodeHelper.PendingCodesForAccount(cfg.GiftCodes, acc, cfg.SkipAlreadyHandled).Count > 0)
            {
                lock (_mu) { _batchFailRounds[aid] = _batchFailRounds.GetValueOrDefault(aid) + 1; _batchCooldownUntil[aid] = AppConstants.NowMs() + 25000; }
            }
            AddLog("ok", aid, acc?.Username ?? aid, (wasMonthlyOnly ? "Hoàn tất Hòm ĐT — " : "Hoàn tất nhập mã — ") + note);
            if (cfg.AutoStopWhenDone || (wasMonthlyOnly && batchActive))
                _ = Task.Run(async () => { await Task.Delay(450); StopAccount(aid, note); });
            else
            {
                lock (_mu) { if (_runtimes.TryGetValue(aid, out var rt)) { rt.FSMState = "Done"; rt.StatusText = note; } }
                NotifyUI();
            }
        }

        private void OnEvent(string aid, EventPayload e)
        {
            _store.TryGetAccountWithPassword(aid, out var acc);
            string uname = acc?.Username ?? aid;
            lock (_mu)
            {
                if (_desiredRun.GetValueOrDefault(aid) && _runtimes.TryGetValue(aid, out var rt))
                {
                    rt.LastHeartbeat = AppConstants.NowMs();
                    if (!string.IsNullOrWhiteSpace(e.Message)) rt.StatusText = e.Message;
                    if (e.Kind == "fatal_error") rt.LastError = e.Message;
                }
            }
            if (e.Kind == "captcha_result")
            {
                string m = (e.Message ?? "").Trim().ToLowerInvariant();
                if (m == "ok" || m == "wrong") ReportCaptchaOutcome(aid, m == "ok");
                return;
            }
            if (e.Kind == "fatal_error")
            {
                lock (_mu) { _batchFailRounds[aid] = MaxBatchFailRounds; }
                _store.SetAccountStatusNote(aid, "Lỗi đăng nhập: " + e.Message);
                AddLog("err", aid, uname, "Lỗi dừng acc: " + e.Message);
                _ = Task.Run(() => StopAccount(aid, "Lỗi: " + e.Message));
            }
            else if (e.Kind == "stuck" || e.Kind == "server_maintenance") AddLog("warn", aid, uname, e.Message);
            else if (e.Kind == "drop_item") AddLog("ok", aid, uname, "🗑 " + e.Message);
            else if (!string.IsNullOrWhiteSpace(e.Message) && e.Kind != "login_heartbeat") AddLog("info", aid, uname, e.Message);
            NotifyUI();
        }

        private void OnDisconnect(string aid)
        {
            lock (_capMu) { _capFb.Remove(aid); }
            lock (_mu)
            {
                if (_runtimes.TryGetValue(aid, out var rt))
                {
                    rt.Connected = false;
                    if (!_desiredRun.GetValueOrDefault(aid)) rt.Running = false;
                }
            }
            NotifyUI();
        }
    }
}
