using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>
    /// 색 버튼 옆에 뜨는 색 선택창. 고르는 즉시 자막에 반영합니다.
    /// 바깥을 누르거나 '확인'이면 유지하고, '취소'나 Esc면 처음 색으로 돌립니다.
    /// </summary>
    public class ColorPopup : Form
    {
        private const int RecentLimit = 8;

        private static readonly int[] Basic =
        {
            0xFFFFFF, 0xD1D5DB, 0xC0C0C0, 0x9CA3AF, 0x4B5563, 0x1F2937, 0x0F1117, 0x000000,
            0xFF453A, 0xFF9F0A, 0xFFD60A, 0x32D74B, 0x40E0D0, 0x4C86FF, 0x7D5CFF, 0xFF5A7D,
            0xFFB3AE, 0xFFD8A0, 0xFFF3A3, 0xB5F2BE, 0xB8F4EE, 0xB9CFFF, 0xD3C6FF, 0xFFC2D0
        };

        private readonly ShadeBox shade = new ShadeBox();
        private readonly HueBar hueBar = new HueBar();
        private readonly InputBox hex = new InputBox();
        private readonly Panel preview = new Panel();
        private readonly Color original;
        private Color current;
        private bool writing;

        /// <summary>색이 바뀔 때마다.</summary>
        public event Action<Color> Picked;

        public bool Cancelled { get; private set; }
        public Color Original { get { return original; } }
        public Color Current { get { return current; } }

        public ColorPopup(string title, Color start, IList<int> recent)
        {
            original = current = Color.FromArgb(255, start);
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            KeyPreview = true;
            Font = Theme.Ui(9.5f);
            BackColor = Theme.Surface;
            ForeColor = Theme.Text;
            Text = title;
            WindowStyle.Rounded(this);

            int pad = Theme.Px(14);
            int inner = Theme.Px(272);
            int y = Theme.Px(12);

            Add(new Label { Text = title, Font = Theme.Ui(10.5f, true), Height = Theme.Px(24) }, pad, ref y, inner, 8);

            shade.Height = Theme.Px(140);
            Add(shade, pad, ref y, inner, 10);
            hueBar.Height = Theme.Px(18);
            Add(hueBar, pad, ref y, inner, 10);

            preview.SetBounds(pad, y, Theme.Px(84), Theme.Px(34));
            preview.Paint += PaintPreview;
            preview.Click += (s, e) => SetColor(original, null);
            new ToolTip().SetToolTip(preview, Lang.T("왼쪽: 처음 색 (누르면 되돌림), 오른쪽: 지금 색",
                "左：原颜色（点击还原），右：当前颜色", "Left: original color (click to revert), right: current color"));
            Controls.Add(preview);
            hex.SetBounds(pad + Theme.Px(94), y, inner - Theme.Px(94), Theme.Px(34));
            hex.Box.MaxLength = 7;
            hex.Box.AccessibleName = Lang.T("색 코드", "颜色代码", "Color code");
            hex.Box.TextChanged += HexChanged;
            Controls.Add(hex);
            y += Theme.Px(44);

            Add(Caption(Lang.T("기본 색", "基本颜色", "Basic colors")), pad, ref y, inner, 4);
            var basic = new List<Color>();
            foreach (int rgb in Basic) basic.Add(Color.FromArgb(unchecked((int)0xFF000000) | rgb));
            AddSwatches(basic, pad, ref y, inner);

            var used = new List<Color>();
            if (recent != null)
                for (int i = 0; i < recent.Count && i < RecentLimit; i++) used.Add(Color.FromArgb(recent[i]));
            if (used.Count > 0)
            {
                Add(Caption(Lang.T("최근 색", "最近使用", "Recent colors")), pad, ref y, inner, 4);
                AddSwatches(used, pad, ref y, inner);
            }

            y += Theme.Px(4);
            var cancel = new RoundButton { Text = Lang.T("취소", "取消", "Cancel") };
            var accept = new RoundButton { Text = Lang.T("확인", "确定", "OK"), Primary = true };
            int half = (inner - Theme.Px(8)) / 2;
            cancel.SetBounds(pad, y, half, Theme.Px(34));
            accept.SetBounds(pad + half + Theme.Px(8), y, inner - half - Theme.Px(8), Theme.Px(34));
            cancel.Click += (s, e) => Finish(true);
            accept.Click += (s, e) => Finish(false);
            Controls.Add(cancel);
            Controls.Add(accept);
            y += Theme.Px(34) + Theme.Px(14);

            ClientSize = new Size(inner + pad * 2, y);

            shade.Changed += () => SetColor(ColorMath.FromHsv(shade.Hue, shade.Saturation, shade.Value), shade);
            hueBar.Changed += () =>
            {
                shade.Hue = hueBar.Hue;
                SetColor(ColorMath.FromHsv(shade.Hue, shade.Saturation, shade.Value), hueBar);
            };
            Show(current, null);
        }

        /// <summary>
        /// 창을 놓을 곳. 버튼이 있는 줄의 오른쪽에 버튼 높이에 맞춰 놓고,
        /// 자리가 없으면 왼쪽에, 화면 밖으로는 나가지 않게 합니다.
        /// </summary>
        public static Point Place(Rectangle anchor, Size popup, Rectangle screen, int gap)
        {
            int x = anchor.Right + gap;
            if (x + popup.Width > screen.Right) x = anchor.Left - gap - popup.Width;
            x = Math.Max(screen.Left, Math.Min(screen.Right - popup.Width, x));
            int y = anchor.Top - popup.Height / 3;
            y = Math.Max(screen.Top + gap, Math.Min(screen.Bottom - popup.Height - gap, y));
            return new Point(x, y);
        }

        /// <summary>최근 색 목록의 앞에 넣습니다.</summary>
        public static void Remember(IList<int> recent, int color)
        {
            recent.Remove(color);
            recent.Insert(0, color);
            while (recent.Count > RecentLimit) recent.RemoveAt(recent.Count - 1);
        }

        public void Finish(bool cancel)
        {
            if (IsDisposed) return;
            Cancelled = cancel;
            Close();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.ClassStyle |= 0x20000; // 그림자
                return parameters;
            }
        }

        protected override bool ProcessCmdKey(ref Message message, Keys key)
        {
            if (key == Keys.Escape) { Finish(true); return true; }
            if (key == Keys.Enter) { Finish(false); return true; }
            return base.ProcessCmdKey(ref message, key);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Border))
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        private void Add(Control control, int left, ref int y, int width, int gap)
        {
            control.Width = width;
            Controls.Add(control);
            Theme.FitLabelHeight(control);
            control.SetBounds(left, y, width, control.Height);
            y += control.Height + Theme.Px(gap);
        }

        private static Label Caption(string text)
        {
            return new Label { Text = text, ForeColor = Theme.Muted, Height = Theme.Px(20), Font = Theme.Ui(8.5f) };
        }

        private void AddSwatches(List<Color> colors, int left, ref int y, int width)
        {
            var grid = new SwatchGrid(colors, width);
            grid.Selected = () => current;
            grid.Chosen += color => SetColor(color, null);
            Picked += color => grid.Invalidate();
            Add(grid, left, ref y, width, 8);
        }

        /// <summary>색을 정하고 화면을 맞춥니다. source는 값을 바꾼 컨트롤(다시 쓰지 않음).</summary>
        public void SetColor(Color color, Control source)
        {
            current = Color.FromArgb(255, color);
            Show(current, source);
            if (Picked != null) Picked(current);
        }

        private void Show(Color color, Control source)
        {
            if (source != shade && source != hueBar)
            {
                double h, s, v;
                ColorMath.ToHsv(color, out h, out s, out v);
                // 회색과 검정은 색조가 없으므로 고르던 색조를 유지합니다.
                if (s > 0) hueBar.Hue = shade.Hue = h;
                shade.Saturation = s;
                shade.Value = v;
            }
            if (source != hex)
            {
                writing = true;
                hex.Box.Text = "#" + (color.ToArgb() & 0xFFFFFF).ToString("X6");
                writing = false;
            }
            shade.Invalidate();
            hueBar.Invalidate();
            preview.Invalidate();
        }

        private void HexChanged(object sender, EventArgs e)
        {
            if (writing) return;
            string text = hex.Box.Text.Trim().TrimStart('#');
            int rgb;
            if (text.Length == 6 && int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb))
                SetColor(Color.FromArgb(unchecked((int)0xFF000000) | rgb), hex);
        }

        private void PaintPreview(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Surface);
            var area = new Rectangle(0, 0, preview.Width - 1, preview.Height - 1);
            Theme.Fill(g, area, Theme.Px(8), current);
            using (GraphicsPath path = Theme.Rounded(area, Theme.Px(8)))
            {
                g.SetClip(path);
                using (var brush = new SolidBrush(original))
                    g.FillRectangle(brush, 0, 0, preview.Width / 2, preview.Height);
                g.ResetClip();
                using (var pen = new Pen(Theme.Border)) g.DrawPath(pen, path);
            }
        }
    }

    public static class ColorMath
    {
        public static Color FromHsv(double hue, double saturation, double value)
        {
            double h = ((hue % 360) + 360) % 360 / 60;
            int sector = (int)h;
            double part = h - sector;
            double p = value * (1 - saturation);
            double q = value * (1 - saturation * part);
            double t = value * (1 - saturation * (1 - part));
            double r, g, b;
            switch (sector)
            {
                case 0: r = value; g = t; b = p; break;
                case 1: r = q; g = value; b = p; break;
                case 2: r = p; g = value; b = t; break;
                case 3: r = p; g = q; b = value; break;
                case 4: r = t; g = p; b = value; break;
                default: r = value; g = p; b = q; break;
            }
            return Color.FromArgb((int)Math.Round(r * 255), (int)Math.Round(g * 255), (int)Math.Round(b * 255));
        }

        public static void ToHsv(Color color, out double hue, out double saturation, out double value)
        {
            int max = Math.Max(color.R, Math.Max(color.G, color.B));
            int min = Math.Min(color.R, Math.Min(color.G, color.B));
            hue = color.GetHue();
            saturation = max == 0 ? 0 : (double)(max - min) / max;
            value = max / 255.0;
        }
    }

    /// <summary>한 색조의 진하기(가로)와 밝기(세로)를 고르는 칸.</summary>
    public class ShadeBox : Control
    {
        public double Hue;
        public double Saturation;
        public double Value;
        public event Action Changed;

        public ShadeBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Cursor = Cursors.Cross;
            AccessibleName = Lang.T("진하기와 밝기", "饱和度和亮度", "Saturation and brightness");
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Behind(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var area = new Rectangle(0, 0, Width, Height);
            // 그라데이션 가장자리가 되감기지 않게 한 칸 넓게 만듭니다.
            var wide = Rectangle.Inflate(area, 1, 1);
            using (GraphicsPath path = Theme.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Theme.Px(8)))
            {
                g.SetClip(path);
                using (var across = new LinearGradientBrush(wide, Color.White,
                    ColorMath.FromHsv(Hue, 1, 1), LinearGradientMode.Horizontal))
                    g.FillRectangle(across, area);
                using (var down = new LinearGradientBrush(wide, Color.FromArgb(0, Color.Black),
                    Color.Black, LinearGradientMode.Vertical))
                    g.FillRectangle(down, area);
                g.ResetClip();
            }
            int size = Theme.Px(12);
            int x = (int)(Saturation * (Width - 1));
            int y = (int)((1 - Value) * (Height - 1));
            using (var outer = new Pen(Color.Black, 3)) g.DrawEllipse(outer, x - size / 2, y - size / 2, size, size);
            using (var inner = new Pen(Color.White, Focused ? 2 : 1))
                g.DrawEllipse(inner, x - size / 2, y - size / 2, size, size);
        }

        private void Set(double saturation, double value)
        {
            Saturation = Math.Max(0, Math.Min(1, saturation));
            Value = Math.Max(0, Math.Min(1, value));
            Invalidate();
            if (Changed != null) Changed();
        }

        private void SetFrom(Point point)
        {
            Set((double)point.X / (Width - 1), 1 - (double)point.Y / (Height - 1));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left) SetFrom(e.Location);
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) SetFrom(e.Location);
            base.OnMouseMove(e);
        }

        protected override bool IsInputKey(Keys key)
        {
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || base.IsInputKey(key);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) Set(Saturation - 0.02, Value);
            else if (e.KeyCode == Keys.Right) Set(Saturation + 0.02, Value);
            else if (e.KeyCode == Keys.Up) Set(Saturation, Value + 0.02);
            else if (e.KeyCode == Keys.Down) Set(Saturation, Value - 0.02);
            base.OnKeyDown(e);
        }

        protected override void OnEnter(EventArgs e) { Invalidate(); base.OnEnter(e); }
        protected override void OnLeave(EventArgs e) { Invalidate(); base.OnLeave(e); }
    }

    /// <summary>색조 막대.</summary>
    public class HueBar : Control
    {
        public double Hue;
        public event Action Changed;

        public HueBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Cursor = Cursors.Hand;
            AccessibleName = Lang.T("색조", "色相", "Hue");
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Behind(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int knob = Height - 1;
            var track = new Rectangle(knob / 2, Height / 4, Width - knob - 1, Height / 2);
            using (var brush = new LinearGradientBrush(Rectangle.Inflate(track, 1, 1), Color.Red, Color.Red,
                LinearGradientMode.Horizontal))
            using (GraphicsPath path = Theme.Rounded(track, track.Height / 2))
            {
                var blend = new ColorBlend(7);
                for (int i = 0; i < 7; i++)
                {
                    blend.Colors[i] = ColorMath.FromHsv(i * 60, 1, 1);
                    blend.Positions[i] = i / 6f;
                }
                brush.InterpolationColors = blend;
                g.FillPath(brush, path);
            }
            int x = track.X + (int)(track.Width * Hue / 360);
            using (var brush = new SolidBrush(ColorMath.FromHsv(Hue, 1, 1)))
                g.FillEllipse(brush, x - knob / 2, 0, knob, knob);
            using (var pen = new Pen(Color.White, 2)) g.DrawEllipse(pen, x - knob / 2 + 1, 1, knob - 2, knob - 2);
        }

        private void Set(double hue)
        {
            Hue = Math.Max(0, Math.Min(359.9, hue));
            Invalidate();
            if (Changed != null) Changed();
        }

        private void SetFrom(int x)
        {
            int knob = Height - 1;
            Set(360.0 * (x - knob / 2) / Math.Max(1, Width - knob - 1));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left) SetFrom(e.X);
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) SetFrom(e.X);
            base.OnMouseMove(e);
        }

        protected override bool IsInputKey(Keys key)
        {
            return key == Keys.Left || key == Keys.Right || base.IsInputKey(key);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) Set(Hue - 3);
            else if (e.KeyCode == Keys.Right) Set(Hue + 3);
            base.OnKeyDown(e);
        }
    }

    /// <summary>둥근 색 칸들. 눌러서 고릅니다.</summary>
    public class SwatchGrid : Control
    {
        private const int Columns = 8;
        private readonly List<Color> colors;
        private int hover = -1;
        private int cursor;

        public Func<Color> Selected;
        public event Action<Color> Chosen;

        public SwatchGrid(List<Color> colors, int width)
        {
            this.colors = colors;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Cursor = Cursors.Hand;
            Width = width;
            int rows = (colors.Count + Columns - 1) / Columns;
            Height = rows * Cell.Height + (rows - 1) * Gap;
        }

        private static int Gap { get { return Theme.Px(6); } }
        private Size Cell
        {
            get
            {
                int width = (Width - Gap * (Columns - 1)) / Columns;
                return new Size(width, Theme.Px(24));
            }
        }

        public Rectangle Area(int index)
        {
            Size cell = Cell;
            return new Rectangle(index % Columns * (cell.Width + Gap), index / Columns * (cell.Height + Gap),
                cell.Width, cell.Height);
        }

        private int At(Point point)
        {
            for (int i = 0; i < colors.Count; i++)
                if (Area(i).Contains(point)) return i;
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Behind(this));
            Color selected = Selected == null ? Color.Empty : Selected();
            for (int i = 0; i < colors.Count; i++)
            {
                Rectangle area = Area(i);
                area.Width--;
                area.Height--;
                Theme.Fill(g, area, Theme.Px(6), colors[i]);
                bool chosen = colors[i].ToArgb() == selected.ToArgb();
                Color edge = chosen ? Theme.Accent : (i == hover || (Focused && i == cursor)) ? Theme.Text : Theme.Border;
                using (var pen = new Pen(edge, chosen ? 2 : 1))
                using (GraphicsPath path = Theme.Rounded(area, Theme.Px(6)))
                    g.DrawPath(pen, path);
            }
        }

        private void Choose(int index)
        {
            if (index < 0 || index >= colors.Count) return;
            cursor = index;
            if (Chosen != null) Chosen(colors[index]);
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int at = At(e.Location);
            if (at != hover) { hover = at; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left) Choose(At(e.Location));
            base.OnMouseDown(e);
        }

        protected override bool IsInputKey(Keys key)
        {
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || base.IsInputKey(key);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) Choose(cursor - 1);
            else if (e.KeyCode == Keys.Right) Choose(cursor + 1);
            else if (e.KeyCode == Keys.Up) Choose(cursor - Columns);
            else if (e.KeyCode == Keys.Down) Choose(cursor + Columns);
            else if (e.KeyCode == Keys.Space) Choose(cursor);
            base.OnKeyDown(e);
        }

        protected override void OnEnter(EventArgs e) { Invalidate(); base.OnEnter(e); }
        protected override void OnLeave(EventArgs e) { Invalidate(); base.OnLeave(e); }
    }
}
