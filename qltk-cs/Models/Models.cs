using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ModX.AutoNhapCode.Models
{
    public static class AppConstants
    {
        public const string AppVersion = "v1.1.0";
        public const string AppSemver = "1.1.0";
        public const int DefaultSocketPort = 20338;
        public const int DefaultWebPort = 20339;
        public const string CodeStatusPending = "pending";
        public const string CodeStatusOK = "ok";
        public const string CodeStatusUsed = "used";
        public const string CodeStatusInvalid = "invalid";
        public const string CodeStatusBagFull = "bag_full";
        public const string CodeStatusSkipped = "skipped";
        public const string CodeStatusError = "error";

        public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    public sealed class GiftCodeRule
    {
        [JsonPropertyName("code")] public string Code { get; set; } = "";
        [JsonPropertyName("servers")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string> Servers { get; set; }
        [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
        [JsonPropertyName("note")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string Note { get; set; } = "";
    }

    public sealed class CodeAttemptResult
    {
        [JsonPropertyName("code")] public string Code { get; set; } = "";
        [JsonPropertyName("status")] public string Status { get; set; } = "";
        [JsonPropertyName("message")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string Message { get; set; } = "";
        [JsonPropertyName("bag_delta")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int BagDelta { get; set; }
        [JsonPropertyName("updated_at")] public long UpdatedAt { get; set; }
    }

    public sealed class ServerConfig
    {
        [JsonPropertyName("id")] public string ID { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("host")] public string Host { get; set; } = "";
        [JsonPropertyName("port")] public int Port { get; set; }
    }

    public sealed class Account
    {
        [JsonPropertyName("id")] public string ID { get; set; } = "";
        [JsonPropertyName("tag")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string Tag { get; set; } = "";
        [JsonPropertyName("username")] public string Username { get; set; } = "";
        [JsonPropertyName("password")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string Password { get; set; } = "";
        [JsonPropertyName("password_enc")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string PasswordEnc { get; set; } = "";
        [JsonPropertyName("server")] public string Server { get; set; } = "sv1";
        [JsonPropertyName("proxy_id")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string ProxyID { get; set; } = "auto";
        [JsonPropertyName("custom_proxy")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string CustomProxy { get; set; } = "";
        [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
        [JsonPropertyName("note")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string Note { get; set; } = "";
        [JsonPropertyName("created_at")] public long CreatedAt { get; set; }

        [JsonPropertyName("char_id")] public int CharID { get; set; }
        [JsonPropertyName("char_name")] public string CharName { get; set; } = "";
        [JsonPropertyName("bag_free")] public int BagFree { get; set; }
        [JsonPropertyName("gems_green")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int GemsGreen { get; set; }
        [JsonPropertyName("gems_pink")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int GemsPink { get; set; }
        [JsonPropertyName("monthly_box_count")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int MonthlyBoxCount { get; set; }
        [JsonPropertyName("monthly_box_opened")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int MonthlyBoxOpened { get; set; }
        [JsonPropertyName("monthly_box_green_gain")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int MonthlyBoxGreenGain { get; set; }
        [JsonPropertyName("monthly_box_pink_gain")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int MonthlyBoxPinkGain { get; set; }
        [JsonPropertyName("gems_updated_at")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public long GemsUpdatedAt { get; set; }
        [JsonPropertyName("code_results")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, CodeAttemptResult> CodeResults { get; set; }
        [JsonPropertyName("all_codes_done")] public bool AllCodesDone { get; set; }
        [JsonPropertyName("bag_blocked_full")] public bool BagBlockedFull { get; set; }
        [JsonPropertyName("last_status_note")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string LastStatusNote { get; set; } = "";
        [JsonPropertyName("last_run_at")] public long LastRunAt { get; set; }
    }

    public sealed class Settings
    {
        [JsonPropertyName("socket_port")] public int SocketPort { get; set; } = AppConstants.DefaultSocketPort;
        [JsonPropertyName("web_port")] public int WebPort { get; set; } = AppConstants.DefaultWebPort;
        [JsonPropertyName("game_exe_path")] public string GameExePath { get; set; } = @"game\nro-client.exe";
        [JsonPropertyName("window_width")] public int WindowWidth { get; set; } = 420;
        [JsonPropertyName("window_height")] public int WindowHeight { get; set; } = 280;
        [JsonPropertyName("auto_arrange_windows")] public bool AutoArrangeWindows { get; set; } = true;
        [JsonPropertyName("max_tabs")] public int MaxTabs { get; set; } = 15;
        [JsonPropertyName("batch_from")] public int BatchFrom { get; set; } = 1;
        [JsonPropertyName("batch_to")] public int BatchTo { get; set; } = 0;
        [JsonPropertyName("max_acc_per_proxy")] public int MaxAccPerProxy { get; set; } = 5;
        [JsonPropertyName("auto_rotate_proxy")] public bool AutoRotateProxy { get; set; } = true;

        [JsonPropertyName("gift_codes")] public List<GiftCodeRule> GiftCodes { get; set; } = new List<GiftCodeRule>();
        [JsonPropertyName("delay_between_codes_ms")] public int DelayBetweenCodesMs { get; set; } = 1100;
        [JsonPropertyName("retry_per_code")] public int RetryPerCode { get; set; } = 2;
        [JsonPropertyName("code_reply_timeout_sec")] public int CodeReplyTimeoutSec { get; set; } = 6;
        [JsonPropertyName("auto_stop_when_done")] public bool AutoStopWhenDone { get; set; } = true;
        [JsonPropertyName("skip_already_handled")] public bool SkipAlreadyHandled { get; set; } = true;

        [JsonPropertyName("drop_item_enabled")] public bool DropItemEnabled { get; set; }
        [JsonPropertyName("drop_item_ids")] public string DropItemIDs { get; set; } = "";
        [JsonPropertyName("auto_open_monthly_box")] public bool AutoOpenMonthlyBox { get; set; }

        [JsonPropertyName("game_speed")] public double GameSpeed { get; set; } = 2.0;
        [JsonPropertyName("char_speed")] public int CharSpeed { get; set; } = 9;
        [JsonPropertyName("eco_mode")] public string EcoMode { get; set; } = "maponly";
        [JsonPropertyName("fps_limit")] public int FpsLimit { get; set; } = 20;
        [JsonPropertyName("black_screen")] public bool BlackScreen { get; set; }
        [JsonPropertyName("headless")] public bool Headless { get; set; } = true;
        [JsonPropertyName("stagger_ms")] public int StaggerMs { get; set; } = 1000;
        [JsonPropertyName("check_lag_sec")] public int CheckLagSec { get; set; } = 45;
        [JsonPropertyName("privacy_mode")] public bool PrivacyMode { get; set; }

        [JsonPropertyName("captcha_auto_solve")] public bool CaptchaAutoSolve { get; set; } = true;
        [JsonPropertyName("captcha_api_key")] public string CaptchaAPIKey { get; set; } = "";
        [JsonPropertyName("captcha_url")] public string CaptchaURL { get; set; } = "";

        [JsonPropertyName("telegram_token")] public string TelegramToken { get; set; } = "";
        [JsonPropertyName("telegram_chat_id")] public string TelegramChatID { get; set; } = "";
        [JsonPropertyName("telegram_enabled")] public bool TelegramEnabled { get; set; }
    }

    public sealed class GiftHistoryRecord
    {
        [JsonPropertyName("id")] public string ID { get; set; } = "";
        [JsonPropertyName("timestamp")] public long Timestamp { get; set; }
        [JsonPropertyName("server")] public string Server { get; set; } = "";
        [JsonPropertyName("account_id")] public string AccountID { get; set; } = "";
        [JsonPropertyName("username")] public string Username { get; set; } = "";
        [JsonPropertyName("char_id")] public int CharID { get; set; }
        [JsonPropertyName("char_name")] public string CharName { get; set; } = "";
        [JsonPropertyName("code")] public string Code { get; set; } = "";
        [JsonPropertyName("status")] public string Status { get; set; } = "";
        [JsonPropertyName("message")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string Message { get; set; } = "";
        [JsonPropertyName("bag_delta")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int BagDelta { get; set; }
    }

    public sealed class ProxyItem
    {
        [JsonPropertyName("id")] public string ID { get; set; } = "";
        [JsonPropertyName("raw")] public string Raw { get; set; } = "";
        [JsonPropertyName("type")] public string Type { get; set; } = "http";
        [JsonPropertyName("host")] public string Host { get; set; } = "";
        [JsonPropertyName("port")] public int Port { get; set; }
        [JsonPropertyName("username")] public string Username { get; set; } = "";
        [JsonPropertyName("password")] public string Password { get; set; } = "";
        [JsonPropertyName("status")] public string Status { get; set; } = "unknown";
        [JsonPropertyName("ping_ms")] public long PingMs { get; set; }
        [JsonPropertyName("last_check_at")] public long LastCheckAt { get; set; }
    }

    public sealed class AccountRuntime
    {
        public string AccountID { get; set; } = "";
        public bool Running { get; set; }
        public bool Headless { get; set; }
        public bool Connected { get; set; }
        public bool Paused { get; set; }
        public int PID { get; set; }
        public IntPtr HWND { get; set; }
        public string WindowTitle { get; set; } = "";
        public int CharID { get; set; }
        public string CharName { get; set; } = "";
        public int Gender { get; set; }
        public int MapID { get; set; }
        public string MapName { get; set; } = "";
        public int ZoneID { get; set; }
        public int CX { get; set; }
        public int CY { get; set; }
        public long HP { get; set; }
        public long HPMax { get; set; }
        public int BagUsed { get; set; }
        public int BagMax { get; set; }
        public int BagFree { get; set; }
        public int GemsGreen { get; set; }
        public int GemsPink { get; set; }
        public int MonthlyBoxCount { get; set; }
        public bool HasGemsSnapshot { get; set; }
        public string CurrentCode { get; set; } = "";
        public int DoneCodes { get; set; }
        public int TotalCodes { get; set; }
        public string FSMState { get; set; } = "Idle";
        public string StatusText { get; set; } = "";
        public string ActiveProxy { get; set; } = "";
        public int RamMB { get; set; }
        public long LastHeartbeat { get; set; }
        public long StartedAt { get; set; }
        public bool BlackScreen { get; set; }
        public string LastError { get; set; } = "";

        public AccountRuntime Clone() => (AccountRuntime)MemberwiseClone();
    }

    public sealed class AccountRow
    {
        public Account Account { get; set; }
        public AccountRuntime Runtime { get; set; }
        public int Applicable { get; set; }
        public int PendingCount { get; set; }
        public int OkCount { get; set; }
        public int UsedCount { get; set; }
        public int FailCount { get; set; }
    }

    public sealed class DashboardSummary
    {
        public int TotalAccounts { get; set; }
        public int RunningAccounts { get; set; }
        public int OnlineAccounts { get; set; }
        public int DoneAccounts { get; set; }
        public int PendingAccounts { get; set; }
        public int TotalCodesOK { get; set; }
        public int TotalCodesUsed { get; set; }
        public int TotalCodesFail { get; set; }
        public int ActiveCodes { get; set; }
        public bool BatchRunning { get; set; }
        public bool BatchHeadless { get; set; }
        public bool BatchMonthlyBoxOnly { get; set; }
        public string BatchScopeLabel { get; set; } = "";
        public long TotalGemsGreen { get; set; }
        public long TotalGemsPink { get; set; }
        public int TotalMonthlyBoxOpened { get; set; }
        public int TotalMonthlyBoxRemain { get; set; }
        public long TotalMonthlyPinkGain { get; set; }
        public int GemsScannedAccounts { get; set; }
        public bool SwarmRunning { get; set; }
        public int SwarmPID { get; set; }
        public int SwarmRamMB { get; set; }
    }

    public sealed class LogEntry
    {
        public string Time { get; set; } = "";
        public string Level { get; set; } = "info";
        public string AccountID { get; set; } = "";
        public string Username { get; set; } = "";
        public string Message { get; set; } = "";
    }

    public static class GiftCodeHelper
    {
        public static string NormalizeServerID(string raw)
        {
            string s = (raw ?? "").Trim().ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace("-", "");
            if (s.Length == 0) return "sv1";
            if (s.StartsWith("server")) s = "sv" + s.Substring(6);
            else if (s.StartsWith("vutru")) s = "sv" + s.Substring(5);
            else if (s.StartsWith("s") && s.Length >= 2 && char.IsDigit(s[1])) s = "sv" + s.Substring(1);
            if (int.TryParse(s, out int n) && n >= 1 && n <= 15) return "sv" + n;
            if (s.StartsWith("sv") && int.TryParse(s.Substring(2), out int n2) && n2 >= 1 && n2 <= 15) return "sv" + n2;
            return s;
        }

        public static string NormalizeGiftCodeStatus(string raw)
        {
            switch ((raw ?? "").Trim().ToLowerInvariant())
            {
                case AppConstants.CodeStatusOK: return AppConstants.CodeStatusOK;
                case AppConstants.CodeStatusUsed: return AppConstants.CodeStatusUsed;
                case AppConstants.CodeStatusInvalid: return AppConstants.CodeStatusInvalid;
                case AppConstants.CodeStatusBagFull: return AppConstants.CodeStatusBagFull;
                case AppConstants.CodeStatusSkipped: return AppConstants.CodeStatusSkipped;
                default: return AppConstants.CodeStatusError;
            }
        }

        public static bool IsTerminalCodeStatus(string status)
        {
            string s = (status ?? "").Trim().ToLowerInvariant();
            return s == AppConstants.CodeStatusOK
                || s == AppConstants.CodeStatusUsed
                || s == AppConstants.CodeStatusInvalid
                || s == AppConstants.CodeStatusSkipped;
        }

        public static List<GiftCodeRule> NormalizeGiftCodeRules(IEnumerable<GiftCodeRule> rules)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var outList = new List<GiftCodeRule>();
            if (rules == null) return outList;
            foreach (var r in rules)
            {
                if (r == null) continue;
                string code = (r.Code ?? "").Trim();
                if (code.Length == 0 || code.Length > 64 || !seen.Add(code)) continue;
                List<string> svs = null;
                if (r.Servers != null && r.Servers.Count > 0)
                {
                    bool all = false;
                    var svSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var tmp = new List<string>();
                    foreach (var sv in r.Servers)
                    {
                        string t = (sv ?? "").Trim().ToLowerInvariant();
                        if (t.Length == 0) continue;
                        if (t == "all" || t == "*" || t == "toanbo" || t == "tatca") { all = true; break; }
                        string norm = NormalizeServerID(t);
                        if (svSeen.Add(norm)) tmp.Add(norm);
                    }
                    if (!all && tmp.Count > 0) svs = tmp;
                }
                outList.Add(new GiftCodeRule { Code = code, Servers = svs, Enabled = r.Enabled, Note = (r.Note ?? "").Trim() });
            }
            return outList;
        }

        public static List<GiftCodeRule> ParseGiftCodeLines(string raw)
        {
            var parsed = new List<GiftCodeRule>();
            if (string.IsNullOrWhiteSpace(raw)) return parsed;
            string[] lines = raw.Replace("\r\n", "\n").Split('\n');
            foreach (var line in lines)
            {
                string s = line.Trim();
                if (s.Length == 0 || s.StartsWith("#") || s.StartsWith("//")) continue;
                string[] parts = s.Split('|');
                string code = parts[0].Trim();
                if (code.Length == 0) continue;
                List<string> svs = null;
                if (parts.Length >= 2)
                {
                    string svRaw = parts[1].Replace(';', ',').Replace('/', ',');
                    var tmp = new List<string>();
                    foreach (var tok in svRaw.Split(','))
                    {
                        string t = tok.Trim();
                        if (t.Length > 0) tmp.Add(t);
                    }
                    if (tmp.Count > 0) svs = tmp;
                }
                string note = parts.Length >= 3 ? string.Join(" | ", parts, 2, parts.Length - 2).Trim() : "";
                parsed.Add(new GiftCodeRule { Code = code, Servers = svs, Enabled = true, Note = note });
            }
            return NormalizeGiftCodeRules(parsed);
        }

        public static bool CodeAppliesToServer(GiftCodeRule rule, string serverID)
        {
            if (rule == null || !rule.Enabled || string.IsNullOrWhiteSpace(rule.Code)) return false;
            if (rule.Servers == null || rule.Servers.Count == 0) return true;
            string target = NormalizeServerID(serverID);
            foreach (var sv in rule.Servers)
                if (string.Equals(NormalizeServerID(sv), target, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static List<string> ApplicableCodesForServer(IEnumerable<GiftCodeRule> rules, string serverID)
        {
            var outList = new List<string>();
            if (rules == null) return outList;
            foreach (var r in rules)
                if (CodeAppliesToServer(r, serverID)) outList.Add(r.Code);
            return outList;
        }

        public static List<string> PendingCodesForAccount(IEnumerable<GiftCodeRule> rules, Account acc, bool skipHandled)
        {
            var app = ApplicableCodesForServer(rules, acc?.Server);
            if (!skipHandled || acc?.CodeResults == null || acc.CodeResults.Count == 0) return app;
            var outList = new List<string>(app.Count);
            foreach (var code in app)
            {
                if (acc.CodeResults.TryGetValue(code.ToLowerInvariant(), out var res) && IsTerminalCodeStatus(res?.Status))
                    continue;
                outList.Add(code);
            }
            return outList;
        }

        public static (int applicable, int pending, int okCnt, int usedCnt, int failCnt) SummarizeAccountCodes(
            IEnumerable<GiftCodeRule> rules, Account acc, bool skipHandled)
        {
            var codes = ApplicableCodesForServer(rules, acc?.Server);
            int applicable = codes.Count, pending = 0, okCnt = 0, usedCnt = 0, failCnt = 0;
            foreach (var code in codes)
            {
                if (acc?.CodeResults == null || !acc.CodeResults.TryGetValue(code.ToLowerInvariant(), out var res) || res == null)
                {
                    pending++;
                    continue;
                }
                switch (res.Status)
                {
                    case AppConstants.CodeStatusOK: okCnt++; if (!skipHandled) pending++; break;
                    case AppConstants.CodeStatusUsed: usedCnt++; if (!skipHandled) pending++; break;
                    case AppConstants.CodeStatusInvalid:
                    case AppConstants.CodeStatusSkipped: failCnt++; if (!skipHandled) pending++; break;
                    default: failCnt++; pending++; break;
                }
            }
            return (applicable, pending, okCnt, usedCnt, failCnt);
        }

        public static string NormalizeDropItemIDs(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string[] tokens = raw.Split(new[] { ',', ';', ' ', '\t', '\r', '\n', '|' }, StringSplitOptions.RemoveEmptyEntries);
            var order = new List<int>();
            var byId = new Dictionary<int, int>();
            foreach (var tok in tokens)
            {
                string t = tok.Trim();
                if (t.Length == 0) continue;
                string idPart = t;
                int minStars = 0;
                int colon = t.IndexOf(':');
                if (colon >= 0)
                {
                    idPart = t.Substring(0, colon).Trim();
                    string sp = t.Substring(colon + 1).Trim();
                    if (sp.Length > 0)
                    {
                        if (!int.TryParse(sp, out int s)) continue;
                        minStars = Math.Clamp(s, 0, 8);
                    }
                }
                if (!int.TryParse(idPart, out int id) || id < 0 || id > 32767) continue;
                if (byId.TryGetValue(id, out int prev))
                {
                    if (minStars > prev) byId[id] = minStars;
                }
                else
                {
                    order.Add(id);
                    byId[id] = minStars;
                }
            }
            if (order.Count == 0) return "";
            var parts = new List<string>(order.Count);
            foreach (int id in order)
                parts.Add(byId[id] > 0 ? $"{id}:{byId[id]}" : id.ToString());
            return string.Join(", ", parts);
        }

        public static string FormatGiftCodesText(IEnumerable<GiftCodeRule> rules)
        {
            if (rules == null) return "";
            var lines = new List<string>();
            foreach (var r in rules)
            {
                if (r == null || string.IsNullOrWhiteSpace(r.Code)) continue;
                string line = r.Code.Trim();
                if (r.Servers != null && r.Servers.Count > 0) line += " | " + string.Join(", ", r.Servers);
                if (!string.IsNullOrWhiteSpace(r.Note))
                {
                    if (r.Servers == null || r.Servers.Count == 0) line += " | all";
                    line += " | " + r.Note.Trim();
                }
                lines.Add(line);
            }
            return string.Join(Environment.NewLine, lines);
        }
    }
}
