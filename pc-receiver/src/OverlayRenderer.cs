using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CaptionReceiver
{
    /// <summary>오버레이의 모양 설정.</summary>
    public class OverlayStyle
    {
        public bool ShowOriginal;
        public int FontSize = 26;
        public Color TextColor = Color.White;
        public Color OriginalColor = Color.Silver;
        public Color BackColor = Color.Black;
        public int BackgroundOpacity = 60; // 0(투명) ~ 100(불투명)
        public bool Outline = true;
        public bool ClickThrough;
        public bool KeepOnTop = true;
    }

    /// <summary>
    /// 자막을 픽셀마다 투명도가 있는 그림으로 만듭니다. 배경만 투명하게 하고 글자는 선명하게 남깁니다.
    /// 결과는 미리 곱한(premultiplied) BGRA 바이트입니다.
    /// </summary>
    public static class OverlayRenderer
    {
        private const int Pad = 14;
        private const int Side = 16;
        private const TextFormatFlags Flags =
            TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;

        private const int BlockGap = 6;
        private const int LatestLines = 2; // 최신 번역이 차지하는 최대 줄 수

        private class Line
        {
            public string Text;
            public float Size;
            public Color Color;
            public int Alpha;
            public bool Bold;
            public string Lang = "ko"; // 이 줄의 언어 코드("ko"/"zh"/"en") — 글꼴을 고르는 데 씁니다.
            /// <summary>글꼴을 번역문 언어(Lang)가 아니라 화면 언어로 고르고 싶을 때만 둡니다
            /// (예: "번역을 기다리는 중" 안내문 — 영어 화면에서 한글·중문 글꼴로 영어를 그리면
            /// 또렷하지 않습니다).</summary>
            public UiLang? UiFont;
            public int Gap;
            public int MaxLines = 1;
        }

        /// <summary>
        /// 오버레이 높이. 글의 길이와 상관없이 설정(글자 크기, 원문 보기)으로만 정해져,
        /// 자막이 바뀌어도 창이 커졌다 작아졌다 하지 않습니다.
        /// </summary>
        public static int FixedHeight(OverlayStyle style)
        {
            float latest = style.FontSize;
            float previous = latest * 0.65f;
            int height = Pad * 2 + BlockGap;
            height += LineHeight(previous * 0.55f, true) + LineHeight(previous, true);
            height += LineHeight(latest * 0.55f, true) + LineHeight(latest, true) * LatestLines;
            if (style.ShowOriginal) height += LineHeight(latest * 0.72f, false);
            return height;
        }

        /// <summary>한국어·중국어·영어 글꼴 중 더 큰 쪽의 한 줄 높이(어느 언어가 와도 자리가
        /// 모자라지 않게). 언어를 더 추가하면 이 배열에만 더하면 됩니다.</summary>
        private static readonly string[] AllLangs = { "ko", "zh", "en" };

        private static int LineHeight(float size, bool bold)
        {
            FontStyle weight = bold ? FontStyle.Bold : FontStyle.Regular;
            int tallest = 0;
            foreach (string lang in AllLangs)
                using (var font = new Font(CaptionStore.FontName(lang), size, weight))
                    tallest = Math.Max(tallest, font.Height);
            return tallest + 2;
        }

        public static byte[] Render(IList<Translation> recent, OverlayStyle style, int width, out int height)
        {
            List<Line> lines = Layout(recent, style);
            var heights = new int[lines.Count];
            int textWidth = Math.Max(100, width - Side * 2);
            height = FixedHeight(style);
            int used = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                heights[i] = Fit(lines[i], textWidth);
                used += heights[i] + lines[i].Gap;
            }

            var canvas = new byte[width * height * 4];
            int backAlpha = Math.Max(0, Math.Min(100, style.BackgroundOpacity)) * 255 / 100;
            // 완전히 투명한 곳은 마우스가 통과하므로, 끌어서 옮길 수 있게 아주 옅게 남깁니다.
            if (!style.ClickThrough) backAlpha = Math.Max(1, backAlpha);

            // 아래에 붙여 그려, 최신 자막의 위치가 크게 흔들리지 않게 합니다.
            int y = Math.Max(Pad, height - Pad - used);
            // 배경은 글자가 있는 높이만 칠하고, 그 위의 남는 곳은 완전히 비웁니다.
            int backTop = Math.Max(0, y - Pad);
            for (int i = backTop * width * 4; i < canvas.Length; i += 4) Blend(canvas, i, style.BackColor, backAlpha);
            for (int i = 0; i < lines.Count; i++)
            {
                DrawLine(canvas, width, height, lines[i], y, textWidth, heights[i], style.Outline);
                y += heights[i] + lines[i].Gap;
            }
            return canvas;
        }

        private static List<Line> Layout(IList<Translation> recent, OverlayStyle style)
        {
            var lines = new List<Line>();
            float size = style.FontSize;
            if (recent.Count == 0)
            {
                lines.Add(new Line
                {
                    Text = Lang.T("번역을 기다리는 중", "正在等待翻译", "Waiting for translation"), UiFont = Lang.Mode,
                    Size = size * 0.6f, Color = style.TextColor, Alpha = 170
                });
                return lines;
            }
            for (int i = 0; i < recent.Count; i++)
            {
                Translation item = recent[i];
                bool latest = i == recent.Count - 1;
                float itemSize = latest ? size : size * 0.65f;
                if (item.Speaker != null)
                    lines.Add(new Line
                    {
                        Text = CaptionStore.DisplayName(item.Speaker), Size = itemSize * 0.55f, Bold = true,
                        Color = CaptionStore.SpeakerColor(item.Speaker), Alpha = 255
                    });
                if (style.ShowOriginal && latest)
                    lines.Add(new Line
                    {
                        Text = item.Original, Size = itemSize * 0.72f, Color = style.OriginalColor,
                        Alpha = 255, Lang = item.SourceLang ?? "ko"
                    });
                lines.Add(new Line
                {
                    Text = item.Text, Size = itemSize, Bold = true, Color = style.TextColor,
                    Alpha = latest ? 255 : 160, Lang = item.TargetLang ?? "ko", Gap = latest ? 0 : BlockGap,
                    MaxLines = latest ? LatestLines : 1
                });
            }
            return lines;
        }

        /// <summary>
        /// 정해진 줄 수에 맞춥니다. 길면 글자를 조금씩 줄이고, 그래도 넘치면 끝을 …로 자릅니다.
        /// 차지할 높이를 돌려줍니다.
        /// </summary>
        private static int Fit(Line line, int textWidth)
        {
            int limit = LineHeight(line.Size, line.Bold) * line.MaxLines;
            float smallest = line.Size * 0.65f;
            while (true)
            {
                int needed;
                using (Font font = MakeFont(line))
                    needed = TextRenderer.MeasureText(line.Text, font, new Size(textWidth, 4000), Flags).Height;
                if (needed <= limit) return needed;
                if (line.MaxLines == 1 || line.Size <= smallest) return limit;
                line.Size = Math.Max(smallest, line.Size * 0.9f);
            }
        }

        private static Font MakeFont(Line line)
        {
            string name = line.UiFont.HasValue ? CaptionStore.FontName(line.UiFont.Value) : CaptionStore.FontName(line.Lang);
            return new Font(name, line.Size, line.Bold ? FontStyle.Bold : FontStyle.Regular);
        }

        private static void DrawLine(byte[] canvas, int width, int height, Line line, int top,
            int textWidth, int textHeight, bool outline)
        {
            int radius = outline ? Math.Max(1, (int)Math.Round(line.Size / 14f)) : 0;
            byte[] mask = TextMask(line, width, textHeight + radius * 2, radius, textWidth, textHeight);
            int maskHeight = textHeight + radius * 2;
            byte[] edge = radius > 0 ? Dilate(mask, width, maskHeight, radius) : null;
            // 테두리는 글자색이 어두우면 흰색, 밝으면 검은색으로 합니다.
            Color edgeColor = line.Color.GetBrightness() < 0.35f ? Color.White : Color.Black;

            for (int row = 0; row < maskHeight; row++)
            {
                int y = top - radius + row;
                if (y < 0 || y >= height) continue;
                for (int x = 0; x < width; x++)
                {
                    int source = row * width + x;
                    int target = (y * width + x) * 4;
                    if (edge != null && edge[source] > 0)
                    {
                        // 가는 글자는 테두리를 옅게 해야 획이 뭉개지지 않습니다.
                        int strength = line.Bold ? line.Alpha : line.Alpha * 6 / 10;
                        Blend(canvas, target, edgeColor, edge[source] * strength / 255);
                    }
                    if (mask[source] > 0)
                        Blend(canvas, target, line.Color, mask[source] * line.Alpha / 255);
                }
            }
        }

        /// <summary>검은 바탕에 흰 글자를 그려, 각 점이 글자에 얼마나 덮이는지 구합니다.
        /// Windows의 글꼴 대체를 그대로 쓸 수 있습니다.</summary>
        private static byte[] TextMask(Line line, int width, int maskHeight, int radius, int textWidth, int textHeight)
        {
            using (var bitmap = new Bitmap(width, maskHeight, PixelFormat.Format32bppRgb))
            {
                using (Graphics graphics = Graphics.FromImage(bitmap))
                using (Font font = MakeFont(line))
                {
                    graphics.Clear(Color.Black);
                    TextRenderer.DrawText(graphics, line.Text, font,
                        new Rectangle(Side, radius, textWidth, textHeight),
                        Color.White, Color.Black,
                        // TextBoxControl: 반쯤 잘린 줄은 그리지 않습니다.
                        Flags | TextFormatFlags.EndEllipsis | TextFormatFlags.TextBoxControl);
                }
                var pixels = new byte[width * maskHeight * 4];
                BitmapData data = bitmap.LockBits(new Rectangle(0, 0, width, maskHeight),
                    ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                bitmap.UnlockBits(data);

                var mask = new byte[width * maskHeight];
                for (int i = 0; i < mask.Length; i++)
                    mask[i] = (byte)((pixels[i * 4] + pixels[i * 4 + 1] + pixels[i * 4 + 2]) / 3);
                return mask;
            }
        }

        private static byte[] Dilate(byte[] mask, int width, int height, int radius)
        {
            var result = new byte[mask.Length];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    byte value = mask[y * width + x];
                    if (value == 0) continue;
                    for (int dy = -radius; dy <= radius; dy++)
                    {
                        int ny = y + dy;
                        if (ny < 0 || ny >= height) continue;
                        for (int dx = -radius; dx <= radius; dx++)
                        {
                            int nx = x + dx;
                            if (nx < 0 || nx >= width || dx * dx + dy * dy > radius * radius + 1) continue;
                            int index = ny * width + nx;
                            if (result[index] < value) result[index] = value;
                        }
                    }
                }
            }
            return result;
        }

        /// <summary>미리 곱한 BGRA 점 위에 색을 겹칩니다.</summary>
        private static void Blend(byte[] canvas, int index, Color color, int alpha)
        {
            int rest = 255 - alpha;
            canvas[index] = (byte)((color.B * alpha + canvas[index] * rest + 127) / 255);
            canvas[index + 1] = (byte)((color.G * alpha + canvas[index + 1] * rest + 127) / 255);
            canvas[index + 2] = (byte)((color.R * alpha + canvas[index + 2] * rest + 127) / 255);
            canvas[index + 3] = (byte)(alpha + (canvas[index + 3] * rest + 127) / 255);
        }
    }
}
