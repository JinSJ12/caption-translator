import Foundation

/// 번역기가 자주 틀리게 옮기는 게임·밈 용어를 바로잡습니다 (glossary.json).
/// 안드로이드 앱의 Glossary.kt와 결과가 같도록, 규칙을 바꾸면 다른 쪽도 맞춰 주세요.
///
/// 번역문에 알려진 오역이 있고 원문에 그 용어가 실제로 있을 때만 정답으로 바꿉니다.
/// 정상 번역이 망가지지 않도록 다음 조건을 둡니다.
/// - 한 글자짜리 원문 용어와 오역은 쓰지 않습니다. 다른 말의 일부에 걸리기 쉽습니다.
/// - 긴 표현부터 처리합니다. 이미 정답으로 옮긴 부분은 건드리지 않되, 더 긴 오역의
///   일부이면 오역을 고칩니다. 바꾼 결과는 다시 바꾸지 않습니다.
/// - 어떤 항목의 정답과 완전히 같은 말은 오역으로 보지 않습니다.
/// - 영문 용어는 단어 전체가 같을 때만 인정합니다.
struct Glossary: Sendable {
    private struct Item: Decodable {
        let ko: String
        let zh: String
        let ko_alt: [String]?
        let zh_alt: [String]?
        let wrong_ko: [String]?
        let wrong_zh: [String]?
    }

    private struct Entry: Sendable {
        let ko: String
        let zh: String
        let koTerms: [String]
        let zhTerms: [String]
        let wrongKo: [String]
        let wrongZh: [String]
    }

    private struct Fix {
        let wrong: String
        let correct: String
    }

    private struct Step {
        let term: String
        let replacement: String?
    }

    private static let firstPlaceholder: UInt32 = 0xE000 // 사용자 정의 영역
    private static let minimumLength = 2

    private let entries: [Entry]

    var count: Int { entries.count }

    /// 파일을 읽지 못하면 아무것도 바꾸지 않는 빈 용어집이 됩니다.
    init(contentsOf url: URL?) {
        guard let url, var data = try? Data(contentsOf: url) else {
            entries = []
            return
        }
        if data.starts(with: [0xEF, 0xBB, 0xBF]) { data = data.dropFirst(3) }
        let items = (try? JSONDecoder().decode([Item].self, from: data)) ?? []

        func usable(_ words: [String]) -> [String] {
            words.filter { $0.utf16.count >= Self.minimumLength }
        }
        entries = items.map { item in
            Entry(
                ko: item.ko,
                zh: item.zh,
                koTerms: usable([item.ko] + (item.ko_alt ?? [])),
                zhTerms: usable([item.zh] + (item.zh_alt ?? [])),
                wrongKo: usable(item.wrong_ko ?? []),
                wrongZh: usable(item.wrong_zh ?? [])
            )
        }
    }

    /// toKorean: 중국어 → 한국어 번역이면 true
    func fix(source: String, translated: String, toKorean: Bool) -> String {
        let original = source as NSString
        // 어떤 항목의 정답인 말 전체
        let allCorrect = Set(entries.map { toKorean ? $0.ko : $0.zh })
        let fixes = entries.flatMap { entry -> [Fix] in
            let sourceTerms = toKorean ? entry.zhTerms : entry.koTerms
            guard sourceTerms.contains(where: { !ranges(of: $0, in: original).isEmpty })
            else { return [] }
            let correct = toKorean ? entry.ko : entry.zh
            let wrongs = toKorean ? entry.wrongKo : entry.wrongZh
            // 다른 항목의 정답과 완전히 같은 말은 오역으로 보지 않습니다. 자신의 정답도 포함됩니다.
            return wrongs.filter { !allCorrect.contains($0) }
                .map { Fix(wrong: $0, correct: correct) }
        }
        if fixes.isEmpty { return translated }

        // 확정한 부분은 본문에 나오지 않는 임시 문자 하나로 가려 둡니다.
        var held: [String] = []
        let text = NSMutableString(string: translated)

        /// 찾은 곳을 모두 가리고, 나중에 replacement(없으면 원래 글자)로 되돌립니다.
        func hold(_ found: [NSRange], as replacement: String? = nil) {
            for range in found.reversed() {
                guard let mark = Unicode.Scalar(Self.firstPlaceholder + UInt32(held.count))
                else { return }
                held.append(replacement ?? text.substring(with: range))
                text.replaceCharacters(in: range, with: String(Character(mark)))
            }
        }

        // 지킬 정답(replacement 없음)과 바꿀 오역을 한 목록에 넣고 긴 것부터 처리합니다.
        // 길이가 같으면 앞에 둔 정답이 먼저입니다. 그래서 정답이 오역의 일부이면
        // 오역을 고치고, 오역이 정답의 일부이면 정답을 지킵니다.
        var seen = Set<String>()
        let keeps = fixes.map(\.correct)
            .filter { seen.insert($0).inserted }
            .map { Step(term: $0, replacement: nil) }
        let steps = keeps + fixes.map { Step(term: $0.wrong, replacement: $0.correct) }
        for step in longestFirst(steps, by: { $0.term }) {
            if let replacement = step.replacement {
                hold(ranges(of: step.term, in: text), as: replacement)
            } else {
                // 정답은 글자 그대로 찾습니다.
                hold(literalRanges(of: step.term, in: text))
            }
        }

        var result = String.UnicodeScalarView()
        for scalar in (text as String).unicodeScalars {
            let index = Int(scalar.value) - Int(Self.firstPlaceholder)
            if held.indices.contains(index) {
                result.append(contentsOf: held[index].unicodeScalars)
            } else {
                result.append(scalar)
            }
        }
        return String(result)
    }

    /// 긴 것부터, 길이가 같으면 원래 순서대로 늘어놓습니다.
    private func longestFirst<T>(_ values: [T], by key: (T) -> String) -> [T] {
        values.enumerated()
            .sorted {
                let left = key($0.element).utf16.count
                let right = key($1.element).utf16.count
                return left == right ? $0.offset < $1.offset : left > right
            }
            .map(\.element)
    }

    /// 앞에서부터 겹치지 않게 찾은 위치. 영문 용어는 단어 단위로, 대소문자 구분 없이 찾습니다.
    private func ranges(of term: String, in text: NSString) -> [NSRange] {
        guard term.unicodeScalars.allSatisfy(\.isASCII) else {
            return literalRanges(of: term, in: text)
        }
        let escaped = NSRegularExpression.escapedPattern(for: term)
        guard let regex = try? NSRegularExpression(
            pattern: "(?<![A-Za-z0-9])\(escaped)(?![A-Za-z0-9])",
            options: .caseInsensitive
        ) else { return [] }
        let whole = NSRange(location: 0, length: text.length)
        return regex.matches(in: text as String, range: whole).map(\.range)
    }

    private func literalRanges(of term: String, in text: NSString) -> [NSRange] {
        var found: [NSRange] = []
        var start = 0
        while start < text.length {
            let rest = NSRange(location: start, length: text.length - start)
            let range = text.range(of: term, options: .literal, range: rest)
            if range.location == NSNotFound || range.length == 0 { break }
            found.append(range)
            start = range.location + range.length
        }
        return found
    }
}
