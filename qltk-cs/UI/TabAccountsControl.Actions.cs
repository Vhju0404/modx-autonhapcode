using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using ModX.AutoNhapCode.Core;
using ModX.AutoNhapCode.Models;

namespace ModX.AutoNhapCode.UI
{
    public sealed partial class TabAccountsControl
    {
        private void OnCellClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != _grid.Columns["Sel"].Index) return;
            if (!(_grid.Rows[e.RowIndex].Tag is AccountRow r)) return;

            bool targetState = !_checkedIds.Contains(r.Account.ID);
            if ((ModifierKeys & Keys.Shift) != 0 && _lastCheckedRowIdx >= 0 && _lastCheckedRowIdx < _grid.Rows.Count)
            {
                int lo = Math.Min(_lastCheckedRowIdx, e.RowIndex);
                int hi = Math.Max(_lastCheckedRowIdx, e.RowIndex);
                for (int i = lo; i <= hi; i++)
                {
                    if (_grid.Rows[i].Tag is AccountRow row)
                    {
                        if (targetState) _checkedIds.Add(row.Account.ID);
                        else _checkedIds.Remove(row.Account.ID);
                        _grid.Rows[i].Cells["Sel"].Value = targetState;
                    }
                }
            }
            else
            {
                if (targetState) _checkedIds.Add(r.Account.ID);
                else _checkedIds.Remove(r.Account.ID);
                _grid.Rows[e.RowIndex].Cells["Sel"].Value = targetState;
            }
            _lastCheckedRowIdx = e.RowIndex;
            UpdateSelectionLabel(_mgr.GetSummary());
        }

        private void OnColumnHeaderMouseClick(object sender, DataGridViewCellMouseEventArgs e)
        {
            if (e.ColumnIndex != _grid.Columns["Sel"].Index || _filteredRows.Count == 0) return;
            bool allChecked = _filteredRows.All(r => _checkedIds.Contains(r.Account.ID));
            foreach (var r in _filteredRows)
            {
                if (allChecked) _checkedIds.Remove(r.Account.ID);
                else _checkedIds.Add(r.Account.ID);
            }
            for (int i = 0; i < _grid.Rows.Count; i++)
                if (_grid.Rows[i].Tag is AccountRow r) _grid.Rows[i].Cells["Sel"].Value = _checkedIds.Contains(r.Account.ID);
            UpdateSelectionLabel(_mgr.GetSummary());
        }

        private void OnGridKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Space || _grid.SelectedRows.Count == 0) return;
            e.Handled = true;
            bool anyUnchecked = false;
            foreach (DataGridViewRow row in _grid.SelectedRows)
                if (row.Tag is AccountRow r && !_checkedIds.Contains(r.Account.ID)) { anyUnchecked = true; break; }
            foreach (DataGridViewRow row in _grid.SelectedRows)
            {
                if (row.Tag is AccountRow r)
                {
                    if (anyUnchecked) _checkedIds.Add(r.Account.ID);
                    else _checkedIds.Remove(r.Account.ID);
                    row.Cells["Sel"].Value = anyUnchecked;
                }
            }
            UpdateSelectionLabel(_mgr.GetSummary());
        }

        private void OnCellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex == _grid.Columns["Sel"].Index) return;
            if (!(_grid.Rows[e.RowIndex].Tag is AccountRow r)) return;
            string col = _grid.Columns[e.ColumnIndex].Name;
            if (col == "Progress")
                CodeBadgeRenderer.ShowCodeDetailsDialog(this, r, _mgr.Store.GetSettings().GiftCodes);
            else if (col == "Gems")
                OpenGemStatsDialog();
            else
                EditAccount(r.Account.ID);
        }

        public void OpenGemStatsDialog()
        {
            using var dlg = new GemStatsDialog(_mgr);
            dlg.ShowDialog(this);
        }

        private void StartContextMonthlyBox()
        {
            var ids = GetTargetIds(useContextFallback: true);
            if (ids.Count == 0) return;
            _mgr.StartAccountsStaggered(ids, headlessOverride: true, openMonthlyBoxOnly: true);
        }

        private void CheckByRange()
        {
            var ids = BotManager.SelectAccountIdsByRange(_filteredRows, (int)_numFromStt.Value, (int)_numToStt.Value);
            _checkedIds.Clear();
            foreach (var id in ids) _checkedIds.Add(id);
            SyncCheckboxColumnVisual();
        }

        private void CheckVisibleByPredicate(Func<AccountRow, bool> pred)
        {
            _checkedIds.Clear();
            foreach (var r in _filteredRows)
                if (pred(r)) _checkedIds.Add(r.Account.ID);
            SyncCheckboxColumnVisual();
        }

        private void ClearChecks()
        {
            _checkedIds.Clear();
            SyncCheckboxColumnVisual();
        }

        private void SyncCheckboxColumnVisual()
        {
            for (int i = 0; i < _grid.Rows.Count; i++)
                if (_grid.Rows[i].Tag is AccountRow r) _grid.Rows[i].Cells["Sel"].Value = _checkedIds.Contains(r.Account.ID);
            UpdateSelectionLabel(_mgr.GetSummary());
        }

        private void UpdateSelectionLabel(DashboardSummary sum)
        {
            if (sum != null && sum.BatchRunning)
            {
                string lbl = string.IsNullOrWhiteSpace(sum.BatchScopeLabel) ? "Toàn bộ" : sum.BatchScopeLabel;
                _lblSelectionInfo.Text = $"{lbl} · {_mgr.Store.GetSettings().MaxTabs}L";
                _lblSelectionInfo.ForeColor = sum.BatchMonthlyBoxOnly ? Theme.TextPink : Theme.TextGreen;
            }
            else
            {
                _lblSelectionInfo.Text = $"Tích: {_checkedIds.Count}/{_lastRows.Count}";
                _lblSelectionInfo.ForeColor = _checkedIds.Count > 0 ? Theme.TextAmber : Theme.TextCyan;
            }
        }

        private List<string> GetTargetIds(bool useContextFallback)
        {
            if (_checkedIds.Count > 0)
                return _lastRows.Where(r => _checkedIds.Contains(r.Account.ID)).Select(r => r.Account.ID).ToList();
            if (useContextFallback)
            {
                var set = new List<string>();
                foreach (DataGridViewRow row in _grid.SelectedRows)
                    if (row.Tag is AccountRow r) set.Add(r.Account.ID);
                return set;
            }
            return new List<string>();
        }

        private void ShowSelectedDetails()
        {
            if (_grid.SelectedRows.Count == 0) return;
            if (_grid.SelectedRows[0].Tag is AccountRow r)
                CodeBadgeRenderer.ShowCodeDetailsDialog(this, r, _mgr.Store.GetSettings().GiftCodes);
        }

        private void AddAccount()
        {
            using var dlg = new AccountEditDialog(null, _mgr.Store.GetServers(), _mgr.Store.GetProxies());
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            _mgr.Store.UpsertAccount(dlg.ResultAccount);
            _mgr.NotifyUI();
        }

        private void EditSelected()
        {
            string id = GetTargetIds(useContextFallback: true).FirstOrDefault();
            if (!string.IsNullOrEmpty(id)) EditAccount(id);
        }

        private void EditAccount(string id)
        {
            var acc = _mgr.Store.GetAccounts().FirstOrDefault(a => a.ID == id);
            if (acc == null) return;
            using var dlg = new AccountEditDialog(acc, _mgr.Store.GetServers(), _mgr.Store.GetProxies());
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            _mgr.Store.UpsertAccount(dlg.ResultAccount);
            _mgr.NotifyUI();
        }

        private void BulkImport()
        {
            using var dlg = new BulkImportDialog(_mgr.Store.GetServers(), _mgr.Store.GetProxies());
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            int imported = _mgr.Store.ImportAccounts(dlg.RawLines, dlg.SelectedServer, dlg.SelectedProxyId);
            _mgr.AddLog("ok", "", "", $"Nhập hàng loạt xong: {imported} tài khoản");
            _mgr.NotifyUI();
        }

        private void StartCheckedDirect(bool headless)
        {
            var ids = GetTargetIds(useContextFallback: false);
            if (ids.Count == 0) { MessageBox.Show(this, "Tích vào ô ☑ ít nhất 1 tài khoản (hoặc bấm Tích Dải / Xoay Vòng)!", "Chưa tích tài khoản"); return; }
            _mgr.StartAccountsStaggered(ids, headless);
        }

        private void StartContextAccounts(bool headless)
        {
            var ids = GetTargetIds(useContextFallback: true);
            if (ids.Count == 0) return;
            _mgr.StartAccountsStaggered(ids, headless);
        }

        private void StopChecked()
        {
            var ids = GetTargetIds(useContextFallback: false);
            if (ids.Count == 0) { MessageBox.Show(this, "Chưa tích chọn tài khoản nào để dừng!", "Thông báo"); return; }
            foreach (var id in ids) _mgr.StopAccount(id, "Dừng đã tích");
        }

        private void StopContextAccounts()
        {
            foreach (var id in GetTargetIds(useContextFallback: true)) _mgr.StopAccount(id, "Dừng thủ công");
        }

        private void ResetFailedCodes(bool useContextFallback = false)
        {
            var ids = GetTargetIds(useContextFallback);
            if (ids.Count == 0)
            {
                if (MessageBox.Show(this, "Chỉ xóa các mã SAI/LỖI của TOÀN BỘ tài khoản (giữ nguyên 100% mã OK và Đã dùng)?", "Reset Mã Lỗi", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                var (t, c) = _mgr.Store.ResetFailedAccountCodes(null, all: true);
                _mgr.NotifyResetCodes(null, all: true);
                _mgr.AddLog("ok", "", "", $"Đã reset {c} mã lỗi trên {t} tài khoản (giữ nguyên mã OK & Đã dùng)");
            }
            else
            {
                var (t, c) = _mgr.Store.ResetFailedAccountCodes(ids, all: false);
                _mgr.NotifyResetCodes(ids, all: false);
                _mgr.AddLog("ok", "", "", $"Đã reset {c} mã lỗi trên {t}/{ids.Count} tài khoản đã chọn");
            }
            _mgr.NotifyUI();
        }

        private void ResetAllCodes(bool useContextFallback = false)
        {
            var ids = GetTargetIds(useContextFallback);
            if (ids.Count == 0)
            {
                if (MessageBox.Show(this, "Xóa SẠCH trạng thái toàn bộ mã (kể cả OK & Đã dùng) của TẤT CẢ tài khoản?", "Reset Hết Mã", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                _mgr.Store.ResetAccountCodes(null, all: true);
                _mgr.NotifyResetCodes(null, all: true);
            }
            else
            {
                if (MessageBox.Show(this, $"Xóa SẠCH trạng thái toàn bộ mã của {ids.Count} tài khoản đã chọn?", "Reset Hết Mã", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                _mgr.Store.ResetAccountCodes(ids, all: false);
                _mgr.NotifyResetCodes(ids, all: false);
            }
            _mgr.NotifyUI();
        }

        private void DeleteChecked(bool useContextFallback = false)
        {
            var ids = GetTargetIds(useContextFallback);
            if (ids.Count == 0) { MessageBox.Show(this, "Tích vào ô ☑ ít nhất 1 tài khoản để xóa!", "Thông báo"); return; }
            if (MessageBox.Show(this, $"Xóa vĩnh viễn {ids.Count} tài khoản đã chọn?", "Xác nhận xóa", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            foreach (var id in ids) { _mgr.StopAccount(id, "Xóa tài khoản"); _checkedIds.Remove(id); }
            _mgr.Store.DeleteAccounts(ids);
            _mgr.NotifyUI();
        }
    }
}
