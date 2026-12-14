using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>
    /// 사용자별로 보여줄 이름과 색, 그리고 내 마이크 번역을 항상 보낼지를 정합니다.
    /// 이름과 색은 이 PC의 화면(기록, 오버레이, RTSS, VR)에만 적용합니다.
    /// </summary>
    public class SpeakerForm : Form
    {
        public const int MaxAlways = 20; // 서버가 받는 수

        private readonly Settings settings;
        private readonly Action changed;
        private readonly FlowLayoutPanel list = new FlowLayoutPanel();
        private ColorPopup picker;

        public ColorPopup Picker { get { return picker; } }

        public SpeakerForm(Settings settings, IEnumerable<string> known, string focus, Action changed)
        {
            this.settings = settings;
            this.changed = changed;

            Text = Lang.T("사용자 설정", "用户设置", "User settings");
            Font = Theme.Ui(9.5f);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(Theme.Px(580), Theme.Px(560));
            MinimumSize = new Size(Theme.Px(560), Theme.Px(320));
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ShowIcon = false;
            MinimizeBox = false;
            WindowStyle.DarkTitle(this);

            var top = new Panel { Dock = DockStyle.Top, Height = Theme.Px(112) };
            top.Controls.Add(new Label
            {
                Text = Lang.T(
                    "색과 보여줄 이름은 내 화면에만 적용됩니다.\n" +
                    "'항상 전달'을 켠 사람에게는 방이 달라도 내 마이크 번역이 갑니다.",
                    "颜色和显示名称只在我的画面生效。\n开启“始终发送”后，即使不在同一房间，对方也能收到我的麦克风译文。",
                    "Color and display name only apply on my screen.\nPeople with 'Always send' on get my mic translation even in a different room."),
                AutoSize = true, ForeColor = Theme.Muted, Left = Theme.Px(16), Top = Theme.Px(12)
            });
            var name = new InputBox();
            name.Box.MaxLength = 32;
            name.Box.AccessibleName = Lang.T("추가할 사용자의 닉네임", "要添加的用户昵称", "Nickname to add");
            var add = new RoundButton { Text = Lang.T("닉네임 추가", "添加昵称", "Add nickname") };
            // "Add nickname"이 "닉네임 추가"보다 길 수 있어 고정 폭 대신 글 길이대로 잡고 오른쪽에
            // 붙인 뒤, 입력칸은 남는 폭만큼만 차지하게 합니다(안 그러면 겹칠 수 있음).
            add.AutoWidth(Theme.Px(34));
            add.Top = Theme.Px(68);
            add.Left = Theme.Px(580) - add.Width - Theme.Px(14);
            name.SetBounds(Theme.Px(14), Theme.Px(68), add.Left - Theme.Px(14) - Theme.Px(8), Theme.Px(34));
            add.Click += (s, e) =>
            {
                string value = name.Box.Text.Trim();
                if (value.Length == 0) return;
                if (list.Controls.OfType<Panel>().All(row => row.Name != value))
                {
                    foreach (Control note in list.Controls.OfType<Label>().ToList()) note.Dispose();
                    Panel row = Row(value);
                    list.Controls.Add(row);
                    list.Controls.SetChildIndex(row, 0);
                }
                // 직접 추가한 이름은 다음에도 목록에 남깁니다.
                if (!settings.VrcUsers.Contains(value))
                {
                    settings.VrcUsers.Add(value);
                    changed();
                }
                name.Box.Text = "";
            };
            top.Controls.Add(name);
            top.Controls.Add(add);

            list.Dock = DockStyle.Fill;
            list.FlowDirection = FlowDirection.TopDown;
            list.WrapContents = false;
            list.AutoScroll = true;
            list.Padding = new Padding(Theme.Px(14), 0, 0, Theme.Px(10));
            list.HandleCreated += (s, e) => WindowStyle.DarkScrollBars(list);

            // 방금 고른 사람을 맨 앞에 둡니다.
            var names = new[] { focus }.Concat(known).Concat(settings.AlwaysSend).Concat(settings.InviteTo)
                .Concat(settings.SpeakerStyles.Select(style => style.Name))
                .Where(item => !string.IsNullOrEmpty(item)).Distinct().ToList();
            foreach (string item in names) list.Controls.Add(Row(item));
            if (names.Count == 0)
                list.Controls.Add(new Label
                {
                    Text = Lang.T("VRChat에서 같은 방에 앱 사용자가 있으면 여기에 나옵니다.",
                        "在 VRChat 同一房间有应用用户时会显示在这里。",
                        "App users in the same VRChat room will show up here."),
                    AutoSize = true, ForeColor = Theme.Muted
                });

            Controls.Add(list);
            Controls.Add(top);
        }

        // 이름이나 색을 하나도 정하지 않은 항목은 저장하지 않습니다.
        private SpeakerStyle Edit(string name)
        {
            SpeakerStyle style = settings.SpeakerStyles.FirstOrDefault(item => item.Name == name);
            if (style == null) settings.SpeakerStyles.Add(style = new SpeakerStyle { Name = name });
            return style;
        }

        private void Tidy()
        {
            settings.SpeakerStyles.RemoveAll(item => string.IsNullOrEmpty(item.Alias) && item.Color == 0);
            changed();
        }

        private Panel Row(string name)
        {
            var row = new Panel
            {
                Width = Theme.Px(532), Height = Theme.Px(138), BackColor = Theme.Surface,
                Margin = new Padding(0, 0, 0, Theme.Px(6)), Name = name
            };
            var color = new RoundButton { Text = Lang.T("색", "颜色", "Color"), Dot = CaptionStore.SpeakerColor(name) };
            color.SetBounds(Theme.Px(10), Theme.Px(8), Theme.Px(76), Theme.Px(34));
            var title = new Label { Text = name, UseMnemonic = false, AutoEllipsis = true };
            title.SetBounds(Theme.Px(98), Theme.Px(14), Theme.Px(150), Theme.Px(22));
            var alias = new InputBox();
            alias.SetBounds(Theme.Px(256), Theme.Px(8), Theme.Px(178), Theme.Px(34));
            alias.Box.MaxLength = 32;
            SpeakerStyle current = CaptionStore.StyleOf(name);
            alias.Box.Text = current == null ? "" : current.Alias ?? "";
            alias.Box.AccessibleName = Lang.T("보여줄 이름: ", "显示名称：", "Display name: ") + name;
            var reset = new RoundButton { Text = Lang.T("초기화", "重置", "Reset") };
            reset.SetBounds(Theme.Px(442), Theme.Px(8), Theme.Px(80), Theme.Px(34));
            var always = new ToggleSwitch
            {
                Text = Lang.T("항상 전달: 방이 달라도 내 말 보내기", "始终发送：不同房间也发送我的发言",
                    "Always send (even in a different room)"),
                Checked = settings.AlwaysSend.Contains(name)
            };
            always.Top = Theme.Px(46);
            always.Left = Theme.Px(98);
            always.Height = Theme.Px(30);
            always.AutoWidth(); // 中文·English 글이 더 길어도 안 잘리게.

            alias.Box.TextChanged += (s, e) =>
            {
                Edit(name).Alias = alias.Box.Text.Trim();
                Tidy();
            };
            color.Click += (s, e) => PickColor(name, color);
            reset.Click += (s, e) =>
            {
                if (picker != null) picker.Finish(false);
                alias.Box.Text = "";
                settings.SpeakerStyles.RemoveAll(item => item.Name == name);
                color.Dot = CaptionStore.SpeakerColor(name);
                color.Invalidate();
                changed();
            };
            always.CheckedChanged += (s, e) =>
            {
                settings.AlwaysSend.Remove(name);
                if (always.Checked)
                {
                    if (settings.AlwaysSend.Count >= MaxAlways)
                    {
                        always.Checked = false;
                        return;
                    }
                    settings.AlwaysSend.Add(name);
                }
                changed();
            };
            // "항상 전달"과 모양이 똑같으면 헷갈리기 쉽고, 이건 내 위치(방)를 공유하는 설정이라
            // 실수하면 영향이 커서, 구분선·경고 문구·다른 색으로 눈에 띄게 떼어 둡니다.
            var joinDivider = new Label { Height = 1, BackColor = Theme.Border };
            joinDivider.SetBounds(Theme.Px(98), Theme.Px(78), Theme.Px(420), 1);
            var joinWarn = new Label
            {
                Text = Lang.T("⚠ 아래는 내 VRChat 방 위치를 공유하는 설정입니다",
                    "⚠ 以下设置会分享我的 VRChat 房间位置",
                    "⚠ The setting below shares my VRChat room location"),
                Font = Theme.Ui(8.5f), ForeColor = Theme.Warning,
            };
            joinWarn.SetBounds(Theme.Px(98), Theme.Px(84), Theme.Px(420), Theme.Px(18));
            // 색을 따로 쓰면(경고색 토글) 평소 토글과 생김새가 부딪혀 고장난 것처럼 보인다는 지적이
            // 있었습니다. 색 대신 위의 경고 문구·구분선만으로 다르다는 걸 알립니다.
            var join = new ToggleSwitch
            {
                Text = Lang.T("입장 허용: 내 VRChat 방 링크 공유", "允许进入：分享我的 VRChat 房间链接",
                    "Allow joining (share my VRChat room link)"),
                Checked = settings.InviteTo.Contains(name),
            };
            join.Top = Theme.Px(104);
            join.Left = Theme.Px(98);
            join.Height = Theme.Px(30);
            join.AutoWidth();
            join.CheckedChanged += (s, e) =>
            {
                settings.InviteTo.Remove(name);
                if (join.Checked)
                {
                    if (settings.InviteTo.Count >= MaxAlways)
                    {
                        join.Checked = false;
                        return;
                    }
                    settings.InviteTo.Add(name);
                }
                changed();
            };
            row.Controls.AddRange(new Control[] { color, title, alias, reset, always, joinDivider, joinWarn, join });
            return row;
        }

        private void PickColor(string name, RoundButton button)
        {
            if (picker != null) picker.Finish(false);
            SpeakerStyle existing = CaptionStore.StyleOf(name);
            int before = existing == null ? 0 : existing.Color; // 0: 자동 색
            var popup = new ColorPopup(CaptionStore.DisplayName(name), CaptionStore.SpeakerColor(name),
                settings.RecentColors);
            picker = popup;
            Action show = () =>
            {
                button.Dot = CaptionStore.SpeakerColor(name);
                button.Invalidate();
                Tidy();
            };
            popup.Picked += picked =>
            {
                Edit(name).Color = picked.ToArgb();
                show();
            };
            popup.Deactivate += (s, e) =>
            {
                if (!popup.IsDisposed && popup.IsHandleCreated)
                    popup.BeginInvoke(new Action(() => popup.Finish(false)));
            };
            popup.FormClosed += (s, e) =>
            {
                if (popup.Cancelled) Edit(name).Color = before;
                else if (popup.Current != popup.Original)
                    ColorPopup.Remember(settings.RecentColors, popup.Current.ToArgb());
                if (picker == popup) picker = null;
                if (!IsDisposed) show();
            };
            Rectangle anchor = button.RectangleToScreen(button.ClientRectangle);
            popup.Location = ColorPopup.Place(anchor, popup.Size, Screen.FromControl(this).WorkingArea, Theme.Px(12));
            popup.Show(this);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (picker != null) picker.Finish(false);
            base.OnFormClosing(e);
        }

        protected override bool ProcessCmdKey(ref Message message, Keys key)
        {
            if (key == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref message, key);
        }
    }
}
