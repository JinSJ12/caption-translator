using System;
using System.Collections.Generic;
using System.IO;

namespace CaptionReceiver
{
    /// <summary>
    /// 마이크 소리(16kHz 모노 16비트, 50ms 조각)에서 말한 구간을 잘라냅니다.
    /// 소리가 기준보다 크면 시작하고, 0.8초 조용하면 한 문장이 끝난 것으로 봅니다.
    /// </summary>
    public class SpeechSegmenter
    {
        public const int SampleRate = 16000;
        public const int ChunkBytes = SampleRate * 2 / 20; // 50ms
        private const int PreRollChunks = 6;   // 말 첫머리가 잘리지 않게 앞의 0.3초를 붙입니다.
        private const int StartChunks = 2;     // 이만큼 이어서 커야 말로 봅니다. (딸깍 소리 무시)
        private const int EndChunks = 16;      // 0.8초 조용하면 끝
        private const int KeepQuietChunks = 4; // 끝에 남기는 조용한 구간 0.2초
        private const int MinLoudChunks = 5;   // 큰 소리가 0.25초보다 짧으면 버립니다.
        public const int MaxBytes = SampleRate * 2 * 12; // 12초에서 끊습니다.

        private readonly Queue<byte[]> before = new Queue<byte[]>();
        private MemoryStream current;
        private int loud;
        private int quiet;
        private int onset;

        public SpeechSegmenter()
        {
            Threshold = 35;
            Limit = MaxBytes;
        }

        /// <summary>말로 보는 최소 크기(0~100). Level과 같은 눈금입니다.</summary>
        public int Threshold { get; set; }

        /// <summary>한 문장이 끊기는 최대 길이(바이트). 기본은 MaxBytes(12초)이지만, 소스(게임·영상)
        /// 음성처럼 마이크와 인식 자원(stt.py)을 함께 쓰는 쪽에서 한 번에 너무 오래 붙잡지 않도록
        /// 더 짧게 줄여 쓸 수 있습니다.</summary>
        public int Limit { get; set; }

        public bool Speaking { get { return current != null; } }

        /// <summary>소리 크기 0~100. -60dB 이하가 0, 최대 크기가 100입니다.</summary>
        public static int Level(byte[] chunk)
        {
            if (chunk.Length < 2) return 0;
            double sum = 0;
            for (int i = 0; i + 1 < chunk.Length; i += 2)
            {
                double sample = (short)(chunk[i] | (chunk[i + 1] << 8)) / 32768.0;
                sum += sample * sample;
            }
            double rms = Math.Sqrt(sum / (chunk.Length / 2));
            if (rms <= 0) return 0;
            double decibel = 20 * Math.Log10(rms);
            return (int)Math.Max(0, Math.Min(100, Math.Round((decibel + 60) * 100 / 60)));
        }

        /// <summary>조각을 넣고, 문장이 끝났으면 그 소리를 돌려줍니다. 아니면 null.</summary>
        public byte[] Feed(byte[] chunk)
        {
            bool isLoud = Level(chunk) >= Math.Max(1, Threshold);
            if (current == null)
            {
                before.Enqueue(chunk);
                while (before.Count > PreRollChunks) before.Dequeue();
                onset = isLoud ? onset + 1 : 0;
                if (onset < StartChunks) return null;
                current = new MemoryStream();
                foreach (byte[] part in before) current.Write(part, 0, part.Length);
                before.Clear();
                loud = onset;
                quiet = 0;
                return null;
            }

            current.Write(chunk, 0, chunk.Length);
            if (isLoud)
            {
                loud++;
                quiet = 0;
            }
            else
            {
                quiet++;
            }
            return quiet >= EndChunks || current.Length >= Limit ? Flush() : null;
        }

        /// <summary>지금까지 모은 문장을 끝냅니다. 너무 짧으면 null.</summary>
        public byte[] Flush()
        {
            byte[] result = null;
            if (current != null && loud >= MinLoudChunks)
            {
                int extra = Math.Max(0, quiet - KeepQuietChunks) * ChunkBytes;
                int length = (int)Math.Min(Limit, current.Length - extra);
                result = new byte[length];
                Array.Copy(current.GetBuffer(), result, length);
            }
            Reset();
            return result;
        }

        /// <summary>모은 소리를 모두 버립니다.</summary>
        public void Reset()
        {
            current = null;
            before.Clear();
            loud = quiet = onset = 0;
        }
    }
}
