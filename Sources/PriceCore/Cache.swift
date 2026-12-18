import Foundation

/// 시세 메모리 캐시. 디스크에는 절대 쓰지 않는다(시세는 수시로 바뀜).
/// 유효 시간(기본 5분)이 지나면 버리고, 개수가 넘치면 오래된 것부터 버린다.
public final class TTLCache<Key: Hashable, Value>: @unchecked Sendable {
    private struct Entry { let value: Value; let expires: Date; let stored: Date }
    private var entries: [Key: Entry] = [:]
    private let lock = NSLock()
    public let ttl: TimeInterval
    public let maxEntries: Int

    public init(ttl: TimeInterval = 300, maxEntries: Int = 64) {
        self.ttl = ttl
        self.maxEntries = maxEntries
    }

    public func get(_ key: Key, now: Date = Date()) -> Value? {
        lock.lock(); defer { lock.unlock() }
        guard let e = entries[key] else { return nil }
        if e.expires <= now { entries[key] = nil; return nil }
        return e.value
    }

    /// 저장 시각(캐시에서 꺼낸 값이 얼마나 오래됐는지 보여 줄 때)
    public func storedAt(_ key: Key) -> Date? {
        lock.lock(); defer { lock.unlock() }
        return entries[key]?.stored
    }

    /// ttl 을 주면 이 항목만 그 시간 동안 둔다(싼 템은 길게)
    public func set(_ key: Key, _ value: Value, ttl entryTTL: TimeInterval? = nil, now: Date = Date()) {
        lock.lock(); defer { lock.unlock() }
        entries = entries.filter { $0.value.expires > now }
        if entries.count >= maxEntries, let oldest = entries.min(by: { $0.value.stored < $1.value.stored }) {
            entries[oldest.key] = nil
        }
        entries[key] = Entry(value: value, expires: now.addingTimeInterval(entryTTL ?? ttl), stored: now)
    }

    public func removeAll() {
        lock.lock(); defer { lock.unlock() }
        entries.removeAll()
    }

    public var count: Int {
        lock.lock(); defer { lock.unlock() }
        return entries.count
    }
}
