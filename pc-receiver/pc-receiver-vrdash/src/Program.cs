using System;
using System.Drawing;
using System.Windows.Forms;

namespace CaptionReceiverVrDash
{
    /// <summary>
    /// 진입점: SteamVR 대시보드에 자막 앱 설정 패널을 띄웁니다.
    /// 화면에는 보이지 않는 창(DashPanelForm)을 하나 만들어 그 내용을 그대로
    /// SteamVR 대시보드 텍스처로 올리고, 대시보드의 마우스 입력을 그 창에 그대로 전달합니다.
    /// 실제 설정 값은 메인 CaptionReceiver.exe가 127.0.0.1:47632에 띄운 작은 창구(LocalControlServer)를
    /// 통해 주고받습니다(파일을 직접 읽고 쓰지 않음 — 메인 앱이 켜져 있어야 값이 반영됩니다).
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool debugVisible = Environment.GetEnvironmentVariable("VRDASH_DEBUG_VISIBLE") == "1";

            var panel = new DashPanelForm();
            panel.StartPosition = FormStartPosition.Manual;
            panel.Location = debugVisible ? new Point(100, 100) : new Point(-5000, -5000); // 화면 밖: 평소엔 안 보이지만 창(메시지 루프)은 살아 있음
            panel.ShowInTaskbar = false;
            panel.Show();
            panel.SetStatus("메인 앱 연결 확인 중...");

            var host = new VrOverlayHost(panel);
            host.StatusChanged += panel.SetStatus;

            var connectTimer = new Timer { Interval = 2000 };
            var refreshTimer = new Timer { Interval = 300 }; // 설정 패널이라 빠르게 안 그려도 됩니다
            var pollTimer = new Timer { Interval = 1000 }; // 메인 앱 쪽에서 바뀐 값도 주기적으로 받아옴
            bool connected = false;

            connectTimer.Tick += (s, e) =>
            {
                if (connected) { connectTimer.Stop(); return; }
                string error;
                try { error = host.Connect(); }
                catch (Exception ex) { error = "예외: " + ex.Message; }
                if (error == null)
                {
                    connected = true;
                    connectTimer.Stop();
                    refreshTimer.Start();
                }
                else
                {
                    panel.SetStatus(error + " (2초마다 다시 시도)");
                }
            };
            refreshTimer.Tick += (s, e) => host.Refresh();
            pollTimer.Tick += (s, e) => panel.PollFromMainApp();
            panel.Changed += () => { if (connected) host.Refresh(); };

            // 손목 패널: 대시보드를 열지 않아도 항상 보이는, 별도의 작은 패널+오버레이.
            var wristPanel = new WristPanelForm();
            wristPanel.StartPosition = FormStartPosition.Manual;
            wristPanel.Location = debugVisible ? new Point(650, 100) : new Point(-5000, -5000);
            wristPanel.ShowInTaskbar = false;
            wristPanel.Show();
            wristPanel.SetStatus("메인 앱 연결 확인 중...");

            var wristHost = new WristOverlayHost(wristPanel);
            wristHost.StatusChanged += wristPanel.SetStatus;

            var wristConnectTimer = new Timer { Interval = 2000 };
            var wristAttachTimer = new Timer { Interval = 1000 }; // 컨트롤러가 늦게 켜질 수 있어 계속 재시도
            var wristRefreshTimer = new Timer { Interval = 300 };
            var wristPollTimer = new Timer { Interval = 1000 };
            bool wristConnected = false;

            wristConnectTimer.Tick += (s, e) =>
            {
                if (wristConnected) { wristConnectTimer.Stop(); return; }
                string error;
                try { error = wristHost.Connect(); }
                catch (Exception ex) { error = "예외: " + ex.Message; }
                if (error == null)
                {
                    wristConnected = true;
                    wristConnectTimer.Stop();
                    wristRefreshTimer.Start();
                    wristAttachTimer.Start();
                }
                else
                {
                    wristPanel.SetStatus(error + " (2초마다 다시 시도)");
                }
            };
            wristAttachTimer.Tick += (s, e) => { try { wristHost.TryAttach(); } catch (Exception) { } };
            wristRefreshTimer.Tick += (s, e) => wristHost.Refresh();
            wristPollTimer.Tick += (s, e) => wristPanel.PollFromMainApp();
            wristPanel.Changed += () => { if (wristConnected) wristHost.Refresh(); };
            wristPollTimer.Start();
            wristConnectTimer.Start();

            pollTimer.Start();
            string testClick = Environment.GetEnvironmentVariable("VRDASH_TEST_CLICK"); // "x,y" 시험 전용
            if (testClick != null)
            {
                string[] parts = testClick.Split(',');
                var once = new Timer { Interval = 1500 };
                once.Tick += (s, e) =>
                {
                    once.Stop();
                    host.SimulateClick(int.Parse(parts[0]), int.Parse(parts[1]));
                };
                once.Start();
            }
            else
            {
                connectTimer.Start();
            }

            Application.ApplicationExit += (s, e) => { host.Dispose(); wristHost.Dispose(); };
            Application.Run();
        }
    }
}
