// 용어집 보정 시험. GitHub Actions의 Mac에서 앱 빌드 전에 실행합니다.
// swiftc Sources/Glossary.swift Tests/glossary/main.swift -o glossary-test
// ./glossary-test android/app/src/main/assets/glossary.json
import Foundation

let glossary = Glossary(contentsOf: URL(fileURLWithPath: CommandLine.arguments[1]))
var failures = 0

func check(_ source: String, _ translated: String, toKorean: Bool, _ expected: String) {
    let result = glossary.fix(source: source, translated: translated, toKorean: toKorean)
    if result != expected {
        print("::error::\(source) | \(translated) → \(result) (기대: \(expected))")
        failures += 1
    }
}

if glossary.count == 0 {
    print("::error::용어집을 읽지 못했습니다")
    exit(1)
}

// 한 글자 용어 때문에 정상 번역이 망가지지 않아야 합니다.
check("우리 팀", "我们队", toKorean: false, "我们队")
check("설마 식물이야?", "难道是植物吗？", toKorean: false, "难道是植物吗？")
// 이미 맞는 번역은 그대로, 알려진 오역은 정답으로
check("블러드하운드 조심해", "小心寻血猎犬", toKorean: false, "小心寻血猎犬")
check("블러드하운드 조심해", "小心血猎犬", toKorean: false, "小心寻血猎犬")
check("궁극기 있어", "我有终极的", toKorean: false, "我有大招")
// 정답이 오역의 일부여도 오역을 고치고, 정답만 있으면 그대로
check("페이크 해체", "假拆除", toKorean: false, "假拆")
check("페이크 해체", "假拆", toKorean: false, "假拆")
// 다른 항목의 정답인 말은 바꾸지 않습니다.
check("부활", "复活", toKorean: false, "复活")
check("小型护盾电池", "소전", toKorean: true, "소전")
check("快下包", "빨리 가방 내리기", toKorean: true, "빨리 스파이크 설치")
check("快下包", "빨리 스파이크 설치", toKorean: true, "빨리 스파이크 설치")
// 용어가 없는 문장은 바꾸지 않습니다.
check("안녕하세요", "你好", toKorean: false, "你好")

// 전체 용어 점검 (참고용): 정답 번역이 바뀌는 항목과, 알려진 오역이 고쳐지는 비율
struct Term: Decodable {
    let ko: String
    let zh: String
    let wrong_ko: [String]?
    let wrong_zh: [String]?
}

let data = try Data(contentsOf: URL(fileURLWithPath: CommandLine.arguments[1]))
let terms = try JSONDecoder().decode([Term].self, from: data)

for toKorean in [false, true] {
    var broken = 0
    var fixed = 0
    var total = 0
    for term in terms {
        let source = toKorean ? term.zh : term.ko
        let correct = toKorean ? term.ko : term.zh
        if glossary.fix(source: source, translated: correct, toKorean: toKorean) != correct {
            broken += 1
        }
        for wrong in (toKorean ? term.wrong_ko : term.wrong_zh) ?? [] where wrong != correct {
            total += 1
            if glossary.fix(source: source, translated: wrong, toKorean: toKorean) == correct {
                fixed += 1
            }
        }
    }
    let name = toKorean ? "중→한" : "한→중"
    print("::notice::용어집 \(name): 정답이 바뀐 항목 \(broken)개, 오역 교정 \(fixed)/\(total)")
}

exit(failures == 0 ? 0 : 1)
