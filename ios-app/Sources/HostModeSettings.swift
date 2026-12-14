import SwiftUI

/// 호스트 모드 화면. 서브컴 없이 이 아이폰을 서버로 써서, 내 마이크 소리를 기기 안에서
/// 받아쓰고(애플 받아쓰기) 번역해 같은 와이파이의 다른 기기(PC/다른 아이폰/안드로이드)로 보냅니다.
struct HostModeSettings: View {
    let server: HostServer
    let speech: HostSpeechRecognizer
    @Binding var isEnabled: Bool
    @Binding var password: String
    @Binding var speakerName: String
    @Binding var myLanguage: AppLanguage
    @Environment(\.dismiss) var dismiss

    private var address: String { HostServer.localWiFiAddress() ?? "와이파이에 연결되어 있지 않습니다" }

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    Picker("내가 말하는 언어", selection: $myLanguage) {
                        Text(AppLanguage.ko.displayName).tag(AppLanguage.ko)
                        Text(AppLanguage.zh.displayName).tag(AppLanguage.zh)
                    }
                    .disabled(isEnabled)
                    TextField("내 이름(자막에 표시)", text: $speakerName)
                        .disabled(isEnabled)
                    SecureField("접속 비밀번호(다른 기기에 알려줄 값)", text: $password)
                        .disabled(isEnabled)
                } footer: {
                    Text("영어는 아직 호스트 모드에서 지원하지 않습니다.")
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
        speech.start(locale: myLanguage == .ko ? "ko-KR" : "zh-CN")
        isEnabled = true
    }

    private func turnOff() {
        speech.stop()
        server.stop()
        isEnabled = false
    }
}
