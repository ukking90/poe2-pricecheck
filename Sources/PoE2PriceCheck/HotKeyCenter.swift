import Carbon.HIToolbox
import Foundation

/// 전역 단축키(Carbon RegisterEventHotKey). 폴링 없이 키를 누를 때만 깨어난다.
/// 손쉬운 사용 권한 없이도 동작하고, 눌린 단축키는 게임으로 가지 않는다.
final class HotKeyCenter {
    private var refs: [EventHotKeyRef] = []
    private var handlers: [UInt32: () -> Void] = [:]
    private var eventHandler: EventHandlerRef?

    init() {
        var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
        let me = Unmanaged.passUnretained(self).toOpaque()
        InstallEventHandler(GetApplicationEventTarget(), { _, event, userData in
            var id = EventHotKeyID()
            GetEventParameter(event, EventParamName(kEventParamDirectObject), EventParamType(typeEventHotKeyID), nil,
                              MemoryLayout<EventHotKeyID>.size, nil, &id)
            let center = Unmanaged<HotKeyCenter>.fromOpaque(userData!).takeUnretainedValue()
            center.handlers[id.id]?()
            return noErr
        }, 1, &spec, me, &eventHandler)
    }

    /// 실패한 단축키(다른 앱이 이미 쓰는 등) 표시를 돌려준다
    @discardableResult
    func register(_ keys: [(HotKey, () -> Void)]) -> [String] {
        unregisterAll()
        var failed: [String] = []
        for (i, (key, action)) in keys.enumerated() {
            let id = EventHotKeyID(signature: OSType(0x50324350), id: UInt32(i + 1)) // 'P2CP'
            var ref: EventHotKeyRef?
            let status = RegisterEventHotKey(key.keyCode, key.modifiers, id, GetApplicationEventTarget(), 0, &ref)
            if status == noErr, let ref {
                refs.append(ref)
                handlers[id.id] = action
            } else {
                failed.append(key.display)
            }
        }
        return failed
    }

    func unregisterAll() {
        refs.forEach { UnregisterEventHotKey($0) }
        refs.removeAll()
        handlers.removeAll()
    }
}
