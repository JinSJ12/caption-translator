using System;

namespace CaptionReceiver
{
    /// <summary>
    /// 게임·영상 등 "소스"의 소리를 캡처해 서버로 보내고, 번역 결과를 받습니다.
    /// VRC 모드·디스코드 통화 여부와 완전히 무관하게, 켜 두면 항상 동작합니다(1단계: 나만 보기).
    /// </summary>
    public sealed class SourceSender : IDisposable
    {
        private readonly object gate = new object();
        private readonly SpeechSegmenter segmenter = new SpeechSegmenter();
        private ISourceCapture capture;
        private volatile bool running;
        private string problem;
        private string result;

        public SourceSender()
        {
            Capture = () => new SystemAudioCapture();
            Link = () => VoiceLink.Offline;
            Send = (id, source, language, audio, target) => false;
            Target = () => null;
            Name = "소스";
            Language = "ko";
            Threshold = 35;
            // 마이크(음성 채팅)와 같은 인식 서버(stt.py)를 함께 쓰므로, 한 번에 너무 오래(원래 12초)
            // 붙잡으면 그동안 통화방의 다른 사람 음성 인식이 밀립니다. 그래서 더 짧게 끊습니다.
            segmenter.Limit = SpeechSegmenter.SampleRate * 2 * 5;
        }

        public Func<ISourceCapture> Capture { get; set; }
        public Func<VoiceLink> Link { get; set; }
        public Func<string, string, string, string, string, bool> Send { get; set; }
        /// <summary>이 PC가 이 소스를 읽고 싶은 언어("ko"/"zh"/"en"). 없으면(null) 서버가 예전처럼
        /// "반대쪽 하나"로 추론합니다. Link처럼 매번 다시 물어(설정 화면에서 바로 바뀔 수 있음).</summary>
        public Func<string> Target { get; set; }

        /// <summary>이 소스를 가리키는 이름표(예: "게임", "유튜브"). 사용자가 정합니다.</summary>
        public string Name { get; set; }
        /// <summary>이 소스가 말하는 언어. "ko"/"zh"/"en".</summary>
        public string Language { get; set; }
        public int Threshold { get; set; }

        public bool Running { get { return running; } }
        public int Level { get { return running ? level : 0; } }
        private volatile int level;

        /// <summary>시작합니다. 성공하면 null, 아니면 이유.</summary>
        public string Start()
        {
            Stop();
            problem = result = null;
            ISourceCapture next = Capture();
            next.Chunk += chunk => Hear(next, chunk);
            next.Failed += reason => Fail(next, reason);
            capture = next;
            running = true;
            string failed = next.Start();
            if (failed != null)
            {
                Stop();
                return problem = failed;
            }
            return null;
        }

        public void Stop()
        {
            ISourceCapture closing;
            lock (gate)
            {
                running = false;
                closing = capture;
                capture = null;
                segmenter.Reset();
            }
            if (closing != null) closing.Dispose();
            level = 0;
        }

        private void Hear(ISourceCapture from, byte[] chunk)
        {
            byte[] sentence = null;
            lock (gate)
            {
                if (!running || from != capture) return;
                level = SpeechSegmenter.Level(chunk);
                segmenter.Threshold = Threshold;
                sentence = segmenter.Feed(chunk);
            }
            if (sentence != null) Deliver(sentence);
        }

        private void Deliver(byte[] sentence)
        {
            if (Link() != VoiceLink.Ready) return;
            string id = Guid.NewGuid().ToString("N");
            result = Send(id, Name, Language, Convert.ToBase64String(sentence), Target())
                ? Lang.T("서버에서 인식 중", "服务器识别中", "Server is recognizing it")
                : Lang.T("보내지 못했습니다", "发送失败", "Failed to send");
        }

        /// <summary>서버가 알려 준 결과(이 소스 몫일 때만 불러 주세요).</summary>
        public void Heard(string original, string translation, string engine, string error)
        {
            if (error != null) result = Lang.T("인식하지 못했습니다", "未能识别", "Could not recognize it");
            else if (string.IsNullOrEmpty(translation)) result = Lang.T("번역하지 못했습니다: ", "未能翻译：", "Could not translate it: ") + original;
            else result = original + " → " + translation;
        }

        private void Fail(ISourceCapture from, string reason)
        {
            lock (gate)
            {
                if (from != capture) return;
                running = false;
                problem = reason;
                segmenter.Reset();
            }
        }

        public bool Sendable { get { return running && Link() == VoiceLink.Ready; } }

        public string Status
        {
            get
            {
                if (!running) return problem ?? Lang.T("켜지 않았습니다", "未开启", "Not turned on");
                VoiceLink link = Link();
                if (link == VoiceLink.Offline) return Lang.T("서버에 연결해야 보낼 수 있습니다", "需要先连接服务器", "You need to connect to the server to send");
                if (link == VoiceLink.Unsupported)
                    return Lang.T("서버가 이 기능을 지원하지 않습니다. 서브컴의 봇 파일을 새 것으로 바꾸세요",
                        "服务器不支持，请更新机器人文件", "The server doesn't support this. Update the bot files on the server PC");
                if (segmenter.Speaking) return Lang.T("소리 잡는 중", "正在捕获声音", "Capturing sound");
                return result ?? Lang.T("듣는 중", "正在聆听", "Listening");
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
