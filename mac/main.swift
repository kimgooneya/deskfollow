import AppKit
import Carbon.HIToolbox
import IOKit
import IOKit.hid
import OSLog
import ServiceManagement
import SwiftUI

private let log = Logger(subsystem: "local.monitorswitch", category: "app")

// MARK: - 화면 문구

/// 두 앱이 strings.json을 함께 쓴다.
enum L10n {
    /// 이름은 어느 언어에서든 알아볼 수 있게 그 언어로 적는다.
    static let languages: [(code: String, name: String)] =
        [("ko", "한국어"), ("en", "English"), ("ja", "日本語"), ("zh-Hans", "简体中文"), ("zh-Hant", "繁體中文"), ("es", "Español"), ("fr", "Français")]

    fileprivate static let strings: [String: [String: String]] = {
        guard let url = Bundle.main.url(forResource: "strings", withExtension: "json"), let data = try? Data(contentsOf: url) else { return [:] }
        return (try? JSONDecoder().decode([String: [String: String]].self, from: data)) ?? [:]
    }()

    private(set) static var current = resolve()

    /// 같은 한자도 언어마다 모양이 달라 글꼴에 언어를 알려 준다.
    static var typesetting: Locale.Language { Locale.Language(identifier: current) }

    /// 사용자가 고른 언어. 아직 고르지 않았으면 nil이고, 그동안은 시스템의 언어로 보여 준다.
    static var chosen: String? {
        get { UserDefaults.standard.string(forKey: "language").flatMap { code in languages.contains { $0.code == code } ? code : nil } }
        set {
            UserDefaults.standard.set(newValue, forKey: "language")
            current = resolve()
        }
    }

    /// 지원하지 않는 언어의 시스템에서는 영어로 보여 준다.
    private static func resolve() -> String {
        if let chosen { return chosen }
        let system = Locale.Language(identifier: Locale.preferredLanguages.first ?? "en")
        let code = system.languageCode?.identifier ?? "en"
        if code == "zh" { return system.maximalIdentifier.contains("Hant") ? "zh-Hant" : "zh-Hans" }
        return languages.contains { $0.code == code } ? code : "en"
    }
}

func tr(_ key: String, _ value: String = "") -> String {
    (L10n.strings[key]?[L10n.current] ?? key).replacingOccurrences(of: "{0}", with: value)
}

// MARK: - DDC/CI (Apple Silicon 비공개 API)

@_silgen_name("IOAVServiceCreateWithService")
func IOAVServiceCreateWithService(_ allocator: CFAllocator?, _ service: io_service_t) -> Unmanaged<CFTypeRef>?
@_silgen_name("IOAVServiceReadI2C")
func IOAVServiceReadI2C(_ service: CFTypeRef, _ chip: UInt32, _ offset: UInt32, _ buffer: UnsafeMutableRawPointer, _ size: UInt32) -> IOReturn
@_silgen_name("IOAVServiceWriteI2C")
func IOAVServiceWriteI2C(_ service: CFTypeRef, _ chip: UInt32, _ offset: UInt32, _ buffer: UnsafeMutableRawPointer, _ size: UInt32) -> IOReturn

struct Monitor {
    private static let inputSource: UInt8 = 0x60
    /// 주기적으로 읽는 스레드와 전환 명령이 섞이지 않게 한다.
    private static let lock = NSLock()
    private let service: CFTypeRef

    /// 신호가 끊겼다 붙으면 서비스가 새로 생기므로 쓸 때마다 다시 찾는다.
    static func find() -> Monitor? {
        var iterator = io_iterator_t()
        guard IOServiceGetMatchingServices(kIOMainPortDefault, IOServiceMatching("DCPAVServiceProxy"), &iterator) == KERN_SUCCESS else { return nil }
        defer { IOObjectRelease(iterator) }
        while case let entry = IOIteratorNext(iterator), entry != 0 {
            defer { IOObjectRelease(entry) }
            let location = IORegistryEntryCreateCFProperty(entry, "Location" as CFString, nil, 0)?.takeRetainedValue() as? String
            if location == "External", let service = IOAVServiceCreateWithService(nil, entry)?.takeRetainedValue() {
                return Monitor(service: service)
            }
        }
        return nil
    }

    private func write(_ body: [UInt8]) -> Bool {
        var packet = [0x80 | UInt8(body.count)] + body
        packet.append(packet.reduce(0x6E ^ 0x51, ^))
        let result = IOAVServiceWriteI2C(service, 0x37, 0x51, &packet, UInt32(packet.count))
        usleep(60_000)
        return result == KERN_SUCCESS
    }

    private func request(_ body: [UInt8], replySize: Int) -> [UInt8]? {
        Self.lock.lock()
        defer { Self.lock.unlock() }
        for _ in 0..<5 {
            guard write(body) else { continue }
            var reply = [UInt8](repeating: 0, count: replySize)
            let result = IOAVServiceReadI2C(service, 0x37, 0x51, &reply, UInt32(replySize))
            usleep(30_000)
            let length = Int(reply[1] & 0x7F)
            guard result == KERN_SUCCESS, reply[0] == 0x6E, length + 3 <= replySize,
                  reply[0..<(length + 2)].reduce(0x50, ^) == reply[length + 2] else { continue }
            return Array(reply[2..<(length + 2)])
        }
        return nil
    }

    func currentInput() -> UInt8? {
        guard let reply = request([0x01, Self.inputSource], replySize: 12),
              reply.count == 8, reply[0] == 0x02, reply[1] == 0, reply[2] == Self.inputSource else { return nil }
        return reply[7]
    }

    func switchInput(to code: UInt8) -> Bool {
        Self.lock.lock()
        defer { Self.lock.unlock() }
        return write([0x03, Self.inputSource, 0x00, code])
    }

    /// 모니터가 스스로 알려 주는 입력 코드 목록, 예: "60(0F 10 11 12)".
    func supportedInputs() -> [UInt8]? {
        var bytes: [UInt8] = []
        while true {
            guard let reply = request([0xF3, UInt8(bytes.count >> 8), UInt8(bytes.count & 0xFF)], replySize: 38),
                  reply.count >= 3, reply[0] == 0xE3 else { return nil }
            if reply.count == 3 { break }
            bytes += reply[3...]
        }
        let text = String(decoding: bytes, as: UTF8.self)
        guard let match = text.firstMatch(of: /[\s(]60\(([0-9A-Fa-f ]+)\)/) else { return nil }
        return match.1.split(separator: " ").compactMap { UInt8($0, radix: 16) }
    }
}

// MARK: - 마우스 (Logitech MX Master 3, 블루투스 직접 연결)

/// 마우스는 지금 연결된 컴퓨터에서만 다른 번호로 보낼 수 있다. 입력 모니터링 권한이 필요하다.
final class Mouse {
    enum SendResult { case sent, alreadyThere, notHere, noPermission, failed }

    private static let runLoopMode = "MonitorSwitch.mouse" as CFString
    private let device: IOHIDDevice
    private let buffer = UnsafeMutablePointer<UInt8>.allocate(capacity: 64)
    private var reply: [UInt8]?

    private init(device: IOHIDDevice) { self.device = device }

    static var isPermitted: Bool { IOHIDCheckAccess(kIOHIDRequestTypeListenEvent) == kIOHIDAccessTypeGranted }

    private static func open() -> (mouse: Mouse?, problem: SendResult) {
        let manager = IOHIDManagerCreate(kCFAllocatorDefault, 0)
        IOHIDManagerSetDeviceMatching(manager, [kIOHIDVendorIDKey: 0x046D, kIOHIDProductIDKey: 0xB023] as CFDictionary)
        guard let device = (IOHIDManagerCopyDevices(manager) as? Set<IOHIDDevice>)?.first else { return (nil, .notHere) }
        guard isPermitted else {
            IOHIDRequestAccess(kIOHIDRequestTypeListenEvent)
            return (nil, .noPermission)
        }
        guard IOHIDDeviceOpen(device, 0) == kIOReturnSuccess else { return (nil, .failed) }
        let mouse = Mouse(device: device)
        IOHIDDeviceRegisterInputReportCallback(device, mouse.buffer, 64, { context, _, _, _, id, bytes, count in
            // 0x0B는 우리가 보낸 요청의 표시. 다른 프로그램(Logi Options+)의 응답은 거른다.
            if id == 0x11, count >= 7, bytes[3] & 0x0F == 0x0B {
                Unmanaged<Mouse>.fromOpaque(context!).takeUnretainedValue().reply = Array(UnsafeBufferPointer(start: bytes, count: count))
            }
        }, Unmanaged.passUnretained(mouse).toOpaque())
        IOHIDDeviceScheduleWithRunLoop(device, CFRunLoopGetCurrent(), runLoopMode)
        return (mouse, .sent)
    }

    private func close() {
        IOHIDDeviceUnscheduleFromRunLoop(device, CFRunLoopGetCurrent(), Self.runLoopMode)
        IOHIDDeviceClose(device, 0)
        buffer.deallocate()
    }

    /// HID++ 2.0 메시지
    private func send(feature: UInt8, function: UInt8, _ arguments: [UInt8]) -> Bool {
        var report = [0x11, 0xFF, feature, function << 4 | 0x0B] + arguments
        report += [UInt8](repeating: 0, count: 20 - report.count)
        return IOHIDDeviceSetReport(device, kIOHIDReportTypeOutput, 0x11, report, report.count) == kIOReturnSuccess
    }

    private func ask(feature: UInt8, function: UInt8, _ arguments: [UInt8] = []) -> [UInt8]? {
        for _ in 0..<2 {
            reply = nil
            guard send(feature: feature, function: function, arguments) else { continue }
            let deadline = Date().addingTimeInterval(1)
            while reply == nil, Date() < deadline { CFRunLoopRunInMode(CFRunLoopMode(Self.runLoopMode), 0.05, true) }
            if let reply, reply[2] == feature { return Array(reply[4...]) }
        }
        return nil
    }

    /// CHANGE_HOST(0x1814) 기능의 위치와 현재 번호(1부터)
    private func changeHost() -> (feature: UInt8, current: Int)? {
        guard let feature = ask(feature: 0, function: 0, [0x18, 0x14])?[0], feature != 0,
              let info = ask(feature: feature, function: 0) else { return nil }
        return (feature, Int(info[1]) + 1)
    }

    static func currentHost() -> Int? {
        guard let mouse = open().mouse else { return nil }
        defer { mouse.close() }
        return mouse.changeHost()?.current
    }

    static func send(to host: Int) -> SendResult {
        let (opened, problem) = open()
        guard let mouse = opened else { return problem }
        defer { mouse.close() }
        guard let info = mouse.changeHost() else { return .failed }
        if info.current == host { return .alreadyThere }
        return mouse.send(feature: info.feature, function: 1, [UInt8(host - 1)]) ? .sent : .failed
    }
}

// MARK: - 키보드

/// 한성 블루투스 키보드가 이 컴퓨터에 연결되고 끊기는 것을 알려 준다. 키 입력은 읽지 않는다.
final class KeyboardWatcher {
    private let manager = IOHIDManagerCreate(kCFAllocatorDefault, 0)
    private var connected: Bool
    private let onChange: (Bool) -> Void

    init(onChange: @escaping (Bool) -> Void) {
        self.onChange = onChange
        // 이 키보드는 Apple 키보드의 번호를 빌려 쓰므로 이름도 확인한다. 이름은 matching 조건으로 쓸 수 없다.
        IOHIDManagerSetDeviceMatching(manager, [kIOHIDVendorIDKey: 0x05AC, kIOHIDProductIDKey: 0x0220] as CFDictionary)
        connected = (IOHIDManagerCopyDevices(manager) as? Set<IOHIDDevice> ?? []).contains(where: Self.isKeyboard)
        let context = Unmanaged.passUnretained(self).toOpaque()
        IOHIDManagerRegisterDeviceMatchingCallback(manager, { context, _, _, device in
            guard KeyboardWatcher.isKeyboard(device) else { return }
            Unmanaged<KeyboardWatcher>.fromOpaque(context!).takeUnretainedValue().update(true)
        }, context)
        IOHIDManagerRegisterDeviceRemovalCallback(manager, { context, _, _, device in
            guard KeyboardWatcher.isKeyboard(device) else { return }
            Unmanaged<KeyboardWatcher>.fromOpaque(context!).takeUnretainedValue().update(false)
        }, context)
        IOHIDManagerScheduleWithRunLoop(manager, CFRunLoopGetMain(), CFRunLoopMode.commonModes.rawValue)
    }

    private static func isKeyboard(_ device: IOHIDDevice) -> Bool {
        IOHIDDeviceGetProperty(device, kIOHIDProductKey as CFString) as? String == "HANSUNG BT5.2 KB"
    }

    private func update(_ now: Bool) {
        guard now != connected else { return }
        connected = now
        log.notice("키보드 \(now ? "연결됨" : "끊김", privacy: .public)")
        onChange(now)
    }
}

// MARK: - 포트 목록과 이름

enum Ports {
    private static let standard: [(code: UInt8, name: String)] = [
        (0x0F, "DP 1"), (0x10, "DP 2"), (0x11, "HDMI 1"), (0x12, "HDMI 2"),
    ]

    /// 모니터가 알려 준 목록은 저장해 두고 다시 쓴다. 알려 주지 않으면 표준 포트를 보여 준다.
    static func load() -> [UInt8] {
        if let saved = UserDefaults.standard.array(forKey: "ports") as? [Int], !saved.isEmpty {
            return saved.map(UInt8.init)
        }
        guard let inputs = Monitor.find()?.supportedInputs() else { return standard.map(\.code) }
        let known = standard.map(\.code).filter(inputs.contains)
        let codes = known + inputs.filter { !known.contains($0) }
        UserDefaults.standard.set(codes.map(Int.init), forKey: "ports")
        return codes
    }

    static func defaultName(_ code: UInt8) -> String {
        standard.first { $0.code == code }?.name ?? tr("otherInput", String(format: "0x%02X", code))
    }

    /// 전환할 때 보낼 번호. DX320UHD60은 HDMI 1을 0x11로 알려 주지만 0x12를 받아야 HDMI 1로 간다(0x11은 DP 1로 감).
    static func writeCode(_ code: UInt8) -> UInt8 { code == 0x11 ? 0x12 : code }

    static func name(_ code: UInt8) -> String {
        UserDefaults.standard.string(forKey: "name.\(code)") ?? defaultName(code)
    }

    /// 기본 이름은 저장하지 않아야 언어를 바꿀 때 함께 바뀐다.
    static func rename(_ code: UInt8, to name: String) {
        UserDefaults.standard.set(name.isEmpty || name == defaultName(code) ? nil : name, forKey: "name.\(code)")
    }

    /// 이 포트로 전환할 때 마우스를 보낼 번호(1~3). 0이면 보내지 않는다.
    static func mouseHost(_ code: UInt8) -> Int { UserDefaults.standard.integer(forKey: "mouse.\(code)") }

    static func setMouseHost(_ code: UInt8, to host: Int) { UserDefaults.standard.set(host, forKey: "mouse.\(code)") }

    /// 키보드가 이 컴퓨터에 연결되면 모니터를 불러올 포트. 이 컴퓨터가 꽂힌 포트이며, 없으면 키보드를 따라가지 않는다.
    static var keyboardPort: UInt8? {
        get { (UserDefaults.standard.object(forKey: "keyboardPort") as? Int).map(UInt8.init) }
        set { UserDefaults.standard.set(newValue.map { Int($0) }, forKey: "keyboardPort") }
    }

    /// 단축키를 쓸지. 따로 끄지 않았으면 쓴다.
    static var usesHotKeys: Bool {
        get { UserDefaults.standard.object(forKey: "usesHotKeys") as? Bool ?? true }
        set { UserDefaults.standard.set(newValue, forKey: "usesHotKeys") }
    }

    static var hidden: Set<UInt8> {
        get { Set((UserDefaults.standard.array(forKey: "hidden") as? [Int] ?? []).map(UInt8.init)) }
        set { UserDefaults.standard.set(newValue.map(Int.init), forKey: "hidden") }
    }
}

// MARK: - 설치

/// dmg에서 끌어다 놓는 설치에는 설치 프로그램이 없으므로, 이전 앱을 끄는 일 등을 앱이 직접 한다.
enum Install {
    private static let path = Bundle.main.bundlePath

    static var isInApplications: Bool {
        path.hasPrefix("/Applications/") || path.hasPrefix(NSHomeDirectory() + "/Applications/")
    }

    /// dmg 안에서 바로 열었다. 내려받은 앱을 옮기지 않고 열면 macOS가 임시 위치(AppTranslocation)에서 실행한다.
    static var isTemporary: Bool { path.hasPrefix("/Volumes/") || path.contains("/AppTranslocation/") }

    static func askToMove() {
        let alert = NSAlert()
        alert.messageText = tr("moveTitle")
        alert.informativeText = tr("moveDetail")
        alert.addButton(withTitle: tr("ok"))
        NSApp.activate()
        alert.runModal()
    }

    /// 다른 폴더에서 실행 중인 이전 버전을 끈다. 함께 켜져 있으면 단축키와 마우스 전환이 겹친다.
    static func quitOthers() {
        let others = NSRunningApplication.runningApplications(withBundleIdentifier: Bundle.main.bundleIdentifier ?? "")
            .filter { $0.processIdentifier != getpid() }
        others.forEach { $0.terminate() }
        let deadline = Date().addingTimeInterval(3)
        while others.contains(where: { kill($0.processIdentifier, 0) == 0 }), Date() < deadline { usleep(50_000) }
        others.filter { kill($0.processIdentifier, 0) == 0 }.forEach { $0.forceTerminate() }
    }
}

// MARK: - 로그인할 때 자동 실행

enum LoginItem {
    private static let turnedOffKey = "loginItemTurnedOff"
    private static let versionKey = "loginItemVersion"

    static var isEnabled: Bool { SMAppService.mainApp.status == .enabled }

    /// 실패하면 이유를 돌려준다.
    static func set(_ enabled: Bool) -> String? {
        do {
            if enabled { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() }
            UserDefaults.standard.set(!enabled, forKey: turnedOffKey)
            log.notice("자동 실행 \(enabled ? "켬" : "끔", privacy: .public)")
        } catch {
            log.error("자동 실행 변경 실패: \(error.localizedDescription, privacy: .public)")
            return error.localizedDescription
        }
        return approvalHint
    }

    static var approvalHint: String? { SMAppService.mainApp.status == .requiresApproval ? tr("allowLoginItem") : nil }

    /// 새 버전을 설치하고 처음 열 때 켠다. 이전 앱을 지우고 새로 넣으면 등록이 사라질 수 있어 버전마다 한 번 확인한다.
    /// 사용자가 앱이나 시스템 설정에서 꺼 두었으면 그대로 둔다. 빌드 폴더의 앱은 등록하지 않는다.
    static func enableAfterInstall() {
        let version = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String
        guard Install.isInApplications, UserDefaults.standard.string(forKey: versionKey) != version else { return }
        if !UserDefaults.standard.bool(forKey: turnedOffKey), ![.enabled, .requiresApproval].contains(SMAppService.mainApp.status) {
            guard set(true) == nil else { return }
        }
        UserDefaults.standard.set(version, forKey: versionKey)
    }

    /// 로그인 항목으로 실행되었다. applicationDidFinishLaunching 안에서만 알 수 있다.
    static var launchedAtLogin: Bool {
        guard let event = NSAppleEventManager.shared().currentAppleEvent, event.eventID == AEEventID(kAEOpenApplication) else { return false }
        return event.paramDescriptor(forKeyword: AEKeyword(keyAEPropData))?.enumCodeValue == OSType(keyAELaunchedAsLogInItem)
    }
}

// MARK: - 패널과 설정이 함께 쓰는 상태

final class AppState: ObservableObject {
    struct Port: Identifiable {
        let id: UInt8
        /// 단축키 숫자. 포트를 숨겨도 다른 포트의 숫자는 바뀌지 않는다.
        let number: Int
        let name: String
        let mouseHost: Int
        let followsKeyboard: Bool
    }

    let codes = Ports.load()
    @Published private(set) var ports: [Port] = []
    @Published private(set) var current: UInt8?
    /// 이 포트로 바꾸는 중이다.
    @Published private(set) var switching: UInt8?
    @Published private(set) var monitorProblem = ""
    @Published private(set) var mouseProblem = ""
    /// 권한이 없어 마우스를 보내지 못했다. 자세한 안내는 설정에서만 보여 준다.
    @Published private(set) var mouseBlocked = false
    @Published private(set) var mousePermitted = Mouse.isPermitted
    /// 다른 앱이 쓰고 있어 등록하지 못한 단축키
    @Published var hotKeyProblem = ""
    @Published private(set) var startsAtLogin = LoginItem.isEnabled
    @Published private(set) var loginItemProblem = ""
    @Published var usesHotKeys = Ports.usesHotKeys {
        didSet {
            Ports.usesHotKeys = usesHotKeys
            onHotKeysChange()
        }
    }
    var onHotKeysChange = {}
    @Published var language = L10n.current {
        didSet {
            L10n.chosen = language
            // 이미 떠 있는 경고는 예전 언어로 적혀 있으므로 지우거나 다시 쓴다.
            mouseProblem = ""
            monitorProblem = current == nil && switching == nil ? tr("monitorSilent") : ""
            if !loginItemProblem.isEmpty { loginItemProblem = LoginItem.approvalHint ?? "" }
            reloadPorts()
            onLanguageChange()
        }
    }
    var onLanguageChange = {}
    /// 패널에서 누른 전환이 끝났다.
    var onSwitched = {}

    private var check: DispatchWorkItem?
    private var poll: Timer?
    private var isPolling = false
    private var lastPolled: UInt8?
    private var lastTick = Date()
    private var followAttemptsLeft = 0
    private var keyboard: KeyboardWatcher?

    init() { reloadPorts() }

    func watchKeyboard() {
        keyboard = KeyboardWatcher { [unowned self] in keyboardChanged(connected: $0) }
    }

    /// 키보드가 넘어오면 모니터를 불러온다. 떠날 때는 pollMonitor가 모니터를 보고 마우스를 보낸다.
    private func keyboardChanged(connected: Bool) {
        guard connected, let home = Ports.keyboardPort else { return }
        refresh()
        if current != home { switchInput(to: home, withMouse: false) }
    }

    func watchMonitor() {
        poll = Timer.scheduledTimer(withTimeInterval: 3, repeats: true) { [unowned self] _ in pollMonitor() }
    }

    /// 다른 컴퓨터가 모니터를 가져가면, 그 포트의 번호로 마우스를 보낸다. 키보드, 트레이, 모니터 버튼 중 무엇으로 바꿨든 같다.
    /// 모니터가 답하지 않으면 화면이 잠깐 멈추므로 다른 스레드에서 읽는다.
    private func pollMonitor() {
        // 잠자기에서 깨어났다면 그사이 바뀐 입력은 따라가지 않는다.
        if Date().timeIntervalSince(lastTick) > 30 { lastPolled = nil }
        lastTick = Date()
        guard Ports.keyboardPort != nil, check == nil, !isPolling else { return }
        isPolling = true
        DispatchQueue.global(qos: .utility).async { [self] in
            let input = Monitor.find()?.currentInput()
            DispatchQueue.main.async { [self] in
                isPolling = false
                if let input, check == nil { follow(input) }
            }
        }
    }

    private func follow(_ input: UInt8) {
        guard let home = Ports.keyboardPort, codes.contains(input) else { return }
        if input != current { show(input) }
        if input == home {
            followAttemptsLeft = 0
        } else if lastPolled == home {
            log.notice("모니터가 \(Ports.defaultName(input), privacy: .public)(으)로 이동, 마우스 \(Ports.mouseHost(input))번")
            followAttemptsLeft = 3
        }
        lastPolled = input
        guard followAttemptsLeft > 0 else { return }
        followAttemptsLeft = sendMouse(along: input, following: true) == .failed ? followAttemptsLeft - 1 : 0
    }

    func setKeyboardPort(_ code: UInt8?) {
        Ports.keyboardPort = code
        reloadPorts()
    }

    private func reloadPorts() {
        let hidden = Ports.hidden
        let keyboardPort = Ports.keyboardPort
        ports = codes.enumerated().filter { !hidden.contains($1) }.map { Port(id: $1, number: $0 + 1, name: Ports.name($1), mouseHost: Ports.mouseHost($1),
                 followsKeyboard: $1 == keyboardPort) }
    }

    func refresh() {
        show(Monitor.find()?.currentInput())
    }

    /// 마우스를 함께 보내도록 해 두었는데 권한이 없다.
    var needsPermission: Bool { !mousePermitted && ports.contains { $0.mouseHost != 0 } }

    func setStartsAtLogin(_ enabled: Bool) {
        loginItemProblem = LoginItem.set(enabled) ?? ""
        startsAtLogin = LoginItem.isEnabled
    }

    func refreshLoginItem() {
        startsAtLogin = LoginItem.isEnabled
        if startsAtLogin { loginItemProblem = "" }
    }

    func refreshPermission() { mousePermitted = Mouse.isPermitted }

    /// 설정에서 확인할 것이 있으면 톱니바퀴에 점을 붙인다.
    var needsAttention: Bool { needsPermission || !hotKeyProblem.isEmpty }

    var problem: String {
        [monitorProblem, mouseProblem, ports.isEmpty ? tr("noPorts") : ""].filter { !$0.isEmpty }.joined(separator: "\n")
    }

    private func show(_ input: UInt8?) {
        current = input
        monitorProblem = input == nil ? tr("monitorSilent") : ""
    }

    /// 패널을 열 때 현재 입력을 다시 읽는다. 전환을 확인하는 중이면 그 결과를 기다린다.
    func refreshUnlessSwitching() {
        if check == nil { refresh() }
    }

    func switchInput(to code: UInt8, withMouse: Bool = true, fromPanel: Bool = false) {
        check?.cancel()
        check = nil
        switching = nil
        monitorProblem = ""
        mouseProblem = ""
        mouseBlocked = false
        guard Monitor.find()?.switchInput(to: Ports.writeCode(code)) == true else {
            NSSound.beep()
            monitorProblem = tr("sendFailed")
            return
        }
        switching = code
        if withMouse { sendMouse(along: code) }
        scheduleCheck(of: code, attemptsLeft: 4, fromPanel: fromPanel)
    }

    /// 모니터가 신호를 찾다가 되돌아올 수 있어 잠시 뒤에 실제 입력을 다시 읽는다. 전환 직후에는 답이 없을 때가 있어 몇 번 더 묻는다.
    private func scheduleCheck(of code: UInt8, attemptsLeft: Int, fromPanel: Bool) {
        let work = DispatchWorkItem { [self] in
            check = nil
            refresh()
            if current == nil, attemptsLeft > 1 {
                monitorProblem = ""
                scheduleCheck(of: code, attemptsLeft: attemptsLeft - 1, fromPanel: fromPanel)
                return
            }
            switching = nil
            if let current, current != code {
                monitorProblem = tr("notSwitched", Ports.name(code))
            } else if current == code, fromPanel, mouseProblem.isEmpty {
                onSwitched()
            }
        }
        check = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 4, execute: work)
    }

    @discardableResult
    private func sendMouse(along code: UInt8, following: Bool = false) -> Mouse.SendResult? {
        let host = Ports.mouseHost(code)
        guard host != 0 else { return nil }
        let result = Mouse.send(to: host)
        log.notice("마우스 \(host)번으로 보내기: \(String(describing: result), privacy: .public)")
        mouseBlocked = result == .noPermission
        refreshPermission()
        switch result {
        case .sent, .alreadyThere: mouseProblem = ""
        // 이 컴퓨터로 불러올 때는 마우스를 가진 컴퓨터가 보내 주고, 뒤따라 보낼 때는 이미 떠났을 수 있다.
        case .notHere where following || code == Ports.keyboardPort: mouseProblem = ""
        case .notHere: mouseProblem = tr("mouseNotHere")
        case .noPermission: mouseProblem = tr("mouseBlocked")
        case .failed: mouseProblem = tr("mouseFailed")
        }
        return result
    }

    func setMouseHost(_ code: UInt8, to host: Int) {
        Ports.setMouseHost(code, to: host)
        reloadPorts()
    }

    func setHidden(_ code: UInt8, _ hidden: Bool) {
        if hidden { Ports.hidden.insert(code) } else { Ports.hidden.remove(code) }
        reloadPorts()
    }

    func rename(_ code: UInt8) {
        let field = NSTextField(frame: NSRect(x: 0, y: 0, width: 240, height: 24))
        field.stringValue = Ports.name(code)
        let alert = NSAlert()
        alert.messageText = tr("renameTitle", Ports.defaultName(code))
        alert.informativeText = tr("renameHint")
        alert.accessoryView = field
        alert.addButton(withTitle: tr("save"))
        alert.addButton(withTitle: tr("cancel"))
        alert.window.initialFirstResponder = field
        NSApp.activate()
        if alert.runModal() == .alertFirstButtonReturn {
            Ports.rename(code, to: field.stringValue.trimmingCharacters(in: .whitespaces))
            reloadPorts()
        }
    }
}

// MARK: - 모양

/// 두 앱이 함께 쓰는 색(windows/Theme.cs와 같은 값). 시스템의 밝은/어두운 모드를 따른다.
enum Theme {
    static let back = color(0xF5F6F8, 0x1D1E22)
    static let card = color(0xFFFFFF, 0x292B30)
    static let hover = color(0xF1F2F5, 0x35383F)
    static let pressed = color(0xE6E8ED, 0x3D4048)
    static let border = color(0xE2E5EB, 0x3C3F47)
    static let field = color(0xCDD2DB, 0x555963)
    static let text = color(0x171A21, 0xF5F6F8)
    static let subText = color(0x5C6370, 0xABB0BB)
    static let accent = color(0x2B5FE3, 0x3D6EE8)
    static let accentText = color(0x2B5FE3, 0x9DB9FF)
    static let tint = color(0xE7EEFF, 0x2D3A5C)
    static let badge = color(0xECEEF2, 0x3D4048)
    static let track = color(0xA3AAB8, 0x6D7380)
    static let warnBack = color(0xFFF3D6, 0x40351E)
    static let warn = color(0x9A5B00, 0xFFC65C)
    static let good = color(0x157A4A, 0x5CCB94)
    static let dot = color(0xF08C00, 0xF08C00)

    static let windowBack = nsColor(0xF5F6F8, 0x1D1E22)
    static let windowCard = nsColor(0xFFFFFF, 0x292B30)

    private static func color(_ light: Int, _ dark: Int) -> Color { Color(nsColor: nsColor(light, dark)) }

    private static func nsColor(_ light: Int, _ dark: Int) -> NSColor {
        NSColor(name: nil) { appearance in
            let value = appearance.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua ? dark : light
            return NSColor(srgbRed: CGFloat(value >> 16) / 255, green: CGFloat(value >> 8 & 0xFF) / 255, blue: CGFloat(value & 0xFF) / 255, alpha: 1)
        }
    }
}

/// 누르는 동안과 마우스를 올렸을 때 배경을 바꾼다.
struct HoverStyle: ButtonStyle {
    var radius: CGFloat = 8
    /// 올리지 않았을 때의 배경. 있으면 마우스를 올려도 바꾸지 않는다.
    var fill: Color?
    @State var hovered = false

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .background(fill ?? (configuration.isPressed ? Theme.pressed : hovered ? Theme.hover : .clear), in: .rect(cornerRadius: radius))
            .contentShape(.rect)
            .onHover { hovered = $0 }
    }
}

struct WarningBar: View {
    let text: String

    var body: some View {
        HStack(alignment: .top, spacing: 10) {
            Image(systemName: "exclamationmark.triangle").foregroundStyle(Theme.warn)
            Text(text).foregroundStyle(Theme.text).fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 0)
        }
        .font(.system(size: 13))
        .padding(.horizontal, 14).padding(.vertical, 12)
        .background(Theme.warnBack, in: .rect(cornerRadius: 10))
    }
}

/// 글이 왼쪽, 스위치가 오른쪽
struct SwitchStyle: ToggleStyle {
    func makeBody(configuration: Configuration) -> some View {
        Button { configuration.isOn.toggle() } label: {
            HStack(spacing: 12) {
                configuration.label
                Capsule().fill(configuration.isOn ? Theme.accent : Theme.track).frame(width: 38, height: 22)
                    .overlay(alignment: configuration.isOn ? .trailing : .leading) { Circle().fill(.white).frame(width: 16, height: 16).padding(3) }
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityRepresentation { Toggle(isOn: configuration.$isOn) { configuration.label } }
    }
}

/// 눌러서 하나를 고르는 버튼
struct DropMenu<Value: Hashable>: View {
    let title: String
    let options: [(value: Value, name: String)]
    @Binding var selection: Value

    var body: some View {
        Menu {
            Picker(title, selection: $selection) {
                ForEach(options, id: \.value) { Text($0.name).tag($0.value) }
            }
            .pickerStyle(.inline).labelsHidden()
        } label: {
            HStack(spacing: 4) {
                Text(options.first { $0.value == selection }?.name ?? "").font(.system(size: 13)).foregroundStyle(Theme.text).lineLimit(1)
                Spacer(minLength: 0)
                Image(systemName: "chevron.down").font(.system(size: 9, weight: .semibold)).foregroundStyle(Theme.subText)
            }
            .padding(.leading, 11).padding(.trailing, 9)
            .frame(width: 112, height: 30)
            .background(Theme.card, in: .rect(cornerRadius: 8))
            .overlay { RoundedRectangle(cornerRadius: 8).strokeBorder(Theme.field) }
            .contentShape(.rect)
        }
        .menuStyle(.button).buttonStyle(.plain).menuIndicator(.hidden)
        .fixedSize()
        .accessibilityLabel(title)
    }
}

// MARK: - 패널

/// 트레이 아이콘을 누르면 열리는 패널의 내용
struct PanelView: View {
    @ObservedObject var state: AppState
    let openSettings: () -> Void
    let rename: (UInt8) -> Void

    var body: some View {
        VStack(spacing: 0) {
            if !state.problem.isEmpty { WarningBar(text: state.problem).padding(.bottom, 6) }
            ForEach(state.ports) { PortRow(state: state, port: $0, rename: rename) }
            Theme.border.frame(height: 1).padding(.top, 6)
            HStack {
                Text(state.usesHotKeys ? tr("hotKeyHint", "⌃⌥⇧") : "").font(.system(size: 12)).foregroundStyle(Theme.subText)
                Spacer()
                Button(action: openSettings) {
                    Image(systemName: "gearshape").font(.system(size: 16)).foregroundStyle(Theme.text).frame(width: 36, height: 36)
                        .overlay(alignment: .topTrailing) {
                            if state.needsAttention { Circle().fill(Theme.dot).frame(width: 7, height: 7).padding(5) }
                        }
                }
                .buttonStyle(HoverStyle())
                .keyboardShortcut(",")
                .help(state.needsAttention ? tr("settingsAttention") : tr("settings"))
                .accessibilityLabel(state.needsAttention ? tr("settingsAttention") : tr("settings"))
            }
            .padding(.leading, 10).padding(.trailing, 6).padding(.top, 4)
        }
        .padding(.horizontal, 8).padding(.top, 8).padding(.bottom, 4)
        .frame(width: 320)
        .typesettingLanguage(L10n.typesetting)
        .background(Theme.card, in: .rect(cornerRadius: 14))
        .overlay { RoundedRectangle(cornerRadius: 14).strokeBorder(Theme.border) }
    }
}

/// 포트 하나. 왼쪽은 단축키 숫자. 오른쪽의 ⋯를 누르거나 오른쪽 클릭하면 메뉴가 나온다.
struct PortRow: View {
    @ObservedObject var state: AppState
    let port: AppState.Port
    let rename: (UInt8) -> Void

    private var isCurrent: Bool { port.id == state.current }

    private var detail: String {
        if port.id == state.switching { return tr("switching") }
        return [port.name == Ports.defaultName(port.id) ? "" : Ports.defaultName(port.id),
                port.mouseHost == 0 ? "" : tr("mouseDetail", "\(port.mouseHost)"),
                port.followsKeyboard ? tr("thisComputer") : ""].filter { !$0.isEmpty }.joined(separator: " · ")
    }

    var body: some View {
        Button { state.switchInput(to: port.id, fromPanel: true) } label: {
            HStack(spacing: 12) {
                Text("\(port.number)").font(.system(size: 14, weight: .bold))
                    .foregroundStyle(isCurrent ? .white : Theme.text)
                    .frame(width: 28, height: 28)
                    .background(isCurrent ? Theme.accent : Theme.badge, in: .rect(cornerRadius: 8))
                VStack(alignment: .leading, spacing: 2) {
                    Text(port.name).font(.system(size: 14, weight: .bold)).foregroundStyle(Theme.text)
                    if !detail.isEmpty { Text(detail).font(.system(size: 12)).foregroundStyle(Theme.subText) }
                }
                .lineLimit(1)
                Spacer(minLength: 0)
                if isCurrent { Image(systemName: "checkmark").font(.system(size: 13, weight: .semibold)).foregroundStyle(Theme.accentText) }
            }
            .padding(.leading, 10).padding(.trailing, 46)
            .frame(height: 54)
        }
        .buttonStyle(HoverStyle(radius: 10, fill: isCurrent ? Theme.tint : nil))
        .accessibilityValue(isCurrent ? tr("currentInput") : "")
        .overlay(alignment: .trailing) {
            Menu { menuItems } label: {
                Image(systemName: "ellipsis").font(.system(size: 14)).foregroundStyle(Theme.subText).frame(width: 30, height: 30)
            }
            .menuStyle(.button).buttonStyle(HoverStyle()).menuIndicator(.hidden)
            .fixedSize()
            .padding(.trailing, 8)
            .accessibilityLabel(tr("more", port.name))
        }
        .contextMenu { menuItems }
    }

    @ViewBuilder private var menuItems: some View {
        Button(tr("rename")) { rename(port.id) }
        Picker(tr("mouseNumber"), selection: Binding(get: { port.mouseHost }, set: { state.setMouseHost(port.id, to: $0) })) {
            Text(tr("mouseNone")).tag(0)
            ForEach(1...3, id: \.self) { Text(tr("mouseHost", "\($0)")).tag($0) }
        }
        .pickerStyle(.menu)
        Toggle(tr("homePort"), isOn: Binding(get: { port.followsKeyboard }, set: { state.setKeyboardPort($0 ? port.id : nil) }))
        Button(tr("hidePort")) { state.setHidden(port.id, true) }
    }
}

/// 제목 표시줄이 없어도 키보드를 받는 창. 다른 앱을 앞에서 밀어내지 않는다.
final class TrayPanel: NSPanel {
    init(content: some View) {
        super.init(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: true)
        contentViewController = NSHostingController(rootView: content)
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        level = .popUpMenu
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        isReleasedWhenClosed = false
        hidesOnDeactivate = false
    }

    override var canBecomeKey: Bool { true }
    override func cancelOperation(_ sender: Any?) { close() }
    override func performClose(_ sender: Any?) { close() }
}

// MARK: - 처음 시작할 때 언어 고르기

/// 누르면 바로 정해진다.
struct LanguageView: View {
    let choose: (String) -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            Text(tr("chooseLanguage")).font(.system(size: 20, weight: .bold)).foregroundStyle(Theme.text).padding(.horizontal, 14)
            Text(tr("chooseLanguageHint")).font(.system(size: 13)).foregroundStyle(Theme.subText).padding(.horizontal, 14).padding(.top, 4).padding(.bottom, 12)
            ForEach(L10n.languages, id: \.code) { language in
                let isCurrent = language.code == L10n.current
                Button { choose(language.code) } label: {
                    HStack {
                        Text(language.name).font(.system(size: 14, weight: isCurrent ? .bold : .regular)).foregroundStyle(Theme.text)
                        Spacer()
                        if isCurrent { Image(systemName: "checkmark").font(.system(size: 13, weight: .semibold)).foregroundStyle(Theme.accentText) }
                    }
                    .padding(.horizontal, 14)
                    .frame(height: 42)
                }
                .buttonStyle(HoverStyle(radius: 10, fill: isCurrent ? Theme.tint : nil))
                .keyboardShortcut(isCurrent ? .defaultAction : nil)
            }
        }
        .typesettingLanguage(L10n.typesetting)
        .padding(.horizontal, 12).padding(.top, 8).padding(.bottom, 12)
        .frame(width: 320)
        .fixedSize(horizontal: false, vertical: true)
        .background(Theme.card)
    }
}

final class LanguageWindow: NSWindow {
    var onClose = {}

    override func close() {
        super.close()
        onClose()
    }
}

// MARK: - 설정

struct SettingsView: View {
    @ObservedObject var state: AppState
    let close: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            heading(tr("general"))
            card {
                Toggle(isOn: Binding(get: { state.startsAtLogin }, set: { state.setStartsAtLogin($0) })) {
                    row(tr("startup"), tr("startupDetail"))
                }
                .frame(height: 60)
                .overlay(alignment: .bottom) { line }
                Toggle(isOn: $state.usesHotKeys) { row(tr("hotKeys"), tr("hotKeyHint", "⌃⌥⇧")) }
                    .frame(height: 60)
                    .overlay(alignment: .bottom) { line }
                HStack(spacing: 12) {
                    Text(tr("language")).font(.system(size: 14))
                    Spacer()
                    DropMenu(title: tr("language"), options: L10n.languages.map { ($0.code, $0.name) }, selection: $state.language)
                }
                .frame(height: 45)
            }
            ForEach([state.loginItemProblem, state.hotKeyProblem].filter { !$0.isEmpty }, id: \.self) { WarningBar(text: $0) }
            heading(tr("ports"))
            card {
                HStack(spacing: 12) {
                    Text(tr("name"))
                    Spacer()
                    Text(tr("mouseColumn")).frame(width: 112, alignment: .leading)
                    Text(tr("show")).fixedSize().frame(width: 46, alignment: .trailing)
                }
                .font(.system(size: 12)).foregroundStyle(Theme.subText)
                .frame(height: 34)
                ForEach(state.codes, id: \.self) { code in
                    HStack(spacing: 12) {
                        Text(Ports.name(code)).font(.system(size: 14)).lineLimit(1)
                        Spacer()
                        DropMenu(title: "\(Ports.name(code)), \(tr("mouseNumber"))", options: [(0, tr("mouseNone"))] + (1...3).map { ($0, tr("mouseHost", "\($0)")) },
                                 selection: Binding(get: { Ports.mouseHost(code) }, set: { state.setMouseHost(code, to: $0) }))
                        Toggle(isOn: Binding(get: { !Ports.hidden.contains(code) }, set: { state.setHidden(code, !$0) })) { Color.clear.frame(width: 0, height: 22) }
                            .frame(width: 46, alignment: .trailing)
                            .accessibilityLabel(tr("showPort", Ports.name(code)))
                    }
                    .frame(height: 45)
                    .overlay(alignment: .top) { line }
                }
                HStack(spacing: 12) {
                    row(tr("homePort"), tr("homeDetail"))
                    DropMenu(title: tr("homePort"), options: [(UInt8?.none, tr("homeNone"))] + state.codes.map { (UInt8?.some($0), Ports.name($0)) },
                             selection: Binding(get: { Ports.keyboardPort }, set: { state.setKeyboardPort($0) }))
                }
                .frame(height: 60)
                .overlay(alignment: .top) { line }
            }
            heading(tr("mousePermission"))
            if state.mousePermitted {
                card {
                    HStack(spacing: 8) {
                        Image(systemName: "checkmark").font(.system(size: 12, weight: .bold)).foregroundStyle(Theme.good)
                        Text(tr("permitted")).font(.system(size: 13))
                        Spacer()
                    }
                    .frame(height: 42)
                }
            } else {
                WarningBar(text: tr("permissionNeeded"))
                Button {
                    NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_ListenEvent")!)
                } label: {
                    Text(tr("openSystemSettings")).font(.system(size: 14)).padding(.horizontal, 16).frame(height: 34)
                        .overlay { RoundedRectangle(cornerRadius: 8).strokeBorder(Theme.field) }
                }
                .buttonStyle(HoverStyle())
            }
            HStack {
                Text("MonitorSwitch \(Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "")").font(.system(size: 12)).foregroundStyle(Theme.subText)
                    .padding(.leading, 2)
                Spacer()
                Button(action: close) {
                    Text(tr("done")).font(.system(size: 14, weight: .medium)).foregroundStyle(.white).frame(width: 76, height: 34)
                }
                .buttonStyle(HoverStyle(fill: Theme.accent))
                .keyboardShortcut(.defaultAction)
            }
        }
        .toggleStyle(SwitchStyle())
        .typesettingLanguage(L10n.typesetting)
        .foregroundStyle(Theme.text)
        .padding(.horizontal, 20).padding(.top, 10).padding(.bottom, 20)
        .frame(width: 430)
        .fixedSize(horizontal: false, vertical: true)
        .background(Theme.back)
        .onExitCommand(perform: close)
    }

    private var line: some View { Theme.border.frame(height: 1).padding(.horizontal, -14) }

    private func heading(_ text: String) -> some View {
        Text(text).font(.system(size: 13, weight: .bold)).foregroundStyle(Theme.subText).padding(.leading, 2).padding(.bottom, -4)
    }

    private func row(_ title: String, _ detail: String) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(title).font(.system(size: 14))
            Text(detail).font(.system(size: 12)).foregroundStyle(Theme.subText)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func card(@ViewBuilder _ content: () -> some View) -> some View {
        VStack(spacing: 0, content: content)
            .padding(.horizontal, 14)
            .background(Theme.card)
            .clipShape(.rect(cornerRadius: 10))
            .overlay { RoundedRectangle(cornerRadius: 10).strokeBorder(Theme.border) }
    }
}

// MARK: - 앱

final class AppDelegate: NSObject, NSApplicationDelegate, NSWindowDelegate {
    private let statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
    private let state = AppState()
    private var hotKeys: [EventHotKeyRef?] = []
    private var outsideClicks: Any?
    private var panelClosedAt = Date.distantPast
    /// 패널의 위쪽 가운데. 경고가 생겨 높이가 바뀌어도 위쪽을 그대로 둔다.
    private var panelTop = NSPoint.zero

    private lazy var panel: TrayPanel = {
        let panel = TrayPanel(content: PanelView(state: state, openSettings: { [unowned self] in showSettings() }, rename: { [unowned self] in rename($0) }))
        panel.delegate = self
        return panel
    }()

    private lazy var settings: NSWindow = {
        let window = NSWindow(contentViewController: NSHostingController(rootView: SettingsView(state: state, close: { [unowned self] in settings.close() })))
        window.title = tr("settings")
        window.styleMask = [.titled, .closable, .miniaturizable]
        window.titlebarAppearsTransparent = true
        window.backgroundColor = Theme.windowBack
        window.isReleasedWhenClosed = false
        window.center()
        return window
    }()

    private var languageWindow: LanguageWindow?

    /// 처음 열 때 언어를 묻고 패널을 연다. 고르지 않고 닫으면 시스템의 언어로 정한다.
    private func askLanguage() {
        if languageWindow == nil {
            var choice = L10n.current
            let window = LanguageWindow(contentViewController: NSHostingController(rootView: LanguageView { [unowned self] in
                choice = $0
                languageWindow?.close()
            }))
            window.title = "MonitorSwitch"
            window.styleMask = [.titled, .closable]
            window.titlebarAppearsTransparent = true
            window.backgroundColor = Theme.windowCard
            window.isReleasedWhenClosed = false
            window.onClose = { [unowned self] in
                languageWindow = nil
                state.language = choice
                DispatchQueue.main.async { [self] in showPanel() }
            }
            window.center()
            languageWindow = window
        }
        NSApp.activate()
        languageWindow?.makeKeyAndOrderFront(nil)
    }

    private func makeTrayMenu() -> NSMenu {
        let menu = NSMenu()
        menu.addItem(withTitle: tr("settingsMenu"), action: #selector(showSettings), keyEquivalent: "").target = self
        menu.addItem(withTitle: tr("quit"), action: #selector(NSApplication.terminate), keyEquivalent: "")
        return menu
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        let launchedAtLogin = LoginItem.launchedAtLogin
        if Install.isTemporary {
            Install.askToMove()
            NSApp.terminate(nil)
            return
        }
        Install.quitOthers()
        let icon = Bundle.main.image(forResource: "menubar")
        icon?.isTemplate = true
        statusItem.button?.image = icon
        statusItem.button?.target = self
        statusItem.button?.action = #selector(clickTray)
        statusItem.button?.sendAction(on: [.leftMouseDown, .rightMouseDown])
        applyLanguage()
        installHotKeyHandler()
        registerHotKeys()
        state.onHotKeysChange = { [unowned self] in registerHotKeys() }
        state.onLanguageChange = { [unowned self] in
            applyLanguage()
            registerHotKeys()
            settings.title = tr("settings")
        }
        state.onSwitched = { [unowned self] in panel.close() }
        state.watchKeyboard()
        state.watchMonitor()
        LoginItem.enableAfterInstall()
        state.refreshLoginItem()
        // 메뉴 막대에 아이콘이 자리 잡은 뒤에 그 아래에 연다.
        if launchedAtLogin { state.refresh() } else { DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) { [self] in showPanel() } }
    }

    private func applyLanguage() {
        statusItem.button?.image?.accessibilityDescription = tr("appTitle")
        statusItem.button?.toolTip = tr("appTitle")
        NSApp.mainMenu = makeMainMenu()
    }

    /// 이미 실행 중일 때 앱을 다시 열면 패널을 연다.
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows: Bool) -> Bool {
        showPanel()
        return false
    }

    /// 시스템 설정에서 권한이나 로그인 항목을 바꾸고 돌아왔을 때 설정의 표시를 고친다.
    func applicationDidBecomeActive(_ notification: Notification) {
        state.refreshPermission()
        state.refreshLoginItem()
    }

    /// 왼쪽 클릭은 패널, 오른쪽 클릭은 메뉴를 연다.
    @objc private func clickTray() {
        let event = NSApp.currentEvent
        if event?.type == .rightMouseDown || event?.modifierFlags.contains(.control) == true {
            panel.close()
            statusItem.menu = makeTrayMenu()
            statusItem.button?.performClick(nil)
            statusItem.menu = nil
        } else if panel.isVisible {
            panel.close()
        } else if Date().timeIntervalSince(panelClosedAt) > 0.25 {
            // 아이콘을 누르면서 패널이 먼저 닫혔다면 닫으려고 누른 것이다.
            showPanel()
        }
    }

    /// 트레이 아이콘 아래에 연다. onBuiltIn이면 내장 화면에 연다. 외장 모니터는 이미 다른 컴퓨터로 넘어갔을 수 있다.
    private func showPanel(onBuiltIn: Bool = false) {
        if L10n.chosen == nil, !onBuiltIn {
            askLanguage()
            return
        }
        let icon = statusItem.button?.window
        let builtIn = NSScreen.screens.first {
            ($0.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID).map { CGDisplayIsBuiltin($0) != 0 } ?? false
        }
        guard let screen = (onBuiltIn ? builtIn : nil) ?? icon?.screen ?? NSScreen.main else { return }
        let area = screen.visibleFrame
        // 아이콘이 이 화면에 없으면(자리가 모자라 가려졌을 때 등) 오른쪽 위에 연다.
        let x = icon.flatMap { $0.screen == screen ? $0.frame.midX : nil } ?? area.maxX
        panelTop = NSPoint(x: x, y: area.maxY - 8)
        placePanel(in: area)
        panel.makeKeyAndOrderFront(nil)
        if outsideClicks == nil {
            outsideClicks = NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown]) { [weak self] _ in self?.panel.close() }
        }
        // 모니터가 늦게 답해도 패널은 바로 보이게 한다.
        DispatchQueue.main.async { [self] in
            state.refreshPermission()
            state.refreshUnlessSwitching()
        }
    }

    private func placePanel(in area: NSRect) {
        let width = panel.frame.width
        panelTop.x = max(area.minX + 10 + width / 2, min(panelTop.x, area.maxX - 10 - width / 2))
        panel.setFrameTopLeftPoint(NSPoint(x: panelTop.x - width / 2, y: panelTop.y))
    }

    func windowDidResize(_ notification: Notification) {
        panel.setFrameTopLeftPoint(NSPoint(x: panelTop.x - panel.frame.width / 2, y: panelTop.y))
        panel.invalidateShadow()
    }

    func windowDidResignKey(_ notification: Notification) { panel.close() }

    func windowWillClose(_ notification: Notification) {
        panelClosedAt = Date()
        if let outsideClicks { NSEvent.removeMonitor(outsideClicks) }
        outsideClicks = nil
    }

    @objc private func showSettings() {
        panel.close()
        state.refreshPermission()
        state.refreshLoginItem()
        NSApp.activate()
        settings.deminiaturize(nil)
        settings.makeKeyAndOrderFront(nil)
    }

    private func rename(_ code: UInt8) {
        panel.close()
        state.rename(code)
        showPanel()
    }

    /// 단축키로 바꿀 때는 패널이 없으므로, 마우스를 못 보냈을 때만 이유를 보여 준다. 권한 문제면 설정을 연다.
    private func switchByHotKey(to code: UInt8) {
        state.switchInput(to: code)
        if state.mouseBlocked { showSettings() } else if !state.mouseProblem.isEmpty { showPanel(onBuiltIn: true) }
    }

    /// 메뉴 막대에는 나오지 않지만 단축키가 동작하려면 있어야 한다.
    private func makeMainMenu() -> NSMenu {
        let app = NSMenu()
        app.addItem(withTitle: tr("settingsMenu"), action: #selector(showSettings), keyEquivalent: ",").target = self
        app.addItem(withTitle: tr("close"), action: #selector(NSWindow.performClose), keyEquivalent: "w")
        app.addItem(withTitle: tr("quit"), action: #selector(NSApplication.terminate), keyEquivalent: "q")
        let edit = NSMenu(title: tr("edit"))
        edit.addItem(withTitle: tr("cut"), action: #selector(NSText.cut), keyEquivalent: "x")
        edit.addItem(withTitle: tr("copy"), action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        edit.addItem(withTitle: tr("paste"), action: #selector(NSText.paste), keyEquivalent: "v")
        edit.addItem(withTitle: tr("selectAll"), action: #selector(NSText.selectAll), keyEquivalent: "a")
        let main = NSMenu()
        for submenu in [app, edit] {
            let item = NSMenuItem()
            item.submenu = submenu
            main.addItem(item)
        }
        return main
    }

    /// 설정에 맞춰 단축키를 등록하거나 푼다. 끄면 다른 앱이 같은 단축키를 쓸 수 있다.
    private func registerHotKeys() {
        hotKeys.forEach { if let key = $0 { UnregisterEventHotKey(key) } }
        hotKeys = []
        var failed: [String] = []
        defer { state.hotKeyProblem = failed.isEmpty ? "" : tr("hotKeysTaken", failed.joined(separator: ", ")) }
        guard state.usesHotKeys else { return }
        let keys = [kVK_ANSI_1, kVK_ANSI_2, kVK_ANSI_3, kVK_ANSI_4, kVK_ANSI_5, kVK_ANSI_6, kVK_ANSI_7, kVK_ANSI_8, kVK_ANSI_9]
        for (index, key) in keys.prefix(state.codes.count).enumerated() {
            var ref: EventHotKeyRef?
            let status = RegisterEventHotKey(UInt32(key), UInt32(controlKey | optionKey | shiftKey),
                                             EventHotKeyID(signature: 0x4D495357, id: UInt32(index)),
                                             GetApplicationEventTarget(), 0, &ref)
            if status != noErr {
                log.error("단축키 \(index + 1) 등록 실패: \(status)")
                failed.append("⌃⌥⇧\(index + 1)")
            }
            hotKeys.append(ref)
        }
    }

    private func installHotKeyHandler() {
        var type = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
        InstallEventHandler(GetApplicationEventTarget(), { _, event, context in
            var id = EventHotKeyID()
            GetEventParameter(event, EventParamName(kEventParamDirectObject), EventParamType(typeEventHotKeyID),
                              nil, MemoryLayout<EventHotKeyID>.size, nil, &id)
            let app = Unmanaged<AppDelegate>.fromOpaque(context!).takeUnretainedValue()
            // 숨긴 포트의 단축키는 무시한다.
            if let port = app.state.ports.first(where: { $0.number == Int(id.id) + 1 }) { app.switchByHotKey(to: port.id) }
            return noErr
        }, 1, &type, Unmanaged.passUnretained(self).toOpaque(), nil)
    }
}

// MARK: - 시작점: 인자가 있으면 명령줄 도구, 없으면 앱

let arguments = CommandLine.arguments
if arguments.count == 2, arguments[1] == "list" {
    let current = Monitor.find()?.currentInput()
    for code in Ports.load() {
        print(code == current ? "*" : " ", String(format: "0x%02X", code), Ports.name(code))
    }
} else if arguments.count == 3, arguments[1] == "switch", let code = UInt8(arguments[2].replacing("0x", with: ""), radix: 16) {
    exit(Monitor.find()?.switchInput(to: code) == true ? 0 : 1)
} else if arguments.count == 2, arguments[1] == "mouse" {
    print(Mouse.currentHost().map { "마우스 번호: \($0)" } ?? "마우스가 응답하지 않음")
} else {
    let app = NSApplication.shared
    let delegate = AppDelegate()
    app.delegate = delegate
    app.setActivationPolicy(.accessory)
    app.run()
}
