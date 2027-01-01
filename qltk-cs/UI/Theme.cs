using System;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace ModX.AutoNhapCode.UI
{
    public static class Theme
    {
        public static readonly Color BgRoot = Color.FromArgb(15, 23, 42);
        public static readonly Color BgCard = Color.FromArgb(24, 34, 54);
        public static readonly Color BgPanel = Color.FromArgb(30, 41, 59);
        public static readonly Color BgInput = Color.FromArgb(15, 23, 42);
        public static readonly Color BgRowAlt = Color.FromArgb(20, 30, 48);
        public static readonly Color BgHover = Color.FromArgb(42, 56, 80);
        public static readonly Color Border = Color.FromArgb(51, 65, 85);

        public static readonly Color TextPrimary = Color.FromArgb(248, 250, 252);
        public static readonly Color TextMuted = Color.FromArgb(148, 163, 184);
        public static readonly Color AccentBlue = Color.FromArgb(37, 99, 235);
        public static readonly Color AccentCyan = Color.FromArgb(14, 165, 233);
        public static readonly Color AccentGreen = Color.FromArgb(22, 163, 74);
        public static readonly Color AccentAmber = Color.FromArgb(217, 119, 6);
        public static readonly Color AccentRed = Color.FromArgb(220, 38, 38);
        public static readonly Color AccentPurple = Color.FromArgb(147, 51, 234);

        public static readonly Color TextGreen = Color.FromArgb(74, 222, 128);
        public static readonly Color TextCyan = Color.FromArgb(56, 189, 248);
        public static readonly Color TextAmber = Color.FromArgb(251, 191, 36);
        public static readonly Color TextRed = Color.FromArgb(248, 113, 113);
        public static readonly Color TextPink = Color.FromArgb(244, 114, 182);

        public static readonly Font FontBase = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        public static readonly Font FontBold = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        public static readonly Font FontTitle = new Font("Segoe UI", 12f, FontStyle.Bold);
        public static readonly Font FontCardVal = new Font("Segoe UI", 14f, FontStyle.Bold);
        public static readonly Font FontCardCompact = new Font("Segoe UI", 10.5f, FontStyle.Bold);
        public static readonly Font FontSmall = new Font("Segoe UI", 8.5f, FontStyle.Regular);
        public static readonly Font FontMono = new Font("Consolas", 9.5f, FontStyle.Regular);

        public static Button MakeButton(string text, Color bg, int width = 0, int height = 32)
        {
            var btn = new Button
            {
                Text = text,
                UseMnemonic = false,
                BackColor = bg,
                ForeColor = TextPrimary,
                FlatStyle = FlatStyle.Flat,
                Font = FontBold,
                Height = height,
                AutoSize = width <= 0,
                Padding = new Padding(10, 0, 10, 0),
                Cursor = Cursors.Hand,
                Margin = new Padding(0, 0, 6, 4)
            };
            if (width > 0) btn.Width = width;
            btn.FlatAppearance.BorderColor = ControlPaint.Light(bg, 0.15f);
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.MouseOverBackColor = ControlPaint.Light(bg, 0.12f);
            return btn;
        }

        public static TextBox MakeTextBox(int width = 200, bool multiline = false, int height = 28)
        {
            var tb = new TextBox
            {
                BackColor = BgInput,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Font = multiline ? FontMono : FontBase,
                Width = width,
                Multiline = multiline,
                Height = height
            };
            if (multiline) tb.ScrollBars = ScrollBars.Vertical;
            return tb;
        }

        public static ComboBox MakeCombo(int width = 160)
        {
            return new ComboBox
            {
                BackColor = BgInput,
                ForeColor = TextPrimary,
                FlatStyle = FlatStyle.Flat,
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = FontBase,
                Width = width
            };
        }

        public static NumericUpDown MakeNumeric(decimal min, decimal max, decimal val, int decimals = 0, decimal inc = 1, int width = 88)
        {
            return new NumericUpDown
            {
                BackColor = BgInput,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Font = FontBase,
                Minimum = min,
                Maximum = max,
                Value = Math.Clamp(val, min, max),
                DecimalPlaces = decimals,
                Increment = inc,
                Width = width
            };
        }

        public static CheckBox MakeCheck(string text, bool isChecked = false)
        {
            return new CheckBox
            {
                Text = text,
                UseMnemonic = false,
                Checked = isChecked,
                ForeColor = TextPrimary,
                BackColor = Color.Transparent,
                Font = FontBase,
                AutoSize = true,
                Cursor = Cursors.Hand
            };
        }

        public static Label MakeLabel(string text, bool muted = false, bool bold = false)
        {
            return new Label
            {
                Text = text,
                UseMnemonic = false,
                ForeColor = muted ? TextMuted : TextPrimary,
                Font = bold ? FontBold : FontBase,
                AutoSize = true,
                BackColor = Color.Transparent
            };
        }

        public static GroupBox MakeGroup(string title)
        {
            return new GroupBox
            {
                Text = "  " + title + "  ",
                ForeColor = TextCyan,
                BackColor = BgCard,
                Font = FontBold,
                Padding = new Padding(10, 8, 10, 10)
            };
        }

        public static DataGridView MakeGrid()
        {
            var g = new DataGridView
            {
                BackgroundColor = BgCard,
                BorderStyle = BorderStyle.FixedSingle,
                GridColor = Border,
                EnableHeadersVisualStyles = false,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = true,
                ReadOnly = true,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                ColumnHeadersHeight = 32,
                RowTemplate = { Height = 28 },
                Font = FontBase
            };
            g.ColumnHeadersDefaultCellStyle.BackColor = BgPanel;
            g.ColumnHeadersDefaultCellStyle.ForeColor = TextCyan;
            g.ColumnHeadersDefaultCellStyle.Font = FontBold;
            g.ColumnHeadersDefaultCellStyle.SelectionBackColor = BgPanel;
            g.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;

            g.DefaultCellStyle.BackColor = BgCard;
            g.DefaultCellStyle.ForeColor = TextPrimary;
            g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(30, 58, 138);
            g.DefaultCellStyle.SelectionForeColor = TextPrimary;
            g.AlternatingRowsDefaultCellStyle.BackColor = BgRowAlt;

            EnableDoubleBuffer(g);
            return g;
        }

        public static void EnableDoubleBuffer(Control c)
        {
            try
            {
                typeof(Control).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(c, true);
            }
            catch { }
        }
    }
}
