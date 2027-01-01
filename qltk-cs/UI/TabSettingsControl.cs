using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ModX.AutoNhapCode.Core;
using ModX.AutoNhapCode.Models;

namespace ModX.AutoNhapCode.UI
{
    public sealed class TabSettingsControl : UserControl
    {
        private readonly BotManager _mgr;

        private readonly NumericUpDown _numMaxTabs, _numMaxAccPerProxy, _numStaggerMs, _numCheckLagSec;
        private readonly CheckBox _chkAutoRotateProxy, _chkSkipHandled, _chkAutoStopDone, _chkAutoOpenMonthlyBox;

        private readonly NumericUpDown _numDelayCodes, _numRetryCode, _numReplyTimeout;
        private readonly NumericUpDown _numGameSpeed, _numCharSpeed, _numFpsLimit, _numWinW, _numWinH;
        private readonly ComboBox _cbEcoMode;
        private readonly CheckBox _chkAutoArrange, _chkBlackScreen;
        private readonly TextBox _tbGameExe;

        private readonly CheckBox _chkDropEnabled;
        private readonly TextBox _tbDropIds;

        private readonly CheckBox _chkCapAuto;
        private readonly TextBox _tbCapKey, _tbCapUrl;
        private readonly Label _lblCapStatus;
        private readonly Button _btnCheckKey;

        private readonly CheckBox _chkTgEnabled;
        private readonly TextBox _tbTgToken, _tbTgChatId;
        private readonly Button _btnTestTg;

        public TabSettingsControl(BotManager mgr)
        {
            _mgr = mgr;
            Dock = DockStyle.Fill;
            BackColor = Theme.BgRoot;

            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(10) };
            var stack = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 3
            };
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            // Group 1: Concurrency & Proxy
            var g1 = Theme.MakeGroup("Điều Hành Luồng && Proxy");
            g1.Dock = DockStyle.Fill; g1.AutoSize = true; g1.AutoSizeMode = AutoSizeMode.GrowAndShrink; g1.Margin = new Padding(0, 0, 8, 8);
            var t1 = MakeFormTable();
            _numMaxTabs = Theme.MakeNumeric(1, 200, 100);
            _numMaxAccPerProxy = Theme.MakeNumeric(1, 50, 5);
            _numStaggerMs = Theme.MakeNumeric(100, 15000, 300, inc: 100);
            _numCheckLagSec = Theme.MakeNumeric(15, 300, 60);
            _chkAutoRotateProxy = Theme.MakeCheck("Tự xoay sang Proxy LIVE khác khi proxy gán bị DIE");
            _chkSkipHandled = Theme.MakeCheck("Bỏ qua mã đã xử lý (OK / Đã dùng / Không hợp lệ)");
            _chkAutoStopDone = Theme.MakeCheck("Tự tắt tab ngay khi nhập xong toàn bộ mã");
            _chkAutoOpenMonthlyBox = Theme.MakeCheck("Tự mở Hòm Nạp ĐT (ID 2011) trước khi nhập mã (nhận Hồng ngọc & mở Fan cứng)");
            AddField(t1, 0, "Số luồng chạy cùng lúc (1–200):", _numMaxTabs);
            AddField(t1, 1, "Tối đa acc / 1 Proxy tĩnh:", _numMaxAccPerProxy);
            AddField(t1, 2, "Giãn cách mở luồng (ms):", _numStaggerMs);
            AddField(t1, 3, "Tự tắt nếu treo không phản hồi (s):", _numCheckLagSec);
            AddSpan(t1, 4, _chkAutoRotateProxy);
            AddSpan(t1, 5, _chkSkipHandled);
            AddSpan(t1, 6, _chkAutoStopDone);
            AddSpan(t1, 7, _chkAutoOpenMonthlyBox);
            g1.Controls.Add(t1);
            stack.Controls.Add(g1, 0, 0);

            // Group 2: GiftCode Timing & Client Rust
            var g2 = Theme.MakeGroup("Nhịp Nhập Code && Client Rust (Up Zin)");
            g2.Dock = DockStyle.Fill; g2.AutoSize = true; g2.AutoSizeMode = AutoSizeMode.GrowAndShrink; g2.Margin = new Padding(8, 0, 0, 8);
            var t2 = MakeFormTable();
            _numDelayCodes = Theme.MakeNumeric(300, 15000, 1100, inc: 100);
            _numRetryCode = Theme.MakeNumeric(0, 5, 2);
            _numReplyTimeout = Theme.MakeNumeric(2, 30, 6);
            _numGameSpeed = Theme.MakeNumeric(1.0m, 4.0m, 2.0m, decimals: 1, inc: 0.5m);
            _numCharSpeed = Theme.MakeNumeric(4, 15, 9);
            _numFpsLimit = Theme.MakeNumeric(8, 60, 24);
            _cbEcoMode = Theme.MakeCombo(130);
            _cbEcoMode.Items.AddRange(new object[] { "full", "grid", "lite", "blackout" });
            _numWinW = Theme.MakeNumeric(240, 1920, 420, inc: 20);
            _numWinH = Theme.MakeNumeric(160, 1080, 280, inc: 20);
            _tbGameExe = Theme.MakeTextBox(220); _tbGameExe.Dock = DockStyle.Fill;
            _chkAutoArrange = Theme.MakeCheck("Tự xếp lưới cửa sổ khi Chạy Hiện");
            _chkBlackScreen = Theme.MakeCheck("Màn đen tiết kiệm CPU (Blackout)");
            AddField(t2, 0, "Nghỉ giữa 2 mã (ms):", _numDelayCodes);
            AddField(t2, 1, "Thử lại tối đa khi quá tải:", _numRetryCode);
            AddField(t2, 2, "Chờ phản hồi mã cơ bản (s):", _numReplyTimeout);
            AddField(t2, 3, "Tốc độ game / Chạy NV:", WrapRow(_numGameSpeed, _numCharSpeed));
            AddField(t2, 4, "FPS / Đồ họa Eco:", WrapRow(_numFpsLimit, _cbEcoMode));
            AddField(t2, 5, "Kích thước tab (Rộng × Cao):", WrapRow(_numWinW, _numWinH));
            AddField(t2, 6, "File Game Client:", _tbGameExe);
            AddSpan(t2, 7, WrapRow(_chkAutoArrange, _chkBlackScreen));
            g2.Controls.Add(t2);
            stack.Controls.Add(g2, 1, 0);

            // Group 3: Auto Drop by ID (Full width, Mod PC v2.0.5 standard!)
            var g3 = Theme.MakeGroup("Tự Động Vứt Đồ Theo ID (Chuẩn Mod PC — An Toàn SKH / Sao Pha Lê / Đồ Nâng Cấp / Đồ Thần)");
            g3.Dock = DockStyle.Fill; g3.AutoSize = true; g3.AutoSizeMode = AutoSizeMode.GrowAndShrink; g3.Margin = new Padding(0, 0, 0, 8);
            var t3 = MakeFormTable();
            _chkDropEnabled = Theme.MakeCheck("Bật tự động vứt vật phẩm theo danh sách ID (tự dọn khi đầy túi & sau khi nhập xong mã)");
            _tbDropIds = Theme.MakeTextBox(520);
            _tbDropIds.Dock = DockStyle.Fill;
            _tbDropIds.PlaceholderText = "Ví dụ: 190, 225, 441:3, 193  (viết ID:N để giữ lại đồ có từ N sao pha lê trở lên)";
            var lblDropHint = Theme.MakeLabel("Luôn tự động khóa bảo vệ: Vàng, Ngọc, Đậu thần, Capsule, Bông tai, Ngọc rồng, Đồ SKH (15 set), Đồ Thần Linh/Hủy Diệt, Đồ cường hóa/khóa/hạn sử dụng.", muted: true);
            lblDropHint.AutoSize = true;
            AddSpan(t3, 0, _chkDropEnabled);
            AddField(t3, 1, "Danh sách ID cần vứt:", _tbDropIds);
            AddSpan(t3, 2, lblDropHint);
            g3.Controls.Add(t3);
            stack.Controls.Add(g3, 0, 1);
            stack.SetColumnSpan(g3, 2);

            // Group 4: Captcha
            var g4 = Theme.MakeGroup("Giải Captcha Tự Động (antibug.online)");
            g4.Dock = DockStyle.Fill; g4.AutoSize = true; g4.AutoSizeMode = AutoSizeMode.GrowAndShrink; g4.Margin = new Padding(0, 0, 8, 8);
            var t4 = MakeFormTable();
            _chkCapAuto = Theme.MakeCheck("Tự động giải Captcha khi gặp trong game");
            _tbCapKey = Theme.MakeTextBox(260); _tbCapKey.Dock = DockStyle.Fill;
            _tbCapUrl = Theme.MakeTextBox(260); _tbCapUrl.Dock = DockStyle.Fill;
            _tbCapUrl.PlaceholderText = "Để trống = dùng mặc định antibug.online";
            _btnCheckKey = Theme.MakeButton("Kiểm Tra Key", Theme.AccentCyan, 120, 28);
            _btnCheckKey.Click += async (_, _) => await CheckCaptchaKeyAsync();
            _lblCapStatus = Theme.MakeLabel("Chưa kiểm tra", muted: true);
            AddSpan(t4, 0, _chkCapAuto);
            AddField(t4, 1, "API Key Captcha:", _tbCapKey);
            AddField(t4, 2, "URL tùy chỉnh:", _tbCapUrl);
            AddSpan(t4, 3, WrapRow(_btnCheckKey, _lblCapStatus));
            g4.Controls.Add(t4);
            stack.Controls.Add(g4, 0, 2);

            // Group 5: Telegram
            var g5 = Theme.MakeGroup("Thông Báo Telegram Khi Xong Lô");
            g5.Dock = DockStyle.Fill; g5.AutoSize = true; g5.AutoSizeMode = AutoSizeMode.GrowAndShrink; g5.Margin = new Padding(8, 0, 0, 8);
            var t5 = MakeFormTable();
            _chkTgEnabled = Theme.MakeCheck("Gửi báo cáo Telegram khi hoàn tất lô");
            _tbTgToken = Theme.MakeTextBox(260); _tbTgToken.Dock = DockStyle.Fill;
            _tbTgChatId = Theme.MakeTextBox(260); _tbTgChatId.Dock = DockStyle.Fill;
            _btnTestTg = Theme.MakeButton("Gửi Thử Telegram", Theme.AccentGreen, 145, 28);
            _btnTestTg.Click += async (_, _) => await TestTelegramAsync();
            AddSpan(t5, 0, _chkTgEnabled);
            AddField(t5, 1, "Bot Token:", _tbTgToken);
            AddField(t5, 2, "Chat ID:", _tbTgChatId);
            AddSpan(t5, 3, _btnTestTg);
            g5.Controls.Add(t5);
            stack.Controls.Add(g5, 1, 2);

            scroll.Controls.Add(stack);

            // Bottom Save Bar
            var bot = new Panel { Dock = DockStyle.Bottom, Height = 50, BackColor = Theme.BgPanel, Padding = new Padding(12, 8, 12, 8) };
            var btnSave = Theme.MakeButton("Lưu & Đồng Bộ Cài Đặt", Theme.AccentBlue, 210, 34);
            btnSave.Dock = DockStyle.Right;
            btnSave.Click += (_, _) => SaveSettings();
            var lblHint = Theme.MakeLabel("Mọi thay đổi được lưu an toàn UTF-8 vào data/settings.json và đồng bộ ngay cho các phiên đang chạy.", muted: true);
            lblHint.Dock = DockStyle.Left;
            lblHint.TextAlign = ContentAlignment.MiddleLeft;
            bot.Controls.Add(lblHint);
            bot.Controls.Add(btnSave);

            Controls.Add(scroll);
            Controls.Add(bot);
            LoadFromStore();
        }

        public void LoadFromStore()
        {
            var c = _mgr.Store.GetSettings();
            _numMaxTabs.Value = Math.Clamp(c.MaxTabs, 1, 200);
            _numMaxAccPerProxy.Value = Math.Clamp(c.MaxAccPerProxy, 1, 50);
            _numStaggerMs.Value = Math.Clamp(c.StaggerMs, 100, 15000);
            _numCheckLagSec.Value = Math.Clamp(c.CheckLagSec, 15, 300);
            _chkAutoRotateProxy.Checked = c.AutoRotateProxy;
            _chkSkipHandled.Checked = c.SkipAlreadyHandled;
            _chkAutoStopDone.Checked = c.AutoStopWhenDone;
            _chkAutoOpenMonthlyBox.Checked = c.AutoOpenMonthlyBox;

            _numDelayCodes.Value = Math.Clamp(c.DelayBetweenCodesMs, 300, 15000);
            _numRetryCode.Value = Math.Clamp(c.RetryPerCode, 0, 5);
            _numReplyTimeout.Value = Math.Clamp(c.CodeReplyTimeoutSec, 2, 30);
            _numGameSpeed.Value = Math.Clamp((decimal)c.GameSpeed, 1.0m, 4.0m);
            _numCharSpeed.Value = Math.Clamp(c.CharSpeed, 4, 15);
            _numFpsLimit.Value = Math.Clamp(c.FpsLimit, 8, 60);
            int ecoIdx = _cbEcoMode.Items.IndexOf(c.EcoMode == "maponly" ? "full" : (c.EcoMode ?? "full"));
            _cbEcoMode.SelectedIndex = ecoIdx >= 0 ? ecoIdx : 0;
            _numWinW.Value = Math.Clamp(c.WindowWidth, 240, 1920);
            _numWinH.Value = Math.Clamp(c.WindowHeight, 160, 1080);
            _tbGameExe.Text = c.GameExePath ?? @"game\nro-client.exe";
            _chkAutoArrange.Checked = c.AutoArrangeWindows;
            _chkBlackScreen.Checked = c.BlackScreen;

            _chkDropEnabled.Checked = c.DropItemEnabled;
            _tbDropIds.Text = c.DropItemIDs ?? "";

            _chkCapAuto.Checked = c.CaptchaAutoSolve;
            _tbCapKey.Text = c.CaptchaAPIKey ?? "";
            _tbCapUrl.Text = c.CaptchaURL ?? "";

            _chkTgEnabled.Checked = c.TelegramEnabled;
            _tbTgToken.Text = c.TelegramToken ?? "";
            _tbTgChatId.Text = c.TelegramChatID ?? "";
        }

        private void SaveSettings()
        {
            var c = _mgr.Store.GetSettings();
            c.MaxTabs = (int)_numMaxTabs.Value;
            c.MaxAccPerProxy = (int)_numMaxAccPerProxy.Value;
            c.StaggerMs = (int)_numStaggerMs.Value;
            c.CheckLagSec = (int)_numCheckLagSec.Value;
            c.AutoRotateProxy = _chkAutoRotateProxy.Checked;
            c.SkipAlreadyHandled = _chkSkipHandled.Checked;
            c.AutoStopWhenDone = _chkAutoStopDone.Checked;
            c.AutoOpenMonthlyBox = _chkAutoOpenMonthlyBox.Checked;

            c.DelayBetweenCodesMs = (int)_numDelayCodes.Value;
            c.RetryPerCode = (int)_numRetryCode.Value;
            c.CodeReplyTimeoutSec = (int)_numReplyTimeout.Value;
            c.GameSpeed = (double)_numGameSpeed.Value;
            c.CharSpeed = (int)_numCharSpeed.Value;
            c.FpsLimit = (int)_numFpsLimit.Value;
            c.EcoMode = _cbEcoMode.SelectedItem as string ?? "full";
            c.WindowWidth = (int)_numWinW.Value;
            c.WindowHeight = (int)_numWinH.Value;
            c.GameExePath = _tbGameExe.Text.Trim();
            c.AutoArrangeWindows = _chkAutoArrange.Checked;
            c.BlackScreen = _chkBlackScreen.Checked;

            c.DropItemEnabled = _chkDropEnabled.Checked;
            c.DropItemIDs = GiftCodeHelper.NormalizeDropItemIDs(_tbDropIds.Text);

            c.CaptchaAutoSolve = _chkCapAuto.Checked;
            c.CaptchaAPIKey = _tbCapKey.Text.Trim();
            c.CaptchaURL = _tbCapUrl.Text.Trim();

            c.TelegramEnabled = _chkTgEnabled.Checked;
            c.TelegramToken = _tbTgToken.Text.Trim();
            c.TelegramChatID = _tbTgChatId.Text.Trim();

            _mgr.Store.SaveSettings(c);
            _mgr.BroadcastConfig();
            LoadFromStore();
            _mgr.AddLog("ok", "", "", $"Đã lưu & đồng bộ cài đặt (Luồng: {c.MaxTabs} · Vứt đồ: {(c.DropItemEnabled ? c.DropItemIDs : "Tắt")})");
            _mgr.NotifyUI();
        }

        private async Task CheckCaptchaKeyAsync()
        {
            _btnCheckKey.Enabled = false;
            _lblCapStatus.Text = "Đang kiểm tra...";
            _lblCapStatus.ForeColor = Theme.TextCyan;
            try
            {
                var r = await CaptchaService.CheckKeyAsync(_tbCapUrl.Text.Trim(), _tbCapKey.Text.Trim(), CancellationToken.None);
                string tail = string.IsNullOrEmpty(r.Detail) ? "" : " · " + r.Detail;
                _lblCapStatus.Text = r.Alive ? $"OK · {r.Message}{tail}" : $"Lỗi: {r.Message}{tail}";
                _lblCapStatus.ForeColor = r.Alive ? Theme.TextGreen : Theme.TextRed;
            }
            finally { _btnCheckKey.Enabled = true; }
        }

        private async Task TestTelegramAsync()
        {
            _btnTestTg.Enabled = false;
            try
            {
                await TelegramNotifier.SendAsync(_tbTgToken.Text.Trim(), _tbTgChatId.Text.Trim(), "TEST", "MOD X · Auto Nhập Code", "Kết nối Telegram hoạt động tốt!");
                MessageBox.Show(this, "Đã gửi tin nhắn thử tới Telegram thành công!", "Telegram");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Lỗi Telegram: " + ex.Message, "Telegram", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { _btnTestTg.Enabled = true; }
        }

        private static TableLayoutPanel MakeFormTable()
        {
            var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2 };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 215));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return t;
        }

        private static void AddField(TableLayoutPanel t, int row, string label, Control ctl)
        {
            var l = Theme.MakeLabel(label); l.Anchor = AnchorStyles.Left; l.Margin = new Padding(0, 6, 6, 6);
            ctl.Margin = new Padding(0, 3, 0, 3);
            t.Controls.Add(l, 0, row);
            t.Controls.Add(ctl, 1, row);
        }

        private static void AddSpan(TableLayoutPanel t, int row, Control ctl)
        {
            ctl.Margin = new Padding(0, 4, 0, 4);
            t.Controls.Add(ctl, 0, row);
            t.SetColumnSpan(ctl, 2);
        }

        private static FlowLayoutPanel WrapRow(params Control[] ctls)
        {
            var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            foreach (var c in ctls) { c.Margin = new Padding(0, 0, 10, 0); p.Controls.Add(c); }
            return p;
        }
    }
}
