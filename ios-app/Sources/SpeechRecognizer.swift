import AVFoundation
import Foundation
import Observation
import Speech

/// 내 마이크 소리를 기기 안에서(애플 받아쓰기, 무료·무제한) 글자로 바꿉니다. 호스트가 자기
/// 마이크를 쓸 때나, 참가자가 자기 말을 호스트로 보낼 때나 똑같이 씁니다. 문장이 끝났다고
/// 판단되면(isFinal) onUtterance로 한 번만 알립니다.
@MainActor
@Observable
final class SpeechRecognizer {
    enum State: Equatable {
        case off
        case denied
        case listening
        case failed(String)
    }

    private(set) var state: State = .off

    /// 문장이 끝날 때마다(최종 인식 결과) 호출됩니다.
    @ObservationIgnored var onUtterance: (@MainActor (String) -> Void)?

    @ObservationIgnored private var recognizer: SFSpeechRecognizer?
    @ObservationIgnored private let audioEngine = AVAudioEngine()
    @ObservationIgnored private var request: SFSpeechAudioBufferRecognitionRequest?
    @ObservationIgnored private var task: SFSpeechRecognitionTask?

    /// locale은 "ko-KR" 또는 "zh-CN"처럼 넣습니다(호스트 본인이 말하는 언어).
    func start(locale: String) {
        stop()

        guard let recognizer = SFSpeechRecognizer(locale: Locale(identifier: locale)),
              recognizer.isAvailable
        else {
            state = .failed("이 언어의 받아쓰기를 쓸 수 없습니다: \(locale)")
            return
        }
        self.recognizer = recognizer

        SFSpeechRecognizer.requestAuthorization { [weak self] authStatus in
            Task { @MainActor in
                guard let self else { return }
                guard authStatus == .authorized else {
                    self.state = .denied
                    return
                }
                AVAudioApplication.requestRecordPermission { granted in
                    Task { @MainActor in
                        guard granted else {
                            self.state = .denied
                            return
                        }
                        self.beginCapture()
                    }
                }
            }
        }
    }

    func stop() {
        task?.cancel()
        task = nil
        request?.endAudio()
        request = nil
        if audioEngine.isRunning {
            audioEngine.stop()
            audioEngine.inputNode.removeTap(onBus: 0)
        }
        recognizer = nil
        if state == .listening { state = .off }
    }

    private func beginCapture() {
        guard let recognizer else { return }
        let session = AVAudioSession.sharedInstance()
        do {
            try session.setCategory(.playAndRecord, mode: .default, options: [.defaultToSpeaker, .allowBluetooth])
            try session.setActive(true, options: .notifyOthersOnDeactivation)
        } catch {
            state = .failed("마이크를 열지 못했습니다: \(error.localizedDescription)")
            return
        }

        let newRequest = SFSpeechAudioBufferRecognitionRequest()
        newRequest.shouldReportPartialResults = true
        // 기기 안에서만 처리되는 쪽을 우선합니다(애플 서버로 보내지 않음, 지원 언어에 한함).
        if recognizer.supportsOnDeviceRecognition {
            newRequest.requiresOnDeviceRecognition = true
        }
        request = newRequest

        let input = audioEngine.inputNode
        let format = input.outputFormat(forBus: 0)
        input.removeTap(onBus: 0)
        input.installTap(onBus: 0, bufferSize: 1024, format: format) { buffer, _ in
            newRequest.append(buffer)
        }

        audioEngine.prepare()
        do {
            try audioEngine.start()
        } catch {
            state = .failed("녹음을 시작하지 못했습니다: \(error.localizedDescription)")
            return
        }

        state = .listening
        var lastHandled = ""
        task = recognizer.recognitionTask(with: newRequest) { [weak self] result, error in
            Task { @MainActor in
                guard let self else { return }
                if let result, result.isFinal {
                    let text = result.bestTranscription.formattedString
                        .trimmingCharacters(in: .whitespacesAndNewlines)
                    if !text.isEmpty, text != lastHandled {
                        lastHandled = text
                        self.onUtterance?(text)
                    }
                    // 한 문장이 끝나면 다음 문장을 위해 바로 다시 시작합니다(계속 듣기).
                    if self.state == .listening { self.restartIfNeeded() }
                }
                if let error {
                    let nsError = error as NSError
                    // "No speech detected" 같은 흔한 타임아웃은 조용히 다시 시작합니다.
                    if self.state == .listening { self.restartIfNeeded() }
                    _ = nsError
                }
            }
        }
    }

    /// SFSpeechRecognitionTask는 보통 한두 문장 뒤에 스스로 끝나므로, 계속 듣게 하려면 다시 걸어야 합니다.
    private func restartIfNeeded() {
        guard let locale = recognizer?.locale.identifier else { return }
        // 바로 재귀 호출하면 같은 오디오 탭을 두 번 설치하게 되므로, 한 틱 미룹니다.
        Task { @MainActor [weak self] in
            guard let self, self.state == .listening else { return }
            self.start(locale: locale)
        }
    }
}
