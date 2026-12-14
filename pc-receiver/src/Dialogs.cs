using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>Windows 창 테두리를 앱 색에 맞춥니다. 지원하지 않는 Windows에서는 아무 일도 하지 않습니다.</summary>
    public static class WindowStyle
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr window, string appName, string idList);

        [DllImport("user32.dll")]
        private static extern bool ShowScrollBar(IntPtr window, int bar, bool show);

        private const int SbVert = 1;

        private const int UseDarkMode = 20;
        private const int CornerPreference = 33;
        private const int BorderColor = 34;

        /// <summary>스크롤 막대를 어두운 색으로 보이게 합니다. 창이 만들어진 뒤에 부릅니다.</summary>
        public static void DarkScrollBars(Control control)
        {
            SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
        }

        /// <summary>
        /// Windows 기본 스크롤 막대는 두껍고 밝아서 어두운 테마와 잘 안 어울립니다. 마우스 휠
        /// 스크롤은 그대로 되니, 막대만 안 보이게 합니다(창이 만들어진 뒤에 부릅니다).
        /// </summary>
        public static void HideScrollBar(Control control)
        {
            ShowScrollBar(control.Handle, SbVert, false);
        }

        public static void DarkTitle(Form form)
        {
            form.HandleCreated += (s, e) => Set(form.Handle, UseDarkMode, 1);
        }

        /// <summary>제목 줄이 없는 창의 모서리를 둥글게 하고 테두리 색을 맞춥니다.</summary>
        public static void Rounded(Form form)
        {
            form.HandleCreated += (s, e) =>
            {
                Set(form.Handle, CornerPreference, 2);
                Set(form.Handle, BorderColor, ColorTranslator.ToWin32(Theme.Border));
            };
        }

        private static void Set(IntPtr window, int attribute, int value)
        {
            try { DwmSetWindowAttribute(window, attribute, ref value, 4); }
            catch (DllNotFoundException) { }
        }
    }

    /// <summary>앱과 같은 모양의 확인 창.</summary>
    public class ThemedDialog : Form
    {
        public ThemedDialog(string title, string message, string accept, string cancel)
        {
            Text = title;
            Font = Theme.Ui(9.5f);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            WindowStyle.DarkTitle(this);

            int width = Theme.Px(460);
            var heading = new Label { Text = title, Font = Theme.Ui(12f, true), AutoSize = true };
            heading.Location = new Point(Theme.Px(20), Theme.Px(18));
            var body = new Label { Text = message, ForeColor = Theme.Text, UseMnemonic = false };
            Size needed = TextRenderer.MeasureText(message, Font, new Size(width - Theme.Px(40), 4000),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
            body.SetBounds(Theme.Px(20), Theme.Px(54), width - Theme.Px(40), needed.Height + Theme.Px(8));

            int top = body.Bottom + Theme.Px(16);
            var yes = new RoundButton { Text = accept, Primary = true, DialogResult = DialogResult.OK };
            var no = new RoundButton { Text = cancel, DialogResult = DialogResult.Cancel };
            yes.SetBounds(width - Theme.Px(150), top, Theme.Px(130), Theme.Px(36));
            no.SetBounds(width - Theme.Px(288), top, Theme.Px(130), Theme.Px(36));

            ClientSize = new Size(width, top + Theme.Px(54));
            Controls.Add(heading);
            Controls.Add(body);
            Controls.Add(yes);
            Controls.Add(no);
            CancelButton = no;
            // 실수로 Enter를 눌러 동의하지 않도록 취소에 초점을 둡니다.
            Shown += (s, e) => no.Focus();
        }

        public static bool Confirm(IWin32Window owner, string title, string message, string accept, string cancel)
        {
            using (var dialog = new ThemedDialog(title, message, accept, cancel))
                return dialog.ShowDialog(owner) == DialogResult.OK;
        }
    }
}
