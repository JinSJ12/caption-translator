using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>앱 전체의 색, 글꼴, 크기.</summary>
    public static class Theme
    {
        public static readonly Color Back = Color.FromArgb(15, 17, 23);
        public static readonly Color Surface = Color.FromArgb(24, 27, 36);
        public static readonly Color Field = Color.FromArgb(35, 39, 51);
        public static readonly Color Border = Color.FromArgb(44, 49, 64);
        public static readonly Color Text = Color.FromArgb(235, 238, 245);
        public static readonly Color Muted = Color.FromArgb(137, 145, 165);
        // 흔한 "부트스트랩 블루" 느낌을 피하려고 보라 쪽으로 톤을 옮기고, Good/Warning도 같은
        // 채도 계열로 맞췄습니다(UI 평가에서 지적된 톤 불일치 교정).
        // 사용자가 직접 만든 다른 앱(VRC Guard)의 톤을 그대로 따릅니다: 파랑 하나로 일관되게 쓰고,
        // 경고가 필요한 곳은 색을 바꾸는 대신 글로 알립니다(토글 색이 경고색과 부딪혀 고장난 것처럼
        // 보인다는 지적이 있었습니다).
        public static readonly Color DefaultAccent = Color.FromArgb(74, 144, 226);
        /// <summary>사용자가 환경설정에서 강조색을 직접 고를 수 있게 바꿉니다(기존엔 상수였음).
        /// 어디서나 이 값을 그릴 때마다 다시 읽으므로(캐시해 두지 않으므로), 색을 바꾸면 창을
        /// 다시 열지 않아도 바로 반영됩니다.</summary>
        public static Color Accent = DefaultAccent;

        /// <summary>아이콘 글자 글꼴. Windows 11엔 Segoe Fluent Icons, 10엔 Segoe MDL2 Assets만
        /// 있어서, 설치된 쪽을 한 번만 찾아 둡니다(없으면 글자 대신 네모가 나오는 것을 막습니다).</summary>
        public static readonly string IconFont = ResolveIconFont();

        private static string ResolveIconFont()
        {
            using (var families = new System.Drawing.Text.InstalledFontCollection())
            {
                foreach (var family in families.Families)
                    if (family.Name == "Segoe Fluent Icons") return "Segoe Fluent Icons";
                foreach (var family in families.Families)
                    if (family.Name == "Segoe MDL2 Assets") return "Segoe MDL2 Assets";
            }
            return "Segoe UI Symbol";
        }
        public static readonly Color Good = Color.FromArgb(52, 211, 153);
        public static readonly Color Warning = Color.FromArgb(251, 191, 36);

        private static readonly float Dpi = ReadDpi();

        // 사용자가 Ctrl++/Ctrl+-로 고르는 전체 배율. MainForm이 시작할 때(화면 크기 자동 판단 또는
        // 저장된 값)와 배율을 바꿔 다시 켤 때 설정합니다. 기본은 1(100%).
        public static float Zoom = 1f;

        private static float ReadDpi()
        {
            using (Graphics graphics = Graphics.FromHwnd(IntPtr.Zero)) return graphics.DpiX / 96f;
        }

        /// <summary>96 DPI 기준 크기를 지금 화면 배율과 사용자가 고른 확대/축소 배율에 맞춥니다.</summary>
        public static int Px(float value)
        {
            return (int)Math.Round(value * Dpi * Zoom);
        }

        public static Font Ui(float size, bool bold = false)
        {
            // DPI는 Windows가 글자 자체는 알아서 맞춰 주지만(픽셀 좌표만 Px()로 직접 보정하면 됨),
            // Zoom(사용자가 고른 확대/축소)은 글자 크기에도 그대로 곱해야 전체 비율이 맞습니다.
            return new Font(CaptionStore.FontName(Lang.Mode), size * Zoom, bold ? FontStyle.Bold : FontStyle.Regular);
        }

        /// <summary>中文·English 설명문이 한국어보다 길어서 줄바꿈이 더 많이 일어나는 경우,
        /// 고정 Height(보통 Caption()의 1줄 치수)로는 뒤쪽 줄이 그냥 잘려 안 보이게 됩니다(말줄임표도
        /// 없이 완전히 사라짐 — AutoEllipsis는 한 줄짜리에만 작동). Put()/Add()가 자식을 붙이기
        /// 직전에 호출해, 실제 줄바꿈 폭(Width)과 상속받은 글꼴로 다시 재서 모자라면 늘립니다.</summary>
        public static void FitLabelHeight(Control control)
        {
            var label = control as Label;
            if (label == null || label.AutoEllipsis || string.IsNullOrEmpty(label.Text)) return;
            int measured = TextRenderer.MeasureText(label.Text, label.Font,
                new Size(label.Width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            if (measured > label.Height) label.Height = measured + Px(2);
        }

        public static GraphicsPath Rounded(Rectangle area, int radius)
        {
            var path = new GraphicsPath();
            int size = Math.Max(1, Math.Min(radius * 2, Math.Min(area.Width, area.Height)));
            path.AddArc(area.X, area.Y, size, size, 180, 90);
            path.AddArc(area.Right - size, area.Y, size, size, 270, 90);
            path.AddArc(area.Right - size, area.Bottom - size, size, size, 0, 90);
            path.AddArc(area.X, area.Bottom - size, size, size, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void Fill(Graphics graphics, Rectangle area, int radius, Color color)
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = Rounded(area, radius))
            using (var brush = new SolidBrush(color))
                graphics.FillPath(brush, path);
        }

        /// <summary>테두리 선 대신, 떠 있는 느낌을 주는 아주 옅은 그림자. 카드처럼 배경 위에
        /// 얹힌 면을 표시할 때 씁니다(선으로만 구분하던 예전보다 요즘 느낌에 가깝습니다).</summary>
        public static void Shadow(Graphics graphics, Rectangle area, int radius)
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int layers = Px(4);
            for (int i = layers; i >= 1; i--)
            {
                var layer = new Rectangle(area.X, area.Y + i, area.Width, area.Height);
                int alpha = 10 * i / layers;
                using (GraphicsPath path = Rounded(layer, radius))
                using (var brush = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0)))
                    graphics.FillPath(brush, path);
            }
        }

        /// <summary>부모의 배경색. 둥근 모서리 바깥을 칠할 때 씁니다.</summary>
        public static Color Behind(Control control)
        {
            return control.Parent == null ? Back : control.Parent.BackColor;
        }
    }

    public class RoundButton : Button
    {
        private bool hover;
        private bool primary;

        public bool Primary
        {
            get { return primary; }
            set { primary = value; Invalidate(); }
        }

        /// <summary>지정하면 글 앞에 이 색의 동그라미를 그립니다.</summary>
        public Color? Dot { get; set; }

        /// <summary>지정하면 글 앞에 이 아이콘을 그립니다("Segoe MDL2 Assets"/"Segoe Fluent Icons"
        /// 글꼴 글자 하나, Windows 기본 내장이라 따로 설치할 필요가 없습니다). 짧은 기능 명칭과
        /// 함께 쓰면, 어느 화면 언어든(한국어/中文/English) 버튼 폭이 말마다 들쭉날쭉해져도
        /// 아이콘이 고정된 시각적 기준점이 되어 줍니다.</summary>
        public string Icon { get; set; }

        /// <summary>사이드바 목록처럼 폭이 넓어 가운데 정렬이 어색한 곳에 씁니다(참고한 다른 앱의
        /// 사이드바는 아이콘·글자가 왼쪽에 붙어 있습니다). 기본은 기존처럼 가운데 정렬입니다.</summary>
        public bool LeftAlign { get; set; }

        // 자주 안 쓰는 보조 버튼(환경설정, 언어 전환 등)을 자주 쓰는 버튼(마이크, VRC 모드)과
        // 시각적으로 구분하려고 둡니다. 배경을 채우지 않고 옅은 테두리만 그려 덜 두드러집니다.
        public bool Ghost { get; set; }

        /// <summary>글(과 아이콘) 길이에 맞춰 폭을 정합니다. 한국어/中文/English 글 길이가 서로
        /// 많이 달라도, 고정 폭 대신 이걸 쓰면 어느 언어든 버튼이 꽉 끼거나 헐렁해지지 않습니다.</summary>
        public void AutoWidth(int height, int sidePadding = 14)
        {
            Height = height;
            int width = string.IsNullOrEmpty(Text) ? 0 : TextRenderer.MeasureText(Text, Font).Width + sidePadding * 2;
            if (string.IsNullOrEmpty(Text)) width = sidePadding * 2;
            if (!string.IsNullOrEmpty(Icon))
            {
                using (var iconFont = new Font(Theme.IconFont, Theme.Px(14) * 0.72f))
                    width += TextRenderer.MeasureText(Icon, iconFont).Width;
                if (!string.IsNullOrEmpty(Text)) width += Theme.Px(6);
            }
            Width = width;
        }

        public RoundButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = Theme.Ui(9.5f, true);
            Cursor = Cursors.Hand;
            Height = Theme.Px(34);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Behind(this));
            bool ghost = Ghost && !primary;
            // 예전엔 모든 버튼에 가짜 베벨(위 밝은 선 + 아래 어두운 선)과 고스트 버튼마다 테두리
            // 박스를 그려서 화면 전체가 "상자 안의 상자"처럼 보인다는 지적이 있었습니다. 요즘
            // 많이 쓰는 플랫 스타일처럼, 평소엔 테두리 없이 글자만 보이다가(고스트) 마우스를
            // 올렸을 때만 은은하게 채워지는 쪽으로 단순화했습니다.
            Color fill = primary ? Theme.Accent : (ghost ? Theme.Behind(this) : Theme.Field);
            if (hover) fill = ghost ? Theme.Field : ControlPaint.Light(fill, 0.15f);
            var area = new Rectangle(0, 0, Width - 1, Height - 1);
            Theme.Fill(g, area, Theme.Px(10), fill);
            if (Focused && ShowFocusCues)
                using (var pen = new Pen(Theme.Text))
                using (GraphicsPath path = Theme.Rounded(area, Theme.Px(10)))
                    g.DrawPath(pen, path);

            Rectangle textArea = area;
            if (Dot.HasValue)
            {
                int size = Theme.Px(12);
                int textWidth = TextRenderer.MeasureText(Text, Font).Width;
                int left = Math.Max(Theme.Px(6), (Width - textWidth - size - Theme.Px(4)) / 2);
                var circle = new Rectangle(left, (Height - size) / 2, size, size);
                using (var brush = new SolidBrush(Dot.Value)) g.FillEllipse(brush, circle);
                using (var pen = new Pen(Theme.Muted)) g.DrawEllipse(pen, circle);
                textArea = new Rectangle(circle.Right + Theme.Px(2), 0, Width - circle.Right - Theme.Px(2), Height);
            }
            Color textColor = ghost && !hover ? Theme.Muted : Theme.Text;
            if (Text == "▾" || Text == "▴")
            {
                // 접기 화살표는 글꼴 글리프 대신 직접 그립니다. 유니코드 삼각형(▾/▴)은 글꼴·DPI마다
                // 크기와 위치가 들쭉날쭉해서 비율이 깨지기 쉬웠습니다. Text 값 자체는 시험 코드가
                // 찾아 쓰므로 그대로 둡니다.
                int cx = Width / 2, cy = Height / 2;
                int halfWidth = Theme.Px(5), halfHeight = Theme.Px(3);
                Point[] points = Text == "▾"
                    ? new[] { new Point(cx - halfWidth, cy - halfHeight), new Point(cx + halfWidth, cy - halfHeight), new Point(cx, cy + halfHeight) }
                    : new[] { new Point(cx - halfWidth, cy + halfHeight), new Point(cx + halfWidth, cy + halfHeight), new Point(cx, cy - halfHeight) };
                using (var brush = new SolidBrush(textColor)) g.FillPolygon(brush, points);
            }
            else if (!string.IsNullOrEmpty(Icon))
            {
                int iconSize = Theme.Px(14);
                using (var iconFont = new Font(Theme.IconFont, iconSize * 0.72f, FontStyle.Regular))
                {
                    int iconWidth = TextRenderer.MeasureText(Icon, iconFont).Width;
                    int textWidth = string.IsNullOrEmpty(Text) ? 0 : TextRenderer.MeasureText(Text, Font).Width;
                    int gap = string.IsNullOrEmpty(Text) ? 0 : Theme.Px(6);
                    int total = iconWidth + gap + textWidth;
                    int left = LeftAlign ? Theme.Px(14) : Math.Max(Theme.Px(8), (Width - total) / 2);
                    var iconArea = new Rectangle(left, 0, iconWidth, Height);
                    TextRenderer.DrawText(g, Icon, iconFont, iconArea, textColor,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                    var labelArea = new Rectangle(left + iconWidth + gap, 0, Width - left - iconWidth - gap, Height);
                    TextRenderer.DrawText(g, Text, Font, labelArea, textColor,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                }
            }
            else
            {
                TextRenderer.DrawText(g, Text, Font, textArea, textColor,
                    (Dot.HasValue ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter) |
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
        }
    }

    /// <summary>켜고 끄는 스위치. 글은 왼쪽, 스위치는 오른쪽.</summary>
    public class ToggleSwitch : CheckBox
    {
        // 기본은 보통 강조색이지만, 프라이버시처럼 신중해야 할 항목은 켜졌을 때 경고색으로
        // 다르게 보이게 해서 같은 모양의 다른 토글과 헷갈리지 않게 할 수 있습니다. null이면(기본)
        // 매번 그릴 때 Theme.Accent를 live로 읽습니다 — 생성 시점 값으로 고정해 두면 사용자가
        // 나중에 강조색을 바꿔도 이미 만들어진 토글들은 예전 색 그대로 남는 문제가 있었습니다.
        public Color? OnColor;

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AutoSize = false;
            Font = Theme.Ui(9.5f);
            Cursor = Cursors.Hand;
            Height = Theme.Px(30);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Theme.Behind(this));
            int width = Theme.Px(38);
            int height = Theme.Px(20);
            var track = new Rectangle(Width - width - 1, (Height - height) / 2, width, height);
            Theme.Fill(g, track, height / 2, Checked ? (OnColor ?? Theme.Accent) : Theme.Border);
            int knob = height - Theme.Px(6);
            int x = Checked ? track.Right - knob - Theme.Px(3) : track.X + Theme.Px(3);
            using (var brush = new SolidBrush(Color.White))
                g.FillEllipse(brush, x, track.Y + Theme.Px(3), knob, knob);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, track.X - Theme.Px(6), Height),
                Focused && ShowFocusCues ? Theme.Accent : Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        /// <summary>글 길이에 맞춰 폭을 정합니다(RoundButton.AutoWidth와 같은 목적). 한국어 기준으로
        /// 고정 폭을 두면 더 긴 中文·English 글이 EndEllipsis로 잘려 보이는 문제가 있어서 만들었습니다 —
        /// Text를 바꿀 때마다(화면 언어를 바꾸거나 라벨이 달라질 때) 다시 불러 줘야 합니다.</summary>
        public void AutoWidth(int sidePadding = 10)
        {
            int textWidth = string.IsNullOrEmpty(Text) ? 0 : TextRenderer.MeasureText(Text, Font).Width;
            Width = textWidth + sidePadding + Theme.Px(38) + Theme.Px(6);
        }
    }

    /// <summary>여러 선택지 중 하나를 고르는 알약 묶음(참고한 다른 앱의 "화면 모드" 같은 줄).
    /// 어느 언어든(한국어/中文/English) 말 길이가 서로 달라도 칸마다 폭이 안 깨지게, 가장 긴 말에
    /// 맞춰 똑같은 폭으로 나눕니다. 지금 고른 칸만 강조색으로 채워지고 나머진 평평합니다.</summary>
    public class SegmentedControl : Panel
    {
        private readonly List<RoundButton> buttons = new List<RoundButton>();
        private readonly List<string> values = new List<string>();
        public event Action<string> SelectionChanged;
        public string Selected { get; private set; }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Behind(this));
            Theme.Fill(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), Theme.Px(10), Theme.Field);
        }

        /// <summary>options: (값, 보여줄 글, 글꼴 — 글꼴이 필요 없으면 null).</summary>
        public void Build(int innerWidth, int height, params Tuple<string, string, Font>[] options)
        {
            Height = height;
            int pad = Theme.Px(3);
            int gap = Theme.Px(2);
            int w = (innerWidth - pad * 2 - gap * (options.Length - 1)) / options.Length;
            int x = pad;
            foreach (var opt in options)
            {
                var btn = new RoundButton { Text = opt.Item2 };
                if (opt.Item3 != null) btn.Font = opt.Item3;
                btn.SetBounds(x, pad, w, height - pad * 2);
                string value = opt.Item1;
                // 눌렀을 때만 알림을 올립니다. Select()는 화면을 그 값에 맞춰 보여주는 용도로도
                // 쓰이는데(저장된 값 복원 등), 그때마다 알림까지 다시 올리면 "값을 보여주려고 불렀더니
                // 그게 또 값을 바꾸는 걸로 이어져 끝없이 되도는" 문제가 생깁니다.
                btn.Click += (s, e) => { Select(value); if (SelectionChanged != null) SelectionChanged(value); };
                Controls.Add(btn);
                buttons.Add(btn);
                values.Add(value);
                x += w + gap;
            }
        }

        /// <summary>지금 고른 칸을 바꿉니다(화면만 바꾸고, 알림은 올리지 않습니다).</summary>
        public void Select(string value)
        {
            Selected = value;
            for (int i = 0; i < values.Count; i++) buttons[i].Primary = values[i] == value;
        }
    }

    public class Slider : Control
    {
        private int value;
        public int Minimum { get; set; }
        public int Maximum { get; set; }
        public event EventHandler ValueChanged;

        public Slider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Maximum = 100;
            Height = Theme.Px(24);
            Cursor = Cursors.Hand;
        }

        public int Value
        {
            get { return value; }
            set
            {
                int next = Math.Max(Minimum, Math.Min(Maximum, value));
                if (next == this.value) return;
                this.value = next;
                Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Behind(this));
            int knob = Theme.Px(16);
            int height = Theme.Px(6);
            var track = new Rectangle(knob / 2, (Height - height) / 2, Width - knob, height);
            Theme.Fill(g, track, height / 2, Theme.Border);
            int range = Math.Max(1, Maximum - Minimum);
            int x = track.X + track.Width * (value - Minimum) / range;
            if (x > track.X)
                Theme.Fill(g, new Rectangle(track.X, track.Y, x - track.X, height), height / 2, Theme.Accent);
            using (var brush = new SolidBrush(Focused ? Theme.Accent : Color.White))
                g.FillEllipse(brush, x - knob / 2, (Height - knob) / 2, knob, knob);
        }

        private void SetFrom(int x)
        {
            int knob = Theme.Px(16);
            Value = Minimum + (int)Math.Round((x - knob / 2) * (double)(Maximum - Minimum) / Math.Max(1, Width - knob));
        }

        protected override void OnMouseDown(MouseEventArgs e) { Focus(); SetFrom(e.X); base.OnMouseDown(e); }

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
            if (e.KeyCode == Keys.Left) Value--;
            if (e.KeyCode == Keys.Right) Value++;
            base.OnKeyDown(e);
        }
    }

    /// <summary>− 값 + 형태의 숫자 선택.</summary>
    public class Stepper : Control
    {
        private int value;
        private readonly RoundButton minus = new RoundButton { Text = "−" };
        private readonly RoundButton plus = new RoundButton { Text = "+" };
        private readonly Label number = new Label();
        public int Minimum { get; private set; }
        public int Maximum { get; private set; }
        public int Step { get; set; }
        public event EventHandler ValueChanged;

        public Stepper(int minimum, int maximum, int step)
        {
            Minimum = minimum;
            Maximum = maximum;
            Step = step;
            value = minimum;
            Height = Theme.Px(30);
            Width = Theme.Px(118);
            minus.SetBounds(0, 0, Theme.Px(34), Height);
            plus.SetBounds(Width - Theme.Px(34), 0, Theme.Px(34), Height);
            number.SetBounds(Theme.Px(34), 0, Width - Theme.Px(68), Height);
            number.TextAlign = ContentAlignment.MiddleCenter;
            number.Font = Theme.Ui(10f, true);
            number.ForeColor = Theme.Text;
            number.Text = value.ToString();
            minus.Click += (s, e) => Value -= Step;
            plus.Click += (s, e) => Value += Step;
            Controls.Add(minus);
            Controls.Add(number);
            Controls.Add(plus);
        }

        public int Value
        {
            get { return value; }
            set
            {
                int next = Math.Max(Minimum, Math.Min(Maximum, value));
                if (next == this.value) return;
                this.value = next;
                number.Text = next.ToString();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>제목이 있는 둥근 상자.</summary>
    /// <summary>Card와 같은 방식(Put으로 항목을 쌓음)이지만, 상자 테두리나 그림자 없이 굵은 작은
    /// 제목과 맨 아래 가는 구분선만으로 구간을 나눕니다. 참고한 다른 앱(VRC Guard)처럼, 그리고
    /// 이미 환경설정 화면(GeneralForm)에서 쓰던 방식과 맞춰, "상자 안에 상자"가 겹치는 느낌 대신
    /// 화면 전체가 하나로 이어져 보이게 합니다. 꼭 떠 있어야 하는 곳(드롭다운 메뉴 등)이 아니면
    /// 이쪽을 기본으로 씁니다.</summary>
    /// <summary>사이드바와 번역 기록 사이의 얇은 경계. 드래그해서 사이드바 폭을 늘리거나 줄일 수
    /// 있게 합니다. 손을 떼면(WidthChanged) 그 폭을 설정에 저장할 수 있게 알립니다.</summary>
    public class SidebarSplitter : Panel
    {
        private readonly Control target;
        private readonly int min, max;
        private bool dragging;
        private bool hover;
        private int dragStartX, dragStartWidth;

        public event Action<int> WidthChanged;

        public SidebarSplitter(Control target, int min, int max)
        {
            this.target = target;
            this.min = min;
            this.max = max;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer, true);
            Dock = DockStyle.Left;
            Width = Theme.Px(6);
            Cursor = Cursors.SizeWE;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                dragging = true;
                Capture = true; // 드래그 중 마우스가 이 얇은 경계를 벗어나도 계속 따라오게 합니다.
                dragStartX = MousePosition.X;
                dragStartWidth = target.Width;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging)
            {
                int next = Math.Max(min, Math.Min(max, dragStartWidth + (MousePosition.X - dragStartX)));
                if (target.Width != next) target.Width = next;
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragging)
            {
                dragging = false;
                Capture = false;
                if (WidthChanged != null) WidthChanged(target.Width);
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Back);
            int cx = Width / 2;
            using (var pen = new Pen(hover || dragging ? Theme.Accent : Theme.Border))
                e.Graphics.DrawLine(pen, cx, 0, cx, Height);
        }
    }

    public class Section : Panel
    {
        private readonly string title;
        private int next;

        public Section(string title, int width)
        {
            this.title = title;
            Width = width;
            BackColor = Theme.Back;
            next = string.IsNullOrEmpty(title) ? 0 : Theme.Px(26);
            Height = next;
            Margin = new Padding(0, 0, 0, Theme.Px(16));
        }

        public int Inner { get { return Width; } }

        public void Put(Control control, int gap = 6)
        {
            control.Left = 0;
            control.Top = next;
            control.Width = Inner;
            Controls.Add(control);
            Theme.FitLabelHeight(control);
            next += control.Height + Theme.Px(gap);
            Height = next + Theme.Px(10);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Behind(this));
            if (!string.IsNullOrEmpty(title))
                using (Font font = Theme.Ui(10f, true))
                    TextRenderer.DrawText(e.Graphics, title, font, new Point(0, 0), Theme.Text);
            using (var pen = new Pen(Theme.Border))
                e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
        }
    }

    public class Card : Panel
    {
        private string title;
        private int next;

        /// <summary>카드 제목. 바뀔 때만 다시 그립니다(예: VRChat 카드가 로컬 전송용으로 쓰일 때).</summary>
        public string Title
        {
            get { return title; }
            set { if (title != value) { title = value; Invalidate(); } }
        }

        public Card(string title, int width)
        {
            this.title = title;
            Width = width;
            BackColor = Theme.Surface;
            DoubleBuffered = true;
            next = Theme.Px(40);
            Height = next + Theme.Px(10);
            Margin = new Padding(0, 0, 0, Theme.Px(10));
        }

        public int Inner { get { return Width - Theme.Px(28); } }

        /// <summary>항목을 아래에 차례로 놓습니다.</summary>
        public void Put(Control control, int gap = 6)
        {
            control.Left = Theme.Px(14);
            control.Top = next;
            control.Width = Inner;
            Controls.Add(control);
            Theme.FitLabelHeight(control);
            next += control.Height + Theme.Px(gap);
            Height = next + Theme.Px(6);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Behind(this));
            var area = new Rectangle(0, 0, Width - 1, Height - 1);
            // 선으로만 배경과 구분하던 예전 방식 대신, 아주 옅은 그림자로 배경 위에 떠 있는
            // 느낌을 줍니다(요즘 흔히 쓰는 "떠 있는 카드" 느낌에 가깝게).
            Theme.Shadow(e.Graphics, area, Theme.Px(14));
            Theme.Fill(e.Graphics, area, Theme.Px(14), Theme.Surface);
            using (Font font = Theme.Ui(10.5f, true))
                TextRenderer.DrawText(e.Graphics, title, font, new Point(Theme.Px(14), Theme.Px(12)), Theme.Text);
        }

        // ---- 접기 ----

        private Panel body;
        private RoundButton fold;
        private int bodyHeight;
        private bool collapsed;

        public bool Collapsed
        {
            get { return collapsed; }
            set
            {
                collapsed = value;
                Arrange();
            }
        }

        /// <summary>
        /// 지금까지 놓은 항목을 접을 수 있게 합니다. 제목이나 오른쪽 버튼을 누르면 펼치고 접습니다.
        /// </summary>
        public void MakeCollapsible(bool startCollapsed)
        {
            int header = Theme.Px(38);
            body = new Panel { Left = 0, Top = header, Width = Width, BackColor = Theme.Surface };
            while (Controls.Count > 0)
            {
                Control child = Controls[0];
                child.Top -= header;
                body.Controls.Add(child);
            }
            bodyHeight = Height - header - Theme.Px(6);
            fold = new RoundButton();
            fold.SetBounds(Width - Theme.Px(46), Theme.Px(7), Theme.Px(34), Theme.Px(26));
            fold.Click += (s, e) => Collapsed = !Collapsed;
            Controls.Add(fold);
            Controls.Add(body);
            Cursor = Cursors.Hand;
            body.Cursor = Cursors.Default;
            MouseClick += (s, e) => { if (e.Y < header) Collapsed = !Collapsed; };
            Collapsed = startCollapsed;
        }

        /// <summary>접는 영역의 높이를 바꿉니다.</summary>
        public void SetBodyHeight(int height)
        {
            bodyHeight = height;
            Arrange();
        }

        private void Arrange()
        {
            if (body == null) return;
            body.Visible = !collapsed;
            body.Height = bodyHeight;
            fold.Text = collapsed ? "▾" : "▴";
            fold.AccessibleName = collapsed ? Lang.T("펼치기", "展开", "Expand") : Lang.T("접기", "收起", "Collapse");
            Height = Theme.Px(38) + (collapsed ? Theme.Px(2) : bodyHeight + Theme.Px(6));
            Invalidate();
        }
    }

    /// <summary>둥근 입력 칸.</summary>
    public class InputBox : Panel
    {
        public readonly TextBox Box = new TextBox();

        public InputBox()
        {
            BackColor = Theme.Field;
            Height = Theme.Px(34);
            Box.BorderStyle = BorderStyle.None;
            Box.BackColor = Theme.Field;
            Box.ForeColor = Theme.Text;
            Box.Font = Theme.Ui(10f);
            Controls.Add(Box);
            Click += (s, e) => Box.Focus();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            Box.SetBounds(Theme.Px(10), (Height - Box.PreferredHeight) / 2, Width - Theme.Px(20), Box.PreferredHeight);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Behind(this));
            Theme.Fill(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), Theme.Px(8), Theme.Field);
        }
    }

    /// <summary>색 점과 함께 상태를 보여줍니다.</summary>
    public class StatusPill : Control
    {
        private Color color = Theme.Warning;
        // 게임에 집중하고 있으면 작은 글자 하나만으로는 끊김을 놓치기 쉽다는 지적이 있어, 연결이
        // 끊길 때(경고색으로 바뀔 때)만 점을 몇 번 깜빡여 눈에 띄게 합니다.
        private readonly System.Windows.Forms.Timer blink =
            new System.Windows.Forms.Timer { Interval = 260 };
        private int blinkLeft;
        private bool dotVisible = true;

        public StatusPill()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = Theme.Ui(9.5f, true);
            blink.Tick += (s, e) =>
            {
                dotVisible = !dotVisible;
                Invalidate();
                if (--blinkLeft <= 0) { blink.Stop(); dotVisible = true; Invalidate(); }
            };
            Disposed += (s, e) => blink.Dispose();
        }

        public void Set(string text, Color newColor)
        {
            if (newColor == Theme.Warning && color != Theme.Warning)
            {
                blinkLeft = 5;
                dotVisible = true;
                blink.Start();
            }
            else if (newColor != Theme.Warning)
            {
                blink.Stop();
                dotVisible = true;
            }
            Text = text;
            color = newColor;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Behind(this));
            int dot = Theme.Px(9);
            int textWidth = Math.Min(TextRenderer.MeasureText(Text, Font).Width, Width - Theme.Px(36));
            int width = textWidth + Theme.Px(36);
            var area = new Rectangle(Width - width - 1, 0, width, Height - 1);
            Theme.Fill(g, area, Height / 2, Theme.Surface);
            if (dotVisible)
                using (var brush = new SolidBrush(color))
                    g.FillEllipse(brush, area.X + Theme.Px(12), (Height - dot) / 2, dot, dot);
            TextRenderer.DrawText(g, Text, Font,
                new Rectangle(area.X + Theme.Px(26), 0, textWidth + Theme.Px(4), Height), Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }
}
