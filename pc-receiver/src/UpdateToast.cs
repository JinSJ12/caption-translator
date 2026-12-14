using System;
using System.Drawing;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>
    /// 새 버전이 있을 때 메인 창 한쪽 구석에 뜨는 작은 알림. 환경설정을 열어야만
    /// 새 버전이 있는 걸 알 수 있던 것과 달리, 연결만 되어 있으면 바로 뜹니다.
    /// </summary>
    public class UpdateToast : Form
    {
        public string Version { get; private set; }

        public UpdateToast(string version, Action onUpdate, Action onDismiss)
        {
            Version = version;
            Font = Theme.Ui(9.5f);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowIcon = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            WindowStyle.Rounded(this);

            int width = Theme.Px(300);
            var heading = new Label
            {
                Text = Lang.T("새 버전이 있습니다", "有新版本", "A new version is available"),
                Font = Theme.Ui(10.5f, true),
                ForeColor = Theme.Text,
                AutoSize = true,
                Location = new Point(Theme.Px(16), Theme.Px(14)),
            };
            var body = new Label
            {
                Text = AppInfo.Display(version),
                ForeColor = Theme.Muted,
                AutoSize = true,
                Location = new Point(Theme.Px(16), Theme.Px(38)),
            };
            var update = new RoundButton { Text = Lang.T("지금 업데이트", "立即更新", "Update now"), Primary = true };
            var later = new RoundButton { Text = Lang.T("나중에", "稍后", "Later") };
            update.SetBounds(width - Theme.Px(126), Theme.Px(64), Theme.Px(110), Theme.Px(32));
            later.SetBounds(Theme.Px(16), Theme.Px(64), Theme.Px(90), Theme.Px(32));
            update.Click += (s, e) => { onUpdate(); Close(); };
            later.Click += (s, e) => { onDismiss(); Close(); };

            ClientSize = new Size(width, Theme.Px(110));
            Controls.Add(heading);
            Controls.Add(body);
            Controls.Add(update);
            Controls.Add(later);

            Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.Border))
                    e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            };
        }

        protected override bool ShowWithoutActivation { get { return true; } }
    }
}
