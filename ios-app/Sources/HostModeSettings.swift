import SwiftUI

/// 호스트 모드 화면. 서브컴 없이 이 아이폰을 서버로 써서, 내 마이크 소리를 기기 안에서
/// 받아쓰고(애플 받아쓰기) 번역해 같은 와이파이의 다른 기기(PC/다른 아이폰/안드로이드)로 보냅니다.
/// "다른 네트워크의 참가자도 받기"를 켜면 tsnet(Tailscale)을 통해 다른 와이파이/통신사망에
/// 있는 참가자도 받을 수 있습니다(연결 계층만 추가, 번역/서버 로직은 그대로).
struct HostModeSettings: View {
    let server: HostServer
    let speech: HostSpeechRecognizer
    let tailscale: TailscaleManager
    @Binding var isEnabled: Bool
    @Binding var password: String
    @Binding var speakerName: String
    @Binding var myLanguage: AppLanguage
    @Environment(\.dismiss) var dismiss

    @State private var useTailscale = false
    @State private var hostAuthKeyInput = TailscaleManager.savedHostAuthKey ?? ""
    @State private var inviteCode: String?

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

                Section {
                    Toggle("다른 네트워크의 참가자도 받기", isOn: $useTailscale)
                        .disabled(isEnabled)
                    if useTailscale {
                        SecureField("Tailscale auth key (최초 1회만)", text: $hostAuthKeyInput)
                            .disabled(isEnabled)
                            .onChange(of: hostAuthKeyInput) { _, newValue in
                                TailscaleManager.savedHostAuthKey = newValue
                            }
                    }
                } footer: {
                    Text(
                        "같은 와이파이가 아닌 참가자도 받으려면 켜세요. Tailscale 관리 콘솔" +
                        "(tailscale.com)에서 재사용 가능한 auth key를 만들어 한 번만 넣어두면 됩니다." +
                        " 참가자는 이 계정을 몰라도, 아래 생성되는 \"참가 코드\"만 붙여넣으면 됩니다."
                    )
                }

                Section("상태") {
                    if isEnabled {
                        LabeledContent("내 주소(같은 와이파이)", value: address)
                        LabeledContent("접속한 기기", value: "\(server.connectedCount)개")
                        LabeledContent("받아쓰기", value: speechStatusText)
                        if useTailscale {
                            LabeledContent("다른 네트워크 연결", value: tailscaleStatusText)
                        }
                    } else {
                        Text("꺼져 있습니다")
                    }
                    if let error = server.lastError {
                        Text(error).foregroundStyle(.red)
                    }
                }

                if let inviteCode {
                    Section {
                        Text(inviteCode)
                            .font(.footnote.monospaced())
                            .textSelection(.enabled)
                        Button("참가 코드 복사") {
                            UIPasteboard.general.string = inviteCode
                        }
                    } footer: {
                        Text("이 코드를 참가자에게 공유하세요. 참가자는 \"연결\" 화면에서 " +
                             "\"참가 코드로 연결\"에 붙여넣기만 하면 됩니다.")
                    }
                }

                Button(isEnabled ? "호스트 모드 끄기" : "호스트 모드 켜기") {
                    if isEnabled {
                        turnOff()
                    } else {
                        Task { await turnOn() }
                    }
                }
                .disabled(!isEnabled && (password.isEmpty || (useTailscale && hostAuthKeyInput.isEmpty)))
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

    private var tailscaleStatusText: String {
        switch tailscale.state {
        case .idle: "꺼짐"
        case .joining: "연결하는 중…"
        case .joined: "연결됨"
        case .failed(let reason): reason
        }
    }

    private func turnOn() async {
        server.start(password: password)
        speech.start(locale: myLanguage == .ko ? "ko-KR" : "zh-CN")
        isEnabled = true

        guard useTailscale else { return }
        if let code = await tailscale.startHosting(password: password) {
            inviteCode = code.encoded()
        }
    }

    private func turnOff() {
        speech.stop()
        server.stop()
        isEnabled = false
        inviteCode = nil
    }
}
