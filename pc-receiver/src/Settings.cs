using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace CaptionReceiver
{
    /// <summary>사용자 설정. 비밀번호는 이 Windows 계정에서만 풀 수 있게 암호화해 저장합니다.</summary>
    public class Settings
    {
        public string Address { get; set; }
        public string ProtectedPassword { get; set; }
        public bool ShowOriginal { get; set; }
        /// <summary>화면 언어로 된 번역만 보기. 이름은 이전 설정 파일과 맞추려고 그대로 둡니다.</summary>
        public bool KoreanOnly { get; set; }
        /// <summary>"번역만 보기"를 켰을 때 남길 번역의 방향. "ko" 또는 "zh", 비어 있으면 화면 언어를
        /// 따릅니다(예전 동작과 같음). 화면 언어(버튼 글자가 한국어/中文/English 중 뭐냐)와 읽고
        /// 싶은 번역 언어는 다를 수 있어서(예: 중국어를 쓰지만 영어 버튼 글이 편한 사람) 따로 둡니다.</summary>
        public string MyTranslationLanguage { get; set; }
        public bool ClickThrough { get; set; }
        public int FontSize { get; set; }
        public int TextColor { get; set; }
        public int OriginalColor { get; set; }
        public int BackColor { get; set; }
        public int BackgroundOpacity { get; set; }
        public bool Outline { get; set; }
        public bool KeepOnTop { get; set; }
        public bool UseRtss { get; set; }
        /// <summary>발로란트처럼 RTSS가 안 붙는 게임에서, RTSS 대신 일반 오버레이 창을 강제로 씁니다.</summary>
        public bool ForcePlainOverlay { get; set; }
        /// <summary>RTSS 주의 안내를 확인했는지</summary>
        public bool RtssNoticeAccepted { get; set; }
        /// <summary>RTSS에 글자 대신 그림으로 보낼지(한글·중국어용)와 그림 크기(%)</summary>
        public bool RtssAsImage { get; set; }
        public int RtssScale { get; set; }
        /// <summary>RTSS 자막 위치(화면 비율). 가운데 x와 아래 끝 y.</summary>
        public double RtssX { get; set; }
        public double RtssY { get; set; }
        /// <summary>전체화면 로그의 글자 크기(%)</summary>
        public int LogScale { get; set; }
        public int? OverlayCenterX { get; set; }
        public int? OverlayBottom { get; set; }
        /// <summary>VRC 모드와, 마지막으로 인식한 내 VRChat 표시 이름</summary>
        public bool VrcMode { get; set; }
        public string VrcName { get; set; }
        /// <summary>마이크 보내기. 닉네임이 비어 있으면 VrcName을 씁니다.</summary>
        public string MicName { get; set; }
        public string VoiceLanguage { get; set; } // "ko", "zh", 비어 있으면 화면 언어
        public string MicDevice { get; set; }
        public int MicThreshold { get; set; }
        public bool MuteLink { get; set; }
        public bool HideOwn { get; set; }
        public bool SendVrcChatbox { get; set; }
        public bool MicNoticeAccepted { get; set; }
        /// <summary>마이크 보내기를 켜 두었는지. 다음 실행에서 이어서 켭니다.</summary>
        public bool MicOn { get; set; }
        /// <summary>VR 자막: 켜짐, 손목/화면 고정, 손, 위치, 화면 고정에서 보이는 시간(초)</summary>
        public bool VrOn { get; set; }
        public bool VrWristMode { get; set; }
        public bool VrLeftHand { get; set; }
        public VrPlace VrWrist { get; set; }
        public VrPlace VrHead { get; set; }
        public int VrSeconds { get; set; }
        /// <summary>
        /// VRChat에서 이 앱을 쓰는 것으로 확인했거나 직접 추가한 사람. 사용자 설정 창에는 이 사람들만 나옵니다.
        /// </summary>
        public List<string> VrcUsers { get; set; }
        /// <summary>방이나 VRC 모드와 상관없이 내 마이크 번역을 보낼 사람</summary>
        public List<string> AlwaysSend { get; set; }
        /// <summary>VRChat 방이 없어도(다른 게임 중이어도) 마이크 번역을 나만 보지 않고 서버에
        /// 접속한 모두에게 보냅니다. 소수만 쓰는 전용 서버(비밀번호로 이미 걸러짐)를 전제로 하는
        /// 옵션이라 기본은 꺼져 있습니다. 켜져 있으면 VRChat이 꺼져 있어도 마이크가 계속 돕니다.</summary>
        public bool MicBroadcastAll { get; set; }
        /// <summary>내 VRChat 방 링크를 공유해 입장을 허용한 친구</summary>
        public List<string> InviteTo { get; set; }
        /// <summary>VRC 모드에서 앱의 마이크 번역만 받기</summary>
        public bool VrcFocus { get; set; }
        /// <summary>사용자별 표시 이름과 색 (이 PC에서만 적용)</summary>
        public List<SpeakerStyle> SpeakerStyles { get; set; }
        /// <summary>RTSS 표시를 꺼 둔 프로그램</summary>
        public List<BlockedApp> BlockedApps { get; set; }
        /// <summary>화면 언어: "ko", "zh", 비어 있으면 Windows 표시 언어</summary>
        public string Language { get; set; }
        /// <summary>전체 화면 배율(1=100%). 0이면 아직 직접 고른 적 없어 화면 크기로 자동 결정합니다
        /// (Ctrl++/Ctrl+-로 한 번이라도 바꾸면 그 값을 기억합니다).</summary>
        public float Zoom { get; set; }
        /// <summary>시작할 때 RTSS 설치를 다시 묻지 않기</summary>
        public bool RtssInstallDeclined { get; set; }
        /// <summary>색 선택창에서 최근에 쓴 색</summary>
        public List<int> RecentColors { get; set; }
        /// <summary>Windows 로그인 시 자동 실행하고 트레이로 시작하는지</summary>
        public bool AutoStartWindows { get; set; }
        /// <summary>게임·영상 등 "소스" 번역(1단계: 내 PC 전체 출력 소리)의 이름표와 언어</summary>
        public string SourceName { get; set; }
        public string SourceLanguage { get; set; } // "ko" 또는 "zh"
        /// <summary>켜 두었는지(다음 실행에서 이어서 켜지는지는 아직 안 함 - 매번 직접 켜야 함)</summary>
        public bool SourceOn { get; set; }
        /// <summary>소스 번역을 번역 기록(쌓이는 화면)에도 같이 보여줄지</summary>
        public bool SourceMergeIntoLog { get; set; }
        /// <summary>내가 각 언어로 불리는 이름(선택, 비워 둔 칸은 전송 안 함). 서버 용어집에
        /// 등록되어 다른 사람들이 그 언어로 내 이름을 말할 때 더 잘 인식되게 돕습니다.</summary>
        public string ProfileKo { get; set; }
        public string ProfileZh { get; set; }
        public string ProfileEn { get; set; }

        // ---- UI 개인화 ----
        /// <summary>강조색(버튼·토글 등). null이면 기본 파란색(Theme.DefaultAccent)을 씁니다.</summary>
        public int? AccentColor { get; set; }
        /// <summary>번역 기록(LogView) 글자 크기 배율(%). null이면 100(기본)입니다. 예전 설정
        /// 파일엔 이 칸이 아예 없어서, 역직렬화 시 int였다면 0으로 채워져 "글자 크기 0%"가 되는
        /// 문제가 있어 int?로 둡니다(없으면 null, 있으면 그 값).</summary>
        public int? LogFontScale { get; set; }
        /// <summary>번역 기록의 원문·번역문 사이, 항목 사이 줄 간격 여유분(px, 100% 배율 기준).</summary>
        public int LogLineSpacing { get; set; }
        /// <summary>사이드바 폭(px, 화면 배율 100% 기준). null이면 기본값을 씁니다.</summary>
        public int? SidebarWidth { get; set; }

        public Settings()
        {
            BlockedApps = new List<BlockedApp>();
            RecentColors = new List<int>();
            SpeakerStyles = new List<SpeakerStyle>();
            AlwaysSend = new List<string>();
            VrcUsers = new List<string>();
            InviteTo = new List<string>();
            Language = "";
            MicThreshold = 35;
            MuteLink = true;
            VrWristMode = true;
            VrLeftHand = true;
            VrWrist = VrPlace.Wrist();
            VrHead = VrPlace.Head();
            VrSeconds = 10;
            Address = "";
            ProtectedPassword = "";
            FontSize = 26;
            ResetColors();
            KeepOnTop = true;
            RtssAsImage = true;
            RtssScale = 50;
            RtssX = RtssPlacement.DefaultX;
            RtssY = RtssPlacement.DefaultY;
            SourceName = "게임";
            SourceLanguage = "ko";
        }

        public void ResetColors()
        {
            var style = new OverlayStyle();
            TextColor = style.TextColor.ToArgb();
            OriginalColor = style.OriginalColor.ToArgb();
            BackColor = style.BackColor.ToArgb();
            BackgroundOpacity = style.BackgroundOpacity;
            Outline = style.Outline;
        }

        public static string DefaultPath
        {
            get
            {
                string folder = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(folder, "CaptionReceiver", "settings.json");
            }
        }

        public static Settings Load(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    var loaded = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(path, Encoding.UTF8));
                    if (loaded != null)
                    {
                        // 파일에 null이 적혀 있어도 목록은 비어 있게 합니다.
                        if (loaded.BlockedApps == null) loaded.BlockedApps = new List<BlockedApp>();
                        if (loaded.RecentColors == null) loaded.RecentColors = new List<int>();
                        if (loaded.SpeakerStyles == null) loaded.SpeakerStyles = new List<SpeakerStyle>();
                        if (loaded.AlwaysSend == null) loaded.AlwaysSend = new List<string>();
                        if (loaded.VrcUsers == null) loaded.VrcUsers = new List<string>();
                        if (loaded.InviteTo == null) loaded.InviteTo = new List<string>();
                        if (loaded.VrWrist == null) loaded.VrWrist = VrPlace.Wrist();
                        if (loaded.VrHead == null) loaded.VrHead = VrPlace.Head();
                        return loaded;
                    }
                }
            }
            catch (Exception)
            {
                // 설정 파일이 깨졌으면 기본값으로 시작합니다.
            }
            return new Settings();
        }

        public void Save(string path)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, new JavaScriptSerializer().Serialize(this), Encoding.UTF8);
            }
            catch (Exception)
            {
                // 저장에 실패해도 앱은 계속 동작합니다.
            }
        }

        public string GetPassword()
        {
            try
            {
                if (string.IsNullOrEmpty(ProtectedPassword)) return "";
                byte[] data = ProtectedData.Unprotect(
                    Convert.FromBase64String(ProtectedPassword), null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(data);
            }
            catch (Exception)
            {
                return "";
            }
        }

        public void SetPassword(string password)
        {
            byte[] data = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(password), null, DataProtectionScope.CurrentUser);
            ProtectedPassword = Convert.ToBase64String(data);
        }
    }
}
