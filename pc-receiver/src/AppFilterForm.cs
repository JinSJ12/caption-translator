using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>
    /// RTSS가 붙어 있는 실행 중 프로그램을 보여주고, 원하지 않는 곳의 표시를 바로 끕니다.
    /// 끈 목록은 설정에 기억합니다.
    /// </summary>
    public class AppFilterForm : Form
    {
        private readonly Func<List<RtssApp>> apps;
        private readonly Func<IList<string>, string> apply; // 성공하면 null
        private readonly Func<string> profilesFolder;
        private readonly List<BlockedApp> blocked;
        private readonly Action changed;

        private readonly FlowLayoutPanel list = new FlowLayoutPanel();
        private readonly Label message = new Label();
        private readonly RoundButton removeChecked = new RoundButton { Primary = true };
        private readonly HashSet<string> checkedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Timer refresh = new Timer();
        private string lastKey;
        private bool busy;

        public string MessageText { get { return message.Text; } }

        public AppFilterForm(Func<List<RtssApp>> apps, Func<IList<string>, string> apply,
            Func<string> profilesFolder, List<BlockedApp> blocked, Action changed)
        {
            this.apps = apps;
            this.apply = apply;
            this.profilesFolder = profilesFolder;
            this.blocked = blocked;
            this.changed = changed;

            Text = Lang.T("표시할 앱 관리", "管理显示的应用", "Manage apps shown");
            Font = Theme.Ui(9.5f);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(Theme.Px(560), Theme.Px(620));
            MinimumSize = new Size(Theme.Px(500), Theme.Px(400));
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ShowIcon = false;
            MinimizeBox = false;
            WindowStyle.DarkTitle(this);

            var top = new Panel { Dock = DockStyle.Top, Height = Theme.Px(66) };
            top.Controls.Add(new Label
            {
                Text = Lang.T(
                    "게임이 아닌 앱은 '끄기'를 누르세요. 관리자 권한 확인 창이 뜹니다.\n" +
                    "끈 앱에서는 RTSS 표시 전체(성능 수치 포함)가 꺼지며, 설정은 기억됩니다.",
                    "非游戏应用请点“关闭”，会弹出管理员权限确认。\n" +
                    "被关闭的应用中 RTSS 的全部显示（含性能数据）都会关闭，设置会被记住。",
                    "For non-game apps, click 'Turn off'. An admin permission prompt will appear.\n" +
                    "A turned-off app has all RTSS display (including performance stats) disabled, and the setting is remembered."),
                AutoSize = true, ForeColor = Theme.Muted, Left = Theme.Px(16), Top = Theme.Px(14)
            });

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = Theme.Px(84) };
            removeChecked.Text = Lang.T("체크한 앱 한꺼번에 끄기", "一次关闭勾选的应用", "Turn off all checked apps");
            removeChecked.SetBounds(Theme.Px(14), Theme.Px(8), Theme.Px(220), Theme.Px(34));
            removeChecked.Click += (s, e) => TurnOff(checkedNames.ToList());
            message.SetBounds(Theme.Px(16), Theme.Px(50), Theme.Px(520), Theme.Px(24));
            message.ForeColor = Theme.Warning;
            bottom.Controls.Add(removeChecked);
            bottom.Controls.Add(message);

            list.Dock = DockStyle.Fill;
            list.FlowDirection = FlowDirection.TopDown;
            list.WrapContents = false;
            list.AutoScroll = true;
            list.Padding = new Padding(Theme.Px(14), 0, 0, 0);
            list.Resize += (s, e) => { lastKey = null; RefreshList(); };
            list.HandleCreated += (s, e) => WindowStyle.DarkScrollBars(list);

            Controls.Add(list);
            Controls.Add(bottom);
            Controls.Add(top);

            refresh.Interval = 2000;
            refresh.Tick += (s, e) => RefreshList();
            Shown += (s, e) => { refresh.Start(); RefreshList(); };
            FormClosed += (s, e) => refresh.Dispose();
        }

        private bool Remembered(string name)
        {
            return blocked.Any(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>목록이 달라졌을 때만 다시 만듭니다.</summary>
        public void RefreshList()
        {
            if (busy || IsDisposed) return;
            List<RtssApp> running = apps()
                .Where(a => RtssFilter.IsAppName(a.Name) && !Remembered(a.Name))
                .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.OrderByDescending(a => (long)a.Width * a.Height).First())
                .OrderByDescending(a => (long)a.Width * a.Height)
                .ThenBy(a => a.Name)
                .ToList();
            string folder = profilesFolder();

            var key = new StringBuilder(list.ClientSize.Width.ToString());
            foreach (RtssApp app in running) key.Append('|').Append(app.Name).Append(app.Width).Append(app.Height);
            foreach (BlockedApp app in blocked) key.Append('#').Append(app.Name).Append(RtssFilter.IsOff(folder, app.Name));
            if (key.ToString() == lastKey) return;
            lastKey = key.ToString();

            list.SuspendLayout();
            var old = list.Controls.Cast<Control>().ToList();
            list.Controls.Clear();
            foreach (Control control in old) control.Dispose();

            list.Controls.Add(Header(Lang.T("자막이 나올 수 있는 실행 중 앱", "可能显示字幕的运行中应用", "Running apps that can show captions")));
            if (running.Count == 0)
                list.Controls.Add(Note(Lang.T("RTSS가 붙은 앱이 없습니다. RTSS와 게임이 실행 중인지 확인하세요.",
                    "没有被 RTSS 挂接的应用。请确认 RTSS 和游戏正在运行。",
                    "No apps have RTSS attached. Check that RTSS and the game are running.")));
            foreach (RtssApp app in running)
            {
                string name = app.Name;
                string info = app.Width > 0 ? app.Width + " × " + app.Height
                    : Lang.T("화면 크기 정보 없음", "无画面尺寸信息", "No screen size info");
                list.Controls.Add(Row(name, info, Lang.T("끄기", "关闭", "Turn off"), checkedNames.Contains(name),
                    on => { if (on) checkedNames.Add(name); else checkedNames.Remove(name); },
                    () => TurnOff(new List<string> { name })));
            }

            list.Controls.Add(Header(Lang.T("꺼 둔 앱 (기억됨)", "已关闭的应用（已记住）", "Turned-off apps (remembered)")));
            if (blocked.Count == 0) list.Controls.Add(Note(Lang.T("아직 없습니다.", "暂无。", "None yet.")));
            foreach (BlockedApp app in blocked.OrderBy(b => b.Name).ToList())
            {
                BlockedApp target = app;
                bool off = RtssFilter.IsOff(folder, target.Name);
                Panel row = Row(target.Name,
                    off ? Lang.T("표시 꺼짐", "显示已关闭", "Display off") : Lang.T("RTSS 설정이 풀렸습니다", "RTSS 设置已失效", "RTSS setting was reset"),
                    Lang.T("다시 켜기", "重新开启", "Turn back on"), false, null, () => TurnOn(target));
                if (!off)
                {
                    var again = new RoundButton { Text = Lang.T("다시 끄기", "再次关闭", "Turn off again"), Primary = true };
                    again.SetBounds(row.Width - Theme.Px(200), Theme.Px(9), Theme.Px(92), Theme.Px(32));
                    again.Click += (s, e) => TurnOff(new List<string> { target.Name });
                    row.Controls.Add(again);
                    again.BringToFront();
                }
                list.Controls.Add(row);
            }
            list.ResumeLayout();
        }

        private int RowWidth { get { return Math.Max(Theme.Px(360), list.ClientSize.Width - Theme.Px(34)); } }

        private Label Header(string text)
        {
            return new Label
            {
                Text = text, Font = Theme.Ui(10.5f, true), AutoSize = true,
                Margin = new Padding(0, Theme.Px(6), 0, Theme.Px(6))
            };
        }

        private Label Note(string text)
        {
            return new Label
            {
                Text = text, ForeColor = Theme.Muted, Width = RowWidth, Height = Theme.Px(28),
                Margin = new Padding(0, 0, 0, Theme.Px(6))
            };
        }

        private Panel Row(string name, string info, string action, bool isChecked,
            Action<bool> check, Action clicked)
        {
            var row = new Panel
            {
                Width = RowWidth, Height = Theme.Px(50), BackColor = Theme.Surface,
                Margin = new Padding(0, 0, 0, Theme.Px(6))
            };
            int left = Theme.Px(12);
            if (check != null)
            {
                var box = new CheckBox { Checked = isChecked, AccessibleName = name };
                box.SetBounds(left, Theme.Px(15), Theme.Px(20), Theme.Px(20));
                box.CheckedChanged += (s, e) => check(box.Checked);
                row.Controls.Add(box);
                left += Theme.Px(30);
            }
            var title = new Label
            {
                Text = name, Font = Theme.Ui(10f, true), AutoEllipsis = true, UseMnemonic = false
            };
            title.SetBounds(left, Theme.Px(5), row.Width - left - Theme.Px(210), Theme.Px(21));
            var detail = new Label { Text = info, ForeColor = Theme.Muted, Font = Theme.Ui(8.5f) };
            detail.SetBounds(left, Theme.Px(27), row.Width - left - Theme.Px(210), Theme.Px(19));
            var button = new RoundButton { Text = action };
            button.SetBounds(row.Width - Theme.Px(100), Theme.Px(9), Theme.Px(92), Theme.Px(32));
            button.Click += (s, e) => clicked();
            row.Controls.Add(title);
            row.Controls.Add(detail);
            row.Controls.Add(button);
            return row;
        }

        public void TurnOff(List<string> names)
        {
            if (names.Count == 0)
            {
                message.Text = Lang.T("끌 앱을 체크하세요", "请勾选要关闭的应用", "Check an app to turn off");
                return;
            }
            string folder = profilesFolder();
            var added = names.Select(name => new BlockedApp
            {
                Name = name,
                // 이미 기억한 앱은 처음 정보를 유지합니다.
                CreatedProfile = blocked.Where(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase))
                    .Select(b => (bool?)b.CreatedProfile).FirstOrDefault() ?? !RtssFilter.HasProfile(folder, name)
            }).ToList();

            Run(added.Select(a => RtssFilter.Off(a.Name)).ToList(), () =>
            {
                foreach (BlockedApp app in added)
                {
                    blocked.RemoveAll(b => string.Equals(b.Name, app.Name, StringComparison.OrdinalIgnoreCase));
                    blocked.Add(app);
                    checkedNames.Remove(app.Name);
                }
            });
        }

        public void TurnOn(BlockedApp app)
        {
            // 설정이 이미 풀려 있으면 RTSS를 바꾸지 않고 목록에서만 지웁니다.
            if (!RtssFilter.IsOff(profilesFolder(), app.Name))
            {
                blocked.Remove(app);
                changed();
                lastKey = null;
                RefreshList();
                return;
            }
            Run(new List<string> { RtssFilter.On(app) }, () => blocked.Remove(app));
        }

        private void Run(IList<string> requests, Action succeeded)
        {
            if (busy) return;
            busy = true;
            list.Enabled = false;
            removeChecked.Enabled = false;
            message.Text = Lang.T("RTSS 설정을 바꾸는 중", "正在修改 RTSS 设置", "Changing RTSS settings");
            Task.Factory.StartNew(() => apply(requests)).ContinueWith(task =>
            {
                string problem = task.IsFaulted
                    ? Lang.T("RTSS 설정을 바꾸지 못했습니다", "无法修改 RTSS 设置", "Couldn't change RTSS settings")
                    : task.Result;
                // 화면은 반드시 화면 스레드에서 고칩니다.
                try { BeginInvoke(new Action(() => Finished(problem, succeeded))); }
                catch (InvalidOperationException) { } // 앱이 종료되는 중
            });
        }

        private void Finished(string problem, Action succeeded)
        {
            busy = false;
            if (problem == null)
            {
                succeeded();
                changed();
            }
            list.Enabled = true;
            removeChecked.Enabled = true;
            message.Text = problem ?? Lang.T("적용했습니다", "已应用", "Applied");
            lastKey = null;
            RefreshList();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // 바꾸는 중에는 결과를 기억할 수 있게 창을 유지합니다. (최대 30초)
            if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            base.OnFormClosing(e);
        }
    }
}
