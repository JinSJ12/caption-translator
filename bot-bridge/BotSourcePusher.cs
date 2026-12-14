using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// 원격 bot-bridge 서버에 관리자 키로 소스 파일을 올리고(pushBotSource), 봇만 다시 켭니다
// (adminRestartBot). 사용법: BotSourcePusher.exe <host> <port> <adminKey> <file1> [file2 ...]
internal static class BotSourcePusher
{
    private static Dictionary<string, object> Send(string host, int port, Dictionary<string, object> message, int timeoutMs = 15000)
    {
        using (var socket = new ClientWebSocket())
        {
            var cancel = new CancellationTokenSource(timeoutMs);
            socket.ConnectAsync(new Uri("ws://" + host + ":" + port + "/"), cancel.Token).GetAwaiter().GetResult();
            var serializer = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
            string json = serializer.Serialize(message);
            socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(json)),
                WebSocketMessageType.Text, true, cancel.Token).GetAwaiter().GetResult();
            var buffer = new byte[512 * 1024];
            using (var stream = new MemoryStream())
            {
                WebSocketReceiveResult result;
                do
                {
                    result = socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancel.Token).GetAwaiter().GetResult();
                    stream.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);
                string reply = Encoding.UTF8.GetString(stream.ToArray());
                try { socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None).GetAwaiter().GetResult(); }
                catch { /* 이미 서버가 닫았을 수 있음 */ }
                return serializer.Deserialize<Dictionary<string, object>>(reply);
            }
        }
    }

    private static int Main(string[] args)
    {
        if (args.Length < 4)
        {
            Console.WriteLine("사용법: BotSourcePusher <host> <port> <adminKey> <file1> [file2 ...]");
            return 1;
        }
        string host = args[0];
        int port = int.Parse(args[1]);
        string adminKey = args[2];
        bool ok = true;
        for (int i = 3; i < args.Length; i++)
        {
            string path = args[i];
            string name = Path.GetFileName(path);
            byte[] bytes = File.ReadAllBytes(path);
            var message = new Dictionary<string, object>
            {
                { "type", "pushBotSource" }, { "adminKey", adminKey }, { "name", name },
                { "data", Convert.ToBase64String(bytes) },
            };
            Console.WriteLine(name + " (" + bytes.Length + "바이트) 올리는 중...");
            var reply = Send(host, port, message);
            if (reply != null && reply.ContainsKey("ok") && (bool)reply["ok"])
            {
                Console.WriteLine("  -> 성공");
            }
            else
            {
                ok = false;
                Console.WriteLine("  -> 실패: " + (reply != null && reply.ContainsKey("error") ? reply["error"] : "응답 없음"));
            }
        }
        if (!ok) return 1;
        Console.WriteLine("봇 재시작 요청 중...");
        var restart = Send(host, port, new Dictionary<string, object> { { "type", "adminRestartBot" }, { "adminKey", adminKey } });
        if (restart != null && restart.ContainsKey("ok") && (bool)restart["ok"])
        {
            Console.WriteLine("  -> 재시작 요청 성공");
            return 0;
        }
        Console.WriteLine("  -> 재시작 요청 실패: " + (restart != null && restart.ContainsKey("error") ? restart["error"] : "응답 없음"));
        return 1;
    }
}
