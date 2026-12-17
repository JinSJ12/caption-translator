package app.caption

import android.util.Base64
import org.json.JSONObject

/**
 * 호스트가 만들어 공유하는 "참가 코드" 1개: tsnet auth key + 고정 호스트네임 + 앱 비밀번호를
 * 하나로 묶은 문자열(QR로도 그대로 씀)입니다. 참가자는 이 코드 하나만 붙여넣으면 되고,
 * Tailscale 계정을 따로 만들 필요가 없습니다.
 *
 * iOS 세션과 합의한 것과 같은 포맷을 씁니다: {"v":1,"authKey":...,"hostname":...,
 * "password":...} → UTF-8 JSON → base64url(패딩 없음). v는 나중에 포맷이 바뀌어도 두
 * 플랫폼이 서로 호환성을 확인할 수 있게 넣어둔 값입니다.
 */
object ParticipantCode {
    /** 호스트 기기의 Tailscale 호스트네임. iOS와 공유하는 고정값입니다. */
    const val HOSTNAME = "caption-host"
    private const val VERSION = 1
    private const val FLAGS = Base64.URL_SAFE or Base64.NO_PADDING or Base64.NO_WRAP

    data class Payload(val authKey: String, val hostname: String, val password: String)

    fun encode(authKey: String, password: String): String {
        val json = JSONObject()
            .put("v", VERSION)
            .put("authKey", authKey)
            .put("hostname", HOSTNAME)
            .put("password", password)
            .toString()
        return Base64.encodeToString(json.toByteArray(Charsets.UTF_8), FLAGS)
    }

    /** 형식이 잘못됐거나 지원하지 않는 버전(v)이면 null을 돌려줍니다. */
    fun decode(code: String): Payload? = try {
        val bytes = Base64.decode(code.trim(), FLAGS)
        val json = JSONObject(String(bytes, Charsets.UTF_8))
        val authKey = json.optString("authKey")
        val hostname = json.optString("hostname")
        if (json.optInt("v") != VERSION || authKey.isEmpty() || hostname.isEmpty()) {
            null
        } else {
            Payload(authKey, hostname, json.optString("password"))
        }
    } catch (e: Exception) {
        null
    }
}
