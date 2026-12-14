using System.Globalization;

namespace CaptionReceiver
{
    public enum UiLang { Ko, Zh, En }

    /// <summary>화면 언어(한국어/중국어 간체/영어). 글은 쓰는 자리에 언어별로 적습니다.
    /// 아직 영어 글을 안 넣은 자리는(드물게 쓰이는 안내문 등) 영어 모드에서도 한국어로 보입니다 —
    /// 빈 화면보다는 낫기 때문입니다.</summary>
    public static class Lang
    {
        public static UiLang Mode;

        /// <summary>예전 코드와의 호환용. 중국어 모드인지만 봅니다.</summary>
        public static bool Chinese { get { return Mode == UiLang.Zh; } }

        public static string T(string korean, string chinese)
        {
            return Mode == UiLang.Zh ? chinese : korean;
        }

        /// <summary>영어 글이 있으면 그걸, 없으면(아직 안 넣은 자리) 한국어로 대신 보여줍니다.</summary>
        public static string T(string korean, string chinese, string english)
        {
            if (Mode == UiLang.En) return english ?? korean;
            return Mode == UiLang.Zh ? chinese : korean;
        }

        /// <summary>설정값 "ko"/"zh"/"en", 그 밖에는 Windows 표시 언어를 따릅니다.</summary>
        public static void Use(string setting)
        {
            if (setting == "ko") Mode = UiLang.Ko;
            else if (setting == "zh") Mode = UiLang.Zh;
            else if (setting == "en") Mode = UiLang.En;
            else
            {
                string culture = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
                Mode = culture == "zh" ? UiLang.Zh : (culture == "ko" ? UiLang.Ko : UiLang.En);
            }
        }

        /// <summary>헤더의 언어 버튼을 누르면 한→中→EN→한 순으로 돌립니다.</summary>
        public static string Next(string current)
        {
            if (current == "ko") return "zh";
            if (current == "zh") return "en";
            return "ko";
        }

        public static string Setting
        {
            get { return Mode == UiLang.Zh ? "zh" : (Mode == UiLang.En ? "en" : "ko"); }
        }
    }
}
