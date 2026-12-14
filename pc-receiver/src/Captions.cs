using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace CaptionReceiver
{
    /// <summary>받은 번역 한 건.</summary>
    public class Translation
    {
        public string Id;
        public string Speaker;
        public string Original;
        public string Text;
        public string SourceLang; // 원문이 어느 언어로 말해졌는지: "ko"/"zh"/"en" (모르면 null)
        public string TargetLang; // 이 번역문이 어느 언어로 쓰였는지: "ko"/"zh"/"en"
        public DateTime ReceivedAt;
    }

    /// <summary>한 사용자를 이 PC에서 어떻게 보여줄지. Color가 0이면 자동 색.</summary>
    public class SpeakerStyle
    {
        public string Name { get; set; }  // 서버에서 받는 닉네임
        public string Alias { get; set; } // 보여줄 이름
        public int Color { get; set; }
    }

    /// <summary>최근 번역 목록. 같은 문장이 다시 오면 새로 쌓지 않고 바꿉니다.</summary>
    public class CaptionStore
    {
        private const int Limit = 100;
        // 아이폰과 태블릿이 같은 문장을 각각 보내면 id가 다르므로, 이 시간 안의 같은 원문은 하나로 봅니다.
        private static readonly TimeSpan DuplicateWindow = TimeSpan.FromSeconds(8);

        private readonly List<Translation> items = new List<Translation>();

        public IList<Translation> Items { get { return items; } }

        public void Add(Translation incoming)
        {
            Translation existing = items.LastOrDefault(item =>
                incoming.Id.Length > 0 && item.Id == incoming.Id);

            if (existing == null)
            {
                // 같은 발화라도 언어가 셋이라 번역이 여러 개(예: 중국어용 하나, 영어용 하나) 따로
                // 옵니다. TargetLang까지 맞아야 "같은 번역"이고, 다르면 별개 항목으로 둬야 합니다
                // — 안 그러면 나중에 도착한 다른 언어 번역이 먼저 것의 자리를 덮어써서, 방향
                // 표시와 실제 글자가 어긋나 보이게 됩니다.
                existing = items.LastOrDefault(item =>
                    item.Original == incoming.Original &&
                    item.Speaker == incoming.Speaker &&
                    item.TargetLang == incoming.TargetLang &&
                    incoming.ReceivedAt - item.ReceivedAt < DuplicateWindow);
            }

            if (existing != null)
            {
                // 의역이 늦게 도착한 경우: 자리는 그대로 두고 번역문만 바꿉니다.
                existing.Text = incoming.Text;
                return;
            }

            items.Add(incoming);
            if (items.Count > Limit) items.RemoveRange(0, items.Count - Limit);
        }

        public void Clear()
        {
            items.Clear();
        }

        /// <summary>
        /// 보여줄 번역. myLanguageOnly면 myLanguageCode("ko"/"zh"/"en")로 번역된 것만 남깁니다.
        /// 이 값은 화면 언어(버튼 글자)가 아니라 "내가 읽고 싶은 번역 언어" 설정에서 옵니다 — 둘은
        /// 다를 수 있습니다(예: 영어 버튼 글을 쓰지만 중국어 번역을 읽고 싶은 사람).
        /// </summary>
        public List<Translation> Visible(bool myLanguageOnly, string myLanguageCode)
        {
            return items.Where(item => !myLanguageOnly || item.TargetLang == myLanguageCode).ToList();
        }

        /// <summary>이 PC에서 정한 사용자별 표시 이름과 색. 설정의 목록을 그대로 씁니다.</summary>
        public static List<SpeakerStyle> Styles = new List<SpeakerStyle>();

        public static SpeakerStyle StyleOf(string speaker)
        {
            return Styles.FirstOrDefault(style => style.Name == speaker);
        }

        /// <summary>화면에 보여줄 이름. 따로 정하지 않았으면 받은 이름.</summary>
        public static string DisplayName(string speaker)
        {
            SpeakerStyle style = StyleOf(speaker);
            return style == null || string.IsNullOrEmpty(style.Alias) ? speaker : style.Alias;
        }

        /// <summary>정한 색이 있으면 그 색, 없으면 같은 사람은 항상 같은 색(이름을 해시해 색상환에서
        /// 고르게 고름 - 디스코드 사용자 이름이 몇 명이든 서로 다른 색이 나와, 오버레이나 번역
        /// 기록에서 누가 이어서 말했는지 이름을 안 읽어도 한눈에 구분됩니다).</summary>
        public static Color SpeakerColor(string speaker)
        {
            SpeakerStyle style = StyleOf(speaker);
            if (style != null && style.Color != 0) return Color.FromArgb(style.Color);
            int hash = 0;
            unchecked { foreach (char c in speaker) hash = hash * 31 + c; }
            double hue = (uint)hash % 360;
            return FromHsl(hue, 0.62, 0.60); // 어두운 배경에서도 또렷하게 보이는 채도·명도로 고정
        }

        private static Color FromHsl(double h, double s, double l)
        {
            double c = (1 - Math.Abs(2 * l - 1)) * s;
            double x = c * (1 - Math.Abs(h / 60.0 % 2 - 1));
            double m = l - c / 2;
            double r1, g1, b1;
            if (h < 60) { r1 = c; g1 = x; b1 = 0; }
            else if (h < 120) { r1 = x; g1 = c; b1 = 0; }
            else if (h < 180) { r1 = 0; g1 = c; b1 = x; }
            else if (h < 240) { r1 = 0; g1 = x; b1 = c; }
            else if (h < 300) { r1 = x; g1 = 0; b1 = c; }
            else { r1 = c; g1 = 0; b1 = x; }
            return Color.FromArgb(
                (int)Math.Round((r1 + m) * 255), (int)Math.Round((g1 + m) * 255), (int)Math.Round((b1 + m) * 255));
        }

        public static string FontName(bool chinese)
        {
            return chinese ? "Microsoft YaHei UI" : "Malgun Gothic";
        }

        /// <summary>번역 콘텐츠(원문/번역문)의 언어 코드("ko"/"zh"/"en")로 고르는 글꼴. 화면
        /// 언어(UiLang, 메뉴·버튼용)와는 다른 얘기입니다 — 아래 FontName(UiLang) 참고.</summary>
        public static string FontName(string lang)
        {
            if (lang == "zh") return "Microsoft YaHei UI";
            if (lang == "en") return "Segoe UI";
            return "Malgun Gothic";
        }

        /// <summary>앱 자신의 메뉴·버튼 글꼴. 영어 화면에서는 한글/중문 글꼴보다 더 또렷한
        /// Segoe UI를 씁니다(번역 자막 자체의 글꼴과는 다른 얘기입니다).</summary>
        public static string FontName(UiLang mode)
        {
            if (mode == UiLang.En) return "Segoe UI";
            return FontName(mode == UiLang.Zh);
        }
    }
}
