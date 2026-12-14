using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace CaptionReceiver
{
    /// <summary>설치된 RTSS(RivaTuner Statistics Server)를 찾아 실행하거나 제거합니다.</summary>
    public static class RtssLauncher
    {
        private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        public static bool IsRunning()
        {
            Process[] found = Process.GetProcessesByName("RTSS");
            foreach (Process process in found) process.Dispose();
            return found.Length > 0;
        }

        /// <summary>RTSS의 공식 제거 프로그램 명령(경로+인자). 설치되어 있지 않으면 null.</summary>
        public static string FindUninstaller()
        {
            foreach (RegistryView view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                try
                {
                    using (RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (RegistryKey list = root.OpenSubKey(UninstallKey))
                    {
                        if (list == null) continue;
                        foreach (string name in list.GetSubKeyNames())
                        {
                            using (RegistryKey entry = list.OpenSubKey(name))
                            {
                                if (entry == null) continue;
                                string title = entry.GetValue("DisplayName") as string;
                                if (title == null || !title.StartsWith("RivaTuner Statistics Server")) continue;
                                string value = entry.GetValue("UninstallString") as string;
                                if (!string.IsNullOrEmpty(value)) return value;
                            }
                        }
                    }
                }
                catch (Exception)
                {
                    // 읽을 수 없는 항목은 건너뜁니다.
                }
            }
            return null;
        }

        // "경로 인자" 또는 "\"공백 있는 경로\" 인자" 형식에서 실행 파일과 인자를 나눕니다.
        private static void SplitCommand(string command, out string file, out string args)
        {
            string trimmed = command.Trim();
            if (trimmed.Length > 0 && trimmed[0] == '"')
            {
                int end = trimmed.IndexOf('"', 1);
                if (end > 0)
                {
                    file = trimmed.Substring(1, end - 1);
                    args = trimmed.Substring(end + 1).Trim();
                    return;
                }
            }
            int space = trimmed.IndexOf(' ');
            file = space > 0 ? trimmed.Substring(0, space) : trimmed;
            args = space > 0 ? trimmed.Substring(space + 1).Trim() : "";
        }

        /// <summary>
        /// RTSS의 공식 제거 프로그램을 엽니다. 파일을 직접 지우지 않으며, 제거 과정(확인, 관리자 권한)은
        /// 그 창에서 사용자가 직접 진행합니다. 성공적으로 열었으면 null, 아니면 이유.
        /// </summary>
        public static string Uninstall()
        {
            string command = FindUninstaller();
            if (command == null) return Lang.T("RTSS가 설치되어 있지 않습니다", "未安装 RTSS", "RTSS is not installed");
            try
            {
                string file, args;
                SplitCommand(command, out file, out args);
                var info = new ProcessStartInfo(file, args)
                {
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(file)
                };
                using (Process.Start(info)) { }
                return null;
            }
            catch (Win32Exception error)
            {
                return error.NativeErrorCode == 1223
                    ? Lang.T("제거가 취소되었습니다", "已取消卸载", "Uninstall was cancelled")
                    : Lang.T("제거 프로그램을 실행하지 못했습니다: ", "无法运行卸载程序：", "Could not run the uninstaller: ") + error.Message;
            }
        }

        /// <summary>RTSS.exe의 위치. 설치되어 있지 않으면 null.</summary>
        public static string FindPath()
        {
            foreach (RegistryView view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                try
                {
                    using (RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (RegistryKey list = root.OpenSubKey(UninstallKey))
                    {
                        if (list == null) continue;
                        foreach (string name in list.GetSubKeyNames())
                        {
                            using (RegistryKey entry = list.OpenSubKey(name))
                            {
                                if (entry == null) continue;
                                string title = entry.GetValue("DisplayName") as string;
                                if (title == null || !title.StartsWith("RivaTuner Statistics Server")) continue;
                                string path = FromFolder(entry.GetValue("InstallLocation") as string)
                                    ?? FromFile(entry.GetValue("DisplayIcon") as string)
                                    ?? FromFile(entry.GetValue("UninstallString") as string);
                                if (path != null) return path;
                            }
                        }
                    }
                }
                catch (Exception)
                {
                    // 읽을 수 없는 항목은 건너뜁니다.
                }
            }
            return FromFolder(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "RivaTuner Statistics Server"));
        }

        private static string FromFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return null;
            string path = Path.Combine(folder.Trim('"'), "RTSS.exe");
            return File.Exists(path) ? path : null;
        }

        // "C:\...\uninstall.exe",0 같은 값에서 폴더를 알아냅니다.
        private static string FromFile(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            string file = value.Split(',')[0].Trim().Trim('"');
            int end = file.LastIndexOf('\\');
            return end > 0 ? FromFolder(file.Substring(0, end)) : null;
        }

        /// <summary>
        /// 실행 중이 아니면 실행합니다. 화면에 보여줄 설명을 돌려줍니다.
        /// RTSS는 관리자 권한을 요청하므로 Windows 확인 창이 뜰 수 있습니다.
        /// </summary>
        public static string Start()
        {
            if (IsRunning()) return Lang.T("RTSS 실행 중", "RTSS 运行中", "RTSS is running");
            string path = FindPath();
            if (path == null) return Lang.T("RTSS가 설치되어 있지 않습니다", "未安装 RTSS", "RTSS is not installed");
            try
            {
                var info = new ProcessStartInfo(path)
                {
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(path)
                };
                using (Process.Start(info)) { }
                return Lang.T("RTSS를 실행하는 중", "正在启动 RTSS", "Starting RTSS");
            }
            catch (Win32Exception error)
            {
                return error.NativeErrorCode == 1223
                    ? Lang.T("RTSS 실행이 취소되었습니다", "已取消启动 RTSS", "Starting RTSS was cancelled")
                    : Lang.T("RTSS를 실행하지 못했습니다: ", "无法启动 RTSS：", "Could not start RTSS: ") + error.Message;
            }
        }
    }
}
