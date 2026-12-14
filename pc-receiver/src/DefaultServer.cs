namespace CaptionReceiver
{
    /// <summary>
    /// 앱에 넣어 둘 서버 주소. 비워 두면 첫 실행 시 사용자가 직접 서버 주소를 입력합니다.
    /// 본인만 쓰는 빌드라면 여기에 서버 주소를 넣어 두면 비밀번호만 입력하면 됩니다.
    /// 공개 배포용 빌드에는 절대 실제 서버 주소를 넣지 마세요(실행 파일에 그대로 남습니다).
    /// </summary>
    public static class DefaultServer
    {
        public const string Address = "";
    }
}
