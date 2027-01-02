import AppKit
import Carbon.HIToolbox
import IOKit
import IOKit.hid
import OSLog
import ServiceManagement
import SwiftUI

private let log = Logger(subsystem: "local.monitorswitch", category: "app")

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
        standard.first { $0.code == code }?.name ?? String(format: "기타 입력 0x%02X", code)
    }

    /// 전환할 때 보낼 번호. DX320UHD60은 HDMI 1을 0x11로 알려 주지만 0x12를 받아야 HDMI 1로 간다(0x11은 DP 1로 감).
    static func writeCode(_ code: UInt8) -> UInt8 { code == 0x11 ? 0x12 : code }

    static func name(_ code: UInt8) -> String {
        UserDefaults.standard.string(forKey: "name.\(code)") ?? defaultName(code)
    }

    static func rename(_ code: UInt8, to name: String) {
        UserDefaults.standard.set(name.isEmpty ? nil : name, forKey: "name.\(code)")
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
        alert.messageText = "MonitorSwitch를 응용 프로그램 폴더로 옮겨 주세요."
        alert.informativeText = "설치 창에서 MonitorSwitch를 응용 프로그램 폴더로 끌어다 놓은 뒤, 그 폴더에서 열어 주세요."
        alert.addButton(withTitle: "확인")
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
        return SMAppService.mainApp.status == .requiresApproval ? "시스템 설정 > 일반 > 로그인 항목에서 MonitorSwitch를 허용해 주세요." : nil
    }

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

// MARK: - 창과 메뉴가 함께 쓰는 상태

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
    @Published private(set) var status = ""
    @Published private(set) var mouseProblem = ""
    /// 권한이 없어 마우스를 보내지 못했다. 자세한 안내는 설정에서만 보여 준다.
    @Published private(set) var mouseBlocked = false
    @Published private(set) var mousePermitted = Mouse.isPermitted
    @Published var showsSettings = false
    @Published private(set) var hasHidden = false
    @Published private(set) var startsAtLogin = LoginItem.isEnabled
    @Published private(set) var loginItemProblem = ""
    @Published var usesHotKeys = Ports.usesHotKeys {
        didSet {
            Ports.usesHotKeys = usesHotKeys
            onHotKeysChange()
        }
    }
    var onHotKeysChange = {}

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
        hasHidden = !hidden.isEmpty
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

    private func show(_ input: UInt8?) {
        current = input
        status = current.map { "현재 입력: \(Ports.name($0))" } ?? "모니터가 응답하지 않습니다."
    }

    func switchInput(to code: UInt8, withMouse: Bool = true) {
        mouseProblem = ""
        mouseBlocked = false
        guard Monitor.find()?.switchInput(to: Ports.writeCode(code)) == true else {
            NSSound.beep()
            status = "모니터에 명령을 보내지 못했습니다."
            return
        }
        status = "\(Ports.name(code))(으)로 전환하는 중…"
        if withMouse { sendMouse(along: code) }
        check?.cancel()
        scheduleCheck(of: code, attemptsLeft: 4)
    }

    /// 모니터가 신호를 찾다가 되돌아올 수 있어 잠시 뒤에 실제 입력을 다시 읽는다. 전환 직후에는 답이 없을 때가 있어 몇 번 더 묻는다.
    private func scheduleCheck(of code: UInt8, attemptsLeft: Int) {
        let work = DispatchWorkItem { [self] in
            check = nil
            refresh()
            if let current, current != code {
                status = "\(Ports.name(code))(으)로 바뀌지 않았습니다. 기기가 꺼져 있거나 연결되지 않은 포트일 수 있습니다."
            } else if current == nil, attemptsLeft > 1 {
                scheduleCheck(of: code, attemptsLeft: attemptsLeft - 1)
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
        case .notHere: mouseProblem = "마우스가 이 컴퓨터에 연결되어 있지 않아 보내지 못했습니다."
        case .noPermission: mouseProblem = "마우스를 보내지 못했습니다."
        case .failed: mouseProblem = "마우스가 전환 명령에 응답하지 않았습니다."
        }
        return result
    }

    func setMouseHost(_ code: UInt8, to host: Int) {
        Ports.setMouseHost(code, to: host)
        reloadPorts()
    }

    func hide(_ code: UInt8) { setHidden(code, true) }

    func setHidden(_ code: UInt8, _ hidden: Bool) {
        if hidden { Ports.hidden.insert(code) } else { Ports.hidden.remove(code) }
        reloadPorts()
    }

    func showAll() {
        Ports.hidden = []
        reloadPorts()
    }

    func rename(_ code: UInt8) {
        let field = NSTextField(frame: NSRect(x: 0, y: 0, width: 240, height: 24))
        field.stringValue = Ports.name(code)
        let alert = NSAlert()
        alert.messageText = "\(Ports.defaultName(code)) 이름"
        alert.informativeText = "비워 두면 기본 이름으로 돌아갑니다."
        alert.accessoryView = field
        alert.addButton(withTitle: "저장")
        alert.addButton(withTitle: "취소")
        alert.window.initialFirstResponder = field
        NSApp.activate()
        if alert.runModal() == .alertFirstButtonReturn {
            Ports.rename(code, to: field.stringValue.trimmingCharacters(in: .whitespaces))
            reloadPorts()
        }
    }
}

// MARK: - 창

struct PortsView: View {
    @ObservedObject var state: AppState

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            HStack(alignment: .top) {
                Text(state.status).font(.headline).fixedSize(horizontal: false, vertical: true)
                Spacer()
                Button { state.showsSettings = true } label: {
                    Image(systemName: "gearshape").font(.title3)
                        .overlay(alignment: .topTrailing) {
                            if state.needsPermission { Circle().fill(.orange).frame(width: 7, height: 7).offset(x: 2, y: -2) }
                        }
                }
                .buttonStyle(.plain)
                .help(state.needsPermission ? "설정 (권한 확인 필요)" : "설정")
                .accessibilityLabel(state.needsPermission ? "설정, 권한 확인 필요" : "설정")
            }
            if !state.mouseProblem.isEmpty {
                Text(state.mouseProblem).font(.callout).foregroundStyle(.orange).fixedSize(horizontal: false, vertical: true)
            }
            LazyVGrid(columns: [GridItem(.flexible()), GridItem(.flexible())], spacing: 10) {
                ForEach(state.ports) { port in
                    let isCurrent = port.id == state.current
                    Button { state.switchInput(to: port.id) } label: {
                        VStack(spacing: 4) {
                            Text(port.name).font(.title3.weight(.semibold)).lineLimit(1)
                            Text(Ports.defaultName(port.id) + (state.usesHotKeys ? "  ⌃⌥⇧\(port.number)" : "") + (port.mouseHost == 0 ? "" : "  마우스 \(port.mouseHost)") + (port.followsKeyboard ? "  ⌨︎" : ""))
                                .font(.caption).opacity(0.75)
                        }
                        .frame(maxWidth: .infinity, minHeight: 64)
                        .foregroundStyle(isCurrent ? Color.white : Color.primary)
                        .background(isCurrent ? Color.accentColor : Color.primary.opacity(0.08), in: .rect(cornerRadius: 10))
                        .contentShape(.rect)
                    }
                    .buttonStyle(.plain)
                    .contextMenu {
                        Button("이름 바꾸기…") { state.rename(port.id) }
                        Picker("함께 보낼 마우스 번호", selection: Binding(get: { port.mouseHost }, set: { state.setMouseHost(port.id, to: $0) })) {
                            Text("보내지 않음").tag(0)
                            ForEach(1...3, id: \.self) { Text("\($0)번").tag($0) }
                        }
                        .pickerStyle(.menu)
                        Toggle("키보드가 연결되면 이 포트로 (이 컴퓨터의 포트)", isOn: Binding(
                            get: { port.followsKeyboard }, set: { state.setKeyboardPort($0 ? port.id : nil) }))
                        Button("이 포트 숨기기") { state.hide(port.id) }
                    }
                }
            }
            HStack {
                Text("오른쪽 클릭: 이름, 마우스, 키보드, 숨기기").font(.caption).foregroundStyle(.secondary)
                Spacer()
                if state.hasHidden { Button("숨긴 포트 모두 보기") { state.showAll() }.controlSize(.small) }
            }
        }
        .padding(18)
        .frame(width: 400)
        .sheet(isPresented: $state.showsSettings) { SettingsView(state: state) }
    }
}

// MARK: - 설정

struct SettingsView: View {
    @ObservedObject var state: AppState

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text("설정").font(.title2.weight(.semibold))
            VStack(alignment: .leading, spacing: 8) {
                Toggle("로그인할 때 자동 실행", isOn: Binding(get: { state.startsAtLogin }, set: { state.setStartsAtLogin($0) }))
                if !state.loginItemProblem.isEmpty {
                    Text(state.loginItemProblem).font(.callout).foregroundStyle(.orange).fixedSize(horizontal: false, vertical: true)
                }
                Toggle("단축키로 포트 전환 (⌃⌥⇧ + 숫자)", isOn: $state.usesHotKeys)
            }
            Divider()
            VStack(alignment: .leading, spacing: 8) {
                Text("마우스 권한").font(.headline)
                if state.mousePermitted {
                    Label("입력 모니터링이 허용되어 있습니다.", systemImage: "checkmark.circle.fill").foregroundStyle(.green)
                } else {
                    Text("마우스를 보내려면 시스템 설정 > 개인정보 보호 및 보안 > 입력 모니터링에서 MonitorSwitch를 허용한 뒤 앱을 다시 켜 주세요.")
                        .font(.callout).foregroundStyle(.orange).fixedSize(horizontal: false, vertical: true)
                    Button("시스템 설정 열기") {
                        NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_ListenEvent")!)
                    }
                }
            }
            Divider()
            VStack(alignment: .leading, spacing: 8) {
                Text("포트").font(.headline)
                Grid(alignment: .leading, horizontalSpacing: 16, verticalSpacing: 8) {
                    GridRow {
                        Text("이름")
                        Text("함께 보낼 마우스")
                        Text("보이기")
                    }
                    .font(.caption).foregroundStyle(.secondary)
                    ForEach(state.codes, id: \.self) { code in
                        GridRow {
                            Text(Ports.name(code)).lineLimit(1)
                            Picker("함께 보낼 마우스", selection: Binding(get: { Ports.mouseHost(code) }, set: { state.setMouseHost(code, to: $0) })) {
                                Text("보내지 않음").tag(0)
                                ForEach(1...3, id: \.self) { Text("\($0)번").tag($0) }
                            }
                            .labelsHidden().fixedSize()
                            Toggle("보이기", isOn: Binding(get: { !Ports.hidden.contains(code) }, set: { state.setHidden(code, !$0) })).labelsHidden()
                        }
                    }
                }
                Picker("이 컴퓨터의 포트", selection: Binding(get: { Ports.keyboardPort }, set: { state.setKeyboardPort($0) })) {
                    Text("지정 안 함").tag(UInt8?.none)
                    ForEach(state.codes, id: \.self) { Text(Ports.name($0)).tag(UInt8?.some($0)) }
                }
                .fixedSize()
                Text("키보드가 이 컴퓨터에 연결되면 모니터를 이 포트로 불러옵니다.").font(.caption).foregroundStyle(.secondary)
            }
            HStack {
                Spacer()
                Button("완료") { state.showsSettings = false }.keyboardShortcut(.defaultAction)
            }
        }
        .padding(20)
        .frame(width: 380)
        .onAppear {
            state.refreshPermission()
            state.refreshLoginItem()
        }
    }
}

// MARK: - 앱

final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate, NSWindowDelegate {
    private let statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
    private let state = AppState()
    private var hotKeys: [EventHotKeyRef?] = []
    private lazy var window: NSWindow = {
        let window = NSWindow(contentViewController: NSHostingController(rootView: PortsView(state: state)))
        let version = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? ""
        window.title = "모니터 입력 전환 \(version)"
        window.styleMask = [.titled, .closable, .miniaturizable]
        window.isReleasedWhenClosed = false
        window.delegate = self
        window.center()
        return window
    }()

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
        icon?.accessibilityDescription = "모니터 입력 전환"
        statusItem.button?.image = icon
        let menu = NSMenu()
        menu.delegate = self
        statusItem.menu = menu
        NSApp.mainMenu = makeMainMenu()
        installHotKeyHandler()
        registerHotKeys()
        state.onHotKeysChange = { [unowned self] in registerHotKeys() }
        state.watchKeyboard()
        state.watchMonitor()
        LoginItem.enableAfterInstall()
        state.refreshLoginItem()
        if launchedAtLogin { state.refresh() } else { showWindow() }
    }

    /// 이미 실행 중일 때 앱이나 Dock 아이콘을 다시 누르면 창을 연다.
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows: Bool) -> Bool {
        showWindow()
        return false
    }

    func windowDidBecomeKey(_ notification: Notification) { state.refresh() }

    /// 시스템 설정에서 권한이나 로그인 항목을 바꾸고 돌아왔을 때 설정 모달의 표시를 고친다.
    func applicationDidBecomeActive(_ notification: Notification) {
        state.refreshPermission()
        state.refreshLoginItem()
    }

    /// 설정 모달이 열려 있어도 앱을 종료할 수 있게 한다.
    func windowWillBeginSheet(_ notification: Notification) {
        DispatchQueue.main.async { [self] in window.attachedSheet?.preventsApplicationTerminationWhenModal = false }
    }

    @objc private func showWindow() {
        NSApp.activate()
        window.makeKeyAndOrderFront(nil)
    }

    @objc private func showSettings() {
        showWindow()
        state.showsSettings = true
    }

    /// 창 없이 전환했을 때 마우스를 못 보냈으면 이유를 창으로, 권한 문제면 설정 모달로 알린다. 외장 모니터는 이미 넘어갔을 수 있어 내장 화면에 띄운다.
    private func switchWithoutWindow(to code: UInt8) {
        state.switchInput(to: code)
        guard !state.mouseProblem.isEmpty else { return }
        let builtIn = NSScreen.screens.first {
            ($0.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? CGDirectDisplayID).map { CGDisplayIsBuiltin($0) != 0 } ?? false
        }
        if let area = builtIn?.visibleFrame {
            window.setFrameOrigin(NSPoint(x: area.midX - window.frame.width / 2, y: area.midY - window.frame.height / 2))
        }
        if state.mouseBlocked { showSettings() } else { showWindow() }
    }

    private func makeMainMenu() -> NSMenu {
        let app = NSMenu()
        app.addItem(withTitle: "설정…", action: #selector(showSettings), keyEquivalent: ",").target = self
        app.addItem(withTitle: "창 닫기", action: #selector(NSWindow.performClose), keyEquivalent: "w")
        app.addItem(withTitle: "종료", action: #selector(NSApplication.terminate), keyEquivalent: "q")
        let edit = NSMenu(title: "편집")
        edit.addItem(withTitle: "오려두기", action: #selector(NSText.cut), keyEquivalent: "x")
        edit.addItem(withTitle: "복사하기", action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        edit.addItem(withTitle: "붙여넣기", action: #selector(NSText.paste), keyEquivalent: "v")
        edit.addItem(withTitle: "전체 선택", action: #selector(NSText.selectAll), keyEquivalent: "a")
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
        guard state.usesHotKeys else { return }
        let keys = [kVK_ANSI_1, kVK_ANSI_2, kVK_ANSI_3, kVK_ANSI_4, kVK_ANSI_5, kVK_ANSI_6, kVK_ANSI_7, kVK_ANSI_8, kVK_ANSI_9]
        for (index, key) in keys.prefix(state.codes.count).enumerated() {
            var ref: EventHotKeyRef?
            let status = RegisterEventHotKey(UInt32(key), UInt32(controlKey | optionKey | shiftKey),
                                             EventHotKeyID(signature: 0x4D495357, id: UInt32(index)),
                                             GetApplicationEventTarget(), 0, &ref)
            if status != noErr { log.error("단축키 \(index + 1) 등록 실패: \(status)") }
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
            if let port = app.state.ports.first(where: { $0.number == Int(id.id) + 1 }) { app.switchWithoutWindow(to: port.id) }
            return noErr
        }, 1, &type, Unmanaged.passUnretained(self).toOpaque(), nil)
    }

    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        state.refresh()
        if state.current == nil {
            menu.addItem(withTitle: "모니터가 응답하지 않음", action: nil, keyEquivalent: "")
            menu.addItem(.separator())
        }
        for port in state.ports {
            let item = NSMenuItem(title: port.name + (port.mouseHost == 0 ? "" : "  (마우스 \(port.mouseHost))"), action: #selector(pickPort), keyEquivalent: state.usesHotKeys && port.number <= 9 ? "\(port.number)" : "")
            item.keyEquivalentModifierMask = [.control, .option, .shift]
            item.target = self
            item.tag = Int(port.id)
            item.state = port.id == state.current ? .on : .off
            menu.addItem(item)
        }
        menu.addItem(.separator())
        menu.addItem(withTitle: "창 열기", action: #selector(showWindow), keyEquivalent: "").target = self
        menu.addItem(withTitle: "설정…", action: #selector(showSettings), keyEquivalent: ",").target = self
        menu.addItem(withTitle: "종료", action: #selector(NSApplication.terminate), keyEquivalent: "")
    }

    @objc private func pickPort(_ item: NSMenuItem) { switchWithoutWindow(to: UInt8(item.tag)) }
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
    app.setActivationPolicy(.regular)
    app.run()
}
