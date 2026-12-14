using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace CaptionReceiver
{
    /// <summary>
    /// VRChat이 OSC로 알려주는 내 아바타의 뮤트 상태를 받습니다. 이 PC 안에서만 듣고, 보내지는 않습니다.
    /// VRChat의 액션 메뉴에서 Options → OSC → Enabled를 켜야 합니다.
    /// </summary>
    public sealed class VrcOsc : IDisposable
    {
        public const int DefaultPort = 9001;
        public const int SendPort = 9000; // VRChat이 OSC 입력을 받는 기본 포트(챗박스 등)
        private const string MuteAddress = "/avatar/parameters/MuteSelf";
        private const string ChatboxAddress = "/chatbox/input";
        private const string TypingAddress = "/chatbox/typing";
        private const int ChatboxMaxLength = 144; // VRChat 챗박스 글자 수 제한

        /// <summary>내가 한 말을 VRChat 챗박스로 보냅니다. 실패(VRChat 꺼짐 등)는 그냥 무시합니다.</summary>
        public static void SendChatbox(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (text.Length > ChatboxMaxLength) text = text.Substring(0, ChatboxMaxLength);
            try
            {
                byte[] packet = BuildChatboxMessage(text);
                using (var udp = new UdpClient())
                    udp.Send(packet, packet.Length, "127.0.0.1", SendPort);
            }
            catch (Exception) { /* VRChat이 꺼져 있거나 포트가 없으면 그냥 무시합니다. */ }
        }

        /// <summary>
        /// VRChat 자체의 "입력 중(...)" 챗박스 표시를 켜거나 끕니다. 인식·번역을 기다리는 동안
        /// 켜 두면, 실제 번역문이 챗박스에 뜨기 전까지 상대방에게 "지금 처리 중"임을 알릴 수
        /// 있습니다. 실패(VRChat 꺼짐 등)는 그냥 무시합니다.
        /// </summary>
        public static void SendTyping(bool typing)
        {
            try
            {
                byte[] packet = BuildTypingMessage(typing);
                using (var udp = new UdpClient())
                    udp.Send(packet, packet.Length, "127.0.0.1", SendPort);
            }
            catch (Exception) { /* VRChat이 꺼져 있거나 포트가 없으면 그냥 무시합니다. */ }
        }

        // /chatbox/typing, 형식 ,T 또는 ,F (불린 값 자체가 형식 태그라 별도 인자가 없음)
        private static byte[] BuildTypingMessage(bool typing)
        {
            byte[] address = OscString(TypingAddress);
            byte[] types = OscString(typing ? ",T" : ",F");
            byte[] packet = new byte[address.Length + types.Length];
            Buffer.BlockCopy(address, 0, packet, 0, address.Length);
            Buffer.BlockCopy(types, 0, packet, address.Length, types.Length);
            return packet;
        }

        // /chatbox/input, 형식 s(문자열) T(즉시 보내기) F(알림 소리 없음)
        private static byte[] BuildChatboxMessage(string text)
        {
            byte[] address = OscString(ChatboxAddress);
            byte[] types = OscString(",sTF");
            byte[] arg = OscString(text);
            byte[] packet = new byte[address.Length + types.Length + arg.Length];
            Buffer.BlockCopy(address, 0, packet, 0, address.Length);
            Buffer.BlockCopy(types, 0, packet, address.Length, types.Length);
            Buffer.BlockCopy(arg, 0, packet, address.Length + types.Length, arg.Length);
            return packet;
        }

        // 0으로 끝나고 4바이트 단위로 채운 글자(보낼 때용)
        private static byte[] OscString(string text)
        {
            byte[] raw = Encoding.UTF8.GetBytes(text);
            int length = (raw.Length / 4 + 1) * 4; // null 최소 1개 + 4바이트 단위
            byte[] result = new byte[length];
            Buffer.BlockCopy(raw, 0, result, 0, raw.Length);
            return result;
        }

        private UdpClient udp;
        private volatile int muted = -1; // -1: 아직 모름

        /// <summary>뮤트 상태. 아직 받은 적이 없으면 null.</summary>
        public bool? Muted
        {
            get
            {
                int value = muted;
                return value < 0 ? (bool?)null : value == 1;
            }
        }

        /// <summary>받기 시작합니다. 성공하면 null, 아니면 이유.</summary>
        public string Start(int port)
        {
            try
            {
                udp = new UdpClient();
                udp.Client.ExclusiveAddressUse = true;
                udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, port));
            }
            catch (SocketException)
            {
                if (udp != null) udp.Close();
                udp = null;
                return Lang.T(port + " 포트를 다른 프로그램이 쓰고 있어 VRChat 뮤트를 확인할 수 없습니다",
                    port + " 端口被其他程序占用，无法获取 VRChat 静音状态",
                    "Port " + port + " is being used by another program, so VRChat mute status can't be checked");
            }
            UdpClient listening = udp;
            new Thread(() => Receive(listening)) { IsBackground = true, Name = "vrchat-osc" }.Start();
            return null;
        }

        private void Receive(UdpClient listening)
        {
            while (true)
            {
                try
                {
                    var from = new IPEndPoint(IPAddress.Any, 0);
                    byte[] packet = listening.Receive(ref from);
                    Handle(packet);
                }
                catch (SocketException)
                {
                    if (udp != listening) return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
            }
        }

        public void Handle(byte[] packet)
        {
            Parse(packet, 0, packet.Length, 0);
        }

        // OSC 메시지: 주소, ",형식" 문자열, 값. 묶음(#bundle)은 안의 메시지를 차례로 읽습니다.
        private void Parse(byte[] data, int start, int length, int depth)
        {
            if (depth > 4 || length < 8 || start + length > data.Length) return;
            int end = start + length;
            int position = start;
            string address = Text(data, ref position, end);
            if (address == "#bundle")
            {
                position += 8; // 시각
                while (position + 4 <= end)
                {
                    int size = (data[position] << 24) | (data[position + 1] << 16) |
                               (data[position + 2] << 8) | data[position + 3];
                    position += 4;
                    if (size <= 0 || size > end - position) return;
                    Parse(data, position, size, depth + 1);
                    position += size;
                }
                return;
            }
            if (address != MuteAddress) return;
            string types = Text(data, ref position, end);
            if (types == ",T") muted = 1;
            else if (types == ",F") muted = 0;
            else if (types == ",i" && position + 4 <= end) muted = data[position + 3] != 0 ? 1 : 0;
        }

        // 0으로 끝나고 4바이트 단위로 채운 글자
        private static string Text(byte[] data, ref int position, int end)
        {
            if (position >= end) return null;
            int zero = Array.IndexOf(data, (byte)0, position, end - position);
            if (zero < 0) return null;
            string text = Encoding.ASCII.GetString(data, position, zero - position);
            position += (zero - position) / 4 * 4 + 4;
            return text;
        }

        public void Dispose()
        {
            UdpClient closing = udp;
            udp = null;
            if (closing != null) closing.Close();
        }
    }
}
