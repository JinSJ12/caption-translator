import SwiftUI

/// 호스트 모드 화면. 서브컴 없이 이 아이폰을 서버로 써서, 같은 와이파이의 다른 기기(참가자)가
/// 각자 접속해 말한 내용을 받아 번역하고 모두에게 뿌립니다. 호스트 자신은 서버 역할만 하며,
/// 자기 마이크도 쓰려면 아래 "내 마이크도 사용"을 켭니다(닉네임·언어는 연결 화면의 내 프로필을 씁니다).
struct HostModeSettings: View {
    let server: HostServer
    let speech: SpeechRecognizer
    @Binding var isEnabled: Bool
    @Binding var password: String
    @Binding var hostUsesMic: Bool
    @Environment(\.dismiss) var dismiss

    private var address: String { HostServer.localWiFiAddress() ?? "와이파이에 연결되어 있지 않습니다" }

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    SecureField("접속 비밀번호(다른 기기에 알려줄 값)", text: $password)
                        .disabled(isEnabled)
                    Toggle("내 마이크도 사용", isOn: $hostUsesMic)
                } footer: {
                    Text("참가자는 각자 기기의 \"연결\" 화면에서 이 IP와 비밀번호로 접속하고, " +
                         "내 프로필(닉네임·언어)로 말합니다. 영어는 아직 호스트 모드에서 지원하지 않습니다.")
                }

                Section("상태") {
                    if isEnabled {
                        LabeledContent("내 주소", value: address)
                        LabeledContent("접속한 기기", value: "\(server.connectedCount)개")
                        LabeledContent("받아쓰기", value: speechStatusText)
                    } else {
                        Text("꺼져 있습니다")
                    }
                    if let error = server.lastError {
                        Text(error).foregroundStyle(.red)
                    }
                }

                Button(isEnabled ? "호스트 모드 끄기" : "호스트 모드 켜기") {
                    isEnabled ? turnOff() : turnOn()
                }
                .disabled(!isEnabled && password.isEmpty)
            }
            .navigationTitle("호스트 모드")
            .toolbar {
                Button("닫기") { dismiss() }
            }
        }
    }

    private var speechStatusText: String {
        switch speech.state {
        case .off: "꺼짐"
        case .denied: "마이크/받아쓰기 권한 필요"
        case .listening: "듣는 중"
        case .failed(let reason): reason
        }
    }

    private func turnOn() {
        server.start(password: password)
        isEnabled = true
    }

    private func turnOff() {
        server.stop()
        isEnabled = false
    }
}
