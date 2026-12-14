using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace CaptionReceiver
{
    /// <summary>"소스"의 소리를 가져오는 방법. 시험할 때는 가짜를 씁니다.</summary>
    public interface ISourceCapture : IDisposable
    {
        /// <summary>16kHz 모노 16비트 소리 조각. 작업 스레드에서 호출됩니다.</summary>
        event Action<byte[]> Chunk;
        /// <summary>캡처가 끊겼을 때.</summary>
        event Action<string> Failed;
        /// <summary>녹음을 시작합니다. 성공하면 null, 아니면 이유.</summary>
        string Start();
    }

    /// <summary>
    /// 지금 PC가 스피커로 내보내는 소리 전체(마이크는 빼고)를 녹음합니다. 어떤 프로그램 소리인지는
    /// 가리지 않고 다 섞여서 잡힙니다(윈도우의 "장치 단위 루프백"만 되고, 이 PC에서는 "프로그램
    /// 하나만 지정"하는 새 방식이 되지 않아 이렇게 만들었습니다 - ProcessAudioCapture 시험 기록 참고).
    /// </summary>
    public sealed class SystemAudioCapture : ISourceCapture
    {
        private const int AUDCLNT_SHAREMODE_SHARED = 0;
        private const int AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
        private const int AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000;
        private static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
        private static readonly Guid IID_IAudioCaptureClient = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
        private static readonly Guid IID_IMMDeviceEnumerator = new Guid("A95664D2-9614-4F35-A746-DE8DB63617E6");
        private static readonly Guid CLSID_MMDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveFormatHeader
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            int Initialize(int shareMode, int streamFlags, long hnsBufferDuration, long hnsPeriodicity,
                IntPtr format, IntPtr audioSessionGuid);
            int GetBufferSize(out uint bufferFrameCount);
            int GetStreamLatency(out long latency);
            int GetCurrentPadding(out uint padding);
            int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
            int GetMixFormat(out IntPtr format);
            int GetDevicePeriod(out long defaultDevicePeriod, out long minimumDevicePeriod);
            int Start();
            int Stop();
            int Reset();
            int SetEventHandle(IntPtr eventHandle);
            int GetService(ref Guid riid, out IntPtr service);
        }

        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            int GetBuffer(out IntPtr data, out uint framesAvailable, out uint flags,
                out long devicePosition, out long qpcPosition);
            int ReleaseBuffer(uint framesRead);
            int GetNextPacketSize(out uint framesInNextPacket);
        }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints_NotUsed();
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IntPtr endpoint);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, out IntPtr iface);
        }

        [DllImport("ole32.dll")]
        private static extern int CoCreateInstance(ref Guid clsid, IntPtr inner, int context, ref Guid iid, out IntPtr instance);

        [DllImport("ole32.dll")]
        private static extern void CoTaskMemFree(IntPtr ptr);

        private static readonly byte[] EmptyBytes = new byte[0];
        private IAudioClient client;
        private IAudioCaptureClient capture;
        private EventWaitHandle bufferEvent;
        private Thread thread;
        private volatile bool running;
        private int sourceChannels;
        private int sourceRate;
        private bool sourceFloat;
        private int sourceBits;

        /// <summary>16kHz 모노 16비트로 바꾼 소리 조각. 작업 스레드에서 호출됩니다.</summary>
        public event Action<byte[]> Chunk;
        /// <summary>장치가 바뀌는 등으로 캡처가 끊겼을 때.</summary>
        public event Action<string> Failed;

        public string Start()
        {
            try
            {
                Guid clsid = CLSID_MMDeviceEnumerator;
                Guid iidEnum = IID_IMMDeviceEnumerator;
                IntPtr enumPtr;
                if (CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iidEnum, out enumPtr) != 0)
                    return Lang.T("오디오 장치를 찾지 못했습니다", "找不到音频设备", "Could not find an audio device");
                var enumerator = (IMMDeviceEnumerator)Marshal.GetObjectForIUnknown(enumPtr);
                Marshal.Release(enumPtr);
                IntPtr devicePtr;
                if (enumerator.GetDefaultAudioEndpoint(0 /*eRender*/, 0 /*eConsole*/, out devicePtr) != 0)
                    return Lang.T("재생 장치가 없습니다", "没有播放设备", "No playback device");
                var device = (IMMDevice)Marshal.GetObjectForIUnknown(devicePtr);
                Marshal.Release(devicePtr);

                Guid iidClient = IID_IAudioClient;
                IntPtr clientPtr;
                if (device.Activate(ref iidClient, 1 /*CLSCTX_INPROC_SERVER*/, IntPtr.Zero, out clientPtr) != 0)
                    return Lang.T("오디오 장치를 열지 못했습니다", "无法打开音频设备", "Could not open the audio device");
                client = (IAudioClient)Marshal.GetObjectForIUnknown(clientPtr);
                Marshal.Release(clientPtr);

                IntPtr formatPtr;
                if (client.GetMixFormat(out formatPtr) != 0)
                    return Lang.T("소리 형식을 읽지 못했습니다", "无法读取音频格式", "Could not read the audio format");
                var header = (WaveFormatHeader)Marshal.PtrToStructure(formatPtr, typeof(WaveFormatHeader));
                sourceChannels = Math.Max(1, (int)header.nChannels);
                sourceRate = (int)header.nSamplesPerSec;
                sourceBits = header.wBitsPerSample;
                sourceFloat = header.wFormatTag == 3; // WAVE_FORMAT_IEEE_FLOAT
                if (header.wFormatTag == 0xFFFE && header.cbSize >= 22) // WAVE_FORMAT_EXTENSIBLE
                {
                    // SubFormat GUID의 첫 4바이트(Data1)가 1이면 PCM, 3이면 IEEE float.
                    int subFormatData1 = Marshal.ReadInt32(formatPtr, 26);
                    sourceFloat = subFormatData1 == 3;
                }

                int hr = client.Initialize(AUDCLNT_SHAREMODE_SHARED,
                    AUDCLNT_STREAMFLAGS_LOOPBACK | AUDCLNT_STREAMFLAGS_EVENTCALLBACK, 2000000, 0, formatPtr, IntPtr.Zero);
                CoTaskMemFree(formatPtr);
                if (hr != 0)
                    return Lang.T("녹음을 열지 못했습니다", "无法开始录音", "Could not open recording") + " (0x" + hr.ToString("X8") + ")";

                bufferEvent = new EventWaitHandle(false, EventResetMode.AutoReset);
                client.SetEventHandle(bufferEvent.SafeWaitHandle.DangerousGetHandle());

                Guid iidCapture = IID_IAudioCaptureClient;
                IntPtr capturePtr;
                client.GetService(ref iidCapture, out capturePtr);
                capture = (IAudioCaptureClient)Marshal.GetObjectForIUnknown(capturePtr);
                Marshal.Release(capturePtr);

                client.Start();
                running = true;
                thread = new Thread(Read) { IsBackground = true, Name = "system-audio" };
                thread.Start();
                return null;
            }
            catch (Exception error)
            {
                Dispose();
                return Lang.T("녹음을 시작하지 못했습니다: ", "无法开始录音：", "Could not start recording: ") + error.Message;
            }
        }

        private void Read()
        {
            double resample = 0;
            float filtered = 0f;
            bool filterReady = false;
            while (running)
            {
                if (!bufferEvent.WaitOne(500))
                {
                    if (!running) return;
                    continue;
                }
                try
                {
                    uint packet;
                    capture.GetNextPacketSize(out packet);
                    while (packet > 0 && running)
                    {
                        IntPtr data; uint frames; uint flags; long devPos; long qpc;
                        int hr = capture.GetBuffer(out data, out frames, out flags, out devPos, out qpc);
                        // 실패하면(hr != 0) frames 등은 쓰레기 값일 수 있어 그대로 쓰지 않고 건너뜁니다.
                        if (hr == 0 && frames > 0 && frames <= packet)
                        {
                            bool silent = (flags & 0x2) != 0; // AUDCLNT_BUFFERFLAGS_SILENT
                            byte[] mono = Downsample(data, (int)frames, silent, sourceChannels, sourceRate,
                                sourceFloat, sourceBits, ref resample, ref filtered, ref filterReady);
                            if (mono.Length > 0 && Chunk != null) Chunk(mono);
                        }
                        if (hr == 0) capture.ReleaseBuffer(frames);
                        else break;
                        capture.GetNextPacketSize(out packet);
                    }
                }
                catch (Exception error)
                {
                    if (running) { running = false; if (Failed != null) Failed(error.Message); }
                    return;
                }
            }
        }

        // frames개의(원래 샘플레이트·채널·형식) 소리를 16kHz 모노 16비트로 내려 보냅니다.
        // 그냥 한 샘플만 골라 뽑으면(점 샘플링) 높은 주파수가 낮은 대역으로 접혀 들어가는 에일리어싱
        // 잡음이 생겨, 소리 크기는 멀쩡해도 Whisper의 음성 감지(VAD)가 말소리로 안 잡는 문제(STT 인식 실패)가
        // 있었습니다. 그래서 내려 받기 전에 한 번 저역통과 필터(1차 IIR, 차단 주파수 약 7.5kHz)를
        // 거쳐 높은 주파수를 미리 깎아내고, 그 뒤에 골라 뽑습니다 — 이렇게 하면 접혀 들어갈 높은
        // 주파수 성분 자체가 줄어서 소리가 훨씬 또렷하게(STT가 알아듣기 좋게) 남습니다.
        private static byte[] Downsample(IntPtr data, int frames, bool silent, int channels, int rate,
            bool isFloat, int bits, ref double carry, ref float filtered, ref bool filterReady)
        {
            if (frames <= 0) return EmptyBytes;
            int bytesPerSample = bits / 8;
            int frameBytes = bytesPerSample * channels;
            double step = rate / 16000.0;
            // 1차 저역통과: y += alpha * (x - y). 차단 주파수가 높을수록 alpha가 커집니다.
            const double cutoffHz = 7500.0;
            double rc = 1.0 / (2.0 * Math.PI * cutoffHz);
            double dt = 1.0 / Math.Max(1, rate);
            float alpha = (float)(dt / (rc + dt));
            int capacity = Math.Max(4, frames / Math.Max(1, (int)step) * 2 + 4);
            var outBytes = new List<byte>(capacity);
            for (int i = 0; i < frames; i++)
            {
                float mix = 0f;
                if (!silent)
                {
                    IntPtr frameStart = data + i * frameBytes;
                    for (int c = 0; c < channels; c++)
                    {
                        IntPtr p = frameStart + c * bytesPerSample;
                        float sample;
                        if (isFloat) sample = Marshal.PtrToStructure<float>(p);
                        else sample = Marshal.ReadInt16(p) / 32768f;
                        mix += sample;
                    }
                    mix /= channels;
                }
                if (!filterReady) { filtered = mix; filterReady = true; }
                else filtered += alpha * (mix - filtered);
                carry += 1.0;
                if (carry < step) continue;
                carry -= step;
                float sample32 = filtered;
                if (sample32 > 1f) sample32 = 1f; else if (sample32 < -1f) sample32 = -1f;
                short sample16 = (short)(sample32 * 32767f);
                outBytes.Add((byte)(sample16 & 0xFF));
                outBytes.Add((byte)((sample16 >> 8) & 0xFF));
            }
            return outBytes.ToArray();
        }

        public void Dispose()
        {
            running = false;
            if (bufferEvent != null) bufferEvent.Set();
            if (thread != null && thread != Thread.CurrentThread) thread.Join(500);
            thread = null;
            try { if (client != null) client.Stop(); } catch (Exception) { }
            client = null;
            capture = null;
            if (bufferEvent != null) { bufferEvent.Dispose(); bufferEvent = null; }
        }
    }
}
