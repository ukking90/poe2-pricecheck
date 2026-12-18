import AppKit
import Carbon.HIToolbox
import PriceCore

/// 단축키 하나(Carbon 키 코드 + 수정키)
struct HotKey: Codable, Equatable {
    var keyCode: UInt32
    var modifiers: UInt32   // Carbon: controlKey, shiftKey, optionKey, cmdKey
    var display: String

    static let preview = HotKey(keyCode: UInt32(kVK_ANSI_D), modifiers: UInt32(controlKey), display: "⌃D")
    static let detail = HotKey(keyCode: UInt32(kVK_ANSI_D), modifiers: UInt32(controlKey | shiftKey), display: "⌃⇧D")
    /// 장착한 템 위에서 "내 장비로 기억"
    static let remember = HotKey(keyCode: UInt32(kVK_ANSI_E), modifiers: UInt32(controlKey | shiftKey), display: "⌃⇧E")

    static func from(event: NSEvent) -> HotKey? {
        let f = event.modifierFlags.intersection(.deviceIndependentFlagsMask)
        var mods: UInt32 = 0
        var text = ""
        if f.contains(.control) { mods |= UInt32(controlKey); text += "⌃" }
        if f.contains(.option) { mods |= UInt32(optionKey); text += "⌥" }
        if f.contains(.shift) { mods |= UInt32(shiftKey); text += "⇧" }
        if f.contains(.command) { mods |= UInt32(cmdKey); text += "⌘" }
        guard mods != 0 else { return nil } // 수정키 없는 단축키는 게임 입력을 가로채므로 막는다
        let key = (event.charactersIgnoringModifiers ?? "?").uppercased()
        return HotKey(keyCode: UInt32(event.keyCode), modifiers: mods, display: text + key)
    }
}

enum CopyMode: String, CaseIterable {
    case simple = "Ctrl+C"
    case advanced = "Ctrl+Alt+C"
}

/// UserDefaults 에 두는 설정(시세는 저장하지 않음)
final class Settings {
    static let shared = Settings()
    private let d = UserDefaults.standard

    private init() { migrateCopyMode() }

    /// 복사 키 기본을 고급 복사로 바꾼 것(2026-12-15)을 지금 설정에도 한 번 옮긴다. 규칙은 CopySetting.migrated
    private func migrateCopyMode() {
        let done = get("copyModeMigrated", false)
        let stored = d.data(forKey: "copyMode").flatMap { try? JSONDecoder().decode(String.self, from: $0) }
        if let v = CopySetting.migrated(stored: stored, done: done) {
            d.set(try? JSONEncoder().encode(v), forKey: "copyMode")
        }
        // 알림 없이 쓴다(앱이 뜨는 중이라 받을 곳이 없음)
        if !done { d.set(try? JSONEncoder().encode(true), forKey: "copyModeMigrated") }
    }

    private func get<T: Codable>(_ key: String, _ def: T) -> T {
        guard let data = d.data(forKey: key), let v = try? JSONDecoder().decode(T.self, from: data) else { return def }
        return v
    }
    private func set<T: Codable>(_ key: String, _ v: T) {
        d.set(try? JSONEncoder().encode(v), forKey: key)
        NotificationCenter.default.post(name: .settingsChanged, object: nil)
    }

    var previewHotKey: HotKey { get { get("previewHotKey", .preview) } set { set("previewHotKey", newValue) } }
    var detailHotKey: HotKey { get { get("detailHotKey", .detail) } set { set("detailHotKey", newValue) } }
    var rememberHotKey: HotKey { get { get("rememberHotKey", .remember) } set { set("rememberHotKey", newValue) } }
    /// 싼 템 기준(엑잘): 학습 판단으로 이 값 이하면 조회 없이 "버려", 시세가 이 값 이하면 미리보기 캐시를 길게
    var cheapExalted: Double { get { get("cheapExalted", 1.0) } set { set("cheapExalted", newValue) } }
    var cheapCacheMinutes: Double { get { get("cheapCacheMinutes", 60.0) } set { set("cheapCacheMinutes", newValue) } }
    /// 내 장비 비교: 사용자가 넣은 캐릭터 창 원소 저항(불/냉/번). 비면 장비 합계만 씀
    var resistShown: [Double]? { get { get("resistShown", [Double]?.none) } set { set("resistShown", newValue) } }
    /// 위 값 - 넣을 때 기억한 장비 합계 = 장비 밖 저항(패시브·액트 감소 등)
    var resistOffset: [String: Double] { get { get("resistOffset", [String: Double]()) } set { set("resistOffset", newValue) } }
    var league: String { get { get("league", "") } set { set("league", newValue) } }
    /// 비우면 템 언어로 자동(한국어 → poe.kakaogames.com)
    var tradeHost: String { get { get("tradeHost", "") } set { set("tradeHost", newValue) } }
    var status: String { get { get("status", "securable") } set { set("status", newValue) } }
    var trashBelowExalted: Double { get { get("trashBelowExalted", 2.0) } set { set("trashBelowExalted", newValue) } }
    var valuableFromDivine: Double { get { get("valuableFromDivine", 1.0) } set { set("valuableFromDivine", newValue) } }
    var previewSeconds: Double { get { get("previewSeconds", 6.0) } set { set("previewSeconds", newValue) } }
    var copyMode: CopyMode {
        get { CopyMode(rawValue: get("copyMode", CopySetting.defaultValue)) ?? .advanced }
        set { set("copyMode", newValue.rawValue) }
    }
    /// 키체인에 쿠키를 넣었는지(없으면 키체인을 아예 열지 않음)
    var hasCookie: Bool { get { get("hasCookie", false) } set { set("hasCookie", newValue) } }

    var pricerConfig: PricerConfig {
        PricerConfig(league: league.isEmpty ? "Standard" : league,
                     hostOverride: tradeHost.isEmpty ? nil : tradeHost,
                     status: status,
                     verdict: VerdictRule(trashBelowExalted: trashBelowExalted, valuableFromDivine: valuableFromDivine),
                     cheapExalted: cheapExalted, cheapCacheMinutes: cheapCacheMinutes)
            .with(resistOffset: resistOffset)
    }
}

extension Notification.Name {
    static let settingsChanged = Notification.Name("settingsChanged")
}
