using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>VRC 모드의 카드: 게임 실행 상태, 내 프로필, 같은 방 사람, 주의 안내.</summary>
    public class VrcCard : Card
    {
        private readonly Label state = new Label();
        private readonly Label name = new Label();
        private readonly Label source = new Label();
        private readonly RoundButton launch = new RoundButton { Primary = true };
        private readonly Label roomTitle = new Label();
        private readonly Label room = new Label();
        private readonly Label warning = new Label();
        private readonly ToolTip tip = new ToolTip();
        private readonly RoundButton mic = new RoundButton();
        private readonly RoundButton micSettings = new RoundButton();
        private readonly Label micState = new Label();

        private readonly RoundButton vr = new RoundButton();

        private readonly RoundButton friends = new RoundButton();

        public event Action FriendsRequested;

        /// <summary>나에게 공유된 친구 방의 수를 버튼에 보여줍니다. 中文·English 글이 길어져도
        /// 안 잘리게, 텍스트가 바뀔 때마다 AutoWidth로 폭을 다시 재고 roomTitle 폭도 맞춥니다.</summary>
        public void DisplayFriends(int count)
        {
            string text = Lang.T("친구 방", "好友房间", "Friends") + (count > 0 ? " " + count : "");
            if (friends.Text == text && friends.Primary == count > 0) return;
            friends.Text = text;
            friends.Primary = count > 0;
            friends.AutoWidth(Theme.Px(25));
            friends.Left = Inner - friends.Width;
            roomTitle.Width = Inner - friends.Width - Theme.Px(4);
        }

        public event Action VrRequested;
        public event Action LaunchRequested;

        /// <summary>VR 자막이 켜져 있으면 버튼을 강조합니다.</summary>
        public void DisplayVr(bool on)
        {
            if (vr.Primary != on) vr.Primary = on;
        }
        public event Action MicToggleRequested;
        public event Action MicSettingsRequested;

        public string MicText { get { return micState.Text; } }

        /// <summary>마이크 보내기 상태를 보여줍니다.</summary>
        public void DisplayMic(bool sending, bool sendable, string status)
        {
            string text = sending
                ? Lang.T("마이크 보내는 중 · 중지", "正在发送麦克风 · 停止", "Sending mic · Stop")
                : Lang.T("내 마이크 보내기", "发送我的麦克风", "Send my mic");
            if (mic.Text != text || mic.Primary != sending)
            {
                mic.Text = text;
                mic.Primary = sending;
            }
            Set(micState, status);
            micState.ForeColor = sendable ? Theme.Good : sending ? Theme.Warning : Theme.Muted;
        }

        public string StateText { get { return state.Text; } }
        public string NameText { get { return name.Text; } }
        public string SourceText { get { return source.Text; } }
        public string RoomText { get { return roomTitle.Text + " | " + room.Text; } }
        public string WarningText { get { return warning.Text; } }
        public bool CanLaunch { get { return launch.Enabled; } }

        public VrcCard(int width) : base("VRChat", width)
        {
            state.Height = Theme.Px(22);
            state.Font = Theme.Ui(9.5f, true);
            Put(state, 6);

            Put(Muted(Lang.T("내 프로필", "我的资料", "My profile"), 20), 0);
            name.Height = Theme.Px(30);
            name.Font = Theme.Ui(13f, true);
            name.ForeColor = Theme.Text;
            name.AutoEllipsis = true;
            name.UseMnemonic = false;
            Put(name, 0);
            source.Height = Theme.Px(20);
            source.Font = Theme.Ui(8.5f);
            source.ForeColor = Theme.Muted;
            Put(source, 6);

            launch.Click += (s, e) => { if (LaunchRequested != null) LaunchRequested(); };
            var top = new Panel { Height = Theme.Px(34) };
            // 고정 폭이면 中文·English 글이 "VR 자막"보다 길어질 때 잘립니다 — AutoWidth로 글
            // 길이에 맞추고, 큰 버튼(launch)이 남는 폭을 가져가게 합니다.
            vr.Icon = "";
            vr.Text = Lang.T("VR 자막", "VR 字幕", "VR captions");
            vr.AutoWidth(Theme.Px(34));
            vr.Click += (s, e) => { if (VrRequested != null) VrRequested(); };
            launch.SetBounds(0, 0, Inner - vr.Width - Theme.Px(6), Theme.Px(34));
            vr.Left = Inner - vr.Width;
            vr.Top = 0;
            top.Controls.Add(launch);
            top.Controls.Add(vr);
            Put(top, 8);

            var row = new Panel { Height = Theme.Px(34) };
            micSettings.Icon = "";
            micSettings.Text = Lang.T("설정", "设置", "Settings");
            micSettings.AutoWidth(Theme.Px(34));
            micSettings.Click += (s, e) => { if (MicSettingsRequested != null) MicSettingsRequested(); };
            mic.SetBounds(0, 0, Inner - micSettings.Width - Theme.Px(6), Theme.Px(34));
            micSettings.Left = Inner - micSettings.Width;
            micSettings.Top = 0;
            mic.Click += (s, e) => { if (MicToggleRequested != null) MicToggleRequested(); };
            row.Controls.Add(mic);
            row.Controls.Add(micSettings);
            Put(row, 2);
            micState.Height = Theme.Px(36);
            micState.Font = Theme.Ui(8.5f);
            micState.AutoEllipsis = true;
            micState.UseMnemonic = false;
            Put(micState, 4);

            var heading = new Panel { Height = Theme.Px(26) };
            // friends 폭은 DisplayFriends(0)이 글 길이에 맞춰 다시 정하므로 roomTitle은 임시로
            // 전체 폭을 줍니다.
            roomTitle.SetBounds(0, Theme.Px(3), Inner, Theme.Px(22));
            roomTitle.ForeColor = Theme.Text;
            roomTitle.Font = Theme.Ui(9f, true);
            friends.Font = Theme.Ui(8.5f, true);
            friends.Top = 0;
            friends.Height = Theme.Px(25);
            friends.Click += (s, e) => { if (FriendsRequested != null) FriendsRequested(); };
            heading.Controls.Add(roomTitle);
            heading.Controls.Add(friends);
            Put(heading, 0);
            DisplayFriends(0);
            room.Height = Theme.Px(48);
            room.ForeColor = Theme.Muted;
            room.AutoEllipsis = true;
            room.UseMnemonic = false;
            Put(room, 4);

            warning.Height = Theme.Px(38);
            warning.Font = Theme.Ui(8.5f);
            Put(warning, 0);
            focus.Text = Lang.T("집중 모드: VRC 번역만 받기", "专注模式：只接收 VRC 译文", "Focus mode: VRC only");
            focus.Height = Theme.Px(28);
            focus.CheckedChanged += (s, e) =>
            {
                if (!setting && FocusChanged != null) FocusChanged(focus.Checked);
            };
            tip.SetToolTip(focus, Lang.T("켜면 디스코드 통화의 번역은 이 PC에 오지 않습니다.",
                "开启后本机不接收 Discord 语音的译文。",
                "When on, this PC won't receive Discord call translations."));
            Put(focus, 0);
        }

        private readonly ToggleSwitch focus = new ToggleSwitch();
        private bool setting;
        private bool chatboxOn;

        public event Action<bool> FocusChanged;

        public void DisplayFocus(bool on)
        {
            if (focus.Checked == on) return;
            setting = true;
            focus.Checked = on;
            setting = false;
        }

        /// <summary>
        /// "게임 위 오버레이"(이 PC 화면에만 뜨는 창)와 "VRChat 채팅창으로 보내기"(마이크 설정 안의
        /// 토글, 같은 방 사람도 봄)를 헷갈린다는 지적이 있어, 지금 상태를 경고/안내 줄에 같이 보여
        /// 줍니다. 높이를 더 쓰지 않으려고 새 줄 대신 기존 안내문에 덧붙입니다.
        public void DisplayChatbox(bool on)
        {
            chatboxOn = on;
        }

        private static Label Muted(string text, int height)
        {
            return new Label { Text = text, Height = Theme.Px(height), ForeColor = Theme.Muted };
        }

        /// <summary>
        /// 화면을 맞춥니다. recognized는 이름이 지금 실행의 로그에서 나온 것인지.
        /// problem이 있으면 상태 자리에 보여줍니다.
        /// </summary>
        public void Display(bool running, string playerName, bool recognized, bool rtssRunning, string problem)
        {
            Set(state, problem ?? (running
                ? Lang.T("● VRChat 실행 중", "● VRChat 运行中", "● VRChat running")
                : Lang.T("○ VRChat이 꺼져 있습니다", "○ VRChat 未运行", "○ VRChat isn't running")));
            state.ForeColor = problem != null ? Theme.Warning : running ? Theme.Good : Theme.Muted;

            Set(name, playerName ?? Lang.T("아직 인식하지 못했습니다", "尚未识别", "Not detected yet"));
            Set(source, playerName == null
                ? Lang.T("VRChat을 켜고 월드에 들어가면 인식합니다", "启动 VRChat 并进入世界后识别",
                    "Detected once VRChat is on and you're in a world")
                : running && recognized
                    ? Lang.T("게임 로그에서 인식했습니다", "已从游戏日志识别", "Detected from the game log")
                    : Lang.T("지난번에 인식한 이름입니다", "上次识别的名称", "Name detected last time"));

            launch.Enabled = !running;
            string button = running
                ? Lang.T("VRChat 실행 중", "VRChat 运行中", "VRChat running")
                : Lang.T("VRChat 켜기", "启动 VRChat", "Launch VRChat");
            if (launch.Text != button || launch.Primary == running)
            {
                launch.Text = button;
                launch.Primary = !running;
            }

            string chatboxNote = chatboxOn
                ? Lang.T(" · 채팅창 전송 켜짐", " · 聊天框发送：开", " · Chatbox: on")
                : Lang.T(" · 채팅창 전송 꺼짐", " · 聊天框发送：关", " · Chatbox: off");
            Set(warning, (rtssRunning
                ? Lang.T("RTSS가 실행 중입니다. VRChat에 붙을 수 있으니 RTSS를 종료하세요.",
                    "RTSS 正在运行，可能会挂接到 VRChat，请退出 RTSS。",
                    "RTSS is running. Quit it, or it may attach to VRChat.")
                : Lang.T("VRC 모드에서는 RTSS로 자막을 보내지 않습니다.", "VRC 模式下不通过 RTSS 发送字幕。",
                    "VRC mode doesn't send captions through RTSS.")) + chatboxNote);
            warning.ForeColor = rtssRunning ? Theme.Warning : Theme.Muted;
        }

        /// <summary>
        /// 같은 방에서 이 앱을 쓰는 사람들. users가 null이면 message(안내)만 보여줍니다.
        /// users의 첫 사람은 나입니다.
        /// </summary>
        public void DisplayRoom(IList<string> users, string message, bool problem)
        {
            Set(roomTitle, Lang.T("같은 방 앱 사용자", "同房间用户", "Users in this room") +
                (users == null ? "" : Lang.T("  " + users.Count + "명", "  " + users.Count + " 人", "  " + users.Count)));
            string text = users == null
                ? message
                : string.Join(", ", users.Select((u, i) => i == 0 ? u + Lang.T(" (나)", "（我）", " (me)") : u)) +
                  (users.Count < 2 ? "\n" + message : "");
            room.ForeColor = problem ? Theme.Warning : users == null ? Theme.Muted : Theme.Text;
            if (room.Text == text) return;
            room.Text = text;
            tip.SetToolTip(room, users == null ? "" : string.Join("\n", users));
        }

        // 같은 글을 다시 넣어 깜빡이지 않게 합니다.
        private static void Set(Label label, string text)
        {
            if (label.Text != text) label.Text = text;
        }
    }
}
