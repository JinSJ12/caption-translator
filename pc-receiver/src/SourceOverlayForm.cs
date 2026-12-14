using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>
    /// 게임·영상 등 "소스" 번역만 따로 보여 주는, VRC 자막 오버레이와는 완전히 별도인 작은 창.
    /// 제목줄이 없어 드래그로 옮기고, 항상 위에 떠 있습니다. 테두리를 끌어 크기도 바꿀 수 있습니다.
    /// </summary>
    public class SourceOverlayForm : Form
    {
        private const int MaxLines = 30;
        private readonly List<string> lines = new List<string>();
        private readonly Label view = new Label();
        private Point dragStart;
        private bool dragging;

        public SourceOverlayForm()
        {
            Text = Lang.T("게임·영상 번역", "游戏·视频翻译", "Game/video translation");
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Theme.Back;
            Opacity = 0.92;
            ClientSize = new Size(420, 220);
            StartPosition = FormStartPosition.Manual;

            view.Dock = DockStyle.Fill;
            view.ForeColor = Theme.Text;
            view.Font = Theme.Ui(11f);
            view.Padding = new Padding(10);
            view.TextAlign = ContentAlignment.BottomLeft;
            Controls.Add(view);

            view.MouseDown += (s, e) => { dragging = true; dragStart = e.Location; };
            view.MouseMove += (s, e) =>
            {
                if (!dragging) return;
                Location = new Point(Location.X + e.X - dragStart.X, Location.Y + e.Y - dragStart.Y);
            };
            view.MouseUp += (s, e) => dragging = false;
        }

        /// <summary>한 줄을 더합니다(보통 "[소스명] 원문 → 번역"). 너무 오래된 줄은 지웁니다.</summary>
        public void AddLine(string line)
        {
            lines.Add(line);
            while (lines.Count > MaxLines) lines.RemoveAt(0);
            view.Text = string.Join(Environment.NewLine, lines);
        }

        public void ClearLines()
        {
            lines.Clear();
            view.Text = "";
        }

        /// <summary>시험용: 지금 보이는 글 전체.</summary>
        public string DisplayText { get { return view.Text; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams p = base.CreateParams;
                p.ExStyle |= 0x08; // WS_EX_TOPMOST(안전장치, TopMost 속성과 같이 둠)
                return p;
            }
        }
    }
}
