using System;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>VRC 모드가 꺼져 있을 때(다른 게임 중)의 마이크 카드. VrcCard의 프로필·마이크 상태
    /// 부분만 간추려서, VRChat 로그로 알아내는 이름 대신 앱에서 직접 정한 프로필(닉네임)을 보여
    /// 줍니다. VRChat 전용 항목(방, 친구, VR 자막, 뮤트 연동 등)은 뺍니다.</summary>
    public class LocalSendCard : Card
    {
        private readonly Label name = new Label();
        private readonly RoundButton mic = new RoundButton();
        private readonly RoundButton micSettings = new RoundButton();
        private readonly Label micState = new Label();
        private readonly ToggleSwitch broadcastAll = new ToggleSwitch();
        private bool setting;

        public event Action MicToggleRequested;
        public event Action MicSettingsRequested;
        /// <summary>닉네임 글을 눌렀을 때 — 마이크 설정 창의 닉네임 칸을 바로 보여 줍니다.</summary>
        public event Action ProfileEditRequested;
        /// <summary>"VRChat이 아니어도 모두에게 보내기"를 이 카드에서 바로 켜고 끕니다(마이크
        /// 설정 안에 숨어 있지 않도록).</summary>
        public event Action<bool> BroadcastAllChanged;

        public string NameText { get { return name.Text; } }
        public string MicText { get { return mic.Text; } }
        public string MicStateText { get { return micState.Text; } }

        /// <summary>닉네임 글 바로 옆에 프로필 창을 띄울 수 있게, 화면 기준 자리를 알려줍니다.</summary>
        public System.Drawing.Rectangle NameAnchor()
        {
            return name.RectangleToScreen(name.ClientRectangle);
        }

        public LocalSendCard(int width) : base(Lang.T("로컬 전송", "本地发送", "Local send"), width)
        {
            Put(Muted(Lang.T("내 프로필 (눌러서 바꾸기)", "我的资料（点击修改）", "My profile (click to edit)")), 0);
            name.Height = Theme.Px(30);
            name.Font = Theme.Ui(13f, true);
            name.ForeColor = Theme.Text;
            name.AutoEllipsis = true;
            name.UseMnemonic = false;
            name.Cursor = Cursors.Hand;
            name.Click += (s, e) => { if (ProfileEditRequested != null) ProfileEditRequested(); };
            Put(name, 8);

            // 292px 카드 폭에서 잘리지 않게 짧게 둡니다(자세한 설명은 마이크 설정에 있음).
            broadcastAll.Text = Lang.T("항상 모두에게 보내기", "一直发给所有人", "Always send to everyone");
            broadcastAll.CheckedChanged += (s, e) =>
            {
                if (!setting && BroadcastAllChanged != null) BroadcastAllChanged(broadcastAll.Checked);
            };
            Put(broadcastAll, 8);

            var row = new Panel { Height = Theme.Px(34) };
            // 고정 폭이면 中文·English 글이 "설정"보다 길어질 때 잘립니다 — AutoWidth로 글 길이에
            // 맞추고, 큰 버튼(mic)이 남는 폭을 가져가게 합니다.
            micSettings.Icon = "";
            micSettings.Text = Lang.T("설정", "设置", "Settings");
            micSettings.AutoWidth(Theme.Px(34));
            micSettings.Click += (s, e) => { if (MicSettingsRequested != null) MicSettingsRequested(); };
            mic.SetBounds(0, 0, Inner - micSettings.Width - Theme.Px(6), Theme.Px(34));
            micSettings.Left = Inner - micSettings.Width;
            micSettings.Top = 0;
            mic.Click += (s, e) => { if (MicToggleRequested != null) MicToggleRequested(); };
            micSettings.Click += (s, e) => { if (MicSettingsRequested != null) MicSettingsRequested(); };
            row.Controls.Add(mic);
            row.Controls.Add(micSettings);
            Put(row, 2);
            micState.Height = Theme.Px(36);
            micState.Font = Theme.Ui(8.5f);
            micState.AutoEllipsis = true;
            micState.UseMnemonic = false;
            Put(micState, 4);
        }

        private static Label Muted(string text)
        {
            return new Label { Text = text, Height = Theme.Px(20), ForeColor = Theme.Muted };
        }

        public void DisplayBroadcastAll(bool on)
        {
            setting = true;
            broadcastAll.Checked = on;
            setting = false;
        }

        public void DisplayName(string nickname)
        {
            string text = string.IsNullOrEmpty(nickname)
                ? Lang.T("마이크 설정에서 닉네임을 정하세요", "请在麦克风设置中设置昵称", "Set a nickname in mic settings")
                : nickname;
            if (name.Text == text) return;
            name.Text = text;
        }

        /// <summary>마이크 보내기 상태를 보여줍니다(VrcCard.DisplayMic과 같은 모양).</summary>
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
            if (micState.Text != status) micState.Text = status;
            micState.ForeColor = sendable ? Theme.Good : sending ? Theme.Warning : Theme.Muted;
        }
    }
}
