using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Valve.VR;

namespace CaptionReceiverVrDash
{
    /// <summary>
    /// 대시보드를 열지 않아도 항상 보이는, 손목(컨트롤러)에 붙는 작은 설정 패널입니다.
    /// VrOverlayHost(대시보드 탭)와 달리 CreateOverlay로 "보통 오버레이"를 만들어
    /// SetOverlayTransformTrackedDeviceRelative로 컨트롤러에 붙입니다. 레이저 포인터로 누르면
    /// 대시보드 때와 똑같은 종류의 VREvent_MouseButtonDown/Up이 와서, 자식 창에 윈도우 메시지로
    /// 그대로 전달하는 방식은 VrOverlayHost와 동일합니다(복붙 — 대시보드 쪽 코드는 손대지 않음).
    /// </summary>
    public sealed class WristOverlayHost : IDisposable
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

        // 손목에 붙는 위치/기울기(컨트롤러 로컬 좌표, 미터/도). 헤드셋으로 직접 보면서 맞춰야
        // 하는 값이라 시험용 기본값입니다 — 위치가 어긋나 보이면 이 세 숫자를 조정해서 다시
        // 빌드해 보세요(x: 좌우, y: 위아래, z: 손 앞뒤, tiltDeg: 패널이 눕는 정도).
        private const float OffsetX = 0f;
        private const float OffsetY = 0.035f;
        private const float OffsetZ = -0.06f;
        private const float TiltDeg = 70f;
        private const float WidthMeters = 0.16f;

        private readonly Form panel;
        private readonly int width;
        private readonly int height;
        private ulong handle;
        private uint attachedDevice = uint.MaxValue;
        private Thread eventThread;
        private volatile bool running;
        private Bitmap frame;
        private IntPtr capturedChild = IntPtr.Zero;

        public event Action<string> StatusChanged;

        public WristOverlayHost(Form panel)
        {
            this.panel = panel;
            width = panel.Width;
            height = panel.Height;
            frame = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        }

        /// <summary>오버레이를 만들고 켭니다(컨트롤러를 찾을 때까지는 안 보여 줌). 성공하면 null, 아니면 이유.</summary>
        public string Connect()
        {
            if (!VrOverlayHost.SteamVrRunning()) return "SteamVR이 켜져 있지 않습니다";
            if (VrOverlayHost.FindOpenVrDll() == null) return "SteamVR이 설치되어 있지 않습니다";

            EVRInitError error = EVRInitError.None;
            OpenVR.Init(ref error, EVRApplicationType.VRApplication_Background);
            if (error != EVRInitError.None) return "SteamVR 연결 실패: " + error;

            EVROverlayError overlayError = OpenVR.Overlay.CreateOverlay(
                "captionreceiver.wrist", "자막 손목 패널", ref handle);
            if (overlayError != EVROverlayError.None)
            {
                OpenVR.Shutdown();
                return "손목 패널 생성 실패: " + overlayError;
            }

            OpenVR.Overlay.SetOverlayInputMethod(handle, VROverlayInputMethod.Mouse);
            OpenVR.Overlay.SetOverlayFlag(handle, VROverlayFlags.MakeOverlaysInteractiveIfVisible, true);
            OpenVR.Overlay.SetOverlayFlag(handle, VROverlayFlags.SortWithNonSceneOverlays, true);
            OpenVR.Overlay.SetOverlayWidthInMeters(handle, WidthMeters);
            var mouseScale = new HmdVector2_t { v0 = width, v1 = height };
            OpenVR.Overlay.SetOverlayMouseScale(handle, ref mouseScale);

            running = true;
            eventThread = new Thread(EventLoop) { IsBackground = true, Name = "wrist-events" };
            eventThread.Start();
            Report("컨트롤러를 찾는 중...");
            return null;
        }

        /// <summary>왼손 컨트롤러를 찾아 거기에 붙입니다(없으면 오른손). 못 찾으면 false.</summary>
        public bool TryAttach()
        {
            if (handle == 0) return false;
            uint left = uint.MaxValue, right = uint.MaxValue;
            for (uint i = 0; i < OpenVR.k_unMaxTrackedDeviceCount; i++)
            {
                if (OpenVR.System.GetTrackedDeviceClass(i) != ETrackedDeviceClass.Controller) continue;
                ETrackedControllerRole role = OpenVR.System.GetControllerRoleForTrackedDeviceIndex(i);
                if (role == ETrackedControllerRole.LeftHand) left = i;
                else if (role == ETrackedControllerRole.RightHand) right = i;
            }
            uint chosen = left != uint.MaxValue ? left : right;
            if (chosen == uint.MaxValue) return false;
            if (chosen == attachedDevice) return true;

            double rad = TiltDeg * Math.PI / 180.0;
            float c = (float)Math.Cos(rad), s = (float)Math.Sin(rad);
            // 컨트롤러 로컬 좌표를 OffsetX/Y/Z만큼 옮기고 X축으로 TiltDeg만큼 기울인 변환.
            var transform = new HmdMatrix34_t
            {
                m0 = 1, m1 = 0, m2 = 0, m3 = OffsetX,
                m4 = 0, m5 = c, m6 = -s, m7 = OffsetY,
                m8 = 0, m9 = s, m10 = c, m11 = OffsetZ,
            };
            OpenVR.Overlay.SetOverlayTransformTrackedDeviceRelative(handle, chosen, ref transform);
            attachedDevice = chosen;
            OpenVR.Overlay.ShowOverlay(handle);
            Report((chosen == left ? "왼손" : "오른손") + " 컨트롤러에 붙음");
            return true;
        }

        /// <summary>패널을 다시 그려 오버레이 텍스처로 올립니다. 바뀔 때만 부르면 됩니다.</summary>
        public void Refresh()
        {
            if (handle == 0) return;
            try
            {
                panel.Invoke(new Action(() =>
                {
                    panel.DrawToBitmap(frame, new Rectangle(0, 0, width, height));
                }));
                BitmapData locked = frame.LockBits(new Rectangle(0, 0, width, height),
                    ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try { OpenVR.Overlay.SetOverlayRaw(handle, locked.Scan0, (uint)width, (uint)height, 4); }
                finally { frame.UnlockBits(locked); }
            }
            catch (Exception) { /* 종료 중이면 무시 */ }
        }

        private void EventLoop()
        {
            var vrEvent = new VREvent_t();
            uint size = (uint)Marshal.SizeOf(typeof(VREvent_t));
            while (running)
            {
                try
                {
                    while (OpenVR.Overlay.PollNextOverlayEvent(handle, ref vrEvent, size))
                        Handle(vrEvent);
                }
                catch (Exception) { }
                Thread.Sleep(16);
            }
        }

        // VrOverlayHost.Handle()와 같은 방식: 클릭 지점의 자식 창을 찾아 윈도우 메시지로 전달합니다.
        private void Handle(VREvent_t vrEvent)
        {
            int x = (int)vrEvent.data.mouse.x;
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

        private void Report(string status)
        {
            if (StatusChanged != null) StatusChanged(status);
        }

        public void Dispose()
        {
            running = false;
            if (eventThread != null && eventThread.IsAlive) eventThread.Join(500);
            if (handle != 0) OpenVR.Overlay.DestroyOverlay(handle);
            handle = 0;
            OpenVR.Shutdown();
            if (frame != null) frame.Dispose();
        }
    }
}
