using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace CaptionReceiver
{
    /// <summary>
    /// VRChat이 자기 PC에 남기는 로그를 읽어 내 표시 이름과 같은 방에 있는 사람을 알아냅니다.
    /// 파일을 읽기만 하며 게임 프로세스에는 접근하지 않습니다. 로그인 정보도 쓰지 않습니다.
    /// </summary>
    public class VrcLog
    {
        private const string Pattern = "output_log_*.txt";
        private const int OlderFiles = 5; // 이름을 찾으려고 거슬러 보는 이전 로그 수

        // 월드가 로그에 남기는 글과 섞이지 않게, 줄 처음의 시각부터 맞춰 봅니다.
        private static readonly Regex Behaviour = new Regex(
            @"^\d{4}\.\d{2}\.\d{2} \d{2}:\d{2}:\d{2} \w+\s+-\s+\[Behaviour\] (.*?)\s*$");
        private static readonly Regex UserId = new Regex(@" \(usr_[0-9a-fA-F\-]+\)$");

        // VRChat이 이 PC에서 현재 값을 알려주는 조회 서비스(OSCQuery)의 포트를 남기는 줄
        private static readonly Regex QueryService = new Regex(
            @"^\d{4}\.\d{2}\.\d{2} \d{2}:\d{2}:\d{2} \w+\s+-\s+Advertising Service VRChat-Client-\S+ of type OSCQuery on (\d{1,5})\s*$");

        private readonly string folder;
        private readonly List<string> players = new List<string>();
        private string file;
        private long position;
        private bool searchedOlder;

        public VrcLog(string folder)
        {
            this.folder = folder;
        }

        public static string DefaultFolder
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "AppData", "LocalLow", "VRChat", "VRChat");
            }
        }

        /// <summary>내 표시 이름. 아직 모르면 null.</summary>
        public string LocalName { get; private set; }

        /// <summary>LocalName이 가장 최근 로그(지금 실행)에서 나온 것인지.</summary>
        public bool Recognized { get; private set; }

        /// <summary>가장 최근 로그 기준으로 지금 방에 있는 사람. 들어온 순서입니다.</summary>
        public IList<string> Players { get { return players; } }

        /// <summary>
        /// 가장 최근 로그 기준으로 지금 들어가 있는 방("월드:번호"). 방에 없으면 null.
        /// 같은 방에 있는 사람은 같은 값이 됩니다.
        /// </summary>
        public string Instance { get; private set; }

        /// <summary>지금 방의 전체 주소("월드:번호~설정"). 방에 없으면 null.</summary>
        public string Location { get; private set; }
        /// <summary>지금 방의 월드 이름. 모르면 빈 글자.</summary>
        public string World { get; private set; }
        private string enteringWorld = "";

        /// <summary>가장 최근 로그에 적힌 OSCQuery 포트. 없으면 0.</summary>
        public int QueryPort { get; private set; }

        /// <summary>서버에 보내는 방 표시. 원래 방 주소를 알 수 없게 해시로 바꿉니다. 방이 없으면 빈 글자.</summary>
        public static string RoomKey(string instance)
        {
            if (string.IsNullOrEmpty(instance)) return "";
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes("CaptionReceiver-room:" + instance));
                return BitConverter.ToString(hash, 0, 16).Replace("-", "").ToLowerInvariant();
            }
        }

        /// <summary>새로 쌓인 내용을 읽습니다. 로그가 없거나 읽을 수 없으면 그대로 둡니다.</summary>
        public void Update()
        {
            try
            {
                if (!Directory.Exists(folder)) return;
                string[] files = Directory.GetFiles(folder, Pattern);
                if (files.Length == 0) return;
                // 파일 이름에 시작 시각이 있어 이름 순서가 시간 순서입니다.
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                string newest = files[files.Length - 1];
                if (newest != file)
                {
                    file = newest;
                    position = 0;
                    players.Clear();
                    Recognized = false;
                    Instance = null;
                    Location = null;
                    enteringWorld = "";
                    QueryPort = 0;
                }
                position = Read(file, position, Process);
                if (LocalName == null && !searchedOlder)
                {
                    searchedOlder = true;
                    for (int i = files.Length - 2; i >= 0 && i >= files.Length - 1 - OlderFiles; i--)
                    {
                        string found = null;
                        Read(files[i], 0, line => found = LocalNameIn(line) ?? found);
                        if (found == null) continue;
                        LocalName = found;
                        break;
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>start부터 끝난 줄들을 읽고, 다음에 이어 읽을 위치를 돌려줍니다.</summary>
        private static long Read(string path, long start, Action<string> handle)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            {
                if (stream.Length < start) start = 0;
                stream.Position = start;
                var buffer = new byte[65536];
                using (var line = new MemoryStream())
                {
                    long consumed = start;
                    long offset = start;
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        int from = 0;
                        for (int i = 0; i < read; i++)
                        {
                            if (buffer[i] != (byte)'\n') continue;
                            line.Write(buffer, from, i - from);
                            handle(Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length).TrimEnd('\r'));
                            line.SetLength(0);
                            from = i + 1;
                            consumed = offset + from;
                        }
                        line.Write(buffer, from, read - from);
                        offset += read;
                    }
                    return consumed;
                }
            }
        }

        private static string Body(string line)
        {
            Match match = Behaviour.Match(line);
            return match.Success ? match.Groups[1].Value : null;
        }

        private static string LocalNameIn(string line)
        {
            const string start = "Initialized PlayerAPI \"";
            const string end = "\" is local";
            string body = Body(line);
            if (body == null || !body.StartsWith(start, StringComparison.Ordinal) ||
                !body.EndsWith(end, StringComparison.Ordinal) || body.Length <= start.Length + end.Length)
                return null;
            return body.Substring(start.Length, body.Length - start.Length - end.Length);
        }

        private void Process(string line)
        {
            string body = Body(line);
            if (body == null)
            {
                Match service = QueryService.Match(line);
                int port;
                if (service.Success && int.TryParse(service.Groups[1].Value, out port) && port > 0 && port < 65536)
                    QueryPort = port;
                return;
            }
            if (body.StartsWith("Joining wrld_", StringComparison.Ordinal))
            {
                // "Joining wrld_…:12345~region(jp)" 에서 뒤의 방 설정은 빼고 씁니다.
                Location = body.Substring("Joining ".Length).Trim();
                World = enteringWorld;
                Instance = Location.Split('~')[0].Trim();
                players.Clear();
            }
            else if (body == "OnLeftRoom")
            {
                Instance = null;
                Location = null;
                players.Clear();
            }
            else if (body.StartsWith("Entering Room: ", StringComparison.Ordinal))
            {
                enteringWorld = body.Substring("Entering Room: ".Length);
            }
            else if (body.StartsWith("OnPlayerJoined ", StringComparison.Ordinal))
            {
                string name = UserId.Replace(body.Substring("OnPlayerJoined ".Length), "");
                if (!players.Contains(name)) players.Add(name);
            }
            else if (body.StartsWith("OnPlayerLeft ", StringComparison.Ordinal))
            {
                players.Remove(UserId.Replace(body.Substring("OnPlayerLeft ".Length), ""));
            }
            else
            {
                string local = LocalNameIn(line);
                if (local == null) return;
                LocalName = local;
                Recognized = true;
            }
        }
    }

    /// <summary>VRChat 실행 확인과 실행.</summary>
    public static class VrcGame
    {
        public static bool IsRunning()
        {
            System.Diagnostics.Process[] found = System.Diagnostics.Process.GetProcessesByName("VRChat");
            foreach (System.Diagnostics.Process process in found) process.Dispose();
            return found.Length > 0;
        }

        /// <summary>Steam으로 VRChat을 켭니다. 성공하면 null, 아니면 이유.</summary>
        public static string Launch()
        {
            try
            {
                using (System.Diagnostics.Process.Start(new ProcessStartInfo("steam://rungameid/438100")
                    { UseShellExecute = true })) { }
                return null;
            }
            catch (Exception)
            {
                return Lang.T("Steam을 열지 못했습니다. VRChat을 직접 켜 주세요", "无法打开 Steam，请手动启动 VRChat", "Could not open Steam. Please start VRChat yourself");
            }
        }
    }
}
