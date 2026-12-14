using System;
using System.Drawing;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>VR 자막 설정 화면(오버레이 카드 안에 들어가는 내용). 바꾸는 즉시 VR에 반영됩니다.</summary>
    public class VrForm : Panel
    {
        private readonly Settings settings;
        private readonly Func<string> status;
        private readonly Action changed;

        /// <summary>닫기 버튼을 눌렀을 때. 오버레이의 닫기와 연결합니다.</summary>
        public event Action CloseRequested;

        private readonly ToggleSwitch on = new ToggleSwitch();
        private readonly RoundButton wrist = new RoundButton();
        private readonly RoundButton head = new RoundButton();
        private readonly RoundButton left = new RoundButton();
        private readonly RoundButton right = new RoundButton();
        private readonly Label handLabel = new Label();
        private readonly Row size, x, y, z, pitch, yaw, roll, seconds;
        private readonly Label state = new Label();
        private readonly Timer refresh = new Timer();
        private bool loading;

        public string StatusText { get { return state.Text; } }

        private class Row
        {
            public Label Title = new Label();
            public Label Value = new Label();
            public Slider Bar = new Slider();
        }

        public VrForm(Settings settings, Func<string> status, Action changed)
        {
            this.settings = settings;
            this.status = status;
            this.changed = changed;

            Font = Theme.Ui(9.5f);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;

            int margin = Theme.Px(20);
            int width = Theme.Px(460);
            int top = Theme.Px(14);

            on.Text = Lang.T("VR 자막 켜기 (SteamVR 필요)", "开启 VR 字幕（需要 SteamVR）", "Turn on VR captions (needs SteamVR)");
            on.SetBounds(margin, top, width, Theme.Px(30));
            on.CheckedChanged += (s, e) => { if (!loading) { settings.VrOn = on.Checked; Changed(); } };
            Controls.Add(on);
            top += Theme.Px(44);

            // ---- 붙이는 방식 ----
            var placeCard = new Section(Lang.T("붙이는 방식", "固定方式", "Attachment"), width);
            int inner = placeCard.Inner;

            wrist.Text = Lang.T("손목에 붙이기", "固定在手腕", "Attach to wrist");
            head.Text = Lang.T("화면에 고정", "固定在视野中", "Fixed on screen");
            var modeRow = new Panel { Height = Theme.Px(34) };
            int half = (inner - Theme.Px(8)) / 2;
            wrist.SetBounds(0, 0, half, Theme.Px(34));
            head.SetBounds(half + Theme.Px(8), 0, inner - half - Theme.Px(8), Theme.Px(34));
            modeRow.Controls.Add(wrist);
            modeRow.Controls.Add(head);
            wrist.Click += (s, e) => { settings.VrWristMode = true; Changed(); Load_(); };
            head.Click += (s, e) => { settings.VrWristMode = false; Changed(); Load_(); };
            placeCard.Put(modeRow, 10);

            // 참고한 다른 앱처럼, 이름표는 왼쪽에 두고 고르는 버튼은 같은 줄 오른쪽에 둡니다.
            int handRowH = Theme.Px(34);
            int handGroupW = Theme.Px(176);
            var handRow = new Panel { Height = handRowH };
            handLabel.Text = Lang.T("붙일 손", "固定的手", "Which hand");
            handLabel.ForeColor = Theme.Muted;
            handLabel.TextAlign = ContentAlignment.MiddleLeft;
            handLabel.SetBounds(0, 0, inner - handGroupW - Theme.Px(10), handRowH);
            int handHalf = (handGroupW - Theme.Px(8)) / 2;
            left.Text = Lang.T("왼손", "左手", "Left");
            right.Text = Lang.T("오른손", "右手", "Right");
            left.SetBounds(inner - handGroupW, 0, handHalf, handRowH);
            right.SetBounds(inner - handGroupW + handHalf + Theme.Px(8), 0, handGroupW - handHalf - Theme.Px(8), handRowH);
            handRow.Controls.Add(handLabel);
            handRow.Controls.Add(left);
            handRow.Controls.Add(right);
            left.Click += (s, e) => { settings.VrLeftHand = true; Changed(); Load_(); };
            right.Click += (s, e) => { settings.VrLeftHand = false; Changed(); Load_(); };
            placeCard.Put(handRow, 0);

            placeCard.Location = new Point(margin, top);
            Controls.Add(placeCard);
            top += placeCard.Height + Theme.Px(10);

            // ---- 위치 · 각도 ----
            var layoutCard = new Section(Lang.T("위치 · 각도", "位置 · 角度", "Position · Angle"), width);
            inner = layoutCard.Inner;

            size = AddRow(layoutCard, Lang.T("크기", "大小", "Size"), inner, (p, v) => p.Size = v);
            x = AddRow(layoutCard, Lang.T("좌우", "左右", "Left-right"), inner, (p, v) => p.X = v);
            y = AddRow(layoutCard, Lang.T("위아래", "上下", "Up-down"), inner, (p, v) => p.Y = v);
            z = AddRow(layoutCard, Lang.T("앞뒤 (+는 몸 쪽)", "前后（+ 靠近身体）", "Front-back (+ = closer)"), inner, (p, v) => p.Z = v);
            pitch = AddRow(layoutCard, Lang.T("기울기", "俯仰", "Pitch"), inner, (p, v) => p.Pitch = v);
            yaw = AddRow(layoutCard, Lang.T("좌우 돌리기", "左右旋转", "Yaw"), inner, (p, v) => p.Yaw = v);
            roll = AddRow(layoutCard, Lang.T("비틀기", "翻转", "Roll"), inner, (p, v) => p.Roll = v);
            seconds = AddRow(layoutCard, Lang.T("화면 고정: 보이는 시간(초)", "固定视野：显示时间（秒）", "Screen-fixed: visible secs"), inner, null);

            // 닫기는 설정 카드 공통 수단(×/ESC/바깥 클릭)으로 통일하고, 여기 따로 두지 않습니다.
            var reset = new RoundButton { Text = Lang.T("위치 초기화", "重置位置", "Reset position") };
            layoutCard.Put(reset, 2);
            reset.Click += (s, e) =>
            {
                if (settings.VrWristMode) settings.VrWrist = VrPlace.Wrist();
                else settings.VrHead = VrPlace.Head();
                Changed();
                Load_();
            };

            layoutCard.Location = new Point(margin, top);
            Controls.Add(layoutCard);
            top += layoutCard.Height + Theme.Px(10);

            state.SetBounds(margin, top, width, Theme.Px(40));
            state.UseMnemonic = false;
            Controls.Add(state);
            top += Theme.Px(44);

            Size = new Size(width + margin * 2, top + Theme.Px(6));

            refresh.Interval = 200;
            refresh.Tick += (s, e) => Display();
            Disposed += (s, e) => refresh.Dispose();
            Load_();
            refresh.Start();
        }

        private Row AddRow(Section card, string title, int inner, Action<VrPlace, int> set)
        {
            var row = new Row();
            var container = new Panel { Height = Theme.Px(26) };
            row.Title.Text = title;
            row.Title.ForeColor = Theme.Muted;
            row.Title.SetBounds(0, Theme.Px(2), Theme.Px(176), Theme.Px(22));
            row.Bar.SetBounds(Theme.Px(180), 0, inner - Theme.Px(232), Theme.Px(24));
            row.Bar.AccessibleName = title;
            row.Value.TextAlign = ContentAlignment.MiddleRight;
            row.Value.SetBounds(inner - Theme.Px(48), Theme.Px(1), Theme.Px(48), Theme.Px(22));
            row.Bar.ValueChanged += (s, e) =>
            {
                row.Value.Text = row.Bar.Value.ToString();
                if (loading) return;
                if (set == null) settings.VrSeconds = row.Bar.Value;
                else set(settings.VrWristMode ? settings.VrWrist : settings.VrHead, row.Bar.Value);
                Changed();
            };
            container.Controls.Add(row.Title);
            container.Controls.Add(row.Bar);
            container.Controls.Add(row.Value);
            card.Put(container, 4);
            return row;
        }

        private static void Range(Row row, int minimum, int maximum, int value)
        {
            // 범위를 바꾸는 동안 이전 값에 잘리지 않게 넓힌 뒤 정합니다.
            row.Bar.Minimum = Math.Min(minimum, -1000);
            row.Bar.Maximum = 1000;
            row.Bar.Value = value;
            row.Bar.Minimum = minimum;
            row.Bar.Maximum = maximum;
            row.Bar.Value = value;
            row.Value.Text = row.Bar.Value.ToString();
            row.Bar.Invalidate();
        }

        // 지금 방식에 맞는 값으로 화면을 채웁니다.
        private void Load_()
        {
            loading = true;
            bool wristMode = settings.VrWristMode;
            VrPlace place = wristMode ? settings.VrWrist : settings.VrHead;
            on.Checked = settings.VrOn;
            wrist.Primary = wristMode;
            head.Primary = !wristMode;
            left.Primary = settings.VrLeftHand;
            right.Primary = !settings.VrLeftHand;
            left.Enabled = right.Enabled = wristMode;
            Range(size, 40, 250, place.Size);
            Range(x, wristMode ? -30 : -100, wristMode ? 30 : 100, place.X);
            Range(y, wristMode ? -30 : -100, wristMode ? 30 : 100, place.Y);
            Range(z, wristMode ? -30 : -250, wristMode ? 40 : -40, place.Z);
            Range(pitch, -180, 180, place.Pitch);
            Range(yaw, -180, 180, place.Yaw);
            Range(roll, -180, 180, place.Roll);
            Range(seconds, 3, 60, settings.VrSeconds);
            seconds.Bar.Enabled = !wristMode;
            loading = false;
            Display();
        }

        private void Changed()
        {
            changed();
        }

        private void Display()
        {
            string text = status();
            if (state.Text != text) state.Text = text;
            state.ForeColor = settings.VrOn ? Theme.Good : Theme.Muted;
        }
    }
}
