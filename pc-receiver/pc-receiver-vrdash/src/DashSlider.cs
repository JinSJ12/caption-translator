using System;
using System.Drawing;
using System.Windows.Forms;

namespace CaptionReceiverVrDash
{
    /// <summary>
    /// 대시보드 레이저 포인터로 쓰기 위한 직접 그린 슬라이더. 기본 TrackBar는 트랙을 눌러도
    /// 그 자리로 바로 안 움직이고(한 칸씩만 밀림) 레이저 포인터로는 드래그가 매끄럽지 않아서,
    /// 클릭한 자리로 바로 값이 이동하는 슬라이더를 따로 둡니다(메인 앱의 LevelSlider와 같은 방식).
    /// </summary>
    public class DashSlider : Control
    {
        public int Minimum = 0;
        public int Maximum = 100;
        private int value;

        public event EventHandler ValueChanged;

        public DashSlider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = 45;
        }

        public int Value
        {
            get { return value; }
            set
            {
                int next = Math.Max(Minimum, Math.Min(Maximum, value));
                if (next == this.value) return;
                this.value = next;
                Invalidate();
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        /// <summary>화면 갱신/서버 동기화용 — ValueChanged를 일으키지 않고 조용히 값만 맞춥니다.</summary>
        public void SetSilently(int newValue)
        {
            int next = Math.Max(Minimum, Math.Min(Maximum, newValue));
            if (next == value) return;
            value = next;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e) { SetFrom(e.X); base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) SetFrom(e.X);
            base.OnMouseMove(e);
        }

        private void SetFrom(int x)
        {
            int knob = 18;
            double ratio = (x - knob / 2.0) / Math.Max(1, Width - knob);
            Value = Minimum + (int)Math.Round(ratio * (Maximum - Minimum));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            int knob = 18;
            int trackHeight = 8;
            var track = new Rectangle(knob / 2, (Height - trackHeight) / 2, Width - knob, trackHeight);
            using (var trackBrush = new SolidBrush(DashTheme.Border))
                g.FillRectangle(trackBrush, track);
            double ratio = Maximum > Minimum ? (double)(value - Minimum) / (Maximum - Minimum) : 0;
            int filled = (int)(track.Width * ratio);
            if (filled > 0)
                using (var fillBrush = new SolidBrush(DashTheme.Accent))
                    g.FillRectangle(fillBrush, track.X, track.Y, filled, track.Height);
            int knobX = track.X + filled;
            using (var knobBrush = new SolidBrush(Color.White))
                g.FillEllipse(knobBrush, knobX - knob / 2, (Height - knob) / 2, knob, knob);
        }
    }
}
