using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;

namespace CaptionReceiver
{
    /// <summary>
    /// RTSS 설치 파일을 내려받아 검증하고 실행합니다. 주소와 검증값은 Microsoft의 winget 저장소에
    /// 등록된 Guru3D.RTSS 항목의 것입니다. 검증값이 다르면 실행하지 않습니다.
    /// 설치 과정(사용권 동의, 관리자 권한)은 설치 창에서 사용자가 직접 진행합니다.
    /// </summary>
    public static class RtssInstaller
    {
        public const string Version = "7.3.7";
        public const string Url =
            "https://ftp.nluug.nl/pub/games/PC/guru3d/afterburner/%5BGuru3D%5D-RTSSSetup737Build28314.zip";
        public const string Sha256 = "9b084a8cb3e53ec1a673894d0b66e22b16c9fd8785636b020b2d422f3f2a820e";
        /// <summary>자동 설치가 안 될 때 안내하는 배포 페이지.</summary>
        public const string OfficialPage =
            "https://www.guru3d.com/download/rtss-rivatuner-statistics-server-download/";
        private const long SizeLimit = 100L * 1024 * 1024;

        /// <summary>
        /// 압축 파일을 folder에 받아 검증값을 확인하고, 안의 설치 파일을 꺼내 그 경로를 돌려줍니다.
        /// progress는 0~100(크기를 모르면 부르지 않음). 실패하면 예외.
        /// </summary>
        public static string Download(string url, string sha256, string folder,
            Action<int> progress, CancellationToken cancel)
        {
            // 오래된 .NET 기본값에서도 TLS 1.2로 접속합니다. (0은 Windows 기본값)
            if (ServicePointManager.SecurityProtocol != 0)
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            Directory.CreateDirectory(folder);
            string archive = Path.Combine(folder, "rtss-setup.zip");

            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;
            request.UserAgent = "CaptionReceiver";
            using (cancel.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse())
            using (Stream input = response.GetResponseStream())
            using (var output = new FileStream(archive, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[65536];
                long total = 0;
                int last = -1;
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    total += read;
                    if (total > SizeLimit) throw new IOException(TooLarge);
                    output.Write(buffer, 0, read);
                    if (response.ContentLength > 0 && progress != null)
                    {
                        int percent = (int)Math.Min(100, total * 100 / response.ContentLength);
                        if (percent != last) progress(last = percent);
                    }
                }
            }
            cancel.ThrowIfCancellationRequested();

            if (!string.Equals(Hash(archive), sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(archive);
                throw new InvalidDataException(Lang.T(
                    "내려받은 파일이 공식 파일과 달라 실행하지 않았습니다",
                    "下载的文件与官方文件不一致，未执行",
                    "The downloaded file doesn't match the official file, so it was not run"));
            }

            using (ZipArchive zip = ZipFile.OpenRead(archive))
            {
                ZipArchiveEntry entry = zip.Entries.FirstOrDefault(
                    item => item.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                if (entry == null || entry.Length > SizeLimit)
                    throw new InvalidDataException(Lang.T("설치 파일을 찾지 못했습니다", "未找到安装程序", "Could not find the installer"));
                // 압축 안의 경로는 쓰지 않고 파일 이름만 씁니다.
                string installer = Path.Combine(folder, Path.GetFileName(entry.Name));
                entry.ExtractToFile(installer, true);
                return installer;
            }
        }

        private static string TooLarge
        {
            get { return Lang.T("파일이 예상보다 큽니다", "文件超出预期大小", "The file is larger than expected"); }
        }

        public static string Hash(string file)
        {
            using (FileStream stream = File.OpenRead(file))
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>설치 창을 열고 닫힐 때까지 기다립니다. 성공적으로 실행했으면 null, 아니면 이유.</summary>
        public static string Run(string installer)
        {
            try
            {
                // 실행하는 동안 다른 프로그램이 파일을 바꾸지 못하게 잡아 둡니다.
                using (new FileStream(installer, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var info = new ProcessStartInfo(installer)
                    {
                        UseShellExecute = true,
                        WorkingDirectory = Path.GetDirectoryName(installer)
                    };
                    using (Process process = Process.Start(info))
                    {
                        if (process != null) process.WaitForExit();
                    }
                }
                return null;
            }
            catch (Win32Exception error)
            {
                return error.NativeErrorCode == 1223
                    ? Lang.T("관리자 권한 확인이 취소되었습니다", "已取消管理员权限确认", "The administrator permission prompt was cancelled")
                    : Lang.T("설치 파일을 실행하지 못했습니다: ", "无法运行安装程序：", "Could not run the installer: ") + error.Message;
            }
        }

        public static string NewFolder()
        {
            return Path.Combine(Path.GetTempPath(), "CaptionReceiver-setup-" + Guid.NewGuid().ToString("N"));
        }

        public static void Remove(string folder)
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
