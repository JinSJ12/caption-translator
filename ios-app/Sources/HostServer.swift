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
    /// 세션별 최근 1초 안의 speech 전송 시각. 한 참가자가 너무 자주 보내는 것을 막습니다.
    @ObservationIgnored private var speechTimestamps: [ObjectIdentifier: [Date]] = [:]
    private let maxSpeechLength = 300
    private let maxSpeechPerSecond = 3

    /// 참가자가 자기 기기에서 받아쓴 문장을 보내오면 호출됩니다(원문, 닉네임).
    /// 이 콜백에서 model.add(text, speaker:)를 부르면 기존 번역 → broadcast 흐름을 그대로 탑니다.
    @ObservationIgnored var onSpeech: (@MainActor (_ text: String, _ speaker: String) -> Void)?

    private struct SpeechMessage: Decodable {
        let type: String
        let speaker: String?
        let text: String?
        let lang: String?
    }

    func start(port: UInt16 = 8765, password: String) {
        stop()
        self.password = password

        let http = HttpServer()
        let wsHandler = websocket(
            text: { [weak self] session, text in
                Task { @MainActor [weak self] in
                    self?.handleIncoming(text, from: session)
                }
            },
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
                    self.speechTimestamps[ObjectIdentifier(session)] = nil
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
        speechTimestamps.removeAll()
        connectedCount = 0
        isRunning = false
    }

    /// 참가자가 보낸 메시지를 처리합니다. {"type":"speech",...}만 다루고, 그 밖의 type
    /// (예: 참가자가 자기 번역을 돌려보내는 "translation")은 무시합니다.
    private func handleIncoming(_ json: String, from session: WebSocketSession) {
        guard let data = json.data(using: .utf8),
              let message = try? JSONDecoder().decode(SpeechMessage.self, from: data),
              message.type == "speech", let rawText = message.text
        else { return }

        let text = rawText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty, text.count <= maxSpeechLength else { return }
        guard !isRateLimited(session) else { return }

        let speaker = message.speaker?.trimmingCharacters(in: .whitespacesAndNewlines)
        onSpeech?(text, (speaker?.isEmpty ?? true) ? "참가자" : speaker!)
    }

    /// 이 세션이 최근 1초 안에 maxSpeechPerSecond건을 넘게 보냈으면 true.
    private func isRateLimited(_ session: WebSocketSession) -> Bool {
        let key = ObjectIdentifier(session)
        let now = Date()
        var timestamps = (speechTimestamps[key] ?? []).filter { now.timeIntervalSince($0) <= 1 }
        defer { speechTimestamps[key] = timestamps }
        guard timestamps.count < maxSpeechPerSecond else { return true }
        timestamps.append(now)
        return false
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
