package app.caption

import android.os.Handler
import android.os.Looper
import org.java_websocket.WebSocket
import org.java_websocket.handshake.ClientHandshake
import org.java_websocket.server.WebSocketServer
import org.json.JSONObject
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.util.Collections

/**
 * 이 기기를 "호스트(서버)"로 만듭니다. iOS HostServer와 같은 WebSocket 프로토콜을 쓰므로,
 * PC 수신 앱과 iOS/다른 안드로이드 참가자가 그대로 접속할 수 있습니다.
 * 비밀번호는 접속 때 HTTP 헤더 X-App-Password로 확인합니다(iOS/서버 쪽과 동일한 방식).
 */
class HostServer(
    private val onSpeech: (text: String, speaker: String) -> Unit,
    private val onStatusChanged: () -> Unit,
) {
    var isRunning = false
        private set
    var connectedCount = 0
        private set
    var lastError: String? = null
        private set

    private val main = Handler(Looper.getMainLooper())
    private var server: Server? = null
    private var password = ""

    // 연결별 최근 1초 안의 speech 전송 시각. 한 참가자가 너무 자주 보내는 것을 막습니다.
    private val speechTimestamps = mutableMapOf<WebSocket, MutableList<Long>>()
    private val maxSpeechLength = 300
    private val maxSpeechPerSecond = 3

    fun start(port: Int = 8765, password: String) {
        stop()
        this.password = password
        val instance = Server(port)
        try {
            instance.isReuseAddr = true
            instance.start()
            server = instance
            isRunning = true
            lastError = null
        } catch (e: Exception) {
            lastError = "서버를 시작하지 못했습니다: ${e.message}"
            isRunning = false
        }
    }

    fun stop() {
        try {
            server?.stop(0)
        } catch (e: Exception) {
            // 이미 멈춘 서버를 또 멈추려 할 때 등은 무시합니다.
        }
        server = null
        speechTimestamps.clear()
        connectedCount = 0
        isRunning = false
    }

    /** 번역이 끝난 문장을 모든 참가자에게 보냅니다. CaptionClient가 받는 "translation" 메시지와 같은 모양입니다. */
    fun broadcast(original: String, translated: String, speaker: String?, direction: String) {
        val instance = server ?: return
        if (!isRunning) return
        val connections = instance.connections
        if (connections.isEmpty()) return
        val message = JSONObject()
            .put("type", "translation")
            .put("original", original)
            .put("text", translated)
            .put("speaker", speaker ?: JSONObject.NULL)
            .put("direction", direction)
        val json = message.toString()
        connections.forEach { it.send(json) }
    }

    /** 참가자가 보낸 메시지를 처리합니다. {"type":"speech",...}만 다루고, 그 밖의 타입은 무시합니다. */
    private fun handleIncoming(json: String, conn: WebSocket) {
        val message = try {
            JSONObject(json)
        } catch (e: org.json.JSONException) {
            return
        }
        if (message.optString("type") != "speech") return

        val text = message.optString("text", "").trim()
        if (text.isEmpty() || text.length > maxSpeechLength) return
        if (isRateLimited(conn)) return

        val speaker = message.optString("speaker", "").trim()
        onSpeech(text, speaker.ifEmpty { "참가자" })
    }

    /** 이 연결이 최근 1초 안에 maxSpeechPerSecond건을 넘게 보냈으면 true. */
    private fun isRateLimited(conn: WebSocket): Boolean {
        val now = System.currentTimeMillis()
        val timestamps = speechTimestamps.getOrPut(conn) { mutableListOf() }
        timestamps.removeAll { now - it > 1_000 }
        if (timestamps.size >= maxSpeechPerSecond) return true
        timestamps.add(now)
        return false
    }

    companion object {
        /** 기기가 와이파이에 연결돼 있을 때, 다른 사람에게 알려줄 수 있는 로컬 IP 주소. */
        fun localWiFiAddress(): String? = try {
            Collections.list(NetworkInterface.getNetworkInterfaces())
                .filter { it.isUp && !it.isLoopback && !it.isVirtual }
                .flatMap { Collections.list(it.inetAddresses) }
                .firstOrNull { address ->
                    !address.isLoopbackAddress && (address.hostAddress?.contains(':') == false)
                }
                ?.hostAddress
        } catch (e: Exception) {
            null
        }
    }

    private inner class Server(port: Int) : WebSocketServer(InetSocketAddress(port)) {
        override fun onStart() {
            // 요구되는 콜백이지만 이 쪽에서는 할 일이 없습니다.
        }

        override fun onOpen(conn: WebSocket, handshake: ClientHandshake) {
            if (password.isNotEmpty() && handshake.getFieldValue("X-App-Password") != password) {
                conn.close(4001, "비밀번호가 올바르지 않습니다")
                return
            }
            main.post {
                connectedCount = connections.size
                onStatusChanged()
            }
            conn.send(JSONObject().put("type", "hello").toString())
        }

        override fun onClose(conn: WebSocket, code: Int, reason: String?, remote: Boolean) {
            main.post {
                speechTimestamps.remove(conn)
                connectedCount = connections.size
                onStatusChanged()
            }
        }

        override fun onMessage(conn: WebSocket, message: String) {
            main.post { handleIncoming(message, conn) }
        }

        override fun onError(conn: WebSocket?, ex: Exception) {
            main.post { lastError = ex.message }
        }
    }
}
