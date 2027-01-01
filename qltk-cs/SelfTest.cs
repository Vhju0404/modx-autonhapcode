using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ModX.AutoNhapCode.Core;
using ModX.AutoNhapCode.Models;

namespace ModX.AutoNhapCode
{
    public static class SelfTest
    {
        public static int Run(string baseDir)
        {
            int passed = 0;
            void Assert(bool cond, string name)
            {
                if (!cond) throw new Exception("FAIL: " + name);
                Console.WriteLine("  [PASS] " + name);
                passed++;
            }

            try
            {
                Console.WriteLine($"MODX_QLTK_CS_SELFTEST ({AppConstants.AppVersion})");

                // 1. VaultStore AES-256-GCM roundtrip in isolated temp dir
                string tmpDir = Path.Combine(Path.GetTempPath(), $"modx_gc_test_{Environment.ProcessId}_{DateTime.UtcNow.Ticks % 100000}");
                try
                {
                    var st = new VaultStore(tmpDir);
                    var acc = st.UpsertAccount(new Account { Username = "test_u1", Password = "secret_p@1", Server = "super3", ProxyID = "auto", Enabled = true });
                    Assert(st.TryGetAccountWithPassword(acc.ID, out var loaded) && loaded.Password == "secret_p@1", "VaultStore AES-256-GCM roundtrip");
                    string rawJson = File.ReadAllText(Path.Combine(tmpDir, "accounts.json"), Encoding.UTF8);
                    Assert(!rawJson.Contains("secret_p@1") && rawJson.Contains("enc:v1:"), "VaultStore encrypts password on disk (zero plaintext)");
                }
                finally { try { Directory.Delete(tmpDir, true); } catch { } }

                // 2. Real data/ AES-256-GCM read-only decryption compatibility with legacy Go vault
                string realData = Path.Combine(baseDir, "data");
                if (File.Exists(Path.Combine(realData, ".vault.key")) && File.Exists(Path.Combine(realData, "accounts.json")))
                {
                    string copyDir = Path.Combine(Path.GetTempPath(), $"modx_gc_vaultcopy_{Environment.ProcessId}");
                    try
                    {
                        Directory.CreateDirectory(copyDir);
                        File.Copy(Path.Combine(realData, ".vault.key"), Path.Combine(copyDir, ".vault.key"), true);
                        File.Copy(Path.Combine(realData, "accounts.json"), Path.Combine(copyDir, "accounts.json"), true);
                        var ro = new VaultStore(copyDir);
                        var accs = ro.GetAccounts();
                        int okDec = 0;
                        foreach (var a in accs)
                            if (ro.TryGetAccountWithPassword(a.ID, out var full) && !string.IsNullOrEmpty(full.Password)) okDec++;
                        Assert(accs.Count > 0 && okDec == accs.Count, $"Real Go vault compatibility ({okDec}/{accs.Count} accounts decrypted cleanly)");
                    }
                    finally { try { Directory.Delete(copyDir, true); } catch { } }
                }

                // 3. GiftCodeHelper + NormalizeDropItemIDs SSOT
                var rules = GiftCodeHelper.ParseGiftCodeLines("LIKE1CAI\nNOELFAKE | super3, sv7 | note1\nlike1cai");
                Assert(rules.Count == 2 && rules[1].Servers.Count == 2, "GiftCodeHelper parse & dedup");
                Assert(GiftCodeHelper.NormalizeDropItemIDs("190, 225:3, 225:5, bad, 99999, 441:0") == "190, 225:5, 441", "NormalizeDropItemIDs SSOT");
                Assert(!GiftCodeHelper.IsTerminalCodeStatus("error") && GiftCodeHelper.IsTerminalCodeStatus("ok") && GiftCodeHelper.IsTerminalCodeStatus("invalid"), "Terminal vs retryable code status");

                // 4. SocketHub FNV-1a signature + TCP NDJSON loopback roundtrip
                string sig = SocketHub.ComputeSessionSig("acc_demo");
                Assert(sig.Length == 16, $"SocketHub FNV-1a sig ({sig})");
                using (var hub = new SocketHub(0))
                {
                    var gotHello = new ManualResetEventSlim(false);
                    var gotCode = new ManualResetEventSlim(false);
                    hub.CanAcceptHello = (aid, u, p, s) => s == SocketHub.ComputeSessionSig(aid);
                    hub.OnHello = (aid, u, p, s) => gotHello.Set();
                    hub.OnCodeResult = (aid, cr) => { if (cr.Code == "LIKE1CAI" && cr.Status == "ok") gotCode.Set(); };
                    hub.Start();
                    using var cli = new TcpClient("127.0.0.1", hub.Port);
                    using var sw = new StreamWriter(cli.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
                    sw.WriteLine(JsonSerializer.Serialize(new { type = "hello", account_id = "acc_demo", username = "u1", pid = 123, sig }));
                    sw.WriteLine(JsonSerializer.Serialize(new { type = "code_result", account_id = "acc_demo", username = "u1", payload = new { char_id = 1, char_name = "nv1", code = "LIKE1CAI", status = "ok", message = "ok", bag_delta = 1, bag_free = 5 } }));
                    Assert(gotHello.Wait(2000) && gotCode.Wait(2000), "SocketHub TCP NDJSON loopback roundtrip");
                }

                // 5. ProxyEngine sticky session + Semver compare
                Assert(ProxyEngine.TryParseLine("lite.flashproxy.io:9696:u1-country-VN-session-abc12345:pw1", "http", out var px, out _, out _) && ProxyEngine.IsStickyTemplate(px.Username), "ProxyEngine sticky parse");
                var rot = ProxyEngine.WithStickySession(px, "zzzz9999");
                Assert(rot.Username.EndsWith("-session-zzzz9999") && ProxyEngine.StickyLabel(rot).Contains("[s:zzzz]"), "ProxyEngine sticky rotation");
                Assert(UpdateChecker.IsNewerVersion("1.1.0", "v1.2.0") && !UpdateChecker.IsNewerVersion("1.1.0", "v1.1.0"), "UpdateChecker semver compare");

                // 6. ResetFailedAccountCodes preserves OK/Used + SelectAccountIdsByRange + CodeBadgeRenderer
                string tmpDir2 = Path.Combine(Path.GetTempPath(), $"modx_gc_resetfail_{Environment.ProcessId}_{DateTime.UtcNow.Ticks % 100000}");
                try
                {
                    var st2 = new VaultStore(tmpDir2);
                    var cfg2 = st2.GetSettings();
                    cfg2.GiftCodes = GiftCodeHelper.ParseGiftCodeLines("NOELFAKE\nLIKE1CAI\nPIGNOEL\nbaohiem200");
                    st2.SaveSettings(cfg2);
                    var a1 = st2.UpsertAccount(new Account { Username = "u1", Password = "p1", Server = "super3", Enabled = true });
                    var a2 = st2.UpsertAccount(new Account { Username = "u2", Password = "p2", Server = "super3", Enabled = true });
                    var a3 = st2.UpsertAccount(new Account { Username = "u3", Password = "p3", Server = "super3", Enabled = true });
                    st2.RecordCodeResult(a1.ID, 1, "nv1", "NOELFAKE", "ok", "Nhận 6x Hộp quà", 6, 5);
                    st2.RecordCodeResult(a1.ID, 1, "nv1", "LIKE1CAI", "used", "Đã dùng", 0, 5);
                    st2.RecordCodeResult(a1.ID, 1, "nv1", "PIGNOEL", "invalid", "Cần danh hiệu Fan cứng", 0, 5);
                    st2.RecordCodeResult(a1.ID, 1, "nv1", "baohiem200", "error", "Đã hết số lượng", 0, 5);

                    var (touched, cleared) = st2.ResetFailedAccountCodes(new[] { a1.ID }, all: false);
                    var reloaded = new VaultStore(tmpDir2).GetAccounts().Find(x => x.ID == a1.ID);
                    Assert(touched == 1 && cleared == 2
                        && reloaded.CodeResults.ContainsKey("noelfake") && reloaded.CodeResults.ContainsKey("like1cai")
                        && !reloaded.CodeResults.ContainsKey("pignoel") && !reloaded.CodeResults.ContainsKey("baohiem200")
                        && !reloaded.AllCodesDone,
                        "VaultStore.ResetFailedAccountCodes preserves OK/Used and persists cleanly");

                    var fakeRows = new[] { a1, a2, a3 }.Select(x => new AccountRow { Account = x, Runtime = new AccountRuntime() }).ToList();
                    var r23 = BotManager.SelectAccountIdsByRange(fakeRows, 2, 3);
                    var rInv = BotManager.SelectAccountIdsByRange(fakeRows, 3, 1);
                    var rZero = BotManager.SelectAccountIdsByRange(fakeRows, 2, 0);
                    Assert(r23.Count == 2 && r23[0] == a2.ID && r23[1] == a3.ID && rInv.Count == 3 && rZero.Count == 2,
                        "BotManager.SelectAccountIdsByRange (clamping, inverted, to=0)");

                    var badges = UI.CodeBadgeRenderer.BuildBadges(new AccountRow { Account = reloaded, Runtime = new AccountRuntime() }, cfg2.GiftCodes);
                    string tip = UI.CodeBadgeRenderer.BuildToolTip(new AccountRow { Account = reloaded, Runtime = new AccountRuntime() }, cfg2.GiftCodes);
                    Assert(badges.Count == 4 && badges[0].Code == "NOELFAKE" && badges[0].Status == "ok"
                        && badges[1].Code == "LIKE1CAI" && badges[1].Status == "used"
                        && badges[2].Status == "pending" && tip.Contains("NOELFAKE") && tip.Contains("PIGNOEL"),
                        "CodeBadgeRenderer ordering & per-code tooltip");

                    // 7. MonthlyBoxResult + MarkAccountDone gem persistence across reload (and preserves AllCodesDone=false when pending codes remain)
                    var (mAcc, mOk) = st2.RecordMonthlyBoxResult(a1.ID, new MonthlyBoxResultPayload
                    {
                        CharID = 1, CharName = "nv1", Opened = 1, GreenGain = 0, PinkGain = 186,
                        GemsGreen = 13, GemsPink = 232, Remaining = 0, UnlockedFanCung = true, BagFree = 6,
                        Message = "Mở 1 Hòm ĐT (+186 Hồng)"
                    });
                    st2.MarkAccountDone(a1.ID, 1, "nv1", false, 6, "Xong Hòm ĐT", 13, 232, 0);
                    var reloadedGem = new VaultStore(tmpDir2).GetAccounts().Find(x => x.ID == a1.ID);
                    Assert(mOk && mAcc != null && reloadedGem != null
                        && reloadedGem.GemsGreen == 13 && reloadedGem.GemsPink == 232
                        && reloadedGem.MonthlyBoxOpened == 1 && reloadedGem.MonthlyBoxPinkGain == 186
                        && reloadedGem.GemsUpdatedAt > 0 && !reloadedGem.AllCodesDone,
                        "VaultStore.RecordMonthlyBoxResult & MarkAccountDone gem persistence");
                }
                finally { try { Directory.Delete(tmpDir2, true); } catch { } }

                Console.WriteLine($"MODX_QLTK_CS_SELFTEST: ALL PASS ({passed} checks)");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("MODX_QLTK_CS_SELFTEST: " + ex.Message);
                return 1;
            }
        }
    }
}
