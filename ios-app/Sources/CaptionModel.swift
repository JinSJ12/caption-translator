import Foundation
import Observation
import Translation

/// 자막을 읽고 싶은 언어. 번역 기기(이 앱)는 한국어·중국어만 기기 내에서 직접 번역하고,
/// 영어가 낀 조합은 서브컴(서버)이 이미 번역해 보내는 문장을 그대로 보여줍니다.
enum AppLanguage: String, CaseIterable, Identifiable, Codable, Hashable {
    case ko, zh, en

    var id: String { rawValue }

    var displayName: String {
        switch self {
        case .ko: return "한국어"
        case .zh: return "중국어"
        case .en: return "영어"
        }
    }

    /// 서버가 보내는 "ko-zh" 같은 방향 글자에서 대상(뒤쪽) 언어를 읽습니다. 모르는 값이면 nil.
    init?(directionTarget direction: String?) {
        guard let direction, let dash = direction.lastIndex(of: "-") else { return nil }
        self.init(rawValue: String(direction[direction.index(after: dash)...]))
    }
}

enum TranslationDirection: Hashable {
    case chineseToKorean
    case koreanToChinese

    /// 한글이 있으면 한국어, 그 밖에는 중국어로 봅니다.
    init(of text: String) {
        let hasHangul = text.unicodeScalars.contains { scalar in
            (0xAC00...0xD7A3).contains(scalar.value) || (0x3130...0x318F).contains(scalar.value)
        }
        self = hasHangul ? .koreanToChinese : .chineseToKorean
    }

    var source: Locale.Language {
        Locale.Language(identifier: self == .koreanToChinese ? "ko" : "zh-Hans")
    }

    var target: Locale.Language {
        Locale.Language(identifier: self == .koreanToChinese ? "zh-Hans" : "ko")
    }
}

struct Caption: Identifiable {
    let id = UUID()
    let original: String
    var speaker: String?
    /// 봇이 번역을 돌려받으려고 붙인 번호
    var requestID: String?
    var translated: String?
    var failure: String?
    var seconds: Double?
    /// 아이폰 AI의 의역과 걸린 시간
    var refined: String?
    var refinedSeconds: Double?

    /// 의역이 있어도 애플 번역을 크게 볼지 여부
    var prefersApple = false

    /// 이 기기가 번역한 게 아니라, 다른 번역 기기나 서버가 이미 번역해서 방에 알려 온
    /// 문장인지. 이런 문장만 "읽고 싶은 언어" 설정으로 거릅니다 — 이 기기가 맡아 직접
    /// 번역한 문장(기기 내 번역)은 방의 번역 결과이므로 그 설정과 상관없이 항상 보여줍니다.
    var isPassiveTranslation = false

    /// 번역문(best)의 언어. 기기 내 번역은 한국어·중국어 중 하나이고, 서버가 이미 번역해
    /// 보낸 문장(영어가 낀 조합 등)은 서버의 direction 글자에서 정합니다. 알 수 없으면 nil.
    var target: AppLanguage?

    var direction: TranslationDirection { TranslationDirection(of: original) }

    /// 화면에 크게 보여줄 번역문
    var best: String? { prefersApple ? translated ?? refined : refined ?? translated }

    /// 번역이 둘 다 있을 때, 비교용으로 작게 보여줄 문장
    var comparison: String? {
        guard let translated, let refined else { return nil }
        return prefersApple ? "AI: \(refined)" : "애플: \(translated)"
    }
}

/// 자막 목록을 관리하고, 들어온 순서대로 번역합니다.
/// 서브컴에서 받은 문장과 직접 입력한 문장이 모두 add(_:speaker:)로 들어옵니다.
@MainActor
@Observable
final class CaptionModel {
    private(set) var captions: [Caption] = []

    @ObservationIgnored
    private var queues: [TranslationDirection: AsyncStream<UUID>.Continuation] = [:]

    /// 번역이나 의역에 성공할 때마다 호출됩니다.
    @ObservationIgnored
    var onTranslated: (@MainActor (Caption) -> Void)?

    /// 애플 번역이 끝나면(실패해도) 한 번 호출됩니다. AI 의역을 시작할 때 씁니다.
    @ObservationIgnored
    var onDraft: (@MainActor (Caption) -> Void)?

    /// 바꾸면 이미 있는 자막에도 바로 적용합니다.
    var prefersApple = false {
        didSet {
            for index in captions.indices {
                captions[index].prefersApple = prefersApple
            }
        }
    }

    private let limit = 100

    /// 애플 번역과 AI 의역의 게임·밈 용어를 바로잡습니다.
    @ObservationIgnored
    private let glossary = Glossary(
        contentsOf: Bundle.main.url(forResource: "glossary", withExtension: "json")
    )

    func add(_ text: String, speaker: String? = nil, requestID: String? = nil) {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }

        var caption = Caption(original: trimmed, speaker: speaker, requestID: requestID)
        caption.prefersApple = prefersApple
        let direction = TranslationDirection(of: trimmed)
        caption.target = direction == .koreanToChinese ? .zh : .ko
        captions.append(caption)
        if captions.count > limit {
            captions.removeFirst(captions.count - limit)
        }
        queues[caption.direction]?.yield(caption.id)
    }

    /// 이 기기가 맡지 않은 번역을 서버가 이미 끝내 방에 알린 문장을 그대로 추가합니다
    /// (기기 내 번역 없음). 다른 번역 기기가 맡은 방향이거나, 영어가 낀 조합처럼 이 기기가
    /// 직접 번역하지 못하는 경우에 씁니다. direction은 "ko-zh" 같은 글자이며, 뒤쪽이
    /// 번역문의 언어입니다. "읽고 싶은 언어" 설정으로 거릅니다.
    func addTranslated(original: String, translated: String, speaker: String?, direction: String?) {
        let trimmedOriginal = original.trimmingCharacters(in: .whitespacesAndNewlines)
        let trimmedTranslated = translated.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmedOriginal.isEmpty, !trimmedTranslated.isEmpty else { return }

        var caption = Caption(original: trimmedOriginal, speaker: speaker)
        caption.translated = trimmedTranslated
        caption.prefersApple = prefersApple
        caption.isPassiveTranslation = true
        caption.target = AppLanguage(directionTarget: direction)
        captions.append(caption)
        if captions.count > limit {
            captions.removeFirst(captions.count - limit)
        }
    }

    /// 해당 자막 바로 앞에 나온 말(원문). AI가 뜻을 이해하는 데 씁니다.
    func context(before id: UUID, count: Int = 2) -> [String] {
        guard let index = captions.firstIndex(where: { $0.id == id }) else { return [] }
        return captions[..<index].suffix(count).map(\.original)
    }

    /// 방금 보여준 번역문과 같은 문장인지 확인합니다. 번역 결과가 되돌아오는 것을 거를 때 씁니다.
    func isRecentTranslation(_ text: String) -> Bool {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        return captions.suffix(10).contains { $0.translated == trimmed || $0.refined == trimmed }
    }

    func setRefined(_ id: UUID, text: String, seconds: Double) {
        update(id) {
            $0.refined = corrected(text, for: $0)
            $0.refinedSeconds = seconds
        }
        if let done = captions.first(where: { $0.id == id }) {
            onTranslated?(done)
        }
    }

    func clear() {
        captions.removeAll()
    }

    /// 번역 세션이 살아 있는 동안 계속 실행됩니다. 번역 방향마다 세션이 하나씩 있습니다.
    func translate(with session: TranslationSession, direction: TranslationDirection) async {
        for await id in makeQueue(for: direction) {
            guard let text = captions.first(where: { $0.id == id })?.original else { continue }
            let start = Date()
            do {
                let response = try await session.translate(text)
                update(id) {
                    $0.translated = corrected(response.targetText, for: $0)
                    $0.failure = nil
                    $0.seconds = Date().timeIntervalSince(start)
                }
                if let done = captions.first(where: { $0.id == id }) {
                    onTranslated?(done)
                    onDraft?(done)
                }
            } catch {
                if Task.isCancelled { return }
                update(id) { $0.failure = "번역 실패: \(error.localizedDescription)" }
                // 번역 전용 AI 모델은 애플 번역 없이도 번역할 수 있습니다.
                if let failed = captions.first(where: { $0.id == id }) {
                    onDraft?(failed)
                }
            }
        }
    }

    /// 새 대기열을 만들고, 아직 번역하지 못한 문장을 다시 넣습니다.
    private func makeQueue(for direction: TranslationDirection) -> AsyncStream<UUID> {
        let (stream, continuation) = AsyncStream.makeStream(of: UUID.self)
        queues[direction] = continuation
        for caption in captions where caption.translated == nil && caption.direction == direction {
            continuation.yield(caption.id)
        }
        return stream
    }

    private func corrected(_ text: String, for caption: Caption) -> String {
        glossary.fix(
            source: caption.original,
            translated: text,
            toKorean: caption.direction == .chineseToKorean
        )
    }

    private func update(_ id: UUID, _ change: (inout Caption) -> Void) {
        guard let index = captions.firstIndex(where: { $0.id == id }) else { return }
        change(&captions[index])
    }
}
