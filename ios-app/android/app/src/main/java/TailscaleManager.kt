package app.caption

import android.content.Context
import go.Seq
import tsnetbridge.Tsnetbridge

/**
 * Tailscale(tsnet userspace 모드) 접속을 감싸는 얇은 래퍼. `VpnService`도 시스템 VPN 동의
 * 다이얼로그도 쓰지 않습니다 — Go 브리지(`tsnet-bridge/`)가 앱 프로세스 안에서 평범한 로컬
 * TCP 포트 포워딩만 합니다(`HostServer.kt`/`CaptionClient.kt`는 그대로 `127.0.0.1`의
 * 어떤 포트와 통신할 뿐, 이 클래스의 존재를 몰라도 됩니다).
 *
 * CI가 생성한 `Tsnet.aar`를 직접 열어 확인한 실제 API에 맞춘 것이라(
 * `tsnetbridge.Tsnetbridge`의 정적 메서드), 추측으로 쓴 코드가 아닙니다. gomobile은 Go의
 * `int`를 Java `long`으로, `(T, error)` 반환을 "성공하면 T, 실패하면 Exception을 던지는"
 * 메서드로 바꿔서 노출합니다 — 아래 메서드들의 시그니처가 그 결과입니다.
 */
object TailscaleManager {
    private var contextSet = false

    /** Tailscale 관련 기능을 처음 쓰기 전에 한 번 호출합니다(여러 번 불러도 안전). */
    fun init(context: Context) {
        if (contextSet) return
        Seq.setContext(context.applicationContext)
        contextSet = true
    }

    val isRunning: Boolean
        get() = Tsnetbridge.isRunning()

    /**
     * authKey로 테일넷에 조인합니다(이미 조인돼 있으면 아무 일도 안 함). hostname은 이
     * 기기가 테일넷에 알릴 이름 — 호스트 기기는 고정값 [ParticipantCode.HOSTNAME], 참가자는
     * 빈 문자열(Tailscale이 기본값을 고름)을 넘깁니다. stateDir은 앱 전용의 쓰기 가능한
     * 디렉터리로, tsnet이 신원을 저장해 앱을 다시 켤 때마다 재인증하지 않게 합니다.
     * 성공하면 null, 실패하면 사용자에게 보여줄 오류 메시지를 돌려줍니다.
     */
    fun start(authKey: String, hostname: String, stateDir: String): String? = try {
        Tsnetbridge.start(authKey, hostname, stateDir)
        null
    } catch (e: Exception) {
        e.message ?: "Tailscale 조인 실패"
    }

    fun stop() {
        try {
            Tsnetbridge.stop()
        } catch (e: Exception) {
            // Stop()은 Go 쪽에서 error를 안 돌려주지만, 혹시 모를 런타임 예외까지 무시합니다.
        }
    }

    /**
     * 테일넷 피어 목록에서 hostname을 가진 피어를 찾아 그 Tailscale IP를 돌려줍니다.
     * 아직 안 보이거나(온라인이 아니거나 막 조인함) tsnet이 안 켜져 있으면 null입니다.
     */
    fun findPeerIP(hostname: String): String? = try {
        Tsnetbridge.findPeerIP(hostname).takeIf { it.isNotEmpty() }
    } catch (e: Exception) {
        null
    }

    /**
     * 호스트 쪽. 테일넷의 tailscalePort로 들어오는 접속을 이 기기의 127.0.0.1:localPort
     * (`HostServer`)로 그대로 중계하기 시작합니다. 성공하면 null, 실패하면 오류 메시지.
     */
    fun forwardInbound(tailscalePort: Int, localPort: Int): String? = try {
        Tsnetbridge.forwardInbound(tailscalePort.toLong(), localPort.toLong())
        null
    } catch (e: Exception) {
        e.message ?: "포워딩 시작 실패"
    }

    /**
     * 참가자 쪽. 127.0.0.1:localPort로 들어오는 접속(`CaptionClient`)을 테일넷의
     * remoteHost:remotePort(호스트 기기)로 그대로 중계하기 시작합니다.
     */
    fun forwardOutbound(localPort: Int, remoteHost: String, remotePort: Int): String? = try {
        Tsnetbridge.forwardOutbound(localPort.toLong(), remoteHost, remotePort.toLong())
        null
    } catch (e: Exception) {
        e.message ?: "포워딩 시작 실패"
    }

    /** 테일넷에서는 안 나가고, 열어둔 포워딩만 전부 닫습니다. */
    fun stopForwarding() {
        try {
            Tsnetbridge.stopForwarding()
        } catch (e: Exception) {
            // 무시
        }
    }
}
