using System;
using System.Collections.Generic;

namespace CaptionReceiverVrDash
{
    /// <summary>
    /// 메인 앱(LocalControlServer)이 돌려준 상태를 담아 두는 그릇. 파일을 직접 읽고 쓰지 않고,
    /// 모든 값은 LocalControlClient를 거쳐 메인 앱이 실제로 적용/저장합니다.
    /// </summary>
    public class Settings
    {
        public int? OverlayCenterX;
        public int? OverlayBottom;
        public int FontSize = 26;
        public string VoiceLanguage = "ko";
        public bool ShowOriginal;
        public bool SendVrcChatbox;
        public bool VrOn;
        public string MyLanguage = "ko";
        public bool MicOn;
        public bool MicBroadcastAll;

        public static Settings FromDict(IDictionary<string, object> data)
        {
            var settings = new Settings();
            if (data == null) return settings;
            settings.OverlayCenterX = NullableIntOf(data, "overlayCenterX");
            settings.OverlayBottom = NullableIntOf(data, "overlayBottom");
            settings.FontSize = IntOf(data, "fontSize", 26);
            settings.VoiceLanguage = StringOf(data, "voiceLanguage") ?? "ko";
            settings.ShowOriginal = BoolOf(data, "showOriginal");
            settings.SendVrcChatbox = BoolOf(data, "sendVrcChatbox");
            settings.VrOn = BoolOf(data, "vrOn");
            settings.MyLanguage = StringOf(data, "myLanguage") ?? "ko";
            settings.MicOn = BoolOf(data, "micOn");
            settings.MicBroadcastAll = BoolOf(data, "micBroadcastAll");
            return settings;
        }

        private static int IntOf(IDictionary<string, object> data, string key, int fallback)
        {
            object value;
            if (!data.TryGetValue(key, out value) || value == null) return fallback;
            try { return Convert.ToInt32(value); } catch (Exception) { return fallback; }
        }

        private static int? NullableIntOf(IDictionary<string, object> data, string key)
        {
            object value;
            if (!data.TryGetValue(key, out value) || value == null) return null;
            try { return Convert.ToInt32(value); } catch (Exception) { return null; }
        }

        private static string StringOf(IDictionary<string, object> data, string key)
        {
            object value;
            return data.TryGetValue(key, out value) ? value as string : null;
        }

        private static bool BoolOf(IDictionary<string, object> data, string key)
        {
            object value;
            return data.TryGetValue(key, out value) && value is bool && (bool)value;
        }
    }
}
