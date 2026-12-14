using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>RTSS가 그리고 있는 게임 화면.</summary>
    public class RtssGame
    {
        public int Width;
        public int Height;
        public int Zoom; // RTSS 확대 배율
    }

    /// <summary>RTSS가 붙어 있는 프로그램 하나.</summary>
    public class RtssApp
    {
        public string Name;
        public int Width;
        public int Height;
    }

    public static class RtssPlacement
    {
        public const double DefaultX = 0.5;  // 가로 가운데
        public const double DefaultY = 0.88; // 자막 아래 끝이 화면 높이의 88% (아래에서 조금 띄움)

        /// <summary>
        /// 화면 비율 위치(가운데 x, 아래 끝 y)를 RTSS 위치 명령으로 바꿉니다.
        /// RTSS의 좌표는 확대 배율로 나눈 값이며, 그림이 화면 밖으로 나가지 않게 맞춥니다.
        /// </summary>
        public static string Tag(RtssGame game, Size image, double centerX, double bottomY)
        {
            int width = game.Width / game.Zoom;
            int height = game.Height / game.Zoom;
            int x = (int)Math.Round(width * centerX - image.Width / 2.0);
            int y = (int)Math.Round(height * bottomY - image.Height);
            x = Math.Max(0, Math.Min(width - image.Width, x));
            y = Math.Max(0, Math.Min(height - image.Height, y));
            return string.Format(CultureInfo.InvariantCulture, "<P={0},{1}>", Math.Max(0, x), Math.Max(0, y));
        }
    }

    /// <summary>작은 화면 모양에서 자막 상자를 끌어 위치를 정합니다.</summary>
    public class PositionPad : Control
    {
        private double x = RtssPlacement.DefaultX;
        private double y = RtssPlacement.DefaultY;
        private double boxWidth = 0.3;
        private double boxHeight = 0.17;

        /// <summary>사용자가 위치를 바꿨을 때.</summary>
        public event Action Moved;

        public PositionPad()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Height = Theme.Px(108);
            Cursor = Cursors.SizeAll;
        }

        public double CenterX { get { return x; } }
        public double BottomY { get { return y; } }

        public void SetPosition(double centerX, double bottomY)
        {
            x = Math.Max(0, Math.Min(1, centerX));
            y = Math.Max(0, Math.Min(1, bottomY));
            Invalidate();
        }

        private double screenRatio = 16.0 / 9.0;

        /// <summary>게임 화면의 비율과, 화면에서 자막이 차지하는 크기(0~1).</summary>
        public void SetScreen(double ratio, double width, double height)
        {
            screenRatio = ratio;
            boxWidth = Math.Max(0.05, Math.Min(1, width));
            boxHeight = Math.Max(0.05, Math.Min(1, height));
            Invalidate();
        }

        private Rectangle ScreenArea()
        {
            int width = Width - 1;
            int height = (int)(width / screenRatio);
            if (height > Height - 1)
            {
                height = Height - 1;
                width = (int)(height * screenRatio);
            }
            return new Rectangle((Width - width) / 2, (Height - height) / 2, width, height);
        }

        private Rectangle Box(Rectangle screen)
        {
            int width = Math.Max(Theme.Px(24), (int)(screen.Width * boxWidth));
            int height = Math.Max(Theme.Px(10), (int)(screen.Height * boxHeight));
            int left = screen.X + (int)(screen.Width * x) - width / 2;
            int top = screen.Y + (int)(screen.Height * y) - height;
            left = Math.Max(screen.X, Math.Min(screen.Right - width, left));
            top = Math.Max(screen.Y, Math.Min(screen.Bottom - height, top));
            return new Rectangle(left, top, width, height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Behind(this));
            Rectangle screen = ScreenArea();
            Theme.Fill(g, screen, Theme.Px(6), Theme.Back);
            using (var pen = new Pen(Focused ? Theme.Accent : Theme.Border))
            using (var path = Theme.Rounded(screen, Theme.Px(6)))
                g.DrawPath(pen, path);
            Rectangle box = Box(screen);
            Theme.Fill(g, box, Theme.Px(4), Theme.Accent);
            using (Font font = Theme.Ui(7.5f, true))
                TextRenderer.DrawText(g, Lang.T("자막", "字幕", "Caption"), font, box, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private void MoveTo(Point point)
        {
            Rectangle screen = ScreenArea();
            Rectangle box = Box(screen);
            double halfWidth = box.Width / 2.0 / screen.Width;
            double height = (double)box.Height / screen.Height;
            double newX = (double)(point.X - screen.X) / screen.Width;
            double newY = (double)(point.Y - screen.Y) / screen.Height + height / 2;
            // 가운데 근처에서는 정확히 가운데에 붙습니다.
            if (Math.Abs(newX - 0.5) < 0.025) newX = 0.5;
            SetPosition(Math.Max(halfWidth, Math.Min(1 - halfWidth, newX)), Math.Max(height, Math.Min(1, newY)));
            if (Moved != null) Moved();
        }

        /// <summary>방향키 한 번만큼 옮깁니다.</summary>
        public void Nudge(int stepX, int stepY)
        {
            SetPosition(x + stepX * 0.02, Math.Max(boxHeight, y + stepY * 0.02));
            if (Moved != null) Moved();
        }

        public void Reset()
        {
            SetPosition(RtssPlacement.DefaultX, RtssPlacement.DefaultY);
            if (Moved != null) Moved();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left) MoveTo(e.Location);
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) MoveTo(e.Location);
            base.OnMouseMove(e);
        }

        protected override bool IsInputKey(Keys key)
        {
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || base.IsInputKey(key);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) Nudge(-1, 0);
            else if (e.KeyCode == Keys.Right) Nudge(1, 0);
            else if (e.KeyCode == Keys.Up) Nudge(0, -1);
            else if (e.KeyCode == Keys.Down) Nudge(0, 1);
            base.OnKeyDown(e);
        }

        protected override void OnEnter(EventArgs e) { Invalidate(); base.OnEnter(e); }
        protected override void OnLeave(EventArgs e) { Invalidate(); base.OnLeave(e); }
    }
}
