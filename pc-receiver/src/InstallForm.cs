using System;
using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>
    /// RTSS가 없을 때 보여주는 설치 창. '설치'를 누르면 내려받기, 검증, 설치 창 열기까지 자동으로 합니다.
    /// </summary>
    public class InstallForm : Form
    {
        /// <summary>folder에 설치 파일을 준비해 경로를 돌려줍니다. 시험할 때 바꿉니다.</summary>
        public Func<string, Action<int>, CancellationToken, string> Fetch;
        /// <summary>설치 파일을 실행하고 끝날 때까지 기다립니다. 실패하면 이유.</summary>
        public Func<string, string> Execute;
        private readonly Func<bool> installed;

        private readonly Label body = new Label();
        private readonly Label status = new Label();
        private readonly Panel bar = new Panel();
        private readonly ToggleSwitch never = new ToggleSwitch();
        private readonly RoundButton accept = new RoundButton { Primary = true };
        private readonly RoundButton later = new RoundButton();
        private readonly RoundButton page = new RoundButton();
        private CancellationTokenSource cancel;
        private int percent;
        private bool working;
        private bool running; // 설치 창이 열려 있는 동안

        public bool Succeeded { get; private set; }
        public bool NeverAsk { get { return never.Checked && !Succeeded; } }
        public string StatusText { get { return status.Text; } }

        public InstallForm(Func<bool> installed, bool offerNever)
        {
            this.installed = installed;
            Fetch = (folder, progress, token) => RtssInstaller.Download(
                RtssInstaller.Url, RtssInstaller.Sha256, folder, progress, token);
            Execute = RtssInstaller.Run;

            Text = Lang.T("RTSS 설치", "安装 RTSS", "Install RTSS");
            Font = Theme.Ui(9.5f);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(Theme.Px(480), Theme.Px(322));
            WindowStyle.DarkTitle(this);

            int left = Theme.Px(20);
            int width = Theme.Px(440);
            var heading = new Label
            {
                Text = Lang.T("RTSS가 설치되어 있지 않습니다", "尚未安装 RTSS", "RTSS is not installed"),
                Font = Theme.Ui(12f, true), AutoSize = true, Location = new Point(left, Theme.Px(18))
            };
            body.Text = Lang.T(
                "독점 전체화면 게임에 자막을 보이려면\nRivaTuner Statistics Server(RTSS)가 필요합니다.\n\n" +
                "'설치'를 누르면 RTSS " + RtssInstaller.Version + " 설치 파일(약 17MB)을\n" +
                "내려받아 검증한 뒤 설치 창을 엽니다.\n사용권 동의와 관리자 권한 확인은 직접 해 주세요.",
                "要在独占全屏游戏中显示字幕，\n需要 RivaTuner Statistics Server（RTSS）。\n\n" +
                "点击“安装”后会下载 RTSS " + RtssInstaller.Version + " 安装包（约 17MB），\n" +
                "校验通过后打开安装窗口。\n许可协议和管理员权限请您亲自确认。",
                "To show captions in exclusive-fullscreen games,\nyou need RivaTuner Statistics Server (RTSS).\n\n" +
                "Clicking 'Install' will download the RTSS " + RtssInstaller.Version + " installer (about 17MB),\n" +
                "verify it, then open the install window.\nPlease confirm the license agreement and admin permission yourself.");
            body.SetBounds(left, Theme.Px(54), width, Theme.Px(118));
            status.SetBounds(left, Theme.Px(176), width, Theme.Px(42));
            status.ForeColor = Theme.Muted;
            status.UseMnemonic = false;
            bar.SetBounds(left, Theme.Px(222), width, Theme.Px(8));
            bar.Visible = false;
            bar.Paint += PaintBar;

            never.Text = Lang.T("시작할 때 다시 묻지 않기", "启动时不再询问", "Don't ask again at startup");
            never.SetBounds(left, Theme.Px(236), Theme.Px(230), Theme.Px(30));
            never.Visible = offerNever;

            page.Text = Lang.T("배포 페이지", "官方下载页", "Official page");
            page.SetBounds(left, Theme.Px(272), Theme.Px(130), Theme.Px(36));
            page.Visible = false;
            page.Click += (s, e) => OpenPage();
            accept.Text = Lang.T("설치", "安装", "Install");
            accept.SetBounds(width + left - Theme.Px(130), Theme.Px(272), Theme.Px(130), Theme.Px(36));
            later.Text = Lang.T("나중에", "以后再说", "Later");
            later.SetBounds(accept.Left - Theme.Px(138), Theme.Px(272), Theme.Px(130), Theme.Px(36));
            accept.Click += (s, e) => { if (Succeeded) Close(); else Install(); };
            later.Click += (s, e) => Close();

            Controls.AddRange(new Control[] { heading, body, status, bar, never, page, later, accept });
            // 실수로 Enter를 눌러 설치가 시작되지 않게 합니다.
            Shown += (s, e) => later.Focus();
        }

        protected override bool ProcessCmdKey(ref Message message, Keys key)
        {
            if (key == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref message, key);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // 설치 창이 열려 있으면 끝날 때까지 이 창을 유지합니다.
            if (running && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            else if (cancel != null) cancel.Cancel();
            base.OnFormClosing(e);
        }

        private void PaintBar(object sender, PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Back);
            var track = new Rectangle(0, 0, bar.Width - 1, bar.Height - 1);
            Theme.Fill(e.Graphics, track, bar.Height / 2, Theme.Border);
            if (percent > 0)
                Theme.Fill(e.Graphics, new Rectangle(0, 0, track.Width * percent / 100, track.Height),
                    bar.Height / 2, Theme.Accent);
        }

        private void OnUi(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(action); }
            catch (InvalidOperationException) { }
        }

        public void Install()
        {
            if (working) return;
            working = true;
            percent = 0;
            cancel = new CancellationTokenSource();
            CancellationToken token = cancel.Token;
            accept.Enabled = false;
            never.Enabled = false;
            page.Visible = false;
            later.Text = Lang.T("취소", "取消", "Cancel");
            bar.Visible = true;
            bar.Invalidate();
            status.ForeColor = Theme.Muted;
            status.Text = Lang.T("내려받는 중", "正在下载", "Downloading");

            string folder = RtssInstaller.NewFolder();
            Task.Factory.StartNew(() =>
            {
                try
                {
                    string installer = Fetch(folder, value => OnUi(() =>
                    {
                        if (running) return;
                        percent = value;
                        status.Text = Lang.T("내려받는 중 ", "正在下载 ", "Downloading ") + value + "%";
                        bar.Invalidate();
                    }), token);
                    token.ThrowIfCancellationRequested();
                    running = true;
                    OnUi(() =>
                    {
                        bar.Visible = false;
                        later.Enabled = false;
                        status.Text = Lang.T("열린 설치 창에서 설치를 마쳐 주세요",
                            "请在打开的安装窗口中完成安装",
                            "Please finish the install in the window that opened");
                    });
                    string problem = Execute(installer);
                    if (problem != null) return problem;
                    return installed() ? null
                        : Lang.T("설치가 완료되지 않았습니다", "安装未完成", "Install was not completed");
                }
                finally
                {
                    running = false;
                    RtssInstaller.Remove(folder);
                }
            }, token).ContinueWith(task =>
            {
                string problem;
                if (task.IsCanceled || token.IsCancellationRequested)
                    problem = Lang.T("취소했습니다", "已取消", "Cancelled");
                else if (task.IsFaulted)
                    problem = Describe(task.Exception.GetBaseException());
                else
                    problem = task.Result;
                // 화면은 반드시 화면 스레드에서 고칩니다. 창을 닫았으면 아무것도 하지 않습니다.
                OnUi(() => Finished(problem));
            });
        }

        private void Finished(string problem)
        {
            working = false;
            bar.Visible = false;
            later.Enabled = true;
            accept.Enabled = true;
            never.Enabled = true;
            if (problem == null)
            {
                Succeeded = true;
                status.ForeColor = Theme.Good;
                status.Text = Lang.T("설치했습니다. 'RTSS로도 표시'를 켜면 사용합니다.",
                    "安装完成。开启“同时用 RTSS 显示”即可使用。",
                    "Installed. Turn on 'Also show via RTSS' to use it.");
                accept.Text = Lang.T("닫기", "关闭", "Close");
                later.Visible = false;
                never.Visible = false;
            }
            else
            {
                status.ForeColor = Theme.Warning;
                status.Text = problem;
                accept.Text = Lang.T("다시 시도", "重试", "Retry");
                later.Text = Lang.T("닫기", "关闭", "Close");
                page.Visible = true;
            }
        }

        private static string Describe(Exception error)
        {
            if (error is WebException)
                return Lang.T("내려받지 못했습니다. 인터넷 연결을 확인하거나 배포 페이지를 이용하세요",
                    "下载失败。请检查网络，或使用官方下载页",
                    "Download failed. Check your internet connection, or use the official page");
            if (error is UnauthorizedAccessException)
                return Lang.T("설치 권한이 없습니다. 관리자 권한으로 다시 시도하거나 배포 페이지를 이용하세요",
                    "没有安装权限。请以管理员身份重试，或使用官方下载页",
                    "No permission to install. Retry as administrator, or use the official page");
            // 그 외(알 수 없는 오류)는 영어 예외 메시지가 그대로 뜨면 비전공자는 뭘 해야 할지
            // 알 수 없으므로, 안내문을 앞에 두고 원문 메시지는 참고용으로 괄호에 덧붙입니다.
            return Lang.T("설치에 실패했습니다. 배포 페이지를 이용해 직접 설치해 보세요",
                "安装失败。请尝试使用官方下载页直接安装",
                "Install failed. Try installing it yourself using the official page") + " (" + error.Message + ")";
        }

        private void OpenPage()
        {
            try { using (Process.Start(RtssInstaller.OfficialPage)) { } }
            catch (Exception)
            {
                status.Text = RtssInstaller.OfficialPage;
            }
        }
    }
}
