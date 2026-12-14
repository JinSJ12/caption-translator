using System;
using System.IO;
using System.IO.Pipes;
using System.Text;

namespace CaptionReceiver
{
    /// <summary>
    /// 실행 중인 VRChat에 방 링크를 전달해, 게임 안에서 그 방의 정보를 열게 합니다.
    /// VRChat이 링크를 받으려고 여는 파이프에 글자를 보내는 방식이며 VRCX도 같은 방법을 씁니다.
    /// 새 VRChat을 켜지 않고, 게임의 메모리에는 접근하지 않습니다.
    /// </summary>
    public static class VrcPipe
    {
        public const string Name = "VRChatURLLaunchPipe";
        private const int ConnectMilliseconds = 1000, ReplyMilliseconds = 4000;

        /// <summary>성공하면 null, 아니면 이유. 몇 초까지 걸릴 수 있어 화면 스레드에서 부르지 않습니다.</summary>
        public static string Send(string pipeName, string url)
        {
            string silent = Lang.T("VRChat이 응답하지 않습니다. 셀프 초대를 쓰세요", "VRChat 没有响应，请使用自我邀请", "VRChat isn't responding. Use self-invite instead");
            try
            {
                using (var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
                {
                    pipe.Connect(ConnectMilliseconds);
                    byte[] data = Encoding.UTF8.GetBytes(url);
                    IAsyncResult writing = pipe.BeginWrite(data, 0, data.Length, null, null);
                    if (!writing.AsyncWaitHandle.WaitOne(ReplyMilliseconds)) return silent;
                    pipe.EndWrite(writing);
                    var reply = new byte[1];
                    IAsyncResult reading = pipe.BeginRead(reply, 0, 1, null, null);
                    if (!reading.AsyncWaitHandle.WaitOne(ReplyMilliseconds)) return silent;
                    return pipe.EndRead(reading) == 1 && reply[0] == 1 ? null
                        : Lang.T("VRChat이 방을 열지 못했습니다. 셀프 초대를 쓰세요", "VRChat 未能打开房间，请使用自我邀请", "VRChat couldn't open the room. Use self-invite instead");
                }
            }
            catch (TimeoutException)
            {
                return Lang.T("실행 중인 VRChat을 찾지 못했습니다. 게임을 켠 뒤 누르세요",
                    "未找到运行中的 VRChat，请启动游戏后再点", "Couldn't find a running VRChat. Start the game, then press this again");
            }
            catch (Exception)
            {
                return Lang.T("VRChat에 전달하지 못했습니다. 셀프 초대를 쓰세요", "无法发送到 VRChat，请使用自我邀请", "Couldn't send to VRChat. Use self-invite instead");
            }
        }
    }
}
