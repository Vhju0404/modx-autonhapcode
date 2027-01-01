using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ModX.AutoNhapCode.Core;
using ModX.AutoNhapCode.Models;

namespace ModX.AutoNhapCode.UI
{
    public sealed class AccountEditDialog : Form
    {
        private readonly TextBox _tbUser;
        private readonly TextBox _tbPass;
        private readonly ComboBox _cbServer;
        private readonly ComboBox _cbProxy;
        private readonly TextBox _tbCustomProxy;
        private readonly TextBox _tbNote;
        private readonly CheckBox _chkEnabled;

        public Account ResultAccount { get; private set; }

        public AccountEditDialog(Account existing, List<ServerConfig> servers, List<ProxyItem> proxies)
        {
            Text = existing == null ? "Thêm Tài Khoản Mới" : $"Sửa Tài Khoản: {existing.Username}";
            BackColor = Theme.BgRoot;
            ForeColor = Theme.TextPrimary;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(460, 345);
            Font = Theme.FontBase;

            var tbl = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(14),
                ColumnCount = 2,
                RowCount = 8
            };
            tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
            tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            _tbUser = Theme.MakeTextBox(280);
            _tbUser.Dock = DockStyle.Fill;
            _tbUser.Text = existing?.Username ?? "";

            _tbPass = Theme.MakeTextBox(280);
            _tbPass.Dock = DockStyle.Fill;
            _tbPass.UseSystemPasswordChar = true;
            _tbPass.PlaceholderText = existing == null ? "Nhập mật khẩu..." : "(Để trống giữ nguyên mật khẩu cũ)";

            _cbServer = Theme.MakeCombo(280);
            _cbServer.Dock = DockStyle.Fill;
            foreach (var sv in servers) _cbServer.Items.Add(new ComboItem(sv.ID, $"{sv.Name} ({sv.ID})"));
            SelectCombo(_cbServer, existing?.Server ?? "super3");

            _cbProxy = Theme.MakeCombo(280);
            _cbProxy.Dock = DockStyle.Fill;
            _cbProxy.Items.Add(new ComboItem("auto", "Tự động phân bổ kho Proxy"));
            _cbProxy.Items.Add(new ComboItem("home", "Mạng gốc (không qua Proxy)"));
            foreach (var p in proxies)
                _cbProxy.Items.Add(new ComboItem(p.ID, $"{p.Type.ToUpperInvariant()} {p.Host}:{p.Port} [{p.Status.ToUpperInvariant()}]"));
            SelectCombo(_cbProxy, existing?.ProxyID ?? "auto");

            _tbCustomProxy = Theme.MakeTextBox(280);
            _tbCustomProxy.Dock = DockStyle.Fill;
            _tbCustomProxy.Text = existing?.CustomProxy ?? "";
            _tbCustomProxy.PlaceholderText = "Tùy chọn: ip:port:user:pass hoặc socks5://...";

            _tbNote = Theme.MakeTextBox(280);
            _tbNote.Dock = DockStyle.Fill;
            _tbNote.Text = existing?.Note ?? "";

            _chkEnabled = Theme.MakeCheck("Bật tài khoản này trong vòng chạy Batch", existing?.Enabled ?? true);

            void AddRow(int r, string lbl, Control ctl)
            {
                var l = Theme.MakeLabel(lbl);
                l.Anchor = AnchorStyles.Left;
                tbl.Controls.Add(l, 0, r);
                tbl.Controls.Add(ctl, 1, r);
            }

            AddRow(0, "Tài khoản:", _tbUser);
            AddRow(1, "Mật khẩu:", _tbPass);
            AddRow(2, "Máy chủ:", _cbServer);
            AddRow(3, "Proxy kho:", _cbProxy);
            AddRow(4, "Proxy riêng:", _tbCustomProxy);
            AddRow(5, "Ghi chú:", _tbNote);
            tbl.Controls.Add(_chkEnabled, 1, 6);

            var btns = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
            var btnCancel = Theme.MakeButton("Hủy", Theme.BgPanel, 90);
            btnCancel.DialogResult = DialogResult.Cancel;
            var btnSave = Theme.MakeButton("Lưu", Theme.AccentBlue, 110);
            btnSave.Click += (_, _) =>
            {
                string user = _tbUser.Text.Trim();
                if (string.IsNullOrEmpty(user))
                {
                    MessageBox.Show(this, "Vui lòng nhập tên tài khoản!", "Thiếu thông tin", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (existing == null && string.IsNullOrEmpty(_tbPass.Text))
                {
                    MessageBox.Show(this, "Vui lòng nhập mật khẩu cho tài khoản mới!", "Thiếu thông tin", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                ResultAccount = new Account
                {
                    ID = existing?.ID ?? "",
                    Username = user,
                    Password = _tbPass.Text,
                    Server = (_cbServer.SelectedItem as ComboItem)?.Value ?? "sv1",
                    ProxyID = (_cbProxy.SelectedItem as ComboItem)?.Value ?? "auto",
                    CustomProxy = _tbCustomProxy.Text.Trim(),
                    Note = _tbNote.Text.Trim(),
                    Enabled = _chkEnabled.Checked
                };
                DialogResult = DialogResult.OK;
                Close();
            };
            btns.Controls.Add(btnCancel);
            btns.Controls.Add(btnSave);
            tbl.Controls.Add(btns, 0, 7);
            tbl.SetColumnSpan(btns, 2);

            Controls.Add(tbl);
            AcceptButton = btnSave;
            CancelButton = btnCancel;
        }

        private static void SelectCombo(ComboBox cb, string val)
        {
            for (int i = 0; i < cb.Items.Count; i++)
                if (cb.Items[i] is ComboItem it && string.Equals(it.Value, val, StringComparison.OrdinalIgnoreCase))
                { cb.SelectedIndex = i; return; }
            if (cb.Items.Count > 0) cb.SelectedIndex = 0;
        }

        private sealed class ComboItem
        {
            public string Value { get; }
            public string Label { get; }
            public ComboItem(string v, string l) { Value = v; Label = l; }
            public override string ToString() => Label;
        }
    }

    public sealed class BulkImportDialog : Form
    {
        private readonly ComboBox _cbServer;
        private readonly ComboBox _cbProxy;
        private readonly TextBox _tbLines;

        public string SelectedServer => (_cbServer.SelectedItem as string)?.Split('|')[0].Trim() ?? "super3";
        public string SelectedProxyId { get; private set; } = "auto";
        public string RawLines => _tbLines.Text;

        public BulkImportDialog(List<ServerConfig> servers, List<ProxyItem> proxies)
        {
            Text = "Nhập Tài Khoản Hàng Loạt";
            BackColor = Theme.BgRoot;
            ForeColor = Theme.TextPrimary;
            FormBorderStyle = FormBorderStyle.Sizable;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(560, 420);
            MinimumSize = new Size(460, 340);
            Font = Theme.FontBase;

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(12, 8, 12, 4) };
            top.Controls.Add(Theme.MakeLabel("Server mặc định:"));
            _cbServer = Theme.MakeCombo(160);
            foreach (var sv in servers) _cbServer.Items.Add($"{sv.ID} | {sv.Name}");
            int defIdx = servers.FindIndex(s => s.ID == "super3");
            _cbServer.SelectedIndex = defIdx >= 0 ? defIdx : 0;
            top.Controls.Add(_cbServer);

            top.Controls.Add(Theme.MakeLabel("  Proxy:"));
            _cbProxy = Theme.MakeCombo(170);
            var pxVals = new List<string> { "auto", "home" };
            _cbProxy.Items.Add("Tự động (Auto)");
            _cbProxy.Items.Add("Mạng gốc (Home)");
            foreach (var p in proxies) { pxVals.Add(p.ID); _cbProxy.Items.Add($"{p.Type.ToUpperInvariant()} {p.Host}:{p.Port}"); }
            _cbProxy.SelectedIndex = 0;
            _cbProxy.SelectedIndexChanged += (_, _) =>
            {
                int i = _cbProxy.SelectedIndex;
                SelectedProxyId = (i >= 0 && i < pxVals.Count) ? pxVals[i] : "auto";
            };
            top.Controls.Add(_cbProxy);

            var hint = Theme.MakeLabel("Mỗi dòng 1 acc:  taikhoan|matkhau  hoặc  taikhoan|matkhau|server|proxy_rieng", muted: true);
            hint.Dock = DockStyle.Top;
            hint.Padding = new Padding(12, 2, 12, 6);

            _tbLines = Theme.MakeTextBox(500, multiline: true, height: 240);
            _tbLines.Dock = DockStyle.Fill;

            var pad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 8) };
            pad.Controls.Add(_tbLines);

            var bot = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12, 6, 12, 8) };
            var btnCancel = Theme.MakeButton("Hủy", Theme.BgPanel, 90);
            btnCancel.DialogResult = DialogResult.Cancel;
            var btnOk = Theme.MakeButton("Nhập Danh Sách", Theme.AccentGreen, 145);
            btnOk.Click += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(_tbLines.Text))
                {
                    MessageBox.Show(this, "Vui lòng dán danh sách tài khoản!", "Trống", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                DialogResult = DialogResult.OK;
                Close();
            };
            bot.Controls.Add(btnCancel);
            bot.Controls.Add(btnOk);

            Controls.Add(pad);
            Controls.Add(hint);
            Controls.Add(top);
            Controls.Add(bot);
            CancelButton = btnCancel;
        }
    }
}
