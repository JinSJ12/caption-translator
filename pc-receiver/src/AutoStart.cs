using System;
using Microsoft.Win32;

namespace CaptionReceiver
{
    /// <summary>
    /// Windows 로그인 시 자동 실행 등록. 이 계정에만 적용되는 레지스트리 Run 키를 쓰며,
    /// 관리자 권한이나 작업 스케줄러는 쓰지 않습니다. 켜고 끄는 건 언제든 되돌릴 수 있습니다.
    /// </summary>
    public static class AutoStart
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string ValueName = "CaptionReceiver";
        /// <summary>자동 실행될 때 넘기는 인자. 창을 띄우지 않고 트레이로 시작합니다.</summary>
        public const string TrayArgument = "--tray";

        public static bool IsEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key != null && key.GetValue(ValueName) != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>켜면 exePath를 트레이로 실행하도록 등록하고, 끄면 등록을 지웁니다.</summary>
        public static void SetEnabled(bool on, string exePath)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (key == null) return;
                    if (on) key.SetValue(ValueName, "\"" + exePath + "\" " + TrayArgument);
                    else key.DeleteValue(ValueName, false);
                }
            }
            catch (Exception)
            {
                // 레지스트리에 쓰지 못해도 앱은 계속 동작합니다.
            }
        }
    }
}
