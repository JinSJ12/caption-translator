using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CaptionReceiverVrDash
{
    /// <summary>
    /// 손목 오버레이에 올라가는 작은 패널. 대시보드 패널(DashPanelForm)과 달리 레이저가 흔들리는
    /// 손목에서 눌러야 해서, 위치/크기는 드래그 슬라이더 대신 -/+ 스텝 버튼으로 둡니다(작은 화면에서
    /// 드래그로 정확히 맞추기 어려움). 값은 DashPanelForm과 똑같이 LocalControlClient로 메인 앱과
    /// 주고받습니다. 두 칸(왼쪽: 언어, 오른쪽: 켜기/끄기·위치/크기)으로 나눠 가로로 넓고 낮게 두어서
    /// (물리적 폭은 고정, 세로는 픽셀 비율을 따라가므로) 손목 위에서 너무 길게 튀어나오지 않게 합니다.
    /// </summary>
    public class WristPanelForm : Form
    {
        private readonly LocalControlClient client = new LocalControlClient();
        private readonly Label status = new Label();
        private readonly Button korean = new Button();
        private readonly Button chinese = new Button();
        private readonly Button english = new Button();
        private readonly Button readKorean = new Button();
        private readonly Button readChinese = new Button();
        private readonly Button readEnglish = new Button();
        private readonly CheckBox showOriginal = new CheckBox();
        private readonly CheckBox vrcChatbox = new CheckBox();
        private readonly CheckBox vrOn = new CheckBox();
        private readonly CheckBox micOn = new CheckBox();
        private readonly CheckBox broadcastAll = new CheckBox();
        private readonly Label posXValue = new Label();
        private readonly Label posYValue = new Label();
        private readonly Label fontSizeValue = new Label();

        private int overlayCenterX;
        private int overlayBottom = 1000;
        private int fontSize = 26;

        private const int PosStep = 150;
        private const int FontStep = 2;
        private const int PosXMax = 3000, PosYMax = 2000;
        private const int FontMin = 12, FontMax = 60;

        private bool updatingFromServer;
        private bool mainAppConnected;

        public event Action Changed;

        public WristPanelForm()
        {
            Text = "자막 앱 설정 (손목)";
            FormBorderStyle = FormBorderStyle.None;
            ClientSize = new Size(860, 560);
            BackColor = DashTheme.Back;
            ForeColor = DashTheme.Text;
            Font = DashTheme.Ui(15f);

            int leftX = 10, leftW = 410;
            int rightX = 440, rightW = 410;

            int y = 20;
            y = AddLabel("내가 말하는 언어", leftX, leftW, y);
            y = AddLangRow(korean, chinese, english, "voiceLanguage", leftX, leftW, y);
            y += 10;
            y = AddLabel("내가 읽을 번역 언어", leftX, leftW, y);
            y = AddLangRow(readKorean, readChinese, readEnglish, "myLanguage", leftX, leftW, y);
            y += 10;

            showOriginal.Text = "원문도 같이 보기";
            showOriginal.SetBounds(leftX, y, leftW, 44);
            showOriginal.Font = DashTheme.Ui(16f);
            showOriginal.ForeColor = DashTheme.Text;
            showOriginal.CheckedChanged += (s, e) => { if (!updatingFromServer) PushChange("showOriginal", showOriginal.Checked); };
            Controls.Add(showOriginal);
            y += 50;

            vrcChatbox.Text = "VRChat 챗박스로도 보내기";
            vrcChatbox.SetBounds(leftX, y, leftW, 44);
            vrcChatbox.Font = DashTheme.Ui(16f);
            vrcChatbox.ForeColor = DashTheme.Text;
            vrcChatbox.CheckedChanged += (s, e) => { if (!updatingFromServer) PushChange("sendVrcChatbox", vrcChatbox.Checked); };
            Controls.Add(vrcChatbox);

            int ry = 20;
            vrOn.Text = "VR 자막 켜기";
            vrOn.SetBounds(rightX, ry, rightW, 44);
            vrOn.Font = DashTheme.Ui(16f);
            vrOn.ForeColor = DashTheme.Text;
            vrOn.CheckedChanged += (s, e) => { if (!updatingFromServer) PushChange("vrOn", vrOn.Checked); };
            Controls.Add(vrOn);
            ry += 50;

            micOn.Text = "마이크 켜짐 (끄면 무음)";
            micOn.SetBounds(rightX, ry, rightW, 44);
            micOn.Font = DashTheme.Ui(16f);
            micOn.ForeColor = DashTheme.Text;
            micOn.CheckedChanged += (s, e) => { if (!updatingFromServer) PushChange("micOn", micOn.Checked); };
            Controls.Add(micOn);
            ry += 50;

            broadcastAll.Text = "항상 모두에게 전체 전송";
            broadcastAll.SetBounds(rightX, ry, rightW, 44);
            broadcastAll.Font = DashTheme.Ui(16f);
            broadcastAll.ForeColor = DashTheme.Text;
            broadcastAll.CheckedChanged += (s, e) => { if (!updatingFromServer) PushChange("micBroadcastAll", broadcastAll.Checked); };
            Controls.Add(broadcastAll);
            ry += 60;

            ry = AddStepperRow("자막 위치 (좌우)", posXValue, rightX, rightW, ry,
                () => AdjustPos(ref overlayCenterX, -PosStep, 0, PosXMax, "overlayCenterX", posXValue),
                () => AdjustPos(ref overlayCenterX, PosStep, 0, PosXMax, "overlayCenterX", posXValue));
            ry = AddStepperRow("자막 위치 (위아래)", posYValue, rightX, rightW, ry,
                () => AdjustPos(ref overlayBottom, -PosStep, 0, PosYMax, "overlayBottom", posYValue),
                () => AdjustPos(ref overlayBottom, PosStep, 0, PosYMax, "overlayBottom", posYValue));
            ry = AddStepperRow("글자 크기", fontSizeValue, rightX, rightW, ry,
                () => AdjustPos(ref fontSize, -FontStep, FontMin, FontMax, "fontSize", fontSizeValue),
                () => AdjustPos(ref fontSize, FontStep, FontMin, FontMax, "fontSize", fontSizeValue));

            status.ForeColor = DashTheme.Muted;
            status.Font = DashTheme.Ui(13f);
            status.SetBounds(leftX, 510, 840, 36);
            Controls.Add(status);
        }

        /// <summary>손/언어 버튼 3개를 한 줄에 놓고 클릭 시 key로 value를 보냅니다. 다음 줄 y를 돌려줍니다.</summary>
        private int AddLangRow(Button a, Button b, Button c, string key, int x, int width, int y)
        {
            int bw = (width - 20) / 3, bh = 56;
            a.Text = "한국어"; b.Text = "中文"; c.Text = "English";
            a.SetBounds(x, y, bw, bh);
            b.SetBounds(x + bw + 10, y, bw, bh);
            c.SetBounds(x + (bw + 10) * 2, y, bw, bh);
            foreach (Button button in new[] { a, b, c })
            {
                button.Font = DashTheme.Ui(14f, true);
                button.FlatStyle = FlatStyle.Flat;
                button.ForeColor = DashTheme.Text;
                button.FlatAppearance.BorderColor = DashTheme.Border;
                button.FlatAppearance.BorderSize = 2;
                Controls.Add(button);
            }
            a.Click += (s, e) => { if (!updatingFromServer) PushChange(key, "ko"); };
            b.Click += (s, e) => { if (!updatingFromServer) PushChange(key, "zh"); };
            c.Click += (s, e) => { if (!updatingFromServer) PushChange(key, "en"); };
            return y + bh + 10;
        }

        /// <summary>"라벨  [-]  값  [+]" 한 줄을 그리고, 다음 줄 y를 돌려줍니다.</summary>
        private int AddStepperRow(string label, Label valueLabel, int x, int width, int y, Action down, Action up)
        {
            AddLabel(label, x, width, y - 24);
            var minus = new Button { Text = "-", Font = DashTheme.Ui(20f, true), FlatStyle = FlatStyle.Flat };
            var plus = new Button { Text = "+", Font = DashTheme.Ui(20f, true), FlatStyle = FlatStyle.Flat };
            int bw = 70, bh = 50;
            minus.SetBounds(x, y, bw, bh);
            plus.SetBounds(x + width - bw, y, bw, bh);
            valueLabel.SetBounds(x + bw + 10, y, width - bw * 2 - 20, bh);
            valueLabel.TextAlign = ContentAlignment.MiddleCenter;
            valueLabel.Font = DashTheme.Ui(16f, true);
            valueLabel.ForeColor = DashTheme.Text;
            foreach (Button btn in new[] { minus, plus })
            {
                btn.ForeColor = DashTheme.Text;
                btn.FlatAppearance.BorderColor = DashTheme.Border;
                btn.FlatAppearance.BorderSize = 2;
                Controls.Add(btn);
            }
            minus.Click += (s, e) => { if (!updatingFromServer) down(); };
            plus.Click += (s, e) => { if (!updatingFromServer) up(); };
            Controls.Add(valueLabel);
            return y + bh + 26;
        }

        private void AdjustPos(ref int field, int delta, int min, int max, string key, Label display)
        {
            field = Math.Max(min, Math.Min(max, field + delta));
            display.Text = field.ToString();
            PushChange(key, field);
        }

        public void SetStatus(string text)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(SetStatus), text); return; }
            status.Text = text;
        }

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
                showOriginal.Checked = settings.ShowOriginal;
                vrcChatbox.Checked = settings.SendVrcChatbox;
                korean.BackColor = settings.VoiceLanguage == "ko" ? DashTheme.Accent : DashTheme.Surface;
                chinese.BackColor = settings.VoiceLanguage == "zh" ? DashTheme.Accent : DashTheme.Surface;
                english.BackColor = settings.VoiceLanguage == "en" ? DashTheme.Accent : DashTheme.Surface;
                readKorean.BackColor = settings.MyLanguage == "ko" ? DashTheme.Accent : DashTheme.Surface;
                readChinese.BackColor = settings.MyLanguage == "zh" ? DashTheme.Accent : DashTheme.Surface;
                readEnglish.BackColor = settings.MyLanguage == "en" ? DashTheme.Accent : DashTheme.Surface;
                vrOn.Checked = settings.VrOn;
                micOn.Checked = settings.MicOn;
                broadcastAll.Checked = settings.MicBroadcastAll;
                if (settings.OverlayCenterX.HasValue) { overlayCenterX = settings.OverlayCenterX.Value; posXValue.Text = overlayCenterX.ToString(); }
                if (settings.OverlayBottom.HasValue) { overlayBottom = settings.OverlayBottom.Value; posYValue.Text = overlayBottom.ToString(); }
                fontSize = settings.FontSize;
                fontSizeValue.Text = fontSize.ToString();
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

        private int AddLabel(string text, int x, int width, int y)
        {
            var label = new Label { Text = text, ForeColor = DashTheme.Muted, AutoSize = false, Height = 28 };
            label.SetBounds(x, y, width, 28);
            Controls.Add(label);
            return y + 32;
        }
    }
}
