using System;
using System.Drawing;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>"내 프로필" 글을 눌렀을 때 바로 뜨는, 불리는 이름(번역 용어집)만 다루는 작은 창.
    /// 예전엔 이 글을 누르면 엉뚱하게 마이크 설정 창이 열렸고(닉네임 칸은 사실 환경설정 쪽에
    /// 있었음), 그마저도 VRChat·마이크·일반 설정이 다 섞인 큰 창 안에서 스크롤해 찾아야 했습니다.
    /// 디스코드로 말할 때도 똑같이 쓰는, VRChat/마이크와 무관한 공통 기능이라 독립된 창으로 뺍니다.</summary>
    public class ProfileForm : Form
    {
        private readonly InputBox profileKo = new InputBox();
        private readonly InputBox profileZh = new InputBox();
        private readonly InputBox profileEn = new InputBox();

        public ProfileForm(Settings settings, Action profileChanged)
        {
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            KeyPreview = true;
            Font = Theme.Ui(9.5f);
            BackColor = Theme.Surface;
            ForeColor = Theme.Text;
            Text = Lang.T("내 프로필", "我的资料", "My profile");
            WindowStyle.Rounded(this);

            int pad = Theme.Px(14);
            int inner = Theme.Px(300);
            int y = Theme.Px(12);

            Add(new Label
            {
                Text = Lang.T("불리는 이름 (번역 용어집)", "被称呼的名字（翻译词库）", "Called name (translation glossary)"),
                Font = Theme.Ui(10.5f, true), Height = Theme.Px(24)
            }, pad, ref y, inner, 6);

            Add(Wrapped(Lang.T(
                "디스코드 /profile 명령과 같은 등록입니다. 디스코드에서 이미 등록했다면 같은 이름을 쓰는 한 "
                + "여기서 다시 입력하지 않아도 됩니다 — 비워 두면 그 언어는 그대로 둡니다.",
                "与 Discord 的 /profile 命令作用相同。如果已在 Discord 中用相同名称注册过，这里无需重复填写"
                + "——留空表示该语言保持不变。",
                "Same registration as Discord's /profile command. If you already registered there, you don't "
                + "need to re-enter it here as long as the name matches — leave a language blank to leave it unchanged."),
                inner), pad, ref y, inner, 10);

            AddField(Lang.T("한국어", "韩语", "Korean"), profileKo, settings.ProfileKo,
                Lang.T("한국어로 불리는 이름", "韩语里被称呼的名字", "Name called in Korean"), pad, ref y, inner);
            AddField(Lang.T("中文", "中文", "Chinese"), profileZh, settings.ProfileZh,
                Lang.T("중국어로 불리는 이름", "中文里被称呼的名字", "Name called in Chinese"), pad, ref y, inner);
            AddField(Lang.T("English", "English", "English"), profileEn, settings.ProfileEn,
                Lang.T("영어로 불리는 이름", "英语里被称呼的名字", "Name called in English"), pad, ref y, inner);

            profileKo.Box.TextChanged += (s, e) => settings.ProfileKo = profileKo.Box.Text.Trim();
            profileZh.Box.TextChanged += (s, e) => settings.ProfileZh = profileZh.Box.Text.Trim();
            profileEn.Box.TextChanged += (s, e) => settings.ProfileEn = profileEn.Box.Text.Trim();

            y += Theme.Px(4);
            var close = new RoundButton { Text = Lang.T("닫기", "关闭", "Close"), Primary = true };
            close.SetBounds(pad, y, inner, Theme.Px(34));
            close.Click += (s, e) => Close();
            Controls.Add(close);
            y += Theme.Px(34) + Theme.Px(14);

            ClientSize = new Size(inner + pad * 2, y);

            FormClosed += (s, e) => { if (profileChanged != null) profileChanged(); };
        }

        /// <summary>버튼이 있는 줄의 오른쪽/왼쪽에, 화면 밖으로는 나가지 않게 놓습니다
        /// (ColorPopup.Place와 같은 방식).</summary>
        public static Point Place(Rectangle anchor, Size popup, Rectangle screen, int gap)
        {
            int x = anchor.Right + gap;
            if (x + popup.Width > screen.Right) x = anchor.Left - gap - popup.Width;
            x = Math.Max(screen.Left, Math.Min(screen.Right - popup.Width, x));
            int y = anchor.Top - popup.Height / 3;
            y = Math.Max(screen.Top + gap, Math.Min(screen.Bottom - popup.Height - gap, y));
            return new Point(x, y);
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
            if (key == Keys.Escape || key == Keys.Enter) { Close(); return true; }
            return base.ProcessCmdKey(ref message, key);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Border))
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        private void AddField(string label, InputBox box, string value, string accessibleName,
            int left, ref int y, int width)
        {
            Add(new Label { Text = label, ForeColor = Theme.Muted, Height = Theme.Px(18), Font = Theme.Ui(8.5f) },
                left, ref y, width, 2);
            box.Box.MaxLength = 32;
            box.Box.Text = value ?? "";
            box.Box.AccessibleName = accessibleName;
            Add(box, left, ref y, width, 10);
        }

        private void Add(Control control, int left, ref int y, int width, int gap)
        {
            control.Width = width;
            Controls.Add(control);
            Theme.FitLabelHeight(control);
            control.SetBounds(left, y, width, control.Height);
            y += control.Height + Theme.Px(gap);
        }

        private static Label Wrapped(string text, int width)
        {
            var label = new Label { Text = text, ForeColor = Theme.Muted, Font = Theme.Ui(8.5f), Width = width };
            label.Height = TextRenderer.MeasureText(text, label.Font, new Size(width, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Theme.Px(2);
            return label;
        }
    }
}
