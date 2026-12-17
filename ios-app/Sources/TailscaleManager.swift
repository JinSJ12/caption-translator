import Foundation
import Observation
#if canImport(Tsnet)
import Tsnet
#endif

/// 다른 와이파이/통신사망에 있는 참가자도 포트포워딩 없이 접속할 수 있도록, tsnet을
/// userspace 모드로 심어둔 Go 브리지(`ios-app/tsnet-bridge`, Tsnet.xcframework로 빌드됨)를
/// 감쌉니다. Network Extension/VPN 엔타이틀먼트가 필요 없고, 기존 HostServer/CaptionClient의
/// WebSocket 코드는 그대로 둔 채 "로컬 포트로 주소를 바꾸는" 역할만 합니다.
///
/// 참가 코드 1개 = {authKey, hostHostname, password}를 base64 JSON으로 묶은 문자열입니다.
/// 호스트는 이 코드를 만들어 공유하고, 참가자는 그 코드를 붙여넣기만 하면 테일넷 조인→
/// 호스트 자동 탐색→연결까지 이 클래스가 전부 처리합니다. 설계 문서: tailscale-design-v2.md.
@MainActor
@Observable
final class TailscaleManager {
    enum State: Equatable {
        case idle
        case joining
        case joined(tailscaleIP: String)
        case failed(String)
    }

    private(set) var state: State = .idle

    /// 이 기기가 호스트로 조인할 때 쓰는 고정 호스트네임. 참가자는 이 이름으로 호스트를
    /// 찾습니다(테일넷마다 호스트는 하나뿐이라 고정값으로 충분합니다).
    static let hostHostname = "caption-host"
    private static let appPort: UInt16 = 8765

    /// 호스트가 설정 화면에 1회 입력해두는, 본인 Tailscale 계정의 재사용 가능한 auth key.
    /// App Group 없이 이 기기 안에서만 쓰이므로 일반 UserDefaults로 충분합니다.
    @ObservationIgnored
    static var savedHostAuthKey: String? {
        get { UserDefaults.standard.string(forKey: "tailscaleHostAuthKey") }
        set { UserDefaults.standard.set(newValue, forKey: "tailscaleHostAuthKey") }
    }

    /// 참가 코드(authKey + 호스트네임 + 앱 비밀번호)를 담는 값. 코드 자체는 base64(JSON)이며
    /// 암호화되어 있지 않습니다 — 지금의 "앱 비밀번호 공유"와 같은 수준의 신뢰 모델입니다.
    struct InviteCode: Codable {
        let authKey: String
        let hostHostname: String
        let password: String

        func encoded() -> String {
            guard let data = try? JSONEncoder().encode(self) else { return "" }
            return data.base64EncodedString()
        }

        static func decode(_ code: String) -> InviteCode? {
            guard let data = Data(base64Encoded: code.trimmingCharacters(in: .whitespacesAndNewlines))
            else { return nil }
            return try? JSONDecoder().decode(InviteCode.self, from: data)
        }
    }

    /// 호스트 쪽: 저장된 auth key로 테일넷에 조인하고, 들어오는 테일넷 연결을 로컬 Swifter
    /// 서버(기존 HostServer, 변경 없음)로 포워딩한 뒤, 참가자에게 줄 참가 코드를 만듭니다.
    func startHosting(password: String) async -> InviteCode? {
        guard let authKey = Self.savedHostAuthKey, !authKey.isEmpty else {
            state = .failed("설정에서 Tailscale auth key를 먼저 넣어주세요.")
            return nil
        }
        guard await join(authKey: authKey, hostname: Self.hostHostname) != nil else { return nil }

        do {
            try forwardInbound(tsnetPort: Self.appPort, localPort: Self.appPort)
        } catch {
            state = .failed("테일넷 포워딩 실패: \(error.localizedDescription)")
            return nil
        }
        return InviteCode(authKey: authKey, hostHostname: Self.hostHostname, password: password)
    }

    /// 참가자 쪽: 참가 코드를 풀어 자동으로 조인하고, 호스트를 자동으로 찾아 로컬 포트로
    /// 연결을 열어줍니다. 반환된 "127.0.0.1:포트"를 CaptionClient.connect(address:)에 그대로
    /// 넘기면 됩니다(CaptionClient는 전혀 수정하지 않음).
    func connectUsingInviteCode(_ code: InviteCode) async -> String? {
        guard await join(authKey: code.authKey, hostname: "participant-\(UUID().uuidString.prefix(8))") != nil
        else { return nil }

        guard let hostIP = findPeerIP(hostname: code.hostHostname) else {
            state = .failed("테일넷에서 호스트(\(code.hostHostname))를 아직 찾지 못했습니다. 잠시 후 다시 시도하세요.")
            return nil
        }

        let localPort = Self.appPort &+ 1 // 8766: 로컬 전용 포워딩 포트, 실제 서버 포트와 다름
        do {
            try forwardOutbound(localPort: localPort, remoteAddr: "\(hostIP):\(Self.appPort)")
        } catch {
            state = .failed("로컬 포워딩 실패: \(error.localizedDescription)")
            return nil
        }
        return "127.0.0.1:\(localPort)"
    }

    private func join(authKey: String, hostname: String) async -> String? {
        if case .joined(let ip) = state { return ip }
        state = .joining
        do {
            let ip = try startBridge(stateDir: Self.stateDirectory(), hostname: hostname, authKey: authKey)
            state = .joined(tailscaleIP: ip)
            return ip
        } catch {
            state = .failed("테일넷 조인 실패: \(error.localizedDescription)")
            return nil
        }
    }

    private static func stateDirectory() -> String {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        let dir = base.appendingPathComponent("tsnet", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir.path
    }

    // MARK: - gomobile(Tsnet.xcframework) 호출부
    //
    // 아래 네 함수만 실제 생성된 바인딩 심볼 이름에 맞춰 조정하면 됩니다. `gomobile bind
    // -target=ios,iossimulator -o Tsnet.xcframework ./tsnet-bridge`로 생성되는 Swift/ObjC
    // API 이름은 Go 패키지 `bridge`의 내보낸 함수(Start/Stop/FindPeerIP/ForwardInbound/
    // ForwardOutbound, 전부 ios-app/tsnet-bridge/bridge.go)를 그대로 따르지만, 실제 클래스/
    // 모듈 이름은 macOS에서 gomobile을 실행해봐야 확정됩니다(이 저장소엔 로컬 Mac이 없어
    // Windows에서는 Go 쪽 소스만 `go build`로 검증했고, 이 Swift 호출부는 CI 빌드로 처음
    // 확인됩니다). 아래는 gomobile의 일반적인 네이밍 규칙("Bridge" + 함수명, 마지막 인자가
    // NSError**)을 따른 최선의 추정입니다.
    private func startBridge(stateDir: String, hostname: String, authKey: String) throws -> String {
        #if canImport(Tsnet)
        var error: NSError?
        let ip = BridgeStart(stateDir, hostname, authKey, &error)
        if let error { throw error }
        return ip
        #else
        throw TailscaleBridgeUnavailable()
        #endif
    }

    private func forwardInbound(tsnetPort: UInt16, localPort: UInt16) throws {
        #if canImport(Tsnet)
        var error: NSError?
        BridgeForwardInbound(Int(tsnetPort), Int(localPort), &error)
        if let error { throw error }
        #else
        throw TailscaleBridgeUnavailable()
        #endif
    }

    private func forwardOutbound(localPort: UInt16, remoteAddr: String) throws {
        #if canImport(Tsnet)
        var error: NSError?
        BridgeForwardOutbound(Int(localPort), remoteAddr, &error)
        if let error { throw error }
        #else
        throw TailscaleBridgeUnavailable()
        #endif
    }

    private func findPeerIP(hostname: String) -> String? {
        #if canImport(Tsnet)
        var error: NSError?
        let ip = BridgeFindPeerIP(hostname, &error)
        return error == nil ? ip : nil
        #else
        return nil
        #endif
    }
}

struct TailscaleBridgeUnavailable: LocalizedError {
    var errorDescription: String? { "Tsnet.xcframework이 이 빌드에 포함되어 있지 않습니다." }
}
