using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using ModX.AutoNhapCode.Core;
using ModX.AutoNhapCode.Models;

namespace ModX.AutoNhapCode.UI
{
    public sealed class MainForm : Form
    {
        private readonly BotManager _mgr;
        private readonly string _baseDir;

        private readonly Label[] _cardVals = new Label[8];
        private readonly Button _btnBatchHidden, _btnBatchVisible, _btnStopAll, _btnPrivacy, _btnCheckUpdate;
        private readonly Panel _updateBanner;
        private readonly Label _lblUpdateBanner;
        private UpdateInfo _pendingUpdate;

        private readonly Button[] _tabBtns = new Button[4];
        private readonly UserControl[] _tabPages = new UserControl[4];
        private readonly Panel _tabHost;
        private int _activeTab;

        private readonly TabAccountsControl _tabAccounts;
        private readonly TabHistoryControl _tabHistory;
        private readonly TabProxyServerControl _tabProxyServer;
        private readonly TabSettingsControl _tabSettings;

        private readonly Timer _uiTimer;
        private volatile bool _dirty = true;

        public MainForm(BotManager mgr, string baseDir, bool autoBatchHeadless = false)
        {
            _mgr = mgr;
            _baseDir = baseDir;

            Text = $"MOD X · H TEAM — Auto Nhập Code {AppConstants.AppVersion}";
            BackColor = Theme.BgRoot;
            ForeColor = Theme.TextPrimary;
            Font = Theme.FontBase;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1380, 840);
            MinimumSize = new Size(1040, 660);

            string icoPath = Path.Combine(baseDir, "build", "windows", "icon.ico");
            if (File.Exists(icoPath)) { try { Icon = new Icon(icoPath); } catch { } }

            // Header bar
            var header = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = Theme.BgCard, Padding = new Padding(12, 8, 12, 6) };
            var hdrLeft = new Panel { Dock = DockStyle.Left, Width = 385 };
            var lblTitle = new Label
            {
                Text = $"MOD X · H TEAM — Auto Nhập Code {AppConstants.AppVersion}",
                UseMnemonic = false,
                Font = Theme.FontTitle,
                ForeColor = Theme.TextPrimary,
                AutoSize = true,
                Location = new Point(0, 2)
            };
            var lblSub = new Label
            {
                Text = "Đảo Kamê · Santa [39] · C# Native · Rust IOCP Swarm",
                UseMnemonic = false,
                Font = Theme.FontSmall,
                ForeColor = Theme.TextMuted,
                AutoSize = true,
                Location = new Point(0, 28)
            };
            hdrLeft.Controls.Add(lblTitle);
            hdrLeft.Controls.Add(lblSub);

            var hdrBtns = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                WrapContents = false,
                Padding = new Padding(0, 8, 0, 0)
            };
            _btnBatchHidden = Theme.MakeButton("Xoay Ẩn", Theme.AccentBlue);
            _btnBatchHidden.Click += (_, _) => ToggleBatch(headless: true);
            _btnBatchVisible = Theme.MakeButton("Xoay Hiện", Theme.AccentCyan);
            _btnBatchVisible.Click += (_, _) => ToggleBatch(headless: false);
            _btnStopAll = Theme.MakeButton("Dừng Hết", Theme.AccentRed);
            _btnStopAll.Click += (_, _) => { _mgr.StopAll(); MarkDirty(); };
            var btnArrange = Theme.MakeButton("Xếp Tab", Theme.BgPanel);
            btnArrange.Click += (_, _) => { int n = _mgr.ArrangeWindows(); _mgr.AddLog("info", "", "", $"Đã xếp lưới {n} cửa sổ game"); };
            _btnPrivacy = Theme.MakeButton("Che Tên", Theme.BgPanel);
            _btnPrivacy.Click += (_, _) => TogglePrivacy();
            _btnCheckUpdate = Theme.MakeButton("Cập Nhật", Theme.BgPanel);
            _btnCheckUpdate.Click += async (_, _) => await CheckUpdateAsync(silentIfLatest: false);

            hdrBtns.Controls.AddRange(new Control[] { _btnBatchHidden, _btnBatchVisible, _btnStopAll, btnArrange, _btnPrivacy, _btnCheckUpdate });
            header.Controls.Add(hdrLeft);
            header.Controls.Add(hdrBtns);

            // Update Notification Banner
            _updateBanner = new Panel { Dock = DockStyle.Top, Height = 40, BackColor = Color.FromArgb(20, 83, 45), Visible = false, Padding = new Padding(12, 5, 12, 5) };
            _lblUpdateBanner = new Label { Dock = DockStyle.Fill, UseMnemonic = false, ForeColor = Theme.TextPrimary, Font = Theme.FontBold, TextAlign = ContentAlignment.MiddleLeft };
            var btnDoUpdate = Theme.MakeButton("Cập Nhật Ngay (update.exe)", Theme.AccentGreen, 210, 28);
            btnDoUpdate.Dock = DockStyle.Right;
            btnDoUpdate.Click += (_, _) => RunUpdaterNow();
            _updateBanner.Controls.Add(_lblUpdateBanner);
            _updateBanner.Controls.Add(btnDoUpdate);

            // 8 Summary Cards (generous 82px height — zero clipping!)
            var cardBar = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 84,
                ColumnCount = 8,
                RowCount = 1,
                Padding = new Padding(8, 8, 8, 6),
                BackColor = Theme.BgRoot
            };
            string[] titles = { "Tài khoản", "Đang chạy", "Hoàn tất acc", "Mã nhận OK", "Đã dùng", "Sai / Lỗi", "Tổng Ngọc", "Rust Swarm" };
            Color[] colors = { Theme.TextPrimary, Theme.TextCyan, Theme.TextGreen, Theme.TextGreen, Theme.TextAmber, Theme.TextRed, Theme.TextPink, Theme.TextPrimary };
            for (int i = 0; i < 8; i++)
            {
                cardBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 12.5f));
                var card = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgCard, Margin = new Padding(4, 2, 4, 2), Padding = new Padding(10, 6, 8, 6) };
                var lt = new Label { Text = titles[i], UseMnemonic = false, Font = Theme.FontSmall, ForeColor = Theme.TextMuted, Dock = DockStyle.Top, Height = 18 };
                var lv = new Label { Text = i == 6 ? "Chưa quét" : "0", UseMnemonic = false, Font = i == 6 ? Theme.FontCardCompact : Theme.FontCardVal, ForeColor = colors[i], Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
                if (i == 6)
                {
                    card.Cursor = Cursors.Hand;
                    lt.Cursor = Cursors.Hand;
                    lv.Cursor = Cursors.Hand;
                    EventHandler openGems = (_, _) => _tabAccounts.OpenGemStatsDialog();
                    card.Click += openGems;
                    lt.Click += openGems;
                    lv.Click += openGems;
                }
                _cardVals[i] = lv;
                card.Controls.Add(lv);
                card.Controls.Add(lt);
                cardBar.Controls.Add(card, i, 0);
            }

            // Custom Dark Slate Tab Bar (zero white WinForms TabControl chrome!)
            var tabStrip = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 42,
                BackColor = Theme.BgRoot,
                Padding = new Padding(12, 4, 12, 0),
                WrapContents = false
            };
            string[] tabTitles = { "Tài Khoản & Mã Quà Tặng", "Lịch Sử & Nhật Ký", "Proxy & Máy Chủ", "Cài Đặt & Tối Ưu" };
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                var b = Theme.MakeButton(tabTitles[i], Theme.BgPanel, 0, 34);
                b.Margin = new Padding(0, 0, 6, 0);
                b.Click += (_, _) => SelectTab(idx);
                _tabBtns[i] = b;
                tabStrip.Controls.Add(b);
            }

            var tabLine = new Panel { Dock = DockStyle.Top, Height = 2, BackColor = Theme.Border };

            _tabHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgRoot };
            _tabAccounts = new TabAccountsControl(_mgr);
            _tabHistory = new TabHistoryControl(_mgr);
            _tabProxyServer = new TabProxyServerControl(_mgr);
            _tabSettings = new TabSettingsControl(_mgr);
            _tabPages[0] = _tabAccounts;
            _tabPages[1] = _tabHistory;
            _tabPages[2] = _tabProxyServer;
            _tabPages[3] = _tabSettings;
            for (int i = 0; i < 4; i++)
            {
                _tabPages[i].Visible = (i == 0);
                _tabHost.Controls.Add(_tabPages[i]);
            }
            SelectTab(0);

            Controls.Add(_tabHost);
            Controls.Add(tabLine);
            Controls.Add(tabStrip);
            Controls.Add(cardBar);
            Controls.Add(_updateBanner);
            Controls.Add(header);

            _uiTimer = new Timer { Interval = 350 };
            _uiTimer.Tick += (_, _) =>
            {
                if (!_dirty) return;
                _dirty = false;
                RefreshDashboard();
            };

            Shown += async (_, _) =>
            {
                _tabAccounts.SyncGiftCodesFromStore(force: true);
                RefreshDashboard();
                _uiTimer.Start();
                if (autoBatchHeadless)
                {
                    try { _mgr.StartBatch(headless: true); }
                    catch (Exception ex) { _mgr.AddLog("warn", "", "", "Auto batch: " + ex.Message); }
                    MarkDirty();
                }
                await CheckUpdateAsync(silentIfLatest: true);
            };

            FormClosing += (_, _) =>
            {
                _uiTimer.Stop();
                _mgr.StopAll();
            };
        }

        public void MarkDirty() => _dirty = true;

        private void SelectTab(int index)
        {
            _activeTab = index;
            for (int i = 0; i < 4; i++)
            {
                bool active = (i == index);
                _tabPages[i].Visible = active;
                _tabBtns[i].BackColor = active ? Theme.AccentBlue : Theme.BgPanel;
                _tabBtns[i].ForeColor = active ? Theme.TextPrimary : Theme.TextMuted;
            }
            if (index == 0) _tabAccounts.SyncSettingsFromStore();
            else if (index == 1) _tabHistory.RefreshAll(force: true);
            else if (index == 2) _tabProxyServer.RefreshAll();
            else if (index == 3) _tabSettings.LoadFromStore();
            MarkDirty();
        }

        private void RefreshDashboard()
        {
            var sum = _mgr.GetSummary();
            var rows = _mgr.GetRows();
            var cfg = _mgr.Store.GetSettings();

            _cardVals[0].Text = sum.TotalAccounts.ToString();
            _cardVals[1].Text = sum.RunningAccounts.ToString();
            _cardVals[2].Text = $"{sum.DoneAccounts}/{sum.TotalAccounts}";
            _cardVals[3].Text = sum.TotalCodesOK.ToString();
            _cardVals[4].Text = sum.TotalCodesUsed.ToString();
            _cardVals[5].Text = sum.TotalCodesFail.ToString();
            _cardVals[6].Text = sum.GemsScannedAccounts > 0
                ? $"{sum.TotalGemsGreen:N0} X / {sum.TotalGemsPink:N0} H"
                : "Chưa quét";
            _cardVals[6].ForeColor = sum.GemsScannedAccounts > 0 ? Theme.TextPink : Theme.TextMuted;
            _cardVals[7].Text = sum.SwarmRunning ? $"Bật ({sum.SwarmRamMB}MB)" : "Tắt";
            _cardVals[7].ForeColor = sum.SwarmRunning ? Theme.TextGreen : Theme.TextMuted;

            _btnBatchHidden.Text = (sum.BatchRunning && sum.BatchHeadless && !sum.BatchMonthlyBoxOnly) ? "Dừng Xoay Ẩn" : "Xoay Ẩn";
            _btnBatchVisible.Text = (sum.BatchRunning && !sum.BatchHeadless && !sum.BatchMonthlyBoxOnly) ? "Dừng Xoay Hiện" : "Xoay Hiện";
            _btnPrivacy.Text = cfg.PrivacyMode ? "Đang Che Tên" : "Che Tên";
            _btnPrivacy.BackColor = cfg.PrivacyMode ? Theme.AccentAmber : Theme.BgPanel;

            _tabAccounts.SyncGiftCodesFromStore(force: false);
            _tabAccounts.SyncBatchUiState(sum);
            if (_activeTab == 0) _tabAccounts.RefreshGrid(rows);
            else if (_activeTab == 1) _tabHistory.RefreshAll(force: false);
        }

        private void ToggleBatch(bool headless) => _tabAccounts.ToggleBatchFromUi(headless);

        private void TogglePrivacy()
        {
            var c = _mgr.Store.GetSettings();
            c.PrivacyMode = !c.PrivacyMode;
            _mgr.Store.SaveSettings(c);
            _mgr.ApplyPrivacyMode(c.PrivacyMode);
            MarkDirty();
        }

        private async Task CheckUpdateAsync(bool silentIfLatest)
        {
            _btnCheckUpdate.Enabled = false;
            try
            {
                var info = await UpdateChecker.CheckForUpdateAsync(AppConstants.AppSemver);
                if (info != null)
                {
                    _pendingUpdate = info;
                    string sz = string.IsNullOrEmpty(info.SizeMB) ? "" : $" ({info.SizeMB})";
                    _lblUpdateBanner.Text = $"Có bản mới {info.LatestTag}{sz} (hiện tại {AppConstants.AppVersion}) — Giữ nguyên 100% data tài khoản & proxy!";
                    _updateBanner.Visible = true;
                    _mgr.AddLog("ok", "", "", $"Phát hiện bản cập nhật mới {info.LatestTag}!");
                    if (!silentIfLatest)
                    {
                        if (MessageBox.Show(this, $"Có bản mới {info.LatestTag}{sz}!\nTải và cập nhật tự động ngay (giữ nguyên toàn bộ data/)?",
                            "Cập Nhật MOD X", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                            RunUpdaterNow();
                    }
                }
                else if (!silentIfLatest)
                {
                    MessageBox.Show(this, $"Bạn đang dùng bản mới nhất ({AppConstants.AppVersion}).", "Kiểm Tra Cập Nhật", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            finally { _btnCheckUpdate.Enabled = true; }
        }

        private void RunUpdaterNow()
        {
            try
            {
                UpdateChecker.SpawnUpdaterDetached(_baseDir, _pendingUpdate);
                _mgr.StopAll();
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Lỗi Cập Nhật", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
