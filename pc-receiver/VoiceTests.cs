// 시험 전용. 가짜 마이크와 내 PC 안의 가짜 서버만 씁니다. 실제 마이크는 녹음하지 않습니다.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using CaptionReceiver;

internal static class VoiceTests
{
    private static int failures;
    private static string output;
    private static readonly Point Away = new Point(-6000, 0);

    private static void Check(bool ok, string name)
    {
        Console.WriteLine((ok ? "ok   " : "FAIL ") + name);
        if (!ok) failures++;
    }

    private static void Wait(int milliseconds)
    {
        var start = DateTime.Now;
        while ((DateTime.Now - start).TotalMilliseconds < milliseconds) { Application.DoEvents(); Thread.Sleep(15); }
    }

    private static bool Pump(Func<bool> done, int seconds = 6)
    {
        var start = DateTime.Now;
        while (!done() && (DateTime.Now - start).TotalSeconds < seconds) { Application.DoEvents(); Thread.Sleep(20); }
        Application.DoEvents();
        return done();
    }

    private static byte[] Tone(short amplitude)
    {
        var chunk = new byte[SpeechSegmenter.ChunkBytes];
        for (int i = 0; i + 1 < chunk.Length; i += 2)
        {
            short sample = (i / 2) % 20 < 10 ? amplitude : (short)-amplitude;
            chunk[i] = (byte)(sample & 0xFF);
            chunk[i + 1] = (byte)((sample >> 8) & 0xFF);
        }
        return chunk;
    }

    private static readonly byte[] Quiet = new byte[SpeechSegmenter.ChunkBytes];
    private static readonly byte[] Voice = Tone(6000);
    private static readonly byte[] Muted = Tone(12345); // 뮤트 중의 소리 표시

    private static bool Contains(byte[] sound, byte[] marker)
    {
        for (int at = 0; at + marker.Length <= sound.Length; at += SpeechSegmenter.ChunkBytes)
            if (sound.Skip(at).Take(marker.Length).SequenceEqual(marker)) return true;
        return false;
    }

    private sealed class FakeMic : IMicrophone
    {
        public static FakeMic Last;
        public bool Disposed;
        public event Action<byte[]> Chunk;
        public event Action<string> Failed;
        public string Start(string device) { Last = this; return null; }
        public void Say(byte[] sound, int times) { for (int i = 0; i < times; i++) if (Chunk != null) Chunk((byte[])sound.Clone()); }
        public void Break() { if (Failed != null) Failed("끊김"); }
        public void Dispose() { Disposed = true; }
    }

    private static byte[] Osc(string address, string types, params byte[] values)
    {
        Func<string, byte[]> text = s =>
        {
            var bytes = new byte[s.Length / 4 * 4 + 4];
            Encoding.ASCII.GetBytes(s, 0, s.Length, bytes, 0);
            return bytes;
        };
        return text(address).Concat(text(types)).Concat(values).ToArray();
    }

    private const string Mute = "/avatar/parameters/MuteSelf";

    private static void SegmenterTests()
    {
        var segmenter = new SpeechSegmenter();
        bool nothing = true;
        for (int i = 0; i < 60; i++) if (segmenter.Feed(Quiet) != null) nothing = false;
        Check(nothing && !segmenter.Speaking, "조용하면 아무것도 없음");
        segmenter.Feed(Voice);
        for (int i = 0; i < 40; i++) if (segmenter.Feed(Quiet) != null) nothing = false;
        Check(nothing, "딸깍 소리는 무시");
        byte[] sentence = null;
        for (int i = 0; i < 20; i++) segmenter.Feed(Voice);
        int quiet = 0;
        while (sentence == null && quiet < 30) { sentence = segmenter.Feed(Quiet); quiet++; }
        Check(sentence != null && quiet == 16, "0.8초 조용하면 끝 (" + quiet + ")");
        double seconds = sentence.Length / 32000.0;
        Check(seconds > 1.2 && seconds < 1.6, "앞뒤 여유를 포함한 길이 " + seconds);
        sentence = null;
        int count = 0;
        while (sentence == null && count < 400) { sentence = segmenter.Feed(Voice); count++; }
        Check(sentence != null && sentence.Length == SpeechSegmenter.MaxBytes, "12초에서 끊음");
        Check(SpeechSegmenter.Level(Quiet) == 0 && SpeechSegmenter.Level(Voice) > 60, "소리 크기");
    }

    private static void OscTests()
    {
        var osc = new VrcOsc();
        Check(osc.Muted == null, "처음에는 모름");
        osc.Handle(Osc(Mute, ",T"));
        Check(osc.Muted == true, "뮤트");
        osc.Handle(Osc(Mute, ",F"));
        Check(osc.Muted == false, "뮤트 해제");
        osc.Handle(Osc("/avatar/parameters/MuteSelfX", ",T"));
        osc.Handle(new byte[] { 1, 2, 3 });
        osc.Handle(Enumerable.Repeat((byte)65, 40).ToArray());
        Check(osc.Muted == false, "다른 주소와 깨진 자료는 무시");
        byte[] inner = Osc(Mute, ",T");
        byte[] bundle = Encoding.ASCII.GetBytes("#bundle\0").Concat(new byte[8])
            .Concat(new byte[] { 0, 0, 0, (byte)inner.Length }).Concat(inner).ToArray();
        osc.Handle(bundle);
        Check(osc.Muted == true, "묶음 메시지");
        bundle[19] = 200;
        osc.Handle(bundle);
        Check(true, "크기가 틀린 묶음에도 멈추지 않음");

        const int port = 39011;
        using (var listener = new VrcOsc())
        {
            Check(listener.Start(port) == null, "포트 열기");
            using (var second = new VrcOsc()) Check(second.Start(port) != null, "사용 중인 포트는 알림");
            using (var sender = new UdpClient())
            {
                byte[] packet = Osc(Mute, ",F");
                sender.Send(packet, packet.Length, "127.0.0.1", port);
                Check(Pump(() => listener.Muted == false, 3), "UDP로 받기");
            }
        }
    }

    private static void SenderTests()
    {
        const int port = 39012;
        var sent = new List<Dictionary<string, object>>();
        var link = VoiceLink.Ready;
        var sender = new VoiceSender
        {
            Microphone = () => new FakeMic(), OscPort = port, Nickname = " 지수 ", Language = "ko",
            Link = () => link,
            Send = json => { sent.Add(new JavaScriptSerializer { MaxJsonLength = 5000000 }.Deserialize<Dictionary<string, object>>(json)); return true; }
        };
        Check(sender.Start() == null && sender.Running, "시작");
        FakeMic mic = FakeMic.Last;
        mic.Say(Voice, 20); mic.Say(Quiet, 20);
        Check(sent.Count == 0 && sender.Status.Contains("뮤트 상태"), "뮤트 상태를 모르면 보내지 않음");
        var udp = new UdpClient();
        Action<string> mute = type =>
        {
            byte[] packet = Osc(Mute, type);
            udp.Send(packet, packet.Length, "127.0.0.1", port);
            Thread.Sleep(200);
        };
        mute(",F");
        mic.Say(Voice, 20); mic.Say(Quiet, 20);
        Check(sent.Count == 1 && (string)sent[0]["speaker"] == "지수" && (string)sent[0]["language"] == "ko"
              && (string)sent[0]["type"] == "voice", "뮤트를 풀면 보냄");
        mute(",T");
        mic.Say(Muted, 30); mic.Say(Quiet, 20);
        Check(sent.Count == 1 && sender.Status.Contains("뮤트 중"), "뮤트 중에는 보내지 않음");
        mute(",F");
        mic.Say(Voice, 10);
        mute(",T");
        mic.Say(Muted, 20);
        Check(sent.Count == 2, "뮤트 전까지의 말은 보냄");
        Check(!Contains(Convert.FromBase64String((string)sent[1]["audio"]), Muted), "뮤트 뒤의 소리는 없음");
        mute(",F");
        mic.Say(Voice, 20); mic.Say(Quiet, 20);
        Check(sent.Count == 3 && sent.All(m => !Contains(Convert.FromBase64String((string)m["audio"]), Muted)),
            "뮤트 해제 뒤에도 뮤트 중 소리는 섞이지 않음");
        sender.Heard("안녕", null);
        Check(sender.Status == "인식: 안녕", "인식 결과");
        link = VoiceLink.Offline;
        mic.Say(Voice, 20); mic.Say(Quiet, 20);
        Check(sent.Count == 3 && sender.Status.Contains("서버에 연결"), "연결이 없으면 보내지 않음");
        link = VoiceLink.Unsupported;
        mic.Say(Voice, 20); mic.Say(Quiet, 20);
        Check(sent.Count == 3 && sender.Status.Contains("봇 파일"), "이전 서버 안내");
        link = VoiceLink.Ready;
        sender.Stop();
        mic.Say(Voice, 20); mic.Say(Quiet, 20);
        Check(sent.Count == 3 && mic.Disposed && !sender.Running, "중지하면 보내지 않음");
        using (var again = new VrcOsc()) Check(again.Start(port) == null, "중지하면 포트를 닫음");

        using (var busy = new VrcOsc())
        {
            busy.Start(port);
            sender.Start();
            FakeMic.Last.Say(Voice, 20); FakeMic.Last.Say(Quiet, 20);
            Thread.Sleep(3200);
            Check(sent.Count == 3 && sender.Status.Contains("다른 프로그램"), "포트를 못 열면 보내지 않음: " + sender.Status);
            sender.MuteLink = false;
            sender.Apply();
            FakeMic.Last.Say(Voice, 20); FakeMic.Last.Say(Quiet, 20);
            Check(sent.Count == 4, "연동을 끄면 보냄");
        }
        FakeMic.Last.Break();
        Check(!sender.Running && sender.Status == "끊김", "마이크가 끊기면 멈춤");
        sender.Nickname = "  ";
        Check(sender.Start() != null && !sender.Running, "닉네임 없이는 시작하지 않음");
        sender.Dispose();
        udp.Close();
    }

    private sealed class FakeSource : ISourceCapture
    {
        public static FakeSource Last;
        public bool Disposed;
        public event Action<byte[]> Chunk;
        public event Action<string> Failed;
        public string Start() { Last = this; return null; }
        public void Say(byte[] sound, int times) { for (int i = 0; i < times; i++) if (Chunk != null) Chunk((byte[])sound.Clone()); }
        public void Break() { if (Failed != null) Failed("끊김"); }
        public void Dispose() { Disposed = true; }
    }

    private static void SourceSenderTests()
    {
        var sent = new List<string[]>();
        var link = VoiceLink.Ready;
        var sender = new SourceSender
        {
            Capture = () => new FakeSource(), Name = "게임", Language = "ko",
            Link = () => link, Target = () => null,
            Send = (id, name, language, audio, target) => { sent.Add(new[] { id, name, language, audio }); return true; }
        };
        Check(sender.Start() == null && sender.Running, "소스 시작");
        FakeSource source = FakeSource.Last;
        source.Say(Voice, 20); source.Say(Quiet, 20);
        Check(sent.Count == 1 && sent[0][1] == "게임" && sent[0][2] == "ko", "소리를 보냄");
        Check(sender.Status.Contains("인식 중"), "보낸 뒤 상태: " + sender.Status);
        sender.Heard("가자", "走吧", "PC 모델", null);
        Check(sender.Status == "가자 → 走吧", "인식 결과 표시");
        sender.Heard(null, null, null, "failed");
        Check(sender.Status == "인식하지 못했습니다", "인식 실패 표시");
        link = VoiceLink.Offline;
        source.Say(Voice, 20); source.Say(Quiet, 20);
        Check(sent.Count == 1 && sender.Status.Contains("연결"), "연결 없으면 보내지 않음");
        link = VoiceLink.Unsupported;
        Check(sender.Status.Contains("지원하지 않습니다"), "지원하지 않는 서버 안내");
        link = VoiceLink.Ready;
        source.Break();
        Check(!sender.Running && sender.Status == "끊김", "캡처가 끊기면 멈춤");
        Check(sender.Start() == null && sender.Running, "다시 시작");
        sender.Stop();
        FakeSource.Last.Say(Voice, 20); FakeSource.Last.Say(Quiet, 20);
        Check(sent.Count == 1 && FakeSource.Last.Disposed && !sender.Running, "중지하면 보내지 않음");
        sender.Dispose();
    }

    // VRChat의 조회 서비스를 흉내 냅니다.
    private sealed class FakeQuery : IDisposable
    {
        private readonly HttpListener listener = new HttpListener();
        public volatile bool Muted = true;
        public int Asked;
        public FakeQuery(int port)
        {
            listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
            listener.Start();
            new Thread(() =>
            {
                try
                {
                    while (true)
                    {
                        HttpListenerContext context = listener.GetContext();
                        Asked++;
                        byte[] body = Encoding.UTF8.GetBytes("{\"FULL_PATH\":\"" + context.Request.Url.AbsolutePath +
                            "\",\"ACCESS\":1,\"TYPE\":\"T\",\"VALUE\":[" + (Muted ? "true" : "false") + "]}");
                        context.Response.OutputStream.Write(body, 0, body.Length);
                        context.Response.Close();
                    }
                }
                catch (Exception) { }
            }) { IsBackground = true }.Start();
        }
        public void Dispose() { listener.Close(); }
    }

    private static void QueryTests()
    {
        Check(VrcQuery.Parse("{\"FULL_PATH\":\"/avatar/parameters/MuteSelf\",\"VALUE\":[false]}") == 0, "조회 값 해제");
        Check(VrcQuery.Parse("{\"FULL_PATH\":\"/avatar/parameters/MuteSelf\",\"VALUE\":[true]}") == 1, "조회 값 뮤트");
        Check(VrcQuery.Parse("{\"FULL_PATH\":\"/avatar/parameters/Other\",\"VALUE\":[false]}") == -1 &&
              VrcQuery.Parse("not json") == -1 && VrcQuery.Parse("{}") == -1, "다른 응답은 알 수 없음");

        const int oscPort = 39021, queryPort = 39022;
        int sent = 0;
        using (var game = new FakeQuery(queryPort))
        using (var sender = new VoiceSender
        {
            Microphone = () => new FakeMic(), OscPort = oscPort, Nickname = "지수",
            Link = () => VoiceLink.Ready, Send = json => { sent++; return true; }, QueryPort = queryPort
        })
        {
            Action say = () => { FakeMic.Last.Say(Voice, 20); FakeMic.Last.Say(Quiet, 20); };
            sender.Start();
            Check(Pump(() => sender.MutedNow == true, 3), "켜자마자 뮤트 상태를 앎");
            say();
            Check(sent == 0, "뮤트면 보내지 않음");
            game.Muted = false;
            Check(Pump(() => sender.MutedNow == false, 3), "뮤트를 누르지 않아도 현재 해제 상태를 앎");
            say();
            Check(sent == 1 && sender.Sendable, "해제 상태면 바로 보냄");
            using (var udp = new UdpClient())
            {
                byte[] packet = Osc(Mute, ",T");
                udp.Send(packet, packet.Length, "127.0.0.1", oscPort);
                Check(Pump(() => sender.MutedNow == true, 3), "둘 중 하나라도 뮤트면 뮤트");
                say();
                Check(sent == 1, "보내지 않음");
                packet = Osc(Mute, ",F");
                udp.Send(packet, packet.Length, "127.0.0.1", oscPort);
                Pump(() => sender.MutedNow == false, 3);
                game.Muted = true;
                Check(Pump(() => sender.MutedNow == true, 3), "조회가 뮤트면 알림이 해제여도 뮤트");
            }
            sender.GameRunning = false;
            say();
            Check(sent == 1 && sender.Status.Contains("VRChat이 꺼져"), "게임이 꺼지고 받을 사람이 없으면 보내지 않음");
            sender.Elsewhere = true;
            say();
            Check(sent == 2, "항상 전달할 사람이 있으면 게임이 꺼져 있어도 보냄");
            sender.GameRunning = true;
            say();
            Check(sent == 2, "게임이 켜져 있으면 뮤트 연동 적용");
            sender.Stop();
            int asked = game.Asked;
            Thread.Sleep(700);
            Check(game.Asked <= asked + 1, "중지하면 묻지 않음");
        }
    }

    // 내 PC 안의 가짜 자막 서버
    private sealed class FakeServer : IDisposable
    {
        private readonly HttpListener listener = new HttpListener();
        public string Role;
        public string Password;
        public string Name;
        public readonly List<Dictionary<string, object>> Presences = new List<Dictionary<string, object>>();
        public bool Voice = true;
        public string Rooms;
        public bool HealthSupported = true;
        /// <summary>null이면 기본 점검 답, 비우면(SilentHealth) 답하지 않습니다.</summary>
        public string Health;
        public bool SilentHealth;
        /// <summary>null이 아니면 hello에 이 번호를 새 버전으로 알립니다.</summary>
        public string LatestVersion;
        /// <summary>null이 아닌 글자를 담은 가짜 실행 파일 내용. getUpdate에 이 내용을 base64로 보냅니다.</summary>
        public string UpdateContent;
        public bool SilentUpdate;
        public readonly List<Dictionary<string, object>> Received = new List<Dictionary<string, object>>();
        public readonly List<string> UiEvents = new List<string>();
        public FakeServer(int port)
        {
            listener.Prefixes.Add("http://localhost:" + port + "/");
            listener.Start();
            new Thread(Run) { IsBackground = true }.Start();
        }
        private async void Serve(HttpListenerContext context)
        {
            try
            {
                Role = context.Request.Headers["X-App-Role"];
                Password = context.Request.Headers["X-App-Password"];
                string encoded = context.Request.Headers["X-App-Name"];
                Name = encoded == null ? null : Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
                var socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
                await Send(socket, Voice
                    ? "{\"type\":\"hello\",\"voice\":true,\"rooms\":true,\"invites\":true,\"health\":" +
                      (HealthSupported ? "true" : "false") +
                      (LatestVersion != null ? ",\"latestVersion\":\"" + LatestVersion + "\"" : "") + "}"
                    : "{\"type\":\"hello\"}");
                var buffer = new byte[8192];
                var message = new MemoryStream();
                while (socket.State == WebSocketState.Open)
                {
                    var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    message.Write(buffer, 0, result.Count);
                    if (!result.EndOfMessage) continue;
                    var data = new JavaScriptSerializer { MaxJsonLength = 5000000 }
                        .Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(message.ToArray()));
                    message.SetLength(0);
                    if ((string)data["type"] == "presence")
                    {
                        lock (Presences) Presences.Add(data);
                        if (Rooms != null) await Send(socket, "{\"type\":\"friendRooms\",\"rooms\":" + Rooms + "}");
                        await Send(socket, (string)data["room"] == ""
                            ? "{\"type\":\"members\",\"users\":[]}"
                            : "{\"type\":\"members\",\"users\":[\"小王\",\"" + data["name"] + "\"]}");
                        continue;
                    }
                    if ((string)data["type"] == "health")
                    {
                        if (!SilentHealth)
                            await Send(socket, Health ?? "{\"type\":\"health\",\"version\":\"5\",\"uptimeSeconds\":125," +
                                "\"clients\":2,\"receivers\":1,\"translators\":1,\"voiceSupported\":true," +
                                "\"roomsSupported\":true,\"invitesSupported\":true,\"blockedAddresses\":0}");
                        continue;
                    }
                    if ((string)data["type"] == "uiEvent")
                    {
                        lock (UiEvents) UiEvents.Add((string)data["name"]);
                        continue; // 실제 서버도 로그에만 남기고 응답은 안 보냅니다.
                    }
                    if ((string)data["type"] == "checkUpdate")
                    {
                        await Send(socket, "{\"type\":\"versionInfo\"" +
                            (LatestVersion != null ? ",\"version\":\"" + LatestVersion + "\"" : "") + "}");
                        continue;
                    }
                    if ((string)data["type"] == "getUpdate")
                    {
                        if (!SilentUpdate)
                        {
                            if (UpdateContent == null) await Send(socket, "{\"type\":\"update\",\"error\":\"not-found\"}");
                            else
                            {
                                string base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(UpdateContent));
                                await Send(socket, "{\"type\":\"update\",\"version\":\"" + (LatestVersion ?? "0") +
                                    "\",\"notes\":\"시험용 업데이트\",\"data\":\"" + base64 + "\"}");
                            }
                        }
                        continue;
                    }
                    lock (Received) Received.Add(data);
                    await Send(socket, "{\"type\":\"heard\",\"id\":\"" + data["id"] + "\",\"text\":\"가자\"}");
                    await Send(socket, "{\"type\":\"translation\",\"id\":\"a\",\"speaker\":\"" + data["speaker"] +
                        "\",\"original\":\"가자\",\"text\":\"走吧\",\"direction\":\"ko-zh\"}");
                    await Send(socket, "{\"type\":\"translation\",\"id\":\"b\",\"speaker\":\"小王\",\"original\":\"好\",\"text\":\"좋아\",\"direction\":\"zh-ko\"}");
                }
            }
            catch (Exception) { }
        }
        private static System.Threading.Tasks.Task Send(WebSocket socket, string text)
        {
            return socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(text)),
                WebSocketMessageType.Text, true, CancellationToken.None);
        }
        private void Run()
        {
            try { while (true) Serve(listener.GetContext()); }
            catch (Exception) { }
        }
        public void Dispose() { listener.Close(); }
    }

    private static IEnumerable<Control> All(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (Control inner in All(child)) yield return inner;
        }
    }

    private static RoundButton Button(Control root, string text)
    {
        return All(root).OfType<RoundButton>().First(b => b.Text == text);
    }

    private static void Draw(Form form, string name)
    {
        using (var drawn = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(drawn, new Rectangle(Point.Empty, form.Size));
            drawn.Save(Path.Combine(output, name), ImageFormat.Png);
        }
    }

    private static void AppTests()
    {
        const int port = 39013, serverPort = 39014;
        string folder = Path.Combine(output, "voice-vrclog");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "output_log_2026-11-05_10-00-00.txt"),
            "2026.11.27 06:00:00 Debug      -  [Behaviour] Initialized PlayerAPI \"지수\" is local\r\n" +
            "2026.11.27 06:00:00 Debug      -  [Behaviour] Joining wrld_test:1~region(jp)\r\n", new UTF8Encoding(false));
        string file = Path.Combine(output, "voice-settings.json");
        File.Delete(file);
        new Settings { RtssInstallDeclined = true, VrcMode = true, MicNoticeAccepted = true, Address = "localhost:" + serverPort }.Save(file);
        Lang.Use("ko");
        using (var server = new FakeServer(serverPort))
        {
            var form = new MainForm(file, new Handover { Store = new CaptionStore(), Location = Away });
            form.VrcRunning = () => true;
            form.RtssRunning = () => false;
            form.VrcLogFolder = folder;
            form.Voice.Microphone = () => new FakeMic();
            form.Voice.OscPort = port;
            form.Show();
            Wait(300);
            Check(!form.Voice.Running && form.Vrc.MicText.Contains("보내지 않습니다"), "처음에는 마이크 꺼짐");
            form.Connect("localhost:" + serverPort, "testpass123");
            Check(Pump(() => form.StatusText.StartsWith("연결됨")), "가짜 서버에 연결: " + form.StatusText);
            Check(server.Role == "receiver" && server.Password == "testpass123", "수신 PC라고 알림");

            // 서버 점검: 봇이 이상할 때 상태를 물어봅니다. '환경설정' 창 안의 버튼입니다.
            var generalTimer = new System.Windows.Forms.Timer { Interval = 100 };
            generalTimer.Tick += (s, e) =>
            {
                GeneralForm dialog = form.GeneralWindow;
                if (dialog == null) return;
                generalTimer.Stop();
                Button(dialog, "서버 점검").PerformClick();
                Check(Pump(() => form.HealthStatusText.Contains("가동")), "점검 결과 표시: " + form.HealthStatusText);
                Check(form.HealthStatusText == "버전 5 · 가동 2분\n접속 2명 (수신 1, 번역 기기 1)",
                    "점검 결과 글자: " + form.HealthStatusText);
                Check(Pump(() => dialog.HealthText == form.HealthStatusText), "환경설정 창에도 같은 결과 표시");
                Draw(form, "general-health.png");
                server.SilentHealth = true;
                Button(dialog, "서버 점검").PerformClick();
                Check(form.HealthStatusText.Contains("보냈습니다"), "응답 전 안내: " + form.HealthStatusText);
                Check(Pump(() => form.HealthStatusText.Contains("응답이 없습니다"), 8),
                    "응답이 없으면 안내로 바뀜: " + form.HealthStatusText);
                server.SilentHealth = false;
                Button(form, "×").PerformClick();
            };
            generalTimer.Start();
            Button(form, "환경설정").PerformClick();
            generalTimer.Stop();
            Func<string, string, bool> said = (who, where) => server.Presences.Count > 0 &&
                (string)server.Presences.Last()["name"] == who && (string)server.Presences.Last()["room"] == where;
            string key = VrcLog.RoomKey("wrld_test:1");
            Check(Pump(() => said("지수", key)), "닉네임과 방 해시를 알림");
            Check(Pump(() => form.Vrc.RoomText.Contains("2명")) && form.Vrc.RoomText.Contains("지수 (나), 小王"),
                "같은 방의 앱 사용자: " + form.Vrc.RoomText);
            Wait(1500);
            Check(server.Presences.Count == 1, "바뀌지 않으면 다시 보내지 않음");
            string logFile = Directory.GetFiles(folder, "output_log_*.txt")[0];
            File.AppendAllText(logFile, "2026.11.27 06:01:00 Debug      -  [Behaviour] OnLeftRoom\r\n", new UTF8Encoding(false));
            Check(Pump(() => said("지수", "") && form.Vrc.RoomText.Contains("월드에 들어가면")), "방을 나가면 알림");
            File.AppendAllText(logFile, "2026.11.27 06:02:00 Debug      -  [Behaviour] Joining wrld_test:1~region(jp)\r\n", new UTF8Encoding(false));
            Check(Pump(() => said("지수", key)), "다시 들어가면 알림");
            Button(form.Vrc, "내 마이크 보내기").PerformClick();
            Wait(300);
            Check(form.Voice.Running && form.Voice.Nickname == "지수", "VRC 이름으로 시작");
            using (var udp = new UdpClient())
            {
                byte[] packet = Osc(Mute, ",F");
                udp.Send(packet, packet.Length, "127.0.0.1", port);
            }
            Wait(300);
            FakeMic.Last.Say(Voice, 20); FakeMic.Last.Say(Quiet, 20);
            Check(Pump(() => server.Received.Count == 1 && form.Store.Items.Count == 2), "서버가 받고 번역이 돌아옴");
            Wait(600);
            Check(form.Vrc.MicText == "인식: 가자", "카드에 인식 결과: " + form.Vrc.MicText);
            Check(Button(form.Vrc, "마이크 보내는 중 · 중지").Primary, "보내는 중 표시");
            LogView view = All(form).OfType<LogView>().First();
            FlowLayoutPanel side = All(form).OfType<FlowLayoutPanel>().First();
            Check(!side.VerticalScroll.Visible, "마이크 줄을 넣어도 스크롤 없음");
            All(form).OfType<ToggleSwitch>().First(t => t.Text == "다른 서버 주소 사용").Checked = true;
            Wait(150);
            Check(!side.VerticalScroll.Visible, "주소 칸을 열어도 스크롤 없음");
            Draw(form, "voice-main.png");

            Button(form.Vrc, "설정").PerformClick();
            Wait(300);
            MicForm window = form.MicWindow;
            Check(window != null, "설정 창");
            ToggleSwitch hide = All(window).OfType<ToggleSwitch>().First(t => t.Text.Contains("숨기기"));
            hide.Checked = true;
            Wait(150);
            form.OpenLogView();
            form.Log.Location = Away;
            Wait(200);
            Check(Settings.Load(file).HideOwn, "내 말 숨기기 저장");
            form.Log.Close();
            InputBox name = All(window).OfType<InputBox>().First();
            name.Box.Text = "새이름";
            Button(window, "中文").PerformClick();
            Wait(150);
            Check(form.Voice.Nickname == "새이름" && form.Voice.Language == "zh" && form.Voice.Running, "닉네임과 언어 반영");
            Check(Pump(() => said("새이름", key)), "바꾼 닉네임을 방에 알림");
            FakeMic.Last.Say(Voice, 20); FakeMic.Last.Say(Quiet, 20);
            // 장치를 바꾸지 않았으므로 OSC 상태가 이어집니다.
            Check(Pump(() => server.Received.Count == 2) && (string)server.Received[1]["speaker"] == "새이름"
                  && (string)server.Received[1]["language"] == "zh", "바꾼 이름과 언어로 보냄");
            Wait(200);
            Draw(form, "mic-ko.png");
            Button(window, "보내기 중지").PerformClick();
            Wait(200);
            Check(!form.Voice.Running && Button(window, "보내기 시작") != null, "설정 창에서 중지");
            Button(window, "보내기 시작").PerformClick();
            Wait(200);
            Check(form.Voice.Running, "설정 창에서 시작");
            Check(Settings.Load(file).MicOn, "켠 상태 저장");
            Button(form, "VRC 모드").PerformClick();
            Wait(300);
            Check(!form.Voice.Running && FakeMic.Last.Disposed, "VRC 모드를 끄면 마이크도 꺼짐 (항상 전달할 사람이 없을 때)");
            Check(Pump(() => said("새이름", "")), "VRC 모드를 끄면 방에서 빠짐");
            Check(Settings.Load(file).MicOn, "모드를 꺼도 켠 상태는 기억");
            Button(form, "VRC 모드").PerformClick();
            Wait(200);
            Check(form.Voice.Running, "VRC 모드를 켜면 이어서 켜짐");
            form.Close();
            Check(FakeMic.Last.Disposed && Settings.Load(file).MicOn, "앱을 닫아도 기억");

            // 앱을 새로 연 경우
            FakeMic.Last = null;
            var reopened = new MainForm(file, new Handover { Store = new CaptionStore(), Location = Away, Connect = true });
            reopened.VrcRunning = () => true;
            reopened.RtssRunning = () => false;
            reopened.VrcLogFolder = folder;
            reopened.Voice.Microphone = () => new FakeMic();
            reopened.Voice.OscPort = port;
            reopened.Show();
            Check(Pump(() => reopened.StatusText.StartsWith("연결됨")), "다시 열고 연결");
            Check(reopened.ConnectionPanel.Collapsed && reopened.ConnectionPanel.Height < 60, "비밀번호가 있으면 접힌 채 시작");
            Button(reopened.ConnectionPanel, "▾").PerformClick();
            Wait(150);
            Check(!reopened.ConnectionPanel.Collapsed && reopened.ConnectionPanel.Height > 150 &&
                  !All(reopened).OfType<FlowLayoutPanel>().First().VerticalScroll.Visible, "펼치기");
            Draw(reopened, "card-open.png");
            Button(reopened.ConnectionPanel, "▴").PerformClick();
            Wait(150);
            Draw(reopened, "card-closed.png");
            Check(reopened.ConnectionPanel.Collapsed, "다시 접기");
            Check(Pump(() => server.Name == "새이름"), "접속할 때 프로필 이름: " + server.Name);
            Wait(600);
            Check(reopened.Voice.Running && reopened.Voice.Nickname == "새이름" && reopened.Voice.Language == "zh"
                  && Button(reopened.Vrc, "마이크 보내는 중 · 중지").Primary, "다시 열면 마이크와 설정 유지");
            Check(reopened.Vrc.MicText.Contains("뮤트 상태"), "뮤트를 확인하기 전에는 보내지 않음: " + reopened.Vrc.MicText);
            int already = server.Received.Count;
            FakeMic.Last.Say(Voice, 20); FakeMic.Last.Say(Quiet, 20);
            Wait(500);
            Check(server.Received.Count == already, "확인 전 소리는 전송 없음");
            Button(reopened.Vrc, "마이크 보내는 중 · 중지").PerformClick();
            Wait(200);
            Check(!reopened.Voice.Running && !Settings.Load(file).MicOn, "직접 끄면 저장");
            StyleTests(reopened, file);
            AlwaysTests(reopened, file, server);
            InviteTests(reopened, file, server, folder);
            reopened.Close();
            var off = new MainForm(file, new Handover { Store = new CaptionStore(), Location = Away, Connect = true });
            off.VrcRunning = () => true;
            off.RtssRunning = () => false;
            off.VrcLogFolder = folder;
            off.Voice.Microphone = () => new FakeMic();
            off.Voice.OscPort = port;
            off.Show();
            Wait(400);
            Check(!off.Voice.Running, "끈 채로 다시 열면 꺼짐");
            Check(Pump(() => off.StatusText.StartsWith("연결됨")), "연결 후 언어 바꾸기 준비");
            Button(off.Vrc, "내 마이크 보내기").PerformClick();
            Button(off, "中").PerformClick();
            Application.DoEvents();
            Check(off.Restart != null, "언어 바꾸기");

            Handover next = off.Restart;
            next.Location = Away;
            var chinese = new MainForm(file, next);
            chinese.VrcRunning = () => true;
            chinese.RtssRunning = () => false;
            chinese.VrcLogFolder = folder;
            chinese.Voice.Microphone = () => new FakeMic();
            chinese.Voice.OscPort = port;
            server.Voice = false;
            chinese.Show();
            Check(Pump(() => chinese.StatusText.StartsWith("已连接")), "중국어 화면에서 다시 연결");
            Wait(600);
            Check(chinese.Voice.Running && chinese.Vrc.MicText.Contains("不支持"), "이전 서버 안내(중국어): " + chinese.Vrc.MicText);
            Check(chinese.Vrc.RoomText.Contains("不支持"), "이전 서버의 방 안내: " + chinese.Vrc.RoomText);
            var zhGeneralTimer = new System.Windows.Forms.Timer { Interval = 100 };
            zhGeneralTimer.Tick += (s, e) =>
            {
                GeneralForm dialog = chinese.GeneralWindow;
                if (dialog == null) return;
                zhGeneralTimer.Stop();
                Button(dialog, "检查服务器").PerformClick();
                Check(chinese.HealthStatusText.Contains("不支持"), "이전 서버의 점검 안내(중국어): " + chinese.HealthStatusText);
                Button(chinese, "×").PerformClick();
            };
            zhGeneralTimer.Start();
            Button(chinese, "常规").PerformClick();
            zhGeneralTimer.Stop();
            side = All(chinese).OfType<FlowLayoutPanel>().First();
            Check(!side.VerticalScroll.Visible, "중국어 스크롤 없음");
            Draw(chinese, "voice-main-zh.png");
            Button(chinese.Vrc, "设置").PerformClick();
            Wait(300);
            Func<string, bool> hangul = t => t != null && t.Any(c => c >= 0xAC00 && c <= 0xD7A3);
            var left = All(chinese.MicWindow).Where(c => hangul(c.Text) && c.Text != "한국어" && !(c is TextBox))
                .Select(c => c.Text).ToList();
            Check(left.Count == 0, "마이크 창 중국어 " + string.Join(" | ", left));
            Draw(chinese, "mic-zh.png");
            chinese.Close();
        }
    }

    // 항상 전달할 사용자, 집중 모드, VRC 모드와 상관없는 마이크
    private static void AlwaysTests(MainForm form, string file, FakeServer server)
    {
        Func<Dictionary<string, object>> last = () => server.Presences.Count == 0 ? null : server.Presences.Last();
        Func<string> list = () => last() == null ? "" : string.Join(",", ((System.Collections.IEnumerable)last()["always"]).Cast<object>());
        Check(Pump(() => last() != null && list() == "" && (bool)last()["focus"] == false), "처음에는 지정 없음");
        All(form.Vrc).OfType<ToggleSwitch>().First().Checked = true;
        Check(Pump(() => (bool)last()["focus"]) && Settings.Load(file).VrcFocus, "집중 모드를 알림");

        var timer = new System.Windows.Forms.Timer { Interval = 150 };
        timer.Tick += (s, e) =>
        {
            SpeakerForm dialog = Application.OpenForms.OfType<SpeakerForm>().FirstOrDefault();
            if (dialog == null) return;
            timer.Stop();
            dialog.Location = Away;
            All(dialog).OfType<InputBox>().First(b => b.Box.AccessibleName == "추가할 사용자의 닉네임").Box.Text = "멀리있는친구";
            Button(dialog, "닉네임 추가").PerformClick();
            Application.DoEvents();
            Panel row = All(dialog).OfType<Panel>().First(p => p.Name == "멀리있는친구");
            All(row).OfType<ToggleSwitch>().First().Checked = true;
            Wait(300);
            Draw(dialog, "always.png");
            dialog.Close();
        };
        timer.Start();
        Button(form, "사용자").PerformClick();
        timer.Stop();
        Check(Pump(() => list() == "멀리있는친구") && Settings.Load(file).AlwaysSend.Count == 1, "항상 전달할 사람을 알림: " + list());
        Check(Settings.Load(file).VrcUsers.Contains("멀리있는친구"), "직접 추가한 이름도 목록에 남음");
        Button(form.Vrc, "내 마이크 보내기").PerformClick();
        Wait(200);
        Check(form.Voice.Running && Button(form, "마이크").Primary, "위쪽 마이크 버튼에도 표시");
        Button(form, "VRC 모드").PerformClick();
        Wait(1500);
        Check(!form.VrcMode && form.Voice.Running, "항상 전달할 사람이 있으면 VRC 모드를 꺼도 계속");
        Check((string)last()["room"] == "" && !(bool)last()["focus"] && list() == "멀리있는친구" &&
              (string)last()["name"] == "새이름", "VRC 모드 밖에서도 지정한 사람에게");
        Draw(form, "normal-mic.png");
        Button(form, "VRC 모드").PerformClick();
        Wait(300);
        Button(form.Vrc, "마이크 보내는 중 · 중지").PerformClick();
        Wait(200);
        Check(!form.Voice.Running && !Settings.Load(file).MicOn, "중지");
    }

    // Windows 시작 시 자동 실행(트레이), RTSS/설정 정리. 레지스트리나 실제 RTSS는 건드리지 않습니다.
    // 서버가 알려 준 새 앱 버전을 받아 적용하는 흐름. 실제 파일은 바꾸지 않습니다(ApplyUpdate를 바꿔치기).
    private static void UpdateTests()
    {
        string file = Path.Combine(output, "update-settings.json");
        File.Delete(file);
        new Settings { RtssInstallDeclined = true }.Save(file);
        Lang.Use("ko");

        // 환경설정 창은 모달이 아니라서(메인 창을 같이 쓸 수 있게) 버튼을 누르면 바로
        // 돌아옵니다. 뜨는 것만 Pump()로 기다립니다.
        Action<MainForm, Action<GeneralForm>> openGeneralAsync = (form, run) =>
        {
            Button(form, "환경설정").PerformClick();
            Check(Pump(() => form.GeneralWindow != null), "환경설정 창 열림");
            run(form.GeneralWindow);
        };

        // 비동기로(네트워크 응답 뒤에) 뜨는 확인 창을 타이머로 찾아 onFound를 부릅니다.
        Action<Action<ThemedDialog>> waitForConfirm = onFound =>
        {
            int ticks = 0;
            var confirmTimer = new System.Windows.Forms.Timer { Interval = 50 };
            confirmTimer.Tick += (s, e) =>
            {
                ticks++;
                ThemedDialog confirm = Application.OpenForms.OfType<ThemedDialog>().FirstOrDefault();
                if (confirm != null)
                {
                    confirmTimer.Stop();
                    confirm.Location = Away;
                    onFound(confirm);
                }
                else if (ticks > 100) confirmTimer.Stop(); // 5초: 안전장치일 뿐, 보통은 여기 오지 않음
            };
            confirmTimer.Start();
        };

        using (var server = new FakeServer(39031))
        {
            server.LatestVersion = "99";
            server.UpdateContent = "가짜 실행 파일 내용";
            var applied = new List<byte[]>();
            bool exited = false;
            var form = new MainForm(file, new Handover { Store = new CaptionStore(), Location = Away });
            form.RtssRunning = () => false;
            form.ApplyUpdate = data => { applied.Add(data); return null; };
            form.ExitForUpdate = () => { exited = true; };
            form.Show();
            form.Connect("localhost:39031", "testpass123");
            Check(Pump(() => form.StatusText.StartsWith("연결됨")), "가짜 서버에 연결: " + form.StatusText);
            Check(Pump(() => form.LatestVersion == "99"), "새 버전 번호 확인");

            openGeneralAsync(form, dialog =>
            {
                Check(dialog.UpdateButtonEnabled && dialog.UpdateText.Contains("99"), "새 버전 표시: " + dialog.UpdateText);
                Draw(form, "update-available.png");
                waitForConfirm(confirm =>
                {
                    Check(confirm.Text.Contains("업데이트"), "업데이트 확인 창: " + confirm.Text);
                    Button(confirm, "적용").PerformClick();
                    // 다이얼로그가 닫히는 효과(= DisplayUpdate의 나머지)는 이 틱이 끝난 뒤,
                    // ShowDialog 펌프가 다시 돌 때 적용되므로 BeginInvoke로 한 틀 미뤄 확인합니다.
                    dialog.BeginInvoke(new Action(() =>
                    {
                        Check(form.UpdateStatusText.Contains("적용했습니다"), "적용 결과 표시: " + form.UpdateStatusText);
                        Check(exited, "적용하면 바로 종료를 요청함(다시 시작은 실제 실행에서)");
                        Button(form, "×").PerformClick();
                    }));
                });
                Button(dialog, "새 버전 받기").PerformClick();
            });
            Check(Pump(() => applied.Count > 0), "적용까지 끝남");
            Check(applied.Count == 1 && Encoding.UTF8.GetString(applied[0]) == "가짜 실행 파일 내용",
                "받은 내용을 그대로 적용에 전달");
            form.Close();
        }

        // 최신 버전이면 버튼이 비활성이고, 취소하면 적용하지 않습니다.
        using (var server2 = new FakeServer(39032))
        {
            server2.LatestVersion = "99";
            server2.UpdateContent = "다른 내용";
            var form2 = new MainForm(file, new Handover { Store = new CaptionStore(), Location = Away });
            form2.RtssRunning = () => false;
            bool appliedCalled = false;
            form2.ApplyUpdate = data => { appliedCalled = true; return null; };
            form2.Show();
            form2.Connect("localhost:39032", "testpass123");
            Check(Pump(() => form2.StatusText.StartsWith("연결됨")), "가짜 서버에 연결2");

            openGeneralAsync(form2, dialog =>
            {
                waitForConfirm(confirm =>
                {
                    Button(confirm, "취소").PerformClick();
                    dialog.BeginInvoke(new Action(() =>
                    {
                        Check(form2.UpdateStatusText.Contains("적용하지 않았습니다"),
                            "취소하면 적용하지 않음: " + form2.UpdateStatusText);
                        Check(!appliedCalled, "취소하면 적용 함수를 부르지 않음");
                        Button(form2, "×").PerformClick();
                    }));
                });
                Button(dialog, "새 버전 받기").PerformClick();
            });
            Check(Pump(() => form2.UpdateStatusText.Contains("적용하지 않았습니다")), "취소 처리까지 끝남");
            form2.Close();
        }

        // 서버가 새 버전이 없다고 하면(또는 옛 서버) 버튼이 비활성입니다.
        using (var server3 = new FakeServer(39033))
        {
            var form3 = new MainForm(file, new Handover { Store = new CaptionStore(), Location = Away });
            form3.RtssRunning = () => false;
            form3.Show();
            form3.Connect("localhost:39033", "testpass123");
            Check(Pump(() => form3.StatusText.StartsWith("연결됨")), "가짜 서버에 연결3");

            openGeneralAsync(form3, dialog =>
            {
                Check(!dialog.UpdateButtonEnabled && dialog.UpdateText.Contains("최신"),
                    "새 버전이 없으면 비활성: " + dialog.UpdateText);
                Button(form3, "×").PerformClick();
            });
            form3.Close();
        }
    }

    private static void UpdateToastTests()
    {
        string file = Path.Combine(output, "update-toast-settings.json");
        File.Delete(file);
        new Settings { RtssInstallDeclined = true }.Save(file);
        Lang.Use("ko");

        // 비동기로(네트워크 응답 뒤에) 뜨는 확인 창을 타이머로 찾아 onFound를 부릅니다.
        Action<Action<ThemedDialog>> waitForConfirm = onFound =>
        {
            int ticks = 0;
            var confirmTimer = new System.Windows.Forms.Timer { Interval = 50 };
            confirmTimer.Tick += (s, e) =>
            {
                ticks++;
                ThemedDialog confirm = Application.OpenForms.OfType<ThemedDialog>().FirstOrDefault();
                if (confirm != null)
                {
                    confirmTimer.Stop();
                    confirm.Location = Away;
                    onFound(confirm);
                }
                else if (ticks > 100) confirmTimer.Stop();
            };
            confirmTimer.Start();
        };

        // 환경설정을 열지 않아도 알림이 뜨고, 거기서 바로 업데이트까지 끝남.
        using (var server = new FakeServer(39034))
        {
            server.LatestVersion = "99";
            server.UpdateContent = "토스트로 받은 실행 파일";
            var applied = new List<byte[]>();
            bool exited = false;
            var form = new MainForm(file, new Handover { Store = new CaptionStore(), Location = Away });
            form.RtssRunning = () => false;
            form.ApplyUpdate = data => { applied.Add(data); return null; };
            form.ExitForUpdate = () => { exited = true; };
            form.Show();
            form.Connect("localhost:39034", "testpass123");
            Check(Pump(() => form.StatusText.StartsWith("연결됨")), "토스트 시험: 가짜 서버에 연결");
            Check(Pump(() => form.UpdateToastWindow != null), "환경설정을 열지 않아도 새 버전 알림이 뜸");
            Form toast = form.UpdateToastWindow;
            toast.Location = Away;
            Draw(form, "update-toast.png");

            waitForConfirm(confirm =>
            {
                Check(confirm.Text.Contains("업데이트"), "토스트에서 바로 업데이트 확인 창 뜸: " + confirm.Text);
                Button(confirm, "적용").PerformClick();
                // confirm 자신은 이 클릭으로 곧 닫혀 사라지므로(= BeginInvoke를 걸어도 전달되지 않을 수
                // 있음), 끝까지 살아있는 form을 기준으로 다음 펌프 턴에 확인합니다.
                form.BeginInvoke(new Action(() =>
                {
                    Check(form.UpdateStatusText.Contains("적용했습니다"), "토스트로 시작한 업데이트도 적용됨: " + form.UpdateStatusText);
                    Check(exited, "적용 후 바로 종료 요청");
                }));
            });
            Button(toast, "지금 업데이트").PerformClick();
            Check(Pump(() => applied.Count > 0), "토스트 업데이트까지 끝남");
            form.Close();
        }

        // "나중에"를 누르면 닫히고, 같은 버전에는 다시 뜨지 않음.
        using (var server2 = new FakeServer(39035))
        {
            server2.LatestVersion = "99";
            server2.UpdateContent = "안 받을 내용";
            var form2 = new MainForm(file, new Handover { Store = new CaptionStore(), Location = Away });
            form2.RtssRunning = () => false;
            form2.Show();
            form2.Connect("localhost:39035", "testpass123");
            Check(Pump(() => form2.UpdateToastWindow != null), "두 번째 알림도 뜸");
            Form toast2 = form2.UpdateToastWindow;
            toast2.Location = Away;
            Button(toast2, "나중에").PerformClick();
            Check(Pump(() => form2.UpdateToastWindow == null), "나중에를 누르면 닫힘");
            Wait(1300); // secondTimer가 다시 돌 시간을 줌
            Check(form2.UpdateToastWindow == null, "같은 버전에는 다시 뜨지 않음");
            form2.Close();
        }

        // 환경설정이 열려 있으면 알림을 띄우지 않고, 닫으면 그제서야 뜸.
        using (var server3 = new FakeServer(39036))
        {
            server3.LatestVersion = "99";
            server3.UpdateContent = "내용3";
            var form3 = new MainForm(file, new Handover { Store = new CaptionStore(), Location = Away });
            form3.RtssRunning = () => false;
            form3.Show();
            Button(form3, "환경설정").PerformClick();
            Check(Pump(() => form3.GeneralWindow != null), "환경설정 먼저 열어 둠");
            form3.Connect("localhost:39036", "testpass123");
            Check(Pump(() => form3.LatestVersion == "99"), "연결 후 새 버전 번호 확인");
            Wait(1300);
            Check(form3.UpdateToastWindow == null, "환경설정이 열려 있으면 알림을 띄우지 않음");
            Button(form3, "×").PerformClick();
            Check(Pump(() => form3.UpdateToastWindow != null), "환경설정을 닫으면 그제서야 알림이 뜸");
            form3.Close();
        }
    }

    private static void SingleInstanceTests()
    {
        string name = "CaptionReceiverTest-" + Guid.NewGuid().ToString("N");

        using (var first = new SingleInstance(name))
        {
            Check(first.IsFirstInstance, "처음 켜면 자기가 주인");

            int calls = 0;
            first.WatchForOthers(() => Interlocked.Increment(ref calls));

            using (var second = new SingleInstance(name))
            {
                Check(!second.IsFirstInstance, "같은 이름으로 또 켜면 주인이 아님");
                second.NotifyExisting();
                var start = DateTime.Now;
                while (calls == 0 && (DateTime.Now - start).TotalSeconds < 3) Thread.Sleep(20);
                Check(calls == 1, "이미 떠 있는 쪽에 알림이 감: " + calls);

                // 알림은 여러 번 보내도 매번 전달됩니다.
                second.NotifyExisting();
                start = DateTime.Now;
                while (calls < 2 && (DateTime.Now - start).TotalSeconds < 3) Thread.Sleep(20);
                Check(calls == 2, "여러 번 켜도 그때마다 알림: " + calls);
            }
        }

        // 먼저 켠 쪽이 완전히 끝나면, 같은 이름으로 다시 처음 켤 수 있음.
        using (var again = new SingleInstance(name))
            Check(again.IsFirstInstance, "먼저 켠 쪽이 끝나면 다시 주인이 될 수 있음");
    }

    private static void TrayTests()
    {
        string file = Path.Combine(output, "tray-settings.json");
        File.Delete(file);
        new Settings { RtssInstallDeclined = true }.Save(file);
        Lang.Use("ko");
        var registry = new List<bool>();
        bool rtssInstalled = false;
        string rtssUninstallResult = null;
        var form = new MainForm(file, new Handover { Store = new CaptionStore(), Location = Away });
        form.RtssRunning = () => false;
        form.SetAutoStart = on => registry.Add(on);
        form.RtssInstalled = () => rtssInstalled;
        form.RtssUninstaller = () => rtssUninstallResult;
        form.Show();
        Wait(200);
        Check(form.TrayIcon == null, "처음에는 트레이 아이콘 없음");
        Check(!All(form).OfType<FlowLayoutPanel>().First().VerticalScroll.Visible, "설정 버튼을 넣어도 스크롤 없음");

        // 환경설정 창은 더 이상 모달이 아니라서(메인 창을 같이 쓸 수 있게), 버튼을 누르면
        // 바로 돌아옵니다. 뜨는 것만 기다리면 됩니다.
        Action<Action<GeneralForm>> openGeneral = run =>
        {
            Button(form, "환경설정").PerformClick();
            Check(Pump(() => form.GeneralWindow != null), "환경설정 창 열림");
            run(form.GeneralWindow);
            Button(form, "×").PerformClick();
        };

        openGeneral(dialog =>
        {
            Check(!dialog.AutoStartChecked, "처음에는 자동 실행 꺼짐");
            All(dialog).OfType<ToggleSwitch>().First().Checked = true;
            Wait(150);
            Draw(form, "general-on.png");
        });
        Check(registry.Count == 1 && registry[0] && form.TrayIcon != null && Settings.Load(file).AutoStartWindows,
            "자동 실행을 켜면 레지스트리 등록과 트레이 아이콘");

        // 창이 보이는 동안 다시 끕니다. 숨긴 뒤에는 그 창의 버튼을 더 누를 수 없기 때문입니다
        // (트레이 아이콘으로 복귀하는 것은 실제 사용자의 동작이라 이 시험에서는 다루지 않습니다).
        openGeneral(dialog =>
        {
            Check(dialog.AutoStartChecked, "다시 열면 켜진 상태가 보임");
            All(dialog).OfType<ToggleSwitch>().First().Checked = false;
        });
        Check(registry.Count == 2 && !registry[1] && form.TrayIcon == null, "자동 실행을 끄면 트레이 아이콘도 사라짐");

        // 다시 켜서 트레이 아이콘이 있는 채로 닫았을 때의 동작을 확인합니다.
        openGeneral(dialog => All(dialog).OfType<ToggleSwitch>().First().Checked = true);
        Check(form.TrayIcon != null, "다시 켜면 트레이 아이콘도 다시 생김");
        form.Close();
        Wait(200);
        Check(!form.IsDisposed && !form.Visible && !form.ShowInTaskbar && form.TrayIcon != null,
            "트레이 아이콘이 있으면 닫아도 숨고 백그라운드는 계속");
        form.Dispose();

        // 자동 실행이 꺼져 있는 새 창은 평소처럼 닫으면 실제로 종료됩니다.
        Settings offSettings = Settings.Load(file);
        offSettings.AutoStartWindows = false;
        offSettings.Save(file);
        var reopened = new MainForm(file, new Handover { Store = new CaptionStore(), Location = Away });
        reopened.SetAutoStart = on => { };
        reopened.Show();
        Wait(200);
        Check(reopened.TrayIcon == null, "자동 실행이 꺼진 설정으로 열면 트레이 아이콘 없음");
        reopened.Close();
        Check(Pump(() => reopened.IsDisposed), "트레이 아이콘이 없으면 닫을 때 실제로 종료");

        // 정리: RTSS 제거(가짜)와 설정 파일 삭제
        var cleanup = new MainForm(file, new Handover { Store = new CaptionStore(), Location = Away });
        cleanup.RtssRunning = () => false;
        cleanup.RtssInstalled = () => rtssInstalled;
        cleanup.RtssUninstaller = () => rtssUninstallResult;
        cleanup.Show();
        Wait(200);

        Action<Action<GeneralForm>> openCleanup = run =>
        {
            Button(cleanup, "환경설정").PerformClick();
            Check(Pump(() => cleanup.GeneralWindow != null), "환경설정 창 열림(정리)");
            run(cleanup.GeneralWindow);
        };

        openCleanup(dialog =>
        {
            Check(dialog.RtssStatusText.Contains("있지 않습니다"), "설치 안 됨 표시: " + dialog.RtssStatusText);
            Check(!Button(dialog, "제거 프로그램 열기").Enabled, "설치 안 됐으면 제거 버튼 비활성");

            var confirming = new System.Windows.Forms.Timer { Interval = 100 };
            confirming.Tick += (s2, e2) =>
            {
                ThemedDialog confirm = Application.OpenForms.OfType<ThemedDialog>().FirstOrDefault();
                if (confirm == null) return;
                confirming.Stop();
                confirm.Location = Away;
                Button(confirm, "지우기").PerformClick();
            };
            confirming.Start();
            Button(dialog, "설정 파일 지우기").PerformClick();
            confirming.Stop();
            Wait(200);
            Check(dialog.SettingsStatusText.Contains("지웠습니다") && !File.Exists(file), "설정 파일 삭제");
            Draw(cleanup, "general.png");
            Button(cleanup, "×").PerformClick();
        });

        rtssInstalled = true;
        rtssUninstallResult = null;
        openCleanup(dialog =>
        {
            Check(dialog.RtssStatusText.Contains("있습니다") && Button(dialog, "제거 프로그램 열기").Enabled,
                "설치돼 있으면 제거 버튼 활성");
            var confirming2 = new System.Windows.Forms.Timer { Interval = 100 };
            confirming2.Tick += (s2, e2) =>
            {
                ThemedDialog confirm = Application.OpenForms.OfType<ThemedDialog>().FirstOrDefault();
                if (confirm == null) return;
                confirming2.Stop();
                confirm.Location = Away;
                Button(confirm, "취소").PerformClick();
            };
            confirming2.Start();
            Button(dialog, "제거 프로그램 열기").PerformClick();
            confirming2.Stop();
            Wait(150);
            Check(dialog.RtssStatusText.Contains("있습니다"), "취소하면 그대로: " + dialog.RtssStatusText);

            var confirming3 = new System.Windows.Forms.Timer { Interval = 100 };
            confirming3.Tick += (s2, e2) =>
            {
                ThemedDialog confirm = Application.OpenForms.OfType<ThemedDialog>().FirstOrDefault();
                if (confirm == null) return;
                confirming3.Stop();
                confirm.Location = Away;
                Button(confirm, "열기").PerformClick();
            };
            confirming3.Start();
            Button(dialog, "제거 프로그램 열기").PerformClick();
            confirming3.Stop();
            Wait(150);
            Check(dialog.RtssStatusText.Contains("열었습니다"), "확인하면 제거 프로그램을 연 결과 표시: " + dialog.RtssStatusText);
            Button(cleanup, "×").PerformClick();
        });
        cleanup.Close();
    }

    // 실행 중인 게임에 링크를 보내는 통로 (시험용 이름의 파이프)
    private static void PipeTests()
    {
        const string url = "vrchat://launch?ref=vrchat.com&id=wrld_1:2~region(jp)";
        Check(VrcPipe.Send("CaptionReceiverTest-none", url).Contains("찾지 못했습니다"), "게임이 없으면 안내만");
        foreach (byte answer in new byte[] { 1, 0, 9 })
        {
            string name = "CaptionReceiverTest-" + answer + "-" + Guid.NewGuid().ToString("N");
            string got = null;
            using (var server = new System.IO.Pipes.NamedPipeServerStream(name,
                System.IO.Pipes.PipeDirection.InOut, 1))
            {
                var thread = new Thread(() =>
                {
                    server.WaitForConnection();
                    var buffer = new byte[1024];
                    int length = server.Read(buffer, 0, buffer.Length);
                    got = Encoding.UTF8.GetString(buffer, 0, length);
                    if (answer != 9) { server.WriteByte(answer); server.Flush(); }
                    else Thread.Sleep(6000);
                }) { IsBackground = true };
                thread.Start();
                DateTime start = DateTime.Now;
                string result = VrcPipe.Send(name, url);
                if (answer == 1) Check(result == null && got == url, "링크를 그대로 보내고 성공 답을 확인: " + result);
                else if (answer == 0) Check(result != null && result.Contains("열지 못했습니다"), "실패 답");
                else Check(result != null && result.Contains("응답하지") && DateTime.Now - start < TimeSpan.FromSeconds(7), "답이 없으면 기다리다 안내");
                thread.Join(8000);
            }
        }
        Check(OpenVr.ApplicationType == 3, "SteamVR을 켜지 않는 방식으로 연결");
    }

    // 친구 방 링크 공유와 참가
    private static void InviteTests(MainForm form, string file, FakeServer server, string folder)
    {
        const string mine = "wrld_1111aaaa-22:777~hidden(usr_me)~region(jp)";
        string log = Directory.GetFiles(folder, "output_log_*.txt")[0];
        Func<Dictionary<string, object>> last = () => server.Presences.Last();
        Func<Dictionary<string, object>> invite = () =>
            last().ContainsKey("invite") ? (Dictionary<string, object>)last()["invite"] : null;
        File.AppendAllText(log, "2026.11.27 07:00:00 Debug      -  [Behaviour] OnLeftRoom\r\n" +
            "2026.11.27 07:00:01 Debug      -  [Behaviour] Entering Room: 우리 아지트\r\n" +
            "2026.11.27 07:00:02 Debug      -  [Behaviour] Joining " + mine + "\r\n", new UTF8Encoding(false));
        Wait(1500);
        Check(invite() == null, "허용한 친구가 없으면 방 주소를 보내지 않음");

        Action<bool> allow = on =>
        {
            var timer = new System.Windows.Forms.Timer { Interval = 150 };
            timer.Tick += (s, e) =>
            {
                SpeakerForm dialog = Application.OpenForms.OfType<SpeakerForm>().FirstOrDefault();
                if (dialog == null) return;
                timer.Stop();
                dialog.Location = Away;
                Panel row = All(dialog).OfType<Panel>().First(p => p.Name == "멀리있는친구");
                All(row).OfType<ToggleSwitch>().First(x => x.Text.StartsWith("입장 허용")).Checked = on;
                Wait(300);
                Draw(dialog, "invite-allow.png");
                dialog.Close();
            };
            timer.Start();
            Button(form, "사용자").PerformClick();
            timer.Stop();
        };
        allow(true);
        Check(Pump(() => invite() != null && (string)invite()["location"] == mine), "허용하면 방 주소를 보냄");
        Check((string)invite()["world"] == "우리 아지트" &&
              string.Join(",", ((System.Collections.IEnumerable)invite()["to"]).Cast<object>()) == "멀리있는친구", "월드 이름과 받을 사람");
        Check(Settings.Load(file).InviteTo.SequenceEqual(new[] { "멀리있는친구" }), "입장 허용 저장");
        Button(form, "VRC 모드").PerformClick();
        Wait(400);
        File.AppendAllText(log, "2026.11.27 07:01:00 Debug      -  [Behaviour] OnLeftRoom\r\n", new UTF8Encoding(false));
        Check(Pump(() => invite() == null), "VRC 모드 밖에서도 방을 나가면 주소를 거둠");
        File.AppendAllText(log, "2026.11.27 07:02:00 Debug      -  [Behaviour] Joining " + mine + "\r\n", new UTF8Encoding(false));
        Check(Pump(() => invite() != null), "VRC 모드 밖에서도 다시 알림");
        form.VrcRunning = () => false;
        Check(Pump(() => invite() == null), "게임이 꺼지면 주소를 거둠");
        form.VrcRunning = () => true;
        Check(Pump(() => invite() != null), "게임이 켜지면 다시 알림");
        Button(form, "VRC 모드").PerformClick();
        Wait(400);

        // 친구의 방을 받는 쪽. 형식이 틀린 주소는 버립니다.
        server.Rooms = "[{\"name\":\"小王\",\"world\":\"茶馆\",\"location\":\"wrld_2222:5~private(usr_w)~canRequestInvite~region(jp)\"}," +
            "{\"name\":\"阿明\",\"world\":\"\",\"location\":\"wrld_3333:9~friends(usr_m)\"}," +
            "{\"name\":\"나쁨\",\"world\":\"x\",\"location\":\"wrld_1:1&calc \\\"x\"}]";
        File.AppendAllText(log, "2026.11.27 07:03:00 Debug      -  [Behaviour] OnLeftRoom\r\n", new UTF8Encoding(false));
        Check(Pump(() => Has(form.Vrc, "친구 방 2")), "친구 방 수 표시");
        Check(!All(form).OfType<FlowLayoutPanel>().First().VerticalScroll.Visible, "친구 방 버튼을 넣어도 스크롤 없음");
        Draw(form, "invite-main.png");
        var opened = new List<string>();
        form.OpenRoomLink = url => { opened.Add(url); return null; };
        form.OpenInGame = url => { Thread.Sleep(200); opened.Add(url); return null; };
        Button(form.Vrc, "친구 방 2").PerformClick();
        Wait(700);
        FriendRoomsForm window = form.FriendWindow;
        Check(window != null, "친구 방 창");
        Panel wang = All(window).OfType<Panel>().First(p => p.Name == "小王");
        Check(All(wang).Any(c => c.Text.Contains("茶馆") && c.Text.Contains("Invite+") && c.Text.Contains("안 될 수")), "초대 전용 주의");
        Panel ming = All(window).OfType<Panel>().First(p => p.Name == "阿明");
        Check(All(ming).Any(c => c.Text.Contains("Friends") && !c.Text.Contains("안 될 수")), "친구 방 종류");
        Check(!All(window).Any(c => c.Name == "나쁨"), "형식이 틀린 주소는 목록에 없음");
        Button(ming, "게임에서 열기").PerformClick();
        Check(window.MessageText.Contains("보내는 중"), "보내는 동안 창이 멈추지 않음");
        Check(Pump(() => window.MessageText.Contains("열었습니다")), "게임에서 연 결과 안내");
        Check(opened.Count == 1 && opened[0] == "vrchat://launch?ref=vrchat.com&id=wrld_3333:9~friends(usr_m)" &&
              true, "게임에서 열기에 방 링크: " + string.Join(" ", opened));
        Check(Button(wang, "셀프 초대").Primary && !Button(wang, "게임에서 열기").Primary &&
              Button(ming, "게임에서 열기").Primary && !Button(ming, "셀프 초대").Primary, "초대 전용은 셀프 초대를 강조");
        Button(wang, "셀프 초대").PerformClick();
        const string page = "https://vrchat.com/home/launch?worldId=wrld_2222&instanceId=";
        Check(opened.Count == 2 && opened[1].StartsWith(page) && !opened[1].Substring(page.Length).Contains("&") &&
              Uri.UnescapeDataString(opened[1].Substring(page.Length)) == "5~private(usr_w)~canRequestInvite~region(jp)" &&
              window.MessageText.Contains("Invite Me"), "셀프 초대는 VRChat 방 페이지: " + opened.Last());
        Draw(form, "friend-rooms.png");
        server.Rooms = "[]";
        File.AppendAllText(log, "2026.11.27 07:04:00 Debug      -  [Behaviour] Joining " + mine + "\r\n", new UTF8Encoding(false));
        Check(Pump(() => Has(form.Vrc, "친구 방") && All(window).Any(c => c.Text.Contains("공유된 친구 방이 없습니다"))), "친구가 방을 나가면 목록에서 사라짐");
        Button(form, "×").PerformClick();
        allow(false);
        Check(Pump(() => invite() == null) && Settings.Load(file).InviteTo.Count == 0, "허용을 끄면 보내지 않음");
        server.Rooms = null;
    }

    private static bool Has(Control root, string text)
    {
        return All(root).OfType<RoundButton>().Any(b => b.Text == text);
    }

    // 사용자별 표시 이름과 색
    private static void StyleTests(MainForm form, string file)
    {
        form.Store.Add(new Translation { Id = "s1", Speaker = "小王", Original = "好", Text = "좋아", ReceivedAt = DateTime.Now });
        Color automatic = CaptionStore.SpeakerColor("小王");
        bool used = false;
        var timer = new System.Windows.Forms.Timer { Interval = 150 };
        timer.Tick += (s, e) =>
        {
            SpeakerForm dialog = Application.OpenForms.OfType<SpeakerForm>().FirstOrDefault();
            if (dialog == null) return;
            timer.Stop();
            dialog.Location = Away;
            Panel row = All(dialog).OfType<Panel>().First(p => p.Name == "小王");
            All(row).OfType<InputBox>().First().Box.Text = "왕씨";
            Button(row, "색").PerformClick();
            Application.DoEvents();
            dialog.Picker.Location = Away;
            dialog.Picker.SetColor(Color.FromArgb(255, 69, 58), null);
            dialog.Picker.Finish(false);
            Application.DoEvents();
            Wait(150);
            Draw(dialog, "speakers.png");
            used = true;
            dialog.Close();
        };
        form.Store.Add(new Translation { Id = "d9", Speaker = "innocent", Original = "走", Text = "가자", ReceivedAt = DateTime.Now });
        Check(form.IsVrcUser("小王") && !form.IsVrcUser("innocent"), "디스코드 이름은 VRC 사용자가 아님");
        bool discordListed = true;
        var peek = new System.Windows.Forms.Timer { Interval = 100 };
        peek.Tick += (s, e) =>
        {
            SpeakerForm dialog = Application.OpenForms.OfType<SpeakerForm>().FirstOrDefault();
            if (dialog == null) return;
            peek.Stop();
            discordListed = All(dialog).OfType<Panel>().Any(p => p.Name == "innocent");
        };
        peek.Start();
        timer.Start();
        Button(form, "사용자").PerformClick();
        timer.Stop();
        peek.Stop();
        Check(!discordListed && Settings.Load(file).VrcUsers.Contains("小王") &&
              !Settings.Load(file).VrcUsers.Contains("innocent"), "목록에 디스코드 이름 없음, 앱 사용자는 기억");
        Check(used && CaptionStore.DisplayName("小王") == "왕씨" &&
              CaptionStore.SpeakerColor("小王").ToArgb() == Color.FromArgb(255, 69, 58).ToArgb(), "이름과 색 바꾸기");
        Settings saved = Settings.Load(file);
        Check(saved.SpeakerStyles.Count == 1 && saved.SpeakerStyles[0].Alias == "왕씨", "사용자 설정 저장");
        Check(RtssOsd.Compose(form.Store.Visible(false, "ko"), false).Contains("왕씨: 좋아"), "RTSS 글자에도 적용");
        Wait(1200);
        Check(form.Vrc.RoomText.Contains("왕씨"), "방 목록에도 적용: " + form.Vrc.RoomText);
        Draw(form, "styled-main.png");
        var again = new System.Windows.Forms.Timer { Interval = 150 };
        again.Tick += (s, e) =>
        {
            SpeakerForm dialog = Application.OpenForms.OfType<SpeakerForm>().FirstOrDefault();
            if (dialog == null) return;
            again.Stop();
            dialog.Location = Away;
            Panel row = All(dialog).OfType<Panel>().First(p => p.Name == "小王");
            Button(row, "색").PerformClick();
            Application.DoEvents();
            dialog.Picker.Location = Away;
            dialog.Picker.SetColor(Color.White, null);
            dialog.Picker.Finish(true);
            Application.DoEvents();
            Check(CaptionStore.SpeakerColor("小王").ToArgb() == Color.FromArgb(255, 69, 58).ToArgb(), "색 선택 취소");
            Button(row, "초기화").PerformClick();
            dialog.Close();
        };
        again.Start();
        Button(form, "사용자").PerformClick();
        again.Stop();
        Check(CaptionStore.DisplayName("小王") == "小王" && CaptionStore.SpeakerColor("小王") == automatic &&
              Settings.Load(file).SpeakerStyles.Count == 0, "초기화하면 자동 이름과 색");
    }

    private static void LogTests()
    {
        string folder = Path.Combine(output, "query-log");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "output_log_2026-11-06_10-00-00.txt"),
            "2026.11.27 06:00:00 Debug      -  Advertising Service VRChat-Client-010301 of type OSCQuery on 62560\r\n" +
            "2026.11.27 06:00:00 Debug      -  Advertising Service VRChat-Client-010301 of type OSC on 9000\r\n" +
            "world: Advertising Service VRChat-Client-1 of type OSCQuery on 1234\r\n", new UTF8Encoding(false));
        var log = new VrcLog(folder);
        log.Update();
        Check(log.QueryPort == 62560, "로그의 조회 포트: " + log.QueryPort);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        output = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(output);
        Lang.Use("ko");
        Action[] tests = { SegmenterTests, OscTests, SenderTests, SourceSenderTests, QueryTests, LogTests, PipeTests, AppTests, TrayTests, UpdateTests, UpdateToastTests, SingleInstanceTests };
        foreach (Action test in tests)
        {
            try { test(); }
            catch (Exception error) { Check(false, test.Method.Name + ": " + error); }
        }
        Console.WriteLine("마이크 장치 수: " + MicCapture.Devices().Count);
        Console.WriteLine(failures == 0 ? "ALL PASSED" : failures + " FAILED");
        return failures;
    }
}





