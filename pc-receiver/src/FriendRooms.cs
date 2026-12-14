using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace CaptionReceiver
{
    /// <summary>나에게 입장을 허용한 친구의 지금 VRChat 방.</summary>
    public class FriendRoom
    {
        public string Name;
        public string World;
        public string Location;

        // 실행 링크에 그대로 넣으므로 VRChat 방 주소에 쓰이는 글자만 받습니다.
        private static readonly Regex Safe = new Regex(
            @"^wrld_[0-9a-fA-F\-]{1,60}:[A-Za-z0-9_~().:\-]{1,300}\z");

        public static bool IsLocation(string location)
        {
            return location != null && Safe.IsMatch(location);
        }

        /// <summary>VRChat의 실행 링크. 로그인 정보 없이 VRChat이 직접 방에 들어갑니다.</summary>
        public string LaunchUrl
        {
            get { return "vrchat://launch?ref=vrchat.com&id=" + Location; }
        }

        /// <summary>
        /// VRChat 공식 웹의 방 페이지. Invite Me와 직접 참가 모두 VRChat의 방 권한을 따릅니다.
        /// </summary>
        public string InvitePageUrl
        {
            get
            {
                int split = Location.IndexOf(':');
                return "https://vrchat.com/home/launch?worldId=" + Uri.EscapeDataString(Location.Substring(0, split)) +
                    "&instanceId=" + Uri.EscapeDataString(Location.Substring(split + 1));
            }
        }

        /// <summary>초대가 있어야 들어갈 수 있는 종류의 방인지.</summary>
        public bool InviteOnly { get { return Location.Contains("~private("); } }

        public string Kind
        {
            get
            {
                if (InviteOnly) return Location.Contains("~canRequestInvite") ? "Invite+" : "Invite";
                if (Location.Contains("~friends(")) return "Friends";
                if (Location.Contains("~hidden(")) return "Friends+";
                return Location.Contains("~group(") ? "Group" : "Public";
            }
        }

        /// <summary>VRChat의 방 페이지를 브라우저로 엽니다. 성공하면 null, 아니면 이유.</summary>
        public static string Open(string url)
        {
            try
            {
                using (Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })) { }
                return null;
            }
            catch (Exception)
            {
                return Lang.T("링크를 열지 못했습니다", "无法打开链接", "Could not open the link");
            }
        }
    }

    /// <summary>
    /// 친구 방 목록. '게임에서 열기'는 실행 중인 VRChat에 방 링크를 전달하고,
    /// '셀프 초대'는 온라인 상태가 확인된 뒤 VRChat의 방 페이지를 브라우저로 엽니다.
    /// </summary>
    public class FriendRoomsForm : Panel
    {
        private readonly Func<IList<FriendRoom>> rooms;
        private readonly Func<string, string> openInGame, openPage;
        private bool sending;
        private readonly Func<string> problem;
        private readonly FlowLayoutPanel list = new FlowLayoutPanel();
        private readonly Label message = new Label();
        private readonly Timer refresh = new Timer();
        private string lastKey;

        public string MessageText { get { return message.Text; } }

        public FriendRoomsForm(Func<IList<FriendRoom>> rooms, Func<string, string> openInGame,
            Func<string, string> openPage, Func<string> problem)
        {
            this.rooms = rooms;
            this.openInGame = openInGame;
            this.openPage = openPage;
            this.problem = problem;

            Font = Theme.Ui(9.5f);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            Size = new Size(Theme.Px(540), Theme.Px(480));

            string topText = Lang.T(
                "친구가 '입장 허용'을 켜면 그 친구의 방이 여기에 나옵니다.\n" +
                "내 방을 공유하려면 '사용자'에서 그 친구의 '입장 허용'을 켜세요.\n" +
                "'셀프 초대'는 VRChat이 온라인일 때 쓸 수 있습니다. 꺼져 있으면 먼저 실행하고,\n" +
                "앱에서 현재 이름을 인식한 뒤 다시 눌러 웹페이지를 여세요.\n" +
                "웹페이지에서는 'Launch' 대신 'Invite Me'를 눌러 초대를 보내고, 게임에서 수락하세요.\n" +
                "입장 권한이 없으면 방 주인에게 초대나 권한을 요청해야 합니다.\n" +
                "방이 '친구 전용'·'친구+'나 '그룹 전용'·'그룹+'처럼 특정 관계가 있어야 들어갈 수\n" +
                "있는 종류라면, 서로 그 조건(VRChat 친구 추가·같은 그룹)이 안 맞으면 초대해도\n" +
                "입장이 안 될 수 있습니다.",
                "好友开启“允许进入”后，其房间会显示在这里。\n" +
                "要分享自己的房间，请在“用户”中为该好友开启“允许进入”。\n" +
                "“自我邀请”要求 VRChat 账号在线。若游戏未运行，请先启动；\n" +
                "应用识别到当前昵称后再点一次以打开网页。\n" +
                "请在网页中点“Invite Me”发送邀请，而不是直接点“Launch”，再到游戏中接受。\n" +
                "若没有进入权限，请联系房间创建者邀请您或调整权限。\n" +
                "如果房间类型是“仅限好友”“好友+”或“仅限团体”“团体+”这类需要特定关系才能\n" +
                "进入的房间，双方若不满足该条件（互为 VRChat 好友、属于同一团体），即使被\n" +
                "邀请也可能无法进入。",
                "When a friend turns on 'Allow entry', their room shows up here.\n" +
                "To share your own room, turn on 'Allow entry' for that friend under 'Users'.\n" +
                "'Self-invite' only works while VRChat is online. If it's not running, start it first,\n" +
                "then click again once the app recognizes your current name, to open the web page.\n" +
                "On the web page, click 'Invite Me' instead of 'Launch' to send the invite, then accept it in-game.\n" +
                "If you don't have entry permission, ask the room owner for an invite or permission.\n" +
                "If a room is 'Friends only', 'Friends+', 'Group only', or 'Group+', meaning it requires a\n" +
                "specific relationship to enter, you may still be unable to join even if invited\n" +
                "when that condition isn't met (being VRChat friends, being in the same group).");
            // 고정 높이로 두면 글자 크기(확대/축소)에 따라 아래 목록과 겹칠 수 있어, 실제 필요한
            // 높이를 재서 맞춥니다.
            Size topTextSize = TextRenderer.MeasureText(topText, Theme.Ui(9.5f));
            var top = new Panel { Dock = DockStyle.Top, Height = topTextSize.Height + Theme.Px(20) };
            top.Controls.Add(new Label
            {
                Text = topText,
                AutoSize = true, ForeColor = Theme.Muted, Left = Theme.Px(16), Top = Theme.Px(10)
            });
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = Theme.Px(36) };
            message.SetBounds(Theme.Px(16), Theme.Px(8), Theme.Px(500), Theme.Px(24));
            message.ForeColor = Theme.Warning;
            bottom.Controls.Add(message);

            list.Dock = DockStyle.Fill;
            list.FlowDirection = FlowDirection.TopDown;
            list.WrapContents = false;
            list.AutoScroll = true;
            list.Padding = new Padding(Theme.Px(14), 0, 0, 0);
            list.HandleCreated += (s, e) => WindowStyle.DarkScrollBars(list);

            Controls.Add(list);
            Controls.Add(bottom);
            Controls.Add(top);

            refresh.Interval = 500;
            refresh.Tick += (s, e) => RefreshList();
            Disposed += (s, e) => refresh.Dispose();
            RefreshList();
            refresh.Start();
        }

        public void RefreshList()
        {
            string trouble = problem();
            IList<FriendRoom> current = trouble == null ? rooms() : new List<FriendRoom>();
            var key = new StringBuilder(trouble);
            foreach (FriendRoom room in current)
                key.Append('|').Append(CaptionStore.DisplayName(room.Name)).Append(room.World).Append(room.Location);
            if (key.ToString() == lastKey) return;
            lastKey = key.ToString();

            list.SuspendLayout();
            var old = list.Controls.Cast<Control>().ToList();
            list.Controls.Clear();
            foreach (Control control in old) control.Dispose();
            if (current.Count == 0)
                list.Controls.Add(new Label
                {
                    Text = trouble ?? Lang.T("지금 공유된 친구 방이 없습니다.", "目前没有分享的好友房间。", "No friend rooms are shared right now."),
                    ForeColor = Theme.Muted, Width = Theme.Px(480), Height = Theme.Px(44)
                });
            foreach (FriendRoom room in current.OrderBy(item => item.Name)) list.Controls.Add(Row(room));
            list.ResumeLayout();
        }

        // VRChat의 답을 기다리는 동안 창이 멈추지 않게 다른 스레드에서 보냅니다.
        private void OpenInGame(string url)
        {
            if (sending) return;
            sending = true;
            message.Text = Lang.T("VRChat에 보내는 중", "正在发送到 VRChat", "Sending to VRChat");
            ThreadPool.QueueUserWorkItem(state =>
            {
                string problem = openInGame(url);
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        sending = false;
                        message.Text = problem ??
                            Lang.T("게임 안에 방 정보를 열었습니다. 게임에서 참가를 누르세요", "已在游戏内打开房间信息，请在游戏中点击加入",
                                "Opened the room info in-game. Click Join in the game");
                    }));
                }
                catch (InvalidOperationException)
                {
                    // 그 사이에 창을 닫았습니다.
                }
            });
        }

        // 공개 범위를 색(InviteOnly일 때만 경고색)만으로 구분하면 눈에 잘 안 띈다는 지적이 있어,
        // 모양으로도 구분되는 작은 기호를 글자 앞에 덧붙입니다.
        private static string KindGlyph(string kind)
        {
            if (kind == "Public") return "○";
            if (kind == "Friends" || kind == "Friends+") return "◐";
            if (kind == "Group") return "◆";
            return "●"; // Invite, Invite+
        }

        private Panel Row(FriendRoom room)
        {
            var row = new Panel
            {
                Width = Theme.Px(492), Height = Theme.Px(104), BackColor = Theme.Surface,
                Margin = new Padding(0, 0, 0, Theme.Px(6)), Name = room.Name
            };
            var title = new Label
            {
                Text = CaptionStore.DisplayName(room.Name), Font = Theme.Ui(10.5f, true),
                UseMnemonic = false, AutoEllipsis = true, ForeColor = CaptionStore.SpeakerColor(room.Name)
            };
            title.SetBounds(Theme.Px(12), Theme.Px(8), Theme.Px(468), Theme.Px(24));
            string detail = (string.IsNullOrEmpty(room.World) ? Lang.T("월드 이름 없음", "世界名称未知", "No world name") : room.World) +
                "  ·  " + KindGlyph(room.Kind) + " " + room.Kind +
                (room.InviteOnly ? Lang.T("  (초대 전용: 안 될 수 있음)", "（仅限邀请：可能无法进入）", "  (Invite only: may not work)") : "");
            var info = new Label
            {
                Text = detail, Font = Theme.Ui(8.5f), UseMnemonic = false, AutoEllipsis = true,
                ForeColor = room.InviteOnly ? Theme.Warning : Theme.Muted
            };
            info.SetBounds(Theme.Px(12), Theme.Px(36), Theme.Px(468), Theme.Px(22));
            // 초대 전용 방은 셀프 초대를 먼저 권합니다.
            var invite = new RoundButton { Text = Lang.T("셀프 초대", "自我邀请", "Self-invite"), Primary = room.InviteOnly };
            invite.SetBounds(Theme.Px(230), Theme.Px(62), Theme.Px(116), Theme.Px(34));
            invite.Click += (s, e) =>
            {
                message.Text = openPage(room.InvitePageUrl) ??
                    Lang.T(
                        "웹페이지에서 'Launch' 대신 'Invite Me'를 누른 뒤 게임에서 수락하세요. 권한 오류가 나면 방 주인에게 요청하세요.",
                        "请在网页中点“Invite Me”而不是“Launch”，再到游戏中接受。若权限不足，请联系房间创建者。",
                        "On the web page, click 'Invite Me' instead of 'Launch', then accept it in-game. If you get a permission error, ask the room owner.");
            };
            var join = new RoundButton { Text = Lang.T("게임에서 열기", "游戏中打开", "Open in game"), Primary = !room.InviteOnly };
            join.SetBounds(Theme.Px(354), Theme.Px(62), Theme.Px(126), Theme.Px(34));
            join.Click += (s, e) => OpenInGame(room.LaunchUrl);
            row.Controls.Add(title);
            row.Controls.Add(info);
            row.Controls.Add(invite);
            row.Controls.Add(join);
            return row;
        }
    }
}
