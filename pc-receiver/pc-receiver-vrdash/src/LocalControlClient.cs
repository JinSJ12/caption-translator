using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Web.Script.Serialization;

namespace CaptionReceiverVrDash
{
    /// <summary>
    /// 메인 CaptionReceiver.exe가 127.0.0.1:47632에 띄워 둔 작은 로컬 창구(LocalControlServer)와
    /// 이야기합니다. 접속은 매 요청마다 새로 엽니다 — 설정 패널이라 자주 불러도 부담 없고,
    /// 메인 앱이 꺼져 있으면 그냥 연결이 실패하는 것으로 "꺼져 있음"을 알 수 있습니다.
    /// </summary>
    public sealed class LocalControlClient
    {
        public const int Port = 47632;
        private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(1500);

        /// <summary>현재 상태를 받아옵니다. 메인 앱이 꺼져 있거나 응답이 없으면 null.</summary>
        public IDictionary<string, object> Get()
        {
            return Request("{\"cmd\":\"get\"}");
        }

        /// <summary>바꿀 값만 담아 보냅니다(나머지 키는 그대로 둠). 적용 뒤 최신 상태를 돌려줍니다.</summary>
        public IDictionary<string, object> Set(IDictionary<string, object> changes)
        {
            changes = changes ?? new Dictionary<string, object>();
            changes["cmd"] = "set";
            string json = new JavaScriptSerializer().Serialize(changes);
            return Request(json);
        }

        private IDictionary<string, object> Request(string json)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    IAsyncResult result = client.BeginConnect("127.0.0.1", Port, null, null);
                    if (!result.AsyncWaitHandle.WaitOne(Timeout) || !client.Connected) return null;
                    client.EndConnect(result);
                    client.ReceiveTimeout = (int)Timeout.TotalMilliseconds;
                    client.SendTimeout = (int)Timeout.TotalMilliseconds;
                    using (var stream = client.GetStream())
                    using (var writer = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true })
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        writer.WriteLine(json);
                        string line = reader.ReadLine();
                        if (line == null) return null;
                        return new JavaScriptSerializer().DeserializeObject(line) as IDictionary<string, object>;
                    }
                }
            }
            catch (Exception) { return null; }
        }
    }
}
