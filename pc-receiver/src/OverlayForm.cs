using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>
    /// 다른 창 위에 항상 보이는 자막 창. 끌어서 옮기고, 오른쪽 클릭으로 닫습니다.
    /// 클릭 통과를 켜면 마우스가 뒤의 게임으로 지나갑니다.
    /// 게임 프로세스에는 손대지 않으므로, 독점 전체화면에서는 보이지 않을 수 있습니다.
    /// </summary>
    public class OverlayForm : Form
    {
        private const int GwlExStyle = -20;
        private const int WsExTopMost = 0x8;
        private const int WsExTransparent = 0x20;
        private const int WsExToolWindow = 0x80;
        private const int WsExLayered = 0x80000;
        private const int WsExNoActivate = 0x08000000;
        private static readonly IntPtr HwndTopMost = new IntPtr(-1);
        private const uint SwpNoSize = 0x1;
        private const uint SwpNoMove = 0x2;
        private const uint SwpNoActivate = 0x10;
        private const uint SwpNoOwnerZOrder = 0x200;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeSize { public int Width; public int Height; }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BlendFunction
        {
            public byte Op;
            public byte Flags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfoHeader
        {
            public int Size;
            public int Width;
            public int Height;
            public short Planes;
            public short BitCount;
            public int Compression;
            public int SizeImage;
            public int XPelsPerMeter;
            public int YPelsPerMeter;
            public int ClrUsed;
            public int ClrImportant;
        }

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr window, int index);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr window, int index, int value);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screenDc, ref NativePoint position,
            ref NativeSize size, IntPtr sourceDc, ref NativePoint source, int colorKey, ref BlendFunction blend, int flags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr window);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr window, IntPtr dc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr dc);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr dc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr dc, IntPtr handle);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr handle);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfoHeader info, uint usage,
            out IntPtr bits, IntPtr section, uint offset);

        private List<Translation> recent = new List<Translation>();
        private OverlayStyle style = new OverlayStyle();
        private readonly Timer topTimer = new Timer();
        private byte[] pixels;
        private Size pixelSize;
        private Point dragStart;
        private bool dragging;
        private int centerX;
        private int bottom;

        public event Action CloseRequested;
        public event Action<int, int> Moved;

        /// <summary>마지막으로 화면에 그리는 데 성공했는지.</summary>
        public bool LastDrawSucceeded { get; private set; }

        public OverlayForm(int? savedCenterX, int? savedBottom)
        {
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;

            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            centerX = savedCenterX ?? area.Left + area.Width / 2;
            bottom = savedBottom ?? area.Bottom - 60;
            // 저장한 위치가 지금 화면 밖이면 기본 위치로 돌립니다.
            if (!IsOnScreen(centerX, bottom - 20))
            {
                centerX = area.Left + area.Width / 2;
                bottom = area.Bottom - 60;
            }
            Width = Math.Min(area.Width - 40, Math.Max(600, area.Width * 6 / 10));

            // 게임이 창을 맨 위로 가져가도 다시 올라오게 합니다. 초점은 빼앗지 않습니다.
            topTimer.Interval = 500;
            topTimer.Tick += (s, e) => { if (style.KeepOnTop) BringAboveOthers(); };
            Redraw();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= WsExTopMost | WsExToolWindow | WsExNoActivate | WsExLayered;
                return parameters;
            }
        }

        public void Apply(List<Translation> visible, OverlayStyle newStyle)
        {
            recent = visible.Count > 2 ? visible.GetRange(visible.Count - 2, 2) : visible;
            style = newStyle;
            ApplyClickThrough();
            Redraw();
        }

        /// <summary>지금 그린 모습의 그림(투명도 포함).</summary>
        public Bitmap Snapshot()
        {
            var bitmap = new Bitmap(pixelSize.Width, pixelSize.Height, PixelFormat.Format32bppPArgb);
            BitmapData data = bitmap.LockBits(new Rectangle(Point.Empty, pixelSize),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
            bitmap.UnlockBits(data);
            return bitmap;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplyClickThrough();
            Present();
            BringAboveOthers();
            topTimer.Start();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            topTimer.Stop();
            topTimer.Dispose();
            base.OnFormClosed(e);
        }

        // 창 내용은 Present()에서 통째로 올리므로 일반 그리기는 하지 않습니다.
        protected override void OnPaintBackground(PaintEventArgs e) { }

        private void BringAboveOthers()
        {
            if (IsHandleCreated && Visible)
                SetWindowPos(Handle, HwndTopMost, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
        }

        private void ApplyClickThrough()
        {
            if (!IsHandleCreated) return;
            int current = GetWindowLong(Handle, GwlExStyle) | WsExLayered;
            current = style.ClickThrough ? current | WsExTransparent : current & ~WsExTransparent;
            SetWindowLong(Handle, GwlExStyle, current);
        }

        private static bool IsOnScreen(int x, int y)
        {
            foreach (Screen screen in Screen.AllScreens)
                if (screen.WorkingArea.Contains(x, y)) return true;
            return false;
        }

        private void Redraw()
        {
            int height;
            pixels = OverlayRenderer.Render(recent, style, Width, out height);
            pixelSize = new Size(Width, height);
            SetBounds(centerX - Width / 2, bottom - height, Width, height);
            Present();
        }

        /// <summary>그려 둔 그림을 투명도와 함께 창에 올립니다.</summary>
        private void Present()
        {
            if (!IsHandleCreated || pixels == null) return;
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memoryDc = CreateCompatibleDC(screenDc);
            IntPtr bitmap = IntPtr.Zero;
            IntPtr previous = IntPtr.Zero;
            try
            {
                var info = new BitmapInfoHeader
                {
                    Size = Marshal.SizeOf(typeof(BitmapInfoHeader)),
                    Width = pixelSize.Width,
                    Height = -pixelSize.Height, // 위에서 아래 순서
                    Planes = 1,
                    BitCount = 32
                };
                IntPtr bits;
                bitmap = CreateDIBSection(screenDc, ref info, 0, out bits, IntPtr.Zero, 0);
                if (bitmap == IntPtr.Zero) { LastDrawSucceeded = false; return; }
                Marshal.Copy(pixels, 0, bits, pixels.Length);
                previous = SelectObject(memoryDc, bitmap);

                var position = new NativePoint { X = Left, Y = Top };
                var size = new NativeSize { Width = pixelSize.Width, Height = pixelSize.Height };
                var source = new NativePoint();
                var blend = new BlendFunction { SourceConstantAlpha = 255, AlphaFormat = 1 };
                LastDrawSucceeded = UpdateLayeredWindow(
                    Handle, screenDc, ref position, ref size, memoryDc, ref source, 0, ref blend, 2);
            }
            finally
            {
                if (previous != IntPtr.Zero) SelectObject(memoryDc, previous);
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                DeleteDC(memoryDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                if (CloseRequested != null) CloseRequested();
                return;
            }
            dragging = true;
            dragStart = e.Location;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!dragging) return;
            Left += e.X - dragStart.X;
            Top += e.Y - dragStart.Y;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!dragging) return;
            dragging = false;
            centerX = Left + Width / 2;
            bottom = Top + Height;
            if (Moved != null) Moved(centerX, bottom);
        }
    }
}
