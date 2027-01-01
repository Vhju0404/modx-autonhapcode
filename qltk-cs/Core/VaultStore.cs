using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ModX.AutoNhapCode.Models;

namespace ModX.AutoNhapCode.Core
{
    /// <summary>
    /// Kho lưu trữ bền vững 100% tương thích byte-for-byte với data/ cũ (AES-256-GCM .vault.key, enc:v1:..., UTF-8 không BOM).
    /// </summary>
    public sealed class VaultStore
    {
        private const int MaxHistoryRecords = 3000;
        private const string VaultPrefix = "enc:v1:";
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        private readonly object _mu = new object();
        private readonly string _dir;
        private readonly byte[] _vaultKey;

        private List<Account> _accounts = new List<Account>();
        private Settings _settings = new Settings();
        private List<ProxyItem> _proxies = new List<ProxyItem>();
        private List<ServerConfig> _servers = DefaultOfficialServers();
        private List<GiftHistoryRecord> _history = new List<GiftHistoryRecord>();

        public string DataDir => _dir;

        public VaultStore(string dir)
        {
            _dir = dir;
            Directory.CreateDirectory(_dir);
            _vaultKey = LoadOrCreateVaultKey(Path.Combine(_dir, ".vault.key"));
            LoadAll();
        }

        public static List<ServerConfig> DefaultOfficialServers() => new List<ServerConfig>
        {
            new ServerConfig { ID = "sv1", Name = "Vũ trụ 1", Host = "dragon1.teamobi.com", Port = 14445 },
            new ServerConfig { ID = "sv2", Name = "Vũ trụ 2", Host = "dragon2.teamobi.com", Port = 14445 },
            new ServerConfig { ID = "sv3", Name = "Vũ trụ 3", Host = "dragon3.teamobi.com", Port = 14445 },
            new ServerConfig { ID = "sv4", Name = "Vũ trụ 4", Host = "dragon4.teamobi.com", Port = 14445 },
            new ServerConfig { ID = "sv5", Name = "Vũ trụ 5", Host = "dragon5.teamobi.com", Port = 14445 },
            new ServerConfig { ID = "sv6", Name = "Vũ trụ 6", Host = "dragon6.teamobi.com", Port = 14445 },
            new ServerConfig { ID = "sv7", Name = "Vũ trụ 7", Host = "dragon7.teamobi.com", Port = 14445 },
            new ServerConfig { ID = "sv8", Name = "Vũ trụ 8", Host = "dragon10.teamobi.com", Port = 14446 },
            new ServerConfig { ID = "sv9", Name = "Vũ trụ 9", Host = "dragon10.teamobi.com", Port = 14447 },
            new ServerConfig { ID = "sv10", Name = "Vũ trụ 10", Host = "dragon10.teamobi.com", Port = 14445 },
            new ServerConfig { ID = "sv11", Name = "Vũ trụ 11", Host = "dragon11.teamobi.com", Port = 14445 },
            new ServerConfig { ID = "sv12", Name = "Vũ trụ 12", Host = "dragon12.teamobi.com", Port = 14445 },
            new ServerConfig { ID = "sv13", Name = "Vũ trụ 13", Host = "dragon13.teamobi.com", Port = 14446 },
            new ServerConfig { ID = "sv14", Name = "Vũ trụ 14", Host = "dragon14.teamobi.com", Port = 18001 },
            new ServerConfig { ID = "sv15", Name = "Vũ trụ 15", Host = "dragon15.teamobi.com", Port = 14445 },
            new ServerConfig { ID = "super1", Name = "Super 1", Host = "dragon11.teamobi.com", Port = 14446 },
            new ServerConfig { ID = "super2", Name = "Super 2", Host = "dragonsuper.teamobi.com", Port = 17001 },
            new ServerConfig { ID = "super3", Name = "Super 3", Host = "dragonsuper3.teamobi.com", Port = 17001 },
            new ServerConfig { ID = "vip2", Name = "VIP 2", Host = "dragon11.teamobi.com", Port = 18001 },
            new ServerConfig { ID = "u1", Name = "Universe 1", Host = "dragon.indonaga.com", Port = 14445 },
            new ServerConfig { ID = "naga", Name = "Naga", Host = "dragon.indonaga.com", Port = 14446 },
        };

        private static byte[] LoadOrCreateVaultKey(string path)
        {
            if (File.Exists(path))
            {
                try
                {
                    byte[] dec = Convert.FromBase64String(File.ReadAllText(path, Utf8NoBom).Trim());
                    if (dec.Length == 32) return dec;
                }
                catch { }
            }
            byte[] key = RandomNumberGenerator.GetBytes(32);
            AtomicWriteFile(path, Utf8NoBom.GetBytes(Convert.ToBase64String(key)));
            return key;
        }

        public string Encrypt(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            byte[] pt = Utf8NoBom.GetBytes(plain);
            byte[] nonce = RandomNumberGenerator.GetBytes(12);
            byte[] ct = new byte[pt.Length];
            byte[] tag = new byte[16];
            using (var gcm = new AesGcm(_vaultKey, 16))
                gcm.Encrypt(nonce, pt, ct, tag);
            byte[] packed = new byte[12 + ct.Length + 16];
            Buffer.BlockCopy(nonce, 0, packed, 0, 12);
            Buffer.BlockCopy(ct, 0, packed, 12, ct.Length);
            Buffer.BlockCopy(tag, 0, packed, 12 + ct.Length, 16);
            return VaultPrefix + Convert.ToBase64String(packed);
        }

        public string Decrypt(string enc)
        {
            if (string.IsNullOrEmpty(enc)) return "";
            if (!enc.StartsWith(VaultPrefix, StringComparison.Ordinal)) return enc;
            byte[] raw = Convert.FromBase64String(enc.Substring(VaultPrefix.Length));
            if (raw.Length < 28) throw new CryptographicException("ciphertext quá ngắn");
            byte[] nonce = new byte[12];
            int ctLen = raw.Length - 28;
            byte[] ct = new byte[ctLen];
            byte[] tag = new byte[16];
            Buffer.BlockCopy(raw, 0, nonce, 0, 12);
            Buffer.BlockCopy(raw, 12, ct, 0, ctLen);
            Buffer.BlockCopy(raw, 12 + ctLen, tag, 0, 16);
            byte[] pt = new byte[ctLen];
            using (var gcm = new AesGcm(_vaultKey, 16))
                gcm.Decrypt(nonce, ct, tag, pt);
            return Utf8NoBom.GetString(pt);
        }

        private static void AtomicWriteFile(string path, byte[] data)
        {
            string tmp = $"{path}.tmp.{DateTime.UtcNow.Ticks}";
            File.WriteAllBytes(tmp, data);
            try
            {
                File.Move(tmp, path, overwrite: true);
            }
            catch
            {
                try { File.Copy(tmp, path, overwrite: true); }
                finally { try { File.Delete(tmp); } catch { } }
            }
        }

        private void LoadAll()
        {
            lock (_mu)
            {
                TryLoadJson(Path.Combine(_dir, "settings.json"), (Settings cfg) => _settings = NormalizeSettings(cfg));
                TryLoadJson(Path.Combine(_dir, "servers.json"), (List<ServerConfig> svs) => { if (svs != null && svs.Count > 0) _servers = svs; });
                if (SyncOfficialServersLocked()) SaveServersLocked();
                TryLoadJson(Path.Combine(_dir, "proxies.json"), (List<ProxyItem> ps) => { if (ps != null) _proxies = ps; });
                TryLoadJson(Path.Combine(_dir, "history.json"), (List<GiftHistoryRecord> hs) => { if (hs != null) _history = hs; });
                TryLoadJson(Path.Combine(_dir, "accounts.json"), (List<Account> accs) =>
                {
                    if (accs == null) return;
                    for (int i = 0; i < accs.Count; i++)
                    {
                        accs[i] = NormalizeAccount(accs[i]);
                        if (!string.IsNullOrEmpty(accs[i].PasswordEnc))
                        {
                            try { accs[i].Password = Decrypt(accs[i].PasswordEnc); } catch { }
                        }
                    }
                    _accounts = accs;
                });
            }
        }

        private static void TryLoadJson<T>(string path, Action<T> apply)
        {
            if (!File.Exists(path)) return;
            try
            {
                string raw = File.ReadAllText(path, Utf8NoBom);
                T obj = JsonSerializer.Deserialize<T>(raw, JsonOpts);
                if (obj != null) apply(obj);
            }
            catch { }
        }

        private bool SyncOfficialServersLocked()
        {
            var defs = DefaultOfficialServers();
            var defById = defs.ToDictionary(d => d.ID, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool dirty = false;
            foreach (var sv in _servers)
            {
                seen.Add(sv.ID);
                if (defById.TryGetValue(sv.ID, out var d) && string.IsNullOrWhiteSpace(sv.Host))
                {
                    sv.Host = d.Host; sv.Port = d.Port; dirty = true;
                }
            }
            foreach (var d in defs)
            {
                if (seen.Add(d.ID)) { _servers.Add(d); dirty = true; }
            }
            return dirty;
        }

        public static Account NormalizeAccount(Account a)
        {
            a ??= new Account();
            a.Username = (a.Username ?? "").Trim();
            a.Server = GiftCodeHelper.NormalizeServerID(a.Server);
            if (string.IsNullOrWhiteSpace(a.ProxyID)) a.ProxyID = "auto";
            if (a.CharID < 0) a.CharID = 0;
            if (a.BagFree < 0) a.BagFree = 0;
            a.CodeResults ??= new Dictionary<string, CodeAttemptResult>(StringComparer.OrdinalIgnoreCase);
            return a;
        }

        public static Settings NormalizeSettings(Settings cfg)
        {
            cfg ??= new Settings();
            var def = new Settings();
            if (cfg.SocketPort < 1024 || cfg.SocketPort > 65535) cfg.SocketPort = def.SocketPort;
            if (cfg.WebPort < 1024 || cfg.WebPort > 65535) cfg.WebPort = def.WebPort;
            if (string.IsNullOrWhiteSpace(cfg.GameExePath) || cfg.GameExePath.Trim().EndsWith("nroclient250.exe", StringComparison.OrdinalIgnoreCase))
                cfg.GameExePath = def.GameExePath;
            if (cfg.WindowWidth < 240 || cfg.WindowWidth > 1920) cfg.WindowWidth = def.WindowWidth;
            if (cfg.WindowHeight < 160 || cfg.WindowHeight > 1080) cfg.WindowHeight = def.WindowHeight;
            if (cfg.MaxTabs < 1 || cfg.MaxTabs > 200) cfg.MaxTabs = def.MaxTabs;
            if (cfg.BatchFrom < 1 || cfg.BatchFrom > 99999) cfg.BatchFrom = 1;
            if (cfg.BatchTo < 0 || cfg.BatchTo > 99999) cfg.BatchTo = 0;
            if (cfg.MaxAccPerProxy < 1 || cfg.MaxAccPerProxy > 50) cfg.MaxAccPerProxy = def.MaxAccPerProxy;
            cfg.GiftCodes = GiftCodeHelper.NormalizeGiftCodeRules(cfg.GiftCodes);
            cfg.DropItemIDs = GiftCodeHelper.NormalizeDropItemIDs(cfg.DropItemIDs);
            if (cfg.DelayBetweenCodesMs < 300 || cfg.DelayBetweenCodesMs > 15000) cfg.DelayBetweenCodesMs = def.DelayBetweenCodesMs;
            if (cfg.RetryPerCode < 0 || cfg.RetryPerCode > 5) cfg.RetryPerCode = def.RetryPerCode;
            if (cfg.CodeReplyTimeoutSec < 2 || cfg.CodeReplyTimeoutSec > 30) cfg.CodeReplyTimeoutSec = def.CodeReplyTimeoutSec;
            if (cfg.GameSpeed < 1.0 || cfg.GameSpeed > 4.0) cfg.GameSpeed = def.GameSpeed;
            if (cfg.CharSpeed < 4 || cfg.CharSpeed > 15) cfg.CharSpeed = def.CharSpeed;
            string eco = (cfg.EcoMode ?? "").Trim().ToLowerInvariant();
            cfg.EcoMode = (eco == "maponly" || eco == "grid" || eco == "lite" || eco == "full" || eco == "blackout") ? eco : def.EcoMode;
            if (cfg.FpsLimit < 8 || cfg.FpsLimit > 60) cfg.FpsLimit = def.FpsLimit;
            if (cfg.StaggerMs < 100 || cfg.StaggerMs > 15000) cfg.StaggerMs = def.StaggerMs;
            if (cfg.CheckLagSec < 15 || cfg.CheckLagSec > 300) cfg.CheckLagSec = def.CheckLagSec;
            cfg.CaptchaAPIKey = (cfg.CaptchaAPIKey ?? "").Trim();
            cfg.CaptchaURL = (cfg.CaptchaURL ?? "").Trim();
            cfg.TelegramToken = (cfg.TelegramToken ?? "").Trim();
            cfg.TelegramChatID = (cfg.TelegramChatID ?? "").Trim();
            return cfg;
        }

        private static string NewID(string prefix)
        {
            byte[] b = RandomNumberGenerator.GetBytes(4);
            return $"{prefix}_{Convert.ToHexString(b).ToLowerInvariant()}_{DateTime.UtcNow.Ticks % 100000}";
        }

        private static Account CloneAccount(Account a, bool includePassword)
        {
            var cp = new Account
            {
                ID = a.ID, Tag = a.Tag, Username = a.Username,
                Password = includePassword ? a.Password : "",
                PasswordEnc = includePassword ? a.PasswordEnc : "",
                Server = a.Server, ProxyID = a.ProxyID, CustomProxy = a.CustomProxy,
                Enabled = a.Enabled, Note = a.Note, CreatedAt = a.CreatedAt,
                CharID = a.CharID, CharName = a.CharName, BagFree = a.BagFree,
                GemsGreen = a.GemsGreen, GemsPink = a.GemsPink, MonthlyBoxCount = a.MonthlyBoxCount,
                MonthlyBoxOpened = a.MonthlyBoxOpened, MonthlyBoxGreenGain = a.MonthlyBoxGreenGain,
                MonthlyBoxPinkGain = a.MonthlyBoxPinkGain, GemsUpdatedAt = a.GemsUpdatedAt,
                AllCodesDone = a.AllCodesDone, BagBlockedFull = a.BagBlockedFull,
                LastStatusNote = a.LastStatusNote, LastRunAt = a.LastRunAt,
                CodeResults = new Dictionary<string, CodeAttemptResult>(StringComparer.OrdinalIgnoreCase)
            };
            if (a.CodeResults != null)
                foreach (var kv in a.CodeResults)
                    cp.CodeResults[kv.Key] = new CodeAttemptResult
                    {
                        Code = kv.Value.Code, Status = kv.Value.Status, Message = kv.Value.Message,
                        BagDelta = kv.Value.BagDelta, UpdatedAt = kv.Value.UpdatedAt
                    };
            return cp;
        }

        private void SaveSettingsLocked() => AtomicWriteFile(Path.Combine(_dir, "settings.json"), Utf8NoBom.GetBytes(JsonSerializer.Serialize(_settings, JsonOpts)));
        private void SaveServersLocked() => AtomicWriteFile(Path.Combine(_dir, "servers.json"), Utf8NoBom.GetBytes(JsonSerializer.Serialize(_servers, JsonOpts)));
        private void SaveProxiesLocked() => AtomicWriteFile(Path.Combine(_dir, "proxies.json"), Utf8NoBom.GetBytes(JsonSerializer.Serialize(_proxies, JsonOpts)));
        private void SaveHistoryLocked()
        {
            if (_history.Count > MaxHistoryRecords)
                _history = _history.GetRange(_history.Count - MaxHistoryRecords, MaxHistoryRecords);
            AtomicWriteFile(Path.Combine(_dir, "history.json"), Utf8NoBom.GetBytes(JsonSerializer.Serialize(_history, JsonOpts)));
        }
        private void SaveAccountsLocked()
        {
            var disk = new List<Account>(_accounts.Count);
            foreach (var a in _accounts)
            {
                var cp = CloneAccount(a, includePassword: true);
                if (!string.IsNullOrEmpty(cp.Password)) cp.PasswordEnc = Encrypt(cp.Password);
                cp.Password = "";
                disk.Add(cp);
            }
            AtomicWriteFile(Path.Combine(_dir, "accounts.json"), Utf8NoBom.GetBytes(JsonSerializer.Serialize(disk, JsonOpts)));
        }

        public Settings GetSettings()
        {
            lock (_mu)
            {
                string raw = JsonSerializer.Serialize(_settings, JsonOpts);
                return JsonSerializer.Deserialize<Settings>(raw, JsonOpts);
            }
        }

        public Settings SaveSettings(Settings cfg)
        {
            lock (_mu)
            {
                _settings = NormalizeSettings(cfg);
                foreach (var a in _accounts)
                {
                    var pend = GiftCodeHelper.PendingCodesForAccount(_settings.GiftCodes, a, _settings.SkipAlreadyHandled);
                    var app = GiftCodeHelper.ApplicableCodesForServer(_settings.GiftCodes, a.Server);
                    a.AllCodesDone = app.Count > 0 && pend.Count == 0;
                }
                SaveAccountsLocked();
                SaveSettingsLocked();
                return JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(_settings, JsonOpts), JsonOpts);
            }
        }

        public List<Account> GetAccounts()
        {
            lock (_mu) { return _accounts.Select(a => CloneAccount(a, false)).ToList(); }
        }

        public bool TryGetAccountWithPassword(string id, out Account acc)
        {
            lock (_mu)
            {
                var f = _accounts.FirstOrDefault(a => a.ID == id);
                if (f != null) { acc = CloneAccount(f, true); return true; }
            }
            acc = null;
            return false;
        }

        public Account UpsertAccount(Account acc)
        {
            acc = NormalizeAccount(acc);
            if (string.IsNullOrWhiteSpace(acc.Username)) throw new InvalidOperationException("Tên tài khoản không được để trống");
            lock (_mu)
            {
                if (!string.IsNullOrEmpty(acc.ID))
                {
                    int idx = _accounts.FindIndex(a => a.ID == acc.ID);
                    if (idx >= 0)
                    {
                        var prev = _accounts[idx];
                        if (string.IsNullOrEmpty(acc.Password)) { acc.Password = prev.Password; acc.PasswordEnc = prev.PasswordEnc; }
                        acc.CreatedAt = prev.CreatedAt;
                        if (acc.CodeResults == null || acc.CodeResults.Count == 0) acc.CodeResults = prev.CodeResults;
                        if (acc.CharID == 0) { acc.CharID = prev.CharID; acc.CharName = prev.CharName; }
                        if (acc.GemsUpdatedAt == 0 && prev.GemsUpdatedAt > 0)
                        {
                            acc.GemsGreen = prev.GemsGreen; acc.GemsPink = prev.GemsPink;
                            acc.MonthlyBoxCount = prev.MonthlyBoxCount; acc.MonthlyBoxOpened = prev.MonthlyBoxOpened;
                            acc.MonthlyBoxGreenGain = prev.MonthlyBoxGreenGain; acc.MonthlyBoxPinkGain = prev.MonthlyBoxPinkGain;
                            acc.GemsUpdatedAt = prev.GemsUpdatedAt;
                        }
                        var pend = GiftCodeHelper.PendingCodesForAccount(_settings.GiftCodes, acc, _settings.SkipAlreadyHandled);
                        var app = GiftCodeHelper.ApplicableCodesForServer(_settings.GiftCodes, acc.Server);
                        acc.AllCodesDone = app.Count > 0 && pend.Count == 0;
                        _accounts[idx] = acc;
                        SaveAccountsLocked();
                        return CloneAccount(acc, false);
                    }
                }
                if (string.IsNullOrEmpty(acc.Password)) throw new InvalidOperationException("Mật khẩu không được để trống");
                int dup = _accounts.FindIndex(a => string.Equals(a.Username, acc.Username, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(a.Server, acc.Server, StringComparison.OrdinalIgnoreCase));
                if (dup >= 0)
                {
                    _accounts[dup].Password = acc.Password;
                    _accounts[dup].ProxyID = acc.ProxyID;
                    _accounts[dup].CustomProxy = acc.CustomProxy;
                    _accounts[dup].Tag = acc.Tag;
                    _accounts[dup].Note = acc.Note;
                    _accounts[dup].Enabled = acc.Enabled;
                    SaveAccountsLocked();
                    return CloneAccount(_accounts[dup], false);
                }
                acc.ID = NewID("acc");
                acc.CreatedAt = AppConstants.NowMs();
                acc.CodeResults ??= new Dictionary<string, CodeAttemptResult>(StringComparer.OrdinalIgnoreCase);
                _accounts.Add(acc);
                SaveAccountsLocked();
                return CloneAccount(acc, false);
            }
        }

        public int ImportAccounts(string rawText, string defaultServer, string defaultProxyId)
        {
            if (string.IsNullOrWhiteSpace(rawText)) return 0;
            int added = 0;
            foreach (var rawLine in rawText.Replace("\r\n", "\n").Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                string[] parts = line.Contains('|') ? line.Split('|') : line.Split(new[] { '\t', ';' });
                if (parts.Length < 2) continue;
                string u = parts[0].Trim(), p = parts[1].Trim();
                if (u.Length == 0 || p.Length == 0) continue;
                string sv = parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2].Trim() : defaultServer;
                string cpx = parts.Length >= 4 ? parts[3].Trim() : "";
                UpsertAccount(new Account
                {
                    Username = u, Password = p, Server = sv,
                    ProxyID = string.IsNullOrWhiteSpace(defaultProxyId) ? "auto" : defaultProxyId,
                    CustomProxy = cpx, Enabled = true
                });
                added++;
            }
            return added;
        }

        public int DeleteAccounts(IEnumerable<string> ids)
        {
            var del = new HashSet<string>(ids ?? Array.Empty<string>());
            if (del.Count == 0) return 0;
            lock (_mu)
            {
                int before = _accounts.Count;
                _accounts.RemoveAll(a => del.Contains(a.ID));
                SaveAccountsLocked();
                return before - _accounts.Count;
            }
        }

        public (Account acc, bool ok) RecordCodeResult(string accountID, int charID, string charName, string code, string status, string message, int bagDelta, int bagFree)
        {
            lock (_mu)
            {
                var a = _accounts.FirstOrDefault(x => x.ID == accountID);
                if (a == null) return (null, false);
                code = (code ?? "").Trim();
                status = GiftCodeHelper.NormalizeGiftCodeStatus(status);
                long now = AppConstants.NowMs();
                if (charID > 0) a.CharID = charID;
                if (!string.IsNullOrWhiteSpace(charName)) a.CharName = charName.Trim();
                if (bagFree >= 0) a.BagFree = bagFree;
                a.CodeResults ??= new Dictionary<string, CodeAttemptResult>(StringComparer.OrdinalIgnoreCase);
                if (code.Length > 0)
                {
                    a.CodeResults[code.ToLowerInvariant()] = new CodeAttemptResult
                    {
                        Code = code, Status = status, Message = (message ?? "").Trim(),
                        BagDelta = bagDelta, UpdatedAt = now
                    };
                }
                if (status == AppConstants.CodeStatusBagFull) a.BagBlockedFull = true;
                a.LastRunAt = now;
                a.LastStatusNote = string.IsNullOrWhiteSpace(message) ? $"[{code}] {status}" : $"[{code}] {message.Trim()}";
                var pend = GiftCodeHelper.PendingCodesForAccount(_settings.GiftCodes, a, _settings.SkipAlreadyHandled);
                var app = GiftCodeHelper.ApplicableCodesForServer(_settings.GiftCodes, a.Server);
                a.AllCodesDone = app.Count > 0 && pend.Count == 0;

                _history.Add(new GiftHistoryRecord
                {
                    ID = NewID("gh"), Timestamp = now, Server = a.Server, AccountID = accountID,
                    Username = a.Username, CharID = a.CharID, CharName = a.CharName,
                    Code = code, Status = status, Message = (message ?? "").Trim(), BagDelta = bagDelta
                });
                SaveAccountsLocked();
                SaveHistoryLocked();
                return (CloneAccount(a, false), true);
            }
        }

        public void SetAccountStatusNote(string accountID, string note)
        {
            lock (_mu)
            {
                var a = _accounts.FirstOrDefault(x => x.ID == accountID);
                if (a == null) return;
                a.LastStatusNote = (note ?? "").Trim();
                a.LastRunAt = AppConstants.NowMs();
                SaveAccountsLocked();
            }
        }

        public void MarkAccountDone(string accountID, int charID, string charName, bool bagFull, int bagFree, string note, int gemsGreen = -1, int gemsPink = -1, int monthlyBoxCount = -1)
        {
            lock (_mu)
            {
                var a = _accounts.FirstOrDefault(x => x.ID == accountID);
                if (a == null) return;
                if (charID > 0) a.CharID = charID;
                if (!string.IsNullOrWhiteSpace(charName)) a.CharName = charName.Trim();
                if (bagFree >= 0) a.BagFree = bagFree;
                if (gemsGreen >= 0) a.GemsGreen = gemsGreen;
                if (gemsPink >= 0) a.GemsPink = gemsPink;
                if (monthlyBoxCount >= 0) a.MonthlyBoxCount = monthlyBoxCount;
                if (gemsGreen >= 0 || gemsPink >= 0) a.GemsUpdatedAt = AppConstants.NowMs();
                a.BagBlockedFull = bagFull;
                var pend = GiftCodeHelper.PendingCodesForAccount(_settings.GiftCodes, a, _settings.SkipAlreadyHandled);
                var app = GiftCodeHelper.ApplicableCodesForServer(_settings.GiftCodes, a.Server);
                a.AllCodesDone = !bagFull && app.Count > 0 && pend.Count == 0;
                a.LastRunAt = AppConstants.NowMs();
                if (!string.IsNullOrWhiteSpace(note)) a.LastStatusNote = note.Trim();
                SaveAccountsLocked();
            }
        }

        public (Account acc, bool ok) RecordMonthlyBoxResult(string accountID, MonthlyBoxResultPayload r)
        {
            lock (_mu)
            {
                var a = _accounts.FirstOrDefault(x => x.ID == accountID);
                if (a == null || r == null) return (null, false);
                long now = AppConstants.NowMs();
                if (r.CharID > 0) a.CharID = r.CharID;
                if (!string.IsNullOrWhiteSpace(r.CharName)) a.CharName = r.CharName.Trim();
                if (r.BagFree >= 0) a.BagFree = r.BagFree;
                a.GemsGreen = Math.Max(0, r.GemsGreen);
                a.GemsPink = Math.Max(0, r.GemsPink);
                a.MonthlyBoxCount = Math.Max(0, r.Remaining);
                if (r.Opened > 0)
                {
                    a.MonthlyBoxOpened += r.Opened;
                    a.MonthlyBoxGreenGain += Math.Max(0, r.GreenGain);
                    a.MonthlyBoxPinkGain += Math.Max(0, r.PinkGain);
                }
                a.GemsUpdatedAt = now;
                a.LastRunAt = now;
                if (!string.IsNullOrWhiteSpace(r.Message)) a.LastStatusNote = r.Message.Trim();
                SaveAccountsLocked();
                return (CloneAccount(a, false), true);
            }
        }

        public int ResetAccountCodes(IEnumerable<string> ids, bool all)
        {
            var set = new HashSet<string>(ids ?? Array.Empty<string>());
            lock (_mu)
            {
                int n = 0;
                foreach (var a in _accounts)
                {
                    if (!all && !set.Contains(a.ID)) continue;
                    a.CodeResults = new Dictionary<string, CodeAttemptResult>(StringComparer.OrdinalIgnoreCase);
                    a.AllCodesDone = false;
                    a.BagBlockedFull = false;
                    a.LastStatusNote = "";
                    n++;
                }
                SaveAccountsLocked();
                return n;
            }
        }

        /// <summary>
        /// Chỉ xóa các mã đang ở trạng thái invalid / error / bag_full (giữ nguyên 100% mã OK và Đã dùng).
        /// </summary>
        public (int accountsTouched, int codesCleared) ResetFailedAccountCodes(IEnumerable<string> ids, bool all)
        {
            var set = new HashSet<string>(ids ?? Array.Empty<string>());
            lock (_mu)
            {
                int touched = 0, cleared = 0;
                foreach (var a in _accounts)
                {
                    if (!all && !set.Contains(a.ID)) continue;
                    if (a.CodeResults == null || a.CodeResults.Count == 0) continue;
                    var toRemove = new List<string>();
                    foreach (var kv in a.CodeResults)
                    {
                        string st = (kv.Value?.Status ?? "").Trim().ToLowerInvariant();
                        if (st != AppConstants.CodeStatusOK && st != AppConstants.CodeStatusUsed && st != AppConstants.CodeStatusSkipped)
                            toRemove.Add(kv.Key);
                    }
                    if (toRemove.Count == 0) continue;
                    foreach (var k in toRemove) a.CodeResults.Remove(k);
                    a.AllCodesDone = false;
                    a.BagBlockedFull = false;
                    a.LastStatusNote = $"Chờ chạy lại {toRemove.Count} mã lỗi";
                    touched++;
                    cleared += toRemove.Count;
                }
                if (cleared > 0) SaveAccountsLocked();
                return (touched, cleared);
            }
        }

        public List<ServerConfig> GetServers() { lock (_mu) { return _servers.Select(s => new ServerConfig { ID = s.ID, Name = s.Name, Host = s.Host, Port = s.Port }).ToList(); } }

        public bool TryResolveServer(string id, out ServerConfig sv)
        {
            string norm = GiftCodeHelper.NormalizeServerID(id);
            lock (_mu)
            {
                var f = _servers.FirstOrDefault(s => string.Equals(s.ID, norm, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(s.ID, id, StringComparison.OrdinalIgnoreCase));
                if (f != null) { sv = new ServerConfig { ID = f.ID, Name = f.Name, Host = f.Host, Port = f.Port }; return true; }
            }
            sv = null;
            return false;
        }

        public ServerConfig UpsertServer(ServerConfig sv)
        {
            sv.ID = (sv.ID ?? "").Trim().ToLowerInvariant();
            sv.Name = (sv.Name ?? "").Trim();
            sv.Host = (sv.Host ?? "").Trim();
            if (sv.ID.Length == 0 || sv.Host.Length == 0 || sv.Port <= 0 || sv.Port > 65535)
                throw new InvalidOperationException("Thông tin máy chủ không hợp lệ");
            if (sv.Name.Length == 0) sv.Name = sv.ID;
            lock (_mu)
            {
                int idx = _servers.FindIndex(s => string.Equals(s.ID, sv.ID, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0) _servers[idx] = sv; else _servers.Add(sv);
                SaveServersLocked();
                return sv;
            }
        }

        public bool DeleteServer(string id)
        {
            lock (_mu)
            {
                int n = _servers.RemoveAll(s => string.Equals(s.ID, id, StringComparison.OrdinalIgnoreCase));
                if (n > 0) SaveServersLocked();
                return n > 0;
            }
        }

        public List<ProxyItem> GetProxies()
        {
            lock (_mu)
            {
                return _proxies.Select(p => new ProxyItem
                {
                    ID = p.ID, Raw = p.Raw, Type = p.Type, Host = p.Host, Port = p.Port,
                    Username = p.Username, Password = p.Password, Status = p.Status, PingMs = p.PingMs, LastCheckAt = p.LastCheckAt
                }).ToList();
            }
        }

        public int AddProxies(IEnumerable<ProxyItem> items)
        {
            lock (_mu)
            {
                var seen = new HashSet<string>(_proxies.Select(p => p.Raw), StringComparer.OrdinalIgnoreCase);
                int added = 0;
                foreach (var it in items)
                {
                    string raw = (it.Raw ?? "").Trim();
                    if (raw.Length == 0 || !seen.Add(raw)) continue;
                    if (string.IsNullOrEmpty(it.ID)) it.ID = NewID("px");
                    if (string.IsNullOrEmpty(it.Type)) it.Type = "http";
                    if (string.IsNullOrEmpty(it.Status)) it.Status = "unknown";
                    _proxies.Add(it);
                    added++;
                }
                SaveProxiesLocked();
                return added;
            }
        }

        public void UpdateProxyCheck(string id, string pType, string status, long pingMs)
        {
            lock (_mu)
            {
                var p = _proxies.FirstOrDefault(x => x.ID == id);
                if (p == null) return;
                if (pType == "http" || pType == "socks5") p.Type = pType;
                p.Status = status;
                p.PingMs = pingMs;
                p.LastCheckAt = AppConstants.NowMs();
                SaveProxiesLocked();
            }
        }

        public int DeleteProxies(IEnumerable<string> ids)
        {
            var del = new HashSet<string>(ids ?? Array.Empty<string>());
            lock (_mu)
            {
                int before = _proxies.Count;
                _proxies.RemoveAll(p => del.Contains(p.ID));
                SaveProxiesLocked();
                return before - _proxies.Count;
            }
        }

        public int AssignProxiesRoundRobin(IEnumerable<string> accountIDs, int maxPerProxy)
        {
            if (maxPerProxy < 1) maxPerProxy = 5;
            var target = new HashSet<string>(accountIDs ?? Array.Empty<string>());
            lock (_mu)
            {
                var pool = _proxies.Where(p => p.Status != "die").ToList();
                if (pool.Count == 0) throw new InvalidOperationException("Chưa có proxy khả dụng trong danh sách");
                int updated = 0, idx = 0;
                foreach (var a in _accounts)
                {
                    if (target.Count > 0 && !target.Contains(a.ID)) continue;
                    a.ProxyID = pool[(idx / maxPerProxy) % pool.Count].ID;
                    a.CustomProxy = "";
                    idx++;
                    updated++;
                }
                SaveAccountsLocked();
                return updated;
            }
        }

        public List<GiftHistoryRecord> GetHistory(int limit = 300)
        {
            lock (_mu)
            {
                int take = (limit <= 0 || limit > _history.Count) ? _history.Count : limit;
                var outList = new List<GiftHistoryRecord>(take);
                for (int i = 0; i < take; i++) outList.Add(_history[_history.Count - 1 - i]);
                return outList;
            }
        }

        public void ClearHistory()
        {
            lock (_mu) { _history.Clear(); SaveHistoryLocked(); }
        }

        public byte[] ExportHistoryCsv()
        {
            var rows = GetHistory(MaxHistoryRecords);
            var sb = new StringBuilder();
            sb.AppendLine("Thời gian,Server,Tài khoản,Nhân vật,CharID,Mã Code,Trạng thái,Biến động túi,Thông báo Server");
            foreach (var r in rows)
            {
                string ts = DateTimeOffset.FromUnixTimeMilliseconds(r.Timestamp).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
                sb.AppendLine(string.Join(",", CsvEsc(ts), CsvEsc(r.Server), CsvEsc(r.Username), CsvEsc(r.CharName),
                    r.CharID.ToString(), CsvEsc(r.Code), CsvEsc(r.Status), r.BagDelta.ToString(), CsvEsc(r.Message)));
            }
            byte[] utf8 = Utf8NoBom.GetBytes(sb.ToString());
            byte[] bom = new byte[3 + utf8.Length];
            bom[0] = 0xEF; bom[1] = 0xBB; bom[2] = 0xBF;
            Buffer.BlockCopy(utf8, 0, bom, 3, utf8.Length);
            return bom;
        }

        private static string CsvEsc(string s)
        {
            s ??= "";
            if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }
    }
}
