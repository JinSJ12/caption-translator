using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;

namespace CaptionReceiver
{
    /// <summary>SteamVR의 오버레이 기능. 시험할 때는 가짜를 씁니다.</summary>
    public interface IVrRuntime : IDisposable
    {
        bool Connected { get; }
        /// <summary>SteamVR에 연결하고 오버레이를 만듭니다. 성공하면 null, 아니면 이유.</summary>
        string Connect();
        /// <summary>SteamVR이 종료를 알렸으면 정리하고 true.</summary>
        bool PollQuit();
        /// <summary>손 컨트롤러의 장치 번호. 없으면 OpenVr.NoDevice.</summary>
        uint Hand(bool left);
        bool SetImage(byte[] rgba, int width, int height);
        /// <summary>장치(0은 헤드셋)를 기준으로 3x4 행렬 위치에 놓고 폭(미터)을 정합니다.</summary>
        bool Place(uint device, float[] matrix, float width);
        bool Show(bool visible);
        void Disconnect();
    }

    /// <summary>
    /// SteamVR에 설치된 openvr_api.dll로 화면에 판(오버레이)을 띄웁니다. SteamVR이 제공하는 정식 기능이며
    /// 게임 프로세스에는 접근하지 않습니다. SteamVR을 켜지 않는 '백그라운드 앱'으로 연결하므로,
    /// SteamVR이 꺼져 있거나 꺼지는 중이어도 다시 실행시키지 않습니다.
    /// 함수 위치는 openvr_capi.h의 IVRSystem_022, IVROverlay_026 함수 표 순서입니다.
    /// </summary>
    public sealed class OpenVr : IVrRuntime
    {
        public const uint NoDevice = 0xFFFFFFFF;
        // VRApplication_Background. Overlay(2)로 연결하면 꺼진 SteamVR이 다시 실행됩니다.
        public const int ApplicationType = 3;
        private const uint QuitEvent = 700;
        private const int EventBytes = 64;

        [StructLayout(LayoutKind.Sequential)]
        private struct Matrix34
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 12)]
            public float[] M;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string file, IntPtr reserved, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr Init(ref int error, int type);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void Shutdown();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr GetInterface([MarshalAs(UnmanagedType.LPStr)] string version, ref int error);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint HandDevice(int role);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        [return: MarshalAs(UnmanagedType.I1)]
        private delegate bool PollEvent(IntPtr data, uint size);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void Acknowledge();

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int Create([MarshalAs(UnmanagedType.LPStr)] string key,
            [MarshalAs(UnmanagedType.LPStr)] string name, ref ulong handle);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int Action1(ulong handle);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetWidth(ulong handle, float meters);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetRelative(ulong handle, uint device, ref Matrix34 transform);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetRaw(ulong handle, IntPtr buffer, uint width, uint height, uint bytesPerPixel);

        private Shutdown shutdown;
        private HandDevice hand;
        private PollEvent poll;
        private Acknowledge acknowledge;
        private Action1 destroy, show, hide;
        private SetWidth setWidth;
        private SetRelative setRelative;
        private SetRaw setRaw;
        private ulong overlay;

        private volatile bool connected;
        private bool initialized;
        private Thread connecting;
        private string connectResult;
        private bool quitting; // SteamVR이 종료를 알린 뒤, 완전히 꺼지기 전

        public bool Connected { get { return connected; } }

        /// <summary>설치된 SteamVR의 openvr_api.dll 위치. 없으면 null.</summary>
        public static string FindLibrary()
        {
            try
            {
                string list = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "openvr", "openvrpaths.vrpath");
                if (!File.Exists(list)) return null;
                var data = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(list))
                    as System.Collections.Generic.IDictionary<string, object>;
                object runtimes;
                if (data == null || !data.TryGetValue("runtime", out runtimes) || !(runtimes is object[])) return null;
                foreach (object runtime in (object[])runtimes)
                {
                    string file = Path.Combine(runtime as string ?? "", "bin",
                        IntPtr.Size == 8 ? "win64" : "win32", "openvr_api.dll");
                    if (File.Exists(file)) return file;
                }
            }
            catch (Exception)
            {
                // 목록을 읽지 못하면 설치되지 않은 것으로 봅니다.
            }
            return null;
        }

        public static bool SteamVrRunning()
        {
            return Running("vrserver");
        }

        private static bool Running(string name)
        {
            Process[] found = Process.GetProcessesByName(name);
            foreach (Process process in found) process.Dispose();
            return found.Length > 0;
        }

        /// <summary>필요한 함수가 DLL에 있는지만 확인합니다. VR을 시작하지 않습니다.</summary>
        public static bool CheckLibrary(string file)
        {
            IntPtr module = LoadLibraryEx(file, IntPtr.Zero, 8);
            return module != IntPtr.Zero &&
                GetProcAddress(module, "VR_InitInternal") != IntPtr.Zero &&
                GetProcAddress(module, "VR_ShutdownInternal") != IntPtr.Zero &&
                GetProcAddress(module, "VR_GetGenericInterface") != IntPtr.Zero;
        }

        private static T Export<T>(IntPtr module, string name) where T : class
        {
            IntPtr address = GetProcAddress(module, name);
            if (address == IntPtr.Zero) throw new Win32Exception();
            return Marshal.GetDelegateForFunctionPointer(address, typeof(T)) as T;
        }

        private static T Entry<T>(IntPtr table, int index) where T : class
        {
            IntPtr address = Marshal.ReadIntPtr(table, index * IntPtr.Size);
            if (address == IntPtr.Zero) throw new InvalidOperationException("OpenVR function " + index);
            return Marshal.GetDelegateForFunctionPointer(address, typeof(T)) as T;
        }

        /// <summary>
        /// SteamVR이 응답하지 않아도 화면이 멈추지 않도록 다른 스레드에서 연결합니다.
        /// 끝나기 전에는 '연결하는 중'을 돌려주므로, 다시 불러 결과를 확인합니다.
        /// </summary>
        public string Connect()
        {
            string waiting = Lang.T("SteamVR에 연결하는 중", "正在连接 SteamVR", "Connecting to SteamVR");
            if (connecting != null)
            {
                if (connecting.IsAlive) return waiting;
                connecting = null;
                if (connectResult != null) return connectResult;
            }
            if (Connected) return null;
            if (quitting)
            {
                if (SteamVrRunning()) return Lang.T("SteamVR이 종료되는 중입니다", "SteamVR 正在关闭", "SteamVR is shutting down");
                quitting = false;
            }
            string file = FindLibrary();
            if (file == null) return Lang.T("SteamVR이 설치되어 있지 않습니다", "未安装 SteamVR", "SteamVR is not installed");
            // 화면을 그리는 프로그램까지 켜진 뒤에 연결합니다.
            if (!SteamVrRunning() || !Running("vrcompositor"))
                return Lang.T("SteamVR을 켜면 표시합니다", "启动 SteamVR 后显示", "Shows once SteamVR is started");
            connecting = new Thread(() => connectResult = ConnectNow(file)) { IsBackground = true };
            connecting.Start();
            return waiting;
        }

        private string ConnectNow(string file)
        {
            string failed = Lang.T("SteamVR에 연결하지 못했습니다", "无法连接 SteamVR", "Could not connect to SteamVR");
            try
            {
                IntPtr module = LoadLibraryEx(file, IntPtr.Zero, 8);
                if (module == IntPtr.Zero) return failed;
                var init = Export<Init>(module, "VR_InitInternal");
                shutdown = Export<Shutdown>(module, "VR_ShutdownInternal");
                var get = Export<GetInterface>(module, "VR_GetGenericInterface");

                int error = 0;
                init(ref error, ApplicationType);
                if (error != 0) return failed + " (" + error + ")";
                initialized = true;

                IntPtr system = get("FnTable:IVRSystem_022", ref error);
                IntPtr overlays = error == 0 ? get("FnTable:IVROverlay_026", ref error) : IntPtr.Zero;
                if (error != 0 || system == IntPtr.Zero || overlays == IntPtr.Zero)
                {
                    Disconnect();
                    return failed + " (" + error + ")";
                }
                hand = Entry<HandDevice>(system, 17);        // GetTrackedDeviceIndexForControllerRole
                poll = Entry<PollEvent>(system, 29);         // PollNextEvent
                acknowledge = Entry<Acknowledge>(system, 43); // AcknowledgeQuit_Exiting
                var create = Entry<Create>(overlays, 1);
                destroy = Entry<Action1>(overlays, 2);
                setWidth = Entry<SetWidth>(overlays, 21);
                setRelative = Entry<SetRelative>(overlays, 34);
                show = Entry<Action1>(overlays, 43);
                hide = Entry<Action1>(overlays, 44);
                setRaw = Entry<SetRaw>(overlays, 62);

                int result = create("captionreceiver.captions", "Caption Receiver", ref overlay);
                if (result != 0)
                {
                    overlay = 0;
                    Disconnect();
                    return failed + " (overlay " + result + ")";
                }
                connected = true;
                return null;
            }
            catch (Exception error)
            {
                Disconnect();
                return failed + ": " + error.Message;
            }
        }

        public bool PollQuit()
        {
            if (!Connected) return false;
            IntPtr data = Marshal.AllocHGlobal(EventBytes);
            try
            {
                for (int i = 0; i < 64 && poll(data, EventBytes); i++)
                {
                    if ((uint)Marshal.ReadInt32(data) != QuitEvent) continue;
                    acknowledge();
                    quitting = true;
                    Disconnect();
                    return true;
                }
                return false;
            }
            finally { Marshal.FreeHGlobal(data); }
        }

        public uint Hand(bool left)
        {
            return Connected ? hand(left ? 1 : 2) : NoDevice;
        }

        public bool SetImage(byte[] rgba, int width, int height)
        {
            if (overlay == 0) return false;
            GCHandle pinned = GCHandle.Alloc(rgba, GCHandleType.Pinned);
            try { return setRaw(overlay, pinned.AddrOfPinnedObject(), (uint)width, (uint)height, 4) == 0; }
            finally { pinned.Free(); }
        }

        public bool Place(uint device, float[] matrix, float width)
        {
            if (overlay == 0) return false;
            var transform = new Matrix34 { M = matrix };
            return setWidth(overlay, width) == 0 && setRelative(overlay, device, ref transform) == 0;
        }

        public bool Show(bool visible)
        {
            if (overlay == 0) return false;
            return (visible ? show(overlay) : hide(overlay)) == 0;
        }

        public void Disconnect()
        {
            // 연결 중인 다른 스레드의 작업에는 끼어들지 않습니다.
            if (connecting != null && connecting.IsAlive && Thread.CurrentThread != connecting) return;
            if (overlay != 0 && destroy != null) destroy(overlay);
            overlay = 0;
            if (initialized && shutdown != null) shutdown();
            initialized = false;
            connected = false;
        }

        public void Dispose()
        {
            Disconnect();
        }
    }
}
