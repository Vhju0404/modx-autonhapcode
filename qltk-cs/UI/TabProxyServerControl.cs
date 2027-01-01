using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ModX.AutoNhapCode.Core;
using ModX.AutoNhapCode.Models;

namespace ModX.AutoNhapCode.UI
{
    public sealed class TabProxyServerControl : UserControl
    {
        private readonly BotManager _mgr;
        private readonly TextBox _tbProxyImport;
        private readonly ComboBox _cbProxyType;
        private readonly DataGridView _gridProxies;
        private readonly DataGridView _gridServers;
        private readonly TextBox _tbSvId, _tbSvName, _tbSvHost;
        private readonly NumericUpDown _numSvPort;
        private readonly Button _btnCheckAll;

        public TabProxyServerControl(BotManager mgr)
        {
            _mgr = mgr;
            Dock = DockStyle.Fill;
            BackColor = Theme.BgRoot;
            Padding = new Padding(8);

            var split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                SplitterDistance = 640,
                BackColor = Theme.Border
            };

            // LEFT: Proxies
            var grpPx = Theme.MakeGroup("Kho Proxy (Hỗ trợ Sticky -session-, HTTP / SOCKS5 · Fail-Closed)");
            grpPx.Dock = DockStyle.Fill;

            var pxTop = new Panel { Dock = DockStyle.Top, Height = 128 };
            _tbProxyImport = Theme.MakeTextBox(480, multiline: true, height: 74);
            _tbProxyImport.Dock = DockStyle.Top;
            _tbProxyImport.PlaceholderText = "Dán mỗi dòng 1 proxy: ip:port:user:pass hoặc socks5://user:pass@ip:port";

            var pxBtns = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, Padding = new Padding(0, 6, 0, 0) };
            _cbProxyType = Theme.MakeCombo(95);
            _cbProxyType.Items.AddRange(new object[] { "http", "socks5" });
            _cbProxyType.SelectedIndex = 0;

            var btnImport = Theme.MakeButton("+ Thêm Proxy", Theme.AccentBlue);
            btnImport.Click += (_, _) => ImportProxies();
            _btnCheckAll = Theme.MakeButton("Kiểm Tra LIVE/DIE", Theme.AccentCyan);
            _btnCheckAll.Click += async (_, _) => await CheckAllProxiesAsync();
            var btnAssign = Theme.MakeButton("Gán Đều Cho Acc", Theme.AccentGreen);
            btnAssign.Click += (_, _) => AssignProxiesToAccounts();
            var btnDelDie = Theme.MakeButton("Xóa Proxy DIE", Theme.AccentAmber);
            btnDelDie.Click += (_, _) =>
            {
                var deadIds = _mgr.Store.GetProxies().Where(p => p.Status == "die").Select(p => p.ID).ToList();
                int n = _mgr.Store.DeleteProxies(deadIds);
                _mgr.AddLog("warn", "", "", $"Đã xóa {n} proxy DIE");
                RefreshAll();
            };
            var btnDelSel = Theme.MakeButton("Xóa Chọn", Theme.AccentRed);
            btnDelSel.Click += (_, _) => DeleteSelectedProxies();

            pxBtns.Controls.AddRange(new Control[] { _cbProxyType, btnImport, _btnCheckAll, btnAssign, btnDelDie, btnDelSel });
            pxTop.Controls.Add(pxBtns);
            pxTop.Controls.Add(_tbProxyImport);

            _gridProxies = Theme.MakeGrid();
            _gridProxies.Dock = DockStyle.Fill;
            _gridProxies.Columns.Add(new DataGridViewTextBoxColumn { Name = "Type", HeaderText = "Loại", FillWeight = 48 });
            _gridProxies.Columns.Add(new DataGridViewTextBoxColumn { Name = "Endpoint", HeaderText = "Địa chỉ", FillWeight = 135 });
            _gridProxies.Columns.Add(new DataGridViewTextBoxColumn { Name = "Mode", HeaderText = "Kiểu", FillWeight = 62 });
            _gridProxies.Columns.Add(new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Trạng thái", FillWeight = 68 });
            _gridProxies.Columns.Add(new DataGridViewTextBoxColumn { Name = "Ping", HeaderText = "Ping", FillWeight = 55 });
            _gridProxies.CellFormatting += (_, e) =>
            {
                if (e.RowIndex < 0 || _gridProxies.Columns[e.ColumnIndex].Name != "Status") return;
                string s = (e.Value as string ?? "").ToLowerInvariant();
                if (s == "live") e.CellStyle.ForeColor = Theme.TextGreen;
                else if (s == "die") e.CellStyle.ForeColor = Theme.TextRed;
                else e.CellStyle.ForeColor = Theme.TextMuted;
            };

            grpPx.Controls.Add(_gridProxies);
            grpPx.Controls.Add(pxTop);
            split.Panel1.Controls.Add(grpPx);

            // RIGHT: Servers
            var grpSv = Theme.MakeGroup("Danh Sách Máy Chủ (21 SV Chính Thức + Custom)");
            grpSv.Dock = DockStyle.Fill;

            var svForm = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 74, Padding = new Padding(0, 2, 0, 4) };
            _tbSvId = Theme.MakeTextBox(75); _tbSvId.PlaceholderText = "Mã (sv16)";
            _tbSvName = Theme.MakeTextBox(115); _tbSvName.PlaceholderText = "Tên hiển thị";
            _tbSvHost = Theme.MakeTextBox(175); _tbSvHost.PlaceholderText = "Host / IP";
            _numSvPort = Theme.MakeNumeric(1, 65535, 14445, width: 78);
            var btnSvSave = Theme.MakeButton("Lưu SV", Theme.AccentBlue, 80, 28);
            btnSvSave.Click += (_, _) => UpsertServer();
            var btnSvDel = Theme.MakeButton("Xóa SV", Theme.AccentRed, 75, 28);
            btnSvDel.Click += (_, _) => DeleteSelectedServer();
            svForm.Controls.AddRange(new Control[] { _tbSvId, _tbSvName, _tbSvHost, _numSvPort, btnSvSave, btnSvDel });

            _gridServers = Theme.MakeGrid();
            _gridServers.Dock = DockStyle.Fill;
            _gridServers.MultiSelect = false;
            _gridServers.Columns.Add(new DataGridViewTextBoxColumn { Name = "ID", HeaderText = "Mã", FillWeight = 55 });
            _gridServers.Columns.Add(new DataGridViewTextBoxColumn { Name = "Name", HeaderText = "Tên Server", FillWeight = 95 });
            _gridServers.Columns.Add(new DataGridViewTextBoxColumn { Name = "Host", HeaderText = "Host / Domain", FillWeight = 165 });
            _gridServers.Columns.Add(new DataGridViewTextBoxColumn { Name = "Port", HeaderText = "Port", FillWeight = 55 });
            _gridServers.CellClick += (_, e) =>
            {
                if (e.RowIndex >= 0 && _gridServers.Rows[e.RowIndex].Tag is ServerConfig sv)
                {
                    _tbSvId.Text = sv.ID;
                    _tbSvName.Text = sv.Name;
                    _tbSvHost.Text = sv.Host;
                    _numSvPort.Value = Math.Clamp(sv.Port, 1, 65535);
                }
            };

            grpSv.Controls.Add(_gridServers);
            grpSv.Controls.Add(svForm);
            split.Panel2.Controls.Add(grpSv);

            Controls.Add(split);
            RefreshAll();
        }

        public void RefreshAll()
        {
            var proxies = _mgr.Store.GetProxies();
            _gridProxies.Rows.Clear();
            foreach (var p in proxies)
            {
                string mode = ProxyEngine.IsStickyTemplate(p.Username) ? "Sticky" : "Tĩnh";
                string ping = p.PingMs > 0 ? $"{p.PingMs}ms" : "—";
                int idx = _gridProxies.Rows.Add(p.Type.ToUpperInvariant(), $"{p.Host}:{p.Port}", mode, p.Status.ToUpperInvariant(), ping);
                _gridProxies.Rows[idx].Tag = p;
            }

            var servers = _mgr.Store.GetServers();
            _gridServers.Rows.Clear();
            foreach (var sv in servers)
            {
                int idx = _gridServers.Rows.Add(sv.ID, sv.Name, sv.Host, sv.Port);
                _gridServers.Rows[idx].Tag = sv;
            }
        }

        private void ImportProxies()
        {
            string raw = _tbProxyImport.Text;
            if (string.IsNullOrWhiteSpace(raw)) return;
            string defType = _cbProxyType.SelectedItem as string ?? "http";
            var parsed = new List<ProxyItem>();
            int errCnt = 0;
            foreach (var line in raw.Replace("\r\n", "\n").Split('\n'))
            {
                string t = line.Trim();
                if (t.Length == 0 || t.StartsWith("#")) continue;
                if (ProxyEngine.TryParseLine(t, defType, out var px, out _, out _)) parsed.Add(px);
                else errCnt++;
            }
            int added = _mgr.Store.AddProxies(parsed);
            _tbProxyImport.Text = "";
            _mgr.AddLog("ok", "", "", $"Đã thêm {added} proxy" + (errCnt > 0 ? $" ({errCnt} dòng lỗi)" : ""));
            RefreshAll();
        }

        private async Task CheckAllProxiesAsync()
        {
            var list = _mgr.Store.GetProxies();
            if (list.Count == 0) return;
            _btnCheckAll.Enabled = false;
            _btnCheckAll.Text = "Đang kiểm tra...";
            try
            {
                var checkedList = await ProxyEngine.CheckBatchAsync(list, "dragonsuper3.teamobi.com", 17001, 16, CancellationToken.None);
                foreach (var r in checkedList) _mgr.Store.UpdateProxyCheck(r.ID, r.Type, r.Status, r.PingMs);
                int liveCnt = checkedList.Count(r => r.Status == "live");
                _mgr.AddLog("ok", "", "", $"Kiểm tra xong {checkedList.Count} proxy: {liveCnt} LIVE · {checkedList.Count - liveCnt} DIE");
                RefreshAll();
            }
            finally
            {
                _btnCheckAll.Enabled = true;
                _btnCheckAll.Text = "Kiểm Tra LIVE/DIE";
            }
        }

        private void AssignProxiesToAccounts()
        {
            try
            {
                int n = _mgr.Store.AssignProxiesRoundRobin(Array.Empty<string>(), _mgr.Store.GetSettings().MaxAccPerProxy);
                _mgr.AddLog("ok", "", "", $"Đã phân bổ Proxy LIVE đều cho {n} tài khoản");
                _mgr.NotifyUI();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Gán Proxy", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void DeleteSelectedProxies()
        {
            var ids = new List<string>();
            foreach (DataGridViewRow row in _gridProxies.SelectedRows)
                if (row.Tag is ProxyItem p) ids.Add(p.ID);
            if (ids.Count == 0) return;
            _mgr.Store.DeleteProxies(ids);
            RefreshAll();
        }

        private void UpsertServer()
        {
            try
            {
                _mgr.Store.UpsertServer(new ServerConfig
                {
                    ID = _tbSvId.Text.Trim(),
                    Name = _tbSvName.Text.Trim(),
                    Host = _tbSvHost.Text.Trim(),
                    Port = (int)_numSvPort.Value
                });
                RefreshAll();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Lỗi Server", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void DeleteSelectedServer()
        {
            if (_gridServers.SelectedRows.Count == 0) return;
            if (!(_gridServers.SelectedRows[0].Tag is ServerConfig sv)) return;
            _mgr.Store.DeleteServer(sv.ID);
            RefreshAll();
        }
    }
}
