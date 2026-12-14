using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace CaptionReceiver
{
    /// <summary>서버에 음성을 보낼 수 있는 상태.</summary>
    public enum VoiceLink { Offline, Unsupported, Ready }

    /// <summary>
    /// 내 마이크에서 말한 구간을 잘라 서버로 보냅니다. VRChat 뮤트 연동을 켜면
    /// 게임에서 뮤트를 푼 것이 확인된 동안의 소리만 다룹니다.
    /// </summary>
    public sealed class VoiceSender : IDisposable
    {
        private readonly object gate = new object();
        private readonly SpeechSegmenter segmenter = new SpeechSegmenter();
        private IMicrophone microphone;
        private VrcOsc osc;
        private VrcQuery query;
        private volatile int queryPort;
        private volatile bool gameRunning = true;
        private volatile bool elsewhere;
        private DateTime started;
        private string oscProblem;
        private string problem;
        private string result;
        private string usingDevice;
        private volatile bool running;
        private volatile int level;

        public VoiceSender()
        {
            Microphone = () => new MicCapture();
            OscPort = VrcOsc.DefaultPort;
            Link = () => VoiceLink.Offline;
            Send = json => false;
            Nickname = "";
            Language = "ko";
            Device = "";
            Threshold = 35;
            MuteLink = true;
        }

        public Func<IMicrophone> Microphone { get; set; }
        public int OscPort { get; set; }
        public Func<VoiceLink> Link { get; set; }
        public Func<string, bool> Send { get; set; }

        public string Nickname { get; set; }
        public string Language { get; set; } // "ko" 또는 "zh"
        public string Device { get; set; }   // 비어 있으면 Windows 기본 마이크
        public int Threshold { get; set; }
        public bool MuteLink { get; set; }
        /// <summary>VRChat 챗박스로 보내는 설정이 켜져 있는지. 켜져 있을 때만 "입력 중" 표시도 보냅니다.</summary>
        public bool ChatboxEnabled { get; set; }

        /// <summary>VRChat의 현재 값을 물어볼 포트(로그에서 읽음). 모르면 0.</summary>
        public int QueryPort { get { return queryPort; } set { queryPort = value; } }
        /// <summary>VRChat이 실행 중인지.</summary>
        public bool GameRunning { get { return gameRunning; } set { gameRunning = value; } }
        /// <summary>
        /// 게임과 상관없이 받을 사람(항상 전달)이 있는지. 있으면 VRChat이 꺼져 있을 때도 보냅니다.
        /// </summary>
        public bool Elsewhere { get { return elsewhere; } set { elsewhere = value; } }

        public bool Running { get { return running; } }
        public int Level { get { return running ? level : 0; } }

        /// <summary>시작합니다. 성공하면 null, 아니면 이유.</summary>
        public string Start()
        {
            Stop();
            problem = result = null;
            if (string.IsNullOrWhiteSpace(Nickname))
                return problem = Lang.T("닉네임을 정하세요", "请填写昵称", "Set a nickname");
            ApplyMuteLink();
            IMicrophone next = Microphone();
            next.Chunk += chunk => Hear(next, chunk);
            next.Failed += reason => Fail(next, reason);
            microphone = next;
            usingDevice = Device;
            started = DateTime.UtcNow;
            running = true;
            string failed = next.Start(Device);
            if (failed != null)
            {
                Stop();
                return problem = failed;
            }
            return null;
        }

        public void Stop()
        {
            IMicrophone closing;
            lock (gate)
            {
                running = false;
                closing = microphone;
                microphone = null;
                segmenter.Reset(); // 보내지 않은 소리는 버립니다.
            }
            // 녹음 스레드를 기다리므로 잠금 밖에서 닫습니다.
            if (closing != null) closing.Dispose();
            CloseMuteLink();
            level = 0;
        }

        private void CloseMuteLink()
        {
            if (osc != null) osc.Dispose();
            osc = null;
            if (query != null) query.Dispose();
            query = null;
            oscProblem = null;
        }

        /// <summary>설정을 바꾼 뒤 부릅니다. 켜 둔 상태면 바로 반영합니다.</summary>
        public void Apply()
        {
            if (!running) return;
            if (Device != usingDevice || string.IsNullOrWhiteSpace(Nickname)) Start();
            else ApplyMuteLink();
        }

        private void ApplyMuteLink()
        {
            if (!MuteLink)
            {
                CloseMuteLink();
                return;
            }
            if (query == null) query = new VrcQuery(() => queryPort);
            if (osc == null)
            {
                var listener = new VrcOsc();
                oscProblem = listener.Start(OscPort);
                if (oscProblem == null) osc = listener;
            }
        }

        /// <summary>
        /// 지금의 뮤트 상태. 물어본 값과 알려 온 값 중 하나라도 뮤트면 뮤트로 봅니다. 모르면 null.
        /// </summary>
        public bool? MutedNow
        {
            get
            {
                VrcOsc listener = osc;
                VrcQuery asking = query;
                bool? told = listener == null ? null : listener.Muted;
                bool? asked = asking == null ? null : asking.Muted;
                if (told == true || asked == true) return true;
                return told == false || asked == false ? (bool?)false : null;
            }
        }

        // 확인할 수 없으면 보내지 않습니다. 게임이 꺼져 있고 따로 받을 사람이 있으면 연동할 것이 없습니다.
        private bool Allowed
        {
            get { return !MuteLink || (!gameRunning && elsewhere) || (gameRunning && MutedNow == false); }
        }

        private void Hear(IMicrophone from, byte[] chunk)
        {
            byte[] sentence = null;
            lock (gate)
            {
                if (!running || from != microphone) return;
                level = SpeechSegmenter.Level(chunk);
                segmenter.Threshold = Threshold;
                if (Allowed)
                {
                    sentence = segmenter.Feed(chunk);
                }
                else
                {
                    // 뮤트하기 전까지 한 말은 보내고, 뮤트 중의 소리는 남기지 않습니다.
                    if (segmenter.Speaking) sentence = segmenter.Flush();
                    segmenter.Reset();
                }
            }
            if (sentence != null) Deliver(sentence);
        }

        private void Deliver(byte[] sentence)
        {
            if (Link() != VoiceLink.Ready) return;
            var message = new Dictionary<string, object>
            {
                { "type", "voice" },
                { "id", Guid.NewGuid().ToString("N") },
                { "speaker", Nickname.Trim() },
                { "language", Language },
                { "audio", Convert.ToBase64String(sentence) }
            };
            bool sent = Send(new JavaScriptSerializer().Serialize(message));
            result = sent ? Lang.T("서버에서 인식 중", "服务器识别中", "Server is recognizing") : Lang.T("보내지 못했습니다", "发送失败", "Failed to send");
            // 인식·번역을 기다리는 동안 VRChat 챗박스에 "입력 중"을 켜 둡니다. 번역문이 실제로
            // 도착하면(MainForm의 SendToVrcChatbox) 꺼지고, 인식이 실패/공백이면 아래 Heard에서 끕니다.
            if (sent && ChatboxEnabled) VrcOsc.SendTyping(true);
        }

        /// <summary>서버가 알려 준 인식 결과.</summary>
        public void Heard(string text, string error)
        {
            if (error == "busy") result = Lang.T("서버가 바빠 한 문장을 건너뛰었습니다", "服务器繁忙，跳过了一句", "Server was busy, skipped a sentence");
            else if (error != null) result = Lang.T("서버에서 인식하지 못했습니다", "服务器识别失败", "Server failed to recognize it");
            else if (string.IsNullOrEmpty(text)) result = Lang.T("알아듣지 못했습니다", "没有听清", "Couldn't make it out");
            else result = Lang.T("인식: ", "识别：", "Recognized: ") + text;
            // 번역까지 이어지지 않을 경우(실패·공백)에는 여기서 바로 끕니다. 정상 인식됐으면
            // 번역문이 챗박스로 나갈 때(MainForm.SendToVrcChatbox) 끕니다.
            if (ChatboxEnabled && (error != null || string.IsNullOrEmpty(text))) VrcOsc.SendTyping(false);
        }

        private void Fail(IMicrophone from, string reason)
        {
            lock (gate)
            {
                if (from != microphone) return;
                running = false; // 닫는 일은 다음 Stop에서 합니다.
                problem = reason;
                segmenter.Reset();
            }
        }

        /// <summary>켜져 있고 지금 말하면 보낼 수 있는 상태인지.</summary>
        public bool Sendable { get { return running && Link() == VoiceLink.Ready && Allowed; } }

        /// <summary>화면에 보여줄 설명.</summary>
        public string Status
        {
            get
            {
                if (!running) return problem ?? Lang.T("마이크를 보내지 않습니다", "未发送麦克风", "Not sending mic");
                VoiceLink link = Link();
                if (link == VoiceLink.Offline)
                    return Lang.T("서버에 연결해야 보낼 수 있습니다", "需要先连接服务器", "Needs to be connected to the server to send");
                if (link == VoiceLink.Unsupported)
                    return Lang.T("서버가 마이크를 받지 못합니다. 서브컴의 봇 파일을 새 것으로 바꾸세요",
                        "服务器不支持麦克风，请更新机器人文件",
                        "The server can't receive mic audio. Update the bot files on the host PC");
                if (MuteLink && !gameRunning)
                {
                    if (!elsewhere)
                        return Lang.T("VRChat이 꺼져 있어 보내지 않습니다", "VRChat 未运行，不发送", "Not sending — VRChat isn't running");
                }
                else if (MuteLink)
                {
                    bool? now = MutedNow;
                    if (now == null)
                    {
                        if (DateTime.UtcNow - started < TimeSpan.FromSeconds(3))
                            return Lang.T("뮤트 상태를 확인하는 중", "正在确认静音状态", "Checking mute status");
                        return oscProblem ?? Lang.T("뮤트 상태를 알 수 없어 보내지 않습니다. VRChat에서 OSC를 켜 주세요",
                            "无法获取静音状态，不发送。请在 VRChat 开启 OSC",
                            "Not sending — can't tell the mute status. Turn on OSC in VRChat");
                    }
                    if (now == true)
                        return Lang.T("VRChat에서 뮤트 중이라 보내지 않습니다", "VRChat 已静音，不发送", "Not sending — muted in VRChat");
                }
                if (segmenter.Speaking) return Lang.T("말하는 중", "正在说话", "Speaking");
                return result ?? Lang.T("듣는 중", "正在聆听", "Listening");
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
