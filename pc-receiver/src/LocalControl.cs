using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace CaptionReceiver
{
    /// <summary>
    /// SteamVR 대시보드 패널처럼 같은 PC 안의 다른 프로그램이 이 앱의 오버레이 위치/크기,
    /// 간단한 번역 설정을 실시간으로 읽고 바꿀 수 있게 해주는 아주 작은 로컬 창구입니다.
    /// 127.0.0.1에서만 받고, 그 밖의 네트워크에는 전혀 열리지 않습니다.
    /// 한 줄에 JSON 하나씩: {"cmd":"get"} 또는 {"cmd":"set", ...바꿀 값...}. 답도 한 줄 JSON입니다.
    /// </summary>
    public sealed class LocalControlServer : IDisposable
    {
        public const int Port = 47632;

        private readonly Func<IDictionary<string, object>> getState;
        private readonly Action<IDictionary<string, object>> applyState;
        private readonly Action<Action> runOnUi;
        private TcpListener listener;

        public LocalControlServer(Func<IDictionary<string, object>> getState,
            Action<IDictionary<string, object>> applyState, Action<Action> runOnUi)
        {
            this.getState = getState;
            this.applyState = applyState;
            this.runOnUi = runOnUi;
        }

        /// <summary>받기 시작합니다. 포트를 다른 프로그램(이 앱의 다른 창)이 쓰고 있으면 조용히 포기합니다.</summary>
        public void Start()
        {
            try
            {
                listener = new TcpListener(IPAddress.Loopback, Port);
                listener.Start();
            }
            catch (SocketException)
            {
                listener = null;
                return;
            }
            TcpListener current = listener;
            new Thread(() => Accept(current)) { IsBackground = true, Name = "local-control" }.Start();
        }

        private void Accept(TcpListener server)
        {
            while (true)
            {
                try
                {
                    TcpClient client = server.AcceptTcpClient();
                    new Thread(() => Serve(client)) { IsBackground = true, Name = "local-control-client" }.Start();
                }
                catch (Exception)
                {
                    return;
                }
            }
        }

        private void Serve(TcpClient client)
        {
            using (client)
            using (var stream = client.GetStream())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            using (var writer = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true })
            {
                try
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        string reply = Handle(line);
                        if (reply != null) writer.WriteLine(reply);
                    }
                }
                catch (Exception)
                {
                    // 상대가 끊었거나 이상한 글을 보냈습니다. 이 접속만 끝냅니다.
                }
            }
        }

        private string Handle(string line)
        {
            IDictionary<string, object> message;
            try { message = new JavaScriptSerializer().DeserializeObject(line) as IDictionary<string, object>; }
            catch (Exception) { return null; }
            object cmd;
            if (message == null || !message.TryGetValue("cmd", out cmd)) return null;

            // Settings/UI는 UI 스레드에서만 안전하게 만질 수 있어, 여기서 넘겨서 기다립니다.
            var done = new ManualResetEvent(false);
            IDictionary<string, object> result = null;
            runOnUi(() =>
            {
                try
                {
                    if (string.Equals((string)cmd, "set", StringComparison.Ordinal)) applyState(message);
                    result = getState();
                }
                finally
                {
                    done.Set();
                }
            });
            done.WaitOne(2000);
            return result == null ? null : new JavaScriptSerializer().Serialize(result);
        }

        public void Dispose()
        {
            TcpListener closing = listener;
            listener = null;
            if (closing != null) closing.Stop();
        }
    }
}
