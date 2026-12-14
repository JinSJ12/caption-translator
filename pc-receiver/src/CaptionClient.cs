using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace CaptionReceiver
{
    public enum ConnectionState { Disconnected, Connecting, Connected }

    /// <summary>서버(봇)가 '점검' 요청에 돌려준 상태.</summary>
    public class ServerHealth
    {
        public string Version;
        public int UptimeSeconds;
        public int Clients, Receivers, Translators, BlockedAddresses;
        public bool VoiceSupported, RoomsSupported, InvitesSupported;
    }

    /// <summary>
    /// 자막 서버(서브컴 또는 봇)에 접속해 번역 결과를 받습니다. 마이크 보내기를 켠 경우에만
    /// 말한 소리를 보냅니다. 알림은 작업 스레드에서 호출됩니다.
    /// </summary>
    public class CaptionClient
    {
        // 앱 업데이트 파일(base64)을 받을 수 있게 넉넉히 잡습니다.
        private const int MaxMessageBytes = 4 * 1024 * 1024;
        private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(3);
        // 서버가 15초마다 ping을 보내므로, 이보다 오래 조용하면 끊긴 것으로 봅니다.
        private static readonly TimeSpan SilenceLimit = TimeSpan.FromSeconds(45);

        public event Action<CaptionClient, ConnectionState, string> StateChanged;
        public event Action<CaptionClient, Translation> Translated;
        /// <summary>번역 전의 문장이 지나갔을 때. 번역이 안 오는 상황을 알려주는 데만 씁니다.</summary>
        public event Action<CaptionClient> SourceSeen;

        /// <summary>보낸 음성의 인식 결과. 실패하면 text 대신 error.</summary>
        public event Action<CaptionClient, string, string> Heard;

        /// <summary>같은 VRChat 방에 있는 앱 사용자들의 닉네임(나 포함).</summary>
        public event Action<CaptionClient, string[]> Members;

        /// <summary>'서버 점검' 요청에 대한 답.</summary>
        public event Action<CaptionClient, ServerHealth> HealthReceived;
        private volatile bool healthSupported;
        public bool SupportsHealth { get { return healthSupported; } }

        /// <summary>서버가 접속할 때 알려 준, 지금 앱보다 새 버전이 있으면 그 번호. 없으면 null.</summary>
        public string LatestVersion { get; private set; }

        /// <summary>'앱 업데이트' 요청에 대한 답. 실패하면 bytes가 null이고 error에 이유.</summary>
        public event Action<CaptionClient, string, string, byte[], string> UpdateReceived;

        /// <summary>게임·영상 등 "소스"의 소리를 보낼 수 있는지(서버가 지원해야 함).</summary>
        private volatile bool sourceTranslationSupported;
        public bool SupportsSourceTranslation { get { return sourceTranslationSupported; } }
        /// <summary>'sourceVoice' 요청에 대한 답(보낸 나에게만 옴). 실패하면 error에 이유.</summary>
        public event Action<CaptionClient, string, string, string, string, string> SourceTranslationReceived;

        /// <summary>게임·영상 등 소스의 소리(16kHz 모노 16비트, base64)를 보냅니다. target은 이
        /// 소스를 캡처한 PC가 읽고 싶은 언어("ko"/"zh"/"en") 하나 — 없으면(null) 서버가 예전처럼
        /// "반대쪽 하나"로 추론합니다.</summary>
        public bool SendSourceVoice(string id, string source, string language, string audioBase64, string target = null)
        {
            ClientWebSocket socket = live;
            if (socket == null || !sourceTranslationSupported || stop.IsCancellationRequested) return false;
            var message = new Dictionary<string, object>
            {
                { "type", "sourceVoice" }, { "id", id }, { "source", source },
                { "language", language }, { "audio", audioBase64 }, { "target", target },
            };
            Enqueue(socket, new JavaScriptSerializer().Serialize(message), null);
            return true;
        }

        private const int MaxQueued = 3;
        private readonly object order = new object();
        private Task tail = Task.FromResult(0); // 보내는 순서를 지킵니다.
        private int queued;
        private volatile ClientWebSocket live; // 인증된 접속
        private volatile bool voiceSupported;
        private volatile bool roomsSupported;

        /// <summary>접속할 때 알려 줄 프로필 이름. Start 전에 정합니다.</summary>
        public string ProfileName { get; set; }

        private volatile int session;

        public bool IsReady { get { return live != null; } }
        /// <summary>인증에 성공할 때마다 커집니다. 다시 연결했는지 알 때 씁니다.</summary>
        public int Session { get { return session; } }
        public bool AcceptsVoice { get { return voiceSupported; } }
        public bool SupportsRooms { get { return roomsSupported; } }

        /// <summary>음성 메시지를 보냅니다. 연결되지 않았거나 밀려 있으면 false.</summary>
        public bool SendVoice(string json)
        {
            ClientWebSocket socket = live;
            if (socket == null || !voiceSupported || stop.IsCancellationRequested) return false;
            if (Interlocked.Increment(ref queued) > MaxQueued)
            {
                Interlocked.Decrement(ref queued);
                return false;
            }
            Enqueue(socket, json, () => Interlocked.Decrement(ref queued));
            return true;
        }

        /// <summary>
        /// 내 닉네임, 방(해시, 빈 값은 방 없음), 항상 전달할 사람, 집중 모드를 알립니다.
        /// broadcastAll은 VRChat 방이 없어도(다른 게임 중이어도) 마이크 번역을 나만 보지 않고
        /// 서버에 접속한 모두에게 보내 달라는 뜻입니다 — 디스코드 소규모 전용 서버처럼, 비밀번호로
        /// 이미 걸러진 소수만 쓰는 걸 전제로 한 옵션이라 기본은 꺼져 있습니다.
        /// </summary>
        public bool SendPresence(string name, string room, string[] always, bool focus,
            FriendRoom mine, string[] allowed, string lang = "", bool broadcastAll = false)
        {
            ClientWebSocket socket = live;
            if (socket == null || !roomsSupported || stop.IsCancellationRequested) return false;
            var message = new Dictionary<string, object>
            {
                { "type", "presence" }, { "name", name }, { "room", room }, { "always", always }, { "focus", focus },
                // 같은 방에 있는 다른 사람들의 언어를 서버가 모아 보고, VRC 챗박스로 보낼 때 실제
                // 필요한 언어로만 번역하게 하는 데 씁니다(없어도 예전처럼 동작합니다).
                { "lang", lang ?? "" },
                { "broadcastAll", broadcastAll },
            };
            // 입장을 허용한 친구가 있을 때만 내 방 주소를 보냅니다.
            if (mine != null && allowed.Length > 0 && invitesSupported)
                message.Add("invite", new Dictionary<string, object>
                {
                    { "location", mine.Location }, { "world", mine.World ?? "" }, { "to", allowed }
                });
            Enqueue(socket, new JavaScriptSerializer().Serialize(message), null);
            return true;
        }

        /// <summary>서버에 점검(상태)을 요청합니다. 지원하지 않는 서버는 답하지 않습니다.</summary>
        /// <summary>내가 각 언어로 불리는 이름을 서버 용어집에 등록합니다. 비워 둔 칸은 ""로 보냅니다
        /// (그 언어는 그대로 둠을 뜻함 — caption-bridge.cjs의 toProfile 참고).</summary>
        public bool SendProfile(string name, string ko, string zh, string en)
        {
            ClientWebSocket socket = live;
            if (socket == null || stop.IsCancellationRequested) return false;
            var message = new Dictionary<string, object>
            {
                { "type", "profile" }, { "name", name }, { "ko", ko ?? "" }, { "zh", zh ?? "" }, { "en", en ?? "" },
            };
            Enqueue(socket, new JavaScriptSerializer().Serialize(message), null);
            return true;
        }

        public bool SendHealth()
        {
            ClientWebSocket socket = live;
            if (socket == null || stop.IsCancellationRequested) return false;
            Enqueue(socket, "{\"type\":\"health\"}", null);
            return true;
        }

        /// <summary>서버에 알려 준 새 버전의 앱 파일을 요청합니다.</summary>
        public bool SendGetUpdate()
        {
            ClientWebSocket socket = live;
            if (socket == null || stop.IsCancellationRequested) return false;
            Enqueue(socket, "{\"type\":\"getUpdate\"}", null);
            return true;
        }

        /// <summary>다시 연결하지 않고, 지금 서버에 더 새 버전이 있는지만 가볍게 물어봅니다(파일은 받지 않음).</summary>
        public bool SendCheckUpdate()
        {
            ClientWebSocket socket = live;
            if (socket == null || stop.IsCancellationRequested) return false;
            Enqueue(socket, "{\"type\":\"checkUpdate\"}", null);
            return true;
        }

        /// <summary>
        /// 화면 사용성 개선용으로 버튼 클릭 등 UI 사용 흔적만 아주 가볍게 보냅니다(무슨 말을 했는지, 음성
        /// 내용은 전혀 포함하지 않습니다). 실패해도 기능에 영향 없게 조용히 무시합니다.
        /// </summary>
        public void SendUiEvent(string name)
        {
            ClientWebSocket socket = live;
            if (socket == null || stop.IsCancellationRequested || string.IsNullOrEmpty(name)) return;
            string json = new JavaScriptSerializer().Serialize(
                new Dictionary<string, object> { { "type", "uiEvent" }, { "name", name } });
            Enqueue(socket, json, null);
        }

        /// <summary>나에게 입장을 허용한 친구들의 지금 방.</summary>
        public event Action<CaptionClient, List<FriendRoom>> FriendRooms;
        private volatile bool invitesSupported;
        public bool SupportsInvites { get { return invitesSupported; } }

        private static List<FriendRoom> ToRooms(object[] list)
        {
            return list.OfType<IDictionary<string, object>>()
                .Select(item => new FriendRoom
                {
                    Name = Text(item, "name"), World = Text(item, "world"), Location = Text(item, "location")
                })
                .Where(room => !string.IsNullOrEmpty(room.Name) && FriendRoom.IsLocation(room.Location))
                .ToList();
        }

        private void Enqueue(ClientWebSocket socket, string json, Action done)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            lock (order)
            {
                tail = tail.ContinueWith(previous => Transmit(socket, bytes, done), TaskScheduler.Default).Unwrap();
            }
        }

        private async Task Transmit(ClientWebSocket socket, byte[] bytes, Action done)
        {
            try
            {
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
                {
                    limit.CancelAfter(TimeSpan.FromSeconds(20));
                    await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, limit.Token);
                }
            }
            catch (Exception)
            {
                // 접속이 끊긴 경우는 받는 쪽에서 다시 연결합니다.
            }
            finally
            {
                if (done != null) done();
            }
        }

        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly Uri address;
        private readonly string password;

        public CaptionClient(Uri address, string password)
        {
            this.address = address;
            this.password = password;
        }

        /// <summary>"192.168.0.10" 또는 "192.168.0.10:8765" 형태의 주소를 읽습니다.</summary>
        public static Uri ParseAddress(string text)
        {
            string host = (text ?? "").Trim();
            if (host.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)) host = host.Substring(5);
            host = host.TrimEnd('/');
            if (host.Length == 0 || host.IndexOfAny(new[] { '/', ' ', '@', '?', '#' }) >= 0) return null;
            if (host.IndexOf(':') < 0) host += ":8765";
            Uri result;
            return Uri.TryCreate("ws://" + host, UriKind.Absolute, out result) ? result : null;
        }

        public void Start()
        {
            Task.Run(() => RunAsync(stop.Token));
        }

        public void Stop()
        {
            stop.Cancel();
        }

        private async Task RunAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                Report(ConnectionState.Connecting, Lang.T("연결 중", "正在连接", "Connecting"));
                string problem = Lang.T("연결이 끊겼습니다", "连接已断开", "Disconnected");
                try
                {
                    using (var socket = new ClientWebSocket())
                    {
                        socket.Options.SetRequestHeader("X-App-Password", password);
                        // 번역하지 않는 PC임을 알려, 서버가 번역 요청을 보내지 않게 합니다.
                        socket.Options.SetRequestHeader("X-App-Role", "receiver");
                        string name = (ProfileName ?? "").Trim();
                        // 접속 헤더에는 영문만 담을 수 있어 base64로 보냅니다.
                        if (name.Length > 0 && name.Length <= 32)
                            socket.Options.SetRequestHeader("X-App-Name",
                                Convert.ToBase64String(Encoding.UTF8.GetBytes(name)));
                        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(token))
                        {
                            limit.CancelAfter(TimeSpan.FromSeconds(10));
                            await socket.ConnectAsync(address, limit.Token);
                        }
                        if (!await ReceiveAsync(socket, token)) return; // 비밀번호 오류: 다시 시도하지 않음
                    }
                }
                catch (Exception error)
                {
                    if (token.IsCancellationRequested) return;
                    problem = error is OperationCanceledException
                        ? Lang.T("응답이 없습니다", "没有响应", "No response")
                        : Lang.T("연결할 수 없습니다", "无法连接", "Could not connect");
                }
                finally
                {
                    live = null;
                }

                if (token.IsCancellationRequested) return;
                Report(ConnectionState.Connecting, problem + Lang.T(". 3초 후 다시 연결합니다", "，3 秒后重新连接", ". Reconnecting in 3s"));
                try { await Task.Delay(RetryDelay, token); }
                catch (OperationCanceledException) { return; }
            }
        }

        /// <summary>연결이 끊기면 true, 서버가 거부하면 false.</summary>
        private async Task<bool> ReceiveAsync(ClientWebSocket socket, CancellationToken token)
        {
            var buffer = new byte[4096];
            bool pings = false;
            using (var message = new MemoryStream())
            {
                while (socket.State == WebSocketState.Open)
                {
                    WebSocketReceiveResult result;
                    using (var limit = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        if (pings) limit.CancelAfter(SilenceLimit);
                        result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), limit.Token);
                    }
                    if (result.MessageType == WebSocketMessageType.Close) return true;

                    message.Write(buffer, 0, result.Count);
                    if (message.Length > MaxMessageBytes) return true;
                    if (!result.EndOfMessage) continue;

                    string json = Encoding.UTF8.GetString(message.ToArray());
                    message.SetLength(0);

                    IDictionary<string, object> data = Parse(json);
                    if (data == null) continue;

                    switch (Text(data, "type"))
                    {
                        case "hello":
                            object voice;
                            voiceSupported = data.TryGetValue("voice", out voice) && voice is bool && (bool)voice;
                            object rooms;
                            roomsSupported = data.TryGetValue("rooms", out rooms) && rooms is bool && (bool)rooms;
                            object invites;
                            invitesSupported = data.TryGetValue("invites", out invites) && invites is bool && (bool)invites;
                            object health;
                            healthSupported = data.TryGetValue("health", out health) && health is bool && (bool)health;
                            object sourceTranslation;
                            sourceTranslationSupported = data.TryGetValue("sourceTranslation", out sourceTranslation)
                                && sourceTranslation is bool && (bool)sourceTranslation;
                            string latest = Text(data, "latestVersion");
                            LatestVersion = AppInfo.IsNewer(latest) ? latest : null;
                            session++;
                            live = socket;
                            Report(ConnectionState.Connected, Lang.T("연결됨. 번역을 기다리는 중", "已连接，正在等待翻译", "Connected. Waiting for translation"));
                            break;
                        case "members":
                            object list;
                            if (Members != null && !token.IsCancellationRequested &&
                                data.TryGetValue("users", out list) && list is object[])
                                Members(this, ((object[])list).OfType<string>().ToArray());
                            break;
                        case "friendRooms":
                            object friends;
                            if (FriendRooms != null && !token.IsCancellationRequested &&
                                data.TryGetValue("rooms", out friends) && friends is object[])
                                FriendRooms(this, ToRooms((object[])friends));
                            break;
                        case "heard":
                            if (Heard != null && !token.IsCancellationRequested)
                                Heard(this, Text(data, "text"), Text(data, "error"));
                            break;
                        case "health":
                            if (HealthReceived != null && !token.IsCancellationRequested)
                                HealthReceived(this, ToHealth(data));
                            break;
                        case "update":
                            if (UpdateReceived != null && !token.IsCancellationRequested)
                            {
                                string error = Text(data, "error");
                                string encoded = Text(data, "data");
                                byte[] bytes = error == null && encoded != null ? SafeBase64(encoded) : null;
                                UpdateReceived(this, Text(data, "version"), Text(data, "notes"),
                                    bytes, bytes == null && error == null
                                        ? Lang.T("받은 내용을 읽지 못했습니다", "无法读取收到的内容", "Could not read the received data") : error);
                            }
                            break;
                        case "ping":
                            pings = true;
                            break;
                        case "caption":
                            if (SourceSeen != null && !token.IsCancellationRequested) SourceSeen(this);
                            break;
                        case "translation":
                            Translation translation = ToTranslation(data);
                            if (translation != null && Translated != null && !token.IsCancellationRequested)
                                Translated(this, translation);
                            break;
                        case "sourceTranslation":
                            if (SourceTranslationReceived != null && !token.IsCancellationRequested)
                                SourceTranslationReceived(this, Text(data, "source"), Text(data, "original"),
                                    Text(data, "text"), Text(data, "engine"), Text(data, "error"));
                            break;
                        case "versionInfo":
                            string checkedVersion = Text(data, "version");
                            LatestVersion = AppInfo.IsNewer(checkedVersion) ? checkedVersion : null;
                            break;
                        case "error":
                            Report(ConnectionState.Disconnected, Refusal(Text(data, "message")));
                            return false;
                    }
                }
            }
            return true;
        }

        // 서버의 안내는 한국어이므로 중국어·영어 화면에서는 바꿔 보여줍니다.
        private static string Refusal(string message)
        {
            if (Lang.Chinese)
                return message == null ? "服务器拒绝连接"
                    : message.Contains("비밀번호") ? "密码错误"
                    : message.Contains("시도") ? "尝试次数过多，请 10 分钟后再试" : "服务器拒绝连接";
            if (Lang.Mode == UiLang.En)
                return message == null ? "Server refused the connection"
                    : message.Contains("비밀번호") ? "Wrong password"
                    : message.Contains("시도") ? "Too many attempts — try again in 10 minutes" : "Server refused the connection";
            // 시도 제한 안내에도 '비밀번호'가 없으므로 그대로 보여줍니다.
            return message ?? "서버가 연결을 거부했습니다";
        }

        private static IDictionary<string, object> Parse(string json)
        {
            try { return new JavaScriptSerializer().DeserializeObject(json) as IDictionary<string, object>; }
            catch (Exception) { return null; }
        }

        private static string Text(IDictionary<string, object> data, string key)
        {
            object value;
            return data.TryGetValue(key, out value) ? value as string : null;
        }

        private static byte[] SafeBase64(string value)
        {
            try { return Convert.FromBase64String(value); }
            catch (Exception) { return null; }
        }

        private static int Number(IDictionary<string, object> data, string key)
        {
            object value;
            if (!data.TryGetValue(key, out value) || value == null) return 0;
            try { return Convert.ToInt32(value); } catch (Exception) { return 0; }
        }

        private static bool Flag(IDictionary<string, object> data, string key)
        {
            object value;
            return data.TryGetValue(key, out value) && value is bool && (bool)value;
        }

        private static ServerHealth ToHealth(IDictionary<string, object> data)
        {
            return new ServerHealth
            {
                Version = Text(data, "version") ?? "",
                UptimeSeconds = Number(data, "uptimeSeconds"),
                Clients = Number(data, "clients"),
                Receivers = Number(data, "receivers"),
                Translators = Number(data, "translators"),
                BlockedAddresses = Number(data, "blockedAddresses"),
                VoiceSupported = Flag(data, "voiceSupported"),
                RoomsSupported = Flag(data, "roomsSupported"),
                InvitesSupported = Flag(data, "invitesSupported"),
            };
        }

        private static Translation ToTranslation(IDictionary<string, object> data)
        {
            object forward;
            if (data.TryGetValue("forward", out forward) && forward is bool && !(bool)forward) return null;

            string original = Text(data, "original");
            string text = Text(data, "text");
            if (string.IsNullOrWhiteSpace(original) || string.IsNullOrWhiteSpace(text)) return null;

            string speaker = Text(data, "speaker");
            string source, target;
            SplitDirection(Text(data, "direction"), out source, out target);
            return new Translation
            {
                Id = Text(data, "id") ?? "",
                Speaker = string.IsNullOrWhiteSpace(speaker) ? null : speaker,
                Original = original,
                Text = text,
                SourceLang = source,
                TargetLang = target,
                ReceivedAt = DateTime.Now
            };
        }

        /// <summary>"ko-zh" 같은 "소스-타깃" 형태의 direction 문자열을 나눕니다. 언어 코드 자체에
        /// '-'가 없으므로(ko/zh/en) 처음 나오는 것 하나로 자릅니다. 모르는 형태면 둘 다 null.</summary>
        private static void SplitDirection(string direction, out string source, out string target)
        {
            source = target = null;
            if (string.IsNullOrEmpty(direction)) return;
            int dash = direction.IndexOf('-');
            if (dash <= 0 || dash >= direction.Length - 1) return;
            source = direction.Substring(0, dash);
            target = direction.Substring(dash + 1);
        }

        private void Report(ConnectionState state, string text)
        {
            if (StateChanged != null && !stop.IsCancellationRequested) StateChanged(this, state, text);
        }
    }
}
