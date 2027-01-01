using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;
using ModX.AutoNhapCode.Core;
using ModX.AutoNhapCode.Models;

namespace ModX.AutoNhapCode.UI
{
    public sealed class TabHistoryControl : UserControl
    {
        private readonly BotManager _mgr;
        private readonly ComboBox _cbStatus;
        private readonly DataGridView _gridHistory;
        private readonly ListBox _lbLogs;
        private int _lastHistCount = -1;
        private int _lastLogCount = -1;

        public TabHistoryControl(BotManager mgr)
        {
            _mgr = mgr;
            Dock = DockStyle.Fill;
            BackColor = Theme.BgRoot;
            Padding = new Padding(8);

            var split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                SplitterDistance = 330,
                BackColor = Theme.Border
            };

            // Top: History
            var pTop = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgRoot };
            var barTop = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(0, 2, 0, 4) };
            barTop.Controls.Add(Theme.MakeLabel("Lịch sử nhận Code:", bold: true));
            _cbStatus = Theme.MakeCombo(145);
            _cbStatus.Items.AddRange(new object[] { "Tất cả", "ok", "used", "invalid", "bag_full", "error" });
            _cbStatus.SelectedIndex = 0;
            _cbStatus.SelectedIndexChanged += (_, _) => RefreshHistory(force: true);
            barTop.Controls.Add(_cbStatus);

            var btnCsv = Theme.MakeButton("Xuất CSV", Theme.AccentGreen);
            btnCsv.Click += (_, _) => ExportCsv();
            var btnClearH = Theme.MakeButton("Xóa Lịch Sử", Theme.AccentRed);
            btnClearH.Click += (_, _) =>
            {
                if (MessageBox.Show(this, "Xóa toàn bộ lịch sử nhập code?", "Xác nhận", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                { _mgr.Store.ClearHistory(); RefreshHistory(force: true); }
            };
            barTop.Controls.Add(btnCsv);
            barTop.Controls.Add(btnClearH);

            _gridHistory = Theme.MakeGrid();
            _gridHistory.Dock = DockStyle.Fill;
            _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "Time", HeaderText = "Thời gian", FillWeight = 75 });
            _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "User", HeaderText = "Tài khoản / NV", FillWeight = 115 });
            _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "Server", HeaderText = "Server", FillWeight = 55 });
            _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "Code", HeaderText = "Mã Code", FillWeight = 85 });
            _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Kết quả", FillWeight = 65 });
            _gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "Msg", HeaderText = "Phản hồi Server", FillWeight = 220 });
            _gridHistory.CellFormatting += (_, e) =>
            {
                if (e.RowIndex < 0 || _gridHistory.Columns[e.ColumnIndex].Name != "Status") return;
                string st = (e.Value as string ?? "").ToLowerInvariant();
                if (st == "ok") e.CellStyle.ForeColor = Theme.TextGreen;
                else if (st == "used") e.CellStyle.ForeColor = Theme.TextAmber;
                else e.CellStyle.ForeColor = Theme.TextRed;
            };

            pTop.Controls.Add(_gridHistory);
            pTop.Controls.Add(barTop);
            split.Panel1.Controls.Add(pTop);

            // Bottom: Live Logs
            var pBot = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgRoot, Padding = new Padding(0, 4, 0, 0) };
            var barBot = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34 };
            barBot.Controls.Add(Theme.MakeLabel("Nhật ký hoạt động trực tiếp:", bold: true));
            var btnClearLog = Theme.MakeButton("Xóa Nhật Ký", Theme.BgPanel, 0, 28);
            btnClearLog.Click += (_, _) => { _mgr.ClearLogs(); RefreshLogs(force: true); };
            barBot.Controls.Add(btnClearLog);

            _lbLogs = new ListBox
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.BgCard,
                ForeColor = Theme.TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Font = Theme.FontMono,
                HorizontalScrollbar = true
            };
            pBot.Controls.Add(_lbLogs);
            pBot.Controls.Add(barBot);
            split.Panel2.Controls.Add(pBot);

            Controls.Add(split);
        }

        public void RefreshAll(bool force = false)
        {
            RefreshHistory(force);
            RefreshLogs(force);
        }

        private void RefreshHistory(bool force)
        {
            string st = _cbStatus.SelectedIndex > 0 ? (_cbStatus.SelectedItem as string ?? "") : "";
            var all = _mgr.Store.GetHistory(500);
            var list = string.IsNullOrEmpty(st) ? all : all.FindAll(h => string.Equals(h.Status, st, StringComparison.OrdinalIgnoreCase));
            if (!force && list.Count == _lastHistCount) return;
            _lastHistCount = list.Count;
            bool priv = _mgr.Store.GetSettings().PrivacyMode;

            _gridHistory.SuspendLayout();
            _gridHistory.Rows.Clear();
            foreach (var h in list)
            {
                string t = DateTimeOffset.FromUnixTimeMilliseconds(h.Timestamp).ToLocalTime().ToString("HH:mm:ss dd/MM");
                string u = priv ? "***" : (string.IsNullOrEmpty(h.CharName) ? h.Username : $"{h.Username} ({h.CharName})");
                string msg = h.BagDelta > 0 ? $"{h.Message} (+{h.BagDelta} VP)" : h.Message;
                _gridHistory.Rows.Add(t, u, h.Server, h.Code, h.Status.ToUpperInvariant(), msg);
            }
            _gridHistory.ResumeLayout();
        }

        private void RefreshLogs(bool force)
        {
            var logs = _mgr.GetLogs(200);
            if (!force && logs.Count == _lastLogCount && logs.Count > 0) return;
            _lastLogCount = logs.Count;
            bool priv = _mgr.Store.GetSettings().PrivacyMode;

            _lbLogs.BeginUpdate();
            _lbLogs.Items.Clear();
            foreach (var l in logs)
            {
                string who = string.IsNullOrEmpty(l.Username) ? "" : $"[{(priv ? "***" : l.Username)}] ";
                _lbLogs.Items.Add($"[{l.Time}] [{l.Level.ToUpperInvariant()}] {who}{l.Message}");
            }
            _lbLogs.EndUpdate();
        }

        private void ExportCsv()
        {
            using var sfd = new SaveFileDialog
            {
                Filter = "CSV (*.csv)|*.csv",
                FileName = $"giftcode_history_{DateTime.Now:yyyyMMdd_HHmm}.csv"
            };
            if (sfd.ShowDialog(this) != DialogResult.OK) return;
            File.WriteAllBytes(sfd.FileName, _mgr.Store.ExportHistoryCsv());
            MessageBox.Show(this, "Đã xuất file CSV thành công!", "Xuất CSV", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
