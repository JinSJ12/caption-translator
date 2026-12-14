using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Valve.VR;

namespace CaptionReceiverVrDash
{
    /// <summary>
    /// SteamVR 대시보드에 이 앱의 설정 패널(DashPanelForm)을 띄웁니다.
    /// 패널을 비트맵으로 그려 SetOverlayRaw로 올리고, 대시보드에서 오는 마우스 이벤트를
    /// 그 창(숨겨 둔 Form)에 그대로 전달해(윈도우 메시지) 진짜 버튼처럼 동작하게 합니다.
    /// </summary>
    public sealed class VrOverlayHost : IDisposable
    {
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [DllImport("user32.dll")]
        private static extern IntPtr ChildWindowFromPointEx(IntPtr hWndParent, POINT pt, uint flags);

        [DllImport("user32.dll")]
        private static extern int MapWindowPoints(IntPtr hWndFrom, IntPtr hWndTo, ref POINT points, uint count);

        private const uint CWP_SKIPINVISIBLE = 0x0001;
        private const uint CWP_SKIPDISABLED = 0x0002;

        private const uint WM_MOUSEMOVE = 0x0200;
        private const uint WM_LBUTTONDOWN = 0x0201;
        private const uint WM_LBUTTONUP = 0x0202;
        private const uint MK_LBUTTON = 0x0001;

        private readonly Form panel;
        private readonly int width;
        private readonly int height;
        private ulong mainHandle;
        private ulong thumbHandle;
        private Thread eventThread;
        private volatile bool running;
        private Bitmap frame;

        public event Action<string> StatusChanged;

        public VrOverlayHost(Form panel)
        {
            this.panel = panel;
            width = panel.Width;
            height = panel.Height;
            frame = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        }

        /// <summary>설치된 SteamVR의 openvr_api.dll 위치. 없으면 null. (메인 앱 OpenVr.cs와 같은 방식)</summary>
        public static string FindOpenVrDll()
        {
            try
            {
                string list = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "openvr", "openvrpaths.vrpath");
                if (!File.Exists(list)) return null;
                var data = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(list))
                    as System.Collections.Generic.IDictionary<string, object>;
                object runtimes;
                if (data == null || !data.TryGetValue("runtime", out runtimes) || !(runtimes is object[])) return null;
                foreach (object runtime in (object[])runtimes)
                {
                    string file = Path.Combine(runtime as string ?? "", "bin",
                        IntPtr.Size == 8 ? "win64" : "win32", "openvr_api.dll");
                    if (File.Exists(file)) return file;
                }
            }
            catch (Exception) { /* 설치 안 된 것으로 봅니다 */ }
            return null;
        }

        public static bool SteamVrRunning()
        {
            Process[] found = Process.GetProcessesByName("vrserver");
            foreach (Process process in found) process.Dispose();
            return found.Length > 0;
        }

        /// <summary>연결하고 대시보드 탭을 만듭니다. 성공하면 null, 아니면 이유.</summary>
        public string Connect()
        {
            if (!SteamVrRunning()) return "SteamVR이 켜져 있지 않습니다";

            // openvr_api.dll은 exe 옆(lib에서 복사해 둔 것)을 그대로 쓰되, SteamVR 쪽이 설치돼
            // 있는지는 openvrpaths.vrpath로 먼저 확인합니다(설치 확인용, 로드는 같은 폴더 dll로 함).
            if (FindOpenVrDll() == null) return "SteamVR이 설치되어 있지 않습니다";

            EVRInitError error = EVRInitError.None;
            OpenVR.Init(ref error, EVRApplicationType.VRApplication_Background);
            if (error != EVRInitError.None) return "SteamVR 연결 실패: " + error;

            EVROverlayError overlayError = OpenVR.Overlay.CreateDashboardOverlay(
                "captionreceiver.vrdash", "자막 설정", ref mainHandle, ref thumbHandle);
            if (overlayError != EVROverlayError.None)
            {
                OpenVR.Shutdown();
                return "대시보드 패널 생성 실패: " + overlayError;
            }

            OpenVR.Overlay.SetOverlayInputMethod(mainHandle, VROverlayInputMethod.Mouse);
            OpenVR.Overlay.SetOverlayWidthInMeters(mainHandle, 1.4f);
            var mouseScale = new HmdVector2_t { v0 = width, v1 = height };
            OpenVR.Overlay.SetOverlayMouseScale(mainHandle, ref mouseScale);

            DrawThumbnail();
            running = true;
            eventThread = new Thread(EventLoop) { IsBackground = true, Name = "vrdash-events" };
            eventThread.Start();
            return null;
        }

        private void DrawThumbnail()
        {
            using (var icon = new Bitmap(256, 256, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(icon))
                {
                    g.Clear(Color.FromArgb(255, 30, 30, 36));
                    using (var font = new Font("맑은 고딕", 90, FontStyle.Bold))
                    using (var brush = new SolidBrush(Color.White))
                        g.DrawString("자", font, brush, new RectangleF(0, 40, 256, 256),
                            new StringFormat { Alignment = StringAlignment.Center });
                }
                SendRaw(thumbHandle, icon);
            }
        }

        /// <summary>패널을 다시 그려 대시보드 텍스처로 올립니다. 바뀔 때만 부르면 됩니다.</summary>
        public void Refresh()
        {
            if (mainHandle == 0) return;
            try
            {
                panel.Invoke(new Action(() =>
                {
                    panel.DrawToBitmap(frame, new Rectangle(0, 0, width, height));
                }));
                SendRaw(mainHandle, frame);
            }
            catch (Exception) { /* 종료 중이면 무시 */ }
        }

        private void SendRaw(ulong handle, Bitmap bitmap)
        {
            BitmapData locked = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                OpenVR.Overlay.SetOverlayRaw(handle, locked.Scan0, (uint)bitmap.Width, (uint)bitmap.Height, 4);
            }
            finally { bitmap.UnlockBits(locked); }
        }

        private void EventLoop()
        {
            var vrEvent = new VREvent_t();
            uint size = (uint)Marshal.SizeOf(typeof(VREvent_t));
            Report("대시보드에 연결됨");
            while (running)
            {
                try
                {
                    while (OpenVR.Overlay.PollNextOverlayEvent(mainHandle, ref vrEvent, size))
                        Handle(vrEvent);
                }
                catch (Exception) { }
                Thread.Sleep(16); // 대략 60Hz로 확인. 설정 패널이라 빠른 반응이 필요 없습니다.
            }
        }

        // WinForms의 TrackBar/CheckBox/Button은 Form의 자식일 뿐 각자 자기 HWND를 따로 가지고 있어서,
        // Form의 핸들에 그냥 메시지를 보내면 그 안의 컨트롤에는 전달되지 않습니다. 클릭한 지점 아래에
        // 실제로 있는 자식 창을 찾아(ChildWindowFromPointEx) 그 창의 좌표계로 바꿔 보내야 합니다.
        // 버튼을 누르고 있는 동안은(드래그 중) 처음 누른 자식 창에 계속 보냅니다(마우스 캡처와 같은 동작).
        private IntPtr capturedChild = IntPtr.Zero;

        private void Handle(VREvent_t vrEvent)
        {
            int x = (int)vrEvent.data.mouse.x;
            // OpenVR 마우스 y는 아래가 0(수학 좌표). 창 좌표(위가 0)로 뒤집습니다.
            int y = height - (int)vrEvent.data.mouse.y;
            var formPoint = new POINT { X = x, Y = y };

            EVREventType type = (EVREventType)vrEvent.eventType;
            IntPtr target = capturedChild != IntPtr.Zero ? capturedChild
                : ChildWindowFromPointEx(panel.Handle, formPoint, CWP_SKIPINVISIBLE | CWP_SKIPDISABLED);
            if (target == IntPtr.Zero) target = panel.Handle;

            POINT childPoint = formPoint;
            if (target != panel.Handle) MapWindowPoints(panel.Handle, target, ref childPoint, 1);
            IntPtr lParam = (IntPtr)((childPoint.Y << 16) | (childPoint.X & 0xFFFF));

            switch (type)
            {
                case EVREventType.VREvent_MouseMove:
                    PostMessage(target, WM_MOUSEMOVE, (IntPtr)(capturedChild != IntPtr.Zero ? MK_LBUTTON : 0), lParam);
                    break;
                case EVREventType.VREvent_MouseButtonDown:
                    capturedChild = target;
                    PostMessage(target, WM_LBUTTONDOWN, (IntPtr)MK_LBUTTON, lParam);
                    break;
                case EVREventType.VREvent_MouseButtonUp:
                    PostMessage(target, WM_LBUTTONUP, (IntPtr)0, lParam);
                    capturedChild = IntPtr.Zero;
                    break;
            }
        }

        /// <summary>시험 전용: 실제 헤드셋 없이 자식 창 전달 로직만 확인할 때 씁니다.</summary>
        public void SimulateClick(int x, int y)
        {
            var down = new VREvent_t { eventType = (uint)EVREventType.VREvent_MouseButtonDown };
            down.data.mouse.x = x; down.data.mouse.y = height - y;
            Handle(down);
            var up = new VREvent_t { eventType = (uint)EVREventType.VREvent_MouseButtonUp };
            up.data.mouse.x = x; up.data.mouse.y = height - y;
            Handle(up);
        }

        private void Report(string status)
        {
            if (StatusChanged != null) StatusChanged(status);
        }

        public void Dispose()
        {
            running = false;
            if (eventThread != null && eventThread.IsAlive) eventThread.Join(500);
            if (mainHandle != 0) OpenVR.Overlay.DestroyOverlay(mainHandle);
            mainHandle = 0;
            OpenVR.Shutdown();
            if (frame != null) frame.Dispose();
        }
    }
}
