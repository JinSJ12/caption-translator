using System;
using System.Drawing;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>처음 실행했을 때만 한 번 뜨는 짧은 안내. 화면 언어부터 먼저 고르고(아직 어느
    /// 언어인지 모르는 채로 닉네임부터 물으면 안내 자체를 못 읽을 수 있어 최우선으로 둡니다),
    /// 그다음 닉네임, 마지막으로 VRChat 자동 인식 안내 순서로 짧게 보여 줍니다.</summary>
    public class WelcomeForm : Form
    {
        private readonly Settings settings;
        private readonly Panel page0 = new Panel();
        private readonly Panel page1 = new Panel();
        private readonly Panel page2 = new Panel();
        private readonly InputBox nickname = new InputBox();
        private readonly RoundButton next = new RoundButton();
        private readonly RoundButton done = new RoundButton();
        private readonly int pad;
        private readonly int inner;
        private int contentHeight;

        public WelcomeForm(Settings settings)
        {
            this.settings = settings;
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = false;
            KeyPreview = true;
            Font = Theme.Ui(9.5f);
            BackColor = Theme.Surface;
            ForeColor = Theme.Text;
            WindowStyle.Rounded(this);

            pad = Theme.Px(18);
            inner = Theme.Px(320);

            BuildPage0();
            Controls.Add(page0);
            Controls.Add(page1);
            Controls.Add(page2);
            page1.Visible = false;
            page2.Visible = false;
        }

        private void BuildPage0()
        {
            int y = Theme.Px(14);
            Add(page0, new Label
            {
                Text = "먼저 화면 언어를 골라 주세요 / 请选择界面语言 / Choose your display language",
                Font = Theme.Ui(10.5f, true), Width = inner
            }, pad, ref y, inner, 16);

            AddLanguageButton(page0, "한국어", "ko", pad, ref y);
            AddLanguageButton(page0, "中文", "zh", pad, ref y);
            AddLanguageButton(page0, "English", "en", pad, ref y);

            int height = y + Theme.Px(4);
            page0.SetBounds(0, 0, inner + pad * 2, height);
            ClientSize = new Size(inner + pad * 2, height);
        }

        private void AddLanguageButton(Panel page, string label, string code, int left, ref int y)
        {
            var button = new RoundButton { Text = label, Primary = code == "ko" };
            button.SetBounds(left, y, inner, Theme.Px(34));
            button.Click += (s, e) => ChooseLanguage(code);
            page.Controls.Add(button);
            y += Theme.Px(34) + Theme.Px(8);
        }

        private void ChooseLanguage(string code)
        {
            settings.Language = code;
            Lang.Use(code);
            Text = Lang.T("환영합니다", "欢迎", "Welcome");

            int buttonArea = Theme.Px(34) + Theme.Px(18);
            int bottom1 = BuildPage1();
            int bottom2 = BuildPage2();
            contentHeight = Math.Max(bottom1, bottom2) + buttonArea;

            next.SetBounds(pad, contentHeight - buttonArea + Theme.Px(4), inner, Theme.Px(34));
            done.SetBounds(pad, contentHeight - buttonArea + Theme.Px(4), inner, Theme.Px(34));

            ClientSize = new Size(inner + pad * 2, contentHeight);
            page1.SetBounds(0, 0, ClientSize.Width, ClientSize.Height);
            page2.SetBounds(0, 0, ClientSize.Width, ClientSize.Height);

            page0.Visible = false;
            page1.Visible = true;
        }

        private int BuildPage1()
        {
            int y = Theme.Px(14);
            Add(page1, new Label
            {
                Text = Lang.T("처음이시군요 — 불리고 싶은 이름을 알려 주세요",
                    "初次见面 — 请告诉我们想被称呼的名字", "First time here — tell us what to call you"),
                Font = Theme.Ui(11f, true), Width = inner
            }, pad, ref y, inner, 10);

            Add(page1, Wrapped(Lang.T(
                "마이크·채팅으로 보낼 때 다른 사람 화면에 보일 이름입니다. 나중에 언제든 바꿀 수 있어요.",
                "通过麦克风或聊天发送时，会显示在别人画面上的名字。以后随时可以更改。",
                "The name others see when you speak through the mic or chat. You can change it anytime later."),
                inner), pad, ref y, inner, 14);

            nickname.Box.MaxLength = 32;
            nickname.Box.Text = settings.MicName ?? "";
            nickname.Box.AccessibleName = Lang.T("불리고 싶은 이름", "想被称呼的名字", "Name you want to be called");
            nickname.Box.TextChanged += (s, e) => settings.MicName = nickname.Box.Text.Trim();
            Add(page1, nickname, pad, ref y, inner, 8);

            next.Text = Lang.T("다음", "下一步", "Next");
            next.Primary = true;
            next.Click += (s, e) => { page1.Visible = false; page2.Visible = true; };
            page1.Controls.Add(next);
            return y;
        }

        private int BuildPage2()
        {
            int y = Theme.Px(14);
            Add(page2, new Label
            {
                Text = Lang.T("VRChat은 켜기만 하면 됩니다", "VRChat 只需打开即可", "Just open VRChat — that's it"),
                Font = Theme.Ui(11f, true), Width = inner
            }, pad, ref y, inner, 10);

            Add(page2, Wrapped(Lang.T(
                "VRChat을 실행하면 이 앱이 자동으로 알아채고 VRC 모드로 바뀝니다 — 방·친구 목록,"
                + " VR 자막 같은 VRChat 전용 기능이 그때 나타납니다. 따로 설정할 건 없어요.",
                "打开 VRChat 后，本应用会自动识别并切换到 VRC 模式——此时会出现房间、好友列表、"
                + "VR 字幕等 VRChat 专属功能。无需额外设置。",
                "Once you launch VRChat, this app detects it automatically and switches to VRC mode — that's"
                + " when room/friend lists and VR captions (VRChat-only features) show up. Nothing to set up."),
                inner), pad, ref y, inner, 8);

            done.Text = Lang.T("시작하기", "开始使用", "Get started");
            done.Primary = true;
            done.Click += (s, e) => Close();
            page2.Controls.Add(done);
            return y;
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
            if (key == Keys.Escape) { Close(); return true; }
            if (key == Keys.Enter && page1.Visible) { next.PerformClick(); return true; }
            if (key == Keys.Enter && page2.Visible) { done.PerformClick(); return true; }
            return base.ProcessCmdKey(ref message, key);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Border))
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        private void Add(Panel page, Control control, int left, ref int y, int width, int gap)
        {
            control.Width = width;
            page.Controls.Add(control);
            Theme.FitLabelHeight(control);
            control.SetBounds(left, y, width, control.Height);
            y += control.Height + Theme.Px(gap);
        }

        private static Label Wrapped(string text, int width)
        {
            var label = new Label { Text = text, ForeColor = Theme.Muted, Font = Theme.Ui(9f), Width = width };
            label.Height = TextRenderer.MeasureText(text, label.Font, new Size(width, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Theme.Px(2);
            return label;
        }
    }
}
