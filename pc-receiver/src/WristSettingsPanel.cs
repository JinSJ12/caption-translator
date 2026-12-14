using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>
    /// 손목 오버레이(WristPanelOverlay)에 올라가는 작은 설정 패널. 화면엔 보이지 않고(크기만 있는
    /// 숨은 창) 그 내용을 SteamVR 오버레이 텍스처로 그려 보여줍니다. 값은 MainForm이 로컬 제어
    /// 창구(LocalControl.cs)에서 쓰는 것과 같은 getState/applyState를 그대로 받아 메모리 안에서
    /// 바로 주고받으므로(파일 IO나 네트워크 없음), 메인 창에서 바꾼 것도 바로 반영되고 여기서
    /// 바꾼 것도 메인 창의 Settings 객체 하나에만 적용됩니다(따로 떠 있는 과정이 없어 저장 충돌이
    /// 생길 수 없음). 레이저가 흔들리는 손목에서 눌러야 해서 위치/크기는 드래그 슬라이더 대신
    /// -/+ 스텝 버튼으로 둡니다.
    /// </summary>
    public sealed class WristSettingsPanel : Form
    {
        private readonly Func<IDictionary<string, object>> getState;
        private readonly Action<IDictionary<string, object>> applyState;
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

        private bool updatingFromState;

        public WristSettingsPanel(Func<IDictionary<string, object>> getState, Action<IDictionary<string, object>> applyState)
        {
            this.getState = getState;
            this.applyState = applyState;

            Text = "자막 앱 설정 (손목)";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            ClientSize = new Size(860, 560);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            Font = Theme.Ui(15f);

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
            showOriginal.Font = Theme.Ui(16f);
            showOriginal.ForeColor = Theme.Text;
            showOriginal.CheckedChanged += (s, e) => { if (!updatingFromState) PushChange("showOriginal", showOriginal.Checked); };
            Controls.Add(showOriginal);
            y += 50;

            vrcChatbox.Text = "VRChat 챗박스로도 보내기";
            vrcChatbox.SetBounds(leftX, y, leftW, 44);
            vrcChatbox.Font = Theme.Ui(16f);
            vrcChatbox.ForeColor = Theme.Text;
            vrcChatbox.CheckedChanged += (s, e) => { if (!updatingFromState) PushChange("sendVrcChatbox", vrcChatbox.Checked); };
            Controls.Add(vrcChatbox);

            int ry = 20;
            vrOn.Text = "VR 자막 켜기";
            vrOn.SetBounds(rightX, ry, rightW, 44);
            vrOn.Font = Theme.Ui(16f);
            vrOn.ForeColor = Theme.Text;
            vrOn.CheckedChanged += (s, e) => { if (!updatingFromState) PushChange("vrOn", vrOn.Checked); };
            Controls.Add(vrOn);
            ry += 50;

            micOn.Text = "마이크 켜짐 (끄면 무음)";
            micOn.SetBounds(rightX, ry, rightW, 44);
            micOn.Font = Theme.Ui(16f);
            micOn.ForeColor = Theme.Text;
            micOn.CheckedChanged += (s, e) => { if (!updatingFromState) PushChange("micOn", micOn.Checked); };
            Controls.Add(micOn);
            ry += 50;

            broadcastAll.Text = "항상 모두에게 전체 전송";
            broadcastAll.SetBounds(rightX, ry, rightW, 44);
            broadcastAll.Font = Theme.Ui(16f);
            broadcastAll.ForeColor = Theme.Text;
            broadcastAll.CheckedChanged += (s, e) => { if (!updatingFromState) PushChange("micBroadcastAll", broadcastAll.Checked); };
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

            status.ForeColor = Theme.Muted;
            status.Font = Theme.Ui(13f);
            status.SetBounds(leftX, 510, 840, 36);
            Controls.Add(status);

            RefreshFromSettings();
        }

        private int AddLangRow(Button a, Button b, Button c, string key, int x, int width, int y)
        {
            int bw = (width - 20) / 3, bh = 56;
            a.Text = "한국어"; b.Text = "中文"; c.Text = "English";
            a.SetBounds(x, y, bw, bh);
            b.SetBounds(x + bw + 10, y, bw, bh);
            c.SetBounds(x + (bw + 10) * 2, y, bw, bh);
            foreach (Button button in new[] { a, b, c })
            {
                button.Font = Theme.Ui(14f, true);
                button.FlatStyle = FlatStyle.Flat;
                button.ForeColor = Theme.Text;
                button.FlatAppearance.BorderColor = Theme.Border;
                button.FlatAppearance.BorderSize = 2;
                Controls.Add(button);
            }
            a.Click += (s, e) => { if (!updatingFromState) PushChange(key, "ko"); };
            b.Click += (s, e) => { if (!updatingFromState) PushChange(key, "zh"); };
            c.Click += (s, e) => { if (!updatingFromState) PushChange(key, "en"); };
            return y + bh + 10;
        }

        private int AddStepperRow(string label, Label valueLabel, int x, int width, int y, Action down, Action up)
        {
            AddLabel(label, x, width, y - 24);
            var minus = new Button { Text = "-", Font = Theme.Ui(20f, true), FlatStyle = FlatStyle.Flat };
            var plus = new Button { Text = "+", Font = Theme.Ui(20f, true), FlatStyle = FlatStyle.Flat };
            int bw = 70, bh = 50;
            minus.SetBounds(x, y, bw, bh);
            plus.SetBounds(x + width - bw, y, bw, bh);
            valueLabel.SetBounds(x + bw + 10, y, width - bw * 2 - 20, bh);
            valueLabel.TextAlign = ContentAlignment.MiddleCenter;
            valueLabel.Font = Theme.Ui(16f, true);
            valueLabel.ForeColor = Theme.Text;
            foreach (Button btn in new[] { minus, plus })
            {
                btn.ForeColor = Theme.Text;
                btn.FlatAppearance.BorderColor = Theme.Border;
                btn.FlatAppearance.BorderSize = 2;
                Controls.Add(btn);
            }
            minus.Click += (s, e) => { if (!updatingFromState) down(); };
            plus.Click += (s, e) => { if (!updatingFromState) up(); };
            Controls.Add(valueLabel);
            return y + bh + 26;
        }

        private void AdjustPos(ref int field, int delta, int min, int max, string key, Label display)
        {
            field = Math.Max(min, Math.Min(max, field + delta));
            display.Text = field.ToString();
            PushChange(key, field);
        }

        public void SetStatus(string text) { status.Text = text; }

        /// <summary>메인 창에서 바뀐 값(데스크톱 UI로 바꾼 것 포함)을 다시 읽어와 그립니다.</summary>
        public void RefreshFromSettings()
        {
            IDictionary<string, object> data = getState();
            if (data == null) return;
            updatingFromState = true;
            try
            {
                showOriginal.Checked = BoolOf(data, "showOriginal");
                vrcChatbox.Checked = BoolOf(data, "sendVrcChatbox");
                string voiceLang = StringOf(data, "voiceLanguage") ?? "ko";
                korean.BackColor = voiceLang == "ko" ? Theme.Accent : Theme.Surface;
                chinese.BackColor = voiceLang == "zh" ? Theme.Accent : Theme.Surface;
                english.BackColor = voiceLang == "en" ? Theme.Accent : Theme.Surface;
                string myLang = StringOf(data, "myLanguage") ?? "ko";
                readKorean.BackColor = myLang == "ko" ? Theme.Accent : Theme.Surface;
                readChinese.BackColor = myLang == "zh" ? Theme.Accent : Theme.Surface;
                readEnglish.BackColor = myLang == "en" ? Theme.Accent : Theme.Surface;
                vrOn.Checked = BoolOf(data, "vrOn");
                micOn.Checked = BoolOf(data, "micOn");
                broadcastAll.Checked = BoolOf(data, "micBroadcastAll");
                object value;
                if (data.TryGetValue("overlayCenterX", out value) && value != null)
                {
                    overlayCenterX = Convert.ToInt32(value);
                    posXValue.Text = overlayCenterX.ToString();
                }
                if (data.TryGetValue("overlayBottom", out value) && value != null)
                {
                    overlayBottom = Convert.ToInt32(value);
                    posYValue.Text = overlayBottom.ToString();
                }
                if (data.TryGetValue("fontSize", out value) && value != null)
                {
                    fontSize = Convert.ToInt32(value);
                    fontSizeValue.Text = fontSize.ToString();
                }
            }
            finally { updatingFromState = false; }
        }

        private void PushChange(string key, object value)
        {
            if (updatingFromState) return;
            applyState(new Dictionary<string, object> { { key, value } });
            RefreshFromSettings();
        }

        private static bool BoolOf(IDictionary<string, object> data, string key)
        {
            object value;
            return data.TryGetValue(key, out value) && value is bool && (bool)value;
        }

        private static string StringOf(IDictionary<string, object> data, string key)
        {
            object value;
            return data.TryGetValue(key, out value) ? value as string : null;
        }

        private int AddLabel(string text, int x, int width, int y)
        {
            var label = new Label { Text = text, ForeColor = Theme.Muted, AutoSize = false, Height = 28 };
            label.SetBounds(x, y, width, 28);
            Controls.Add(label);
            return y + 32;
        }
    }
}
