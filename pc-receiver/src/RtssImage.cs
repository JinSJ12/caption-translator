using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace CaptionReceiver
{
    /// <summary>
    /// RTSS의 내장 글꼴은 한글·중국어를 그리지 못하므로, 자막을 Windows 글꼴로 그림(PNG)으로 만들고
    /// RTSS의 그림 표시 명령(&lt;LI&gt; 불러오기, &lt;I&gt; 보여주기)으로 보냅니다.
    /// </summary>
    public class RtssImage
    {
        private const int Width = 1024;
        private const int Keep = 4; // RTSS가 아직 읽는 중일 수 있어 최근 그림 몇 장은 남깁니다.

        private readonly string folder;
        private readonly Queue<string> files = new Queue<string>();
        private string lastKey;
        private string lastTags;
        private int number;

        public RtssImage() : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CaptionReceiver", "rtss"))
        {
        }

        public RtssImage(string folder)
        {
            this.folder = folder;
        }

        /// <summary>마지막으로 만든 그림 파일. 시험과 안내에 씁니다.</summary>
        public string LastFile { get; private set; }

        /// <summary>마지막 그림이 RTSS 화면에서 차지하는 크기(확대 배율을 곱하기 전).</summary>
        public Size DisplaySize { get; private set; }

        /// <summary>
        /// 자막을 보여주는 RTSS 명령을 돌려줍니다. 내용이나 모양이 바뀌었을 때만 그림을 새로 만듭니다.
        /// scalePercent는 RTSS 화면에서의 크기입니다(RTSS 확대 배율이 곱해집니다).
        /// </summary>
        public string Tags(IList<Translation> visible, OverlayStyle style, int scalePercent)
        {
            var recent = new List<Translation>();
            for (int i = Math.Max(0, visible.Count - 2); i < visible.Count; i++) recent.Add(visible[i]);

            string key = Key(recent, style, scalePercent);
            if (key == lastKey && LastFile != null && File.Exists(LastFile)) return lastTags;

            var drawStyle = new OverlayStyle
            {
                ShowOriginal = style.ShowOriginal,
                FontSize = style.FontSize,
                TextColor = style.TextColor,
                OriginalColor = style.OriginalColor,
                BackColor = style.BackColor,
                BackgroundOpacity = style.BackgroundOpacity,
                Outline = style.Outline,
                ClickThrough = true // 배경 0%를 완전히 투명하게
            };
            int height;
            byte[] pixels = OverlayRenderer.Render(recent, drawStyle, Width, out height);
            // 게임의 그래픽 방식에 상관없이 읽히도록 2의 거듭제곱 크기로 만듭니다.
            int canvas = 128;
            while (canvas < height) canvas *= 2;

            if (number == 0) RemoveOldFiles();
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, string.Format("caption-{0}-{1}.png",
                DateTime.Now.Ticks.ToString("x"), ++number));
            using (var bitmap = new Bitmap(Width, canvas, PixelFormat.Format32bppPArgb))
            {
                BitmapData data = bitmap.LockBits(new Rectangle(0, 0, Width, height),
                    ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                for (int row = 0; row < height; row++)
                    Marshal.Copy(pixels, row * Width * 4, IntPtr.Add(data.Scan0, row * data.Stride), Width * 4);
                bitmap.UnlockBits(data);
                bitmap.Save(path, ImageFormat.Png);
            }

            files.Enqueue(path);
            while (files.Count > Keep) TryDelete(files.Dequeue());

            LastFile = path;
            lastKey = key;
            DisplaySize = new Size(Width * scalePercent / 100, height * scalePercent / 100);
            // <I=보일 너비, 보일 높이, 원본 x, 원본 y, 원본 너비, 원본 높이>
            lastTags = string.Format(CultureInfo.InvariantCulture, "<LI=\"{0}\"><I={1},{2},0,0,{3},{4}>",
                path, DisplaySize.Width, DisplaySize.Height, Width, height);
            return lastTags;
        }

        private static string Key(List<Translation> recent, OverlayStyle style, int scale)
        {
            var key = new StringBuilder();
            key.Append(scale).Append('|').Append(style.ShowOriginal).Append(style.FontSize).Append('|')
               .Append(style.TextColor.ToArgb()).Append(',').Append(style.OriginalColor.ToArgb()).Append(',')
               .Append(style.BackColor.ToArgb()).Append(',').Append(style.BackgroundOpacity).Append(style.Outline);
            foreach (Translation item in recent)
            {
                // 사용자 표시 이름이나 색을 바꾸면 그림도 다시 만듭니다.
                if (item.Speaker != null)
                    key.Append('\n').Append(CaptionStore.DisplayName(item.Speaker))
                       .Append(CaptionStore.SpeakerColor(item.Speaker).ToArgb());
                key.Append('\n').Append(item.Speaker).Append('\t').Append(item.Original).Append('\t').Append(item.Text);
            }
            return key.ToString();
        }

        private void RemoveOldFiles()
        {
            if (!Directory.Exists(folder)) return;
            foreach (string file in Directory.GetFiles(folder, "caption-*.png")) TryDelete(file);
        }

        private static void TryDelete(string file)
        {
            try { File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
