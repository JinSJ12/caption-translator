import SwiftUI
import Translation
import UIKit

struct ContentView: View {
    @State private var model = CaptionModel()
    @State private var input = ""
    @State private var configuration: TranslationSession.Configuration?
    @State private var reverseConfiguration: TranslationSession.Configuration?
    @State private var languageStatus = "언어팩 확인 중"
    @State private var client = CaptionClient()
    @State private var showingSettings = false
    @State private var isFocusMode = false
    @State private var paraphraser = AIParaphraser()
    @State private var showingAISettings = false
    @AppStorage("aiEnabled") private var isAIEnabled = false
    @AppStorage("aiModel") private var aiModel = AIModel.qwen35
    @AppStorage("preferApple") private var prefersApple = false
    @AppStorage("serverAddress") private var serverAddress = ""
    @AppStorage("serverPassword") private var serverPassword = ""
    // 호스트 모드: 서브컴 없이 이 기기가 서버가 되어, 내 마이크 소리를 기기 안에서 번역해
    // 같은 와이파이의 다른 기기로 보냅니다.
    @State private var hostServer = HostServer()
    @State private var hostSpeech = HostSpeechRecognizer()
    @State private var showingHostSettings = false
    /// 호스트/참가자 양쪽에서 같이 쓰는 tsnet 연결(한 기기는 둘 중 한 역할만 맡는 게
    /// 보통이라 인스턴스 하나로 충분합니다). 다른 네트워크 접속 설계: tailscale-design-v2.md.
    @State private var tailscale = TailscaleManager()
    @AppStorage("hostModeEnabled") private var isHostModeEnabled = false
    @AppStorage("hostPassword") private var hostPassword = ""
    @AppStorage("hostSpeakerName") private var hostSpeakerName = ""
    @AppStorage("hostMyLanguage") private var hostMyLanguage = AppLanguage.ko
    /// 서브컴(방)에서 온 자막 중 읽고 싶은 언어. 직접 입력한 문장은 이 설정과 상관없이 늘 보입니다.
    @AppStorage("preferredLanguage") private var preferredLanguage = AppLanguage.ko
    @Environment(\.scenePhase) private var scenePhase

    private let samples = [
        "右边有敌人",
        "等一下，我马上过去",
        "快来帮我",
        "잠깐만, 바로 갈게",
        "오른쪽 조심해",
        "撤退！撤退！",
        "打得不错",
    ]

    var body: some View {
        // 번역 작업은 바깥 ZStack에 붙여, 화면을 바꿔도 계속 실행되게 합니다.
        ZStack {
            if isFocusMode {
                FocusCaptionView(
                    captions: visibleCaptions,
                    status: client.status,
                    isConnected: client.isConnected,
                    close: { setFocusMode(false) }
                )
            } else {
                mainScreen
            }
        }
        .sheet(isPresented: $showingSettings) {
            ConnectionSettings(
                address: $serverAddress,
                password: $serverPassword,
                preferredLanguage: $preferredLanguage,
                tailscale: tailscale,
                connect: connect,
                disconnect: { client.disconnect() }
            )
        }
        .sheet(isPresented: $showingAISettings) {
            AISettings(
                paraphraser: paraphraser,
                isEnabled: $isAIEnabled,
                model: $aiModel,
                prefersApple: $prefersApple
            )
        }
        .sheet(isPresented: $showingHostSettings) {
            HostModeSettings(
                server: hostServer,
                speech: hostSpeech,
                tailscale: tailscale,
                isEnabled: $isHostModeEnabled,
                password: $hostPassword,
                speakerName: $hostSpeakerName,
                myLanguage: $hostMyLanguage
            )
        }
        .onChange(of: prefersApple) { _, value in model.prefersApple = value }
        .onReceive(NotificationCenter.default.publisher(
            for: UIApplication.didReceiveMemoryWarningNotification)
        ) { _ in
            // 메모리가 부족해도 AI를 끄지 않고, 임시 메모리만 비워 계속 씁니다.
            // 그래도 앱이 종료되면 다시 열 때 AI가 자동으로 켜집니다.
            if isAIEnabled { AIMemory.refresh() }
        }
        .translationTask(configuration) { session in
            // 언어팩이 없으면 여기서 다운로드 안내가 나타납니다.
            try? await session.prepareTranslation()
            await refreshStatus()
            // 다운로드 안내가 겹치지 않게, 한국어 → 중국어는 준비가 끝난 뒤에 시작합니다.
            if reverseConfiguration == nil {
                let direction = TranslationDirection.koreanToChinese
                reverseConfiguration = .init(source: direction.source, target: direction.target)
            }
            await model.translate(with: session, direction: .chineseToKorean)
        }
        .background {
            Color.clear.translationTask(reverseConfiguration) { session in
                await model.translate(with: session, direction: .koreanToChinese)
            }
        }
        .onAppear {
            if configuration == nil {
                let direction = TranslationDirection.chineseToKorean
                configuration = .init(source: direction.source, target: direction.target)
                connect() // 저장된 주소가 있으면 바로 연결합니다.
            }
            // 번역이 끝나면 서브컴으로 보내, 본 PC의 수신 앱이 받을 수 있게 합니다.
            // 호스트 모드가 켜져 있으면, 같은 결과를 접속한 다른 기기에도 그대로 뿌립니다.
            let sender = client
            let host = hostServer
            model.onTranslated = { caption in
                sender.send(caption)
                guard let best = caption.best else { return }
                host.broadcast(
                    original: caption.original, translated: best,
                    speaker: caption.speaker, direction: caption.direction
                )
            }
            // 호스트 모드에서 내 마이크 받아쓰기가 끝난 문장을 그대로 번역 파이프라인에 넣습니다.
            hostSpeech.onUtterance = { [hostSpeakerName] text in
                model.add(text, speaker: hostSpeakerName.isEmpty ? nil : hostSpeakerName)
            }
            if isHostModeEnabled, !hostPassword.isEmpty {
                hostServer.start(password: hostPassword)
                hostSpeech.start(locale: hostMyLanguage == .ko ? "ko-KR" : "zh-CN")
            }
            connectParaphraser()
            ScreenAwake.enable()
        }
        .onChange(of: scenePhase) { _, phase in
            paraphraser.setActive(phase == .active)
            if phase == .active {
                ScreenAwake.enable()
                // 호스트 모드가 켜진 채로 화면을 나갔다 돌아오면 받아쓰기를 다시 시작합니다.
                if isHostModeEnabled, hostServer.isRunning, hostSpeech.state != .listening {
                    hostSpeech.start(locale: hostMyLanguage == .ko ? "ko-KR" : "zh-CN")
                }
            } else {
                UIApplication.shared.isIdleTimerDisabled = false
                // 화면 밖에서는 마이크를 계속 쓰지 않습니다(배터리/정책). 서버는 켜둔 채 둡니다.
                hostSpeech.stop()
            }
        }
    }

    private var mainScreen: some View {
        VStack(spacing: 12) {
            header
            Button {
                setFocusMode(true)
            } label: {
                Label("자막 보기 모드", systemImage: "rectangle.landscape.rotate")
                    .frame(maxWidth: .infinity)
            }
            .buttonStyle(.borderedProminent)
            .padding(.horizontal)
            captionList
            // 예문은 서브컴에 연결되지 않았을 때만 보여줍니다. 입력창은 항상 사용합니다.
            if !client.isConnected {
                sampleButtons
            }
            inputRow
        }
        .padding(.vertical, 8)
    }

    private func connectParaphraser() {
        let ai = paraphraser
        let captions = model
        captions.prefersApple = prefersApple
        captions.onDraft = { caption in
            ai.enqueue(caption, context: captions.context(before: caption.id))
        }
        ai.onResult = { id, text, seconds in
            captions.setRefined(id, text: text, seconds: seconds)
        }

        // 켜 둔 상태였다면 다시 불러옵니다. 불러오다 종료된 적이 있으면 반복되지 않게 끕니다.
        guard ai.state == .off else { return }
        let interrupted = ai.consumeInterruptedLoad()
        guard isAIEnabled else { return }
        if interrupted {
            isAIEnabled = false
            ai.stop(reason: "모델을 불러오다 앱이 종료되어 AI 의역을 껐습니다")
        } else {
            ai.start(aiModel)
        }
    }

    private func setFocusMode(_ enabled: Bool) {
        isFocusMode = enabled
        // 본 PC로 보내는 것은 기본 화면에서만 합니다.
        client.isForwardingEnabled = !enabled
        Orientation.set(enabled ? .landscape : .portrait)
    }

    private var header: some View {
        HStack {
            VStack(alignment: .leading) {
                Text("한국어·중국어·영어 통역").font(.headline)
                Text("읽는 언어: \(preferredLanguage.displayName)").font(.caption).foregroundStyle(.secondary)
                Text(languageStatus).font(.caption).foregroundStyle(.secondary)
                Text(client.status)
                    .font(.caption)
                    .foregroundStyle(client.isConnected ? Color.green : Color.orange)
                Text(paraphraser.statusText)
                    .font(.caption)
                    .foregroundStyle(paraphraser.state == .ready ? Color.green : Color.secondary)
            }
            Spacer()
            Button("연결") { showingSettings = true }
                .buttonStyle(.bordered)
            Button("AI") { showingAISettings = true }
                .buttonStyle(.bordered)
            Button("호스트") { showingHostSettings = true }
                .buttonStyle(.bordered)
                .tint(isHostModeEnabled ? .green : nil)
            Menu {
                Button("번역 다시 시도") {
                    configuration?.invalidate()
                    reverseConfiguration?.invalidate()
                }
                Button("자막 지우기", role: .destructive) { model.clear() }
            } label: {
                Image(systemName: "ellipsis.circle").font(.title2)
            }
        }
        .padding(.horizontal)
        // 번역이 되기 시작하면 "다운로드 필요" 표시를 다시 확인합니다.
        .onChange(of: model.captions.last?.translated) { _, translated in
            if translated != nil {
                Task { await refreshStatus() }
            }
        }
    }

    private func connect() {
        guard !serverAddress.isEmpty, !serverPassword.isEmpty else { return }
        client.connect(
            address: serverAddress, password: serverPassword,
            onCaption: { text, speaker, requestID in
                // 서버에서 이름 없이 온 문장이 방금 번역 결과라면, 되돌아온 것으로 보고 무시합니다.
                // 직접 입력한 문장은 이 경로를 지나지 않아 그대로 번역합니다.
                if speaker == nil, model.isRecentTranslation(text) { return }
                model.add(text, speaker: speaker, requestID: requestID)
            },
            onTranslation: { original, translated, speaker, direction in
                // 다른 번역 기기가 맡은 방향이거나, 영어가 낀 조합처럼 서버가 직접 번역해
                // 방에 알린 문장입니다. 이 기기가 번역한 게 아니므로 그대로 보여줍니다.
                model.addTranslated(
                    original: original, translated: translated, speaker: speaker, direction: direction
                )
            }
        )
    }

    /// 자막 보기와 기본 화면에 공통으로 보여줄 목록. 이 기기가 직접 번역한 문장(직접 입력,
    /// 예문, 이 기기가 맡은 방향)은 늘 보이고, 다른 기기나 서버가 이미 번역해 보낸 문장만
    /// 읽고 싶은 언어로 거릅니다.
    private var visibleCaptions: [Caption] {
        model.captions.filter {
            !$0.isPassiveTranslation || $0.target == nil || $0.target == preferredLanguage
        }
    }

    private var captionList: some View {
        ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 20) {
                    ForEach(visibleCaptions) { caption in
                        CaptionRow(caption: caption).id(caption.id)
                    }
                }
                .padding(.horizontal)
            }
            .scrollDismissesKeyboard(.interactively)
            // 자막 보기에서 돌아오면 최신 자막부터 보여줍니다.
            .onAppear { scrollToBottom(proxy) }
            .onChange(of: visibleCaptions.last?.id) { scrollToBottom(proxy) }
            .onChange(of: visibleCaptions.last?.best) { scrollToBottom(proxy) }
        }
    }

    private var sampleButtons: some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack {
                ForEach(samples, id: \.self) { sample in
                    Button(sample) { model.add(sample) }
                        .buttonStyle(.bordered)
                }
            }
            .padding(.horizontal)
        }
    }

    private var inputRow: some View {
        HStack {
            TextField("한국어 또는 중국어 입력", text: $input)
                .textFieldStyle(.roundedBorder)
                .onSubmit(send)
            Button("번역", action: send)
                .buttonStyle(.borderedProminent)
        }
        .padding(.horizontal)
    }

    private func send() {
        model.add(input)
        input = ""
    }

    private func scrollToBottom(_ proxy: ScrollViewProxy) {
        guard let id = visibleCaptions.last?.id else { return }
        withAnimation { proxy.scrollTo(id, anchor: .bottom) }
    }

    private func refreshStatus() async {
        let direction = TranslationDirection.chineseToKorean
        switch await LanguageAvailability().status(from: direction.source, to: direction.target) {
        case .installed:
            languageStatus = "언어팩 설치됨 (기기 내 번역 가능)"
        case .supported:
            languageStatus = "언어팩 다운로드 필요"
        case .unsupported:
            languageStatus = "지원하지 않는 언어 조합"
        @unknown default:
            languageStatus = "언어팩 상태를 알 수 없음"
        }
    }
}

struct CaptionRow: View {
    let caption: Caption

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            if let speaker = caption.speaker {
                Text(speaker)
                    .font(.headline)
                    .foregroundStyle(speakerColor(speaker))
            }

            Text(caption.original)
                .font(.title3)
                .foregroundStyle(.secondary)

            if let best = caption.best {
                // 비교할 수 있도록, 번역이 둘 다 있으면 하나를 작게 함께 보여줍니다.
                if let comparison = caption.comparison {
                    Text(comparison)
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                }
                Text(best)
                    .font(.system(size: 28, weight: .bold))
                // 중국어 번역문은 디스코드 채팅에 붙여 넣을 수 있게 복사 버튼을 둡니다.
                if caption.target == .zh {
                    Button {
                        UIPasteboard.general.string = best
                    } label: {
                        Label("중국어 복사", systemImage: "doc.on.doc")
                    }
                    .font(.caption)
                    .buttonStyle(.bordered)
                }
                if let seconds = caption.refinedSeconds {
                    Text(String(format: "AI 의역 %.1f초", seconds))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                } else if let seconds = caption.seconds {
                    Text(String(format: "%.2f초", seconds))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            } else if let failure = caption.failure {
                Text(failure).foregroundStyle(.red)
            } else {
                ProgressView()
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }
}

/// 같은 사람은 항상 같은 색으로 표시합니다.
func speakerColor(_ speaker: String) -> Color {
    let palette: [Color] = [.cyan, .green, .orange, .pink, .yellow]
    let sum = speaker.unicodeScalars.reduce(0) { $0 + Int($1.value) }
    return palette[sum % palette.count]
}

struct ConnectionSettings: View {
    @Binding var address: String
    @Binding var password: String
    @Binding var preferredLanguage: AppLanguage
    let tailscale: TailscaleManager
    let connect: @MainActor () -> Void
    let disconnect: @MainActor () -> Void
    @Environment(\.dismiss) private var dismiss

    @State private var inviteCodeText = ""
    @State private var isApplyingInviteCode = false
    @State private var inviteCodeError: String?

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    TextField("호스트가 공유한 참가 코드", text: $inviteCodeText)
                        .textInputAutocapitalization(.never)
                        .autocorrectionDisabled()
                    Button(isApplyingInviteCode ? "연결하는 중…" : "참가 코드 적용") {
                        applyInviteCode()
                    }
                    .disabled(inviteCodeText.isEmpty || isApplyingInviteCode)
                    if let inviteCodeError {
                        Text(inviteCodeError).foregroundStyle(.red)
                    }
                } header: {
                    Text("다른 네트워크(참가 코드)")
                } footer: {
                    Text("호스트와 같은 와이파이가 아니면, IP 대신 호스트에게 받은 참가 코드를 " +
                         "붙여넣고 적용하세요. 적용되면 아래 주소가 자동으로 채워집니다.")
                }

                Section("서브컴") {
                    TextField("IP 주소 (예: 192.168.0.10)", text: $address)
                        .keyboardType(.numbersAndPunctuation)
                        .textInputAutocapitalization(.never)
                        .autocorrectionDisabled()
                    SecureField("앱 비밀번호", text: $password)
                }
                Section {
                    Picker("읽고 싶은 언어", selection: $preferredLanguage) {
                        ForEach(AppLanguage.allCases) { language in
                            Text(language.displayName).tag(language)
                        }
                    }
                } footer: {
                    Text("서브컴(방)에서 온 자막 중 이 언어로 번역된 것만 보여줍니다. 직접 입력한 문장은 항상 보입니다.")
                }
                Button("연결") {
                    connect()
                    dismiss()
                }
                .disabled(address.isEmpty || password.isEmpty)
                Button("연결 끊기", role: .destructive) {
                    disconnect()
                    dismiss()
                }
            }
            .navigationTitle("서브컴 연결")
        }
    }

    /// 참가 코드를 풀어 자동으로 테일넷에 조인하고 호스트를 찾은 뒤, 평소처럼 "연결"
    /// 버튼을 누를 수 있도록 address/password만 채워 넣습니다(실제 연결은 그대로 connect()가 함).
    private func applyInviteCode() {
        guard let code = TailscaleManager.InviteCode.decode(inviteCodeText) else {
            inviteCodeError = "참가 코드 형식이 올바르지 않습니다."
            return
        }
        inviteCodeError = nil
        isApplyingInviteCode = true
        Task {
            defer { isApplyingInviteCode = false }
            guard let localAddress = await tailscale.connectUsingInviteCode(code) else {
                inviteCodeError = "테일넷 연결에 실패했습니다. 코드가 맞는지, 호스트가 켜져 있는지 확인하세요."
                return
            }
            address = localAddress
            password = code.password
        }
    }
}
