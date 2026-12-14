using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;

namespace CaptionReceiver
{
    /// <summary>
    /// 사용자가 실행한 RivaTuner Statistics Server(RTSS)에 자막 글자를 보냅니다.
    /// RTSS가 다른 프로그램에 열어 둔 공유 메모리의 OSD 칸에 글자를 쓰는 방식이며,
    /// 게임 화면에 그리는 일은 RTSS가 합니다. 이 앱은 게임 프로세스에 접근하지 않습니다.
    /// </summary>
    public class RtssOsd : IDisposable
    {
        /// <summary>RTSS가 켜져 있지 않을 때 Show가 돌려주는 설명.</summary>
        public static string NotRunning
        {
            get { return Lang.T("RTSS가 실행되어 있지 않습니다", "RTSS 未运行", "RTSS isn't running"); }
        }

        private const string Owner = "CaptionReceiver";
        private const uint Signature = 0x52545353; // 'RTSS'
        private const int TextLength = 256;        // szOSD, szOSDOwner
        private const int ExtendedLength = 4096;   // szOSDEx (공유 메모리 2.7 이상)
        private const int OsdFrameOffset = 32;
        // 프로그램 항목(RTSS_SHARED_MEMORY_APP_ENTRY) 안의 위치. SDK의 RTSSSharedMemory.h 기준.
        private const int FrameTimeOffset = 272;     // dwTime1
        private const int ZoomOffset = 324;          // dwOSDPixel
        private const int ResolutionXOffset = 9224;  // dwResolutionX
        private const int ResolutionYOffset = 9228;  // dwResolutionY

        private readonly string mapName;

        public RtssOsd() : this("RTSSSharedMemoryV2") { }

        /// <summary>시험할 때는 다른 이름의 공유 메모리를 씁니다.</summary>
        public RtssOsd(string mapName)
        {
            this.mapName = mapName;
        }

        /// <summary>최근 자막을 RTSS에 보여줄 글자로 만듭니다.</summary>
        public static string Compose(IList<Translation> visible, bool showOriginal)
        {
            var text = new StringBuilder();
            for (int i = Math.Max(0, visible.Count - 2); i < visible.Count; i++)
            {
                Translation item = visible[i];
                if (text.Length > 0) text.Append('\n');
                if (item.Speaker != null)
                    text.Append(Clean(CaptionStore.DisplayName(item.Speaker))).Append(": ");
                if (showOriginal && i == visible.Count - 1) text.Append(Clean(item.Original)).Append('\n');
                text.Append(Clean(item.Text));
            }
            return text.ToString();
        }

        // 받은 글자의 꺾쇠가 RTSS의 꾸밈 명령으로 해석되지 않게 바꿉니다.
        private static string Clean(string value)
        {
            return value.Replace('<', '(').Replace('>', ')').Replace('\r', ' ').Replace('\n', ' ');
        }

        /// <summary>글자를 보내고, 화면에 보여줄 상태 설명을 돌려줍니다.</summary>
        public string Show(string text)
        {
            return Access(view =>
            {
                long entry = FindEntry(view, true);
                if (entry < 0) return Lang.T("RTSS의 빈 표시 칸이 없습니다", "RTSS 没有空闲的显示槽位", "No free RTSS display slot");
                uint version = view.ReadUInt32(4);
                uint entrySize = view.ReadUInt32(20);
                WriteText(view, entry + TextLength, Owner, TextLength);
                if (version >= 0x00020007 && entrySize >= TextLength * 2 + ExtendedLength)
                {
                    WriteText(view, entry, "", TextLength);
                    WriteText(view, entry + TextLength * 2, text, ExtendedLength);
                }
                else
                {
                    WriteText(view, entry, text, TextLength);
                }
                Advance(view);
                return Lang.T("RTSS로 보내는 중", "正在发送到 RTSS", "Sending to RTSS");
            });
        }

        /// <summary>
        /// RTSS가 지금 그리고 있는 게임의 화면 크기와 확대 배율. 알 수 없으면 null.
        /// 여러 프로그램이 있으면 화면이 가장 큰 것을 게임으로 봅니다. (공유 메모리 2.20 이상)
        /// </summary>
        public RtssGame FindGame()
        {
            RtssGame best = null;
            Access(view =>
            {
                uint version = view.ReadUInt32(4);
                long size = view.ReadUInt32(8);
                long offset = view.ReadUInt32(12);
                long count = view.ReadUInt32(16);
                if (version < 0x00020014 || size < ResolutionYOffset + 4 || offset + size * count > view.Capacity)
                    return "";
                uint now = unchecked((uint)Environment.TickCount);
                for (long i = 0; i < count; i++)
                {
                    long entry = offset + i * size;
                    if (view.ReadUInt32(entry) == 0) continue;
                    // 최근 10초 안에 화면을 그린 프로그램만 봅니다.
                    uint lastFrame = view.ReadUInt32(entry + FrameTimeOffset);
                    if (unchecked(now - lastFrame) > 10000) continue;
                    var game = new RtssGame
                    {
                        Width = (int)view.ReadUInt32(entry + ResolutionXOffset),
                        Height = (int)view.ReadUInt32(entry + ResolutionYOffset),
                        Zoom = (int)view.ReadUInt32(entry + ZoomOffset)
                    };
                    if (game.Width < 320 || game.Height < 200 || game.Width > 16384 || game.Height > 16384) continue;
                    if (game.Zoom < 1 || game.Zoom > 16) game.Zoom = 1;
                    if (best == null || (long)game.Width * game.Height > (long)best.Width * best.Height) best = game;
                }
                return "";
            });
            return best;
        }

        /// <summary>RTSS가 붙어 있는 프로그램들.</summary>
        public List<RtssApp> ListApps()
        {
            var apps = new List<RtssApp>();
            Access(view =>
            {
                uint version = view.ReadUInt32(4);
                long size = view.ReadUInt32(8);
                long offset = view.ReadUInt32(12);
                long count = view.ReadUInt32(16);
                if (size < 264 || offset + size * count > view.Capacity) return "";
                bool hasResolution = version >= 0x00020014 && size >= ResolutionYOffset + 4;
                for (long i = 0; i < count; i++)
                {
                    long entry = offset + i * size;
                    if (view.ReadUInt32(entry) == 0) continue;
                    var bytes = new byte[260];
                    view.ReadArray(entry + 4, bytes, 0, bytes.Length);
                    int end = Array.IndexOf(bytes, (byte)0);
                    string path = Encoding.Default.GetString(bytes, 0, end < 0 ? bytes.Length : end);
                    var app = new RtssApp { Name = path.Substring(path.LastIndexOf('\\') + 1) };
                    if (hasResolution)
                    {
                        app.Width = (int)view.ReadUInt32(entry + ResolutionXOffset);
                        app.Height = (int)view.ReadUInt32(entry + ResolutionYOffset);
                        if (app.Width < 0 || app.Width > 16384 || app.Height < 0 || app.Height > 16384)
                            app.Width = app.Height = 0;
                    }
                    if (app.Name.Length > 0) apps.Add(app);
                }
                return "";
            });
            return apps;
        }

        /// <summary>이 앱이 쓰던 칸을 비웁니다.</summary>
        public void Clear()
        {
            Access(view =>
            {
                long entry = FindEntry(view, false);
                if (entry < 0) return "";
                var empty = new byte[Math.Min((int)view.ReadUInt32(20), TextLength * 2 + ExtendedLength)];
                view.WriteArray(entry, empty, 0, empty.Length);
                Advance(view);
                return "";
            });
        }

        public void Dispose()
        {
            Clear();
        }

        private string Access(Func<MemoryMappedViewAccessor, string> action)
        {
            try
            {
                using (MemoryMappedFile map = MemoryMappedFile.OpenExisting(mapName, MemoryMappedFileRights.ReadWrite))
                using (MemoryMappedViewAccessor view = map.CreateViewAccessor())
                {
                    if (view.ReadUInt32(0) != Signature || view.ReadUInt32(4) < 0x00020000)
                        return Lang.T("RTSS 공유 메모리 형식을 알 수 없습니다", "无法识别 RTSS 共享内存格式", "Unrecognized RTSS shared-memory format");
                    return action(view);
                }
            }
            catch (FileNotFoundException)
            {
                return NotRunning;
            }
            catch (UnauthorizedAccessException)
            {
                return Lang.T("RTSS에 접근할 수 없습니다. 권한(관리자 실행)이 다른지 확인하세요",
                    "无法访问 RTSS。请检查运行权限（管理员）是否一致",
                    "Can't access RTSS. Check whether it's running with different permissions (as administrator)");
            }
            catch (Exception error)
            {
                return Lang.T("RTSS 오류: ", "RTSS 错误：", "RTSS error: ") + error.Message;
            }
        }

        /// <summary>이 앱의 칸, 없으면(claim) 빈 칸의 위치. 0번 칸은 RTSS가 씁니다.</summary>
        private static long FindEntry(MemoryMappedViewAccessor view, bool claim)
        {
            long size = view.ReadUInt32(20);
            long offset = view.ReadUInt32(24);
            long count = view.ReadUInt32(28);
            if (size < TextLength * 2 || offset <= 0 || count <= 1 || offset + size * count > view.Capacity)
                return -1;

            long free = -1;
            for (long i = 1; i < count; i++)
            {
                long entry = offset + i * size;
                string owner = ReadAscii(view, entry + TextLength, TextLength);
                if (owner == Owner) return entry;
                if (free < 0 && owner.Length == 0) free = entry;
            }
            return claim ? free : -1;
        }

        private static string ReadAscii(MemoryMappedViewAccessor view, long position, int length)
        {
            var bytes = new byte[length];
            view.ReadArray(position, bytes, 0, length);
            int end = Array.IndexOf(bytes, (byte)0);
            return Encoding.ASCII.GetString(bytes, 0, end < 0 ? length : end);
        }

        /// <summary>
        /// Windows의 ANSI 문자표(한국어 Windows는 949, UTF-8 설정을 켰으면 UTF-8)로 씁니다.
        /// 문자표에 없는 글자는 ?로 바뀝니다. 길면 글자 중간이 잘리지 않게 줄입니다.
        /// </summary>
        private static void WriteText(MemoryMappedViewAccessor view, long position, string text, int length)
        {
            Encoding encoding = Encoding.Default;
            while (text.Length > 0 && encoding.GetByteCount(text) > length - 1)
            {
                int cut = text.Length - 1;
                if (cut > 0 && char.IsHighSurrogate(text[cut - 1])) cut--;
                text = text.Substring(0, cut);
            }
            var buffer = new byte[length];
            encoding.GetBytes(text, 0, text.Length, buffer, 0);
            view.WriteArray(position, buffer, 0, length);
        }

        private static void Advance(MemoryMappedViewAccessor view)
        {
            view.Write(OsdFrameOffset, view.ReadUInt32(OsdFrameOffset) + 1);
        }
    }
}
