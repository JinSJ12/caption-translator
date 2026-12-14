using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CaptionReceiverVrDash
{
    /// <summary>
    /// SteamVR 대시보드 탭에 그대로 올라가는 설정 패널.
    /// 메인 앱(LocalControlServer)과 127.0.0.1로 이야기하며, 여기서 바꾸면 바로 메인 앱에 반영되고
    /// 메인 앱(데스크톱 창)에서 바꾼 것도 주기적으로 받아와 그대로 보여줍니다.
    /// </summary>
    /// <summary>메인 앱 Theme.cs의 색을 그대로 가져온 것(톤만 맞춤 — 레이아웃까지 맞추지는 않음).</summary>
    internal static class DashTheme
    {
        public static readonly Color Back = Color.FromArgb(15, 17, 23);
        public static readonly Color Surface = Color.FromArgb(24, 27, 36);
        public static readonly Color Border = Color.FromArgb(44, 49, 64);
        public static readonly Color Text = Color.FromArgb(235, 238, 245);
        public static readonly Color Muted = Color.FromArgb(137, 145, 165);
        public static readonly Color Accent = Color.FromArgb(76, 134, 255);
        public static Font Ui(float size, bool bold = false)
        {
            return new Font("맑은 고딕", size, bold ? FontStyle.Bold : FontStyle.Regular);
        }
    }

    public class DashPanelForm : Form
    {
        private readonly LocalControlClient client = new LocalControlClient();
        private readonly Label status = new Label();
        private readonly DashSlider overlayX = new DashSlider();
        private readonly DashSlider overlayY = new DashSlider();
        private readonly DashSlider fontSize = new DashSlider();
        private readonly Button korean = new Button();
        private readonly Button chinese = new Button();
        private readonly Button english = new Button();
        private readonly CheckBox showOriginal = new CheckBox();
        private readonly CheckBox vrcChatbox = new CheckBox();

        private bool updatingFromServer; // 서버에서 받아온 값으로 컨트롤을 맞출 때, 되돌려 보내지 않게 막음
        private bool mainAppConnected;

        public event Action Changed;

        public DashPanelForm()
        {
            Text = "자막 앱 설정 (VR)";
            FormBorderStyle = FormBorderStyle.None;
            ClientSize = new Size(900, 700);
            BackColor = DashTheme.Back;
            ForeColor = DashTheme.Text;
            Font = DashTheme.Ui(15f);

            overlayX.BackColor = overlayY.BackColor = fontSize.BackColor = DashTheme.Back;
            showOriginal.ForeColor = vrcChatbox.ForeColor = DashTheme.Text;

            int y = 20;
            y = AddLabel("자막 위치 (좌우)", y);
            overlayX.Minimum = 0; overlayX.Maximum = 3000;
            overlayX.SetBounds(40, y, 820, 45);
            overlayX.ValueChanged += (s, e) => PushChange("overlayCenterX", overlayX.Value);
            Controls.Add(overlayX);
            y += 70;

            y = AddLabel("자막 위치 (위아래)", y);
            overlayY.Minimum = 0; overlayY.Maximum = 2000;
            overlayY.SetBounds(40, y, 820, 45);
            overlayY.ValueChanged += (s, e) => PushChange("overlayBottom", overlayY.Value);
            Controls.Add(overlayY);
            y += 70;

            y = AddLabel("글자 크기", y);
            fontSize.Minimum = 12; fontSize.Maximum = 60;
            fontSize.SetBounds(40, y, 820, 45);
            fontSize.ValueChanged += (s, e) => PushChange("fontSize", fontSize.Value);
            Controls.Add(fontSize);
            y += 80;

            y = AddLabel("내가 말하는 언어", y);
            korean.Text = "한국어";
            chinese.Text = "中文";
            english.Text = "English";
            korean.SetBounds(40, y, 260, 60);
            chinese.SetBounds(310, y, 260, 60);
            english.SetBounds(580, y, 260, 60);
            korean.Font = chinese.Font = english.Font = DashTheme.Ui(16f, true);
            korean.FlatStyle = chinese.FlatStyle = english.FlatStyle = FlatStyle.Flat;
            korean.ForeColor = chinese.ForeColor = english.ForeColor = DashTheme.Text;
            korean.FlatAppearance.BorderColor = chinese.FlatAppearance.BorderColor =
                english.FlatAppearance.BorderColor = DashTheme.Border;
            korean.Click += (s, e) => { if (!updatingFromServer) PushChange("voiceLanguage", "ko"); };
            chinese.Click += (s, e) => { if (!updatingFromServer) PushChange("voiceLanguage", "zh"); };
            english.Click += (s, e) => { if (!updatingFromServer) PushChange("voiceLanguage", "en"); };
            Controls.Add(korean);
            Controls.Add(chinese);
            Controls.Add(english);
            y += 90;

            showOriginal.Text = "원문도 같이 보기";
            showOriginal.SetBounds(40, y, 820, 45);
            showOriginal.CheckedChanged += (s, e) => PushChange("showOriginal", showOriginal.Checked);
            Controls.Add(showOriginal);
            y += 60;

            vrcChatbox.Text = "내가 한 말을 VRChat 챗박스로도 보내기";
            vrcChatbox.SetBounds(40, y, 820, 45);
            vrcChatbox.CheckedChanged += (s, e) => PushChange("sendVrcChatbox", vrcChatbox.Checked);
            Controls.Add(vrcChatbox);
            y += 70;

            status.ForeColor = DashTheme.Muted;
            status.SetBounds(40, y, 820, 40);
            Controls.Add(status);
        }

        public void SetStatus(string text)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(SetStatus), text); return; }
            status.Text = text;
        }

        /// <summary>메인 앱에서 최신 상태를 받아와 컨트롤에 그대로 반영합니다. 주기적으로 불러 주세요.</summary>
        public void PollFromMainApp()
        {
            IDictionary<string, object> data = client.Get();
            if (InvokeRequired) { BeginInvoke(new Action<IDictionary<string, object>>(ApplyFromServer), data); return; }
            ApplyFromServer(data);
        }

        private void ApplyFromServer(IDictionary<string, object> data)
        {
            bool wasConnected = mainAppConnected;
            mainAppConnected = data != null;
            if (!mainAppConnected)
            {
                if (wasConnected) SetStatus("메인 앱이 꺼져 있습니다");
                return;
            }
            Settings settings = Settings.FromDict(data);
            updatingFromServer = true;
            try
            {
                overlayX.SetSilently(settings.OverlayCenterX ?? overlayX.Value);
                overlayY.SetSilently(settings.OverlayBottom ?? overlayY.Value);
                fontSize.SetSilently(settings.FontSize);
                showOriginal.Checked = settings.ShowOriginal;
                vrcChatbox.Checked = settings.SendVrcChatbox;
                korean.BackColor = settings.VoiceLanguage == "ko" ? DashTheme.Accent : DashTheme.Surface;
                chinese.BackColor = settings.VoiceLanguage == "zh" ? DashTheme.Accent : DashTheme.Surface;
                english.BackColor = settings.VoiceLanguage == "en" ? DashTheme.Accent : DashTheme.Surface;
            }
            finally { updatingFromServer = false; }
            if (!wasConnected) SetStatus("메인 앱에 연결됨");
        }

        private void PushChange(string key, object value)
        {
            if (updatingFromServer) return;
            var changes = new Dictionary<string, object> { { key, value } };
            IDictionary<string, object> result = client.Set(changes);
            if (result == null) { SetStatus("메인 앱이 꺼져 있습니다"); mainAppConnected = false; }
            else ApplyFromServer(result);
            if (Changed != null) Changed();
        }

        private int AddLabel(string text, int y)
        {
            var label = new Label
            {
                Text = text, ForeColor = DashTheme.Muted,
                AutoSize = false, Height = 30
            };
            label.SetBounds(40, y, 820, 30);
            Controls.Add(label);
            return y + 34;
        }
    }
}
