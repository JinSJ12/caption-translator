import Foundation
import Observation
import Swifter

/// 이 아이폰을 "호스트(서버)"로 만듭니다. bot-bridge/pc-receiver와 같은 WebSocket 프로토콜을
/// 쓰므로, PC 수신 앱과 다른 아이폰/안드로이드 리시버가 그대로 접속할 수 있습니다.
/// 비밀번호는 접속 때 HTTP 헤더 X-App-Password로 확인합니다(서버 쪽과 동일한 방식).
@MainActor
@Observable
final class HostServer {
    private(set) var isRunning = false
    private(set) var connectedCount = 0
    private(set) var lastError: String?

    @ObservationIgnored private var server: HttpServer?
    @ObservationIgnored private var sessions: Set<WebSocketSession> = []
    @ObservationIgnored private var password = ""

    func start(port: UInt16 = 8765, password: String) {
        stop()
        self.password = password

        let http = HttpServer()
        let wsHandler = websocket(
            text: { _, _ in /* 리시버는 지금은 아무것도 보내지 않습니다. */ },
            connected: { [weak self] session in
                Task { @MainActor [weak self] in
                    guard let self else { return }
                    self.sessions.insert(session)
                    self.connectedCount = self.sessions.count
                    session.writeText("{\"type\":\"hello\"}")
                }
            },
            disconnected: { [weak self] session in
                Task { @MainActor [weak self] in
                    guard let self else { return }
                    self.sessions.remove(session)
                    self.connectedCount = self.sessions.count
                }
            }
        )

        http["/"] = { [weak self] request in
            guard let self else { return .internalServerError }
            guard self.password.isEmpty || request.headers["x-app-password"] == self.password else {
                return .unauthorized
            }
            return wsHandler(request)
        }

        do {
            try http.start(port, forceIPv4: true)
            server = http
            isRunning = true
            lastError = nil
        } catch {
            lastError = "서버를 시작하지 못했습니다: \(error.localizedDescription)"
            isRunning = false
        }
    }

    func stop() {
        server?.stop()
        server = nil
        sessions.removeAll()
        connectedCount = 0
        isRunning = false
    }

    /// 번역이 끝난 문장을 모든 리시버에게 보냅니다. CaptionClient가 받는 "translation" 메시지와 같은 모양입니다.
    func broadcast(original: String, translated: String, speaker: String?, direction: TranslationDirection) {
        guard isRunning, !sessions.isEmpty else { return }
        struct Message: Encodable {
            let type = "translation"
            let original: String
            let text: String
            let speaker: String?
            let direction: String
        }
        let message = Message(
            original: original,
            text: translated,
            speaker: speaker,
            direction: direction == .koreanToChinese ? "ko-zh" : "zh-ko"
        )
        guard let data = try? JSONEncoder().encode(message), let json = String(data: data, encoding: .utf8)
        else { return }
        for session in sessions { session.writeText(json) }
    }

    /// 기기가 와이파이에 연결돼 있을 때, 다른 사람에게 알려줄 수 있는 로컬 IP 주소.
    static func localWiFiAddress() -> String? {
        var address: String?
        var ifaddrPointer: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&ifaddrPointer) == 0, let firstAddr = ifaddrPointer else { return nil }
        defer { freeifaddrs(ifaddrPointer) }

        var pointer: UnsafeMutablePointer<ifaddrs>? = firstAddr
        while let current = pointer {
            defer { pointer = current.pointee.ifa_next }
            let interface = current.pointee
            let family = interface.ifa_addr.pointee.sa_family
            guard family == UInt8(AF_INET) else { continue }
            let name = String(cString: interface.ifa_name)
            // en0은 보통 와이파이입니다. 핫스팟 등 다른 인터페이스는 제외합니다.
            guard name == "en0" else { continue }

            var hostBuffer = [CChar](repeating: 0, count: Int(NI_MAXHOST))
            getnameinfo(
                interface.ifa_addr, socklen_t(interface.ifa_addr.pointee.sa_len),
                &hostBuffer, socklen_t(hostBuffer.count), nil, 0, NI_NUMERICHOST
            )
            address = String(cString: hostBuffer)
        }
        return address
    }
}
