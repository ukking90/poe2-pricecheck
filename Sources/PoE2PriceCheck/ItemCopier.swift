import AppKit
import ApplicationServices
import Carbon.HIToolbox

/// 게임에 Ctrl+C 한 번을 보내고 클립보드에서 템 텍스트를 읽은 뒤, 클립보드를 원래대로 돌려놓는다.
/// - 키 한 번(단축키) = 게임 동작 하나(복사). 게임 파일·메모리·패킷은 건드리지 않는다.
/// - 클립보드 확인은 복사 직후 최대 0.6초만 짧게 본다(대기 중에는 아무것도 안 함).
/// 출처: EE2 main/src/shortcuts/HostClipboard.ts, Shortcuts.ts pressKeysToCopyItemText()
enum ItemCopier {
    enum Failure: Error {
        case noAccessibility
        case nothingCopied
    }

    static var isTrusted: Bool { AXIsProcessTrusted() }

    /// 권한 요청 창을 띄운다(시스템 설정 > 개인정보 보호 및 보안 > 손쉬운 사용)
    static func requestTrust() {
        let key = kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String
        _ = AXIsProcessTrustedWithOptions([key: true] as CFDictionary)
    }

    static func openAccessibilitySettings() {
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") {
            NSWorkspace.shared.open(url)
        }
    }

    static func copyItemText(mode: CopyMode) async throws -> String {
        guard isTrusted else { throw Failure.noAccessibility }
        let pb = NSPasteboard.general
        let saved = snapshot(pb)
        let before = pb.changeCount

        // 키 보내기는 메인 스레드를 막지 않게 별도 큐에서(키 사이 10ms: 와인/게임이 놓치지 않게)
        await withCheckedContinuation { (c: CheckedContinuation<Void, Never>) in
            DispatchQueue.global(qos: .userInteractive).async {
                sendCopy(advanced: mode == .advanced)
                c.resume()
            }
        }

        var text: String?
        for _ in 0..<20 { // 30ms × 20 = 최대 0.6초
            try? await Task.sleep(nanoseconds: 30_000_000)
            if pb.changeCount != before, let s = pb.string(forType: .string) { text = s; break }
        }
        if pb.changeCount != before { restore(pb, saved) }
        guard let text else { throw Failure.nothingCopied }
        return text
    }

    private static func sendCopy(advanced: Bool) {
        let src = CGEventSource(stateID: .hidSystemState)
        var flags: CGEventFlags = [.maskControl]
        if advanced { flags.insert(.maskAlternate) }
        func key(_ code: Int, _ down: Bool, _ f: CGEventFlags) {
            guard let e = CGEvent(keyboardEventSource: src, virtualKey: CGKeyCode(code), keyDown: down) else { return }
            e.flags = f
            e.post(tap: .cghidEventTap)
            usleep(10_000)
        }
        key(kVK_Control, true, [.maskControl])
        if advanced { key(kVK_Option, true, flags) }
        key(kVK_ANSI_C, true, flags)
        key(kVK_ANSI_C, false, flags)
        if advanced { key(kVK_Option, false, [.maskControl]) }
        key(kVK_Control, false, [])
    }

    // MARK: - 클립보드 보관·복원(글자 외 형식도 그대로)

    private static func snapshot(_ pb: NSPasteboard) -> [[NSPasteboard.PasteboardType: Data]] {
        (pb.pasteboardItems ?? []).map { item in
            var out: [NSPasteboard.PasteboardType: Data] = [:]
            for t in item.types { if let d = item.data(forType: t) { out[t] = d } }
            return out
        }
    }

    private static func restore(_ pb: NSPasteboard, _ saved: [[NSPasteboard.PasteboardType: Data]]) {
        pb.clearContents()
        guard !saved.isEmpty else { return }
        let items: [NSPasteboardItem] = saved.map { dict in
            let it = NSPasteboardItem()
            for (t, d) in dict { it.setData(d, forType: t) }
            return it
        }
        pb.writeObjects(items)
    }
}
