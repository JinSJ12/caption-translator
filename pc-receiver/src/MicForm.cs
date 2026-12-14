using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>마이크 보내기의 설정 창. 바꾸는 즉시 반영합니다.
    /// 여기 있는 항목은 전부 "이 PC 마이크를 서버로 직접 보낼 때"의 설정입니다. 기본값으로는
    /// VRChat에서 말할 때만 쓰이지만, broadcastAll(아래 "모두에게 보내기")을 켜면 VRChat이 꺼져
    /// 있어도(다른 게임 중에도) 똑같이 쓰입니다 — 그래서 "VRC 전용"이라고 단정 짓는 안내문은 두지
    /// 않습니다. 디스코드로 말할 때의 이름 등록("불리는 이름")은 모드와 무관한 공통 기능이라
    /// 환경설정(GeneralForm) 쪽으로 옮겼습니다.</summary>
    public class MicForm : Panel
    {
        private readonly Settings settings;
        private readonly VoiceSender voice;
        private readonly Action changed;
        private readonly Func<List<string>> devices;

        /// <summary>닫기 버튼을 눌렀을 때. 오버레이의 닫기와 연결합니다.</summary>
        public event Action CloseRequested;

        private readonly InputBox nickname = new InputBox();
        private readonly SegmentedControl langPicker = new SegmentedControl();
        private readonly RoundButton device = new RoundButton();
        private readonly LevelSlider sensitivity = new LevelSlider();
        private readonly ToggleSwitch muteLink = new ToggleSwitch();
        private readonly ToggleSwitch hideOwn = new ToggleSwitch();
        private readonly ToggleSwitch vrcChatbox = new ToggleSwitch();
        private readonly ToggleSwitch broadcastAll = new ToggleSwitch();
        private readonly Label status = new Label();
        private readonly RoundButton start = new RoundButton();
        private readonly Timer refresh = new Timer();

        public string StatusText { get { return status.Text; } }

        public MicForm(Settings settings, VoiceSender voice, Action changed, Action toggle,
            Func<List<string>> devices)
        {
            this.settings = settings;
            this.voice = voice;
            this.changed = changed;
            this.devices = devices;

            Font = Theme.Ui(9.5f);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;

            int left = Theme.Px(20);
            int width = Theme.Px(440);
            int y = Theme.Px(14);

            // 디스코드 통화에서 말하는 건 봇이 디스코드 쪽에서 직접 받는 것이라, 이 설정과는
            // 완전히 별개입니다. 다만 이 PC 마이크 자체는 VRChat 전용이 아니라(아래 "모두에게
            // 보내기"를 켜면 다른 게임 중에도 쓰이므로), "VRChat에서만 적용"이라고 단정하지 않고
            // 그 전제를 분명히 적습니다.
            var scopeNote = Caption(Lang.T(
                "여기는 이 PC 마이크를 서버로 직접 보낼 때의 설정입니다. 기본으로는 VRChat에서 말할 때만 쓰이지만, 아래 '모두에게 보내기'를 켜면 다른 게임 중에도 쓰입니다. 디스코드 음성채널에서 말할 때는 적용되지 않으며, 그건 디스코드 자체의 마이크 설정을 따릅니다.",
                "这里是把本机麦克风直接发给服务器时的设置。默认只在 VRChat 中说话时使用，但打开下面的“发给所有人”后，在其他游戏中也会用到。在 Discord 语音频道说话不受此设置影响，那部分遵循 Discord 自身的麦克风设置。",
                "Settings for sending this PC's mic straight to the server. By default it's only used while speaking in VRChat, but turning on \"send to everyone\" below makes it work in other games too. Doesn't apply when speaking via Discord voice channels — that follows Discord's own mic settings."));
            scopeNote.ForeColor = Theme.Warning;
            Add(scopeNote, left, ref y, width, 10);

            // ---- 이름 · 언어 ----
            var identityCard = new Section(Lang.T("이름 · 언어", "名称 · 语言", "Name · Language"), width);
            int inner = identityCard.Inner;

            identityCard.Put(Caption(Lang.T("닉네임 (비우면 VRChat 이름)", "昵称（留空则用 VRChat 名称）",
                "Nickname (uses VRChat name if blank)")), 2);
            nickname.Box.MaxLength = 32;
            nickname.Box.Text = settings.MicName ?? "";
            nickname.Box.AccessibleName = Lang.T("닉네임", "昵称", "Nickname");
            nickname.Box.TextChanged += (s, e) => { settings.MicName = nickname.Box.Text.Trim(); };
            // 글자를 칠 때마다 녹음을 다시 열지 않도록, 칸을 벗어날 때 반영합니다.
            nickname.Box.Leave += (s, e) => changed();
            identityCard.Put(nickname, 10);

            // 참고한 다른 앱처럼, 이름표는 왼쪽에 두고 고르는 알약 묶음은 같은 줄 오른쪽에 둡니다.
            int langRowH = Theme.Px(34);
            int langGroupW = Theme.Px(252);
            var langRow = new Panel { Height = langRowH };
            var langLabel = Caption(Lang.T("내가 말하는 언어", "我说的语言", "Language I speak"));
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
            identityCard.Put(langRow, 4);

            identityCard.Location = new Point(left, y);
            Controls.Add(identityCard);
            y += identityCard.Height + Theme.Px(10);

            // ---- 마이크 장치 ----
            var deviceCard = new Section(Lang.T("마이크 장치", "麦克风设备", "Mic device"), width);
            inner = deviceCard.Inner;

            deviceCard.Put(Caption(Lang.T("마이크 (눌러서 바꾸기)", "麦克风（点击切换）", "Mic (click to switch)")), 2);
            device.Click += (s, e) => NextDevice();
            deviceCard.Put(device, 10);

            deviceCard.Put(Caption(Lang.T("감도: 초록 막대가 파란 점을 넘으면 말로 봅니다",
                "灵敏度：绿色条超过蓝点时视为说话",
                "Sensitivity: speech is detected when the green bar passes the blue dot")), 2);
            sensitivity.Value = settings.MicThreshold;
            sensitivity.ValueChanged += () => { settings.MicThreshold = sensitivity.Value; changed(); };
            deviceCard.Put(sensitivity, 2);

            deviceCard.Location = new Point(left, y);
            Controls.Add(deviceCard);
            y += deviceCard.Height + Theme.Px(10);

            // ---- 공통 설정 (VRChat 여부와 무관하게 항상 적용) ----
            var generalCard = new Section(Lang.T("공통 설정", "通用设置", "General"), width);

            hideOwn.Text = Lang.T("내가 한 말은 내 화면에서 숨기기", "在我的画面上隐藏自己的发言",
                "Hide my own speech on my screen");
            hideOwn.Checked = settings.HideOwn;
            hideOwn.CheckedChanged += (s, e) => { settings.HideOwn = hideOwn.Checked; changed(); };
            generalCard.Put(hideOwn, 0);

            // 자세한 설명은 아래 안내문에 있으니 토글 글은 짧게 둡니다(로컬 전송 카드와 같은 말로
            // 맞춰 둘이 같은 기능임을 알 수 있게 합니다).
            broadcastAll.Text = Lang.T("항상 모두에게 보내기", "一直发给所有人", "Always send to everyone");
            broadcastAll.Checked = settings.MicBroadcastAll;
            // VRC 모드 중에는 이 설정을 꺼 둔 것으로 보고 무시합니다(VRChat 방 밖으로 새어 나가지
            // 않도록, MainForm.EffectiveBroadcastAll 참고) — 여기서는 그 사실을 바로 보여주려고
            // 켜진 상태를 유지하되 비활성화만 해 둡니다(VRC 모드를 끄면 바로 다시 적용됩니다).
            broadcastAll.Enabled = !settings.VrcMode;
            broadcastAll.CheckedChanged += (s, e) => { settings.MicBroadcastAll = broadcastAll.Checked; changed(); };
            generalCard.Put(broadcastAll, 0);
            Label broadcastNote = Caption(settings.VrcMode
                ? Lang.T(
                    "디스코드 등에서 봇을 쓸 수 없을 때, 내 마이크를 봇 대신 서버로 바로 보내는 용도입니다. 서버 비밀번호를 아는 소수만 접속하는 걸 전제로 합니다. VRC 모드 중에는 방 밖으로 새어 나가지 않도록 자동으로 꺼집니다.",
                    "无法在 Discord 等平台使用机器人时，用来把我的麦克风直接发给服务器代替机器人。前提是只有知道服务器密码的少数人能连接。VRC 模式中会自动关闭，避免发到房间外。",
                    "For when the bot can't be used on Discord etc. — sends your mic straight to the server instead of through the bot. Assumes only the few people who know the server password can connect. Automatically turned off during VRC mode so it can't leak outside your room.")
                : Lang.T(
                    "디스코드 등에서 봇을 쓸 수 없을 때, 내 마이크를 봇 대신 서버로 바로 보내는 용도입니다. 서버 비밀번호를 아는 소수만 접속하는 걸 전제로 합니다.",
                    "无法在 Discord 等平台使用机器人时，用来把我的麦克风直接发给服务器代替机器人。前提是只有知道服务器密码的少数人能连接。",
                    "For when the bot can't be used on Discord etc. — sends your mic straight to the server instead of through the bot. Assumes only the few people who know the server password can connect."));
            broadcastNote.Font = Theme.Ui(8.5f);
            generalCard.Put(broadcastNote, 10);

            generalCard.Location = new Point(left, y);
            Controls.Add(generalCard);
            y += generalCard.Height + Theme.Px(10);

            // ---- VRChat 전용 설정 ----
            var vrcCard = new Section(Lang.T("VRChat 전용 설정", "VRChat 专用设置", "VRChat-only settings"), width);

            muteLink.Text = Lang.T("VRChat에서 뮤트하면 보내지 않기", "VRChat 静音时不发送",
                "Don't send while muted in VRChat");
            muteLink.Checked = settings.MuteLink;
            muteLink.CheckedChanged += (s, e) => { settings.MuteLink = muteLink.Checked; changed(); };
            vrcCard.Put(muteLink, 0);
            Label osc = Caption(Lang.T("VRChat 액션 메뉴 → Options → OSC → Enabled를 켜야 합니다",
                "需在 VRChat 动作菜单 → Options → OSC → Enabled 中开启",
                "Requires VRChat Action Menu → Options → OSC → Enabled"));
            osc.Font = Theme.Ui(8.5f);
            vrcCard.Put(osc, 10);

            vrcChatbox.Text = Lang.T("내가 한 말을 VRChat 챗박스로도 보내기", "把我说的话也发到 VRChat 聊天框",
                "Also send my speech to the VRChat chatbox");
            vrcChatbox.Checked = settings.SendVrcChatbox;
            vrcChatbox.CheckedChanged += (s, e) => { settings.SendVrcChatbox = vrcChatbox.Checked; changed(); };
            vrcCard.Put(vrcChatbox, 0);

            vrcCard.Location = new Point(left, y);
            Controls.Add(vrcCard);
            y += vrcCard.Height + Theme.Px(14);

            status.Height = Theme.Px(44);
            status.UseMnemonic = false;
            status.AutoEllipsis = true;
            Add(status, left, ref y, width, 6);

            // 닫기는 설정 카드 공통 수단(×/ESC/바깥 클릭)으로 통일하고, 여기 따로 두지 않습니다.
            start.SetBounds(left, y, width, Theme.Px(38));
            start.Click += (s, e) =>
            {
                changed();
                toggle();
                Display();
            };
            Controls.Add(start);
            Size = new Size(width + left * 2, y + Theme.Px(52));

            refresh.Interval = 100;
            refresh.Tick += (s, e) => Display();
            Disposed += (s, e) => { refresh.Dispose(); changed(); };
            Display();
            refresh.Start();
        }

        private static Label Caption(string text)
        {
            return new Label { Text = text, Height = Theme.Px(20), ForeColor = Theme.Muted, UseMnemonic = false };
        }

        private void Add(Control control, int left, ref int y, int width, int gap)
        {
            control.Width = width;
            Controls.Add(control);
            Theme.FitLabelHeight(control);
            control.SetBounds(left, y, width, control.Height);
            y += control.Height + Theme.Px(gap);
        }

        // 아직 고른 적 없을 때의 기본값은 화면 언어를 따라갑니다(화면을 영어로 바꿔 놓고 한국어
        // 기본값만 남아 있으면 어색하므로).
        public static string DefaultLanguage
        {
            get { return Lang.Mode == UiLang.Zh ? "zh" : Lang.Mode == UiLang.En ? "en" : "ko"; }
        }

        private void SetLanguage(string language)
        {
            settings.VoiceLanguage = language;
            changed();
            Display();
        }

        private void NextDevice()
        {
            var names = new List<string> { "" };
            names.AddRange(devices());
            int next = (names.IndexOf(settings.MicDevice ?? "") + 1) % names.Count;
            settings.MicDevice = names[next];
            changed();
            Display();
        }

        public void Display()
        {
            string language = string.IsNullOrEmpty(settings.VoiceLanguage) ? DefaultLanguage : settings.VoiceLanguage;
            langPicker.Select(language);
            string name = string.IsNullOrEmpty(settings.MicDevice)
                ? Lang.T("Windows 기본 마이크", "Windows 默认麦克风", "Windows default mic") : settings.MicDevice;
            if (device.Text != name) { device.Text = name; device.Invalidate(); }
            sensitivity.Level = voice.Level;
            string text = voice.Status;
            if (status.Text != text) status.Text = text;
            status.ForeColor = voice.Sendable ? Theme.Good : voice.Running ? Theme.Warning : Theme.Muted;
            string button = voice.Running ? Lang.T("보내기 중지", "停止发送", "Stop sending") : Lang.T("보내기 시작", "开始发送", "Start sending");
            if (start.Text != button) { start.Text = button; start.Primary = !voice.Running; }
        }
    }

    /// <summary>감도 선택 막대. 지금 소리 크기를 함께 보여줍니다.</summary>
    public class LevelSlider : Control
    {
        private const int Lowest = 5;
        private const int Highest = 95;
        private int value = 35;
        private int level;

        public event Action ValueChanged;

        public LevelSlider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Height = Theme.Px(24);
            Cursor = Cursors.Hand;
            AccessibleName = Lang.T("마이크 감도", "麦克风灵敏度", "Mic sensitivity");
        }

        public int Value
        {
            get { return value; }
            set
            {
                int next = Math.Max(Lowest, Math.Min(Highest, value));
                if (next == this.value) return;
                this.value = next;
                Invalidate();
                if (ValueChanged != null) ValueChanged();
            }
        }

        public int Level
        {
            get { return level; }
            set
            {
                if (level == value) return;
                level = Math.Max(0, Math.Min(100, value));
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Behind(this));
            int knob = Theme.Px(16);
            int height = Theme.Px(10);
            var track = new Rectangle(knob / 2, (Height - height) / 2, Width - knob, height);
            Theme.Fill(g, track, height / 2, Theme.Border);
            int filled = track.Width * level / 100;
            if (filled > height)
                Theme.Fill(g, new Rectangle(track.X, track.Y, filled, height), height / 2,
                    level >= value ? Theme.Good : Theme.Muted);
            int x = track.X + track.Width * value / 100;
            using (var brush = new SolidBrush(Theme.Accent))
                g.FillEllipse(brush, x - knob / 2, (Height - knob) / 2, knob, knob);
            using (var pen = new Pen(Color.White, Focused ? 2 : 1))
                g.DrawEllipse(pen, x - knob / 2, (Height - knob) / 2, knob - 1, knob - 1);
        }

        private void SetFrom(int x)
        {
            int knob = Theme.Px(16);
            Value = (int)Math.Round((x - knob / 2) * 100.0 / Math.Max(1, Width - knob));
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
}
