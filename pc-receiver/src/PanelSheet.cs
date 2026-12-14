using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>
    /// 환경설정·마이크 설정 같은 화면을 별도 Windows 창으로 띄우는 대신, 메인 창 안에서
    /// 반투명 배경 + 가운데 카드로 보여줍니다("창 위에 창"이 쌓이는 문제를 없애려는 용도).
    /// MainForm의 Controls에 가장 마지막에 추가해 항상 맨 위에 그려지게 합니다.
    /// </summary>
    public class PanelSheet : Panel
    {
        private readonly Panel card = new Panel { BackColor = Theme.Surface };
        private readonly Label titleLabel = new Label { Font = Theme.Ui(11f, true), ForeColor = Theme.Text, AutoSize = true };
        private readonly RoundButton closeButton = new RoundButton { Ghost = true, Text = "×" };
        private Control content;
        private Control headerAccessory;
        private Action onClosed;
        private Size? fixedContentArea;

        public bool IsOpen { get { return Visible; } }

        public PanelSheet()
        {
            Visible = false;
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);

            closeButton.Click += (s, e) => Close();
            card.Controls.Add(titleLabel);
            card.Controls.Add(closeButton);
            Controls.Add(card);

            // 카드 바깥(반투명 배경)을 누르면 닫습니다. 카드 자신을 누른 건 card가 먼저 받으므로
            // 여기로 올라오지 않습니다.
            MouseDown += (s, e) => Close();
            Resize += (s, e) => LayoutCard();
        }

        /// <summary>titleText를 카드 제목으로, contentControl을 카드 안의 내용으로 보여줍니다.
        /// 이미 열려 있던 내용이 있으면 먼저 그 내용의 닫기 콜백까지 정상적으로 부르고 지웁니다
        /// (환경설정에서 "마이크 설정"으로 바로 넘어갈 때처럼 — 그래야 메인 창이 들고 있는
        /// "지금 환경설정이 열려 있다" 같은 참조가 같이 정리됩니다).
        /// contentArea를 주면 내용이 그보다 작아도 카드를 그 크기로 맞춥니다(환경설정↔마이크
        /// 설정처럼 서로 넘나드는 화면들끼리 카드 크기가 계속 바뀌어 보이지 않게 하는 용도).</summary>
        /// <summary>headerAccessory: 제목 옆에 둘 작은 상태 표시 등(VRC Guard 참고). 안 주면 생략됩니다.</summary>
        public void Open(string titleText, Control contentControl, Action onClose = null, Size? contentArea = null,
            Control headerAccessory = null)
        {
            CloseContent();
            content = contentControl;
            this.headerAccessory = headerAccessory;
            onClosed = onClose;
            fixedContentArea = contentArea;
            titleLabel.Text = titleText;
            card.Controls.Add(content);
            content.BringToFront();
            if (headerAccessory != null) card.Controls.Add(headerAccessory);
            Visible = true;
            BringToFront();
            LayoutCard();
            content.Focus();
        }

        public void Close()
        {
            if (!Visible) return;
            Visible = false;
            CloseContent();
        }

        private void CloseContent()
        {
            Control closedContent = content;
            content = null;
            if (closedContent != null)
            {
                card.Controls.Remove(closedContent);
                closedContent.Dispose();
            }
            Control closedAccessory = headerAccessory;
            headerAccessory = null;
            if (closedAccessory != null)
            {
                card.Controls.Remove(closedAccessory);
                closedAccessory.Dispose();
            }
            Action callback = onClosed;
            onClosed = null;
            if (callback != null) callback();
        }

        private void LayoutCard()
        {
            if (content == null) return;
            int header = Theme.Px(52);
            int pad = Theme.Px(16);
            content.Location = new Point(pad, header);
            int areaWidth = Math.Max(content.Width, fixedContentArea.HasValue ? fixedContentArea.Value.Width : 0);
            int areaHeight = Math.Max(content.Height, fixedContentArea.HasValue ? fixedContentArea.Value.Height : 0);
            int cardWidth = areaWidth + pad * 2;
            int cardHeight = areaHeight + header + pad;
            card.SetBounds(Math.Max(0, (Width - cardWidth) / 2), Math.Max(0, (Height - cardHeight) / 2),
                cardWidth, cardHeight);
            titleLabel.Location = new Point(Theme.Px(16), (header - titleLabel.Height) / 2);
            closeButton.SetBounds(cardWidth - Theme.Px(44), (header - Theme.Px(28)) / 2, Theme.Px(34), Theme.Px(28));
            if (headerAccessory != null)
                headerAccessory.Location = new Point(
                    titleLabel.Right + Theme.Px(14), (header - headerAccessory.Height) / 2);
            // 예전엔 테두리 선만 둥글게 그리고 실제 칸은 네모라서, 어둡힌 배경 위에서 네 모서리가
            // 살짝 각지게 비쳐 보였습니다. Region으로 칸 자체를 둥글게 잘라내 실제로 둥글게 합니다.
            using (GraphicsPath path = Theme.Rounded(new Rectangle(0, 0, cardWidth, cardHeight), Theme.Px(16)))
                card.Region = new Region(path);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // 메인 창 전체를 옅게 어둡혀 지금 보고 있는 게 오버레이라는 걸 알립니다.
            using (var backdrop = new SolidBrush(Color.FromArgb(150, Theme.Back)))
                e.Graphics.FillRectangle(backdrop, ClientRectangle);
            // 카드 그림자는 카드 자신의 Region 밖(카드 바깥쪽)에 그려져야 하므로, 카드를 담고 있는
            // 이 부모 쪽에서 미리 그립니다.
            if (content != null) Theme.Shadow(e.Graphics, card.Bounds, Theme.Px(16));
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // 기본 배경칠을 생략해, 위 OnPaint의 반투명 칠만 보이게 합니다(아래 메인 화면이 비쳐 보임).
        }
    }
}
