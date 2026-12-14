using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace CaptionReceiver
{
    internal static class Program
    {
        private const string InstanceName = "CaptionReceiver";

        [STAThread]
        private static int Main(string[] args)
        {
            // 관리자 권한으로 RTSS 앱 필터만 적용하고 끝내는 실행입니다.
            if (args.Length > 0 && args[0] == RtssFilter.Argument) return RtssFilter.RunElevated(args);

            ExtractOpenVrDll();

            using (var instance = new SingleInstance(InstanceName))
            {
                if (!instance.IsFirstInstance)
                {
                    // 이미 떠 있으면(트레이에 있어도) 그 창을 앞으로 가져오게만 알리고, 새로 켜지 않습니다.
                    instance.NotifyExisting();
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                // Windows 자동 실행 등록으로 켜진 경우에는 창을 띄우지 않고 트레이로 시작합니다.
                bool tray = Array.IndexOf(args, AutoStart.TrayArgument) >= 0;
                MainForm current = null;
                instance.WatchForOthers(() =>
                {
                    MainForm target = current;
                    if (target == null) return;
                    try { target.BeginInvoke(new Action(target.ShowFromTray)); }
                    catch (Exception) { }
                });
                Handover handover = null;
                do
                {
                    // 글꼴·글·강조색이 설정을 따르므로 창을 만들기 전에 정합니다.
                    Settings early = Settings.Load(Settings.DefaultPath);
                    Lang.Use(early.Language);
                    Theme.Accent = early.AccentColor.HasValue
                        ? Color.FromArgb(early.AccentColor.Value) : Theme.DefaultAccent;
                    using (var form = new MainForm(Settings.DefaultPath, handover, handover == null && tray))
                    {
                        current = form;
                        Application.Run(form);
                        handover = form.Restart;
                    }
                }
                while (handover != null);
            }
            return 0;
        }

        /// <summary>손목 설정 패널이 쓰는 밸브 공식 OpenVR 바인딩은 exe 옆의 openvr_api.dll을
        /// 암시적으로 찾으므로(DllImport("openvr_api")), 업데이트가 exe 하나만 옮기는 지금 배포
        /// 방식에 맞춰 exe 안에 묻어 두고 처음 실행될 때 꺼냅니다. 이미 있고 크기가 같으면 건너뜁니다
        /// (기존 VR 자막 표시가 쓰는 SteamVR 설치 폴더의 openvr_api.dll과는 별개 파일입니다).
        private static void ExtractOpenVrDll()
        {
            try
            {
                string target = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "openvr_api.dll");
                using (Stream resource = Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("CaptionReceiver.openvr_api.dll"))
                {
                    if (resource == null) return;
                    if (File.Exists(target) && new FileInfo(target).Length == resource.Length) return;
                    using (var file = new FileStream(target, FileMode.Create, FileAccess.Write))
                        resource.CopyTo(file);
                }
            }
            catch (Exception)
            {
                // 못 꺼내도 손목 패널만 못 켜질 뿐, 앱 자체는 그대로 씁니다.
            }
        }
    }
}
