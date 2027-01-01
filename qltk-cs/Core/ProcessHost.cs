using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ModX.AutoNhapCode.Models;

namespace ModX.AutoNhapCode.Core
{
    public static class Win32Helper
    {
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowTextW(IntPtr hWnd, string text);
        [DllImport("user32.dll")] private static extern bool MoveWindow(IntPtr hWnd, int x, int y, int w, int h, bool repaint);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, out RECT pvParam, uint fWinIni);

        public static bool IsProcessAlive(int pid)
        {
            if (pid <= 0) return false;
            try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
            catch { return false; }
        }

        public static int GetProcessMemoryMB(int pid)
        {
            if (pid <= 0) return 0;
            try { using var p = Process.GetProcessById(pid); return (int)(p.WorkingSet64 / (1024 * 1024)); }
            catch { return 0; }
        }

        public static void KillProcess(int pid)
        {
            if (pid <= 0) return;
            try { using var p = Process.GetProcessById(pid); if (!p.HasExited) p.Kill(entireProcessTree: true); }
            catch { }
        }

        public static IntPtr FindMainWindowByPid(int targetPid)
        {
            if (targetPid <= 0) return IntPtr.Zero;
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h)) return true;
                GetWindowThreadProcessId(h, out uint pid);
                if (pid == (uint)targetPid) { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public static void SetWindowTitle(IntPtr hwnd, string title)
        {
            if (hwnd != IntPtr.Zero && !string.IsNullOrEmpty(title))
                try { SetWindowTextW(hwnd, title); } catch { }
        }

        public static void ResizeWindow(IntPtr hwnd, int w, int h)
        {
            if (hwnd == IntPtr.Zero || w < 120 || h < 90) return;
            if (GetWindowRect(hwnd, out var r)) MoveWindow(hwnd, r.Left, r.Top, w, h, true);
        }

        public static void ArrangeGrid(IReadOnlyList<IntPtr> hwnds, int winW, int winH)
        {
            if (hwnds == null || hwnds.Count == 0) return;
            if (winW < 180) winW = 380;
            if (winH < 120) winH = 240;
            RECT area = new RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };
            SystemParametersInfoW(0x0030, 0, out area, 0);
            int workW = Math.Max(400, area.Right - area.Left);
            int workH = Math.Max(300, area.Bottom - area.Top);
            int cols = Math.Max(1, workW / winW);
            for (int i = 0; i < hwnds.Count; i++)
            {
                int col = i % cols;
                int row = i / cols;
                int x = area.Left + col * winW;
                int y = area.Top + (row * winH) % Math.Max(winH, workH - winH + 1);
                MoveWindow(hwnds[i], x, y, winW, winH, true);
            }
        }
    }

    /// <summary>
    /// Quản lý tiến trình Rust Win32 IOCP duy nhất (game\nro-swarm.exe) — đọc cạn STDOUT tới EOF trước WaitForExit.
    /// </summary>
    public sealed class SwarmDaemon : IDisposable
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private readonly object _mu = new object();
        private Process _proc;
        private StreamWriter _stdin;
        private int _pid;
        private bool _running;
        private readonly Action<string, string> _onExit;
        private readonly Action<string> _onCrash;

        public SwarmDaemon(Action<string, string> onExit, Action<string> onCrash)
        {
            _onExit = onExit;
            _onCrash = onCrash;
        }

        public int Pid { get { lock (_mu) { return _running ? _pid : 0; } } }
        public bool IsAlive { get { lock (_mu) { return _running && _pid > 0 && Win32Helper.IsProcessAlive(_pid); } } }

        public (string exe, string res) ResolveBinary(string gameExePath, string baseDir)
        {
            string relDir = Path.GetDirectoryName(gameExePath ?? @"game\NroClient250.exe") ?? "game";
            string dir = Path.IsPathRooted(relDir) ? relDir : Path.Combine(baseDir, relDir);
            string exe = Path.Combine(dir, "nro-swarm.exe");
            if (!File.Exists(exe)) throw new FileNotFoundException($"Không tìm thấy {exe}");
            string res = Path.Combine(dir, "assets", "files", "res");
            return (exe, res);
        }

        public int EnsureStarted(string gameExePath, string baseDir)
        {
            TaskCompletionSource<bool> readyTcs = null;
            int myPid;
            lock (_mu)
            {
                if (_running && _pid > 0 && Win32Helper.IsProcessAlive(_pid) && _stdin != null)
                    return _pid;

                var (exe, res) = ResolveBinary(gameExePath, baseDir);
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    WorkingDirectory = Path.GetDirectoryName(exe),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    StandardInputEncoding = Utf8NoBom,
                    StandardOutputEncoding = Utf8NoBom
                };
                psi.ArgumentList.Add("--daemon");
                psi.ArgumentList.Add("--assets");
                psi.ArgumentList.Add(res);

                var p = Process.Start(psi) ?? throw new InvalidOperationException("Lỗi khởi chạy nro-swarm.exe");
                _proc = p;
                _stdin = p.StandardInput;
                _stdin.AutoFlush = true;
                _pid = p.Id;
                _running = true;
                myPid = _pid;
                readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                // Đọc cạn STDOUT tới EOF trước khi gọi WaitForExit trong đúng 1 task (0% rơi sự kiện cuối)
                _ = Task.Run(async () =>
                {
                    try
                    {
                        string line;
                        while ((line = await p.StandardOutput.ReadLineAsync()) != null)
                        {
                            line = line.Trim();
                            if (line.Length == 0) continue;
                            try
                            {
                                using var doc = JsonDocument.Parse(line);
                                var root = doc.RootElement;
                                string ev = root.TryGetProperty("ev", out var e) ? (e.GetString() ?? "") : "";
                                if (ev == "ready") readyTcs.TrySetResult(true);
                                else if (ev == "stopped")
                                {
                                    string aid = root.TryGetProperty("account_id", out var a) ? (a.GetString() ?? "") : "";
                                    string reason = root.TryGetProperty("reason", out var r) ? (r.GetString() ?? "") : "";
                                    if (!string.IsNullOrEmpty(aid)) _onExit?.Invoke(aid, reason);
                                }
                            }
                            catch { }
                        }
                    }
                    catch { }
                    finally
                    {
                        try { p.WaitForExit(3000); } catch { }
                        bool wasMine;
                        lock (_mu)
                        {
                            wasMine = _pid == myPid && _running;
                            if (_pid == myPid) { _running = false; _pid = 0; _stdin = null; _proc = null; }
                        }
                        if (wasMine) _onCrash?.Invoke("nro-swarm kết thúc bất thường");
                        try { p.Dispose(); } catch { }
                    }
                });
            }
            readyTcs.Task.Wait(3000);
            return myPid;
        }

        public int StartSession(string gameExePath, string baseDir, object reqObj)
        {
            int pid = EnsureStarted(gameExePath, baseDir);
            string json = JsonSerializer.Serialize(reqObj);
            lock (_mu)
            {
                if (!_running || _stdin == null) throw new InvalidOperationException("nro-swarm chưa sẵn sàng");
                _stdin.WriteLine(json);
                _stdin.Flush();
            }
            return pid;
        }

        public void StopSession(string accountId)
        {
            lock (_mu)
            {
                if (!_running || _stdin == null) return;
                try { _stdin.WriteLine(JsonSerializer.Serialize(new { op = "stop", account_id = accountId })); _stdin.Flush(); }
                catch { }
            }
        }

        public void Dispose()
        {
            StreamWriter stdin;
            int pid;
            lock (_mu)
            {
                stdin = _stdin; pid = _pid;
                _running = false; _stdin = null; _pid = 0;
            }
            if (stdin != null)
            {
                try { stdin.WriteLine("{\"op\":\"shutdown\"}"); stdin.Flush(); stdin.Close(); } catch { }
            }
            if (pid > 0)
            {
                for (int i = 0; i < 20 && Win32Helper.IsProcessAlive(pid); i++) Thread.Sleep(50);
                if (Win32Helper.IsProcessAlive(pid)) Win32Helper.KillProcess(pid);
            }
        }
    }

    public static class ClientLauncher
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static (int pid, IntPtr hwnd, string title) StartVisibleGame(
            string baseDir, string runtimeDir, Account acc, ServerConfig sv,
            List<string> pendingCodes, Settings cfg, string proxyStr, string proxyType,
            int socketPort, string displayAlias, bool openMonthlyBoxOnly = false)
        {
            string exePath = cfg.GameExePath ?? @"game\nro-client.exe";
            if (!Path.IsPathRooted(exePath)) exePath = Path.Combine(baseDir, exePath);
            if (!File.Exists(exePath))
            {
                string rustCand = Path.Combine(baseDir, "game", "nro-client.exe");
                if (File.Exists(rustCand)) exePath = rustCand;
                else throw new FileNotFoundException($"Không tìm thấy file game: {exePath}");
            }

            string titleName = cfg.PrivacyMode ? (string.IsNullOrWhiteSpace(displayAlias) ? "Acc ***" : displayAlias) : acc.Username;
            string title = $"MODX-CODE | {titleName} | {sv.Name}";
            string eco = cfg.BlackScreen ? "blackout" : (cfg.EcoMode ?? "full").ToLowerInvariant();
            int w = cfg.WindowWidth > 0 ? cfg.WindowWidth : 420;
            int h = cfg.WindowHeight > 0 ? cfg.WindowHeight : 280;
            bool isRustClient = Path.GetFileName(exePath).Equals("nro-client.exe", StringComparison.OrdinalIgnoreCase);

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath),
                UseShellExecute = false,
                RedirectStandardInput = true,
                StandardInputEncoding = Utf8NoBom
            };
            psi.ArgumentList.Add("--stdin-launch");

            string launchJson;
            if (isRustClient)
            {
                psi.ArgumentList.Add("--width"); psi.ArgumentList.Add(w.ToString());
                psi.ArgumentList.Add("--height"); psi.ArgumentList.Add(h.ToString());
                psi.ArgumentList.Add("--eco"); psi.ArgumentList.Add(eco);
                launchJson = JsonSerializer.Serialize(new
                {
                    account_id = acc.ID,
                    username = acc.Username,
                    password = acc.Password,
                    server = acc.Server,
                    server_name = sv.Name,
                    host = sv.Host,
                    port = sv.Port,
                    proxy = ProxyEngine.FormatProxyUri(proxyStr, proxyType),
                    hub_port = socketPort,
                    window_title = title,
                    privacy_mode = cfg.PrivacyMode,
                    eco_mode = eco,
                    black_screen = cfg.BlackScreen,
                    game_speed = cfg.GameSpeed > 0 ? cfg.GameSpeed : 2.0,
                    fps_limit = cfg.FpsLimit > 0 ? cfg.FpsLimit : 24,
                    char_speed = cfg.CharSpeed > 0 ? cfg.CharSpeed : 9,
                    pending_codes = pendingCodes,
                    open_monthly_box_only = openMonthlyBoxOnly,
                    settings = cfg
                });
            }
            else
            {
                Directory.CreateDirectory(runtimeDir);
                string safeId = new string(acc.ID.ToCharArray().Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_').ToArray());
                string profilePath = Path.Combine(runtimeDir, $"profile_{safeId}.json");
                File.WriteAllText(profilePath, JsonSerializer.Serialize(new
                {
                    server = acc.Server,
                    pending_codes = pendingCodes,
                    settings = cfg
                }), Utf8NoBom);
                launchJson = JsonSerializer.Serialize(new
                {
                    accountId = acc.ID,
                    username = acc.Username,
                    password = acc.Password,
                    serverHost = sv.Host,
                    serverPort = sv.Port,
                    ipcPort = socketPort,
                    proxy = ProxyEngine.FormatProxyUri(proxyStr, proxyType),
                    windowW = w,
                    windowH = h,
                    title,
                    ecoMode = eco,
                    fps = cfg.FpsLimit > 0 ? cfg.FpsLimit : 24,
                    maskCreds = cfg.PrivacyMode,
                    extra = new Dictionary<string, string>
                    {
                        ["customIpc"] = "1",
                        ["profileFile"] = profilePath,
                        ["server"] = acc.Server
                    }
                });
            }

            var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Lỗi mở {Path.GetFileName(exePath)}");
            proc.StandardInput.WriteLine(launchJson);
            proc.StandardInput.Flush();
            proc.StandardInput.Close();

            int pid = proc.Id;
            IntPtr hwnd = IntPtr.Zero;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 1800)
            {
                hwnd = Win32Helper.FindMainWindowByPid(pid);
                if (hwnd != IntPtr.Zero) { Win32Helper.SetWindowTitle(hwnd, title); break; }
                Thread.Sleep(100);
            }
            return (pid, hwnd, title);
        }
    }
}
