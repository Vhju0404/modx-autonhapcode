using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ModX.AutoNhapCode.Models;

namespace ModX.AutoNhapCode.Core
{
    public sealed partial class BotManager
    {
        private void OnSwarmSessionStopped(string aid, string reason)
        {
            bool wasDesired;
            lock (_mu)
            {
                wasDesired = _desiredRun.GetValueOrDefault(aid);
                _desiredRun[aid] = false;
                if (_runtimes.TryGetValue(aid, out var rt) && rt.Headless)
                {
                    rt.Running = false; rt.Connected = false; rt.PID = 0;
                    if (!string.IsNullOrWhiteSpace(reason)) rt.StatusText = reason;
                }
                bool okDone = (reason ?? "").TrimStart().StartsWith("Completed(", StringComparison.Ordinal);
                bool fatal = (reason ?? "").TrimStart().StartsWith("FatalAuth(", StringComparison.Ordinal);
                if (fatal) _batchFailRounds[aid] = MaxBatchFailRounds;
                else if (wasDesired && !okDone)
                {
                    _batchFailRounds[aid] = _batchFailRounds.GetValueOrDefault(aid) + 1;
                    _batchCooldownUntil[aid] = Math.Max(_batchCooldownUntil.GetValueOrDefault(aid), AppConstants.NowMs() + 12000);
                }
            }
            if ((reason ?? "").TrimStart().StartsWith("FatalAuth(", StringComparison.Ordinal))
                _store.SetAccountStatusNote(aid, "Lỗi đăng nhập: " + reason);
            if (wasDesired && !string.IsNullOrWhiteSpace(reason))
            {
                _store.TryGetAccountWithPassword(aid, out var acc);
                AddLog("warn", aid, acc?.Username ?? aid, "Phiên ẩn dừng: " + reason);
            }
            NotifyUI();
        }

        private void OnSwarmCrash(string reason)
        {
            int affected = 0;
            lock (_mu)
            {
                foreach (var kv in _runtimes)
                {
                    if (kv.Value.Running && kv.Value.Headless)
                    {
                        kv.Value.Running = false; kv.Value.Connected = false; kv.Value.PID = 0;
                        kv.Value.StatusText = reason;
                        _desiredRun[kv.Key] = false;
                        affected++;
                    }
                }
            }
            if (affected > 0) { AddLog("err", "", "", $"{reason} (ảnh hưởng {affected} acc ẩn)"); NotifyUI(); }
        }

        private void OnCaptcha(string aid, CaptchaPayload req)
        {
            if (!_store.TryGetAccountWithPassword(aid, out var acc)) return;
            var cfg = _store.GetSettings();
            if (!cfg.CaptchaAutoSolve) return;

            string newSha = CaptchaService.Sha256Base64Bytes(req.ImageB64);
            PendingFb stale = null;
            lock (_capMu)
            {
                if (_capFb.TryGetValue(aid, out var prev))
                {
                    if ((DateTime.UtcNow - prev.SolvedAt).TotalSeconds > 45) _capFb.Remove(aid);
                    else if (!string.IsNullOrEmpty(newSha) && prev.SampleID != newSha) { stale = prev; _capFb.Remove(aid); }
                }
            }
            if (stale != null) _ = CaptchaService.SendFeedbackAsync(stale.ApiUrl, stale.ApiKey, stale.SampleID, false, stale.Predicted, stale.ImageB64);

            string apiKey = (cfg.CaptchaAPIKey ?? "").Trim();
            string apiUrl = CaptchaService.EffectiveUrl(cfg.CaptchaURL);
            if (apiKey.Length == 0 && apiUrl.Equals(CaptchaService.DefaultApiUrl, StringComparison.OrdinalIgnoreCase))
            {
                bool warn = false;
                lock (_capMu)
                {
                    if (!_capLastWarn.TryGetValue(aid, out var lw) || (DateTime.UtcNow - lw).TotalSeconds >= 15)
                    { _capLastWarn[aid] = DateTime.UtcNow; warn = true; }
                }
                if (warn) AddLog("warn", aid, acc.Username, "Gặp Captcha nhưng chưa nhập API Key Captcha ở tab Cài Đặt!");
                _hub.Send(aid, "captcha_answer", new { request_id = req.RequestID, error = "Chưa nhập API Key Captcha" });
                return;
            }

            string imgHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(req.ImageB64 ?? ""))).Substring(0, 16);
            int waitMs = 0;
            lock (_capMu)
            {
                if (!string.IsNullOrEmpty(req.RequestID) && _capLastReq.GetValueOrDefault(aid) == req.RequestID) return;
                if (_capInFlight.Contains(aid)) { _capPending[aid] = req; return; }
                double elMs = _capLastAt.TryGetValue(aid, out var la) ? (DateTime.UtcNow - la).TotalMilliseconds : 99999;
                bool same = imgHash == _capLastImgHash.GetValueOrDefault(aid);
                if (same && elMs < 3500) return;
                if (!same && elMs < 350) waitMs = (int)(350 - elMs);
                _capInFlight.Add(aid); _capLastAt[aid] = DateTime.UtcNow; _capLastReq[aid] = req.RequestID; _capLastImgHash[aid] = imgHash;
                _capPending.Remove(aid);
            }
            _ = Task.Run(() => RunCaptchaWorkerAsync(aid, acc.Username, apiUrl, apiKey, req, waitMs));
        }

        private async Task RunCaptchaWorkerAsync(string aid, string uname, string apiUrl, string apiKey, CaptchaPayload req, int waitMs)
        {
            while (!_cts.IsCancellationRequested)
            {
                if (waitMs > 0) { try { await Task.Delay(waitMs, _cts.Token); } catch { break; } waitMs = 0; }
                var res = await CaptchaService.SolveBase64Async(apiUrl, apiKey, req.ImageB64, _cts.Token);
                CaptchaPayload next = null;
                bool hasNext = false;
                lock (_capMu)
                {
                    if (_capPending.TryGetValue(aid, out next))
                    {
                        hasNext = true; _capPending.Remove(aid);
                        _capLastAt[aid] = DateTime.UtcNow; _capLastReq[aid] = next.RequestID;
                    }
                    else _capInFlight.Remove(aid);
                }
                if (!string.IsNullOrEmpty(res.Error))
                {
                    AddLog("warn", aid, uname, $"Giải Captcha lỗi ({res.LatencyMs}ms): {res.Error}");
                    _hub.Send(aid, "captcha_answer", new { request_id = req.RequestID, error = res.Error });
                }
                else if (!hasNext)
                {
                    if (CaptchaService.IsValidSampleId(res.SampleID) && apiKey.Length > 0)
                        lock (_capMu) { _capFb[aid] = new PendingFb { SampleID = res.SampleID, Predicted = res.Answer, ImageB64 = req.ImageB64, ApiUrl = apiUrl, ApiKey = apiKey, SolvedAt = DateTime.UtcNow }; }
                    AddLog("ok", aid, uname, $"Đã giải Captcha: {res.Answer} ({res.LatencyMs}ms)");
                    _hub.Send(aid, "captcha_answer", new { request_id = req.RequestID, answer = res.Answer });
                }
                if (!hasNext) return;
                req = next; waitMs = 150;
            }
            lock (_capMu) { _capInFlight.Remove(aid); _capPending.Remove(aid); }
        }

        private void ReportCaptchaOutcome(string aid, bool ok)
        {
            PendingFb cur = null;
            lock (_capMu)
            {
                if (_capFb.TryGetValue(aid, out var e))
                {
                    _capFb.Remove(aid);
                    if ((DateTime.UtcNow - e.SolvedAt).TotalSeconds <= 45) cur = e;
                }
            }
            if (cur != null) _ = CaptchaService.SendFeedbackAsync(cur.ApiUrl, cur.ApiKey, cur.SampleID, ok, cur.Predicted, cur.ImageB64);
        }

        private async Task SupervisorLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(3000, ct); } catch { return; }
                var cfg = _store.GetSettings();
                long lagMs = cfg.CheckLagSec * 1000L;
                long now = AppConstants.NowMs();
                var dead = new List<string>();
                var stuck = new List<string>();
                bool changed = false;
                lock (_mu)
                {
                    foreach (var kv in _runtimes)
                    {
                        var rt = kv.Value;
                        if (!rt.Running) continue;
                        if (rt.Headless)
                        {
                            if (!_swarm.IsAlive) { dead.Add(kv.Key); continue; }
                            if (!rt.Connected && now - rt.StartedAt > 25000) { stuck.Add(kv.Key); continue; }
                        }
                        else
                        {
                            if (rt.PID > 0 && !Win32Helper.IsProcessAlive(rt.PID)) { dead.Add(kv.Key); continue; }
                            if (rt.PID > 0)
                            {
                                int ram = Win32Helper.GetProcessMemoryMB(rt.PID);
                                if (ram != rt.RamMB) { rt.RamMB = ram; changed = true; }
                                if (rt.HWND == IntPtr.Zero)
                                {
                                    rt.HWND = Win32Helper.FindMainWindowByPid(rt.PID);
                                    if (rt.HWND != IntPtr.Zero && !string.IsNullOrEmpty(rt.WindowTitle))
                                        Win32Helper.SetWindowTitle(rt.HWND, rt.WindowTitle);
                                }
                            }
                        }
                        if (lagMs > 0 && rt.LastHeartbeat > 0 && now - rt.LastHeartbeat > lagMs) stuck.Add(kv.Key);
                    }
                }
                foreach (var id in dead) StopAccount(id, "Tiến trình đã thoát");
                foreach (var id in stuck)
                {
                    _store.TryGetAccountWithPassword(id, out var acc);
                    AddLog("warn", id, acc?.Username ?? id, $"Không có nhịp phản hồi quá {cfg.CheckLagSec}s — tự tắt");
                    StopAccount(id, "Timeout không phản hồi");
                }
                if (changed) NotifyUI();
            }
        }

        private async Task BatchLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(1200, ct); } catch { return; }
                bool running, headless, monthlyOnly;
                HashSet<string> scopeIds = null;
                HashSet<string> monthlyDone = null;
                string scopeLabel = "";
                var runningMap = new HashSet<string>();
                var runningByIP = new Dictionary<string, int>();
                var cooldown = new Dictionary<string, long>();
                var failRounds = new Dictionary<string, int>();
                var cfg = _store.GetSettings();
                var accs = _store.GetAccounts();
                var accById = accs.ToDictionary(a => a.ID);

                lock (_mu)
                {
                    running = _batchRunning; headless = _batchHeadless; monthlyOnly = _batchMonthlyBoxOnly;
                    scopeIds = _batchScopeIds != null ? new HashSet<string>(_batchScopeIds, StringComparer.Ordinal) : null;
                    monthlyDone = monthlyOnly ? new HashSet<string>(_batchMonthlyDoneIds, StringComparer.Ordinal) : null;
                    scopeLabel = _batchScopeLabel ?? "";
                    foreach (var kv in _runtimes)
                    {
                        if (!kv.Value.Running) continue;
                        runningMap.Add(kv.Key);
                        if (accById.TryGetValue(kv.Key, out var a))
                        {
                            string bkt = IpBucketForBatch(a, cfg);
                            runningByIP[bkt] = runningByIP.GetValueOrDefault(bkt) + 1;
                        }
                    }
                    foreach (var kv in _batchCooldownUntil) cooldown[kv.Key] = kv.Value;
                    foreach (var kv in _batchFailRounds) failRounds[kv.Key] = kv.Value;
                }
                if (!running) continue;

                long now = AppConstants.NowMs();
                int maxPerIP = cfg.MaxAccPerProxy > 0 ? cfg.MaxAccPerProxy : 5;
                int homeCap = Math.Min(MaxHomeConcurrent, maxPerIP);
                var nextIds = new List<string>();
                var queuedByIP = new Dictionary<string, int>();
                int pendingTotal = 0;

                foreach (var a in accs)
                {
                    if (!IsAccountInBatchScope(a, scopeIds)) continue;
                    if (monthlyOnly)
                    {
                        if (monthlyDone.Contains(a.ID)) continue;
                    }
                    else
                    {
                        if (GiftCodeHelper.PendingCodesForAccount(cfg.GiftCodes, a, cfg.SkipAlreadyHandled).Count == 0) continue;
                    }
                    if (failRounds.GetValueOrDefault(a.ID) >= MaxBatchFailRounds) continue;
                    pendingTotal++;
                    if (runningMap.Contains(a.ID)) continue;
                    if (cooldown.GetValueOrDefault(a.ID) > now) continue;
                    if (runningMap.Count + nextIds.Count >= cfg.MaxTabs) continue;
                    string bkt = IpBucketForBatch(a, cfg);
                    if (bkt == "home" && runningByIP.GetValueOrDefault(bkt) + queuedByIP.GetValueOrDefault(bkt) >= homeCap) continue;
                    if (bkt != "home" && !bkt.StartsWith("sticky:") && runningByIP.GetValueOrDefault(bkt) + queuedByIP.GetValueOrDefault(bkt) >= maxPerIP) continue;
                    queuedByIP[bkt] = queuedByIP.GetValueOrDefault(bkt) + 1;
                    nextIds.Add(a.ID);
                }

                if (pendingTotal == 0 && runningMap.Count == 0)
                {
                    lock (_mu) { _batchRunning = false; _batchMonthlyBoxOnly = false; _batchScopeIds = null; _batchScopeLabel = ""; _batchMonthlyDoneIds.Clear(); }
                    var sum = GetSummary();
                    string tag = string.IsNullOrWhiteSpace(scopeLabel) ? "" : $" [{scopeLabel}]";
                    string doneMsg = monthlyOnly
                        ? $"Hoàn tất Mở Hòm Nạp ĐT{tag}: đã mở {sum.TotalMonthlyBoxOpened} hộp (+{sum.TotalMonthlyPinkGain:N0} Hồng) · Tổng kho: {sum.TotalGemsGreen:N0} Ngọc Xanh · {sum.TotalGemsPink:N0} Hồng Ngọc ({sum.GemsScannedAccounts}/{sum.TotalAccounts} acc)"
                        : $"Hoàn tất Batch Nhập Code{tag}: {sum.TotalCodesOK} OK · {sum.TotalCodesUsed} Đã dùng · {sum.TotalCodesFail} Lỗi ({sum.DoneAccounts}/{sum.TotalAccounts} acc xong)";
                    AddLog("ok", "", "", doneMsg);
                    if (cfg.TelegramEnabled && !string.IsNullOrEmpty(cfg.TelegramToken) && !string.IsNullOrEmpty(cfg.TelegramChatID))
                        _ = Task.Run(() => TelegramNotifier.SendAsync(cfg.TelegramToken, cfg.TelegramChatID, "DONE", monthlyOnly ? "Mở Hòm Nạp ĐT hoàn tất" : "Auto Nhập Code hoàn tất", doneMsg));
                    NotifyUI();
                    continue;
                }

                for (int i = 0; i < nextIds.Count; i++)
                {
                    bool still; lock (_mu) { still = _batchRunning; }
                    if (!still || ct.IsCancellationRequested) break;
                    try { await StartAccountAsync(nextIds[i], headless, monthlyOnly); }
                    catch (Exception ex) { AddLog("warn", nextIds[i], "", "Bỏ qua trong batch: " + ex.Message); }
                    if (i + 1 < nextIds.Count) { try { await Task.Delay(cfg.StaggerMs, ct); } catch { break; } }
                }
            }
        }

        public void AddLog(string level, string accountId, string username, string message)
        {
            string t = DateTime.Now.ToString("HH:mm:ss");
            lock (_mu)
            {
                _logs.Add(new LogEntry { Time = t, Level = level, AccountID = accountId, Username = username, Message = message });
                if (_logs.Count > MaxLogs) _logs.RemoveRange(0, _logs.Count - MaxLogs);
                try
                {
                    string logPath = System.IO.Path.Combine(_store.DataDir, "live.log");
                    if (System.IO.File.Exists(logPath) && new System.IO.FileInfo(logPath).Length > 512 * 1024)
                        System.IO.File.WriteAllText(logPath, "", new UTF8Encoding(false));
                    string who = string.IsNullOrEmpty(username) ? "" : $"[{username}] ";
                    System.IO.File.AppendAllText(logPath, $"[{t}] [{level.ToUpperInvariant()}] {who}{message}\r\n", new UTF8Encoding(false));
                }
                catch { }
            }
        }

        public List<LogEntry> GetLogs(int limit = 250)
        {
            lock (_mu)
            {
                int take = (limit <= 0 || limit > _logs.Count) ? _logs.Count : limit;
                var list = new List<LogEntry>(take);
                for (int i = 0; i < take; i++) list.Add(_logs[_logs.Count - 1 - i]);
                return list;
            }
        }

        public void ClearLogs() { lock (_mu) { _logs.Clear(); } NotifyUI(); }

        public List<AccountRow> GetRows()
        {
            var cfg = _store.GetSettings();
            var accs = _store.GetAccounts();
            lock (_mu)
            {
                var rows = new List<AccountRow>(accs.Count);
                foreach (var a in accs)
                {
                    var rt = _runtimes.TryGetValue(a.ID, out var cur)
                        ? cur.Clone()
                        : new AccountRuntime { AccountID = a.ID, FSMState = "Idle", StatusText = a.LastStatusNote };
                    var (app, pend, okCnt, usedCnt, failCnt) = GiftCodeHelper.SummarizeAccountCodes(cfg.GiftCodes, a, cfg.SkipAlreadyHandled);
                    rows.Add(new AccountRow { Account = a, Runtime = rt, Applicable = app, PendingCount = pend, OkCount = okCnt, UsedCount = usedCnt, FailCount = failCnt });
                }
                return rows;
            }
        }

        public DashboardSummary GetSummary()
        {
            var cfg = _store.GetSettings();
            var rows = GetRows();
            bool br, bh, bmb;
            string bLabel;
            lock (_mu) { br = _batchRunning; bh = _batchHeadless; bmb = _batchMonthlyBoxOnly; bLabel = _batchScopeLabel ?? ""; }
            var sum = new DashboardSummary
            {
                TotalAccounts = rows.Count,
                ActiveCodes = cfg.GiftCodes.Count(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Code)),
                BatchRunning = br, BatchHeadless = bh, BatchMonthlyBoxOnly = bmb, BatchScopeLabel = bLabel
            };
            foreach (var r in rows)
            {
                if (r.Runtime.Running) sum.RunningAccounts++;
                if (r.Runtime.Connected) sum.OnlineAccounts++;
                if (r.Applicable > 0 && r.PendingCount == 0) sum.DoneAccounts++;
                else if (r.Account.Enabled && r.PendingCount > 0) sum.PendingAccounts++;
                sum.TotalCodesOK += r.OkCount; sum.TotalCodesUsed += r.UsedCount; sum.TotalCodesFail += r.FailCount;

                int gGreen = r.Runtime.HasGemsSnapshot ? r.Runtime.GemsGreen : r.Account.GemsGreen;
                int gPink = r.Runtime.HasGemsSnapshot ? r.Runtime.GemsPink : r.Account.GemsPink;
                int mbRem = r.Runtime.HasGemsSnapshot ? r.Runtime.MonthlyBoxCount : r.Account.MonthlyBoxCount;
                if (r.Runtime.HasGemsSnapshot || r.Account.GemsUpdatedAt > 0) sum.GemsScannedAccounts++;
                sum.TotalGemsGreen += gGreen;
                sum.TotalGemsPink += gPink;
                sum.TotalMonthlyBoxRemain += mbRem;
                sum.TotalMonthlyBoxOpened += r.Account.MonthlyBoxOpened;
                sum.TotalMonthlyPinkGain += r.Account.MonthlyBoxPinkGain;
            }
            if (_swarm.IsAlive)
            {
                sum.SwarmRunning = true;
                sum.SwarmPID = _swarm.Pid;
                sum.SwarmRamMB = Win32Helper.GetProcessMemoryMB(sum.SwarmPID);
            }
            return sum;
        }

        public void Dispose()
        {
            StopAll();
            try { _cts.Cancel(); } catch { }
            _hub.Dispose();
            _swarm.Dispose();
            _cts.Dispose();
        }
    }
}
