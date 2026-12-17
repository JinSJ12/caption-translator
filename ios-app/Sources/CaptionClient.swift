import Foundation
import Observation

/// 서브컴의 자막 서버에 접속해 문장을 받아옵니다. 끊기면 다시 연결합니다.
@MainActor
@Observable
final class CaptionClient {
    private(set) var status = "서브컴에 연결 안 됨"
    private(set) var isConnected = false

    @ObservationIgnored private var loop: Task<Void, Never>?
    @ObservationIgnored private var socket: URLSessionWebSocketTask?
    /// 번역 결과를 서브컴으로 보낼지 여부. 자막 보기 모드에서는 끕니다.
    @ObservationIgnored var isForwardingEnabled = true

    /// 본 PC의 수신 앱에 전달할 번역 결과. 형식은 서버의 OVERLAY.md에 있습니다.
    private struct OverlayMessage: Encodable {
        let type: String
        let ref: String? // 봇이 번역을 기다리는 요청 번호
        let forward: Bool // 본 PC 수신 앱에도 전달할지 여부
        let id: String
        let speaker: String?
        let original: String
        let text: String
        let direction: String
    }

    /// 참가자 모드에서, 내가 받아쓴 문장을 호스트로 보낼 때 쓰는 메시지.
    private struct SpeechMessage: Encodable {
        let type = "speech"
        let speaker: String
        let text: String
        let lang: String
    }

    private struct Message: Decodable {
        let type: String
        let id: String?
        let speaker: String?
        let text: String?
        let message: String?
        /// "translation" 메시지의 원문 (영어가 낀 조합 등 다른 기기·서버가 번역한 문장)
        let original: String?
        /// "translation" 메시지의 번역 방향, 예: "ko-zh"
        let direction: String?
    }

    typealias CaptionHandler = @MainActor (_ text: String, _ speaker: String?, _ requestID: String?) -> Void
    /// 다른 번역 기기나 서버가 이미 번역해서 방에 알린 문장을 받습니다.
    typealias TranslationHandler = @MainActor (
        _ original: String, _ translated: String, _ speaker: String?, _ direction: String?
    ) -> Void

    func connect(
        address: String, password: String,
        onCaption: @escaping CaptionHandler,
        onTranslation: @escaping TranslationHandler
    ) {
        disconnect()

        var host = address.trimmingCharacters(in: .whitespacesAndNewlines)
        if !host.contains(":") { host += ":8765" }
        guard let url = URL(string: "ws://\(host)"), url.host != nil else {
            status = "주소 형식이 잘못되었습니다"
            return
        }

        var request = URLRequest(url: url)
        request.setValue(password, forHTTPHeaderField: "X-App-Password")
        request.timeoutInterval = 40

        loop = Task { await run(request, onCaption, onTranslation) }
    }

    func disconnect() {
        loop?.cancel()
        loop = nil
        socket?.cancel(with: .goingAway, reason: nil)
        socket = nil
        isConnected = false
        status = "서브컴에 연결 안 됨"
    }

    /// 번역이 끝난 자막을 서브컴으로 보냅니다. 연결되지 않았으면 보내지 않습니다.
    func send(_ caption: Caption) {
        // 의역이 늦게 도착하면 같은 id로 한 번 더 보냅니다.
        // 봇이 보낸 문장은 자막 보기 중에도 번역을 돌려줘야 합니다.
        guard isConnected, isForwardingEnabled || caption.requestID != nil,
              let socket, let text = caption.best
        else { return }
        let message = OverlayMessage(
            type: "translation",
            ref: caption.requestID,
            forward: isForwardingEnabled,
            id: caption.id.uuidString,
            speaker: caption.speaker,
            original: caption.original,
            text: text,
            direction: caption.direction == .koreanToChinese ? "ko-zh" : "zh-ko"
        )
        guard let data = try? JSONEncoder().encode(message),
              let json = String(data: data, encoding: .utf8)
        else { return }
        // 전송에 실패하면 수신 쪽 재연결에 맡기고 넘어갑니다.
        socket.send(.string(json)) { _ in }
    }

    /// 참가자 모드에서 내가 받아쓴 문장을 호스트로 보냅니다(오디오가 아니라 텍스트만).
    /// 호스트가 번역해 이 닉네임으로 모두에게 다시 뿌려주면, 그때 내 화면에도 표시됩니다.
    func sendSpeech(text: String, speaker: String, lang: AppLanguage) {
        guard isConnected, let socket else { return }
        let message = SpeechMessage(speaker: speaker, text: text, lang: lang.rawValue)
        guard let data = try? JSONEncoder().encode(message),
              let json = String(data: data, encoding: .utf8)
        else { return }
        socket.send(.string(json)) { _ in }
    }

    private func run(
        _ request: URLRequest, _ onCaption: CaptionHandler, _ onTranslation: TranslationHandler
    ) async {
        while !Task.isCancelled {
            status = "서브컴에 연결 중"
            let current = URLSession.shared.webSocketTask(with: request)
            socket = current
            current.resume()

            do {
                while true {
                    let received = try await current.receive()
                    if Task.isCancelled { return }
                    guard case .string(let json) = received,
                          let message = try? JSONDecoder().decode(Message.self, from: Data(json.utf8))
                    else { continue }

                    switch message.type {
                    case "hello":
                        isConnected = true
                        status = "서브컴에 연결됨"
                    case "caption":
                        if let text = message.text { onCaption(text, message.speaker, message.id) }
                    case "translation":
                        // 이 기기가 맡지 않은 방향(다른 번역 기기가 답함)이거나 영어가 낀
                        // 조합처럼 서버가 직접 번역해 방에 알린 문장입니다.
                        if let original = message.original, let text = message.text {
                            onTranslation(original, text, message.speaker, message.direction)
                        }
                    case "error":
                        // 비밀번호 오류 등은 다시 시도하지 않습니다.
                        isConnected = false
                        status = message.message ?? "서브컴이 연결을 거부했습니다"
                        current.cancel(with: .normalClosure, reason: nil)
                        return
                    default:
                        break
                    }
                }
            } catch {
                current.cancel(with: .goingAway, reason: nil)
            }

            if Task.isCancelled { return }
            isConnected = false
            status = "연결 끊김, 3초 후 다시 연결"
            try? await Task.sleep(for: .seconds(3))
        }
    }
}
