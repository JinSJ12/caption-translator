using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>
    /// 번역 기록을 카드 목록으로 보여줍니다. 맨 아래를 보고 있으면 새 번역을 따라가고,
    /// 위로 올려 읽는 중에는 위치를 옮기지 않습니다. 오른쪽 클릭으로 복사합니다.
    /// 언어가 셋이라 한 발화에 번역이 여러 개(예: 중국어용, 영어용) 올 수 있는데, 따로따로
    /// 카드를 쌓으면 번역을 받는 입장에서 어느 게 무슨 언어인지 헷갈릴 수 있어(번역받는 사람 쪽
    /// 화면이 아니라, "번역만 보기"를 끄고 전부 보는 화면 기준), 같은 발화(같은 사람·같은 원문)의
    /// 번역은 한 카드에 모아 보여줍니다.
    /// </summary>
    public class LogView : Control
    {
        private const TextFormatFlags Wrap =
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

        private class Row
        {
            public List<Translation> Group;
            public int Top;
            public int Height;
            public int OriginalHeight;
            public int[] TextHeights;
        }

        private readonly List<Row> rows = new List<Row>();
        private List<Translation> items = new List<Translation>();
        private bool showOriginal = true;
        private float zoom = 1f;
        private int offset;
        private int total;
        private bool follow = true;
        private int extraSpacing;
        private bool draggingBar;
        private int dragStartY;
        private int dragStartOffset;

        /// <summary>항목의 사용자 표시를 바꾸려고 할 때.</summary>
        public event Action<string> SpeakerEditRequested;
        /// <summary>이 이름에 사용자 설정 메뉴를 보일지.</summary>
        public Func<string, bool> CanEditSpeaker;

        public LogView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Back;
        }

        /// <summary>글자 배율. 1이 기본입니다.</summary>
        public float Zoom
        {
            get { return zoom; }
            set { zoom = value; Rebuild(); }
        }

        /// <summary>항목(카드) 사이 여백에 더할 px(100% 배율 기준). 사용자가 환경설정에서
        /// 직접 조절할 수 있게 둔 값으로, 0이 기본입니다.</summary>
        public int ExtraSpacing
        {
            get { return extraSpacing; }
            set { extraSpacing = value; Rebuild(); }
        }

        public void SetItems(List<Translation> list, bool original)
        {
            items = list;
            showOriginal = original;
            Rebuild();
        }

        private int Gap { get { return Theme.Px(8 + extraSpacing); } }
        private int Padding_ { get { return Theme.Px(14); } }

        // 넓은 화면에서는 글줄이 너무 길어지지 않게 가운데에 모읍니다.
        private int CardWidth { get { return Math.Max(100, Math.Min(Width - Theme.Px(18), Theme.Px(900 * zoom))); } }
        private int CardLeft { get { return Math.Max(0, (Width - Theme.Px(10) - CardWidth) / 2); } }

        private Font SmallFont() { return Theme.Ui(9f * zoom, true); }
        private Font OriginalFont(Translation item)
        {
            return new Font(CaptionStore.FontName(item.SourceLang ?? "ko"), 10.5f * zoom);
        }
        private Font TextFont(Translation item)
        {
            return new Font(CaptionStore.FontName(item.TargetLang ?? "ko"), 15f * zoom, FontStyle.Bold);
        }

        /// <summary>언어가 늘어도 그대로 쓸 수 있게 코드별 짧은 글자 하나를 사전에서 찾아 붙입니다
        /// (모르는 코드면 그 코드 자체를 보여줍니다).</summary>
        private static string Short(string lang)
        {
            if (lang == "ko") return Lang.T("한", "韩", "Ko");
            if (lang == "zh") return Lang.T("中", "中", "Zh");
            if (lang == "en") return Lang.T("영", "英", "En");
            return lang ?? "?";
        }

        private void Rebuild()
        {
            rows.Clear();
            int y = 0;
            int inner = CardWidth - Padding_ * 2;
            using (Font small = SmallFont())
            {
                int i = 0;
                while (i < items.Count)
                {
                    int j = i + 1;
                    // 같은 사람이 같은 원문을 말한 것끼리(= 한 발화의 언어별 번역들) 묶습니다.
                    while (j < items.Count && items[j].Speaker == items[i].Speaker &&
                        items[j].Original == items[i].Original) j++;
                    List<Translation> group = items.GetRange(i, j - i);
                    var row = new Row { Group = group, Top = y };
                    if (showOriginal)
                        using (Font font = OriginalFont(group[0]))
                            row.OriginalHeight = TextRenderer.MeasureText(
                                group[0].Original, font, new Size(inner, 10000), Wrap).Height;
                    row.TextHeights = new int[group.Count];
                    int textTotal = 0;
                    for (int k = 0; k < group.Count; k++)
                    {
                        using (Font font = TextFont(group[k]))
                        {
                            int h = TextRenderer.MeasureText(group[k].Text, font, new Size(inner, 10000), Wrap).Height;
                            row.TextHeights[k] = h;
                            textTotal += h + (k > 0 ? Theme.Px(2) : 0);
                        }
                    }
                    row.Height = Padding_ * 2 - Theme.Px(6) + small.Height + row.OriginalHeight + textTotal;
                    rows.Add(row);
                    y += row.Height + Gap;
                    i = j;
                }
            }
            total = Math.Max(0, y - Gap);
            offset = follow ? MaxOffset : Math.Min(offset, MaxOffset);
            Invalidate();
        }

        private int MaxOffset { get { return Math.Max(0, total - Height); } }

        private void ScrollTo(int value)
        {
            offset = Math.Max(0, Math.Min(MaxOffset, value));
            follow = offset >= MaxOffset - Theme.Px(4);
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Rebuild();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            if (rows.Count == 0)
            {
                using (Font font = Theme.Ui(11f * zoom))
                    TextRenderer.DrawText(g, Lang.T("받은 번역이 여기에 쌓입니다\n태블릿 앱을 같은 서버에 연결하고 기본 화면에 두세요", "收到的翻译会显示在这里\n请让平板应用连接同一服务器并停留在主界面",
                        "Received translations pile up here\nConnect the tablet app to the same server and leave it on the main screen"),
                        font, ClientRectangle, Theme.Muted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }

            using (Font small = SmallFont())
            {
                foreach (Row row in rows)
                {
                    int top = row.Top - offset;
                    if (top > Height || top + row.Height < 0) continue;
                    List<Translation> group = row.Group;
                    Translation first = group[0];
                    var card = new Rectangle(CardLeft, top, CardWidth - 1, row.Height - 1);
                    Theme.Fill(g, card, Theme.Px(12), Theme.Surface);

                    string who = first.Speaker == null
                        ? Lang.T("직접 입력", "手动输入", "Typed manually") : CaptionStore.DisplayName(first.Speaker);
                    Color color = first.Speaker == null ? Theme.Muted : CaptionStore.SpeakerColor(first.Speaker);
                    // 말한 사람 색을 카드 왼쪽에 띠로도 보여줘서, 글을 안 읽어도 누가 이어 말했는지 한눈에 보입니다.
                    if (first.Speaker != null)
                    {
                        var stripe = new Rectangle(card.X, card.Y, Theme.Px(4), card.Height);
                        Theme.Fill(g, stripe, Theme.Px(2), color);
                    }

                    int x = card.X + Padding_;
                    int width = CardWidth - Padding_ * 2;
                    int y = top + Padding_ - Theme.Px(4);
                    TextRenderer.DrawText(g, who, small, new Rectangle(x, y, width - Theme.Px(150), small.Height),
                        color, Theme.Surface, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                    // 번역이 여러 개 묶여 있으면 카드 하나에 여러 언어가 같이 보이므로, 여기는
                    // 말한 언어(원문)와 시각만 보여주고, 각 번역이 무슨 언어인지는 그 줄 앞에 답니다.
                    string info = Short(first.SourceLang) + "   " + first.ReceivedAt.ToString("HH:mm:ss");
                    TextRenderer.DrawText(g, info, small, new Rectangle(x, y, width, small.Height),
                        Theme.Muted, Theme.Surface, TextFormatFlags.Right);
                    y += small.Height + Theme.Px(2);

                    if (showOriginal)
                    {
                        using (Font font = OriginalFont(first))
                            TextRenderer.DrawText(g, first.Original, font,
                                new Rectangle(x, y, width, row.OriginalHeight), Theme.Muted, Theme.Surface, Wrap);
                        y += row.OriginalHeight;
                    }
                    for (int k = 0; k < group.Count; k++)
                    {
                        Translation item = group[k];
                        string label = group.Count > 1 ? Short(item.TargetLang) + ": " : "";
                        using (Font font = TextFont(item))
                            TextRenderer.DrawText(g, label + item.Text, font,
                                new Rectangle(x, y, width, row.TextHeights[k]), Theme.Text, Theme.Surface, Wrap);
                        y += row.TextHeights[k] + Theme.Px(2);
                    }
                }
            }

            Rectangle thumb = Thumb();
            if (!thumb.IsEmpty) Theme.Fill(g, thumb, thumb.Width / 2, draggingBar ? Theme.Muted : Theme.Border);
        }

        private Rectangle Thumb()
        {
            if (MaxOffset == 0) return Rectangle.Empty;
            int height = Math.Max(Theme.Px(30), (int)((long)Height * Height / total));
            int top = (int)((long)(Height - height) * offset / MaxOffset);
            return new Rectangle(Width - Theme.Px(7), top, Theme.Px(6), height);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            ScrollTo(offset - e.Delta * Theme.Px(60) / 120);
            base.OnMouseWheel(e);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            // 마우스를 올리면 바로 휠로 넘길 수 있게 합니다. 입력 중인 칸의 초점은 뺏지 않습니다.
            Form form = FindForm();
            if (form != null && Form.ActiveForm == form && !(form.ActiveControl is TextBox)) Focus();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left && e.X >= Width - Theme.Px(14) && MaxOffset > 0)
            {
                Rectangle thumb = Thumb();
                if (e.Y < thumb.Top || e.Y > thumb.Bottom)
                    ScrollTo((int)((long)MaxOffset * e.Y / Math.Max(1, Height)));
                draggingBar = true;
                dragStartY = e.Y;
                dragStartOffset = offset;
            }
            else if (e.Button == MouseButtons.Right)
            {
                ShowMenu(e.Location);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (draggingBar)
            {
                int room = Math.Max(1, Height - Thumb().Height);
                ScrollTo(dragStartOffset + (int)((long)(e.Y - dragStartY) * MaxOffset / room));
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            draggingBar = false;
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override bool IsInputKey(Keys key)
        {
            return key == Keys.Up || key == Keys.Down || base.IsInputKey(key);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Up) ScrollTo(offset - Theme.Px(50));
            else if (e.KeyCode == Keys.Down) ScrollTo(offset + Theme.Px(50));
            else if (e.KeyCode == Keys.PageUp) ScrollTo(offset - Height);
            else if (e.KeyCode == Keys.PageDown) ScrollTo(offset + Height);
            else if (e.KeyCode == Keys.Home) ScrollTo(0);
            else if (e.KeyCode == Keys.End) ScrollTo(MaxOffset);
            base.OnKeyDown(e);
        }

        private void ShowMenu(Point point)
        {
            Row row = rows.Find(r => point.Y + offset >= r.Top && point.Y + offset < r.Top + r.Height);
            if (row == null) return;
            // 번역이 여러 개 묶여 있으면 줄바꿈으로 이어 붙여 한 번에 복사합니다.
            string text = string.Join("\n", row.Group.Select(t => t.Text));
            string original = row.Group[0].Original;
            var menu = new ContextMenuStrip();
            menu.Items.Add(Lang.T("번역 복사", "复制译文", "Copy translation"), null, (s, e) => Copy(text));
            menu.Items.Add(Lang.T("원문 복사", "复制原文", "Copy original"), null, (s, e) => Copy(original));
            string speaker = row.Group[0].Speaker;
            if (speaker != null && SpeakerEditRequested != null &&
                (CanEditSpeaker == null || CanEditSpeaker(speaker)))
                menu.Items.Add(Lang.T("이 사용자의 이름·색 바꾸기", "修改此用户的名称和颜色", "Change this user's name and color"), null,
                    (s, e) => SpeakerEditRequested(speaker));
            menu.Closed += (s, e) => BeginInvoke(new Action(menu.Dispose));
            menu.Show(this, point);
        }

        private static void Copy(string text)
        {
            try { Clipboard.SetText(text); }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                // 다른 프로그램이 클립보드를 쓰는 중입니다.
            }
        }
    }

    /// <summary>번역 기록만 화면 가득 보여줍니다. Esc 또는 F11로 닫습니다.</summary>
    public class LogForm : Form
    {
        public readonly LogView View = new LogView();
        public event Action<int> ScaleChanged;
        private int scale;

        public LogForm(Rectangle screen, int startScale)
        {
            scale = startScale >= 80 && startScale <= 260 ? startScale : 140;
            Text = Lang.T("번역 기록", "翻译记录", "Translation log");
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Bounds = screen;
            BackColor = Theme.Back;
            KeyPreview = true;

            var bar = new Panel { Dock = DockStyle.Top, Height = Theme.Px(58), BackColor = Theme.Back };
            var title = new Label
            {
                Text = Lang.T("번역 기록", "翻译记录", "Translation log"), AutoSize = true, Font = Theme.Ui(14f, true), ForeColor = Theme.Text,
                Left = Theme.Px(22), Top = Theme.Px(15)
            };
            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Right, AutoSize = true, WrapContents = false,
                Padding = new Padding(0, Theme.Px(12), Theme.Px(14), 0), BackColor = Theme.Back
            };
            var smaller = new RoundButton { Text = Lang.T("글자 −", "字体 −", "Font −") };
            var larger = new RoundButton { Text = Lang.T("글자 +", "字体 +", "Font +") };
            var close = new RoundButton { Text = Lang.T("닫기 (Esc)", "关闭 (Esc)", "Close (Esc)"), Primary = true };
            // 고정 폭 대신 글 길이에 맞춰("Close (Esc)"가 "닫기 (Esc)"보다 길어도 안 잘리게).
            smaller.AutoWidth(Theme.Px(34));
            larger.AutoWidth(Theme.Px(34));
            close.AutoWidth(Theme.Px(34));
            smaller.Click += (s, e) => ChangeScale(-20);
            larger.Click += (s, e) => ChangeScale(20);
            close.Click += (s, e) => Close();
            buttons.Controls.Add(smaller);
            buttons.Controls.Add(larger);
            buttons.Controls.Add(close);
            bar.Controls.Add(title);
            bar.Controls.Add(buttons);

            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Theme.Px(18), 0, Theme.Px(8), Theme.Px(14)) };
            View.Dock = DockStyle.Fill;
            View.Zoom = scale / 100f;
            body.Controls.Add(View);
            Controls.Add(body);
            Controls.Add(bar);
            Shown += (s, e) => View.Focus();
        }

        private void ChangeScale(int step)
        {
            scale = Math.Max(80, Math.Min(260, scale + step));
            View.Zoom = scale / 100f;
            if (ScaleChanged != null) ScaleChanged(scale);
            View.Focus();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape || e.KeyCode == Keys.F11)
            {
                e.Handled = true;
                Close();
                return;
            }
            base.OnKeyDown(e);
        }
    }
}
