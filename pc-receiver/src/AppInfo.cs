namespace CaptionReceiver
{
    /// <summary>이 앱 자신의 버전. 새 버전을 낼 때마다 올립니다 (dist의 파일 이름과 맞춥니다).</summary>
    public static class AppInfo
    {
        public const string Version = "98";

        /// <summary>화면에 보여줄 글자("0.23" 형식). 번호 비교에는 Version(정수)을 그대로 씁니다.</summary>
        public static string Display(string version)
        {
            return "0." + version;
        }

        public static string CurrentDisplay
        {
            get { return Display(Version); }
        }

        /// <summary>value가 지금 버전보다 큰 숫자인지. 형식이 틀리면 false(새 버전 아님으로 봄).</summary>
        public static bool IsNewer(string value)
        {
            int current, other;
            return int.TryParse(Version, out current) && int.TryParse(value, out other) && other > current;
        }
    }
}
