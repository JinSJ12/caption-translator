using System;
using System.Collections.Generic;
using System.Text;

namespace CaptionReceiver
{
    /// <summary>VR 자막의 위치. 길이는 cm, 각도는 도, 크기는 %.</summary>
    public class VrPlace
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Z { get; set; }
        public int Pitch { get; set; }
        public int Yaw { get; set; }
        public int Roll { get; set; }
        public int Size { get; set; }

        /// <summary>화면 고정: 눈앞 1.1m, 조금 아래.</summary>
        public static VrPlace Head()
        {
            return new VrPlace { Y = -28, Z = -110, Size = 100 };
        }

        /// <summary>손목: 손목 위에 눕혀 놓습니다.</summary>
        public static VrPlace Wrist()
        {
            return new VrPlace { Y = 3, Z = 12, Pitch = -90, Size = 100 };
        }
    }

    /// <summary>받은 자막을 VR 안의 판으로 보여줍니다. 화면 스레드에서 주기적으로 Tick을 부릅니다.</summary>
    public sealed class VrCaptions : IDisposable
    {
        private const int ImageWidth = 800;
        private const int FontSize = 34;
        private const float HeadMeters = 0.9f;
        private const float WristMeters = 0.24f;
        private static readonly TimeSpan Retry = TimeSpan.FromSeconds(3);

        private IVrRuntime runtime;
        private DateTime tried = DateTime.MinValue;
        private DateTime changed = DateTime.MinValue;
        private string imageKey;
        private string placeKey;
        private bool? visible;

        public VrCaptions()
        {
            runtime = new OpenVr();
            Status = "";
        }

        /// <summary>SteamVR 연결 방법. 시험할 때 바꿉니다.</summary>
        public IVrRuntime Runtime
        {
            get { return runtime; }
            set { runtime = value; Forget(); }
        }

        public string Status { get; private set; }
        public bool Showing { get { return visible == true; } }

        private void Forget()
        {
            imageKey = placeKey = null;
            visible = null;
            tried = DateTime.MinValue;
        }

        public void Tick(Settings settings, IList<Translation> items, OverlayStyle style, DateTime now)
        {
            if (!settings.VrOn)
            {
                if (runtime.Connected) runtime.Disconnect();
                Forget();
                Status = Lang.T("VR 자막이 꺼져 있습니다", "VR 字幕已关闭", "VR captions are off");
                return;
            }
            if (!runtime.Connected)
            {
                if (now - tried < Retry) return;
                tried = now;
                string problem = runtime.Connect();
                if (problem != null)
                {
                    Status = problem;
                    return;
                }
                imageKey = placeKey = null;
                visible = null;
            }
            if (runtime.PollQuit())
            {
                Forget();
                tried = now;
                Status = Lang.T("SteamVR이 종료되었습니다", "SteamVR 已关闭", "SteamVR has closed");
                return;
            }

            bool wrist = settings.VrWristMode;
            uint device = wrist ? runtime.Hand(settings.VrLeftHand) : 0;
            if (device == OpenVr.NoDevice)
            {
                SetVisible(false);
                Status = Lang.T("손 컨트롤러를 찾는 중", "正在查找手柄", "Looking for hand controller");
                return;
            }

            var recent = new List<Translation>();
            for (int i = Math.Max(0, items.Count - 2); i < items.Count; i++) recent.Add(items[i]);
            string key = ImageKey(recent, style);
            if (key != imageKey)
            {
                int width, height;
                byte[] image = Picture(recent, style, out width, out height);
                if (!runtime.SetImage(image, width, height))
                {
                    Status = Lang.T("VR에 그림을 보내지 못했습니다", "无法发送 VR 图像", "Could not send the image to VR");
                    return;
                }
                imageKey = key;
                changed = now;
            }

            VrPlace place = wrist ? settings.VrWrist : settings.VrHead;
            // 오른손은 왼손 위치를 좌우로 뒤집어 씁니다.
            bool mirror = wrist && !settings.VrLeftHand;
            string where = string.Join(",", new object[] { device, wrist, mirror, place.X, place.Y, place.Z,
                place.Pitch, place.Yaw, place.Roll, place.Size });
            if (where != placeKey)
            {
                float meters = (wrist ? WristMeters : HeadMeters) * Math.Max(20, place.Size) / 100f;
                if (!runtime.Place(device, Transform(place, mirror), meters))
                {
                    Status = Lang.T("VR에서 위치를 정하지 못했습니다", "无法设置 VR 位置", "Could not set the VR position");
                    return;
                }
                placeKey = where;
            }

            // 화면 고정은 새 자막이 온 뒤 정한 시간 동안만 보여 시야를 가리지 않습니다.
            bool show = wrist || (recent.Count > 0 && now - changed < TimeSpan.FromSeconds(Math.Max(3, settings.VrSeconds)));
            SetVisible(show);
            Status = show ? Lang.T("VR에 표시 중", "正在 VR 中显示", "Showing in VR") : Lang.T("새 자막을 기다리는 중", "等待新字幕", "Waiting for new captions");
        }

        private void SetVisible(bool show)
        {
            if (visible == show) return;
            if (runtime.Show(show)) visible = show;
        }

        private static string ImageKey(List<Translation> recent, OverlayStyle style)
        {
            var key = new StringBuilder();
            key.Append(style.ShowOriginal).Append(style.TextColor.ToArgb()).Append(style.OriginalColor.ToArgb())
               .Append(style.BackColor.ToArgb()).Append(style.BackgroundOpacity).Append(style.Outline).Append(Lang.Chinese);
            foreach (Translation item in recent)
            {
                if (item.Speaker != null)
                    key.Append('\n').Append(CaptionStore.DisplayName(item.Speaker))
                       .Append(CaptionStore.SpeakerColor(item.Speaker).ToArgb());
                key.Append('\n').Append(item.Original).Append('\t').Append(item.Text);
            }
            return key.ToString();
        }

        /// <summary>자막 그림을 SteamVR 형식(곱하지 않은 RGBA)으로 만들고, 위의 빈 줄은 잘라냅니다.</summary>
        public static byte[] Picture(IList<Translation> recent, OverlayStyle style, out int width, out int height)
        {
            var draw = new OverlayStyle
            {
                ShowOriginal = style.ShowOriginal, FontSize = FontSize, TextColor = style.TextColor,
                OriginalColor = style.OriginalColor, BackColor = style.BackColor,
                BackgroundOpacity = style.BackgroundOpacity, Outline = style.Outline, ClickThrough = true
            };
            int full;
            byte[] pixels = OverlayRenderer.Render(recent, draw, ImageWidth, out full);
            width = ImageWidth;
            int top = 0;
            while (top < full - 1 && RowEmpty(pixels, top)) top++;
            height = full - top;
            var result = new byte[width * height * 4];
            for (int i = 0, source = top * width * 4; i < result.Length; i += 4, source += 4)
            {
                int alpha = pixels[source + 3];
                if (alpha == 0) continue;
                result[i] = (byte)Math.Min(255, pixels[source + 2] * 255 / alpha);
                result[i + 1] = (byte)Math.Min(255, pixels[source + 1] * 255 / alpha);
                result[i + 2] = (byte)Math.Min(255, pixels[source] * 255 / alpha);
                result[i + 3] = (byte)alpha;
            }
            return result;
        }

        private static bool RowEmpty(byte[] pixels, int row)
        {
            int start = row * ImageWidth * 4;
            for (int i = start + 3; i < start + ImageWidth * 4; i += 4)
                if (pixels[i] != 0) return false;
            return true;
        }

        /// <summary>
        /// 장치 기준 3x4 행렬(행 우선). x는 오른쪽, y는 위, z는 몸 쪽이 +입니다.
        /// 회전은 X(기울기), Y(좌우), Z(비틀기) 순서로 적용합니다.
        /// </summary>
        public static float[] Transform(VrPlace place, bool mirror)
        {
            double x = place.Pitch * Math.PI / 180;
            double y = (mirror ? -place.Yaw : place.Yaw) * Math.PI / 180;
            double z = (mirror ? -place.Roll : place.Roll) * Math.PI / 180;
            double cx = Math.Cos(x), sx = Math.Sin(x), cy = Math.Cos(y), sy = Math.Sin(y);
            double cz = Math.Cos(z), sz = Math.Sin(z);
            float side = (mirror ? -place.X : place.X) / 100f;
            return new[]
            {
                (float)(cz * cy), (float)(cz * sy * sx - sz * cx), (float)(cz * sy * cx + sz * sx), side,
                (float)(sz * cy), (float)(sz * sy * sx + cz * cx), (float)(sz * sy * cx - cz * sx), place.Y / 100f,
                (float)(-sy), (float)(cy * sx), (float)(cy * cx), place.Z / 100f
            };
        }

        public void Dispose()
        {
            runtime.Dispose();
        }
    }
}
