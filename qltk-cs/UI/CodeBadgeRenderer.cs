using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using ModX.AutoNhapCode.Models;

namespace ModX.AutoNhapCode.UI
{
    public sealed class CodeBadgeItem
    {
        public string Code { get; set; } = "";
        public string Status { get; set; } = AppConstants.CodeStatusPending;
        public string Message { get; set; } = "";
        public int BagDelta { get; set; }
        public long UpdatedAt { get; set; }
        public bool IsActive { get; set; }
    }

    /// <summary>
    /// Vẽ badge từng mã GiftCode (OK xanh / Đã dùng vàng / Sai-Lỗi đỏ / Chờ xám / Đang chạy cyan),
    /// tooltip phản hồi thật của server và hộp thoại chi tiết từng mã.
    /// </summary>
    public static class CodeBadgeRenderer
    {
        private static readonly Font FontSummary = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        private static readonly Font FontPill = new Font("Segoe UI", 8.0f, FontStyle.Bold);

        private static readonly Color BgOk = Color.FromArgb(20, 83, 45);
        private static readonly Color BdOk = Color.FromArgb(34, 197, 94);
        private static readonly Color FgOk = Color.FromArgb(134, 239, 172);

        private static readonly Color BgUsed = Color.FromArgb(69, 39, 10);
        private static readonly Color BdUsed = Color.FromArgb(217, 119, 6);
        private static readonly Color FgUsed = Color.FromArgb(253, 224, 71);

        private static readonly Color BgFail = Color.FromArgb(76, 15, 28);
        private static readonly Color BdFail = Color.FromArgb(239, 68, 68);
        private static readonly Color FgFail = Color.FromArgb(252, 165, 165);

        private static readonly Color BgAct = Color.FromArgb(12, 74, 110);
        private static readonly Color BdAct = Color.FromArgb(56, 189, 248);
        private static readonly Color FgAct = Color.FromArgb(186, 230, 253);

        private static readonly Color BgPend = Color.FromArgb(30, 41, 59);
        private static readonly Color BdPend = Color.FromArgb(71, 85, 105);
        private static readonly Color FgPend = Color.FromArgb(203, 213, 225);

        public static List<CodeBadgeItem> BuildBadges(AccountRow row, IReadOnlyList<GiftCodeRule> rules)
        {
            var list = new List<CodeBadgeItem>();
            if (row?.Account == null) return list;
            var app = GiftCodeHelper.ApplicableCodesForServer(rules, row.Account.Server);
            string curCode = (row.Runtime != null && row.Runtime.Running) ? (row.Runtime.CurrentCode ?? "").Trim() : "";

            foreach (var code in app)
            {
                bool active = !string.IsNullOrEmpty(curCode) && string.Equals(curCode, code, StringComparison.OrdinalIgnoreCase);
                string status = AppConstants.CodeStatusPending;
                string msg = "";
                int delta = 0;
                long ts = 0;
                if (row.Account.CodeResults != null && row.Account.CodeResults.TryGetValue(code.ToLowerInvariant(), out var res) && res != null)
                {
                    status = GiftCodeHelper.NormalizeGiftCodeStatus(res.Status);
                    msg = res.Message ?? "";
                    delta = res.BagDelta;
                    ts = res.UpdatedAt;
                }
                list.Add(new CodeBadgeItem
                {
                    Code = code, Status = status, Message = msg,
                    BagDelta = delta, UpdatedAt = ts, IsActive = active
                });
            }

            // Nhóm rõ ràng theo thứ tự trực quan: Đang nhập -> OK -> Đã dùng -> Chờ -> Sai/Lỗi
            return list
                .Select((item, idx) => (item, idx, rank: BadgeSortRank(item)))
                .OrderBy(x => x.rank).ThenBy(x => x.idx)
                .Select(x => x.item)
                .ToList();
        }

        private static int BadgeSortRank(CodeBadgeItem b)
        {
            if (b.IsActive) return 0;
            return b.Status switch
            {
                AppConstants.CodeStatusOK => 1,
                AppConstants.CodeStatusUsed => 2,
                AppConstants.CodeStatusPending => 3,
                _ => 4
            };
        }

        public static void PaintProgressCell(DataGridViewCellPaintingEventArgs e, AccountRow row, IReadOnlyList<GiftCodeRule> rules)
        {
            if (e.RowIndex < 0 || row == null) return;
            e.Handled = true;
            e.PaintBackground(e.CellBounds, (e.State & DataGridViewElementStates.Selected) != 0);

            var g = e.Graphics;
            var prevSmooth = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var bounds = e.CellBounds;
            int padX = 6, padY = 3;
            int availW = Math.Max(40, bounds.Width - padX * 2);

            // Dòng 1: tóm tắt nhanh số lượng
            string summary = $"{row.OkCount} OK · {row.UsedCount} Đã dùng · {row.FailCount} Sai/Lỗi";
            if (row.PendingCount > 0) summary += $" · {row.PendingCount} Chờ";
            if (row.Runtime != null && row.Runtime.Running && !string.IsNullOrEmpty(row.Runtime.CurrentCode))
                summary = $"▶ {row.Runtime.CurrentCode}  |  " + summary;

            Color sumColor = Theme.TextMuted;
            if (row.Runtime != null && row.Runtime.Running) sumColor = Theme.TextCyan;
            else if (row.OkCount > 0 && row.FailCount == 0 && row.PendingCount == 0) sumColor = Theme.TextGreen;
            else if (row.FailCount > 0) sumColor = Theme.TextAmber;

            var sumRect = new Rectangle(bounds.X + padX, bounds.Y + padY, availW, 15);
            TextRenderer.DrawText(g, summary, FontSummary, sumRect, sumColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            // Dòng 2..3: các pill chi tiết từng mã (vừa trọn 2 dòng trong ô cao 62px kể cả ở 1040px)
            var badges = BuildBadges(row, rules);
            int curX = bounds.X + padX;
            int curY = bounds.Y + padY + 17;
            int pillH = 17;
            int gapX = 4, gapY = 3;
            int maxY = bounds.Bottom - pillH - 2;
            int rightLimit = bounds.Right - padX;

            for (int i = 0; i < badges.Count; i++)
            {
                var b = badges[i];
                var (prefix, bg, bd, fg) = PillStyle(b);
                string text = prefix + b.Code;
                Size sz = TextRenderer.MeasureText(g, text, FontPill, new Size(200, pillH), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                int w = Math.Min(availW, sz.Width + 10);

                if (curX + w > rightLimit && curX > bounds.X + padX)
                {
                    curX = bounds.X + padX;
                    curY += pillH + gapY;
                }

                // Nếu tràn dòng cuối, gom phần còn lại thành badge "+N"
                if (curY > maxY) break;
                bool isLastLine = (curY + pillH + gapY > maxY);
                if (isLastLine && i < badges.Count - 1)
                {
                    int rem = badges.Count - i;
                    string moreTxt = $"+{rem} mã";
                    Size msz = TextRenderer.MeasureText(g, moreTxt, FontPill, new Size(80, pillH), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                    int mw = msz.Width + 10;
                    if (curX + w + gapX + mw > rightLimit)
                    {
                        DrawPill(g, new Rectangle(curX, curY, Math.Min(mw, rightLimit - curX), pillH), moreTxt, BgPend, BdPend, FgPend);
                        break;
                    }
                }

                DrawPill(g, new Rectangle(curX, curY, Math.Min(w, rightLimit - curX), pillH), text, bg, bd, fg);
                curX += w + gapX;
            }

            g.SmoothingMode = prevSmooth;
            using var gridPen = new Pen(Theme.Border);
            g.DrawLine(gridPen, bounds.Left, bounds.Bottom - 1, bounds.Right - 1, bounds.Bottom - 1);
            g.DrawLine(gridPen, bounds.Right - 1, bounds.Top, bounds.Right - 1, bounds.Bottom - 1);
        }

        private static (string prefix, Color bg, Color bd, Color fg) PillStyle(CodeBadgeItem b)
        {
            if (b.IsActive) return ("▶ ", BgAct, BdAct, FgAct);
            return b.Status switch
            {
                AppConstants.CodeStatusOK => ("✓ ", BgOk, BdOk, FgOk),
                AppConstants.CodeStatusUsed => ("● ", BgUsed, BdUsed, FgUsed),
                AppConstants.CodeStatusPending => ("… ", BgPend, BdPend, FgPend),
                AppConstants.CodeStatusBagFull => ("✗ TÚI:", BgFail, BdFail, FgFail),
                _ => ("✗ ", BgFail, BdFail, FgFail)
            };
        }

        private static void DrawPill(Graphics g, Rectangle rect, string text, Color bg, Color bd, Color fg)
        {
            if (rect.Width < 10 || rect.Height < 10) return;
            using var path = RoundedRect(rect, 4);
            using var br = new SolidBrush(bg);
            using var pen = new Pen(bd, 1f);
            g.FillPath(br, path);
            g.DrawPath(pen, path);
            TextRenderer.DrawText(g, text, FontPill, rect, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            int d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static string BuildToolTip(AccountRow row, IReadOnlyList<GiftCodeRule> rules)
        {
            var badges = BuildBadges(row, rules);
            if (badges.Count == 0) return "Chưa có mã GiftCode áp dụng cho máy chủ này.";
            var sb = new StringBuilder();
            sb.AppendLine($"Tài khoản: {row.Account.Username} ({row.Account.Server}) — Bấm đúp để mở chi tiết");
            foreach (var b in badges)
            {
                string tag = b.IsActive ? "[▶ ĐANG NHẬP]" : b.Status switch
                {
                    AppConstants.CodeStatusOK => "[✓ OK]",
                    AppConstants.CodeStatusUsed => "[● ĐÃ DÙNG]",
                    AppConstants.CodeStatusBagFull => "[✗ ĐẦY TÚI]",
                    AppConstants.CodeStatusPending => "[… CHỜ]",
                    _ => "[✗ SAI/LỖI]"
                };
                string delta = b.BagDelta > 0 ? $" (+{b.BagDelta} VP)" : "";
                string msg = string.IsNullOrWhiteSpace(b.Message) ? "(chưa chạy)" : b.Message;
                sb.AppendLine($"{tag} {b.Code}{delta}: {msg}");
            }
            return sb.ToString().TrimEnd();
        }

        public static void ShowCodeDetailsDialog(IWin32Window owner, AccountRow row, IReadOnlyList<GiftCodeRule> rules)
        {
            if (row?.Account == null) return;
            var badges = BuildBadges(row, rules);
            using var f = new Form
            {
                Text = $"Chi tiết GiftCode — {row.Account.Username} ({row.Account.Server})",
                BackColor = Theme.BgRoot, ForeColor = Theme.TextPrimary, Font = Theme.FontBase,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(800, 440), MinimumSize = new Size(640, 320)
            };

            var hdr = Theme.MakeLabel(
                $"Tài khoản: {row.Account.Username}   |   Nhân vật: {(string.IsNullOrEmpty(row.Account.CharName) ? "—" : row.Account.CharName)}   |   Túi trống: {row.Account.BagFree}   |   {row.OkCount} OK · {row.UsedCount} Đã dùng · {row.FailCount} Sai/Lỗi · {row.PendingCount} Chờ",
                bold: true);
            hdr.Dock = DockStyle.Top;
            hdr.AutoSize = false;
            hdr.Height = 36;
            hdr.Padding = new Padding(12, 8, 12, 4);
            hdr.BackColor = Theme.BgCard;

            var grid = Theme.MakeGrid();
            grid.Dock = DockStyle.Fill;
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Code", HeaderText = "Mã GiftCode", FillWeight = 115, MinimumWidth = 110 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Kết quả", FillWeight = 85, MinimumWidth = 85 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Delta", HeaderText = "Quà (+VP)", FillWeight = 60, MinimumWidth = 60 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Msg", HeaderText = "Phản hồi thật từ máy chủ", FillWeight = 320, MinimumWidth = 220 });

            foreach (var b in badges)
            {
                string stText = b.IsActive ? "Đang nhập" : b.Status switch
                {
                    AppConstants.CodeStatusOK => "✓ Nhận OK",
                    AppConstants.CodeStatusUsed => "● Đã dùng",
                    AppConstants.CodeStatusBagFull => "✗ Đầy túi",
                    AppConstants.CodeStatusPending => "… Chờ chạy",
                    AppConstants.CodeStatusInvalid => "✗ Không hợp lệ",
                    _ => "✗ Lỗi"
                };
                int rIdx = grid.Rows.Add(b.Code, stText, b.BagDelta > 0 ? $"+{b.BagDelta}" : "—", string.IsNullOrWhiteSpace(b.Message) ? "—" : b.Message);
                grid.Rows[rIdx].Cells["Status"].Style.ForeColor = b.Status switch
                {
                    AppConstants.CodeStatusOK => Theme.TextGreen,
                    AppConstants.CodeStatusUsed => Theme.TextAmber,
                    AppConstants.CodeStatusPending => Theme.TextMuted,
                    _ => Theme.TextRed
                };
            }

            var bot = new Panel { Dock = DockStyle.Bottom, Height = 46, BackColor = Theme.BgPanel, Padding = new Padding(12, 7, 12, 7) };
            var btnCopy = Theme.MakeButton("Copy Toàn Bộ Chi Tiết", Theme.AccentCyan, 0, 30);
            btnCopy.Dock = DockStyle.Left;
            btnCopy.Click += (_, _) =>
            {
                try { Clipboard.SetText(BuildToolTip(row, rules)); } catch { }
            };
            var btnClose = Theme.MakeButton("Đóng", Theme.AccentBlue, 90, 30);
            btnClose.Dock = DockStyle.Right;
            btnClose.Click += (_, _) => f.Close();
            bot.Controls.Add(btnCopy);
            bot.Controls.Add(btnClose);

            f.Controls.Add(grid);
            f.Controls.Add(bot);
            f.Controls.Add(hdr);
            f.ShowDialog(owner);
        }
    }
}
