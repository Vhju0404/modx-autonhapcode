using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ModX.AutoNhapCode.Core;
using ModX.AutoNhapCode.Models;

namespace ModX.AutoNhapCode.UI
{
    public sealed partial class TabAccountsControl : UserControl
    {
        private readonly BotManager _mgr;
        private readonly TextBox _tbGiftCodes;
        private readonly Label _lblActiveCodes;

        private readonly NumericUpDown _numFromStt, _numToStt, _numThreads;
        private readonly Button _btnBatchHidden, _btnBatchVisible, _btnOpenMonthlyBox;
        private readonly Label _lblSelectionInfo;

        private readonly ComboBox _cbServerFilter, _cbStatusFilter;
        private readonly TextBox _tbSearch;
        private readonly DataGridView _grid;

        private List<AccountRow> _lastRows = new List<AccountRow>();
        private List<AccountRow> _filteredRows = new List<AccountRow>();
        private readonly HashSet<string> _checkedIds = new HashSet<string>(StringComparer.Ordinal);
        private int _lastCheckedRowIdx = -1;
        private bool _loadedCodesOnce;
        private bool _suppressNumEvents;
        private bool _initializedRangeOnce;

        public TabAccountsControl(BotManager mgr)
        {
            _mgr = mgr;
            Dock = DockStyle.Fill;
            BackColor = Theme.BgRoot;
            Padding = new Padding(8);

            // 1. Top: GiftCode panel (compact 122px)
            var grpCodes = Theme.MakeGroup("Danh Sách Mã Quà Tặng (GiftCode) — mỗi dòng 1 mã (vd: LIKE1CAI hoặc CODE1 | super3, sv7)");
            grpCodes.Dock = DockStyle.Top;
            grpCodes.Height = 122;

            var codeSplit = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            codeSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
            codeSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));

            _tbGiftCodes = Theme.MakeTextBox(400, multiline: true, height: 80);
            _tbGiftCodes.Dock = DockStyle.Fill;
            codeSplit.Controls.Add(_tbGiftCodes, 0, 0);

            var codeRight = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 0, 0, 0) };
            var codeBtns = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36, WrapContents = false };
            var btnSaveCodes = Theme.MakeButton("Lưu & Đồng Bộ Mã", Theme.AccentBlue, 0, 30);
            btnSaveCodes.Click += (_, _) => SaveGiftCodes();
            var btnClearCodes = Theme.MakeButton("Xóa DS Mã", Theme.BgPanel, 0, 30);
            btnClearCodes.Click += (_, _) =>
            {
                if (MessageBox.Show(this, "Xóa toàn bộ danh sách mã đang áp dụng?", "Xác nhận", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    _tbGiftCodes.Text = "";
                    SaveGiftCodes();
                }
            };
            codeBtns.Controls.Add(btnSaveCodes);
            codeBtns.Controls.Add(btnClearCodes);

            _lblActiveCodes = Theme.MakeLabel("Mã đang bật: 0", muted: true);
            _lblActiveCodes.Dock = DockStyle.Fill;
            _lblActiveCodes.AutoSize = false;
            _lblActiveCodes.Padding = new Padding(2, 4, 2, 0);

            codeRight.Controls.Add(_lblActiveCodes);
            codeRight.Controls.Add(codeBtns);
            codeSplit.Controls.Add(codeRight, 1, 0);
            grpCodes.Controls.Add(codeSplit);

            // 2. Batch Range & Rotating Concurrency Strip (Từ STT .. Đến STT + Luồng + Xoay Vòng)
            var batchPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 46,
                BackColor = Theme.BgCard,
                Padding = new Padding(8, 7, 8, 6)
            };
            batchPanel.Paint += (_, e) =>
            {
                using var pen = new Pen(Theme.Border);
                e.Graphics.DrawRectangle(pen, 0, 0, batchPanel.Width - 1, batchPanel.Height - 1);
            };

            var batchFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Color.Transparent };
            var lblFrom = Theme.MakeLabel("Từ:", bold: true); lblFrom.Margin = new Padding(0, 6, 2, 0);
            _numFromStt = Theme.MakeNumeric(1, 9999, 1, width: 48); _numFromStt.Margin = new Padding(0, 3, 5, 0);
            var lblTo = Theme.MakeLabel("Đến:", bold: true); lblTo.Margin = new Padding(0, 6, 2, 0);
            _numToStt = Theme.MakeNumeric(1, 9999, 199, width: 48); _numToStt.Margin = new Padding(0, 3, 5, 0);
            var lblTh = Theme.MakeLabel("Luồng:", bold: true); lblTh.Margin = new Padding(0, 6, 2, 0);
            _numThreads = Theme.MakeNumeric(1, 200, 100, width: 48); _numThreads.Margin = new Padding(0, 3, 6, 0);

            _numFromStt.ValueChanged += (_, _) => PersistBatchNumbers();
            _numToStt.ValueChanged += (_, _) => PersistBatchNumbers();
            _numThreads.ValueChanged += (_, _) => PersistBatchNumbers();

            var btnTickRange = Theme.MakeButton("Tích Dải", Theme.BgPanel, 0, 30);
            btnTickRange.Padding = new Padding(5, 0, 5, 0); btnTickRange.Margin = new Padding(0, 0, 4, 0);
            btnTickRange.Click += (_, _) => CheckByRange();
            _btnBatchHidden = Theme.MakeButton("Xoay Ẩn", Theme.AccentBlue, 0, 30);
            _btnBatchHidden.Padding = new Padding(6, 0, 6, 0); _btnBatchHidden.Margin = new Padding(0, 0, 4, 0);
            _btnBatchHidden.Click += (_, _) => ToggleBatchFromUi(headless: true);
            _btnBatchVisible = Theme.MakeButton("Xoay Hiện", Theme.AccentCyan, 0, 30);
            _btnBatchVisible.Padding = new Padding(6, 0, 6, 0); _btnBatchVisible.Margin = new Padding(0, 0, 4, 0);
            _btnBatchVisible.Click += (_, _) => ToggleBatchFromUi(headless: false);
            _btnOpenMonthlyBox = Theme.MakeButton("Mở Hòm Nạp ĐT", Theme.AccentPurple, 0, 30);
            _btnOpenMonthlyBox.Padding = new Padding(6, 0, 6, 0); _btnOpenMonthlyBox.Margin = new Padding(0, 0, 4, 0);
            _btnOpenMonthlyBox.Click += (_, _) => ToggleMonthlyBoxBatch();
            var btnGemStats = Theme.MakeButton("Thống Kê Ngọc", Theme.BgPanel, 0, 30);
            btnGemStats.Padding = new Padding(6, 0, 6, 0); btnGemStats.Margin = new Padding(0, 0, 4, 0);
            btnGemStats.ForeColor = Theme.TextPink;
            btnGemStats.Click += (_, _) => OpenGemStatsDialog();
            var btnStopAll = Theme.MakeButton("Dừng", Theme.AccentRed, 0, 30);
            btnStopAll.Padding = new Padding(6, 0, 6, 0); btnStopAll.Margin = new Padding(0, 0, 4, 0);
            btnStopAll.Click += (_, _) => { _mgr.StopAll(); _mgr.NotifyUI(); };

            _lblSelectionInfo = Theme.MakeLabel("Tích: 0/0", bold: true);
            _lblSelectionInfo.ForeColor = Theme.TextCyan;
            _lblSelectionInfo.Margin = new Padding(4, 6, 0, 0);

            batchFlow.Controls.AddRange(new Control[]
            {
                lblFrom, _numFromStt, lblTo, _numToStt, lblTh, _numThreads,
                btnTickRange, _btnBatchHidden, _btnBatchVisible, _btnOpenMonthlyBox, btnGemStats, btnStopAll, _lblSelectionInfo
            });
            batchPanel.Controls.Add(batchFlow);

            var batchGap = new Panel { Dock = DockStyle.Top, Height = 6, BackColor = Theme.BgRoot };

            // 3. Action + Filter Bar
            var bar = new Panel { Dock = DockStyle.Top, Height = 74, Padding = new Padding(0, 4, 0, 4) };
            var row1 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false };
            var btnAdd = Theme.MakeButton("+ Thêm Acc", Theme.AccentBlue, 0, 29);
            btnAdd.Click += (_, _) => AddAccount();
            var btnBulk = Theme.MakeButton("Nhập Loạt", Theme.BgPanel, 0, 29);
            btnBulk.Click += (_, _) => BulkImport();
            var btnTickAll = Theme.MakeButton("Tích Hết", Theme.BgPanel, 0, 29);
            btnTickAll.Click += (_, _) => CheckVisibleByPredicate(_ => true);
            var btnUntick = Theme.MakeButton("Bỏ Tích", Theme.BgPanel, 0, 29);
            btnUntick.Click += (_, _) => ClearChecks();
            var btnTickPend = Theme.MakeButton("Tích Chờ", Theme.BgPanel, 0, 29);
            btnTickPend.Click += (_, _) => CheckVisibleByPredicate(r => r.PendingCount > 0);
            var btnTickFail = Theme.MakeButton("Tích Có Lỗi", Theme.BgPanel, 0, 29);
            btnTickFail.Click += (_, _) => CheckVisibleByPredicate(r => r.FailCount > 0);
            var btnResetFail = Theme.MakeButton("Reset Mã Lỗi", Theme.AccentAmber, 0, 29);
            btnResetFail.Click += (_, _) => ResetFailedCodes();
            var btnResetAll = Theme.MakeButton("Reset Hết Mã", Theme.BgPanel, 0, 29);
            btnResetAll.Click += (_, _) => ResetAllCodes();
            var btnDelSel = Theme.MakeButton("Xóa Đã Tích", Theme.AccentRed, 0, 29);
            btnDelSel.Click += (_, _) => DeleteChecked();
            row1.Controls.AddRange(new Control[] { btnAdd, btnBulk, btnTickAll, btnUntick, btnTickPend, btnTickFail, btnResetFail, btnResetAll, btnDelSel });

            var row2 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32, WrapContents = false, Padding = new Padding(0, 3, 0, 0) };
            _cbServerFilter = Theme.MakeCombo(130);
            _cbServerFilter.Items.Add("Tất cả Server");
            _cbServerFilter.SelectedIndex = 0;
            _cbServerFilter.SelectedIndexChanged += (_, _) => RefreshGrid(_lastRows);

            _cbStatusFilter = Theme.MakeCombo(155);
            _cbStatusFilter.Items.AddRange(new object[] { "Tất cả trạng thái", "Đang chạy", "Còn mã chờ", "Đã xong hết", "Có mã lỗi", "Đã tích chọn", "Còn Hòm ĐT", "Đã mở Hòm ĐT" });
            _cbStatusFilter.SelectedIndex = 0;
            _cbStatusFilter.SelectedIndexChanged += (_, _) => RefreshGrid(_lastRows);

            _tbSearch = Theme.MakeTextBox(235, height: 26);
            _tbSearch.PlaceholderText = "Tìm tài khoản / nhân vật / mã...";
            _tbSearch.TextChanged += (_, _) => RefreshGrid(_lastRows);

            var btnRunHiddenSel = Theme.MakeButton("Chạy Ẩn Đã Tích", Theme.AccentCyan, 0, 28);
            btnRunHiddenSel.Margin = new Padding(8, 0, 6, 0);
            btnRunHiddenSel.Click += (_, _) => StartCheckedDirect(headless: true);
            var btnRunVisSel = Theme.MakeButton("Chạy Hiện Đã Tích", Theme.AccentGreen, 0, 28);
            btnRunVisSel.Click += (_, _) => StartCheckedDirect(headless: false);
            var btnStopSel = Theme.MakeButton("Dừng Đã Tích", Theme.BgPanel, 0, 28);
            btnStopSel.Click += (_, _) => StopChecked();

            row2.Controls.AddRange(new Control[] { _cbServerFilter, _cbStatusFilter, _tbSearch, btnRunHiddenSel, btnRunVisSel, btnStopSel });
            bar.Controls.Add(row2);
            bar.Controls.Add(row1);

            // 4. DataGridView with real Checkbox column + 58px per-code pill badges
            _grid = Theme.MakeGrid();
            _grid.Dock = DockStyle.Fill;
            _grid.RowTemplate.Height = 62;
            _grid.ShowCellToolTips = true;

            var colChk = new DataGridViewCheckBoxColumn
            {
                Name = "Sel", HeaderText = "☑", AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = 34, MinimumWidth = 34, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable
            };
            colChk.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            colChk.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;

            _grid.Columns.Add(colChk);
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Stt", HeaderText = "#", AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 38, MinimumWidth = 34, SortMode = DataGridViewColumnSortMode.NotSortable });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "User", HeaderText = "Tài khoản / NV", FillWeight = 120, MinimumWidth = 126, SortMode = DataGridViewColumnSortMode.NotSortable });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Server", HeaderText = "Server", AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 62, MinimumWidth = 56, SortMode = DataGridViewColumnSortMode.NotSortable });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "State", HeaderText = "Trạng thái & Map", FillWeight = 120, MinimumWidth = 120, SortMode = DataGridViewColumnSortMode.NotSortable });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Gems", HeaderText = "Ngọc / Hòm ĐT", FillWeight = 115, MinimumWidth = 108, SortMode = DataGridViewColumnSortMode.NotSortable });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Progress", HeaderText = "Kết quả từng mã (✓ OK · ● Dùng · ✗ Sai · Đúp xem)", FillWeight = 300, MinimumWidth = 260, SortMode = DataGridViewColumnSortMode.NotSortable });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Proxy", HeaderText = "Proxy / RAM", FillWeight = 95, MinimumWidth = 95, SortMode = DataGridViewColumnSortMode.NotSortable });

            _grid.CellFormatting += OnCellFormatting;
            _grid.CellPainting += OnCellPainting;
            _grid.CellToolTipTextNeeded += OnCellToolTipNeeded;
            _grid.CellClick += OnCellClick;
            _grid.ColumnHeaderMouseClick += OnColumnHeaderMouseClick;
            _grid.KeyDown += OnGridKeyDown;
            _grid.CellDoubleClick += OnCellDoubleClick;

            var ctx = new ContextMenuStrip { BackColor = Theme.BgPanel, ForeColor = Theme.TextPrimary };
            ctx.Items.Add("Xem Chi Tiết Từng Mã & Lý Do...", null, (_, _) => ShowSelectedDetails());
            ctx.Items.Add(new ToolStripSeparator());
            ctx.Items.Add("Chạy Ẩn (Rust IOCP)", null, (_, _) => StartContextAccounts(true));
            ctx.Items.Add("Chạy Hiện (Client Rust)", null, (_, _) => StartContextAccounts(false));
            ctx.Items.Add("Mở Hòm Nạp ĐT & Quét Ngọc (Ẩn)", null, (_, _) => StartContextMonthlyBox());
            ctx.Items.Add("Dừng Tài Khoản", null, (_, _) => StopContextAccounts());
            ctx.Items.Add(new ToolStripSeparator());
            ctx.Items.Add("Sửa Tài Khoản...", null, (_, _) => EditSelected());
            ctx.Items.Add("Reset Chỉ Mã Lỗi (Giữ OK & Đã dùng)", null, (_, _) => ResetFailedCodes(useContextFallback: true));
            ctx.Items.Add("Reset Toàn Bộ Mã", null, (_, _) => ResetAllCodes(useContextFallback: true));
            ctx.Items.Add("Xóa Tài Khoản", null, (_, _) => DeleteChecked(useContextFallback: true));
            _grid.ContextMenuStrip = ctx;

            Controls.Add(_grid);
            Controls.Add(bar);
            Controls.Add(batchPanel);
            Controls.Add(batchGap);
            Controls.Add(grpCodes);

            SyncSettingsFromStore();
        }

        public void SyncSettingsFromStore()
        {
            var cfg = _mgr.Store.GetSettings();
            int total = Math.Max(1, _mgr.Store.GetAccounts().Count);
            _suppressNumEvents = true;
            try
            {
                _numThreads.Value = Math.Clamp(cfg.MaxTabs, 1, 200);
                _numFromStt.Value = Math.Clamp(cfg.BatchFrom, 1, 9999);
                int toVal = cfg.BatchTo > 0 ? cfg.BatchTo : total;
                _numToStt.Value = Math.Clamp(toVal, 1, 9999);
            }
            finally { _suppressNumEvents = false; }
        }

        private void PersistBatchNumbers()
        {
            if (_suppressNumEvents) return;
            var cfg = _mgr.Store.GetSettings();
            int mt = (int)_numThreads.Value;
            int from = (int)_numFromStt.Value;
            int to = (int)_numToStt.Value;
            bool mtChanged = cfg.MaxTabs != mt;
            if (!mtChanged && cfg.BatchFrom == from && cfg.BatchTo == to) return;
            cfg.MaxTabs = mt;
            cfg.BatchFrom = from;
            cfg.BatchTo = to;
            if (mtChanged && mt >= 50 && cfg.StaggerMs > 300) cfg.StaggerMs = 250;
            _mgr.Store.SaveSettings(cfg);
            _mgr.NotifyUI();
        }

        public void SyncBatchUiState(DashboardSummary sum)
        {
            if (sum == null) return;
            bool runH = sum.BatchRunning && sum.BatchHeadless && !sum.BatchMonthlyBoxOnly;
            bool runV = sum.BatchRunning && !sum.BatchHeadless && !sum.BatchMonthlyBoxOnly;
            bool runM = sum.BatchRunning && sum.BatchMonthlyBoxOnly;
            _btnBatchHidden.Text = runH ? "Dừng Ẩn" : "Xoay Ẩn";
            _btnBatchHidden.BackColor = runH ? Theme.AccentAmber : Theme.AccentBlue;
            _btnBatchVisible.Text = runV ? "Dừng Hiện" : "Xoay Hiện";
            _btnBatchVisible.BackColor = runV ? Theme.AccentAmber : Theme.AccentCyan;
            _btnOpenMonthlyBox.Text = runM ? "Dừng Hòm ĐT" : "Mở Hòm Nạp ĐT";
            _btnOpenMonthlyBox.BackColor = runM ? Theme.AccentAmber : Theme.AccentPurple;
            UpdateSelectionLabel(sum);
        }

        public void ToggleBatchFromUi(bool headless) => StartOrToggleBatch(headless, openMonthlyBoxOnly: false);

        public void ToggleMonthlyBoxBatch() => StartOrToggleBatch(headless: true, openMonthlyBoxOnly: true);

        private void StartOrToggleBatch(bool headless, bool openMonthlyBoxOnly)
        {
            var sum = _mgr.GetSummary();
            if (sum.BatchRunning && sum.BatchMonthlyBoxOnly == openMonthlyBoxOnly && (openMonthlyBoxOnly || sum.BatchHeadless == headless))
            {
                _mgr.StopBatch();
                _mgr.NotifyUI();
                return;
            }
            try
            {
                int threads = (int)_numThreads.Value;
                List<string> scopeIds;
                string scopeLabel;
                if (_checkedIds.Count > 0)
                {
                    scopeIds = _lastRows.Where(r => _checkedIds.Contains(r.Account.ID)).Select(r => r.Account.ID).ToList();
                    scopeLabel = $"{scopeIds.Count} acc đã tích";
                }
                else
                {
                    var basis = _filteredRows.Count > 0 ? _filteredRows : _lastRows;
                    int from = (int)_numFromStt.Value;
                    int to = (int)_numToStt.Value;
                    scopeIds = BotManager.SelectAccountIdsByRange(basis, from, to);
                    int lo = Math.Clamp(Math.Min(from, to), 1, Math.Max(1, basis.Count));
                    int hi = Math.Clamp(Math.Max(from, to), 1, Math.Max(1, basis.Count));
                    scopeLabel = (lo == 1 && hi == _lastRows.Count && basis.Count == _lastRows.Count)
                        ? $"Toàn bộ 1–{hi}"
                        : $"STT {lo}–{hi} ({scopeIds.Count} acc)";
                }
                _mgr.StartBatch(headless, scopeIds, scopeLabel, maxTabsOverride: threads, openMonthlyBoxOnly: openMonthlyBoxOnly);
                _mgr.NotifyUI();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, openMonthlyBoxOnly ? "Không thể Mở Hòm Nạp ĐT" : "Không thể chạy Xoay Vòng", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        public void SyncGiftCodesFromStore(bool force = false)
        {
            var cfg = _mgr.Store.GetSettings();
            if (!_loadedCodesOnce || force)
            {
                _tbGiftCodes.Text = GiftCodeHelper.FormatGiftCodesText(cfg.GiftCodes);
                _loadedCodesOnce = true;
            }
            var enabled = cfg.GiftCodes.Where(r => r.Enabled).Select(r => r.Code).ToList();
            _lblActiveCodes.Text = enabled.Count == 0
                ? "Chưa có mã nào đang bật."
                : $"Đang bật ({enabled.Count}): {string.Join(" · ", enabled)}";
            RefreshServerFilterItems();
        }

        private void RefreshServerFilterItems()
        {
            string cur = _cbServerFilter.SelectedItem as string ?? "Tất cả Server";
            var svs = _mgr.Store.GetAccounts().Select(a => a.Server).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s).ToList();
            if (_cbServerFilter.Items.Count - 1 == svs.Count && svs.All(s => _cbServerFilter.Items.Contains(s))) return;
            _cbServerFilter.Items.Clear();
            _cbServerFilter.Items.Add("Tất cả Server");
            foreach (var s in svs) _cbServerFilter.Items.Add(s);
            int idx = _cbServerFilter.Items.IndexOf(cur);
            _cbServerFilter.SelectedIndex = idx >= 0 ? idx : 0;
        }

        private void SaveGiftCodes()
        {
            var cfg = _mgr.Store.GetSettings();
            cfg.GiftCodes = GiftCodeHelper.ParseGiftCodeLines(_tbGiftCodes.Text);
            _mgr.Store.SaveSettings(cfg);
            _mgr.BroadcastConfig();
            SyncGiftCodesFromStore(force: true);
            _mgr.AddLog("ok", "", "", $"Đã lưu & đồng bộ {cfg.GiftCodes.Count} mã GiftCode");
            _mgr.NotifyUI();
        }

        public void RefreshGrid(List<AccountRow> allRows)
        {
            _lastRows = allRows ?? new List<AccountRow>();
            var cfg = _mgr.Store.GetSettings();

            // Lần đầu nạp acc nếu batch_to == 0 -> tự điền đúng tổng acc
            if (!_initializedRangeOnce && _lastRows.Count > 0)
            {
                _initializedRangeOnce = true;
                if (cfg.BatchTo <= 0)
                {
                    _suppressNumEvents = true;
                    _numToStt.Value = Math.Clamp(_lastRows.Count, 1, 9999);
                    _suppressNumEvents = false;
                }
            }

            // Gỡ ID đã bị xóa khỏi tập _checkedIds
            var validIds = new HashSet<string>(_lastRows.Select(r => r.Account.ID), StringComparer.Ordinal);
            _checkedIds.RemoveWhere(id => !validIds.Contains(id));

            var proxyMap = _mgr.Store.GetProxies().ToDictionary(p => p.ID, p => $"{p.Host}:{p.Port}" + (ProxyEngine.IsStickyTemplate(p.Username) ? " [Sticky]" : ""), StringComparer.OrdinalIgnoreCase);
            string svFilter = _cbServerFilter.SelectedIndex > 0 ? (_cbServerFilter.SelectedItem as string ?? "") : "";
            int stFilter = _cbStatusFilter.SelectedIndex;
            string q = (_tbSearch.Text ?? "").Trim().ToLowerInvariant();

            var filtered = new List<AccountRow>(_lastRows.Count);
            foreach (var r in _lastRows)
            {
                if (!string.IsNullOrEmpty(svFilter) && !string.Equals(r.Account.Server, svFilter, StringComparison.OrdinalIgnoreCase)) continue;
                if (stFilter == 1 && !r.Runtime.Running) continue;
                if (stFilter == 2 && !(r.Account.Enabled && r.PendingCount > 0)) continue;
                if (stFilter == 3 && !(r.Applicable > 0 && r.PendingCount == 0)) continue;
                if (stFilter == 4 && r.FailCount == 0) continue;
                if (stFilter == 5 && !_checkedIds.Contains(r.Account.ID)) continue;
                int remBox = r.Runtime.HasGemsSnapshot ? r.Runtime.MonthlyBoxCount : r.Account.MonthlyBoxCount;
                if (stFilter == 6 && remBox <= 0) continue;
                if (stFilter == 7 && r.Account.MonthlyBoxOpened <= 0) continue;
                if (q.Length > 0 && !MatchesSearch(r, q)) continue;
                filtered.Add(r);
            }
            _filteredRows = filtered;

            bool sameOrder = (_grid.Rows.Count == filtered.Count);
            if (sameOrder)
            {
                for (int i = 0; i < filtered.Count; i++)
                {
                    if (!(_grid.Rows[i].Tag is AccountRow old) || old.Account.ID != filtered[i].Account.ID)
                    {
                        sameOrder = false;
                        break;
                    }
                }
            }

            if (sameOrder)
            {
                // Cập nhật tại chỗ — chống nuốt click checkbox và không giật cuộn khi 100 luồng đang chạy!
                for (int i = 0; i < filtered.Count; i++)
                    ApplyRowValues(_grid.Rows[i], i + 1, filtered[i], cfg, proxyMap);
                _grid.InvalidateColumn(_grid.Columns["Progress"].Index);
            }
            else
            {
                int firstDisplayed = _grid.FirstDisplayedScrollingRowIndex;
                _grid.SuspendLayout();
                _grid.Rows.Clear();
                for (int i = 0; i < filtered.Count; i++)
                {
                    int idx = _grid.Rows.Add();
                    _grid.Rows[idx].Height = 62;
                    ApplyRowValues(_grid.Rows[idx], i + 1, filtered[i], cfg, proxyMap);
                }
                if (firstDisplayed >= 0 && firstDisplayed < _grid.Rows.Count)
                {
                    try { _grid.FirstDisplayedScrollingRowIndex = firstDisplayed; } catch { }
                }
                _grid.ResumeLayout();
            }

            UpdateSelectionLabel(_mgr.GetSummary());
        }

        private static bool MatchesSearch(AccountRow r, string q)
        {
            if (r.Account.Username.ToLowerInvariant().Contains(q)) return true;
            if ((r.Account.CharName ?? "").ToLowerInvariant().Contains(q)) return true;
            if ((r.Account.LastStatusNote ?? "").ToLowerInvariant().Contains(q)) return true;
            if (r.Account.CodeResults != null)
            {
                foreach (var kv in r.Account.CodeResults)
                {
                    if (kv.Key.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
                    if ((kv.Value?.Message ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            return false;
        }

        private void ApplyRowValues(DataGridViewRow row, int stt, AccountRow r, Settings cfg, Dictionary<string, string> proxyMap)
        {
            bool isChecked = _checkedIds.Contains(r.Account.ID);
            string userCol = cfg.PrivacyMode ? $"Acc #{stt:00}" : r.Account.Username;
            string charName = !string.IsNullOrEmpty(r.Runtime.CharName) ? r.Runtime.CharName : r.Account.CharName;
            int bagFree = r.Runtime.Connected ? r.Runtime.BagFree : r.Account.BagFree;
            if (!string.IsNullOrEmpty(charName))
                userCol += $"\r\n{(cfg.PrivacyMode ? "***" : charName)} · Trống {bagFree}";

            string stateCol;
            if (r.Runtime.Running)
            {
                string mapStr = r.Runtime.MapID > 0 || !string.IsNullOrEmpty(r.Runtime.MapName) ? $"[M{r.Runtime.MapID} K{r.Runtime.ZoneID}] " : "";
                string mode = r.Runtime.Headless ? "ẨN" : "HIỆN";
                stateCol = $"[{mode}] {mapStr}{r.Runtime.StatusText}";
            }
            else
            {
                string tag = (r.Applicable > 0 && r.PendingCount == 0) ? "XONG" : $"Chờ {r.PendingCount}/{r.Applicable}";
                stateCol = string.IsNullOrWhiteSpace(r.Account.LastStatusNote) ? tag : $"{tag}\r\n{r.Account.LastStatusNote}";
            }

            string pxCol;
            if (!string.IsNullOrEmpty(r.Runtime.ActiveProxy)) pxCol = r.Runtime.ActiveProxy;
            else if (!string.IsNullOrEmpty(r.Account.CustomProxy)) pxCol = "Proxy riêng";
            else if (proxyMap.TryGetValue(r.Account.ProxyID ?? "", out var plbl)) pxCol = plbl;
            else if (string.Equals(r.Account.ProxyID, "home", StringComparison.OrdinalIgnoreCase)) pxCol = "Mạng gốc";
            else pxCol = "Tự động";
            if (!r.Runtime.Headless && r.Runtime.RamMB > 0) pxCol += $"\r\n{r.Runtime.RamMB} MB";

            bool hasGems = r.Runtime.HasGemsSnapshot || r.Account.GemsUpdatedAt > 0;
            int gGreen = r.Runtime.HasGemsSnapshot ? r.Runtime.GemsGreen : r.Account.GemsGreen;
            int gPink = r.Runtime.HasGemsSnapshot ? r.Runtime.GemsPink : r.Account.GemsPink;
            int mRem = r.Runtime.HasGemsSnapshot ? r.Runtime.MonthlyBoxCount : r.Account.MonthlyBoxCount;
            string gemsCol;
            if (!hasGems) gemsCol = "—";
            else
            {
                string boxNote = mRem > 0
                    ? $"Còn {mRem} Hòm ĐT"
                    : (r.Account.MonthlyBoxOpened > 0
                        ? $"✓ Mở {r.Account.MonthlyBoxOpened} (+{r.Account.MonthlyBoxPinkGain:N0} H)"
                        : "0 Hòm ĐT");
                gemsCol = $"{gGreen:N0} X · {gPink:N0} H\r\n{boxNote}";
            }

            SetIfChanged(row.Cells["Sel"], isChecked);
            SetIfChanged(row.Cells["Stt"], stt);
            SetIfChanged(row.Cells["User"], userCol);
            SetIfChanged(row.Cells["Server"], r.Account.Server);
            SetIfChanged(row.Cells["State"], stateCol);
            SetIfChanged(row.Cells["Gems"], gemsCol);
            SetIfChanged(row.Cells["Progress"], $"{r.OkCount} OK · {r.UsedCount} Đã dùng · {r.FailCount} Sai/Lỗi");
            SetIfChanged(row.Cells["Proxy"], pxCol);
            row.Tag = r;
        }

        private static void SetIfChanged(DataGridViewCell cell, object val)
        {
            if (!Equals(cell.Value, val)) cell.Value = val;
        }

        private void OnCellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _grid.Rows.Count) return;
            if (!(_grid.Rows[e.RowIndex].Tag is AccountRow r)) return;
            string col = _grid.Columns[e.ColumnIndex].Name;
            if (col == "User" || col == "State" || col == "Gems" || col == "Proxy")
                e.CellStyle.WrapMode = DataGridViewTriState.True;
            if (col == "Gems")
            {
                bool scanned = r.Runtime.HasGemsSnapshot || r.Account.GemsUpdatedAt > 0;
                int rem = r.Runtime.HasGemsSnapshot ? r.Runtime.MonthlyBoxCount : r.Account.MonthlyBoxCount;
                e.CellStyle.ForeColor = !scanned ? Theme.TextMuted : (rem > 0 ? Theme.TextAmber : Theme.TextPink);
            }
            if (col == "State")
            {
                if (r.Runtime.Running) e.CellStyle.ForeColor = Theme.TextCyan;
                else if (r.Applicable > 0 && r.PendingCount == 0) e.CellStyle.ForeColor = Theme.TextGreen;
                else if (r.FailCount > 0) e.CellStyle.ForeColor = Theme.TextAmber;
            }
        }

        private void OnCellPainting(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            if (_grid.Columns[e.ColumnIndex].Name != "Progress") return;
            if (!(_grid.Rows[e.RowIndex].Tag is AccountRow r)) return;
            CodeBadgeRenderer.PaintProgressCell(e, r, _mgr.Store.GetSettings().GiftCodes);
        }

        private void OnCellToolTipNeeded(object sender, DataGridViewCellToolTipTextNeededEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _grid.Rows.Count) return;
            if (!(_grid.Rows[e.RowIndex].Tag is AccountRow r)) return;
            if (_grid.Columns[e.ColumnIndex].Name == "Progress")
                e.ToolTipText = CodeBadgeRenderer.BuildToolTip(r, _mgr.Store.GetSettings().GiftCodes);
        }
    }
}
