using System;
using System.Drawing;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>게임·영상 등 "소스" 번역의 설정 화면. 바꾸는 즉시 반영합니다(1단계: 나만 보기).</summary>
    public class SourceForm : Panel
    {
        private readonly Settings settings;
        private readonly SourceSender source;
        private readonly Action changed;

        /// <summary>닫기 버튼을 눌렀을 때. 오버레이의 닫기와 연결합니다.</summary>
        public event Action CloseRequested;

        private readonly InputBox name = new InputBox();
        private readonly SegmentedControl langPicker = new SegmentedControl();
        private readonly ToggleSwitch mergeIntoLog = new ToggleSwitch();
        private readonly ToggleSwitch showOverlay = new ToggleSwitch();
        private readonly Label status = new Label();
        private readonly RoundButton start = new RoundButton();
        private readonly Timer refresh = new Timer();

        public string StatusText { get { return status.Text; } }
        public bool ShowOverlayChecked { get { return showOverlay.Checked; } }

        public SourceForm(Settings settings, SourceSender source, Action changed, Action toggle, bool overlayShown)
        {
            this.settings = settings;
            this.source = source;
            this.changed = changed;

            Font = Theme.Ui(9.5f);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;

            int left = Theme.Px(20);
            int width = Theme.Px(440);
            int y = Theme.Px(14);

            var intro = Caption(Lang.T("1단계: 내 PC 전체 출력 소리를 잡습니다(마이크는 빼고). 프로그램을 하나만 "
                + "골라 잡지는 못해서, 스피커로 나오는 다른 소리도 섞일 수 있습니다.",
                "第一阶段：捕获本机全部输出声音（不含麦克风）。暂不能只选一个程序，"
                + "其他从喇叭出来的声音也可能混进来。",
                "Stage 1: Captures this PC's whole output sound (not the mic). It can't pick just one "
                + "program, so other sounds from the speakers may mix in."));
            Add(intro, left, ref y, width, 10);

            // ---- 이름표 · 언어 ----
            var identityCard = new Section(Lang.T("이름표 · 언어", "名称标签 · 语言", "Label · Language"), width);
            int inner = identityCard.Inner;

            identityCard.Put(Small(Lang.T("이름표(번역 기록에 [이름표]로 표시됩니다)", "名称标签（在记录里显示为 [标签]）",
                "Label (shown as [label] in the translation log)")), 2);
            name.Box.MaxLength = 20;
            // 기본 이름표도 화면 언어를 따르게 합니다(전에는 언제나 "게임"이라 영어·중국어 화면에서도
            // 한국어 기본값이 보였습니다).
            name.Box.Text = settings.SourceName ?? Lang.T("게임", "游戏", "Game");
            name.Box.AccessibleName = Lang.T("이름표", "名称标签", "Label");
            name.Box.TextChanged += (s, e) => { settings.SourceName = name.Box.Text.Trim(); source.Name = settings.SourceName; };
            identityCard.Put(name, 10);

            // 참고한 다른 앱처럼, 이름표는 왼쪽에 두고 고르는 알약 묶음은 같은 줄 오른쪽에 둡니다.
            int langRowH = Theme.Px(34);
            int langGroupW = Theme.Px(252);
            var langRow = new Panel { Height = langRowH };
            var langLabel = Small(Lang.T("이 소리의 언어", "这个声音的语言", "Language of this sound"));
            langLabel.Height = langRowH;
            langLabel.TextAlign = ContentAlignment.MiddleLeft;
            langLabel.SetBounds(0, 0, inner - langGroupW - Theme.Px(10), langRowH);
            langPicker.Build(langGroupW, langRowH,
                Tuple.Create("ko", "한국어", (Font)new Font(CaptionStore.FontName(false), 9.5f * Theme.Zoom, FontStyle.Bold)),
                Tuple.Create("zh", "中文", (Font)new Font(CaptionStore.FontName(true), 9.5f * Theme.Zoom, FontStyle.Bold)),
                Tuple.Create("en", "English", (Font)new Font(CaptionStore.FontName("en"), 9.5f * Theme.Zoom, FontStyle.Bold)));
            langPicker.SetBounds(inner - langGroupW, 0, langGroupW, langRowH);
            langPicker.SelectionChanged += SetLanguage;
            langRow.Controls.Add(langLabel);
            langRow.Controls.Add(langPicker);
            identityCard.Put(langRow, 0);

            identityCard.Location = new Point(left, y);
            Controls.Add(identityCard);
            y += identityCard.Height + Theme.Px(10);

            // ---- 표시 방식 ----
            var displayCard = new Section(Lang.T("표시 방식", "显示方式", "How to show it"), width);

            showOverlay.Text = Lang.T("별도 창(오버레이)으로 보기", "用独立窗口（悬浮窗）显示", "Show in a separate window (overlay)");
            showOverlay.Checked = overlayShown;
            showOverlay.CheckedChanged += (s, e) => changed();
            displayCard.Put(showOverlay, 10);

            mergeIntoLog.Text = Lang.T("번역 기록에도 같이 쌓기", "也累加到翻译记录", "Also add to the translation log");
            mergeIntoLog.Checked = settings.SourceMergeIntoLog;
            mergeIntoLog.CheckedChanged += (s, e) => { settings.SourceMergeIntoLog = mergeIntoLog.Checked; };
            displayCard.Put(mergeIntoLog, 0);

            displayCard.Location = new Point(left, y);
            Controls.Add(displayCard);
            y += displayCard.Height + Theme.Px(14);

            status.Height = Theme.Px(44);
            status.UseMnemonic = false;
            status.AutoEllipsis = true;
            Add(status, left, ref y, width, 6);

            // 닫기는 설정 카드 공통 수단(×/ESC/바깥 클릭)으로 통일하고, 여기 따로 두지 않습니다.
            start.SetBounds(left, y, width, Theme.Px(38));
            start.Click += (s, e) =>
            {
                toggle();
                Display();
            };
            Controls.Add(start);
            Size = new Size(width + left * 2, y + Theme.Px(52));

            refresh.Interval = 200;
            refresh.Tick += (s, e) => Display();
            Disposed += (s, e) => refresh.Dispose();
            Display();
            refresh.Start();
        }

        private static Label Small(string text)
        {
            return new Label { Text = text, Height = Theme.Px(20), ForeColor = Theme.Muted, UseMnemonic = false };
        }

        private static Label Caption(string text)
        {
            Size needed = TextRenderer.MeasureText(text, Theme.Ui(9.5f), new Size(Theme.Px(440), 4000),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
            return new Label { Text = text, Height = needed.Height + Theme.Px(4), ForeColor = Theme.Muted, UseMnemonic = false };
        }

        private void Add(Control control, int left, ref int y, int width, int gap)
        {
            control.SetBounds(left, y, width, control.Height);
            Controls.Add(control);
            y += control.Height + Theme.Px(gap);
        }

        private void SetLanguage(string language)
        {
            settings.SourceLanguage = language;
            source.Language = language;
            Display();
        }

        public void Display()
        {
            string language = string.IsNullOrEmpty(settings.SourceLanguage) ? "ko" : settings.SourceLanguage;
            langPicker.Select(language);
            string text = source.Status;
            if (status.Text != text) status.Text = text;
            status.ForeColor = source.Sendable ? Theme.Good : source.Running ? Theme.Warning : Theme.Muted;
            string button = source.Running ? Lang.T("끄기", "关闭", "Turn off") : Lang.T("켜기", "开启", "Turn on");
            if (start.Text != button) { start.Text = button; start.Primary = !source.Running; }
        }
    }
}
