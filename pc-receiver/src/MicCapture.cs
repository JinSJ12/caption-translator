using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace CaptionReceiver
{
    /// <summary>마이크 소리를 가져오는 방법. 시험할 때는 가짜를 씁니다.</summary>
    public interface IMicrophone : IDisposable
    {
        /// <summary>16kHz 모노 16비트 소리 조각. 작업 스레드에서 호출됩니다.</summary>
        event Action<byte[]> Chunk;
        /// <summary>녹음이 끊겼을 때.</summary>
        event Action<string> Failed;
        /// <summary>녹음을 시작합니다. 성공하면 null, 아니면 이유.</summary>
        string Start(string deviceName);
    }

    /// <summary>Windows의 녹음 기능(waveIn)으로 마이크를 읽습니다. 추가 설치가 필요 없습니다.</summary>
    public sealed class MicCapture : IMicrophone
    {
        private const int Buffers = 10;
        private const uint Mapper = 0xFFFFFFFF; // Windows 기본 녹음 장치
        private const uint CallbackEvent = 0x00050000;
        private const uint Done = 0x1;

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WaveFormat
        {
            public ushort Tag;
            public ushort Channels;
            public uint SamplesPerSecond;
            public uint BytesPerSecond;
            public ushort BlockAlign;
            public ushort BitsPerSample;
            public ushort Extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveHeader
        {
            public IntPtr Data;
            public uint BufferLength;
            public uint BytesRecorded;
            public IntPtr User;
            public uint Flags;
            public uint Loops;
            public IntPtr Next;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DeviceCapabilities
        {
            public ushort Manufacturer;
            public ushort Product;
            public uint Version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string Name;
            public uint Formats;
            public ushort Channels;
            public ushort Reserved;
        }

        [DllImport("winmm.dll")]
        private static extern uint waveInGetNumDevs();

        [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "waveInGetDevCapsW")]
        private static extern int waveInGetDevCaps(IntPtr id, out DeviceCapabilities caps, int size);

        [DllImport("winmm.dll")]
        private static extern int waveInOpen(out IntPtr handle, uint device, ref WaveFormat format,
            IntPtr callback, IntPtr instance, uint flags);

        [DllImport("winmm.dll")]
        private static extern int waveInPrepareHeader(IntPtr handle, IntPtr header, int size);

        [DllImport("winmm.dll")]
        private static extern int waveInUnprepareHeader(IntPtr handle, IntPtr header, int size);

        [DllImport("winmm.dll")]
        private static extern int waveInAddBuffer(IntPtr handle, IntPtr header, int size);

        [DllImport("winmm.dll")]
        private static extern int waveInStart(IntPtr handle);

        [DllImport("winmm.dll")]
        private static extern int waveInReset(IntPtr handle);

        [DllImport("winmm.dll")]
        private static extern int waveInClose(IntPtr handle);

        private readonly IntPtr[] headers = new IntPtr[Buffers];
        private readonly IntPtr[] data = new IntPtr[Buffers];
        private readonly AutoResetEvent ready = new AutoResetEvent(false);
        private IntPtr handle;
        private Thread thread;
        private volatile bool running;

        public event Action<byte[]> Chunk;
        public event Action<string> Failed;

        public static List<string> Devices()
        {
            var names = new List<string>();
            uint count = waveInGetNumDevs();
            for (uint i = 0; i < count; i++)
            {
                DeviceCapabilities caps;
                if (waveInGetDevCaps((IntPtr)i, out caps, Marshal.SizeOf(typeof(DeviceCapabilities))) == 0)
                    names.Add(caps.Name);
                else
                    names.Add("#" + i);
            }
            return names;
        }

        public string Start(string deviceName)
        {
            string cannot = Lang.T("마이크를 열 수 없습니다. 연결과 Windows의 마이크 권한을 확인하세요",
                "无法打开麦克风，请检查连接和 Windows 的麦克风权限",
                "Could not open the microphone. Check the connection and Windows microphone permission");
            int index = string.IsNullOrEmpty(deviceName) ? -1 : Devices().IndexOf(deviceName);
            var format = new WaveFormat
            {
                Tag = 1, Channels = 1, SamplesPerSecond = SpeechSegmenter.SampleRate,
                BytesPerSecond = SpeechSegmenter.SampleRate * 2, BlockAlign = 2, BitsPerSample = 16
            };
            if (waveInOpen(out handle, index < 0 ? Mapper : (uint)index, ref format,
                ready.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CallbackEvent) != 0)
            {
                handle = IntPtr.Zero;
                return cannot;
            }

            int size = Marshal.SizeOf(typeof(WaveHeader));
            for (int i = 0; i < Buffers; i++)
            {
                data[i] = Marshal.AllocHGlobal(SpeechSegmenter.ChunkBytes);
                headers[i] = Marshal.AllocHGlobal(size);
                var header = new WaveHeader { Data = data[i], BufferLength = SpeechSegmenter.ChunkBytes };
                Marshal.StructureToPtr(header, headers[i], false);
                if (waveInPrepareHeader(handle, headers[i], size) != 0 ||
                    waveInAddBuffer(handle, headers[i], size) != 0)
                {
                    Dispose();
                    return cannot;
                }
            }
            if (waveInStart(handle) != 0)
            {
                Dispose();
                return cannot;
            }

            running = true;
            thread = new Thread(Read) { IsBackground = true, Name = "microphone" };
            thread.Start();
            return null;
        }

        private void Read()
        {
            int size = Marshal.SizeOf(typeof(WaveHeader));
            int next = 0; // 녹음 순서대로 처리합니다.
            DateTime heard = DateTime.UtcNow;
            while (running)
            {
                ready.WaitOne(100);
                while (running)
                {
                    var header = (WaveHeader)Marshal.PtrToStructure(headers[next], typeof(WaveHeader));
                    if ((header.Flags & Done) == 0) break;
                    var chunk = new byte[header.BytesRecorded];
                    Marshal.Copy(data[next], chunk, 0, chunk.Length);
                    if (waveInAddBuffer(handle, headers[next], size) != 0)
                    {
                        Fail();
                        return;
                    }
                    next = (next + 1) % Buffers;
                    heard = DateTime.UtcNow;
                    if (running && chunk.Length > 0 && Chunk != null) Chunk(chunk);
                }
                if (running && DateTime.UtcNow - heard > TimeSpan.FromSeconds(3))
                {
                    Fail();
                    return;
                }
            }
        }

        private void Fail()
        {
            if (running && Failed != null)
                Failed(Lang.T("마이크에서 소리가 오지 않아 멈췄습니다", "麦克风没有声音输入，已停止", "Stopped because no sound is coming from the microphone"));
        }

        public void Dispose()
        {
            running = false;
            ready.Set();
            if (thread != null && thread != Thread.CurrentThread) thread.Join(1000);
            thread = null;
            if (handle == IntPtr.Zero) return;
            waveInReset(handle);
            int size = Marshal.SizeOf(typeof(WaveHeader));
            for (int i = 0; i < Buffers; i++)
            {
                if (headers[i] != IntPtr.Zero)
                {
                    waveInUnprepareHeader(handle, headers[i], size);
                    Marshal.FreeHGlobal(headers[i]);
                    headers[i] = IntPtr.Zero;
                }
                if (data[i] != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(data[i]);
                    data[i] = IntPtr.Zero;
                }
            }
            waveInClose(handle);
            handle = IntPtr.Zero;
        }
    }
}
