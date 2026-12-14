using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>언어를 바꿔 창을 다시 만들 때 이어받는 상태.</summary>
    public class Handover
    {
        public CaptionStore Store;
        public bool Connect;
        public bool Overlay;
        public Point Location;
    }

    public class MainForm : Form
    {
        private const int WmHotKey = 0x312;
        private const int ModAlt = 0x1;
        private const int ModControl = 0x2;
        private const int ModNoRepeat = 0x4000;
        private const int HotKeyOverlay = 1;
        private const int HotKeyClickThrough = 2;
        // 게임 중에 RTSS 자막을 옮기는 단축키 (Ctrl+Alt+방향키, Home)
        private const int HotKeyMoveFirst = 3;
        private static readonly Keys[] MoveKeys = { Keys.Left, Keys.Right, Keys.Up, Keys.Down, Keys.Home };
        private static readonly TimeSpan RtssStartWait = TimeSpan.FromSeconds(20);

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr window, int id, int modifiers, int key);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr window, int id);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr window, string appName, string idList);

        // 자체 타이틀바를 끌어서 옮기는 표준 방식: 창이 직접 WM_NCLBUTTONDOWN을 받은 것처럼 알려주면
        // Windows가 이동(및 화면 가장자리 붙이기 등)을 그대로 처리합니다. 자식 컨트롤(타이틀바 패널)
        // 위에서 누른 클릭은 폼의 WM_NCHITTEST까지 올라오지 않으므로 이 방법을 씁니다.
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr window, int msg, int wParam, int lParam);

        private const int WmNcLButtonDown = 0xA1;

        private readonly string settingsPath;
        private readonly Settings settings;
        private readonly CaptionStore store;
        private readonly RtssOsd rtss = new RtssOsd();
        private CaptionClient client;
        private OverlayForm overlay;
        private LogForm logForm;

        private readonly InputBox addressBox = new InputBox();
        private readonly ToggleSwitch otherServerCheck = new ToggleSwitch();
        private readonly InputBox passwordBox = new InputBox();
        private readonly RoundButton connectButton = new RoundButton { Primary = true };
        private string healthStatusText = "";
        private Color healthStatusColor = Theme.Muted;
        private bool updatePending;
        private DateTime updateRequestedAt = DateTime.MinValue;
        private string updateStatusText = "";
        private Color updateStatusColor = Theme.Muted;
        private bool healthPending;
        private DateTime healthRequestedAt = DateTime.MinValue;
        // "서버 점검" 버튼을 눌러야만 가동 시간 등이 보이면, 안 눌러 본 사람에게는 서버가 살아
        // 있는지조차 안 보입니다. 연결 중에는 눌러 보지 않아도 상시 보이도록 자동으로 물어봅니다.
        private DateTime lastAutoHealth = DateTime.MinValue;
        private static readonly TimeSpan AutoHealthInterval = TimeSpan.FromSeconds(20);
        private readonly StatusPill status = new StatusPill();
        private readonly Label hintLabel = new Label();
        private readonly RoundButton overlayButton = new RoundButton { Primary = true };
        private readonly ToggleSwitch originalCheck = new ToggleSwitch();
        private readonly ToggleSwitch myLanguageCheck = new ToggleSwitch();
        private readonly ToggleSwitch clickCheck = new ToggleSwitch();
        private readonly ToggleSwitch topCheck = new ToggleSwitch();
        private readonly ToggleSwitch outlineCheck = new ToggleSwitch();
        private readonly ToggleSwitch rtssCheck = new ToggleSwitch();
        private readonly RoundButton generalButton = new RoundButton();
        private readonly Stepper sizeBox = new Stepper(14, 60, 1);
        private readonly Slider opacityBar = new Slider();
        private readonly Label opacityLabel = new Label();
        private readonly Label rtssLabel = new Label();
        private readonly ToggleSwitch rtssImageCheck = new ToggleSwitch();
        // 발로란트처럼 RTSS가 아예 안 붙는(독점모드를 강제하는) 게임용. VRC 모드와는 무관하게,
        // RTSS 없이 일반 오버레이 창만 쓰도록 강제합니다(이름이 헷갈리지 않게 따로 둠).
        private readonly ToggleSwitch plainOverlayCheck = new ToggleSwitch();
        private readonly Stepper rtssScaleBox = new Stepper(20, 200, 5);
        private readonly RtssImage rtssImage = new RtssImage();
        private readonly PositionPad rtssPad = new PositionPad();
        private readonly RoundButton textColorButton = new RoundButton();
        private readonly RoundButton originalColorButton = new RoundButton();
        private readonly RoundButton backColorButton = new RoundButton();
        private readonly LogView history = new LogView();
        private readonly Timer secondTimer = new Timer();
        private int updateCheckTicks; // 켜져 있는 동안도 가끔 새 버전을 다시 물어보려고 셉니다.
        private LocalControlServer localControl;
        private WristSettingsPanel wristPanel;
        private WristPanelOverlay wristOverlay;
        private readonly System.Windows.Forms.Timer wristConnectTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        private readonly System.Windows.Forms.Timer wristAttachTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        private readonly System.Windows.Forms.Timer wristRefreshTimer = new System.Windows.Forms.Timer { Interval = 300 };
        private readonly RoundButton appButton = new RoundButton { Primary = true };
        private readonly Timer colorTimer = new Timer(); // 색을 끄는 동안 다시 그리는 간격
        private ColorPopup picker;
        private RoundButton pickerButton;
        private RoundButton closedPickerButton;
        private int pickerClosedAt;
        private bool rtssMissing;
        private readonly RoundButton vrcButton = new RoundButton();
        private readonly ToolTip vrcTip = new ToolTip();
        private readonly ToolTip closeTip = new ToolTip();
        private readonly Label titleLabel = new Label();
        private Panel header;
        private SegmentedControl language;
        private VrcCard vrcCard;
        private LocalSendCard localCard;
        private Card rtssCard;
        private VrcLog vrcLog;
        private string vrcProblem;
        private DateTime vrcLaunchedAt = DateTime.MinValue;
        private readonly VoiceSender voice = new VoiceSender();
        private readonly Timer micTimer = new Timer();
        private MicForm micForm;
        private SourceForm sourceForm;
        private SourceOverlayForm sourceOverlay;
        private readonly SourceSender source = new SourceSender();
        private readonly VrCaptions vr = new VrCaptions();
        private readonly Timer vrTimer = new Timer();
        private VrForm vrForm;

        /// <summary>VR 자막. 시험할 때 연결 방법을 바꿉니다.</summary>
        public VrCaptions Vr { get { return vr; } }
        public VrForm VrWindow { get { return vrForm; } }

        private Card connectionCard;
        private readonly RoundButton micButton = new RoundButton();
        private readonly RoundButton micSettingsButton = new RoundButton();
        private bool vrcRunning;
        private System.Collections.Generic.List<FriendRoom> friendRooms = new System.Collections.Generic.List<FriendRoom>();
        private FriendRoomsForm friendForm;
        private GeneralForm generalForm;
        private readonly PanelSheet sheet = new PanelSheet();
        // 환경설정/마이크/VR/소스 설정을 하나의 설정 창 안에서 왼쪽 사이드바로 오가게 합니다
        // (예전처럼 각각 따로 열고 닫을 때 카드 크기가 매번 바뀌어 보이던 문제를 구조적으로 없앰).
        private Panel settingsShell;
        private SettingsPage[] settingsPages;
        /// <summary>"VRC" 설정 화면 안에서 마이크/VR 자막 중 어느 쪽을 보여줄지 고릅니다
        /// (마이크 설정·VR 자막 설정이 각자 다른 길로 들어와도 바라던 쪽이 바로 보이게).</summary>
        private Action<string> selectVrcSubTab;

        private class SettingsPage
        {
            public string Key;
            public RoundButton Nav;
            public Control Content;
            /// <summary>짧은 내용을 세로 가운데가 아니라 위쪽에 붙입니다("빠른 설정"처럼 대시보드
            /// 느낌이어야 하는 화면은 가운데 떠 있으면 위가 휑하게 비어 보입니다).</summary>
            public bool TopAlign;
            /// <summary>실제로 보이고 숨기는 대상. 내용이 표준 높이보다 길면 스크롤 틀(Display)이
            /// Content를 감싸므로 둘이 다를 수 있습니다. 짧으면 Content와 같습니다.</summary>
            public Control Display;
        }
        // OS 타이틀바 대신 쓰는 앱 자체 타이틀바(최소화·닫기만 있고, 이동·크기조절은 WndProc에서 처리).
        private readonly Panel titleBar = new Panel();
        private readonly RoundButton winMinButton = new RoundButton { Ghost = true, Text = "─" };
        private readonly RoundButton winCloseButton = new RoundButton { Ghost = true, Text = "×" };
        private UpdateToast updateToast;
        private string dismissedUpdateVersion;
        private NotifyIcon trayIcon;
        private bool reallyClosing;
        private readonly bool startHidden;

        public FriendRoomsForm FriendWindow { get { return friendForm; } }
        /// <summary>친구 방의 웹페이지를 여는 방법과 게임에서 여는 방법. 시험할 때 바꿉니다.</summary>
        public Func<string, string> OpenRoomLink { get; set; }
        public Func<string, string> OpenInGame { get; set; }

        public Card ConnectionPanel { get { return connectionCard; } }

        private string roomKey = "";
        private string[] roomUsers;
        private CaptionClient presenceClient; // 방을 알린 접속
        private string presenceSent;
        private CaptionClient profileClient; // "불리는 이름"을 보낸 접속
        private string profileSent;

        /// <summary>마이크 보내기. 시험할 때 마이크와 포트를 바꿉니다.</summary>
        public VoiceSender Voice { get { return voice; } }
        public MicForm MicWindow { get { return micForm; } }
        public SourceForm SourceWindow { get { return sourceForm; } }
        public SourceOverlayForm SourceOverlayWindow { get { return sourceOverlay; } }
        public GeneralForm GeneralWindow { get { return generalForm; } }
        public Form UpdateToastWindow { get { return updateToast; } }

        private DateTime? untranslatedSince;
        // 내 말 한 마디가 여러 언어로(중국어·영어 등) 따로따로, 서로 다른 타이밍에 도착하므로,
        // 하나씩 바로 챗박스에 보내면 나중 것이 먼저 것을 덮어써서 못 읽는 문제가 있었습니다
        // (사용자 보고: 중국인과 있을 때 영어 번역이 늦게 와서 중국어 번역을 덮어씀). 그래서 같은
        // 원문의 번역들을 잠깐 모았다가 한 번에 같이 보냅니다.
        private string chatboxOriginal;
        private readonly System.Collections.Generic.List<string> chatboxTexts = new System.Collections.Generic.List<string>();
        private System.Windows.Forms.Timer chatboxFlushTimer;
        private DateTime rtssStartedAt = DateTime.MinValue;
        private string rtssStartResult = "";
        // 오버레이를 끌 때 RTSS 설정(rtssCheck.Checked)은 그대로 두고 동작만 쉬게 합니다 — 오버레이를
        // 다시 켜면 원래 설정대로 RTSS도 자동으로 돌아옵니다.
        private bool rtssSuspendedByOverlay;
        private bool loading = true;

        public CaptionStore Store { get { return store; } }
        public OverlayForm Overlay { get { return overlay; } }
        public LogForm Log { get { return logForm; } }
        public string StatusText { get { return status.Text; } }
        public string RtssStatusText { get { return rtssLabel.Text; } }
        public string HealthStatusText { get { return healthStatusText; } }
        public Color HealthStatusColor { get { return healthStatusColor; } }
        public string UpdateStatusText { get { return updateStatusText; } }
        public Color UpdateStatusColor { get { return updateStatusColor; } }

        /// <summary>지금 앱보다 새 버전이 있으면 그 번호. 없으면 null.</summary>
        public string LatestVersion
        {
            get { CaptionClient current = client; return current == null ? null : current.LatestVersion; }
        }

        /// <summary>받은 업데이트 파일을 적용하는 방법. 시험할 때 바꿉니다. 성공하면 null(이고 앱이 곧 종료됩니다).</summary>
        public Func<byte[], string> ApplyUpdate { get; set; }

        /// <summary>RTSS를 실행하는 방법. 시험할 때 바꿉니다.</summary>
        public Func<string> RtssStarter { get; set; }

        /// <summary>RTSS가 설치되어 있는지 확인하는 방법. 시험할 때 바꿉니다.</summary>
        public Func<bool> RtssInstalled { get; set; }

        /// <summary>RTSS의 공식 제거 프로그램을 여는 방법. 시험할 때 바꿉니다.</summary>
        public Func<string> RtssUninstaller { get; set; }

        /// <summary>Windows 자동 실행 등록을 쓰는 방법 (레지스트리). 시험할 때 바꿉니다.</summary>
        public Action<bool> SetAutoStart { get; set; }
        public NotifyIcon TrayIcon { get { return trayIcon; } }

        /// <summary>VRChat 실행 확인, 실행, 로그 폴더. 시험할 때 바꿉니다.</summary>
        public Func<bool> VrcRunning { get; set; }
        public Func<string> VrcLauncher { get; set; }
        public string VrcLogFolder { get; set; }
        public Func<bool> RtssRunning { get; set; }
        public bool VrcMode { get { return settings.VrcMode; } }
        public VrcCard Vrc { get { return vrcCard; } }

        /// <summary>언어를 바꿔 닫는 경우, 다음 창이 이어받을 상태.</summary>
        public Handover Restart { get; private set; }

        public ColorPopup Picker { get { return picker; } }

        public MainForm(string settingsPath) : this(settingsPath, null, false) { }

        public MainForm(string settingsPath, Handover from) : this(settingsPath, from, false) { }

        /// <summary>
        /// Lang.Use로 언어를 정한 뒤에 만드세요. startHidden이면 창을 보이지 않고 트레이로 시작합니다
        /// (Windows 자동 실행으로 켜진 경우에만 씁니다).
        /// </summary>
        public MainForm(string settingsPath, Handover from, bool startHidden)
        {
            this.startHidden = startHidden;
            this.settingsPath = settingsPath;
            // 언어 전환·확대축소로 다시 열 때(from != null)는 첫 실행이 아니며, 설정 파일이
            // 이미 있는 기존 사용자에게도 다시 보여서는 안 됩니다 — 그래서 Load() 전에 먼저 봅니다.
            bool firstRun = from == null && !File.Exists(settingsPath);
            settings = Settings.Load(settingsPath);
            store = from == null ? new CaptionStore() : from.Store;
            RtssStarter = RtssLauncher.Start;
            RtssInstalled = () => RtssLauncher.FindPath() != null;
            RtssRunning = RtssLauncher.IsRunning;
            VrcRunning = VrcGame.IsRunning;
            VrcLauncher = VrcGame.Launch;
            VrcLogFolder = VrcLog.DefaultFolder;
            OpenRoomLink = FriendRoom.Open;
            OpenInGame = url => VrcPipe.Send(VrcPipe.Name, url);
            SetAutoStart = on => AutoStart.SetEnabled(on, Application.ExecutablePath);
            RtssUninstaller = RtssLauncher.Uninstall;
            ApplyUpdate = ApplyUpdateReal;
            ExitForUpdate = () => Environment.Exit(0);
            // 지난 업데이트가 쓰던 임시 파일을 (남아 있으면) 치웁니다. 실패해도 괜찮습니다.
            try { File.Delete(Application.ExecutablePath + ".update"); } catch (Exception) { }
            // exe 자체에 박아 둔 아이콘(win32icon)을 창/트레이 아이콘으로도 그대로 씁니다.
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
            CaptionStore.Styles = settings.SpeakerStyles;
            // 전체 화면 배율: 한 번이라도 Ctrl++/Ctrl+-로 직접 고른 적 있으면 그 값을, 아니면 화면
            // 높이로 짐작합니다(QHD 이상 100%, FHD 이하는 작게 — 작은 화면에서 창이 꽉 차 버리는
            // 문제). 화면 높이가 바뀌는(다른 모니터로 옮기는) 경우까지 매번 다시 맞추진 않습니다.
            Theme.Zoom = settings.Zoom > 0 ? settings.Zoom
                : (Screen.PrimaryScreen.WorkingArea.Height <= 1080 ? 0.8f : 1f);
            BuildLayout();
            history.SpeakerEditRequested += ShowSpeakers;
            history.CanEditSpeaker = IsVrcUser;
            history.Zoom = (settings.LogFontScale ?? 100) / 100f;
            history.ExtraSpacing = settings.LogLineSpacing;
            if (from != null)
            {
                StartPosition = FormStartPosition.Manual;
                Location = from.Location;
            }

            addressBox.Box.Text = AddressToSave(settings.Address ?? "");
            // 앱에 넣어 둔 기본 주소가 없으면(공개 배포 빌드), 처음부터 주소 입력칸을 펼쳐 둡니다.
            otherServerCheck.Checked = addressBox.Box.Text.Length > 0 || DefaultServer.Address.Length == 0;
            passwordBox.Box.Text = settings.GetPassword();
            originalCheck.Checked = settings.ShowOriginal;
            myLanguageCheck.Checked = settings.KoreanOnly;
            clickCheck.Checked = settings.ClickThrough;
            topCheck.Checked = settings.KeepOnTop;
            // 저장된 설정을 기준으로 트레이 아이콘을 맞춥니다 (레지스트리는 켜고 끌 때만 건드립니다).
            UpdateTrayAvailability();
            outlineCheck.Checked = settings.Outline;
            rtssCheck.Checked = settings.UseRtss;
            plainOverlayCheck.Checked = settings.ForcePlainOverlay;
            rtssImageCheck.Checked = settings.RtssAsImage;
            rtssScaleBox.Value = settings.RtssScale;
            rtssPad.SetPosition(settings.RtssX, settings.RtssY);
            sizeBox.Value = settings.FontSize;
            opacityBar.Value = settings.BackgroundOpacity;
            ShowColors();
            loading = false;

            originalCheck.CheckedChanged += OptionChanged;
            myLanguageCheck.CheckedChanged += OptionChanged;
            clickCheck.CheckedChanged += OptionChanged;
            topCheck.CheckedChanged += OptionChanged;
            outlineCheck.CheckedChanged += OptionChanged;
            sizeBox.ValueChanged += OptionChanged;
            opacityBar.ValueChanged += OptionChanged;
            rtssCheck.CheckedChanged += RtssToggled;
            plainOverlayCheck.CheckedChanged += (s, e) =>
            {
                if (loading) return;
                settings.ForcePlainOverlay = plainOverlayCheck.Checked;
                UpdateRtss();
                OptionChanged(s, e);
                settings.Save(settingsPath);
            };
            rtssImageCheck.CheckedChanged += OptionChanged;
            rtssScaleBox.ValueChanged += OptionChanged;
            rtssPad.Moved += () =>
            {
                settings.RtssX = rtssPad.CenterX;
                settings.RtssY = rtssPad.BottomY;
                UpdateRtss();
            };

            // RTSS가 늦게 켜져도 표시되도록 매초 다시 보냅니다.
            secondTimer.Interval = 1000;
            LocationChanged += (s, e) => PositionUpdateToast();
            secondTimer.Tick += (s, e) =>
            {
                UpdateHint(); UpdateRtss(); UpdateVrc(); UpdateHealthTimeout(); UpdateUpdateTimeout();
                MaybeShowUpdateToast(); UpdateSource(); PeriodicUpdateCheck(); AutoRequestHealth();
            };
            secondTimer.Start();

            // SteamVR 대시보드 패널 같은, 같은 PC 안의 다른 프로그램이 오버레이 위치/크기와
            // 간단한 번역 설정을 실시간으로 읽고 바꿀 수 있게 해주는 아주 작은 로컬 창구입니다.
            localControl = new LocalControlServer(GetLocalControlState, ApplyLocalControlState,
                action => { if (!IsDisposed && IsHandleCreated) BeginInvoke(action); });
            localControl.Start();

            StartWristSettingsPanel();

            colorTimer.Interval = 80;
            colorTimer.Tick += (s, e) => { colorTimer.Stop(); Render(); };

            voice.Link = () =>
            {
                CaptionClient current = client;
                if (current == null || !current.IsReady) return VoiceLink.Offline;
                return current.AcceptsVoice ? VoiceLink.Ready : VoiceLink.Unsupported;
            };
            voice.Send = json =>
            {
                CaptionClient current = client;
                return current != null && current.SendVoice(json);
            };
            source.Name = settings.SourceName ?? "게임";
            source.Language = string.IsNullOrEmpty(settings.SourceLanguage) ? "ko" : settings.SourceLanguage;
            source.Link = () =>
            {
                CaptionClient current = client;
                if (current == null || !current.IsReady) return VoiceLink.Offline;
                return current.SupportsSourceTranslation ? VoiceLink.Ready : VoiceLink.Unsupported;
            };
            source.Send = (id, name, language, audio, target) =>
            {
                CaptionClient current = client;
                return current != null && current.SendSourceVoice(id, name, language, audio, target);
            };
            // 이 PC가 소스를 읽고 싶은 언어 — "읽고 싶은 번역" 설정이 바뀌면 다음 문장부터 바로 반영됩니다.
            source.Target = () => MyLanguageCode();
            micTimer.Interval = 250;
            micTimer.Tick += (s, e) => UpdateMic();
            micTimer.Start();
            vrTimer.Interval = 200;
            vrTimer.Tick += (s, e) => UpdateVr();
            vrTimer.Start();

            Shown += (s, e) =>
            {
                if (startHidden) HideToTray();
                UpdateAppButton();
                UpdateVrc();
                if (rtssCheck.Checked && !settings.VrcMode && !NeedPlainOverlay()) StartRtss();
                // 저장된 비밀번호가 있으면 바로 연결합니다. 언어를 바꾼 경우에는 하던 대로 합니다.
                if ((from == null || from.Connect) &&
                    CaptionClient.ParseAddress(ServerAddress) != null && passwordBox.Box.Text.Length > 0)
                    Connect(ServerAddress, passwordBox.Box.Text);
                if (from != null && from.Overlay) ToggleOverlay();
                ResumeMic();
                if (firstRun)
                {
                    BeginInvoke(new Action(() =>
                    {
                        UiLang before = Lang.Mode;
                        using (var welcome = new WelcomeForm(settings)) welcome.ShowDialog(this);
                        settings.Save(settingsPath);
                        if (Lang.Mode != before)
                        {
                            // 마법사에서 고른 언어를 실제로 보여 주려면, 언어 버튼을 눌렀을 때와
                            // 같은 방식(다시 열기)으로 전체 화면을 새로 그려야 합니다.
                            Restart = new Handover { Store = store, Connect = client != null, Overlay = overlay != null, Location = Location };
                            reallyClosing = true;
                            Close();
                            return;
                        }
                        localCard.DisplayName(MicNickname);
                    }));
                }
                // 처음 실행했는데 RTSS가 없으면 설치를 권합니다(환영 안내와 한꺼번에 뜨지 않게 다음부터).
                else if (from == null && rtssMissing && !settings.RtssInstallDeclined && !settings.VrcMode)
                    BeginInvoke(new Action(() => InstallRtss(true)));
            };
            Render();
        }

        // ---- 화면 만들기 ----

        private void SetTexts()
        {
            Text = Lang.T("번역 자막 수신", "翻译字幕接收", "Caption Receiver");
            connectButton.Text = Lang.T("연결", "连接", "Connect");
            otherServerCheck.Text = DefaultServer.Address.Length == 0
                ? Lang.T("서버 주소 입력", "输入服务器地址", "Enter server address")
                : Lang.T("다른 서버 주소 사용", "使用其他服务器地址", "Use a different server");
            overlayButton.Text = Lang.T("오버레이 켜기", "打开悬浮窗", "Turn on overlay");
            originalCheck.Text = Lang.T("원문 보기", "显示原文", "Show original");
            // 화면 버튼 글자(한국어/中文/English)가 아니라 "읽고 싶은 번역 언어" 설정을 따라 글을
            // 고릅니다 — 영어 버튼 글을 쓰더라도 중국어 번역을 고른 사람에게는 "중국어 번역만"으로
            // 보여야지, 글자가 영어라고 무조건 "Korean translation only"가 되면 안 됩니다.
            myLanguageCheck.Text = MyLanguageCode() == "zh"
                ? Lang.T("중국어 번역만", "只看中文翻译", "Chinese translation only")
                : MyLanguageCode() == "en"
                ? Lang.T("영어 번역만", "只看英语翻译", "English translation only")
                : Lang.T("한국어 번역만", "只看韩语翻译", "Korean translation only");
            // 中文·English 글은 한국어보다 길어서 고정 폭이면 잘려 보였습니다(EndEllipsis) — 글을
            // 바꿀 때마다 폭도 다시 잽니다.
            originalCheck.AutoWidth();
            myLanguageCheck.AutoWidth();
            clickCheck.Text = Lang.T("클릭 통과 (Ctrl+Alt+P)", "鼠标穿透 (Ctrl+Alt+P)", "Click-through (Ctrl+Alt+P)");
            topCheck.Text = Lang.T("항상 맨 위 유지", "始终置顶", "Always on top");
            outlineCheck.Text = Lang.T("글자 테두리", "文字描边", "Text outline");
            rtssCheck.Text = Lang.T("RTSS로도 표시", "同时用 RTSS 显示", "Also show via RTSS");
            // 발로란트는 이제 떠 있는지 자동으로 감지해서 알아서 전환하므로(켜 두고 잊어도 다른
            // 독점 전체화면 게임을 막지 않음), 이 토글은 "그 밖의" 호환 안 되는 게임을 위한 것으로.
            plainOverlayCheck.Text = Lang.T("그 밖의 호환 모드(수동)", "其他兼容模式（手动）", "Other compatibility mode (manual)");
            // "(한글·중국어)"라고 쓰면 그 언어만 되는 기능처럼 보일 수 있어, 실제 의미(RTSS 자체
            // 글자 대신 오버레이와 같은 모양으로 그림을 그려 보낸다는 것)를 강조합니다. 292px
            // 카드 폭에서 잘리지 않게 짧게 줄였습니다.
            rtssImageCheck.Text = Lang.T("그림으로 표시 (오버레이 모양)", "以图片显示（悬浮窗样式）",
                "Show as image (overlay style)");
            textColorButton.Text = Lang.T("글자", "文字", "Text");
            originalColorButton.Text = Lang.T("원문", "原文", "Original");
            backColorButton.Text = Lang.T("배경", "背景", "Background");
        }

        private void BuildLayout()
        {
            SetTexts();
            WindowStyle.DarkTitle(this);
            Font = Theme.Ui(9.5f);
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            // 화면이 낮으면 왼쪽 설정이 스크롤됩니다. (+32px: 자체 타이틀바 높이, +14px: 크기조절용
            // 좌우 여백 2×7px만큼 header 안쪽 버튼들이 좁아지지 않게 보정)
            ClientSize = new Size(Theme.Px(1080) + Theme.Px(14),
                Math.Min(Theme.Px(1040) + Theme.Px(32), Screen.PrimaryScreen.WorkingArea.Height - Theme.Px(60)));
            MinimumSize = new Size(Theme.Px(960) + Theme.Px(14), Theme.Px(560) + Theme.Px(32));
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;
            // Windows 기본 창 모양 대신 앱 자체 디자인으로: 테두리/타이틀바를 없애고 둥근 모서리만
            // 남긴 뒤, 최소화·닫기만 있는 얇은 자체 타이틀바를 둡니다. 이동·크기조절은 WndProc에서
            // 처리합니다(아래 HitTest).
            FormBorderStyle = FormBorderStyle.None;
            WindowStyle.Rounded(this);

            titleBar.Dock = DockStyle.Top;
            titleBar.Height = Theme.Px(32);
            titleBar.BackColor = Theme.Back;
            // 아래 header의 titleLabel이 이미 같은 이름을 보여주므로, 여기서는 글자 없이
            // 끌어서 옮기는 영역으로만 씁니다(같은 글자가 두 번 보이는 걸 피합니다).
            var titleBarLabel = new Label
            {
                AutoSize = false, Font = Theme.Ui(9f),
                ForeColor = Theme.Muted, Left = 0, Top = 0, Height = titleBar.Height,
                Width = Math.Max(0, titleBar.Width - Theme.Px(88)),
            };
            winCloseButton.SetBounds(titleBar.Width - Theme.Px(44), 0, Theme.Px(44), Theme.Px(32));
            winCloseButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            winCloseButton.Click += (s, e) => Close();
            winMinButton.SetBounds(titleBar.Width - Theme.Px(88), 0, Theme.Px(44), Theme.Px(32));
            winMinButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            winMinButton.Click += (s, e) => WindowState = FormWindowState.Minimized;
            titleBar.Controls.Add(titleBarLabel);
            titleBar.Controls.Add(winMinButton);
            titleBar.Controls.Add(winCloseButton);
            // 타이틀바(자식 컨트롤)를 누르면 Windows에 "타이틀바를 눌렀다"고 알려 그대로 끌어
            // 옮길 수 있게 합니다. 버튼 둘은 자기 Click만 받게 그 영역은 제외합니다.
            MouseEventHandler startDrag = (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                ReleaseCapture();
                SendMessage(Handle, WmNcLButtonDown, HtCaption, 0);
            };
            titleBar.MouseDown += startDrag;
            titleBarLabel.MouseDown += startDrag;

            header = new Panel { Dock = DockStyle.Top, Height = Theme.Px(66), BackColor = Theme.Back };
            titleLabel.AutoSize = true;
            titleLabel.Font = Theme.Ui(15f, true);
            titleLabel.ForeColor = Theme.Text;
            titleLabel.Location = new Point(Theme.Px(16), Theme.Px(10));
            hintLabel.AutoSize = true;
            hintLabel.ForeColor = Theme.Muted;
            hintLabel.Left = Theme.Px(18);
            hintLabel.Top = Theme.Px(41);
            status.SetBounds(0, Theme.Px(16), Theme.Px(340), Theme.Px(32));
            // VRChat에서 PC 마이크로 직접 말할 때 쓰는 기능입니다(다른 게임에서도 모두에게
            // 보내기를 켜면 쓸 수 있습니다 — 마이크 설정에서 켜야 합니다).
            // 누르면 바로 켜고 끄고(설정을 염 필요 없이), 켜진 상태는 색으로만 보여줍니다
            // (어느 언어든 폭이 고정되게 글자 자체는 안 바꾸니다). 설정(닉네임·언어·방법 등)은
            // 바로 억 작은 톱니바퀴 아이콘 버튼으로 연다린 다음 줄(micSettingsButton)에 따로 둡니다.
            micButton.Icon = "";
            micButton.Text = Lang.T("마이크", "麦克风", "Mic");
            micButton.AutoWidth(Theme.Px(32));
            micButton.Top = Theme.Px(16);
            micButton.Click += (s, e) => { Track(voice.Running ? "mic-off" : "mic-on"); ToggleMic(); };
            new ToolTip().SetToolTip(micButton, Lang.T(
                "누르면 내 마이크를 서버로 바로 보내거나 멈춥니다(VRChat에서 직접 말할 때, 또는 '다른 게임에서도 모두에게 보내기'가 켜져 있을 때). 디스코드로 말할 때는 적용되지 않습니다.",
                "点击直接把我的麦克风发送到服务器，或停止发送（在 VRChat 中直接说话时，或开启了“即使不在 VRChat 也发给所有人”时）。通过 Discord 说话时不适用。",
                "Click to start or stop sending your mic straight to the server (speaking directly in VRChat, or when \"send to everyone even outside VRChat\" is on). Doesn't apply when speaking via Discord."));
            // 마이크 능러(닉네임·장치·방식 등) 설정은 따로 끄 작은 톱니바퀴 아이콘으로 둡니다
            // (보이는 것은 위의 켜고끄기 버튼과 같은 글자가 나란히 둘이를 두는 것을 피해섬).
            micSettingsButton.Icon = "";
            micSettingsButton.Text = "";
            micSettingsButton.AutoWidth(Theme.Px(32), Theme.Px(9));
            micSettingsButton.Top = Theme.Px(16);
            micSettingsButton.AccessibleName = Lang.T("마이크 설정", "麦克风设置", "Mic settings");
            micSettingsButton.Click += (s, e) => { Track("mic"); ShowMicForm(); };
            new ToolTip().SetToolTip(micSettingsButton, Lang.T("마이크 설정 (닉네임·장치·다른 게임에서도 보내기 등)",
                "麦克风设置（昵称·设备·在其他游戏中也发送等）",
                "Mic settings (nickname, device, sending in other games, etc.)"));
            vrcButton.Icon = "";
            vrcButton.Text = Lang.T("VRC 모드", "VRC 模式", "VRC mode");
            vrcButton.AutoWidth(Theme.Px(32));
            vrcButton.Top = Theme.Px(16);
            vrcButton.Click += (s, e) => { Track(settings.VrcMode ? "vrcMode-off" : "vrcMode-on"); SetVrcMode(!settings.VrcMode); };
            vrcTip.SetToolTip(vrcButton, Lang.T(
                "VRChat에서 쓸 때의 화면으로 바꿉니다 (같이 있는 사람 목록, 친구 방 등). 다시 누르면 기본 화면으로 돌아갑니다.",
                "切换为 VRChat 使用界面（在场人员列表、好友房间等）。再次点击返回默认界面。",
                "Switches to the VRChat view (people nearby, friend rooms). Click again to go back to the default view."));
            // 예전엔 버튼 하나를 눌러 한→中→EN→한 순으로 돌렸는데, 원하는 언어로 가려면 몇 번을
            // 눌러야 할지 가늠해야 해서 언어가 2개뿐일 때보다 오히려 더 불편해졌다는 지적이
            // 있었습니다. 세 칸을 한눈에 보여주고 원하는 칸을 바로 누르는 알약 묶음으로 바꿉니다.
            language = new SegmentedControl();
            language.Build(Theme.Px(108), Theme.Px(32),
                Tuple.Create("ko", "한", (Font)new Font(CaptionStore.FontName(false), 9.5f * Theme.Zoom, FontStyle.Bold)),
                Tuple.Create("zh", "中", (Font)new Font(CaptionStore.FontName(true), 9.5f * Theme.Zoom, FontStyle.Bold)),
                Tuple.Create("en", "EN", (Font)new Font("Segoe UI", 9.5f * Theme.Zoom, FontStyle.Bold)));
            language.Width = Theme.Px(108);
            language.Top = Theme.Px(16);
            language.AccessibleName = "한국어 / 中文 / English";
            language.Select(Lang.Setting);
            language.SelectionChanged += value => { Track("switchLanguage"); SwitchLanguage(value); };
            // 환경설정은 톱니바퀴 아이콘 하나로 충분히 뜻이 통하는 기능이라, 어느 화면 언어든
            // 글 길이가 안 바뀌는 아이콘 전용(정사각형) 버튼으로 둡니다.
            // 예전엔 이 버튼만 따로 제목 옆(상태 알약의 왼쪽)에 떨어져 있어서, 오른쪽에 나란히
            // 붙어 있는 다른 기능 버튼들과 위치가 어긋나 보인다는 지적이 있었습니다. 같은 줄의
            // 다른 버튼들과 똑같이 오른쪽 묶음 맨 끝에 붙여 한 그룹으로 보이게 합니다.
            generalButton.Icon = "";
            generalButton.Text = Lang.T("환경설정", "常规", "Settings");
            generalButton.AutoWidth(Theme.Px(32));
            generalButton.Top = Theme.Px(16);
            generalButton.Click += (s, e) => { Track("general"); ShowGeneral(); };
            generalButton.Ghost = true;
            header.Controls.Add(titleLabel);
            header.Controls.Add(hintLabel);
            header.Controls.Add(status);
            header.Controls.Add(micButton);
            header.Controls.Add(micSettingsButton);
            header.Controls.Add(vrcButton);
            header.Controls.Add(language);
            header.Controls.Add(generalButton);
            titleLabel.BringToFront();
            hintLabel.BringToFront();
            header.Resize += (s, e) => PositionHeaderButtons(header.Width);
            status.Set(Lang.T("연결 안 됨", "未连接", "Not connected"), Theme.Warning);

            var side = new FlowLayoutPanel
            {
                Dock = DockStyle.Left,
                Width = settings.SidebarWidth.HasValue ? settings.SidebarWidth.Value : Theme.Px(330),
                AutoScroll = true,
                FlowDirection = FlowDirection.TopDown, WrapContents = false,
                Padding = new Padding(Theme.Px(14), 0, 0, Theme.Px(6))
            };
            int width = Theme.Px(292);
            side.Controls.Add(ConnectionCard(width));
            vrcCard = new VrcCard(width);
            vrcCard.LaunchRequested += LaunchVrc;
            vrcCard.MicToggleRequested += ToggleMic;
            vrcCard.MicSettingsRequested += ShowMicForm;
            vrcCard.VrRequested += ShowVrForm;
            vrcCard.FriendsRequested += ShowFriendRooms;
            vrcCard.FocusChanged += on =>
            {
                settings.VrcFocus = on;
                settings.Save(settingsPath);
                UpdatePresence();
            };
            vrcCard.DisplayChatbox(settings.SendVrcChatbox);
            side.Controls.Add(vrcCard);
            localCard = new LocalSendCard(width);
            localCard.MicToggleRequested += ToggleMic;
            localCard.MicSettingsRequested += ShowMicForm;
            localCard.ProfileEditRequested += ShowProfileForm;
            localCard.BroadcastAllChanged += on =>
            {
                settings.MicBroadcastAll = on;
                MicSettingsChanged();
            };
            side.Controls.Add(localCard);
            side.Controls.Add(OverlayCard(width));
            rtssCard = RtssCard(width);
            side.Controls.Add(rtssCard);
            ShowMode();
            // 화면이 낮아 스크롤 막대가 생겨도 어두운 색으로 보이게 합니다.
            side.HandleCreated += (s, e) => SetWindowTheme(side.Handle, "DarkMode_Explorer", null);

            var main = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Theme.Px(4), 0, Theme.Px(8), Theme.Px(12)) };
            history.Dock = DockStyle.Fill;
            main.Controls.Add(history);
            main.Controls.Add(Toolbar());

            // 아래·좌우에 아주 얇은 여백을 남겨 둡니다(자식 컨트롤이 하나도 안 덮은 폼의 배경).
            // 자식 컨트롤이 가장자리까지 꽉 채우면 거기엔 마우스 메시지가 자식한테 먼저 가서
            // WndProc의 크기조절 판정(HitTest)이 전혀 걸리지 않기 때문입니다.
            var contentHost = new Panel
            {
                Dock = DockStyle.Fill, BackColor = Theme.Back,
                Padding = new Padding(Theme.Px(7), 0, Theme.Px(7), Theme.Px(7)),
            };
            // 사이드바 폭을 드래그로 조절할 수 있게, 사이드바와 번역 기록 사이에 얇은 경계를 둡니다.
            // Dock 처리 순서상 "main(Fill) → splitter(Left) → side(Left)" 순서로 더해야
            // side가 가장 바깥(왼쪽), splitter가 그 바로 안쪽에 자리합니다.
            // 최소값은 사이드바 카드 자체 폭(292) + 왼쪽 여백(14) + 세로 스크롤바 여유만큼으로 둬서,
            // 너무 좁혀 카드 내용이 잘리는 일이 없게 합니다.
            var sidebarSplitter = new SidebarSplitter(side, Theme.Px(316), Theme.Px(600));
            sidebarSplitter.WidthChanged += w =>
            {
                settings.SidebarWidth = w;
                settings.Save(settingsPath);
            };
            contentHost.Controls.Add(main);
            contentHost.Controls.Add(sidebarSplitter);
            contentHost.Controls.Add(side);
            contentHost.Controls.Add(header);
            Controls.Add(contentHost);
            Controls.Add(titleBar);
            // Dock=Fill로 두면 같은 Fill인 main과 남는 공간을 나눠 가지려 해서 헤더·사이드바까지
            // 못 덮으므로, 창 전체를 직접 덮도록 경계를 맞추고 크기 변할 때마다 다시 맞춥니다.
            sheet.Bounds = ClientRectangle;
            Controls.Add(sheet);
            sheet.BringToFront();
            Resize += (s, e) => sheet.Bounds = ClientRectangle;
        }

        private Card ConnectionCard(int width)
        {
            var card = new Card(Lang.T("서버 연결", "服务器连接", "Server connection"), width);
            card.Put(Small(Lang.T("비밀번호", "密码", "Password")), 2);
            passwordBox.Box.UseSystemPasswordChar = true;
            passwordBox.Box.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                if (client == null) Connect(ServerAddress, passwordBox.Box.Text);
            };
            card.Put(passwordBox, 10);
            connectButton.Click += (s, e) =>
            {
                if (client == null) { Track("connect"); Connect(ServerAddress, passwordBox.Box.Text); }
                else { Track("disconnect"); Disconnect(Lang.T("연결 안 됨", "未连接", "Not connected")); }
            };
            card.Put(connectButton, 6);
            card.Put(otherServerCheck, 4);

            // 서버 주소 칸은 '다른 서버 주소 사용'을 켠 경우에만 보입니다.
            addressBox.Box.AccessibleName = Lang.T("서버 주소", "服务器地址", "Server address");
            card.Put(addressBox, 4);
            // 기본은 접어 둡니다. 비밀번호가 아직 없으면 펼쳐서 시작합니다.
            card.MakeCollapsible(settings.GetPassword().Length > 0);
            int open = addressBox.Bottom + Theme.Px(2);
            int closed = addressBox.Top - Theme.Px(2);
            Action arrange = () =>
            {
                addressBox.Visible = otherServerCheck.Checked;
                card.SetBodyHeight(otherServerCheck.Checked ? open : closed);
            };
            otherServerCheck.CheckedChanged += (s, e) =>
            {
                if (otherServerCheck.Checked && addressBox.Box.Text.Trim().Length == 0)
                    addressBox.Box.Text = DefaultServer.Address;
                arrange();
            };
            arrange();
            connectionCard = card;
            return card;
        }

        /// <summary>접속할 서버 주소. 따로 정하지 않았으면 앱에 넣어 둔 주소입니다.</summary>
        public string ServerAddress
        {
            get
            {
                string other = otherServerCheck.Checked ? addressBox.Box.Text.Trim() : "";
                return other.Length > 0 ? other : DefaultServer.Address;
            }
        }

        // 앱에 넣어 둔 주소는 저장하지 않아, 새 버전에서 주소가 바뀌면 따라갑니다.
        private static string AddressToSave(string address)
        {
            string trimmed = address.Trim();
            return trimmed == DefaultServer.Address ? "" : trimmed;
        }

        private Section OverlayCard(int width)
        {
            var card = new Section(Lang.T("게임 위 오버레이", "游戏悬浮字幕", "Overlay on game"), width);
            overlayButton.Click += (s, e) => { Track("overlayToggle"); ToggleOverlay(); };
            // "VRChat 채팅창으로 보내기"(마이크 설정 안)와 다른 기능이라는 걸 분명히 합니다.
            new ToolTip().SetToolTip(overlayButton, Lang.T(
                "이 PC 화면에만 뜨는 창입니다. VRChat 채팅창에 직접 보내려면 마이크 설정의 다른 토글을 쓰세요.",
                "仅在本机屏幕显示的窗口。要直接发到 VRChat 聊天框，请用麦克风设置里的另一个开关。",
                "A window shown only on this PC's screen. To send directly to the VRChat chatbox, use the other toggle in mic settings."));
            card.Put(overlayButton, 8);
            card.Put(clickCheck, 0);
            card.Put(topCheck, 0);
            card.Put(outlineCheck, 6);

            var sizeRow = new Panel { Height = Theme.Px(30) };
            var sizeLabel = Small(Lang.T("글자 크기", "字体大小", "Text size"));
            sizeLabel.SetBounds(0, 0, Theme.Px(120), Theme.Px(30));
            sizeLabel.TextAlign = ContentAlignment.MiddleLeft;
            sizeBox.Left = card.Inner - sizeBox.Width;
            sizeRow.Controls.Add(sizeLabel);
            sizeRow.Controls.Add(sizeBox);
            card.Put(sizeRow, 6);

            opacityLabel.Height = Theme.Px(20);
            opacityLabel.ForeColor = Theme.Muted;
            card.Put(opacityLabel, 0);
            card.Put(opacityBar, 8);

            var colors = new Panel { Height = Theme.Px(32) };
            var reset = new RoundButton { Text = Lang.T("초기화", "重置", "Reset") };
            // 4등분 고정 폭이면 中文·English 글("Original"/"Background" 등)이 잘립니다 — 글
            // 길이에 맞춰 폭을 정하고 나란히 놓습니다.
            RoundButton[] buttons = { textColorButton, originalColorButton, backColorButton, reset };
            int x = 0;
            foreach (RoundButton b in buttons)
            {
                b.AutoWidth(Theme.Px(32), Theme.Px(8));
                b.SetBounds(x, 0, b.Width, Theme.Px(32));
                x += b.Width + Theme.Px(6);
                colors.Controls.Add(b);
            }
            ColorPicker(textColorButton, Lang.T("글자색", "文字颜色", "Text color"),
                () => settings.TextColor, value => settings.TextColor = value);
            ColorPicker(originalColorButton, Lang.T("원문색", "原文颜色", "Original color"),
                () => settings.OriginalColor, value => settings.OriginalColor = value);
            ColorPicker(backColorButton, Lang.T("배경색", "背景颜色", "Background color"),
                () => settings.BackColor, value => settings.BackColor = value);
            card.Put(colors, 4);

            new ToolTip().SetToolTip(reset, Lang.T("색과 배경 불투명도, 테두리를 기본값으로 되돌립니다.", "将颜色、背景不透明度和描边恢复默认值。",
                "Resets the color, background opacity, and outline to defaults."));
            reset.Click += (s, e) =>
            {
                // 색상 버튼들과 나란히 있어 실수로 누르기 쉬우므로, 되돌릴 수 없는 동작이라 한 번 물어봅니다.
                DialogResult confirm = MessageBox.Show(this,
                    Lang.T("글자색·원문색·배경색·불투명도·테두리를 기본값으로 되돌립니다. 되돌릴 수 없습니다. 계속할까요?",
                        "将文字颜色、原文颜色、背景颜色、不透明度、描边恢复为默认值，无法撤销。要继续吗？",
                        "This resets the text color, original color, background color, opacity, and outline to defaults. This cannot be undone. Continue?"),
                    Lang.T("색상 초기화", "重置颜色", "Reset colors"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (confirm != DialogResult.Yes) return;
                Track("resetColors");
                settings.ResetColors();
                loading = true;
                opacityBar.Value = settings.BackgroundOpacity;
                outlineCheck.Checked = settings.Outline;
                loading = false;
                ShowColors();
                OptionChanged(s, e);
            };
            return card;
        }

        private Card RtssCard(int width)
        {
            var card = new Card(Lang.T("독점 전체화면 (RTSS)", "独占全屏 (RTSS)", "Exclusive fullscreen (RTSS)"), width);
            card.Put(rtssCheck, 0);
            card.Put(rtssImageCheck, 4);
            card.Put(plainOverlayCheck, 4);
            var plainOverlayHint = Small(Lang.T(
                "발로란트는 자동으로 감지해 알아서 전환하니 끄셔도 됩니다 — 그 밖에 RTSS가 아예 안 붙는 게임이 있을 때만 켜세요. "
                + "VRC 모드와 무관하게, RTSS 대신 일반 오버레이 창만 씁니다.",
                "无畏契约会自动识别并切换，这个开关可以关闭 —— 仅当还有其他 RTSS 完全无法挂接的游戏时才开启。"
                + "与 VRC 模式无关，只用普通悬浮窗而不用 RTSS。",
                "Valorant is now detected automatically, so you can leave this off — turn it on only for some other game where RTSS can't attach at all. "
                + "Regardless of VRC mode, this uses only a plain overlay window instead of RTSS."));
            plainOverlayHint.ForeColor = Theme.Muted;
            card.Put(plainOverlayHint, 2);
            var scaleRow = new Panel { Height = Theme.Px(30) };
            var scaleLabel = Small(Lang.T("그림 크기 (%)", "图片大小 (%)", "Image size (%)"));
            scaleLabel.SetBounds(0, 0, Theme.Px(130), Theme.Px(30));
            scaleLabel.TextAlign = ContentAlignment.MiddleLeft;
            rtssScaleBox.Left = card.Inner - rtssScaleBox.Width;
            scaleRow.Controls.Add(scaleLabel);
            scaleRow.Controls.Add(rtssScaleBox);
            card.Put(scaleRow, 6);
            card.Put(Small(Lang.T("자막 위치 (끌어서 옮기기)", "字幕位置（拖动调整）", "Caption position (drag to move)")), 2);
            card.Put(rtssPad, 6);
            var buttons = new Panel { Height = Theme.Px(34) };
            var home = new RoundButton { Text = Lang.T("아래 가운데로", "底部居中", "Center bottom") };
            home.Click += (s, e) => rtssPad.Reset();
            int half = (card.Inner - Theme.Px(6)) / 2;
            home.SetBounds(0, 0, half, Theme.Px(34));
            appButton.SetBounds(half + Theme.Px(6), 0, card.Inner - half - Theme.Px(6), Theme.Px(34));
            appButton.Click += (s, e) =>
            {
                UpdateAppButton();
                Track(rtssMissing ? "installRtss" : "appFilter");
                if (rtssMissing) InstallRtss(false);
                else ShowAppFilter();
            };
            buttons.Controls.Add(home);
            buttons.Controls.Add(appButton);
            card.Put(buttons, 4);
            var keys = Small(Lang.T("게임 중: Ctrl+Alt+방향키, Ctrl+Alt+Home", "游戏中：Ctrl+Alt+方向键 / Home",
                "In-game: Ctrl+Alt+Arrow keys, Ctrl+Alt+Home"));
            keys.Font = Theme.Ui(8.5f);
            card.Put(keys, 4);
            rtssLabel.Height = Theme.Px(38);
            rtssLabel.ForeColor = Theme.Muted;
            rtssLabel.Font = Theme.Ui(8.5f);
            card.Put(rtssLabel, 2);
            // 항상 접힌 채로 시작합니다(쓰든 안 쓰든). 켜면 펼칩니다.
            card.MakeCollapsible(true);
            rtssCheck.CheckedChanged += (s, e) => { if (rtssCheck.Checked) card.Collapsed = false; };
            return card;
        }

        private Control Toolbar()
        {
            var bar = new Panel { Dock = DockStyle.Top, Height = Theme.Px(46) };
            // 中文·English 등 글이 길어지면 오른쪽 버튼 줄이 넓어지는데, title을 그냥 절대좌표로
            // 두면 그 줄과 겹칩니다. Dock=Fill로 두고 나머지 공간만 차지하게 하고(넘치면
            // AutoEllipsis로 잘림), right를 title보다 먼저 추가해 오른쪽 폭을 먼저 확보합니다.
            var title = new Label
            {
                Text = Lang.T("번역 기록", "翻译记录", "Translation log"), Font = Theme.Ui(11f, true),
                ForeColor = Theme.Text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(Theme.Px(2), 0, 0, 0), AutoEllipsis = true
            };
            var right = new FlowLayoutPanel
            {
                Dock = DockStyle.Right, AutoSize = true, WrapContents = false,
                Padding = new Padding(0, Theme.Px(4), 0, 0)
            };
            // 폭은 SetTexts()의 AutoWidth()가 글 길이에 맞춰 정합니다(中文·English가 더 길어도
            // 안 잘리게).
            originalCheck.Height = myLanguageCheck.Height = Theme.Px(32);
            originalCheck.Margin = myLanguageCheck.Margin = new Padding(Theme.Px(6), 0, Theme.Px(6), 0);
            var full = new RoundButton { Icon = "", Text = Lang.T("전체화면", "全屏", "Fullscreen") };
            full.AutoWidth(Theme.Px(32));
            new ToolTip().SetToolTip(full, "F11");
            var people = new RoundButton { Icon = "", Text = Lang.T("사용자", "用户", "Users") };
            people.AutoWidth(Theme.Px(32));
            new ToolTip().SetToolTip(people, Lang.T("사용자별 표시 이름과 색 바꾸기", "修改各用户的显示名称和颜色",
                "Change each user's display name and color"));
            people.Margin = new Padding(Theme.Px(4), 0, 0, 0);
            people.Click += (s, e) => ShowSpeakers(null);
            var clear = new RoundButton { Icon = "", Text = Lang.T("지우기", "清空", "Clear") };
            clear.AutoWidth(Theme.Px(32));
            full.Margin = clear.Margin = new Padding(Theme.Px(4), 0, 0, 0);
            full.Click += (s, e) => OpenLogView();
            clear.Click += (s, e) =>
            {
                DialogResult confirm = MessageBox.Show(this,
                    Lang.T("지금까지의 번역 기록을 모두 지웁니다. 되돌릴 수 없습니다. 계속할까요?",
                        "将清空目前为止的全部翻译记录，无法撤销。要继续吗？",
                        "This clears the whole translation log so far. It can't be undone. Continue?"),
                    Lang.T("기록 지우기", "清空记录", "Clear log"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (confirm != DialogResult.Yes) return;
                store.Clear();
                Render();
            };
            right.Controls.Add(originalCheck);
            right.Controls.Add(myLanguageCheck);
            right.Controls.Add(people);
            right.Controls.Add(full);
            right.Controls.Add(clear);
            bar.Controls.Add(right);
            bar.Controls.Add(title);
            return bar;
        }

        private static Label Small(string text)
        {
            return new Label { Text = text, Height = Theme.Px(20), ForeColor = Theme.Muted };
        }

        private void ColorPicker(RoundButton button, string title, Func<int> get, Action<int> set)
        {
            bool closing = false; // 열려 있던 같은 버튼을 다시 눌러 닫는 중
            button.MouseDown += (s, e) =>
                closing = closedPickerButton == button && unchecked(Environment.TickCount - pickerClosedAt) < 250;
            button.Click += (s, e) =>
            {
                bool wasOpen = picker != null && pickerButton == button;
                if (picker != null) picker.Finish(false);
                if (!wasOpen && !closing) OpenColorPicker(button, title, get, set);
                closing = false;
            };
        }

        private void OpenColorPicker(RoundButton button, string title, Func<int> get, Action<int> set)
        {
            var popup = new ColorPopup(title, Color.FromArgb(get()), settings.RecentColors);
            picker = popup;
            pickerButton = button;
            popup.Picked += color =>
            {
                set(color.ToArgb());
                ShowColors();
                if (!colorTimer.Enabled) colorTimer.Start();
            };
            popup.Deactivate += (s, e) =>
            {
                // 바깥을 눌렀습니다. 고른 색을 두고 닫습니다.
                closedPickerButton = button;
                pickerClosedAt = Environment.TickCount;
                if (!popup.IsDisposed && popup.IsHandleCreated)
                    popup.BeginInvoke(new Action(() => popup.Finish(false)));
            };
            popup.FormClosed += (s, e) =>
            {
                if (popup.Cancelled) set(popup.Original.ToArgb());
                else if (popup.Current != popup.Original)
                    ColorPopup.Remember(settings.RecentColors, popup.Current.ToArgb());
                if (picker == popup) picker = null;
                colorTimer.Stop();
                ShowColors();
                Render();
                settings.Save(settingsPath);
            };
            // 색 버튼 줄이 있는 카드의 오른쪽에, 누른 버튼의 높이에 맞춰 놓습니다.
            Control row = button.Parent;
            var anchor = new Rectangle(row.PointToScreen(Point.Empty).X, button.PointToScreen(Point.Empty).Y,
                row.Width, button.Height);
            popup.Location = ColorPopup.Place(anchor, popup.Size,
                Screen.FromControl(this).WorkingArea, Theme.Px(22));
            popup.Show(this);
        }

        private void SwitchLanguage(string language)
        {
            settings.Language = language;
            Lang.Use(language);
            Restart = new Handover
            {
                Store = store, Connect = client != null, Overlay = overlay != null,
                Location = Location
            };
            reallyClosing = true; // 언어를 바꿔 다시 여는 것이라, 트레이로 숨기지 않고 실제로 닫습니다.
            Close();
        }

        // 1, 0.7 배 같은 중간값이 안 남도록, 정해 둔 단계로만 오르내립니다.
        private static readonly float[] ZoomSteps = { 0.7f, 0.8f, 0.9f, 1f, 1.1f, 1.2f, 1.3f };

        /// <summary>direction: +1(확대)/-1(축소)/0(100%로 초기화). 언어 전환과 같은 방식으로
        /// (상태를 넘기고) 창을 다시 열어 전체 화면을 새 배율로 다시 그립니다.</summary>
        private void ChangeZoom(int direction)
        {
            float newZoom;
            if (direction == 0) newZoom = 1f;
            else
            {
                int closest = 0;
                for (int i = 1; i < ZoomSteps.Length; i++)
                    if (Math.Abs(ZoomSteps[i] - Theme.Zoom) < Math.Abs(ZoomSteps[closest] - Theme.Zoom)) closest = i;
                int next = Math.Max(0, Math.Min(ZoomSteps.Length - 1, closest + direction));
                newZoom = ZoomSteps[next];
            }
            if (Math.Abs(newZoom - Theme.Zoom) < 0.001f) return;
            settings.Zoom = newZoom; // 한 번 직접 고르면, 화면 크기로 자동 짐작하던 것 대신 이 값을 기억합니다.
            settings.Save(settingsPath);
            Restart = new Handover
            {
                Store = store, Connect = client != null, Overlay = overlay != null,
                Location = Location
            };
            reallyClosing = true;
            Close();
        }

        /// <summary>색 버튼에 지금 색을 보여줍니다.</summary>
        private void ShowColors()
        {
            textColorButton.Dot = Color.FromArgb(settings.TextColor);
            originalColorButton.Dot = Color.FromArgb(settings.OriginalColor);
            backColorButton.Dot = Color.FromArgb(settings.BackColor);
            textColorButton.Invalidate();
            originalColorButton.Invalidate();
            backColorButton.Invalidate();
        }

        // ---- 연결 ----

        public void Connect(string address, string password)
        {
            if (address.Trim().Length == 0)
            {
                SetStatus(Lang.T("서버 주소를 입력하세요", "请输入服务器地址",
                    "Please enter a server address"), false);
                return;
            }
            Uri uri = CaptionClient.ParseAddress(address);
            if (uri == null)
            {
                SetStatus(Lang.T("주소 형식이 잘못되었습니다. 예: 192.168.0.10", "地址格式错误，例如 192.168.0.10",
                    "Invalid address format. Example: 192.168.0.10"), false);
                return;
            }
            if (password.Length < 6 || !IsPlainAscii(password))
            {
                SetStatus(Lang.T("비밀번호는 6자 이상의 영문·숫자·기호입니다", "密码须为 6 位以上的字母、数字或符号",
                    "Password must be at least 6 letters, digits, or symbols"), false);
                return;
            }
            Disconnect(Lang.T("연결 중", "正在连接", "Connecting"));

            settings.Address = AddressToSave(address);
            settings.SetPassword(password);
            settings.Save(settingsPath);

            // 서버 로그에 주소 대신 이름이 보이도록 알려 줍니다.
            client = new CaptionClient(uri, password) { ProfileName = MicNickname };
            client.StateChanged += (sender, state, text) => OnUi(sender, () =>
            {
                SetStatus(text, state == ConnectionState.Connected);
                if (state == ConnectionState.Disconnected) Disconnect(text);
                UpdatePresence(); // 다시 연결한 경우에는 새로 알립니다.
            });
            client.Translated += (sender, translation) => OnUi(sender, () =>
            {
                untranslatedSince = null;
                store.Add(translation);
                Render();
                SendToVrcChatbox(translation);
            });
            client.Members += (sender, users) => OnUi(sender, () =>
            {
                roomUsers = users;
                RememberVrcUsers(users);
                UpdateRoom();
            });
            client.FriendRooms += (sender, rooms) => OnUi(sender, () =>
            {
                friendRooms = rooms;
                vrcCard.DisplayFriends(friendRooms.Count);
            });
            client.Heard += (sender, text, error) => OnUi(sender, () =>
            {
                voice.Heard(text, error);
                UpdateMic();
            });
            client.HealthReceived += (sender, health) => OnUi(sender, () => DisplayHealth(health));
            client.UpdateReceived += (sender, version, notes, data, error) =>
                OnUi(sender, () => DisplayUpdate(version, notes, data, error));
            client.SourceSeen += sender => OnUi(sender, () =>
            {
                if (untranslatedSince == null) untranslatedSince = DateTime.Now;
            });
            client.SourceTranslationReceived += (sender, src, original, text, engine, error) =>
                OnUi(sender, () => DisplaySourceTranslation(src, original, text, error));
            connectButton.Text = Lang.T("연결 끊기", "断开连接", "Disconnect");
            connectButton.Primary = false;
            client.Start();
        }

        private void Disconnect(string text)
        {
            if (client != null) client.Stop();
            client = null;
            untranslatedSince = null;
            connectButton.Text = Lang.T("연결", "连接", "Connect");
            connectButton.Primary = true;
            SetStatus(text, false);
            if (updateToast != null) updateToast.Close();
            UpdatePresence();
            healthPending = false;
            updatePending = false;
        }

        // ---- 서버 점검 ----

        private static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(5);

        /// <summary>"서버 점검" 버튼을 직접 눌러 본 적이 없어도, 연결돼 있는 동안은 가동 상태가
        /// 늘 보이도록 일정 간격으로 알아서 물어봅니다. 이미 묻는 중이면 겹쳐 묻지 않습니다.</summary>
        private void AutoRequestHealth()
        {
            CaptionClient current = client;
            if (current == null || !current.IsReady || !current.SupportsHealth) return;
            if (healthPending) return;
            if (DateTime.Now - lastAutoHealth < AutoHealthInterval) return;
            lastAutoHealth = DateTime.Now;
            RequestHealth();
        }

        /// <summary>서버(봇)가 이상해 보일 때 상태를 물어봅니다.</summary>
        private void RequestHealth()
        {
            CaptionClient current = client;
            if (current == null || !current.IsReady)
            {
                SetHealthStatus(Theme.Warning, Lang.T("먼저 서버에 연결하세요", "请先连接服务器", "Connect to the server first"));
                return;
            }
            if (!current.SupportsHealth)
            {
                SetHealthStatus(Theme.Warning, Lang.T(
                    "서버가 지원하지 않습니다. 서브컴의 봇 파일을 새 것으로 바꾸세요",
                    "服务器不支持，请更新机器人文件",
                    "Not supported by the server. Please update the bot files on the server PC"));
                return;
            }
            if (!current.SendHealth()) return;
            healthPending = true;
            healthRequestedAt = DateTime.Now;
            SetHealthStatus(Theme.Muted, Lang.T("점검 요청을 보냈습니다", "已发送点检请求", "Health check request sent"));
        }

        /// <summary>너무 오래 답이 없으면 안내로 바꿉니다. 매초 불립니다.</summary>
        private void UpdateHealthTimeout()
        {
            if (!healthPending || DateTime.Now - healthRequestedAt < HealthTimeout) return;
            healthPending = false;
            SetHealthStatus(Theme.Warning, Lang.T(
                "응답이 없습니다. 봇이 멈췄거나 새 버전이 필요할 수 있습니다. 서브컴에서 봇을 다시 켜 보세요",
                "没有响应，可能已卡住或需要更新版本，请到服务器电脑上重启机器人",
                "No response. The bot may be stuck or need an update — try restarting it on the server PC"));
        }

        private void SetHealthStatus(Color color, string text)
        {
            healthStatusColor = color;
            healthStatusText = text;
        }

        private void DisplayHealth(ServerHealth health)
        {
            healthPending = false;
            var lines = new System.Collections.Generic.List<string>
            {
                Lang.T("버전 " + health.Version + " · 가동 " + Elapsed(health.UptimeSeconds),
                    "版本 " + health.Version + " · 运行 " + Elapsed(health.UptimeSeconds),
                    "Version " + health.Version + " · Up " + Elapsed(health.UptimeSeconds)),
                Lang.T(
                    "접속 " + health.Clients + "명 (수신 " + health.Receivers + ", 번역 기기 " + health.Translators + ")",
                    "已连接 " + health.Clients + " 个（接收 " + health.Receivers + "，翻译设备 " + health.Translators + "）",
                    "Connected " + health.Clients + " (receivers " + health.Receivers + ", translation devices " + health.Translators + ")")
            };
            bool warning = false;
            if (health.Translators == 0)
            {
                lines.Add(Lang.T("번역 기기가 없어 봇의 기본 번역(Google)을 씁니다",
                    "没有翻译设备，正在使用机器人的默认翻译（Google）",
                    "No translation device — using the bot's default translation (Google)"));
                warning = true;
            }
            if (!health.VoiceSupported)
            {
                lines.Add(Lang.T("마이크 인식 기능이 꺼져 있습니다 (stt.py 확인 필요)",
                    "麦克风识别功能未开启（需检查 stt.py）",
                    "Microphone recognition is off (check stt.py)"));
                warning = true;
            }
            if (health.BlockedAddresses > 0)
            {
                lines.Add(Lang.T("비밀번호를 여러 번 틀려 차단된 주소 " + health.BlockedAddresses + "곳",
                    "因密码多次错误被阻止的地址 " + health.BlockedAddresses + " 个",
                    health.BlockedAddresses + " address(es) blocked for repeated wrong passwords"));
                warning = true;
            }
            SetHealthStatus(warning ? Theme.Warning : Theme.Good, string.Join("\n", lines));
        }

        private static string Elapsed(int totalSeconds)
        {
            int hours = totalSeconds / 3600;
            int minutes = totalSeconds % 3600 / 60;
            if (hours > 0) return Lang.T(hours + "시간 " + minutes + "분", hours + " 小时 " + minutes + " 分钟", hours + "h " + minutes + "m");
            if (minutes > 0) return Lang.T(minutes + "분", minutes + " 分钟", minutes + "m");
            return Lang.T("1분 미만", "不到 1 分钟", "Under 1 minute");
        }

        // ---- 앱 업데이트 ----

        private static readonly TimeSpan UpdateTimeout = TimeSpan.FromSeconds(10);

        /// <summary>완전히 다시 연결하지 않고도, 환경설정을 열 때마다 서버에 새 버전이 있는지 가볍게 물어봅니다.</summary>
        private void CheckForUpdate()
        {
            CaptionClient current = client;
            if (current != null && current.IsReady) current.SendCheckUpdate();
        }

        /// <summary>
        /// 화면 사용성을 나중에 개선하려고, 어떤 버튼을 눌렀는지 정도만 아주 가볍게 서버로 보냅니다.
        /// 무슨 말을 했는지, 음성 내용은 전혀 포함하지 않습니다. 연결 안 돼 있으면 그냥 무시합니다.
        /// </summary>
        private void Track(string name)
        {
            CaptionClient current = client;
            if (current != null) current.SendUiEvent(name);
        }

        /// <summary>환경설정 창의 "지금 확인" 버튼용 — 바로 다시 물어보고, 짧게 "확인 중"을 보여줍니다.</summary>
        private void RequestCheckUpdate()
        {
            Track("requestCheckUpdate");
            CaptionClient current = client;
            if (current == null || !current.IsReady)
            {
                SetUpdateStatus(Theme.Warning, Lang.T("연결되어 있지 않습니다", "未连接", "Not connected"));
                return;
            }
            current.SendCheckUpdate();
            SetUpdateStatus(Theme.Muted, Lang.T("확인 중...", "正在确认...", "Checking..."));
            var clear = new System.Windows.Forms.Timer { Interval = 2000 };
            clear.Tick += (s, e) => { clear.Stop(); clear.Dispose(); SetUpdateStatus(Theme.Muted, ""); };
            clear.Start();
        }

        // 켜 둔 채로 오래 두는 경우에도(환경설정을 열지 않아도) 5분마다 한 번씩 새 버전이 있는지
        // 다시 물어봐서, 있으면 구석 토스트로 알립니다(MaybeShowUpdateToast가 매초 LatestVersion을 봅니다).
        private const int UpdateCheckIntervalSeconds = 300;

        private void PeriodicUpdateCheck()
        {
            updateCheckTicks++;
            if (updateCheckTicks < UpdateCheckIntervalSeconds) return;
            updateCheckTicks = 0;
            CheckForUpdate();
        }

        // ---- 로컬 창구(VR 대시보드 패널 등) ----

        private System.Collections.Generic.IDictionary<string, object> GetLocalControlState()
        {
            return new System.Collections.Generic.Dictionary<string, object>
            {
                { "overlayCenterX", settings.OverlayCenterX },
                { "overlayBottom", settings.OverlayBottom },
                { "fontSize", sizeBox.Value },
                { "showOriginal", originalCheck.Checked },
                { "sendVrcChatbox", settings.SendVrcChatbox },
                { "voiceLanguage", string.IsNullOrEmpty(settings.VoiceLanguage) ? MicForm.DefaultLanguage : settings.VoiceLanguage },
                // 손목 패널에서 VR 자막 켜기/끄기, 읽을 번역 언어, 마이크 무음/전체전송까지 만질 수 있도록
                // (사용자 요청: "VR 손목 오버레이에서 설정을 만질 수 있는 기능") 네 항목 추가.
                { "vrOn", settings.VrOn },
                { "myLanguage", MyLanguageCode() },
                { "micOn", voice.Running },
                { "micBroadcastAll", settings.MicBroadcastAll },
            };
        }

        private void ApplyLocalControlState(System.Collections.Generic.IDictionary<string, object> message)
        {
            object value;
            bool moved = false;
            if (message.TryGetValue("overlayCenterX", out value) && value != null)
            {
                settings.OverlayCenterX = Convert.ToInt32(value);
                moved = true;
            }
            if (message.TryGetValue("overlayBottom", out value) && value != null)
            {
                settings.OverlayBottom = Convert.ToInt32(value);
                moved = true;
            }
            // 켜져 있는 오버레이에 새 위치를 바로 적용합니다(껐다 다시 켜는 것과 같은 방법).
            if (moved && overlay != null) { ToggleOverlay(); ToggleOverlay(); }

            if (message.TryGetValue("fontSize", out value) && value != null)
                sizeBox.Value = Convert.ToInt32(value);
            if (message.TryGetValue("showOriginal", out value) && value is bool)
                originalCheck.Checked = (bool)value;
            if (message.TryGetValue("sendVrcChatbox", out value) && value is bool)
                settings.SendVrcChatbox = (bool)value;
            if (message.TryGetValue("voiceLanguage", out value) && (Equals(value, "ko") || Equals(value, "zh") || Equals(value, "en")))
            {
                settings.VoiceLanguage = (string)value;
                MicSettingsChanged();
            }
            if (message.TryGetValue("vrOn", out value) && value is bool)
                settings.VrOn = (bool)value;
            if (message.TryGetValue("myLanguage", out value) && (Equals(value, "ko") || Equals(value, "zh") || Equals(value, "en")))
            {
                settings.MyTranslationLanguage = (string)value;
                SetTexts();
                Render();
                UpdateRtss();
            }
            if (message.TryGetValue("micOn", out value) && value is bool && (bool)value != voice.Running)
                ToggleMic();
            if (message.TryGetValue("micBroadcastAll", out value) && value is bool)
            {
                settings.MicBroadcastAll = (bool)value;
                ResumeMic();
            }
            settings.Save(settingsPath);
        }

        /// <summary>손목에 붙는 작은 VR 설정 패널. 화면 밖(-5000,-5000)에 숨겨 둔 채로 띄워서
        /// 메시지 루프와 DrawToBitmap이 정상 동작하게 하고, SteamVR이 보일 때만 오버레이로
        /// 그 내용을 보여줍니다. 메인 앱의 Settings 객체를 그대로 쓰므로(로컬 IPC로 또 다른
        /// 프로세스와 주고받는 게 아니라 바로 이 폼의 getState/applyState를 호출) 저장 충돌이
        /// 생길 수 없습니다 — SteamVR이 꺼져 있어도 비용은 2초마다 한 번 연결 시도뿐입니다.
        private void StartWristSettingsPanel()
        {
            wristPanel = new WristSettingsPanel(GetLocalControlState, ApplyLocalControlState)
            {
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-5000, -5000),
                ShowInTaskbar = false,
            };
            wristPanel.Show();

            wristOverlay = new WristPanelOverlay(wristPanel);
            bool wristConnected = false;
            wristConnectTimer.Tick += (s, e) =>
            {
                if (wristConnected) { wristConnectTimer.Stop(); return; }
                string error;
                try { error = wristOverlay.Connect(); }
                catch (Exception) { error = "연결 중 오류"; }
                if (error == null)
                {
                    wristConnected = true;
                    wristConnectTimer.Stop();
                    wristRefreshTimer.Start();
                    wristAttachTimer.Start();
                }
            };
            wristAttachTimer.Tick += (s, e) => { try { wristOverlay.TryAttach(); } catch (Exception) { } };
            wristRefreshTimer.Tick += (s, e) =>
            {
                wristPanel.RefreshFromSettings();
                wristOverlay.Refresh();
            };
            wristConnectTimer.Start();
        }

        /// <summary>서버가 알려 준 새 버전의 앱 파일을 받습니다.</summary>
        public void RequestUpdate()
        {
            Track("requestUpdate");
            CaptionClient current = client;
            if (current == null || !current.IsReady || current.LatestVersion == null) return;
            if (!current.SendGetUpdate()) return;
            updatePending = true;
            updateRequestedAt = DateTime.Now;
            SetUpdateStatus(Theme.Muted, Lang.T("받는 중입니다", "正在接收", "Receiving"));
        }

        /// <summary>너무 오래 답이 없으면 안내로 바꿉니다. 매초 불립니다.</summary>
        private void UpdateUpdateTimeout()
        {
            if (!updatePending || DateTime.Now - updateRequestedAt < UpdateTimeout) return;
            updatePending = false;
            SetUpdateStatus(Theme.Warning, Lang.T("응답이 없습니다. 나중에 다시 시도하세요", "没有响应，请稍后重试", "No response. Please try again later"));
        }

        private void DisplayUpdate(string version, string notes, byte[] data, string error)
        {
            updatePending = false;
            if (error != null || data == null || data.Length == 0)
            {
                SetUpdateStatus(Theme.Warning, error ?? Lang.T("받지 못했습니다", "未能接收", "Failed to receive"));
                return;
            }
            // 설정 창이 열려 있으면 그 창을 기준으로 띄웁니다.
            IWin32Window owner = (IWin32Window)Application.OpenForms.OfType<GeneralForm>().FirstOrDefault() ?? this;
            bool agreed = ThemedDialog.Confirm(owner, Lang.T("업데이트 적용", "应用更新", "Apply update"), Lang.T(
                AppInfo.Display(version) + "를 받았습니다 (" + data.Length / 1024 + " KB).\n" +
                (string.IsNullOrEmpty(notes) ? "" : notes + "\n\n") +
                "지금 적용하고 다시 시작할까요? 설정은 그대로 남습니다.",
                "已接收 " + AppInfo.Display(version) + "（" + data.Length / 1024 + " KB）。\n" +
                (string.IsNullOrEmpty(notes) ? "" : notes + "\n\n") +
                "现在应用并重新启动吗？设置会保留。",
                "Received " + AppInfo.Display(version) + " (" + data.Length / 1024 + " KB).\n" +
                (string.IsNullOrEmpty(notes) ? "" : notes + "\n\n") +
                "Apply it and restart now? Your settings will be kept."),
                Lang.T("적용", "应用", "Apply"), Lang.T("취소", "取消", "Cancel"));
            if (!agreed)
            {
                SetUpdateStatus(Theme.Muted, Lang.T("받았지만 적용하지 않았습니다", "已接收但未应用", "Received but not applied"));
                return;
            }
            string problem = ApplyUpdate(data);
            if (problem != null)
            {
                SetUpdateStatus(Theme.Warning, Lang.T("적용하지 못했습니다: ", "应用失败：", "Failed to apply: ") + problem);
                return;
            }
            SetUpdateStatus(Theme.Good, Lang.T("적용했습니다. 다시 시작합니다", "已应用，正在重新启动", "Applied. Restarting"));
            // 창을 하나씩 정리하지 않고 바로 끝냅니다. 실제 교체·재실행은 별도로 띄운 도우미가
            // 이 과정이 끝난 뒤(이 프로세스가 완전히 종료된 뒤) 이어받습니다.
            settings.Save(settingsPath);
            ExitForUpdate();
        }

        /// <summary>업데이트를 적용한 뒤 실제로 앱을 끝내는 방법. 시험할 때 바꿉니다.</summary>
        public Action ExitForUpdate { get; set; }

        /// <summary>
        /// 받은 실행 파일을 임시 위치에 두고, 이 앱이 완전히 끝난 뒤 원래 자리에 그대로 덮어써
        /// 다시 켜는 도우미(PowerShell)를 숨겨서 실행합니다. 자리를 바꾸지 않아(이름 바꾸기 없이
        /// 같은 경로에 덮어쓰기) 바탕화면 바로가기 등이 그대로 유지됩니다. 관리자 권한은 필요 없습니다.
        /// </summary>
        private static string ApplyUpdateReal(byte[] data)
        {
            try
            {
                string current = Application.ExecutablePath;
                string temp = current + ".update";
                File.WriteAllBytes(temp, data);
                string script = Path.Combine(Path.GetTempPath(), "CaptionReceiver-update-" + Guid.NewGuid().ToString("N") + ".ps1");
                File.WriteAllText(script,
                    "param($procId, $target, $source)\n" +
                    "try { Wait-Process -Id $procId -Timeout 20 -ErrorAction SilentlyContinue } catch {}\n" +
                    "Start-Sleep -Milliseconds 300\n" +
                    "for ($i = 0; $i -lt 20; $i++) {\n" +
                    "    try { Copy-Item -LiteralPath $source -Destination $target -Force; break }\n" +
                    "    catch { Start-Sleep -Milliseconds 300 }\n" +
                    "}\n" +
                    "Remove-Item -LiteralPath $source -Force -ErrorAction SilentlyContinue\n" +
                    "Start-Process -FilePath $target\n" +
                    "Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue\n",
                    new UTF8Encoding(false));
                var info = new ProcessStartInfo("powershell.exe",
                    "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\" " +
                    Process.GetCurrentProcess().Id + " \"" + current + "\" \"" + temp + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process.Start(info)) { }
                return null;
            }
            catch (Exception error)
            {
                return error.Message;
            }
        }

        private void SetUpdateStatus(Color color, string text)
        {
            updateStatusColor = color;
            updateStatusText = text;
        }

        /// <summary>
        /// 환경설정을 열지 않아도, 서버가 새 버전을 알리면 메인 창 구석에 작은 알림을 띄웁니다.
        /// 환경설정이 이미 열려 있거나, 받는 중이거나, 이 버전은 이미 "나중에"로 넘겼으면 띄우지 않습니다.
        /// </summary>
        public void MaybeShowUpdateToast()
        {
            string latest = LatestVersion;
            if (latest == null || latest == dismissedUpdateVersion) return;
            if (updatePending || generalForm != null) return;
            if (updateToast != null)
            {
                if (updateToast.Version == latest) return;
                updateToast.Close();
            }
            updateToast = new UpdateToast(latest, RequestUpdate, () => { dismissedUpdateVersion = latest; });
            updateToast.FormClosed += (s, e) => { updateToast = null; };
            updateToast.Show(this);
            PositionUpdateToast();
        }

        private void PositionUpdateToast()
        {
            if (updateToast == null || updateToast.IsDisposed) return;
            updateToast.Location = new Point(
                Right - updateToast.Width - Theme.Px(16), Bottom - updateToast.Height - Theme.Px(16));
        }

        private static bool IsPlainAscii(string text)
        {
            foreach (char c in text)
                if (c < 0x21 || c > 0x7e) return false;
            return true;
        }

        /// <summary>작업 스레드의 알림을 화면 스레드에서 처리합니다. 이전 연결의 알림은 버립니다.</summary>
        private void OnUi(CaptionClient sender, Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(() => { if (sender == client) action(); }));
            }
            catch (InvalidOperationException)
            {
                // 창이 닫히는 중입니다.
            }
        }

        private bool lastConnected;
        public bool Connected { get { return lastConnected; } }

        private void SetStatus(string text, bool connected)
        {
            lastConnected = connected;
            status.Set(text, connected ? Theme.Good : Theme.Warning);
            if (!connected) hintLabel.Text = "";
        }

        private void UpdateHint()
        {
            bool waiting = untranslatedSince != null && DateTime.Now - untranslatedSince.Value > TimeSpan.FromSeconds(10);
            hintLabel.ForeColor = waiting ? Theme.Warning : Theme.Muted;
            hintLabel.Text = waiting ? Lang.T("문장은 오는데 번역이 없습니다. 태블릿 앱을 기본 화면에 두세요.", "收到原文但没有译文，请让平板应用停留在主界面。",
                "Original text is arriving but no translation. Keep the tablet app on its main screen.") : "";
        }

        // ---- 표시 ----

        private void OptionChanged(object sender, EventArgs e)
        {
            if (loading) return;
            SaveOptions();
            Render();
        }

        private void SaveOptions()
        {
            settings.Address = otherServerCheck.Checked ? AddressToSave(addressBox.Box.Text) : "";
            settings.ShowOriginal = originalCheck.Checked;
            settings.KoreanOnly = myLanguageCheck.Checked;
            settings.ClickThrough = clickCheck.Checked;
            settings.KeepOnTop = topCheck.Checked;
            settings.Outline = outlineCheck.Checked;
            settings.UseRtss = rtssCheck.Checked;
            settings.ForcePlainOverlay = plainOverlayCheck.Checked;
            settings.RtssAsImage = rtssImageCheck.Checked;
            settings.RtssScale = rtssScaleBox.Value;
            settings.FontSize = sizeBox.Value;
            settings.BackgroundOpacity = opacityBar.Value;
        }

        private OverlayStyle CurrentStyle()
        {
            return new OverlayStyle
            {
                ShowOriginal = originalCheck.Checked,
                FontSize = sizeBox.Value,
                TextColor = Color.FromArgb(settings.TextColor),
                OriginalColor = Color.FromArgb(settings.OriginalColor),
                BackColor = Color.FromArgb(settings.BackColor),
                BackgroundOpacity = opacityBar.Value,
                Outline = outlineCheck.Checked,
                ClickThrough = clickCheck.Checked,
                KeepOnTop = topCheck.Checked
            };
        }

        /// <summary>내가 한 말이면(설정이 켜져 있으면) VRChat 챗박스로도 보냅니다. 같은 한 마디가
        /// 중국어·영어 등 여러 언어로 따로따로 도착하므로, 바로바로 보내지 않고 잠깐(묶음 창) 모아
        /// 한 번에 같이 보냅니다 — 안 그러면 나중에 도착한 언어가 먼저 온 걸 덮어써 버립니다.</summary>
        private void SendToVrcChatbox(Translation translation)
        {
            if (!settings.SendVrcChatbox) return;
            string mine = MicNickname;
            if (mine.Length == 0 || translation.Speaker != mine) return;

            if (chatboxOriginal != translation.Original)
            {
                FlushChatbox(); // 다른 발화면, 모아 둔 게 있어도 일단 지금까지 모인 걸로 먼저 보냄
                chatboxOriginal = translation.Original;
            }
            if (!chatboxTexts.Contains(translation.Text)) chatboxTexts.Add(translation.Text);

            if (chatboxFlushTimer == null)
            {
                chatboxFlushTimer = new System.Windows.Forms.Timer { Interval = 700 };
                chatboxFlushTimer.Tick += (s, e) => FlushChatbox();
            }
            chatboxFlushTimer.Stop();
            chatboxFlushTimer.Start(); // 묶음 창 안에 새 언어가 더 도착하면 그만큼 더 기다려 줌
        }

        /// <summary>모아 둔 번역들을 "텍스트1 / 텍스트2 (원문)" 형태로 합쳐 한 번에 챗박스로 보냅니다.</summary>
        private void FlushChatbox()
        {
            if (chatboxFlushTimer != null) chatboxFlushTimer.Stop();
            if (chatboxTexts.Count == 0) return;
            // 상대가 읽는 번역문(들)을 먼저, 원문은 괄호로 뒤에 붙입니다 (상대 입장에서 오인 방지).
            VrcOsc.SendChatbox(string.Join(" / ", chatboxTexts) + " (" + chatboxOriginal + ")");
            VrcOsc.SendTyping(false); // 실제 번역문이 나갔으니 "입력 중" 표시는 끕니다.
            chatboxTexts.Clear();
            chatboxOriginal = null;
        }

        /// <summary>화면에 보여줄 번역. VRC 모드에서는 설정에 따라 내 말을 뺍니다.</summary>
        private System.Collections.Generic.List<Translation> VisibleItems()
        {
            var visible = store.Visible(myLanguageCheck.Checked, MyLanguageCode());
            string mine = MicNickname;
            if (settings.HideOwn && mine.Length > 0)
                visible.RemoveAll(item => item.Speaker == mine);
            return visible;
        }

        private void Render()
        {
            var visible = VisibleItems();
            opacityLabel.Text = Lang.T("배경 불투명도  ", "背景不透明度  ", "Background opacity  ") + opacityBar.Value + "%";
            history.SetItems(visible, originalCheck.Checked);
            if (logForm != null) logForm.View.SetItems(visible, originalCheck.Checked);
            if (overlay != null) overlay.Apply(visible, CurrentStyle());
            UpdateRtss();
        }

        public void OpenLogView()
        {
            if (logForm != null)
            {
                logForm.Activate();
                return;
            }
            logForm = new LogForm(Screen.FromControl(this).Bounds, settings.LogScale);
            logForm.ScaleChanged += value => settings.LogScale = value;
            logForm.FormClosed += (s, e) => logForm = null;
            logForm.View.SetItems(VisibleItems(), originalCheck.Checked);
            logForm.Show(this);
        }

        // ---- RTSS ----

        private void RtssToggled(object sender, EventArgs e)
        {
            if (loading) return;
            if (rtssCheck.Checked && !settings.RtssNoticeAccepted)
            {
                bool agreed = ThemedDialog.Confirm(this, Lang.T("RTSS 사용", "使用 RTSS", "Use RTSS"), Lang.T(
                    "RTSS는 실행 중인 게임 화면에 붙어 글자를 그립니다.\n" +
                    "안티치트가 있는 게임(PUBG 등)은 RTSS를 허용하는지 먼저 확인하세요.\n\n" +
                    "켜면 지금과 앱을 다시 열 때 RTSS를 자동으로 실행합니다. 켤까요?",
                    "RTSS 会挂接到运行中的游戏画面上绘制文字。\n" +
                    "带反作弊的游戏（如 PUBG），请先确认是否允许使用 RTSS。\n\n" +
                    "开启后，现在以及下次打开本应用时会自动启动 RTSS。要开启吗？",
                    "RTSS attaches to the running game's screen to draw text.\n" +
                    "For games with anti-cheat (e.g. PUBG), check first whether RTSS is allowed.\n\n" +
                    "Turning this on starts RTSS now and automatically each time you open the app. Turn it on?"),
                    Lang.T("켜기", "开启", "Turn on"), Lang.T("취소", "取消", "Cancel"));
                if (!agreed)
                {
                    rtssCheck.Checked = false;
                    return;
                }
                settings.RtssNoticeAccepted = true;
            }
            if (rtssCheck.Checked) StartRtss();
            else
            {
                rtss.Clear();
                rtssLabel.Text = "";
            }
            OptionChanged(sender, e);
            settings.Save(settingsPath);
        }

        /// <summary>발로란트(Vanguard)는 이 게임 프로세스에만 RTSS 후킹을 막습니다 — 예전엔 사용자가
        /// "발로란트 등 호환 모드"를 손으로 켜고 꺼야 했는데, 끄는 걸 잊으면 배그 등 RTSS가 멀쩡히
        /// 붙는 다른 독점 전체화면 게임까지 통째로 평범한 창 모드(독점 전체화면 위에 못 그려짐)로
        /// 묶여 버려서 자막이 하나도 안 보이는 문제가 있었습니다(실제로 보고받음). 그래서 이제
        /// 발로란트가 떠 있는지 매초 직접 확인해서 그때만 자동으로 평범한 창으로 전환합니다.
        /// 수동 토글은 혹시 모를 다른 호환 안 되는 게임을 위해 그대로 두되, OR로만 더합니다.
        private static bool ValorantRunning()
        {
            Process[] found = Process.GetProcessesByName("VALORANT-Win64-Shipping");
            foreach (Process process in found) process.Dispose();
            return found.Length > 0;
        }

        private bool NeedPlainOverlay()
        {
            return settings.ForcePlainOverlay || ValorantRunning();
        }

        private void StartRtss()
        {
            rtssStartedAt = DateTime.Now;
            rtssStartResult = RtssStarter();
            UpdateRtss();
        }

        private void UpdateRtss()
        {
            // VRC 모드이거나, 발로란트처럼 RTSS가 안 붙는 게임용으로 강제했으면 쓰지 않습니다.
            if (settings.VrcMode || NeedPlainOverlay()) return;
            if (!rtssCheck.Checked)
            {
                rtssLabel.Text = Lang.T("켜면 RTSS를 자동으로 실행합니다", "开启后自动启动 RTSS", "Turning this on starts RTSS automatically");
                return;
            }
            if (rtssSuspendedByOverlay)
            {
                rtssLabel.Text = Lang.T("오버레이가 꺼져 있어 쉬는 중입니다. 오버레이를 켜면 다시 시작합니다",
                    "悬浮窗已关闭，暂停中。打开悬浮窗后会自动重新开始",
                    "Paused because the overlay is off. It'll resume once the overlay is back on");
                return;
            }
            var visible = store.Visible(myLanguageCheck.Checked, MyLanguageCode());
            string text;
            try
            {
                if (rtssImageCheck.Checked)
                {
                    string image = rtssImage.Tags(visible, CurrentStyle(), rtssScaleBox.Value);
                    RtssGame game = rtss.FindGame() ?? ScreenAsGame();
                    Size shown = rtssImage.DisplaySize;
                    rtssPad.SetScreen((double)game.Width / game.Height,
                        (double)shown.Width * game.Zoom / game.Width,
                        (double)shown.Height * game.Zoom / game.Height);
                    text = RtssPlacement.Tag(game, shown, rtssPad.CenterX, rtssPad.BottomY) + image;
                }
                else
                {
                    text = RtssOsd.Compose(visible, originalCheck.Checked);
                    if (text.Length == 0) text = Lang.T("번역을 기다리는 중", "正在等待翻译", "Waiting for translation");
                }
            }
            catch (Exception error)
            {
                rtssLabel.Text = Lang.T("자막 그림을 만들지 못했습니다: ", "无法生成字幕图片：", "Failed to generate caption image: ") + error.Message;
                return;
            }
            string result = rtss.Show(text);
            if (result == RtssOsd.NotRunning)
            {
                // 사용자가 직접 끈 RTSS는 다시 켜지 않고, 방법만 알려줍니다.
                bool starting = DateTime.Now - rtssStartedAt < RtssStartWait;
                result = starting ? rtssStartResult : Lang.T("RTSS가 꺼져 있습니다. 스위치를 껐다 켜면 다시 실행합니다",
                    "RTSS 未运行。关闭再打开开关即可重新启动", "RTSS is not running. Toggle the switch off and on to restart it");
            }
            rtssLabel.Text = result;
        }

        // ---- VRC 모드 ----

        /// <summary>오른쪽 줄의 버튼들을 오른쪽부터 차례로 붙이고, 왼쪽의 제목(titleLabel)과
        /// 상태 알약(status)이 서로 겹치지 않도록 둘 사이 간격도 맞춥니다. VRC 모드에서는 제목이
        /// " · VRChat"만큼 길어지고, 中文·English 글은 같은 뜻이라도 버튼 폭이 더 넓을 수 있어서,
        /// 보통 폭(340)대로 두면 모자란 자리에서 알약이 마이크 버튼 위로 넘쳐 겹쳐 보였습니다.
        /// 자리가 모자랄 때만 알약 폭을 줄여(글자는 EndEllipsis로 알아서 줄어듦) 항상 제목과
        /// 마이크 버튼 사이에만 있게 합니다.</summary>
        private void PositionHeaderButtons(int headerWidth)
        {
            generalButton.Left = headerWidth - generalButton.Width - Theme.Px(14);
            language.Left = generalButton.Left - language.Width - Theme.Px(8);
            vrcButton.Left = language.Left - vrcButton.Width - Theme.Px(8);
            micSettingsButton.Left = vrcButton.Left - micSettingsButton.Width - Theme.Px(8);
            micButton.Left = micSettingsButton.Left - micButton.Width - Theme.Px(8);

            int minLeft = titleLabel.Right + Theme.Px(12);
            int preferredLeft = micButton.Left - Theme.Px(340) - Theme.Px(8);
            if (preferredLeft >= minLeft)
            {
                status.Width = Theme.Px(340);
                status.Left = preferredLeft;
            }
            else
            {
                status.Left = minLeft;
                status.Width = Math.Max(Theme.Px(60), micButton.Left - Theme.Px(8) - minLeft);
            }
        }

        /// <summary>지금 모드에 맞는 카드와 제목을 보여줍니다.</summary>
        private void ShowMode()
        {
            bool vrc = settings.VrcMode;
            vrcCard.Visible = vrc;
            localCard.Visible = !vrc;
            rtssCard.Visible = !vrc;
            vrcCard.DisplayFocus(settings.VrcFocus);
            vrcButton.Primary = vrc;
            // 색(Primary)만으로는 "지금 켜져 있다"는 게 눈에 잘 안 띈다는 지적이 있어, 툴팁으로도
            // 지금 상태와 눌렀을 때 결과를 분명히 알려줍니다(글자 자체는 시험 코드가 찾으므로 안 바꿉니다).
            vrcButton.AccessibleDescription = vrc
                ? Lang.T("지금 VRChat용 화면입니다. 다시 누르면 기본 화면으로 돌아갑니다.", "现在是 VRChat 界面。再次点击返回默认界面。",
                    "This is the VRChat view now. Click again to go back to the default view.")
                : Lang.T("지금은 기본 화면입니다. 누르면 VRChat용 화면으로 바뀝니다.", "现在是默认界面。点击后切换为 VRChat 界面。",
                    "This is the default view now. Click to switch to the VRChat view.");
            vrcTip.SetToolTip(vrcButton, vrcButton.AccessibleDescription);
            string title = Lang.T("번역 자막 수신", "翻译字幕接收", "Caption Receiver") + (vrc ? " · VRChat" : "");
            titleLabel.Text = title;
            Text = title;
            PositionHeaderButtons(header.Width);
        }

        private void SetVrcMode(bool on)
        {
            if (on) rtss.Clear(); // 보내 둔 RTSS 자막을 지웁니다.
            // VRC 모드를 끄면 마이크도 멈춥니다. 항상 전달할 사람이 있거나, 모두에게 보내기를
            // 켜 뒀으면 계속 보냅니다.
            else if (settings.AlwaysSend.Count == 0 && !settings.MicBroadcastAll) voice.Stop();
            settings.VrcMode = on;
            // "VRChat이 아니어도 모두에게 보내기"는 다른 게임용 로컬 설정이라, VRC 모드에서는
            // 끄는 걸 깜빡여도 자동으로 무시합니다 — 안 그러면 VRChat 안에서도 내 마이크가
            // 방 사람이 아닌 전체에게 새어 나갈 수 있습니다.
            voice.Elsewhere = ElsewhereFlag();
            ShowMode();
            SaveOptions();
            settings.Save(settingsPath);
            Render();
            if (on)
            {
                UpdateVrc();
                ResumeMic();
            }
            else
            {
                UpdatePresence(); // 방에서 빠진다고 알립니다.
                UpdateMic();
                if (rtssCheck.Checked) StartRtss();
            }
        }

        // ---- 마이크 보내기 ----

        private string MicNickname
        {
            get
            {
                string name = (settings.MicName ?? "").Trim();
                return name.Length > 0 ? name : settings.VrcName ?? "";
            }
        }

        /// <summary>"번역만 보기"를 켰을 때 남길 방향("ko"/"zh"/"en"). 화면 버튼 글자(한국어/中文/
        /// English)가 아니라 설정에서 따로 고른 "읽고 싶은 번역 언어"를 따릅니다 — 비어 있으면
        /// (아직 안 골랐으면) 예전처럼 화면 언어를 기본값으로 씁니다.</summary>
        private string MyLanguageCode()
        {
            return string.IsNullOrEmpty(settings.MyTranslationLanguage)
                ? MicForm.DefaultLanguage : settings.MyTranslationLanguage;
        }

        /// <summary>"VRChat이 아니어도 모두에게 보내기"는 다른 게임(디스코드를 못 쓸 때 직접 전송)용
        /// 로컬 설정이라, VRC 모드 중에는 끄는 걸 깜빡여도 자동으로 꺼진 것으로 봅니다 — 안 그러면
        /// VRChat 방 안에서도 서버에 "모두에게 보내기"로 알려 방 밖으로 마이크가 새어 나갈 수 있습니다.</summary>
        private bool EffectiveBroadcastAll()
        {
            return !settings.VrcMode && settings.MicBroadcastAll;
        }

        /// <summary>"항상 전달할 사람"은 VRC 모드 안팎 모두에서 적용되는 반면, 모두에게 보내기는
        /// EffectiveBroadcastAll()로 VRC 모드 중엔 빠집니다.</summary>
        private bool ElsewhereFlag()
        {
            return settings.AlwaysSend.Count > 0 || EffectiveBroadcastAll();
        }

        private void ApplyMicSettings()
        {
            voice.Nickname = MicNickname;
            voice.Language = string.IsNullOrEmpty(settings.VoiceLanguage)
                ? MicForm.DefaultLanguage : settings.VoiceLanguage;
            voice.Device = settings.MicDevice ?? "";
            voice.Threshold = settings.MicThreshold;
            voice.MuteLink = settings.MuteLink;
            voice.Elsewhere = ElsewhereFlag();
            voice.ChatboxEnabled = settings.SendVrcChatbox;
        }

        private void MicSettingsChanged()
        {
            ApplyMicSettings();
            voice.Apply();
            settings.Save(settingsPath);
            Render();
            UpdateMic();
            UpdatePresence(); // 닉네임이 바뀌었을 수 있습니다.
        }

        // 사용자가 직접 켜고 끈 상태를 바로 저장합니다.
        // 앱을 닫거나 VRC 모드를 끄거나 마이크가 끊긴 것은 '끈 것'으로 보지 않습니다.
        private void ToggleMic()
        {
            if (voice.Running)
            {
                voice.Stop();
                settings.MicOn = false;
            }
            else
            {
                StartMic();
                settings.MicOn = voice.Running;
            }
            settings.Save(settingsPath);
            UpdateMic();
        }

        /// <summary>켜 둔 상태였다면 다시 보냅니다.</summary>
        private void ResumeMic()
        {
            if ((settings.VrcMode || settings.AlwaysSend.Count > 0 || settings.MicBroadcastAll) && settings.MicOn && !voice.Running) StartMic();
            UpdateMic();
        }

        private void StartMic()
        {
            ReadGame(); // 뮤트를 확인할 수 있게 게임 상태를 먼저 읽습니다.
            ApplyMicSettings();
            if (voice.Nickname.Trim().Length == 0)
            {
                voice.Start(); // 닉네임이 필요하다는 안내를 남깁니다.
                if (micForm == null) BeginInvoke(new Action(ShowMicForm));
                return;
            }
            if (!settings.MicNoticeAccepted)
            {
                bool agreed = ThemedDialog.Confirm((IWin32Window)micForm ?? this,
                    Lang.T("마이크 보내기", "发送麦克风", "Send microphone"), Lang.T(
                    "켜면 말하는 동안의 마이크 소리가 자막 서버로 전송됩니다.\n" +
                    "서버에서 글자로 바꾸고 번역해, 접속한 사람들에게 보여줍니다.\n" +
                    "켠 상태는 기억해, 앱을 다시 열면 이어서 켜집니다.\n" +
                    "연결은 암호화되지 않습니다. 켤까요?",
                    "开启后，您说话时的麦克风声音会发送到字幕服务器。\n" +
                    "服务器将其转成文字并翻译，显示给已连接的人。\n" +
                    "开启状态会被记住，下次打开应用时继续开启。\n" +
                    "连接没有加密。要开启吗？",
                    "Turning this on sends your microphone audio to the caption server while you speak.\n" +
                    "The server turns it into text and translates it for connected people.\n" +
                    "The on/off state is remembered and kept across restarts.\n" +
                    "The connection is not encrypted. Turn it on?"),
                    Lang.T("켜기", "开启", "Turn on"), Lang.T("취소", "取消", "Cancel"));
                if (!agreed) return;
                settings.MicNoticeAccepted = true;
                settings.Save(settingsPath);
            }
            voice.Start();
        }

        private void ShowMicForm() { ShowSettings("vrc"); if (selectVrcSubTab != null) selectVrcSubTab("mic"); }

        /// <summary>VRChat·마이크·일반 설정이 섞인 큰 창을 열 필요 없이, "불리는 이름(번역
        /// 용어집)"만 바로 고칠 수 있게 작은 창을 따로 띄웁니다.</summary>
        private void ShowProfileForm()
        {
            var form = new ProfileForm(settings, () =>
            {
                settings.Save(settingsPath);
                UpdatePresence();
            });
            Rectangle anchor = localCard.NameAnchor();
            form.Location = ProfileForm.Place(anchor, form.Size, Screen.FromControl(this).WorkingArea, Theme.Px(10));
            form.Show(this);
        }

        private void UpdateMic()
        {
            // 라벨은 바꾸지 않고(어느 언어든 폭이 고정되게), 켜짐/꺼짐은 버튼 색으로만 구분합니다.
            micButton.Primary = voice.Running;
            micSettingsButton.Primary = voice.Running;
            if (settings.VrcMode)
            {
                vrcCard.DisplayMic(voice.Running, voice.Sendable, voice.Status);
                vrcCard.DisplayChatbox(settings.SendVrcChatbox);
            }
            else
            {
                localCard.DisplayName(MicNickname);
                localCard.DisplayMic(voice.Running, voice.Sendable, voice.Status);
                localCard.DisplayBroadcastAll(settings.MicBroadcastAll);
            }
        }

        // ---- 게임·영상 등 "소스" 번역(1단계: 나만 보기, VRC 모드와 무관) ----------------

        private void ShowSourceForm() { ShowSettings("discord"); }

        private void ToggleSource()
        {
            if (source.Running)
            {
                source.Stop();
            }
            else
            {
                string failed = source.Start();
                bool wantsOverlay = sourceForm == null || sourceForm.ShowOverlayChecked;
                if (failed == null && wantsOverlay && sourceOverlay == null) ShowSourceOverlay();
            }
            settings.SourceOn = source.Running;
            settings.Save(settingsPath);
            UpdateSource();
        }

        private void SourceSettingsChanged()
        {
            if (sourceForm != null)
            {
                if (sourceForm.ShowOverlayChecked) ShowSourceOverlay(); else HideSourceOverlay();
            }
            settings.Save(settingsPath);
        }

        private void ShowSourceOverlay()
        {
            if (sourceOverlay != null) return;
            sourceOverlay = new SourceOverlayForm();
            sourceOverlay.FormClosed += (s, e) => sourceOverlay = null;
            sourceOverlay.Location = new Point(Right - Theme.Px(440), Bottom - Theme.Px(260));
            sourceOverlay.Show();
        }

        private void HideSourceOverlay()
        {
            if (sourceOverlay == null) return;
            sourceOverlay.Close();
        }

        private void UpdateSource()
        {
            if (sourceForm != null) sourceForm.Display();
        }

        /// <summary>서버가 돌려준 소스 번역 결과. 별도 오버레이와(설정하면) 번역 기록에 보여줍니다.</summary>
        private void DisplaySourceTranslation(string src, string original, string text, string error)
        {
            source.Heard(original, text, null, error);
            UpdateSource();
            if (error != null || string.IsNullOrEmpty(original)) return;
            string shown = string.IsNullOrEmpty(text) ? original : original + " → " + text;
            if (sourceOverlay != null) sourceOverlay.AddLine("[" + src + "] " + shown);
            if (settings.SourceMergeIntoLog && !string.IsNullOrEmpty(text))
            {
                store.Add(new Translation
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Speaker = "[" + src + "]",
                    Original = original,
                    Text = text,
                    SourceLang = settings.SourceLanguage ?? "ko",
                    TargetLang = MyLanguageCode(), // 소스 번역은 항상 이 언어로 보내 달라고 요청했음
                    ReceivedAt = DateTime.Now,
                });
                Render();
            }
        }

        /// <summary>VRChat 실행 여부, 내 이름, 방, 현재 값 조회 포트를 읽습니다.</summary>
        private void ReadGame()
        {
            if (vrcLog == null) vrcLog = new VrcLog(VrcLogFolder);
            vrcLog.Update();
            vrcRunning = VrcRunning();
            voice.GameRunning = vrcRunning;
            voice.QueryPort = vrcRunning ? vrcLog.QueryPort : 0;
            if (vrcLog.LocalName != null && vrcLog.LocalName != settings.VrcName)
            {
                settings.VrcName = vrcLog.LocalName;
                settings.Save(settingsPath);
                // 따로 정한 닉네임이 없으면 보내는 이름도 따라갑니다.
                if (voice.Running) ApplyMicSettings();
            }
            roomKey = vrcRunning ? VrcLog.RoomKey(vrcLog.Instance) : "";
        }

        private void UpdateVrc()
        {
            if (!settings.VrcMode && !voice.Running && settings.InviteTo.Count == 0) return;
            ReadGame();
            if (!settings.VrcMode)
            {
                UpdatePresence();
                return;
            }
            bool running = vrcRunning;
            // 실행 요청의 결과 안내는 게임이 켜지면 지웁니다.
            if (running) vrcLaunchedAt = DateTime.MinValue;
            if (running || DateTime.Now - vrcLaunchedAt > RtssStartWait) vrcProblem = null;
            vrcCard.Display(running, string.IsNullOrEmpty(settings.VrcName) ? null : settings.VrcName,
                vrcLog.Recognized, RtssRunning(), vrcProblem);
            UpdatePresence();
        }

        /// <summary>
        /// 내 닉네임, (VRC 모드의) 방, 항상 전달할 사람, 집중 모드를 서버에 알립니다. 바뀐 경우에만 보냅니다.
        /// 서버는 같은 방의 앱 사용자와 지정한 사람에게만 내 마이크 번역을 보냅니다.
        /// </summary>
        // 방 기능(roomsSupported)과 상관없이, 연결될 때마다 "불리는 이름"을 한 번씩 보냅니다.
        private void UpdateProfile()
        {
            CaptionClient current = client;
            if (current == null || !current.IsReady) return;
            bool any = !string.IsNullOrEmpty(settings.ProfileKo) || !string.IsNullOrEmpty(settings.ProfileZh)
                || !string.IsNullOrEmpty(settings.ProfileEn);
            if (!any) return;
            string sent = current.Session + "\n" + settings.ProfileKo + "\n" + settings.ProfileZh + "\n" + settings.ProfileEn;
            if (profileClient == current && profileSent == sent) return;
            if (current.SendProfile(MicNickname, settings.ProfileKo, settings.ProfileZh, settings.ProfileEn))
            {
                profileClient = current;
                profileSent = sent;
            }
        }

        private void UpdatePresence()
        {
            UpdateProfile();
            CaptionClient current = client;
            if (current == null || !current.IsReady || !current.SupportsRooms)
            {
                roomUsers = null;
                presenceClient = null;
                friendRooms = new System.Collections.Generic.List<FriendRoom>();
                if (vrcCard != null) vrcCard.DisplayFriends(0);
            }
            else
            {
                string name = MicNickname;
                string room = settings.VrcMode && name.Length > 0 ? roomKey : "";
                string[] always = settings.AlwaysSend.ToArray();
                bool focus = settings.VrcMode && settings.VrcFocus;
                // 내가 마이크로 말하는 언어. 서버가 같은 방의 다른 사람들 언어를 모아 보고,
                // VRC 챗박스로 보낼 때 실제 필요한 언어로만 번역하게 하는 데 씁니다.
                string lang = string.IsNullOrEmpty(settings.VoiceLanguage) ? MicForm.DefaultLanguage : settings.VoiceLanguage;
                // 게임에서 방에 있고 입장을 허용한 친구가 있으면 내 방을 알립니다.
                string[] allowed = settings.InviteTo.ToArray();
                FriendRoom mine = allowed.Length > 0 && name.Length > 0 && vrcRunning && vrcLog != null &&
                    FriendRoom.IsLocation(vrcLog.Location)
                    ? new FriendRoom { Name = name, World = vrcLog.World, Location = vrcLog.Location }
                    : null;
                bool broadcastAll = EffectiveBroadcastAll();
                string sent = current.Session + "\n" + name + "\n" + room + "\n" +
                    string.Join("\n", always) + "\n" + focus + "\n" + lang + "\n" + broadcastAll + "\n" +
                    (mine == null ? "" : mine.Location + "\n" + string.Join("\n", allowed));
                if ((presenceClient != current || presenceSent != sent) &&
                    current.SendPresence(name, room, always, focus, mine, allowed, lang, broadcastAll))
                {
                    presenceClient = current;
                    presenceSent = sent;
                    roomUsers = null; // 서버의 새 목록을 기다립니다.
                }
            }
            UpdateRoom();
        }

        private void UpdateRoom()
        {
            if (!settings.VrcMode) return;
            CaptionClient current = client;
            if (current == null || !current.IsReady)
                vrcCard.DisplayRoom(null, Lang.T("서버에 연결하면 보입니다", "连接服务器后显示", "Shows once connected to the server"), false);
            else if (!current.SupportsRooms)
                vrcCard.DisplayRoom(null, Lang.T("서버가 지원하지 않습니다. 서브컴의 봇 파일을 새 것으로 바꾸세요",
                    "服务器不支持，请更新机器人文件", "Not supported by the server. Please update the bot files on the server PC"), true);
            else if (MicNickname.Length == 0)
                vrcCard.DisplayRoom(null, Lang.T("닉네임이 없습니다. 월드에 들어가거나 마이크 설정에서 정하세요",
                    "没有昵称。请进入世界，或在麦克风设置中填写", "No nickname. Enter a world, or set one in microphone settings"), true);
            else if (roomKey.Length == 0)
                vrcCard.DisplayRoom(null, settings.AlwaysSend.Count > 0
                    ? Lang.T("월드에 들어가면 보입니다. 지금 내 말은 지정한 사람과 내 화면에만 나옵니다",
                        "进入世界后显示。现在我的发言只发给指定的人和自己",
                        "Shows once you enter a world. Right now what I say only goes to the people I chose and my own screen")
                    : Lang.T("월드에 들어가면 보입니다. 지금 내 말은 내 화면에만 나옵니다",
                        "进入世界后显示。现在我的发言只显示在自己的画面",
                        "Shows once you enter a world. Right now what I say only shows on my own screen"), false);
            else if (roomUsers == null)
                vrcCard.DisplayRoom(null, Lang.T("확인하는 중", "正在确认", "Checking"), false);
            else
            {
                // 나를 맨 앞에 둡니다.
                var users = new System.Collections.Generic.List<string>(roomUsers);
                string mine = MicNickname;
                users.Remove(mine);
                users.Insert(0, mine);
                vrcCard.DisplayRoom(users.ConvertAll(CaptionStore.DisplayName),
                    Lang.T("같은 방에서 앱을 켠 사람이 여기에 보입니다", "同房间开启应用的人会显示在这里",
                        "People in the same room with the app on show up here"), false);
            }
        }

        // ---- VR 자막 ----

        private void UpdateVr()
        {
            vr.Tick(settings, VisibleItems(), CurrentStyle(), DateTime.Now);
            vrcCard.DisplayVr(settings.VrOn);
        }

        private void ShowVrForm() { ShowSettings("vrc"); if (selectVrcSubTab != null) selectVrcSubTab("vr"); }

        private const int VrcUserLimit = 100;

        /// <summary>서버가 알려 준 같은 방의 앱 사용자를 기억합니다.</summary>
        private void RememberVrcUsers(string[] users)
        {
            bool added = false;
            foreach (string name in users)
            {
                if (string.IsNullOrEmpty(name) || settings.VrcUsers.Contains(name)) continue;
                settings.VrcUsers.Add(name);
                added = true;
            }
            if (!added) return;
            while (settings.VrcUsers.Count > VrcUserLimit) settings.VrcUsers.RemoveAt(0);
            settings.Save(settingsPath);
        }

        public bool IsVrcUser(string name)
        {
            return settings.VrcUsers.Contains(name) || settings.AlwaysSend.Contains(name) ||
                settings.InviteTo.Contains(name) ||
                CaptionStore.StyleOf(name) != null;
        }

        private void ShowFriendRooms()
        {
            if (friendForm != null) return;
            friendForm = new FriendRoomsForm(() => friendRooms, url => OpenInGame(url), url => OpenSelfInvitePage(url), () =>
            {
                CaptionClient current = client;
                if (current == null || !current.IsReady) return Lang.T("서버에 연결하면 보입니다", "连接服务器后显示", "Shows once connected to the server");
                if (!current.SupportsInvites)
                    return Lang.T("서버가 지원하지 않습니다. 서브컴의 봇 파일을 새 것으로 바꾸세요", "服务器不支持，请更新机器人文件",
                        "Not supported by the server. Please update the bot files on the server PC");
                return MicNickname.Length == 0
                    ? Lang.T("닉네임이 있어야 받을 수 있습니다", "需要昵称才能接收", "A nickname is needed to receive this") : null;
            });
            sheet.Open(Lang.T("친구 방", "好友房间", "Friend rooms"), friendForm, () => friendForm = null);
        }

        /// <summary>Invite Me를 누를 수 있도록 VRChat 온라인 및 현재 세션 로그 인식을 먼저 확인합니다.</summary>
        private string OpenSelfInvitePage(string url)
        {
            ReadGame();
            if (!vrcRunning)
            {
                string problem = StartVrc();
                return problem ?? Lang.T(
                    "VRChat을 켰습니다. 온라인으로 연결되어 앱 상태에 '게임 로그에서 인식했습니다'가 표시되면 다시 누르세요.",
                    "已启动 VRChat。连接上线且应用显示“已从游戏日志识别”后，请再点一次。",
                    "Launched VRChat. Once it's online and the app shows 'Detected from the game log', click again.");
            }
            if (vrcLog == null || !vrcLog.Recognized)
                return Lang.T(
                    "VRChat이 온라인으로 연결되고 앱 상태에 '게임 로그에서 인식했습니다'가 표시된 뒤 다시 누르세요.",
                    "VRChat 上线且应用显示“已从游戏日志识别”后，请再点一次。",
                    "Once VRChat is online and the app shows 'Detected from the game log', click again.");
            return OpenRoomLink(url);
        }

        /// <summary>사용자별 표시 이름과 색을 바꾸는 창. focus는 먼저 보여줄 사람.</summary>
        private void ShowSpeakers(string focus)
        {
            // VRChat에서 앱을 쓰는 사람만 보여줍니다. 디스코드 통화에서 온 이름은 넣지 않습니다.
            using (var form = new SpeakerForm(settings, settings.VrcUsers, focus, () =>
            {
                Render();
                UpdateRoom();
                // 항상 전달할 사람이 바뀌면 바로 알립니다.
                voice.Elsewhere = ElsewhereFlag();
                UpdatePresence();
            }))
            {
                form.ShowDialog(this);
            }
            settings.Save(settingsPath);
            ResumeMic();
        }

        private void LaunchVrc()
        {
            StartVrc();
        }

        private string StartVrc()
        {
            string starting = Lang.T("VRChat을 켜는 중", "正在启动 VRChat", "Launching VRChat");
            // 켜지는 동안 여러 번 눌러도 한 번만 실행합니다.
            if (DateTime.Now - vrcLaunchedAt < RtssStartWait)
                return vrcRunning || vrcProblem == starting ? null : vrcProblem;
            vrcLaunchedAt = DateTime.Now;
            vrcProblem = VrcLauncher() ?? starting;
            UpdateVrc();
            return vrcProblem == starting ? null : vrcProblem;
        }

        // 트레이 아이콘을 설정과 맞춥니다. 끄면 다음부터 닫기가 평소처럼 완전히 종료합니다.
        private void UpdateTrayAvailability()
        {
            if (settings.AutoStartWindows)
            {
                if (trayIcon != null) return;
                trayIcon = new NotifyIcon
                {
                    // 코드로만 만든 창이라 Icon이 비어 있을 수 있어, 트레이에는 기본 아이콘을 씁니다.
                    Icon = Icon != null ? Icon : SystemIcons.Application,
                    Text = Lang.T("번역 자막 수신", "翻译字幕接收", "Caption Receiver"), Visible = true
                };
                var menu = new ContextMenuStrip();
                menu.Items.Add(Lang.T("열기", "打开", "Open")).Click += (s, e) => ShowFromTray();
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(Lang.T("완전히 종료", "彻底退出", "Quit completely")).Click += (s, e) => { reallyClosing = true; Close(); };
                trayIcon.ContextMenuStrip = menu;
                trayIcon.DoubleClick += (s, e) => ShowFromTray();
            }
            else if (trayIcon != null)
            {
                trayIcon.Visible = false;
                trayIcon.Dispose();
                trayIcon = null;
            }
            // ×를 눌렀을 때 완전히 꺼지는 게 아니라 트레이로 숨는 경우, 눌러 보기 전에 알려 줍니다.
            closeTip.SetToolTip(winCloseButton, trayIcon != null
                ? Lang.T("트레이로 숨기기 (완전히 끄려면 트레이 메뉴에서 '완전히 종료')", "隐藏到系统托盘（彻底退出请用托盘菜单的“彻底退出”）",
                    "Hide to tray (to quit completely, use 'Quit completely' in the tray menu)")
                : Lang.T("끝내기", "退出", "Quit"));
        }

        /// <summary>창을 보이고 앞으로 가져옵니다. 트레이 복귀와, 중복 실행을 막았을 때 둘 다 씁니다.</summary>
        public void ShowFromTray()
        {
            Show();
            WindowState = FormWindowState.Normal;
            ShowInTaskbar = true;
            Activate();
        }

        private void HideToTray()
        {
            UpdateTrayAvailability();
            ShowInTaskbar = false;
            Hide();
        }

        private void RemoveSettingsFile()
        {
            try { if (File.Exists(settingsPath)) File.Delete(settingsPath); }
            catch (Exception) { }
        }

        // 메인 창을 가리지 않고도 쓸 수 있게, 확인 창(들)과 달리 모달로 띄우지 않습니다.
        // 메인 창을 움직이면 같이 따라오고, 메인 창의 빈 곳을 누르면 그대로 조작할 수 있습니다.
        private void ShowGeneral() { ShowSettings("general"); }

        /// <summary>환경설정·마이크·VR 자막·소스 번역을 하나의 설정 창 안에서 왼쪽 사이드바로
        /// 오가게 엽니다(이미 열려 있으면 그 탭으로만 바꿉니다). 메인 창을 가리지 않고도 쓸 수
        /// 있게, 확인 창(들)과 달리 모달로 띄우지 않습니다.</summary>
        private void ShowSettings(string tab)
        {
            if (updateToast != null) updateToast.Close();
            if (settingsShell != null) { SelectSettingsPage(tab); return; }
            CheckForUpdate();
            ApplyMicSettings();
            generalForm = new GeneralForm(settings.AutoStartWindows, on =>
            {
                settings.AutoStartWindows = on;
                SetAutoStart(on);
                settings.Save(settingsPath);
                UpdateTrayAvailability();
            }, RtssInstalled, RtssUninstaller, RemoveSettingsFile,
                RequestHealth, () => HealthStatusText, () => HealthStatusColor,
                RequestUpdate, () => LatestVersion, () => UpdateStatusText, () => UpdateStatusColor,
                RequestCheckUpdate, settings, () =>
                {
                    settings.Save(settingsPath);
                    history.Zoom = (settings.LogFontScale ?? 100) / 100f;
                    history.ExtraSpacing = settings.LogLineSpacing;
                });
            generalForm.AccentPreview += argb =>
            {
                Theme.Accent = Color.FromArgb(argb);
                Invalidate(true);
            };
            generalForm.AccentCommitted += argb =>
            {
                settings.AccentColor = argb;
                settings.Save(settingsPath);
            };
            micForm = new MicForm(settings, voice, MicSettingsChanged, ToggleMic, MicCapture.Devices);
            vrForm = new VrForm(settings, () => vr.Status, () =>
            {
                settings.Save(settingsPath);
                UpdateVr();
            });
            sourceForm = new SourceForm(settings, source, SourceSettingsChanged, ToggleSource, sourceOverlay != null);
            micForm.CloseRequested += sheet.Close;
            vrForm.CloseRequested += sheet.Close;
            sourceForm.CloseRequested += sheet.Close;

            // 디스코드로 말할 때는 이 앱이 마이크를 직접 다루지 않아(봇이 디스코드 쪽에서 받음),
            // "디스코드 전용"으로 부를 설정은 사실상 "소스 번역"(PC 소리를 잡아 보내는 것) 하나뿐입니다.
            // 반대로 마이크(VRChat 직접 말하기)와 VR 자막 위치는 둘 다 VRChat 전용 기능이라 한 화면으로
            // 묶습니다 — 참고한 다른 앱처럼 기능별로 묶되, 우리 앱의 실제 기능 경계에 맞춥니다.
            // 둘을 위아래로 이어붙이면 창 높이가 두 화면을 합친 만큼 늘어나(실제로 세로로 너무 길어져
            // 사용성이 떨어진다는 지적을 받았습니다), 사이드바 밑에 작은 보조 탭을 두고 한 번에
            // 하나만 보여주는 방식으로 바꿉니다 — 높이는 둘 중 더 큰 쪽 하나만큼만 씁니다.
            var vrcPage = new Panel { BackColor = Theme.Back, AutoScroll = false };
            int vrcWidth = Math.Max(micForm.Width, vrForm.Width);
            vrcPage.Width = vrcWidth;
            int subNavH = Theme.Px(32);
            var vrcSubNav = new SegmentedControl();
            vrcSubNav.Build(Theme.Px(220), subNavH,
                Tuple.Create("mic", Lang.T("마이크", "麦克风", "Mic"), (Font)null),
                Tuple.Create("vr", Lang.T("VR 자막", "VR 字幕", "VR captions"), (Font)null));
            vrcSubNav.SetBounds(0, 0, Theme.Px(220), subNavH);
            int subTop = subNavH + Theme.Px(16);
            micForm.Location = new Point((vrcWidth - micForm.Width) / 2, subTop);
            vrForm.Location = new Point((vrcWidth - vrForm.Width) / 2, subTop);
            vrcPage.Height = subTop + Math.Max(micForm.Height, vrForm.Height) + Theme.Px(10);
            vrcPage.Controls.Add(vrcSubNav);
            vrcPage.Controls.Add(micForm);
            vrcPage.Controls.Add(vrForm);
            Action<string> selectVrcSub = sub =>
            {
                micForm.Visible = sub == "mic";
                vrForm.Visible = sub == "vr";
            };
            vrcSubNav.SelectionChanged += selectVrcSub;
            vrcSubNav.Select("mic");
            selectVrcSub("mic");
            selectVrcSubTab = selected => { vrcSubNav.Select(selected); selectVrcSub(selected); };

            Control quickPage = QuickSettingsPage();

            settingsPages = new[]
            {
                new SettingsPage { Key = "quick", Content = quickPage, TopAlign = true },
                new SettingsPage { Key = "discord", Content = sourceForm },
                new SettingsPage { Key = "vrc", Content = vrcPage },
                new SettingsPage { Key = "general", Content = generalForm },
            };
            // "디스코드"라는 말을 붙이면 디스코드로 말할 때의 설정(이름 등록 등 General에 있는 것)으로
            // 오인하기 쉽다는 지적을 받아, 이 기능이 실제로 하는 일 그대로 "소스 번역"이라고만 부릅니다.
            string[] labelsKo = { "빠른 설정", "소스 번역", "VRC", "일반" };
            string[] labelsZh = { "快速设置", "环境音翻译", "VRC", "常规" };
            string[] labelsEn = { "Quick", "Source", "VRC", "General" };
            // 참고한 다른 앱의 사이드바처럼, 글자 앞에 뜻이 통하는 아이콘을 둡니다(막연한 점 표시 대신).
            string[] icons = { "", "", "", "" };

            int sidebarWidth = Theme.Px(150);
            int contentWidth = 0;
            var heights = new System.Collections.Generic.List<int>();
            foreach (SettingsPage page in settingsPages)
            {
                contentWidth = Math.Max(contentWidth, page.Content.Width);
                heights.Add(page.Content.Height);
            }
            // 스크롤 막대가 생기는 탭은 Windows가 세로 막대만큼 안쪽 폭을 줄이는데, 내용 폭을 그만큼
            // 미리 넓혀 두지 않으면 내용이 그 폭을 넘어서서 불필요한 좌우 스크롤까지 같이 생깁니다.
            int scrollBarWidth = SystemInformation.VerticalScrollBarWidth;
            contentWidth += scrollBarWidth;
            int navHeight = Theme.Px(34);
            int navGap = Theme.Px(6);
            int sidebarTop = Theme.Px(10);

            // 탭 하나(보통 '일반')가 유난히 길면 그 길이에 맞춰 창 전체를 늘리게 되어, 짧은 탭에서
            // 빈 공간이 크게 남습니다. 창 높이는 나머지 탭들 기준으로 표준화하고, 그보다 긴 탭만
            // 그 안에서 스크롤되게 합니다(두 번째로 긴 탭 높이를 기준으로 삼아 특이하게 긴 것 하나는
            // 제외합니다).
            heights.Sort();
            int standardHeight = heights.Count >= 2 ? heights[heights.Count - 2] : heights[0];
            standardHeight += Theme.Px(24);
            int shellHeight = Math.Max(standardHeight, sidebarTop + (navHeight + navGap) * settingsPages.Length);
            // 참고한 다른 앱처럼, 아래에 버전 표시와 닫기 버튼을 둔 얇은 하단 바를 둡니다
            // (탭마다 있던 닫기 버튼 대신, 창 전체에 하나만).
            int footerHeight = Theme.Px(52);
            var shell = new Panel
            {
                Size = new Size(sidebarWidth + contentWidth, shellHeight + footerHeight),
                BackColor = Theme.Back,
            };
            var sidebar = new Panel { Dock = DockStyle.Left, Width = sidebarWidth, BackColor = Theme.Surface };
            // 탭마다 내용 폭이 달라(일반 540px, 마이크/소스 440px, VR 460px), 그보다 좁은 탭을
            // 왼쪽 위에만 붙이면 오른쪽에 테마와 안 맞는 빈 공간이 남습니다. 배경색을 맞추고
            // (page.Content가 이미 Theme.Back이라 실질적으론 안 보임), 내용은 가운데에 둡니다.
            var contentArea = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Back };
            int navY = sidebarTop;
            for (int i = 0; i < settingsPages.Length; i++)
            {
                SettingsPage page = settingsPages[i];
                var nav = new RoundButton
                {
                    Text = Lang.T(labelsKo[i], labelsZh[i], labelsEn[i]), Ghost = true, Icon = icons[i], LeftAlign = true,
                };
                nav.SetBounds(Theme.Px(8), navY, sidebarWidth - Theme.Px(16), navHeight);
                navY += navHeight + navGap;
                string key = page.Key;
                nav.Click += (s, e) => SelectSettingsPage(key);
                page.Nav = nav;
                sidebar.Controls.Add(nav);
                int left = Math.Max(0, (contentWidth - scrollBarWidth - page.Content.Width) / 2);
                if (page.Content.Height > shellHeight)
                {
                    // 내용 폭을 세로 막대 자리만큼(scrollBarWidth) 미리 넓혀 뒀으므로, 막대가 생겨도
                    // 안쪽 폭이 내용 폭 그대로 유지되어 불필요한 좌우 스크롤이 생기지 않습니다.
                    var viewport = new Panel { Size = new Size(contentWidth, shellHeight), AutoScroll = true, BackColor = Theme.Back };
                    // 기본 스크롤 막대는 밝아서 어두운 테마와 안 어울리므로, 다른 목록들과 같이
                    // 어두운 색으로 입힙니다.
                    viewport.HandleCreated += (s, e) => WindowStyle.DarkScrollBars(viewport);
                    page.Content.Location = new Point(left, 0);
                    viewport.Controls.Add(page.Content);
                    page.Display = viewport;
                }
                else
                {
                    int top = page.TopAlign ? Theme.Px(16) : Math.Max(0, (shellHeight - page.Content.Height) / 2);
                    page.Content.Location = new Point(left, top);
                    page.Display = page.Content;
                }
                contentArea.Controls.Add(page.Display);
            }
            var footer = new Panel { Dock = DockStyle.Bottom, Height = footerHeight, BackColor = Theme.Surface };
            var footerDivider = new Label { Height = 1, BackColor = Theme.Border, Dock = DockStyle.Top };
            footer.Controls.Add(footerDivider);
            var footerVersion = new Label
            {
                Text = "v" + AppInfo.CurrentDisplay, ForeColor = Theme.Muted, AutoSize = true,
                Left = Theme.Px(16),
            };
            footerVersion.Top = (footerHeight - footerVersion.PreferredHeight) / 2;
            var footerClose = new RoundButton { Text = Lang.T("닫기", "关闭", "Close") };
            footerClose.SetBounds(0, Theme.Px(6), Theme.Px(90), footerHeight - Theme.Px(12));
            footerClose.Click += (s, e) => sheet.Close();
            footer.Resize += (s, e) => footerClose.Left = footer.Width - footerClose.Width - Theme.Px(16);
            footerClose.Left = footer.Width - footerClose.Width - Theme.Px(16);
            footer.Controls.Add(footerVersion);
            footer.Controls.Add(footerClose);
            shell.Controls.Add(contentArea);
            shell.Controls.Add(sidebar);
            shell.Controls.Add(footer);
            settingsShell = shell;

            // 참고한 다른 앱처럼, 제목 옆에 지금 상태를 알약 모양으로 한눈에 보여줍니다.
            var connChip = new StatusPill { Height = Theme.Px(26) };
            var vrcChip = new StatusPill { Height = Theme.Px(26) };
            Action sizeChip = null;
            sizeChip = () =>
            {
                connChip.Width = TextRenderer.MeasureText(connChip.Text, connChip.Font).Width + Theme.Px(36);
                vrcChip.Width = TextRenderer.MeasureText(vrcChip.Text, vrcChip.Font).Width + Theme.Px(36);
            };
            var headerAccessory = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true,
                BackColor = Theme.Surface, Height = Theme.Px(26),
            };
            headerAccessory.Controls.Add(connChip);
            headerAccessory.Controls.Add(vrcChip);
            var chipTimer = new Timer { Interval = 300 };
            Action refreshChips = () =>
            {
                connChip.Set(Connected ? Lang.T("연결됨", "已连接", "Connected") : Lang.T("연결 안 됨", "未连接", "Not connected"),
                    Connected ? Theme.Good : Theme.Warning);
                vrcChip.Set(settings.VrcMode ? Lang.T("VRC 모드", "VRC 模式", "VRC mode") : Lang.T("기본 화면", "默认界面", "Default view"),
                    settings.VrcMode ? Theme.Accent : Theme.Muted);
                sizeChip();
            };
            refreshChips();
            chipTimer.Tick += (s, e) => refreshChips();
            chipTimer.Start();
            headerAccessory.Disposed += (s, e) => chipTimer.Dispose();

            sheet.Open(Lang.T("설정", "设置", "Settings"), shell, () =>
            {
                generalForm = null;
                micForm = null;
                vrForm = null;
                sourceForm = null;
                selectVrcSubTab = null;
                settingsShell = null;
                settingsPages = null;
                UpdateAppButton();
            }, null, headerAccessory);
            SelectSettingsPage(tab);
        }

        private void SelectSettingsPage(string key)
        {
            if (settingsPages == null) return;
            foreach (SettingsPage page in settingsPages)
            {
                bool active = page.Key == key;
                page.Display.Visible = active;
                page.Nav.Primary = active;
                page.Nav.Invalidate();
            }
        }

        private static Label SettingsHeading(string text)
        {
            return new Label
            {
                Text = text, Font = Theme.Ui(11f, true), ForeColor = Theme.Text,
                AutoSize = false, Height = Theme.Px(24), TextAlign = ContentAlignment.MiddleLeft,
            };
        }

        /// <summary>참고한 다른 앱의 "빠른 설정"처럼, 설정 창을 열자마자 보이는 첫 화면에서 자주 쓰는
        /// 조작(마이크·소스 번역·VRC 모드 켜고 끄기)을 각 기능 화면까지 들어가지 않고 바로 할 수
        /// 있게 합니다. 지금 상태 요약 카드도 같이 보여줍니다.</summary>
        private Control QuickSettingsPage()
        {
            int width = Theme.Px(440);
            var page = new Panel { Width = width, BackColor = Theme.Back };
            int y = 0;

            int cardGap = Theme.Px(10);
            int cardWidth = (width - cardGap * 2) / 3;
            var connCard = new StatCard(Lang.T("연결 상태", "连接状态", "Connection"), cardWidth);
            var vrcStat = new StatCard(Lang.T("VRC 모드", "VRC 模式", "VRC mode"), cardWidth);
            var micStat = new StatCard(Lang.T("마이크", "麦克风", "Mic"), cardWidth);
            connCard.Location = new Point(0, y);
            vrcStat.Location = new Point(connCard.Right + cardGap, y);
            micStat.Location = new Point(vrcStat.Right + cardGap, y);
            page.Controls.Add(connCard);
            page.Controls.Add(vrcStat);
            page.Controls.Add(micStat);
            y += connCard.Height + Theme.Px(22);

            var section = new Section(Lang.T("바로 켜고 끄기", "快速开关", "Quick toggles"), width);
            var row = new Panel { Height = Theme.Px(40) };
            // 헤더의 "마이크"/"소스 번역"/"VRC 모드" 버튼과 글이 겹치면(같은 화면에 둘 다 떠 있을 때)
            // 시험 코드가 글로 버튼을 찾는 방식과 부딪히므로, 뜻은 같지만 글을 다르게 둡니다.
            var micQuick = new RoundButton { Icon = "", Ghost = true, Text = Lang.T("마이크 보내기", "发送麦克风", "Send mic") };
            micQuick.Click += (s, e) => { Track("quickMic"); ToggleMic(); };
            var sourceQuick = new RoundButton { Icon = "", Ghost = true, Text = Lang.T("소스 번역 보내기", "发送环境音翻译", "Send source") };
            sourceQuick.Click += (s, e) => { Track("quickSource"); ToggleSource(); };
            var vrcQuick = new RoundButton { Icon = "", Ghost = true, Text = Lang.T("VRC 모드 전환", "切换 VRC 模式", "Toggle VRC mode") };
            vrcQuick.Click += (s, e) =>
            {
                Track(settings.VrcMode ? "quickVrcMode-off" : "quickVrcMode-on");
                SetVrcMode(!settings.VrcMode);
            };
            // 예전엔 폭을 1/3씩 강제로 나눴는데, 中文·English 글(특히 "Toggle VRC mode")이
            // 한국어보다 길어서 잘려 보일 수 있었습니다. 먼저 글 길이대로 최소 폭을 잡고, 남는
            // 폭만 셋이 똑같이 나눠 가지면 짧은 말에서도 꽉 차 보이면서 긴 말에서도 안 잘립니다.
            int quickGap = Theme.Px(8);
            micQuick.AutoWidth(Theme.Px(40));
            sourceQuick.AutoWidth(Theme.Px(40));
            vrcQuick.AutoWidth(Theme.Px(40));
            int quickExtra = Math.Max(0, width - quickGap * 2 - micQuick.Width - sourceQuick.Width - vrcQuick.Width) / 3;
            micQuick.Width += quickExtra;
            sourceQuick.Width += quickExtra;
            vrcQuick.Width += quickExtra;
            micQuick.SetBounds(0, 0, micQuick.Width, Theme.Px(40));
            sourceQuick.SetBounds(micQuick.Right + quickGap, 0, sourceQuick.Width, Theme.Px(40));
            vrcQuick.SetBounds(sourceQuick.Right + quickGap, 0, vrcQuick.Width, Theme.Px(40));
            row.Controls.Add(micQuick);
            row.Controls.Add(sourceQuick);
            row.Controls.Add(vrcQuick);
            section.Put(row, 6);

            // "빠른 설정은 전반적인 설정을 빠르게 할 수 있어야 한다"는 요청에 맞춰, 자주 켜고 끄는
            // 모드 전환뿐 아니라 메인 창 쪽에 있던 설정(오버레이·자동 실행)도 여기서 바로 바꿀 수
            // 있게 한 줄 더 둡니다.
            var row2 = new Panel { Height = Theme.Px(40) };
            var overlayQuick = new RoundButton { Ghost = true, Text = Lang.T("오버레이 표시", "显示悬浮字幕", "Overlay") };
            overlayQuick.Click += (s, e) => { Track("quickOverlay"); ToggleOverlay(); };
            var autoStartQuick = new RoundButton { Ghost = true, Text = Lang.T("자동 실행", "开机启动", "Auto-start") };
            autoStartQuick.Click += (s, e) =>
            {
                bool on = !settings.AutoStartWindows;
                settings.AutoStartWindows = on;
                SetAutoStart(on);
                settings.Save(settingsPath);
                UpdateTrayAvailability();
                Track(on ? "quickAutoStart-on" : "quickAutoStart-off");
            };
            overlayQuick.AutoWidth(Theme.Px(40));
            autoStartQuick.AutoWidth(Theme.Px(40));
            int hwExtra = Math.Max(0, width - Theme.Px(8) - overlayQuick.Width - autoStartQuick.Width) / 2;
            overlayQuick.Width += hwExtra;
            autoStartQuick.Width += hwExtra;
            overlayQuick.SetBounds(0, 0, overlayQuick.Width, Theme.Px(40));
            autoStartQuick.SetBounds(overlayQuick.Right + Theme.Px(8), 0, autoStartQuick.Width, Theme.Px(40));
            row2.Controls.Add(overlayQuick);
            row2.Controls.Add(autoStartQuick);
            section.Put(row2, 0);

            section.Location = new Point(0, y);
            page.Controls.Add(section);
            y += section.Height + Theme.Px(10);

            // 헤더에만 있던 언어 전환도 여기서 바로 바꿀 수 있게 해, 빈 아래쪽 여백을 쓸모 있게
            // 채웁니다(둘 다 같은 SwitchLanguage를 부르고, 그 안에서 창을 통째로 다시 열므로
            // 두 칸의 선택 상태를 서로 맞춰 줄 필요는 없습니다).
            var langSection = new Section(Lang.T("표시 언어", "显示语言", "Display language"), width);
            var langPicker = new SegmentedControl();
            // 마이크/소스 번역 설정의 "말하는 언어" 고르개와 글자가 겹치면(둘 다 같은 창 안에 있을 때)
            // 시험 코드가 글로 버튼을 찾는 방식과 부딪히므로, 뜻은 같지만 글을 다르게 둡니다.
            langPicker.Build(width, Theme.Px(40),
                Tuple.Create("ko", Lang.T("한국어로 보기", "韩语界面", "Korean UI"), (Font)null),
                Tuple.Create("zh", Lang.T("중국어로 보기", "中文界面", "Chinese UI"), (Font)null),
                Tuple.Create("en", Lang.T("영어로 보기", "英语界面", "English UI"), (Font)null));
            langPicker.Select(Lang.Setting);
            langPicker.SelectionChanged += value => { Track("quickLanguage"); SwitchLanguage(value); };
            langSection.Put(langPicker, 0);
            langSection.Location = new Point(0, y);
            page.Controls.Add(langSection);
            y += langSection.Height + Theme.Px(10);

            // 화면 버튼 글자(표시 언어)와 "번역만 보기"가 남길 방향은 서로 다른 선택일 수 있어서
            // (예: 영어 버튼 글을 쓰지만 중국어 번역을 읽고 싶은 사람) 따로 고르게 합니다.
            var myLangSection = new Section(Lang.T("읽고 싶은 번역", "想看的翻译", "Translation to read"), width);
            var myLangPicker = new SegmentedControl();
            myLangPicker.Build(width, Theme.Px(40),
                Tuple.Create("ko", Lang.T("한국어로 읽기", "读韩语翻译", "Read Korean"), (Font)null),
                Tuple.Create("zh", Lang.T("중국어로 읽기", "读中文翻译", "Read Chinese"), (Font)null),
                Tuple.Create("en", Lang.T("영어로 읽기", "读英语翻译", "Read English"), (Font)null));
            myLangPicker.Select(MyLanguageCode());
            myLangPicker.SelectionChanged += value =>
            {
                Track("quickMyLanguage");
                settings.MyTranslationLanguage = value;
                settings.Save(settingsPath);
                SetTexts();
                Render();
                UpdateRtss();
            };
            myLangSection.Put(myLangPicker, 0);
            myLangSection.Location = new Point(0, y);
            page.Controls.Add(myLangSection);
            y += myLangSection.Height + Theme.Px(10);
            page.Height = y;

            Action refresh = () =>
            {
                connCard.SetValue(Connected ? Lang.T("연결됨", "已连接", "Connected") : Lang.T("연결 안 됨", "未连接", "Not connected"),
                    Connected ? Theme.Good : Theme.Warning);
                vrcStat.SetValue(settings.VrcMode ? Lang.T("켜짐", "开启", "On") : Lang.T("꺼짐", "关闭", "Off"),
                    settings.VrcMode ? Theme.Accent : Theme.Muted);
                micStat.SetValue(voice.Running ? Lang.T("켜짐", "开启", "On") : Lang.T("꺼짐", "关闭", "Off"),
                    voice.Running ? Theme.Accent : Theme.Muted);
                micQuick.Primary = voice.Running;
                sourceQuick.Primary = source.Running;
                vrcQuick.Primary = settings.VrcMode;
                overlayQuick.Primary = overlay != null;
                autoStartQuick.Primary = settings.AutoStartWindows;
            };
            refresh();
            var timer = new Timer { Interval = 300 };
            timer.Tick += (s, e) => refresh();
            timer.Start();
            page.Disposed += (s, e) => timer.Dispose();
            return page;
        }

        /// <summary>RTSS가 없으면 설치 버튼, 있으면 앱 필터 버튼으로 보여줍니다.</summary>
        private void UpdateAppButton()
        {
            rtssMissing = !RtssInstalled();
            appButton.Text = rtssMissing
                ? Lang.T("RTSS 설치", "安装 RTSS", "Install RTSS")
                : Lang.T("표시할 앱 관리", "管理应用", "Manage apps shown");
            appButton.Invalidate();
        }

        private void InstallRtss(bool atStart)
        {
            bool succeeded;
            using (var form = new InstallForm(RtssInstalled, atStart))
            {
                form.ShowDialog(this);
                succeeded = form.Succeeded;
                if (form.NeverAsk)
                {
                    settings.RtssInstallDeclined = true;
                    settings.Save(settingsPath);
                }
            }
            UpdateAppButton();
            if (succeeded && rtssCheck.Checked) StartRtss();
        }

        private void ShowAppFilter()
        {
            using (var form = new AppFilterForm(rtss.ListApps, RtssFilter.RequestElevated, RtssFilter.ProfilesFolder,
                settings.BlockedApps, () => settings.Save(settingsPath)))
            {
                form.ShowDialog(this);
            }
        }

        /// <summary>게임 정보를 아직 모를 때는 주 모니터 크기로 계산합니다. RTSS 기본 배율은 2입니다.</summary>
        private static RtssGame ScreenAsGame()
        {
            Rectangle screen = Screen.PrimaryScreen.Bounds;
            return new RtssGame { Width = screen.Width, Height = screen.Height, Zoom = 2 };
        }

        private void MoveCaption(int index)
        {
            if (index == 0) rtssPad.Nudge(-1, 0);
            else if (index == 1) rtssPad.Nudge(1, 0);
            else if (index == 2) rtssPad.Nudge(0, -1);
            else if (index == 3) rtssPad.Nudge(0, 1);
            else rtssPad.Reset();
        }

        // ---- 오버레이와 단축키 ----

        public void ToggleOverlay()
        {
            if (overlay != null)
            {
                OverlayForm closing = overlay;
                overlay = null;
                closing.Close();
                overlayButton.Text = Lang.T("오버레이 켜기", "打开悬浮窗", "Turn on overlay");
                overlayButton.Primary = true;
                // 오버레이도 RTSS도 결국 "자막을 게임 위에 보여주는" 같은 기능이라, 오버레이를
                // 끄는데 RTSS만 계속 켜진 채로 남으면 이중 온오프처럼 헷갈립니다. 다만 "RTSS 사용"
                // 설정 자체는 그대로 두고(체크 해제하지 않고) 동작만 쉬게 합니다 — 오버레이를 다시
                // 켜면 원래 설정대로 RTSS도 자동으로 돌아옵니다.
                if (rtssCheck.Checked && !rtssSuspendedByOverlay)
                {
                    rtssSuspendedByOverlay = true;
                    rtss.Clear();
                    UpdateRtss();
                }
                return;
            }
            overlay = new OverlayForm(settings.OverlayCenterX, settings.OverlayBottom);
            overlay.CloseRequested += () => BeginInvoke(new Action(() => { if (overlay != null) ToggleOverlay(); }));
            overlay.Moved += (x, y) =>
            {
                settings.OverlayCenterX = x;
                settings.OverlayBottom = y;
            };
            Render();
            overlay.Show();
            overlayButton.Text = Lang.T("오버레이 끄기 (Ctrl+Alt+O)", "关闭悬浮窗 (Ctrl+Alt+O)", "Turn off overlay (Ctrl+Alt+O)");
            overlayButton.Primary = false;
            if (rtssSuspendedByOverlay)
            {
                rtssSuspendedByOverlay = false;
                if (rtssCheck.Checked) StartRtss();
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            bool first = RegisterHotKey(Handle, HotKeyOverlay, ModControl | ModAlt | ModNoRepeat, (int)Keys.O);
            bool second = RegisterHotKey(Handle, HotKeyClickThrough, ModControl | ModAlt | ModNoRepeat, (int)Keys.P);
            // 방향키는 누르고 있으면 계속 움직이도록 반복을 허용합니다.
            for (int i = 0; i < MoveKeys.Length; i++)
                RegisterHotKey(Handle, HotKeyMoveFirst + i, ModControl | ModAlt, (int)MoveKeys[i]);
            var tips = new ToolTip();
            tips.SetToolTip(overlayButton, first
                ? Lang.T("단축키 Ctrl+Alt+O. 자막 창은 끌어서 옮기고 오른쪽 클릭으로 닫습니다.",
                    "快捷键 Ctrl+Alt+O。字幕窗可拖动，右键关闭。",
                    "Shortcut Ctrl+Alt+O. Drag the caption window to move it, right-click to close it.")
                : Lang.T("단축키 Ctrl+Alt+O를 다른 프로그램이 사용 중입니다.", "快捷键 Ctrl+Alt+O 被其他程序占用。",
                    "The Ctrl+Alt+O shortcut is in use by another program."));
            tips.SetToolTip(clickCheck, second
                ? Lang.T("켜면 마우스가 자막 창을 통과합니다.", "开启后鼠标会穿过字幕窗。", "When on, the mouse passes through the caption window.")
                : Lang.T("단축키 Ctrl+Alt+P를 다른 프로그램이 사용 중입니다.", "快捷键 Ctrl+Alt+P 被其他程序占用。",
                    "The Ctrl+Alt+P shortcut is in use by another program."));
        }

        private const int WmNcHitTest = 0x0084;
        private const int HtClient = 1, HtCaption = 2;
        private const int HtLeft = 10, HtRight = 11, HtTop = 12, HtTopLeft = 13, HtTopRight = 14,
            HtBottom = 15, HtBottomLeft = 16, HtBottomRight = 17;

        // OS 타이틀바/테두리를 없앤 대신(FormBorderStyle.None), 이동(타이틀바 영역)과 가장자리
        // 크기조절을 Windows에 직접 알려줘서 스냅 등 OS 동작이 그대로 유지되게 합니다.
        private int HitTest(IntPtr lParam)
        {
            long raw = lParam.ToInt64();
            var screen = new Point(unchecked((short)raw), unchecked((short)(raw >> 16)));
            Point p = PointToClient(screen);
            int border = Theme.Px(7);
            bool left = p.X < border, right = p.X > ClientSize.Width - border;
            bool top = p.Y < border, bottom = p.Y > ClientSize.Height - border;
            if (WindowState == FormWindowState.Normal)
            {
                if (top && left) return HtTopLeft;
                if (top && right) return HtTopRight;
                if (bottom && left) return HtBottomLeft;
                if (bottom && right) return HtBottomRight;
                if (left) return HtLeft;
                if (right) return HtRight;
                if (top) return HtTop;
                if (bottom) return HtBottom;
            }
            var inBar = new Point(p.X - titleBar.Left, p.Y - titleBar.Top);
            if (titleBar.Bounds.Contains(p) && !winMinButton.Bounds.Contains(inBar) && !winCloseButton.Bounds.Contains(inBar))
                return HtCaption;
            return 0; // 기본 처리(HTCLIENT 등)에 맡깁니다.
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmNcHitTest)
            {
                int hit = HitTest(m.LParam);
                if (hit != 0) { m.Result = (IntPtr)hit; return; }
            }
            if (m.Msg == WmHotKey)
            {
                if (m.WParam.ToInt32() == HotKeyOverlay) ToggleOverlay();
                else if (m.WParam.ToInt32() == HotKeyClickThrough) clickCheck.Checked = !clickCheck.Checked;
                else
                {
                    int move = m.WParam.ToInt32() - HotKeyMoveFirst;
                    if (move >= 0 && move < MoveKeys.Length && rtssCheck.Checked && !settings.VrcMode && !NeedPlainOverlay())
                        MoveCaption(move);
                }
            }
            base.WndProc(ref m);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F11)
            {
                e.Handled = true;
                OpenLogView();
                return;
            }
            if (e.KeyCode == Keys.Escape && sheet.IsOpen)
            {
                e.Handled = true;
                sheet.Close();
                return;
            }
            if (e.Control && (e.KeyCode == Keys.Oemplus || e.KeyCode == Keys.Add))
            {
                e.Handled = true;
                ChangeZoom(1);
                return;
            }
            if (e.Control && (e.KeyCode == Keys.OemMinus || e.KeyCode == Keys.Subtract))
            {
                e.Handled = true;
                ChangeZoom(-1);
                return;
            }
            if (e.Control && e.KeyCode == Keys.D0)
            {
                e.Handled = true;
                ChangeZoom(0);
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Windows 자동 실행(트레이)을 켜 둔 경우, 창을 닫아도 마이크·VR 자막은 백그라운드에서 계속됩니다.
            // 완전히 끄려면 트레이 메뉴의 '완전히 종료'를 씁니다. Windows 종료·로그오프는 막지 않습니다.
            bool systemClosing = e.CloseReason == CloseReason.WindowsShutDown || e.CloseReason == CloseReason.TaskManagerClosing;
            if (trayIcon != null && !reallyClosing && !systemClosing)
            {
                e.Cancel = true;
                Hide();
                ShowInTaskbar = false;
                return;
            }
            if (trayIcon != null)
            {
                trayIcon.Visible = false;
                trayIcon.Dispose();
                trayIcon = null;
            }
            SaveOptions();
            settings.Save(settingsPath);
            if (localControl != null) localControl.Dispose();
            wristConnectTimer.Stop();
            wristAttachTimer.Stop();
            wristRefreshTimer.Stop();
            if (wristOverlay != null) wristOverlay.Dispose();
            if (wristPanel != null) wristPanel.Dispose();
            if (client != null) client.Stop();
            client = null;
            if (picker != null) picker.Finish(false);
            secondTimer.Stop();
            micTimer.Stop();
            voice.Dispose();
            source.Dispose();
            if (sourceOverlay != null) sourceOverlay.Close();
            vrTimer.Stop();
            vr.Dispose();
            colorTimer.Stop();
            rtss.Clear();
            UnregisterHotKey(Handle, HotKeyOverlay);
            UnregisterHotKey(Handle, HotKeyClickThrough);
            for (int i = 0; i < MoveKeys.Length; i++) UnregisterHotKey(Handle, HotKeyMoveFirst + i);
            if (logForm != null) logForm.Close();
            if (overlay != null) ToggleOverlay();
            base.OnFormClosing(e);
        }
    }
}
