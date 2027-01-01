using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using ModX.AutoNhapCode.Core;
using ModX.AutoNhapCode.Models;

namespace ModX.AutoNhapCode.UI
{
    public sealed class GemStatsDialog : Form
    {
        private readonly BotManager _mgr;
        private readonly Label[] _kpiVals = new Label[5];
        private readonly ComboBox _cbFilter;
        private readonly TextBox _tbSearch;
        private readonly DataGridView _grid;
        private List<AccountRow> _rows = new List<AccountRow>();

        public GemStatsDialog(BotManager mgr)
        {
            _mgr = mgr;
            Text = "Thống Kê Ngọc Xanh · Hồng Ngọc & Hòm Nạp Đầu Tháng (ID 2011)";
            BackColor = Theme.BgRoot;
            ForeColor = Theme.TextPrimary;
            Font = Theme.FontBase;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(960, 620);
            MinimumSize = new Size(780, 480);

            // 5 KPI Cards
            var kpiBar = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 84,
                ColumnCount = 5,
                RowCount = 1,
                Padding = new Padding(10, 10, 10, 6),
                BackColor = Theme.BgRoot
            };
            string[] titles = { "Acc đã quét ngọc", "Tổng Ngọc Xanh", "Tổng Hồng Ngọc", "Hòm ĐT đã mở / còn", "Hồng nhận từ Hòm ĐT" };
            Color[] colors = { Theme.TextCyan, Theme.TextGreen, Theme.TextPink, Theme.TextAmber, Theme.TextPink };
            for (int i = 0; i < 5; i++)
            {
                kpiBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20f));
                var card = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgCard, Margin = new Padding(4, 0, 4, 0), Padding = new Padding(10, 6, 8, 6) };
                var lt = new Label { Text = titles[i], UseMnemonic = false, Font = Theme.FontSmall, ForeColor = Theme.TextMuted, Dock = DockStyle.Top, Height = 18 };
                var lv = new Label { Text = "0", UseMnemonic = false, Font = Theme.FontCardVal, ForeColor = colors[i], Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
                _kpiVals[i] = lv;
                card.Controls.Add(lv);
                card.Controls.Add(lt);
                kpiBar.Controls.Add(card, i, 0);
            }

            // Toolbar
            var tool = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 42,
                Padding = new Padding(14, 5, 14, 5),
                BackColor = Theme.BgRoot,
                WrapContents = false
            };
            _cbFilter = Theme.MakeCombo(165);
            _cbFilter.Items.AddRange(new object[] { "Tất cả tài khoản", "Đã quét ngọc", "Chưa quét ngọc", "Đã mở Hòm ĐT", "Còn Hòm ĐT" });
            _cbFilter.SelectedIndex = 0;
            _cbFilter.SelectedIndexChanged += (_, _) => PopulateGrid();
            _cbFilter.Margin = new Padding(0, 2, 8, 0);

            _tbSearch = Theme.MakeTextBox(220, height: 26);
            _tbSearch.PlaceholderText = "Tìm tài khoản / nhân vật...";
            _tbSearch.TextChanged += (_, _) => PopulateGrid();
            _tbSearch.Margin = new Padding(0, 2, 10, 0);

            var btnRefresh = Theme.MakeButton("Làm Mới", Theme.BgPanel, 0, 29);
            btnRefresh.Click += (_, _) => Reload();
            var btnCopy = Theme.MakeButton("Copy Báo Cáo", Theme.AccentBlue, 0, 29);
            btnCopy.Click += (_, _) => CopySummaryReport();
            var btnCsv = Theme.MakeButton("Xuất CSV", Theme.AccentGreen, 0, 29);
            btnCsv.Click += (_, _) => ExportCsv();
            var btnClose = Theme.MakeButton("Đóng", Theme.BgPanel, 0, 29);
            btnClose.Click += (_, _) => Close();

            tool.Controls.AddRange(new Control[] { _cbFilter, _tbSearch, btnRefresh, btnCopy, btnCsv, btnClose });

            // Grid
            var gridHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 2, 14, 12) };
            _grid = Theme.MakeGrid();
            _grid.Dock = DockStyle.Fill;
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Stt", HeaderText = "#", AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 44 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "User", HeaderText = "Tài khoản", FillWeight = 135, MinimumWidth = 110 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Char", HeaderText = "Nhân vật", FillWeight = 120, MinimumWidth = 95 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Server", HeaderText = "Server", AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 70 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Green", HeaderText = "Ngọc Xanh", FillWeight = 95, MinimumWidth = 85 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Pink", HeaderText = "Hồng Ngọc", FillWeight = 95, MinimumWidth = 85 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Box", HeaderText = "Hòm ĐT", FillWeight = 115, MinimumWidth = 105 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Gain", HeaderText = "Hồng từ Hòm", FillWeight = 100, MinimumWidth = 90 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Updated", HeaderText = "Cập nhật", FillWeight = 120, MinimumWidth = 110 });

            _grid.CellFormatting += (_, e) =>
            {
                if (e.RowIndex < 0) return;
                string col = _grid.Columns[e.ColumnIndex].Name;
                if (col == "Green") e.CellStyle.ForeColor = Theme.TextGreen;
                else if (col == "Pink" || col == "Gain") e.CellStyle.ForeColor = Theme.TextPink;
                else if (col == "Box") e.CellStyle.ForeColor = Theme.TextAmber;
            };

            gridHost.Controls.Add(_grid);
            Controls.Add(gridHost);
            Controls.Add(tool);
            Controls.Add(kpiBar);

            Reload();
        }

        private void Reload()
        {
            _rows = _mgr.GetRows();
            var sum = _mgr.GetSummary();
            _kpiVals[0].Text = $"{sum.GemsScannedAccounts}/{sum.TotalAccounts}";
            _kpiVals[1].Text = sum.TotalGemsGreen.ToString("N0");
            _kpiVals[2].Text = sum.TotalGemsPink.ToString("N0");
            _kpiVals[3].Text = $"{sum.TotalMonthlyBoxOpened} / {sum.TotalMonthlyBoxRemain}";
            _kpiVals[4].Text = $"+{sum.TotalMonthlyPinkGain:N0}";
            PopulateGrid();
        }

        private void PopulateGrid()
        {
            var cfg = _mgr.Store.GetSettings();
            int f = _cbFilter.SelectedIndex;
            string q = (_tbSearch.Text ?? "").Trim().ToLowerInvariant();
            _grid.SuspendLayout();
            _grid.Rows.Clear();
            int stt = 0;
            foreach (var r in _rows)
            {
                var a = r.Account;
                bool scanned = a.GemsUpdatedAt > 0 || r.Runtime.HasGemsSnapshot;
                int green = r.Runtime.HasGemsSnapshot ? r.Runtime.GemsGreen : a.GemsGreen;
                int pink = r.Runtime.HasGemsSnapshot ? r.Runtime.GemsPink : a.GemsPink;
                int remain = r.Runtime.HasGemsSnapshot ? r.Runtime.MonthlyBoxCount : a.MonthlyBoxCount;

                if (f == 1 && !scanned) continue;
                if (f == 2 && scanned) continue;
                if (f == 3 && a.MonthlyBoxOpened <= 0) continue;
                if (f == 4 && remain <= 0) continue;
                string charName = !string.IsNullOrEmpty(r.Runtime.CharName) ? r.Runtime.CharName : a.CharName;
                if (q.Length > 0 && !a.Username.ToLowerInvariant().Contains(q) && !(charName ?? "").ToLowerInvariant().Contains(q)) continue;

                stt++;
                string userText = cfg.PrivacyMode ? $"Acc #{stt:00}" : a.Username;
                string charText = cfg.PrivacyMode ? "***" : (charName ?? "");
                string boxText = !scanned ? "—" : (remain > 0 ? $"Mở {a.MonthlyBoxOpened} · Còn {remain}" : (a.MonthlyBoxOpened > 0 ? $"✓ Đã mở {a.MonthlyBoxOpened}" : "0"));
                string gainText = a.MonthlyBoxPinkGain > 0 ? $"+{a.MonthlyBoxPinkGain:N0}" : (a.MonthlyBoxGreenGain > 0 ? $"+{a.MonthlyBoxGreenGain:N0} X" : "—");
                string tsText = a.GemsUpdatedAt > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(a.GemsUpdatedAt).ToLocalTime().ToString("dd/MM HH:mm:ss")
                    : (r.Runtime.HasGemsSnapshot ? "Đang chạy" : "Chưa quét");

                _grid.Rows.Add(
                    stt,
                    userText,
                    charText,
                    a.Server,
                    scanned ? green.ToString("N0") : "—",
                    scanned ? pink.ToString("N0") : "—",
                    boxText,
                    gainText,
                    tsText
                );
            }
            _grid.ResumeLayout();
        }

        private void CopySummaryReport()
        {
            var sum = _mgr.GetSummary();
            var sb = new StringBuilder();
            sb.AppendLine($"=== THỐNG KÊ NGỌC MOD X ({DateTime.Now:dd/MM/yyyy HH:mm:ss}) ===");
            sb.AppendLine($"Acc đã quét: {sum.GemsScannedAccounts}/{sum.TotalAccounts}");
            sb.AppendLine($"Tổng Ngọc Xanh: {sum.TotalGemsGreen:N0}");
            sb.AppendLine($"Tổng Hồng Ngọc: {sum.TotalGemsPink:N0}");
            sb.AppendLine($"Hòm Nạp ĐT đã mở: {sum.TotalMonthlyBoxOpened} (còn lại: {sum.TotalMonthlyBoxRemain})");
            sb.AppendLine($"Hồng Ngọc nhận từ Hòm ĐT: +{sum.TotalMonthlyPinkGain:N0}");
            try
            {
                Clipboard.SetText(sb.ToString());
                MessageBox.Show(this, "Đã copy báo cáo tổng hợp ngọc vào Clipboard!", "Copy Báo Cáo", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Không copy được Clipboard: " + ex.Message, "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void ExportCsv()
        {
            using var sfd = new SaveFileDialog
            {
                Filter = "CSV (*.csv)|*.csv",
                FileName = $"thong_ke_ngoc_{DateTime.Now:yyyyMMdd_HHmm}.csv"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            var sb = new StringBuilder();
            sb.AppendLine("STT,Tài khoản,Nhân vật,Server,Ngọc Xanh,Hồng Ngọc,Hòm ĐT Đã Mở,Hòm ĐT Còn,Hồng Nhận Từ Hòm,Cập Nhật");
            int i = 0;
            foreach (var r in _rows)
            {
                i++;
                var a = r.Account;
                bool scanned = a.GemsUpdatedAt > 0 || r.Runtime.HasGemsSnapshot;
                int green = r.Runtime.HasGemsSnapshot ? r.Runtime.GemsGreen : a.GemsGreen;
                int pink = r.Runtime.HasGemsSnapshot ? r.Runtime.GemsPink : a.GemsPink;
                int remain = r.Runtime.HasGemsSnapshot ? r.Runtime.MonthlyBoxCount : a.MonthlyBoxCount;
                string ts = a.GemsUpdatedAt > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(a.GemsUpdatedAt).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "";
                sb.AppendLine($"{i},{Esc(a.Username)},{Esc(a.CharName)},{Esc(a.Server)},{(scanned ? green : 0)},{(scanned ? pink : 0)},{a.MonthlyBoxOpened},{remain},{a.MonthlyBoxPinkGain},{Esc(ts)}");
            }
            File.WriteAllText(sfd.FileName, sb.ToString(), new UTF8Encoding(true));
            MessageBox.Show(this, "Đã xuất file thống kê ngọc thành công:\n" + sfd.FileName, "Xuất CSV", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private static string Esc(string s)
        {
            s ??= "";
            return (s.Contains(',') || s.Contains('"') || s.Contains('\n')) ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }
    }
}
