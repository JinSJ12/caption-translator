using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>
    /// Windows 자동 실행과, 이 앱이 설치한 것을 정리하는 창. 파일을 직접 지우지 않고 RTSS의 공식
    /// 제거 프로그램을 열며, 어느 것도 사용자가 그 창에서 확인한 뒤에만 진행됩니다.
    /// </summary>
    public class GeneralForm : Panel
    {
        private readonly RoundButton updateButton = new RoundButton();
        private readonly RoundButton checkUpdateButton = new RoundButton();
        private readonly Label updateLabel = new Label();
        private readonly ToggleSwitch autoStart = new ToggleSwitch();
        private readonly RoundButton healthButton = new RoundButton();
        private readonly Label healthLabel = new Label();
        private readonly Label rtssStatus = new Label();
        private readonly RoundButton rtssButton = new RoundButton();
        private readonly Label settingsStatus = new Label();
        private readonly Timer poll = new Timer { Interval = 300 };
        private readonly RoundButton accentButton = new RoundButton();
        private readonly Stepper logFontStepper = new Stepper(50, 200, 10);
        private readonly Stepper logSpacingStepper = new Stepper(0, 40, 2);
        private readonly Settings settingsRef;

        /// <summary>강조색을 고르는 동안(드래그 중) 계속 울려서 바로 미리 볼 수 있게 합니다.
        /// 저장은 팝업을 닫을 때(AccentCommitted) 한 번만 합니다.</summary>
        public event Action<int> AccentPreview;
        public event Action<int> AccentCommitted;

        // 참고한 다른 앱의 "빠른 설정" 카드들처럼, 맨 위에 지금 상태를 한눈에 보여주는 작은 상자 둘.
        private readonly StatCard updateCard;
        private readonly StatCard healthCard;

        public bool AutoStartChecked { get { return autoStart.Checked; } }
        public string HealthText { get { return healthLabel.Text; } }
        public string UpdateText { get { return updateLabel.Text; } }
        public bool UpdateButtonEnabled { get { return updateButton.Enabled; } }
        public string RtssStatusText { get { return rtssStatus.Text; } }
        public string SettingsStatusText { get { return settingsStatus.Text; } }

        /// <summary>
        /// requestHealth/requestUpdate: 각 버튼을 누르면 부릅니다. get* 함수들로 결과를
        /// (연결과 같은 생명주기인 메인 창에서) 가져와 이 창이 열려 있는 동안 주기적으로 보여줍니다.
        /// </summary>
        public GeneralForm(bool autoStartOn, Action<bool> setAutoStart,
            Func<bool> rtssInstalled, Func<string> uninstallRtss, Action removeSettings,
            Action requestHealth, Func<string> getHealthText, Func<Color> getHealthColor,
            Action requestUpdate, Func<string> getLatestVersion, Func<string> getUpdateText, Func<Color> getUpdateColor,
            Action requestCheck, Settings settings, Action uiPersonalizationChanged)
        {
            settingsRef = settings;
            Font = Theme.Ui(9.5f);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;

            int width = Theme.Px(540);
            int inner = width - Theme.Px(32);
            int y = Theme.Px(16);

            // 한눈에 보기: 지금 상태를 카드 둘로 요약합니다.
            int cardGap = Theme.Px(10);
            int cardWidth = (width - Theme.Px(32) - cardGap) / 2;
            updateCard = new StatCard(Lang.T("업데이트", "更新", "Update"), cardWidth);
            healthCard = new StatCard(Lang.T("서버 상태", "服务器状态", "Server status"), cardWidth);
            updateCard.Location = new Point(Theme.Px(16), y);
            healthCard.Location = new Point(updateCard.Right + cardGap, y);
            y += updateCard.Height + Theme.Px(18);

            var updateTitle = new Label
            {
                Text = Lang.T("앱 업데이트", "应用更新", "App update"), Font = Theme.Ui(10f, true),
                AutoSize = true, Left = Theme.Px(16), Top = y
            };
            y = updateTitle.Bottom + Theme.Px(6);
            var versionLabel = new Label
            {
                Text = Lang.T("지금 버전: " + AppInfo.CurrentDisplay, "当前版本：" + AppInfo.CurrentDisplay,
                    "Current version: " + AppInfo.CurrentDisplay),
                ForeColor = Theme.Muted, AutoSize = true, Left = Theme.Px(16), Top = y
            };
            y = versionLabel.Bottom + Theme.Px(10);
            updateButton.Text = Lang.T("새 버전 받기", "接收新版本", "Get new version");
            updateButton.AutoWidth(Theme.Px(34));
            updateButton.Top = y;
            updateButton.Left = Theme.Px(16);
            updateButton.Enabled = getLatestVersion() != null;
            updateButton.Click += (s, e) => requestUpdate();
            checkUpdateButton.Text = Lang.T("지금 확인", "立即检查", "Check now");
            checkUpdateButton.AutoWidth(Theme.Px(34));
            checkUpdateButton.Top = y;
            checkUpdateButton.Left = updateButton.Right + Theme.Px(8);
            checkUpdateButton.Click += (s, e) => requestCheck();
            updateLabel.Font = Font;
            updateLabel.ForeColor = Theme.Muted;
            updateLabel.SetBounds(Theme.Px(16), updateButton.Bottom + Theme.Px(8), inner, Theme.Px(40));
            y = updateLabel.Bottom + Theme.Px(14);

            var divider0 = Divider(width, y);
            y += Theme.Px(14);

            autoStart.Text = Lang.T("Windows 시작 시 자동 실행 (트레이로 시작)", "开机自动启动（最小化到托盘）",
                "Start automatically with Windows (minimized to tray)");
            autoStart.Checked = autoStartOn;
            autoStart.SetBounds(Theme.Px(16), y, inner, Theme.Px(28));
            autoStart.CheckedChanged += (s, e) => setAutoStart(autoStart.Checked);
            y = autoStart.Bottom + Theme.Px(6);

            var autoStartInfo = Wrapped(Lang.T(
                "켜면 다음 로그인부터 창 없이 트레이에서 시작하고, 마이크·VR 자막은 그대로 동작합니다.\n" +
                "닫기(X)를 눌러도 트레이로 숨을 뿐이며, 완전히 끄려면 트레이 메뉴의 '완전히 종료'를 쓰세요.",
                "开启后，下次登录不会显示窗口，会直接缩小到托盘启动；麦克风和 VR 字幕照常运行。\n" +
                "点击关闭（X）只会缩小到托盘，要彻底退出请使用托盘菜单中的“彻底退出”。",
                "When on, it starts in the tray with no window from the next login, and mic/VR captions work as usual.\n" +
                "Clicking close (X) only hides it to the tray — to fully quit, use 'Quit completely' in the tray menu."), inner, Theme.Px(16), y);
            y = autoStartInfo.Bottom + Theme.Px(14);

            var divider1 = Divider(width, y);
            y += Theme.Px(14);

            // ---- UI 개인화 ----
            var uiTitle = new Label
            {
                Text = Lang.T("UI 개인화", "界面个性化", "UI personalization"), Font = Theme.Ui(10f, true),
                AutoSize = true, Left = Theme.Px(16), Top = y
            };
            y = uiTitle.Bottom + Theme.Px(8);

            accentButton.Text = Lang.T("색 고르기", "选择颜色", "Choose color");
            accentButton.AutoWidth(Theme.Px(30));
            accentButton.Dot = Theme.Accent;
            accentButton.Click += (s, e) => OpenAccentPicker();
            Add(LabeledRow(Lang.T("강조색", "强调色", "Accent color"), accentButton, inner),
                Theme.Px(16), ref y, inner, 8);

            logFontStepper.Value = settings.LogFontScale ?? 100;
            logFontStepper.ValueChanged += (s, e) =>
            {
                settings.LogFontScale = logFontStepper.Value;
                uiPersonalizationChanged();
            };
            Add(LabeledRow(Lang.T("번역 기록 글자 크기 (%)", "翻译记录字号（%）",
                "Translation log text size (%)"), logFontStepper, inner), Theme.Px(16), ref y, inner, 8);

            logSpacingStepper.Value = settings.LogLineSpacing;
            logSpacingStepper.ValueChanged += (s, e) =>
            {
                settings.LogLineSpacing = logSpacingStepper.Value;
                uiPersonalizationChanged();
            };
            Add(LabeledRow(Lang.T("번역 기록 줄 간격", "翻译记录行间距",
                "Translation log line spacing"), logSpacingStepper, inner), Theme.Px(16), ref y, inner, 14);

            var divider1c = Divider(width, y);
            y += Theme.Px(14);

            var healthTitle = new Label
            {
                Text = Lang.T("서버 점검", "检查服务器", "Server check"), Font = Theme.Ui(10f, true),
                AutoSize = true, Left = Theme.Px(16), Top = y
            };
            y = healthTitle.Bottom + Theme.Px(6);
            var healthInfo = Wrapped(Lang.T(
                "자막이 안 오거나 번역이 이상할 때, 봇이 살아 있는지와 번역 기기 연결을 확인합니다.",
                "字幕不出现或翻译异常时，用来确认机器人是否正常、翻译设备是否已连接。",
                "Checks whether the bot is alive and the translation device is connected, for when captions don't arrive or translation looks off."), inner, Theme.Px(16), y);
            y = healthInfo.Bottom + Theme.Px(10);

            healthButton.Text = Lang.T("서버 점검", "检查服务器", "Check server");
            healthButton.AutoWidth(Theme.Px(34));
            healthButton.Top = y;
            healthButton.Left = Theme.Px(16);
            healthButton.Click += (s, e) => requestHealth();
            healthLabel.Font = Font;
            healthLabel.ForeColor = Theme.Muted;
            healthLabel.SetBounds(Theme.Px(16), healthButton.Bottom + Theme.Px(8), inner, Theme.Px(56));
            Action refresh = () =>
            {
                healthLabel.ForeColor = getHealthColor();
                string text = getHealthText();
                if (healthLabel.Text != text) healthLabel.Text = text;
                healthCard.SetValue(text, getHealthColor());

                string latest = getLatestVersion();
                updateButton.Enabled = latest != null;
                updateLabel.ForeColor = getUpdateColor();
                string updateText = getUpdateText();
                string shown = string.IsNullOrEmpty(updateText)
                    ? (latest != null
                        ? Lang.T("새 버전 " + AppInfo.Display(latest) + "이(가) 있습니다",
                            "发现新版本 " + AppInfo.Display(latest),
                            "New version " + AppInfo.Display(latest) + " is available")
                        : Lang.T("최신 버전입니다", "已是最新版本", "This is the latest version"))
                    : updateText;
                if (updateLabel.Text != shown) updateLabel.Text = shown;
                updateCard.SetValue(latest != null ? AppInfo.Display(latest) : Lang.T("최신", "最新", "Latest"), getUpdateColor());
            };
            poll.Tick += (s, e) => refresh();
            refresh();
            poll.Start();
            Disposed += (s, e) => poll.Dispose();
            y = healthLabel.Bottom + Theme.Px(14);

            var divider1b = Divider(width, y);
            y += Theme.Px(14);

            // 아래 RTSS 제거·설정 삭제는 되돌릴 수 없는 작업이라, 일반 설정과 구분되게
            // 경고 테두리로 묶고 안내 문구를 둡니다(그냥 구분선만 있던 것보다 눈에 띄게).
            int dangerTop = y - Theme.Px(6);
            var dangerLabel = new Label
            {
                Text = Lang.T("⚠ 아래 두 가지는 되돌릴 수 없는 작업입니다", "⚠ 以下两项操作无法撤销",
                    "⚠ The two actions below can't be undone"),
                Font = Theme.Ui(9f, true), ForeColor = Theme.Warning, AutoSize = true,
                Left = Theme.Px(16), Top = y,
            };
            y = dangerLabel.Bottom + Theme.Px(10);

            var rtssTitle = new Label
            {
                Text = "RTSS (RivaTuner Statistics Server)", Font = Theme.Ui(10f, true),
                AutoSize = true, Left = Theme.Px(16), Top = y
            };
            y = rtssTitle.Bottom + Theme.Px(6);
            var rtssInfo = Wrapped(Lang.T(
                "이 앱이 켠 자막용 RTSS만 해당합니다. 다른 프로그램(성능 표시 등)에서도 쓰고 있다면\n" +
                "제거하지 마세요. 여기서는 파일을 직접 지우지 않고, RTSS의 공식 제거 프로그램을 엽니다.",
                "仅指本应用用来显示字幕的 RTSS。如果其他程序（如性能显示）也在使用，请不要卸载。\n" +
                "这里不会直接删除文件，而是打开 RTSS 官方的卸载程序。",
                "This refers only to the RTSS this app turned on for captions. If another program (performance\n" +
                "overlays, etc.) also uses it, don't remove it. This opens RTSS's own official uninstaller rather than deleting files directly."), inner, Theme.Px(16), y);
            y = rtssInfo.Bottom + Theme.Px(10);

            rtssStatus.SetBounds(Theme.Px(16), y, inner, Theme.Px(22));
            y = rtssStatus.Bottom + Theme.Px(6);
            rtssButton.Text = Lang.T("제거 프로그램 열기", "打开卸载程序", "Open uninstaller");
            rtssButton.AutoWidth(Theme.Px(34));
            rtssButton.Top = y;
            rtssButton.Left = Theme.Px(16);
            y = rtssButton.Bottom + Theme.Px(16);

            Action refreshRtss = () =>
            {
                bool installed = rtssInstalled();
                rtssStatus.ForeColor = Theme.Muted;
                rtssStatus.Text = installed
                    ? Lang.T("설치되어 있습니다", "已安装", "Installed")
                    : Lang.T("설치되어 있지 않습니다", "未安装", "Not installed");
                rtssButton.Enabled = installed;
            };
            refreshRtss();
            rtssButton.Click += (s, e) =>
            {
                bool agreed = ThemedDialog.Confirm(this, Lang.T("RTSS 제거", "卸载 RTSS", "Remove RTSS"), Lang.T(
                    "다른 프로그램에서도 RTSS를 쓰고 있다면 제거하지 마세요.\n" +
                    "RTSS의 공식 제거 프로그램을 엽니다. 제거 과정은 그 창에서 직접 진행하세요.",
                    "如果其他程序也在使用 RTSS，请不要卸载。\n" +
                    "即将打开 RTSS 官方卸载程序，请在该窗口中继续操作。",
                    "Don't remove it if another program also uses RTSS.\n" +
                    "This opens RTSS's own official uninstaller — continue the removal there."),
                    Lang.T("열기", "打开", "Open"), Lang.T("취소", "取消", "Cancel"));
                if (!agreed) return;
                string problem = uninstallRtss();
                rtssStatus.ForeColor = problem == null ? Theme.Muted : Theme.Warning;
                rtssStatus.Text = problem ?? Lang.T("제거 프로그램을 열었습니다", "已打开卸载程序", "Opened the uninstaller");
            };

            var divider2 = Divider(width, y);
            y += Theme.Px(14);

            var settingsTitle = new Label
            {
                Text = Lang.T("이 앱의 설정 파일", "本应用的设置文件", "This app's settings file"), Font = Theme.Ui(10f, true),
                AutoSize = true, Left = Theme.Px(16), Top = y
            };
            y = settingsTitle.Bottom + Theme.Px(6);
            var settingsInfo = Wrapped(Lang.T(
                "비밀번호, 서버 주소, 사용자 이름·색, 항상 전달·입장 허용 목록이 모두 사라집니다.\n" +
                "번역 기록은 창을 닫으면 어차피 사라지는 것이라 따로 없습니다. 되돌릴 수 없습니다.",
                "密码、服务器地址、用户昵称与颜色、以及“始终发送”“允许进入”名单都会被清除。\n" +
                "翻译记录本来就会在关闭窗口后消失，与此无关。操作无法撤销。",
                "Password, server address, user names/colors, and the 'always send'/'allow joining' lists all disappear.\n" +
                "The translation log isn't kept separately anyway (it's gone once the window closes). This can't be undone."), inner, Theme.Px(16), y);
            y = settingsInfo.Bottom + Theme.Px(10);

            var settingsButton = new RoundButton { Text = Lang.T("설정 파일 지우기", "删除设置文件", "Delete settings file") };
            settingsButton.AutoWidth(Theme.Px(34));
            settingsButton.Top = y;
            settingsButton.Left = Theme.Px(16);
            settingsStatus.SetBounds(settingsButton.Right + Theme.Px(12), y + Theme.Px(6),
                inner - (settingsButton.Right + Theme.Px(12) - Theme.Px(16)), Theme.Px(22));
            settingsButton.Click += (s, e) =>
            {
                bool agreed = ThemedDialog.Confirm(this, Lang.T("설정 지우기", "删除设置", "Delete settings"), Lang.T(
                    "비밀번호, 서버 주소, 사용자 이름·색, 항상 전달·입장 허용 목록이 모두 사라집니다.\n" +
                    "앱을 다시 열어야 적용되며, 되돌릴 수 없습니다. 지울까요?",
                    "密码、服务器地址、用户昵称与颜色、以及“始终发送”“允许进入”名单都会被清除。\n" +
                    "需要重新打开应用才会生效，且无法撤销。要删除吗？",
                    "Password, server address, user names/colors, and the 'always send'/'allow joining' lists all disappear.\n" +
                    "You'll need to reopen the app for it to take effect, and it can't be undone. Delete it?"),
                    Lang.T("지우기", "删除", "Delete"), Lang.T("취소", "取消", "Cancel"));
                if (!agreed) return;
                removeSettings();
                settingsStatus.ForeColor = Theme.Muted;
                settingsStatus.Text = Lang.T("지웠습니다. 다시 켜세요", "已删除，请重新打开", "Deleted. Please reopen the app");
            };
            int dangerBottom = Math.Max(settingsButton.Bottom, settingsStatus.Bottom) + Theme.Px(10);
            y = Math.Max(settingsButton.Bottom, dangerBottom) + Theme.Px(12);

            Size = new Size(width, y);
            Paint += (s, e) =>
            {
                var dangerBox = new Rectangle(Theme.Px(10), dangerTop, width - Theme.Px(20), dangerBottom - dangerTop);
                using (var pen = new Pen(Theme.Warning))
                using (GraphicsPath path = Theme.Rounded(dangerBox, Theme.Px(10)))
                    e.Graphics.DrawPath(pen, path);
            };
            Controls.Add(updateCard);
            Controls.Add(healthCard);
            Controls.Add(updateTitle);
            Controls.Add(versionLabel);
            Controls.Add(updateButton);
            Controls.Add(updateLabel);
            Controls.Add(divider0);
            Controls.Add(autoStart);
            Controls.Add(autoStartInfo);
            Controls.Add(divider1);
            Controls.Add(divider1c);
            Controls.Add(healthTitle);
            Controls.Add(healthInfo);
            Controls.Add(healthButton);
            Controls.Add(healthLabel);
            Controls.Add(divider1b);
            Controls.Add(dangerLabel);
            Controls.Add(rtssTitle);
            Controls.Add(rtssInfo);
            Controls.Add(rtssStatus);
            Controls.Add(rtssButton);
            Controls.Add(divider2);
            Controls.Add(settingsTitle);
            Controls.Add(settingsInfo);
            Controls.Add(settingsButton);
            Controls.Add(settingsStatus);
        }

        private void Add(Control control, int left, ref int y, int width, int gap)
        {
            control.Width = width;
            Controls.Add(control);
            Theme.FitLabelHeight(control);
            control.SetBounds(left, y, width, control.Height);
            y += control.Height + Theme.Px(gap);
        }

        // 긴 안내 글을 정해진 너비에서 줄바꿈합니다. ThemedDialog와 같은 방식으로 필요한 높이를
        // 직접 재서 정하며, AutoSize는 쓰지 않습니다 (부모에 붙기 전 높이가 틀리는 일을 피합니다).
        private Label Wrapped(string text, int width, int left, int top)
        {
            var label = new Label { Font = Font, ForeColor = Theme.Muted, UseMnemonic = false };
            Size needed = TextRenderer.MeasureText(text, label.Font, new Size(width, 4000),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
            label.SetBounds(left, top, width, needed.Height + Theme.Px(4));
            label.Text = text;
            return label;
        }

        private static Label Divider(int formWidth, int top)
        {
            return new Label { Height = 1, BackColor = Theme.Border, Left = 0, Top = top, Width = formWidth };
        }

        // 왼쪽에 설명 글, 오른쪽에 조작 컨트롤(버튼/스테퍼 등)을 한 줄에 둡니다.
        private Panel LabeledRow(string text, Control control, int width)
        {
            var row = new Panel { Width = width, Height = Math.Max(control.Height, Theme.Px(30)) };
            var label = new Label
            {
                Text = text, ForeColor = Theme.Muted, UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft,
            };
            label.SetBounds(0, 0, width - control.Width - Theme.Px(12), row.Height);
            control.Left = width - control.Width;
            control.Top = (row.Height - control.Height) / 2;
            row.Controls.Add(label);
            row.Controls.Add(control);
            return row;
        }

        /// <summary>강조색 선택 팝업을 엽니다. 드래그하는 동안 계속 미리 보여 주고(AccentPreview),
        /// 닫을 때 한 번만 확정합니다(AccentCommitted) — 취소하면 원래 색으로 되돌립니다.</summary>
        private void OpenAccentPicker()
        {
            var popup = new ColorPopup(Lang.T("강조색", "强调色", "Accent color"), Theme.Accent, settingsRef.RecentColors);
            popup.Picked += color =>
            {
                accentButton.Dot = color;
                if (AccentPreview != null) AccentPreview(color.ToArgb());
            };
            popup.FormClosed += (s, e) =>
            {
                Color final = popup.Cancelled ? popup.Original : popup.Current;
                accentButton.Dot = final;
                if (AccentPreview != null) AccentPreview(final.ToArgb());
                if (!popup.Cancelled && popup.Current != popup.Original)
                    ColorPopup.Remember(settingsRef.RecentColors, popup.Current.ToArgb());
                if (AccentCommitted != null) AccentCommitted(final.ToArgb());
            };
            Control row = accentButton.Parent;
            var anchor = new Rectangle(row.PointToScreen(Point.Empty).X, accentButton.PointToScreen(Point.Empty).Y,
                row.Width, accentButton.Height);
            popup.Location = ColorPopup.Place(anchor, popup.Size, Screen.FromControl(this).WorkingArea, Theme.Px(22));
            popup.Show(this);
        }
    }

    /// <summary>
    /// 참고한 다른 앱의 "빠른 설정" 요약 카드처럼, 작은 상자 안에 이름표·색 점·값을 보여줍니다.
    /// </summary>
    public class StatCard : Panel
    {
        private readonly Label title;
        private readonly Label value = new Label { AutoEllipsis = true, UseMnemonic = false };
        private Color dotColor = Theme.Muted;

        public StatCard(string titleText, int width)
        {
            Width = width;
            Height = Theme.Px(56);
            BackColor = Theme.Back;
            DoubleBuffered = true;
            title = new Label
            {
                Text = titleText, ForeColor = Theme.Muted, Font = Theme.Ui(8.5f),
                AutoSize = true, Left = Theme.Px(12), Top = Theme.Px(8),
            };
            value.Font = Theme.Ui(11f, true);
            value.ForeColor = Theme.Text;
            value.SetBounds(Theme.Px(24), Theme.Px(27), width - Theme.Px(36), Theme.Px(22));
            Controls.Add(title);
            Controls.Add(value);
        }

        public void SetValue(string text, Color dot)
        {
            if (value.Text != text) value.Text = text;
            if (dotColor != dot) { dotColor = dot; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var area = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var pen = new Pen(Theme.Border))
            using (GraphicsPath path = Theme.Rounded(area, Theme.Px(10)))
                e.Graphics.DrawPath(pen, path);
            int dot = Theme.Px(8);
            using (var brush = new SolidBrush(dotColor))
                e.Graphics.FillEllipse(brush, Theme.Px(12), Theme.Px(31), dot, dot);
        }
    }
}
