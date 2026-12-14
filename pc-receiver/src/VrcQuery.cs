using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace CaptionReceiver
{
    /// <summary>
    /// VRChat의 조회 서비스(OSCQuery)에 지금의 뮤트 상태를 0.25초마다 물어봅니다.
    /// 값이 바뀌기를 기다리지 않아도 현재 상태를 알 수 있습니다. 이 PC 안(127.0.0.1)에만 묻습니다.
    /// </summary>
    public sealed class VrcQuery : IDisposable
    {
        private readonly Func<int> port;
        private readonly Thread thread;
        private volatile bool running = true;
        private volatile int muted = -1; // -1: 알 수 없음

        public VrcQuery(Func<int> port)
        {
            this.port = port;
            thread = new Thread(Poll) { IsBackground = true, Name = "vrchat-query" };
            thread.Start();
        }

        /// <summary>뮤트 상태. 물어볼 수 없으면 null.</summary>
        public bool? Muted
        {
            get
            {
                int value = muted;
                return value < 0 ? (bool?)null : value == 1;
            }
        }

        private void Poll()
        {
            while (running)
            {
                muted = Ask(port());
                Thread.Sleep(250);
            }
        }

        // 1: 뮤트, 0: 해제, -1: 알 수 없음
        private static int Ask(int number)
        {
            if (number <= 0) return -1;
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(
                    "http://127.0.0.1:" + number + "/avatar/parameters/MuteSelf");
                request.Proxy = null;
                request.Timeout = 1000;
                request.ReadWriteTimeout = 1000;
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    var buffer = new char[4096];
                    int read = reader.ReadBlock(buffer, 0, buffer.Length);
                    return Parse(new string(buffer, 0, read));
                }
            }
            catch (Exception)
            {
                return -1;
            }
        }

        /// <summary>{"FULL_PATH":"/avatar/parameters/MuteSelf","TYPE":"T","VALUE":[true]} 형식에서 값을 읽습니다.</summary>
        public static int Parse(string json)
        {
            try
            {
                var data = new JavaScriptSerializer().DeserializeObject(json) as IDictionary<string, object>;
                object path, values;
                if (data == null || !data.TryGetValue("FULL_PATH", out path) ||
                    (path as string) != "/avatar/parameters/MuteSelf" || !data.TryGetValue("VALUE", out values))
                    return -1;
                var list = values as object[];
                return list != null && list.Length > 0 && list[0] is bool ? ((bool)list[0] ? 1 : 0) : -1;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        public void Dispose()
        {
            running = false;
        }
    }
}
