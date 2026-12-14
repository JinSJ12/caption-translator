using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace CaptionReceiver
{
    /// <summary>사용자가 자막을 끈 프로그램. 설정에 기억합니다.</summary>
    public class BlockedApp
    {
        public string Name { get; set; }
        /// <summary>이 앱이 RTSS 프로필을 새로 만들었는지. 되돌릴 때 지웁니다.</summary>
        public bool CreatedProfile { get; set; }
    }

    /// <summary>RTSS의 프로그램별 프로필을 다루는 기능(SDK의 RTSSProfileInterface와 같은 함수).</summary>
    public interface IRtssProfiles
    {
        void Load(string profile);
        void Save(string profile);
        void Delete(string profile);
        bool GetNumber(string property, out int value);
        bool SetNumber(string property, int value);
        void Update();
    }

    /// <summary>
    /// 원하지 않는 프로그램에서 RTSS 화면 표시(OSD)를 끕니다. RTSS의 프로필 기능을 쓰며,
    /// RTSS 폴더에 저장해야 해서 바꿀 때는 관리자 권한으로 이 앱을 잠깐 실행합니다.
    /// 해당 프로그램의 RTSS 표시 전체(성능 수치 포함)가 꺼집니다.
    /// </summary>
    public static class RtssFilter
    {
        public const string Argument = "--rtss-filter";
        private const string OsdProperty = "EnableOSD";

        public const int Ok = 0;
        public const int Failed = 2;
        public const int NoRtss = 3;
        public const int BadRequest = 4;

        /// <summary>실행 파일 이름만 허용합니다. 경로나 따옴표가 있으면 거부합니다.</summary>
        public static bool IsAppName(string name)
        {
            return !string.IsNullOrEmpty(name) && name.Length <= 200 &&
                name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
                name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                name.Trim() == name && name[0] != '.' && name[0] != '-';
        }

        public static string ProfilesFolder()
        {
            string exe = RtssLauncher.FindPath();
            return exe == null ? null : Path.Combine(Path.GetDirectoryName(exe), "Profiles");
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetPrivateProfileInt(string section, string key, int fallback, string file);

        /// <summary>이 프로그램의 RTSS 표시가 꺼져 있는지. 프로필 파일을 읽기만 합니다.</summary>
        public static bool IsOff(string folder, string name)
        {
            if (folder == null || !IsAppName(name)) return false;
            string file = Path.Combine(folder, name + ".cfg");
            return File.Exists(file) && GetPrivateProfileInt("OSD", OsdProperty, 1, file) == 0;
        }

        public static bool HasProfile(string folder, string name)
        {
            return folder != null && IsAppName(name) && File.Exists(Path.Combine(folder, name + ".cfg"));
        }

        // 요청 형식: "off:이름.exe", "on:이름.exe", "delete:이름.exe". ':'는 파일 이름에 쓸 수 없어 구분자로 씁니다.
        public static string Off(string name) { return "off:" + name; }
        public static string On(BlockedApp app) { return (app.CreatedProfile ? "delete:" : "on:") + app.Name; }

        /// <summary>요청을 프로필에 적용합니다. 관리자 권한으로 실행된 상태에서 부릅니다.</summary>
        public static int Apply(IRtssProfiles profiles, string folder, IList<string> requests)
        {
            var parsed = new List<string[]>();
            foreach (string request in requests)
            {
                string[] parts = request.Split(new[] { ':' }, 2);
                if (parts.Length != 2 || (parts[0] != "off" && parts[0] != "on" && parts[0] != "delete") ||
                    !IsAppName(parts[1]))
                    return BadRequest;
                parsed.Add(parts);
            }
            if (parsed.Count == 0) return BadRequest;

            bool ok = true;
            foreach (string[] parts in parsed)
            {
                string name = parts[1];
                if (parts[0] == "delete")
                {
                    profiles.Delete(name);
                    continue;
                }
                // 새 프로필은 전체(Global) 설정을 복사해 만듭니다.
                profiles.Load(HasProfile(folder, name) ? name : "");
                if (!profiles.SetNumber(OsdProperty, parts[0] == "off" ? 0 : 1))
                {
                    ok = false;
                    continue;
                }
                profiles.Save(name);
            }
            profiles.Update(); // 실행 중인 프로그램이 바로 다시 읽습니다.
            return ok ? Ok : Failed;
        }

        /// <summary>관리자 권한으로 실행된 보조 실행의 시작점.</summary>
        public static int RunElevated(string[] arguments)
        {
            string folder = ProfilesFolder();
            if (folder == null) return NoRtss;
            var requests = new List<string>();
            for (int i = 1; i < arguments.Length; i++) requests.Add(arguments[i]);
            try
            {
                using (var profiles = new RtssHooksProfiles(Path.GetDirectoryName(folder)))
                {
                    int result = Apply(profiles, folder, requests);
                    if (result != Ok) return result;
                }
                // 실제로 저장되었는지 파일로 확인합니다.
                foreach (string request in requests)
                {
                    string[] parts = request.Split(new[] { ':' }, 2);
                    if (parts[0] == "off" && !IsOff(folder, parts[1])) return Failed;
                }
                return Ok;
            }
            catch (Exception)
            {
                return Failed;
            }
        }

        /// <summary>
        /// 관리자 권한으로 자신을 실행해 요청을 적용합니다. 화면을 멈추지 않도록 작업 스레드에서 부르세요.
        /// 성공하면 null, 아니면 이유.
        /// </summary>
        public static string RequestElevated(IList<string> requests)
        {
            var arguments = new StringBuilder(Argument);
            foreach (string request in requests) arguments.Append(" \"").Append(request).Append('"');
            string failed = Lang.T("RTSS 설정을 바꾸지 못했습니다", "无法修改 RTSS 设置", "Could not change the RTSS setting");
            try
            {
                var info = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, arguments.ToString())
                {
                    UseShellExecute = true,
                    Verb = "runas"
                };
                using (Process process = Process.Start(info))
                {
                    if (!process.WaitForExit(30000)) return Lang.T("응답이 없습니다", "没有响应", "No response");
                    if (process.ExitCode == Ok) return null;
                    return process.ExitCode == NoRtss ? Lang.T("RTSS를 찾을 수 없습니다", "找不到 RTSS", "Could not find RTSS") : failed;
                }
            }
            catch (Win32Exception error)
            {
                return error.NativeErrorCode == 1223
                    ? Lang.T("관리자 권한 확인이 취소되었습니다", "已取消管理员权限确认", "The administrator permission prompt was cancelled")
                    : failed + ": " + error.Message;
            }
        }
    }

    /// <summary>RTSS가 제공하는 RTSSHooks DLL의 프로필 함수를 부릅니다.</summary>
    public sealed class RtssHooksProfiles : IRtssProfiles, IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        private delegate void ProfileAction([MarshalAs(UnmanagedType.LPStr)] string profile);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        private delegate int PropertyAction([MarshalAs(UnmanagedType.LPStr)] string property, ref int value, int size);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void UpdateAction();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string file, IntPtr reserved, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);

        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr module);

        private const uint LoadWithAlteredSearchPath = 8;
        private IntPtr module;
        private readonly ProfileAction load;
        private readonly ProfileAction save;
        private readonly ProfileAction delete;
        private readonly PropertyAction get;
        private readonly PropertyAction set;
        private readonly UpdateAction update;

        public RtssHooksProfiles(string rtssFolder)
        {
            string file = Path.Combine(rtssFolder, IntPtr.Size == 8 ? "RTSSHooks64.dll" : "RTSSHooks.dll");
            module = LoadLibraryEx(file, IntPtr.Zero, LoadWithAlteredSearchPath);
            if (module == IntPtr.Zero) throw new Win32Exception();
            load = Find<ProfileAction>("LoadProfile");
            save = Find<ProfileAction>("SaveProfile");
            delete = Find<ProfileAction>("DeleteProfile");
            get = Find<PropertyAction>("GetProfileProperty");
            set = Find<PropertyAction>("SetProfileProperty");
            update = Find<UpdateAction>("UpdateProfiles");
        }

        private T Find<T>(string name) where T : class
        {
            IntPtr address = GetProcAddress(module, name);
            if (address == IntPtr.Zero) throw new Win32Exception();
            return Marshal.GetDelegateForFunctionPointer(address, typeof(T)) as T;
        }

        public void Load(string profile) { load(profile); }
        public void Save(string profile) { save(profile); }
        public void Delete(string profile) { delete(profile); }
        public bool GetNumber(string property, out int value)
        {
            value = 0;
            return get(property, ref value, 4) != 0;
        }
        public bool SetNumber(string property, int value) { return set(property, ref value, 4) != 0; }
        public void Update() { update(); }

        public void Dispose()
        {
            if (module != IntPtr.Zero) FreeLibrary(module);
            module = IntPtr.Zero;
        }
    }
}
