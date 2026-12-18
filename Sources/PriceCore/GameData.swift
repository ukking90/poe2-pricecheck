import Foundation

/// 아이템 사전 한 줄. `ref`는 영어 원래 이름(poe.ninja 조회 키).
public struct ItemInfo: Sendable, Equatable {
    public enum Namespace: String, Sendable { case item = "I", gem = "G", unique = "U" }
    public let name: String
    public let ref: String
    public let ns: Namespace
    public let category: String?
    public let tradeTag: String?
    public let uniqueBase: String?
}

/// 스탯(옵션) 사전 한 줄.
public struct StatInfo: Sendable {
    public let ref: String
    /// 1: 높을수록 좋음, -1: 낮을수록 좋음, 0: 상관없음
    public let better: Int
    public let isOption: Bool
    /// "explicit=explicit.stat_1|rune=rune.stat_1" — 사전마다 딕셔너리를 두지 않으려고 한 줄로 묶음(메모리 절약)
    let packedIds: String

    /// 옵션 종류(explicit, implicit, rune …) → 거래소 스탯 id
    public func tradeId(_ type: String) -> String? {
        for part in packedIds.split(separator: "|") {
            guard let eq = part.firstIndex(of: "=") else { continue }
            if part[..<eq] == type { return String(part[part.index(after: eq)...]) }
        }
        return nil
    }
}

struct MatcherHit: Sendable {
    let stat: Int32
    let fixedValue: Double?
    let negate: Bool
}

/// 아이템·스탯 사전. 시세가 아닌 고정 데이터라 앱에 같이 들어 있다(Resources/data/*.tsv).
///
/// 메모리를 아끼려고 TSV 파일을 그대로 매핑하고(읽기 전용 파일 페이지라 앱 메모리(footprint)에 안 잡힘),
/// 줄 위치와 해시 색인만 Int32 배열로 둔다. 항목(ItemInfo·StatInfo)은 찾을 때 그 줄만 읽어 만든다.
/// 예전처럼 줄마다 Swift 문자열·딕셔너리를 만들면 +7.7MB 였고, 풀어도 malloc 이 페이지를 OS 에 돌려주지 않았다(실측).
public final class GameData: @unchecked Sendable {
    public let lang: Lang
    private let bytes: Data
    private let itemLines: [Int32]   // "I" 줄 시작 위치
    private let statLines: [Int32]   // "S" 줄 시작 위치
    private let matchLines: [Int32]  // "M" 줄 시작 위치
    private let matchStat: [Int32]   // M 줄이 속한 스탯 번호(바로 앞 S 줄)
    private let byName: HashIndex    // 이름 → 아이템 번호
    private let byRef: HashIndex     // 영어 이름 → 아이템 번호
    private let byMatcher: HashIndex // 매처 문장 → M 번호
    /// 마법 템 이름에서 바탕 템을 찾을 때 쓰는 아이템 번호(이름 긴 것부터)
    private let baseOrder: [Int32]

    public static func load(url: URL) throws -> GameData {
        try GameData(tsv: Data(contentsOf: url, options: .alwaysMapped))
    }

    /// 줄 단위 형식(tools/build_data.py write_tsv 참고)
    public init(tsv: Data) throws {
        var lang: Lang?
        var items: [Int32] = [], stats: [Int32] = [], mLines: [Int32] = [], mStat: [Int32] = []
        var bases: [(idx: Int32, len: Int)] = []
        var byName = HashIndex(count: 0), byRef = HashIndex(count: 0), byMatcher = HashIndex(count: 0)

        tsv.withUnsafeBytes { (raw: UnsafeRawBufferPointer) in
            let b = raw.bindMemory(to: UInt8.self)
            // 1) 줄 나누기·종류 가르기
            var start = 0
            while start < b.count {
                var end = start
                while end < b.count, b[end] != 10 { end += 1 }
                let line = start
                start = end + 1
                guard end - line >= 2 else { continue }
                switch (b[line], b[line + 1]) {
                case (UInt8(ascii: "I"), 9):
                    guard let ns = Self.field(b, line, 3), ns.count == 1, ItemInfo.Namespace(rawValue: String(UnicodeScalar(b[ns.lowerBound]))) != nil,
                          !(Self.field(b, line, 1)?.isEmpty ?? true), !(Self.field(b, line, 2)?.isEmpty ?? true) else { continue }
                    items.append(Int32(line))
                case (UInt8(ascii: "S"), 9):
                    guard !(Self.field(b, line, 1)?.isEmpty ?? true) else { continue }
                    stats.append(Int32(line))
                case (UInt8(ascii: "M"), 9):
                    guard !stats.isEmpty, !(Self.field(b, line, 1)?.isEmpty ?? true) else { continue }
                    mLines.append(Int32(line))
                    mStat.append(Int32(stats.count - 1))
                case (UInt8(ascii: "#"), _):
                    if let r = Self.field(b, line, 1), Self.field(b, line, 0).map({ Self.equal(b, $0, Array("#lang".utf8)) }) == true {
                        lang = Self.string(b, r).flatMap(Lang.init(rawValue:))
                    }
                default: continue
                }
            }
            // 2) 색인
            byName = HashIndex(count: items.count)
            byRef = HashIndex(count: items.count)
            for (i, line) in items.enumerated() {
                let name = Self.field(b, Int(line), 1)!
                byName.insert(Int32(i), hash: Self.hash(b, name))
                byRef.insert(Int32(i), hash: Self.hash(b, Self.field(b, Int(line), 2)!))
                if b[Self.field(b, Int(line), 3)!.lowerBound] == UInt8(ascii: "I"), !(Self.field(b, Int(line), 4)?.isEmpty ?? true) {
                    bases.append((Int32(i), name.count))
                }
            }
            byMatcher = HashIndex(count: mLines.count)
            for (i, line) in mLines.enumerated() {
                byMatcher.insert(Int32(i), hash: Self.hash(b, Self.field(b, Int(line), 1)!))
            }
        }
        guard let lang, !items.isEmpty, !stats.isEmpty else { throw PriceError.dataCorrupted }
        self.lang = lang
        self.bytes = tsv
        self.itemLines = items
        self.statLines = stats
        self.matchLines = mLines
        self.matchStat = mStat
        self.byName = byName
        self.byRef = byRef
        self.byMatcher = byMatcher
        // 바이트 길이로 정렬해도 "다른 이름을 품은 긴 이름이 먼저"는 그대로 지켜진다
        self.baseOrder = bases.sorted { $0.len != $1.len ? $0.len > $1.len : $0.idx < $1.idx }.map(\.idx)
    }

    public func items(named name: String) -> [ItemInfo] {
        find(byName, key: name, column: 1, lines: itemLines).map(item(at:))
    }

    /// 이 베이스(영어 ref)에 붙는 고유템들(ref 중복 없이, 파일 순서). 미감정 고유의 후보를 셀 때만 쓴다.
    /// 색인 없이 아이템 줄을 한 번 훑는다(4천여 줄, 미감정 고유를 볼 때만이라 색인 메모리를 늘리지 않음).
    public func uniques(onBase baseRef: String) -> [ItemInfo] {
        let q = Array(baseRef.utf8)
        let hits: [Int] = bytes.withUnsafeBytes { raw in
            let b = raw.bindMemory(to: UInt8.self)
            return itemLines.indices.filter { i in
                let line = Int(itemLines[i])
                guard let ns = Self.field(b, line, 3), ns.count == 1, b[ns.lowerBound] == UInt8(ascii: "U") else { return false }
                return Self.field(b, line, 6).map { Self.equal(b, $0, q) } ?? false
            }
        }
        var seen = Set<String>()
        return hits.map(item(at:)).filter { seen.insert($0.ref).inserted }
    }

    public func items(ref: String) -> [ItemInfo] {
        find(byRef, key: ref, column: 2, lines: itemLines).map(item(at:))
    }

    /// 마법 템 이름(접두·접미 포함)에서 바탕 템 이름을 찾는다. (EE2 magic-name.ts 를 단순화)
    public func baseType(inMagicName name: String) -> ItemInfo? {
        var q = Array(name.utf8)
        let found: String? = bytes.withUnsafeBytes { raw in
            let b = raw.bindMemory(to: UInt8.self)
            for idx in baseOrder {
                let r = Self.field(b, Int(itemLines[Int(idx)]), 1)!
                if memmem(&q, q.count, b.baseAddress! + r.lowerBound, r.count) != nil { return Self.string(b, r) }
            }
            return nil
        }
        return found.flatMap { items(named: $0).first }
    }

    /// 스탯 번호 → StatInfo (`data.stats[i]`)
    public var stats: Stats { Stats(data: self) }

    public struct Stats {
        let data: GameData
        public var count: Int { data.statLines.count }
        public subscript(i: Int) -> StatInfo { data.stat(at: i) }
    }

    /// 매처 문장(숫자는 #)에 맞는 스탯 후보. 파일 순서 그대로.
    func matchers(for key: String) -> [MatcherHit]? {
        let hits = find(byMatcher, key: key, column: 1, lines: matchLines)
        guard !hits.isEmpty else { return nil }
        return bytes.withUnsafeBytes { raw in
            let b = raw.bindMemory(to: UInt8.self)
            return hits.map { i in
                let line = Int(matchLines[i])
                return MatcherHit(stat: matchStat[i],
                                  fixedValue: Self.field(b, line, 2).flatMap { Self.string(b, $0) }.flatMap(Double.init),
                                  negate: Self.field(b, line, 3).map { Self.equal(b, $0, [UInt8(ascii: "1")]) } ?? false)
            }
        }
    }

    /// 거래소 스탯 id(explicit.stat_…) → 스탯 번호. 파일에서 "=id" 를 바로 찾는다(따로 색인을 두지 않아 메모리 0).
    public func statIndex(tradeId id: String) -> Int? {
        let needle = Array(("=" + id).utf8)
        return bytes.withUnsafeBytes { raw -> Int? in
            let b = raw.bindMemory(to: UInt8.self)
            guard let base = b.baseAddress else { return nil }
            var from = 0
            while from < b.count, let hit = needle.withUnsafeBytes({ memmem(base + from, b.count - from, $0.baseAddress!, needle.count) }) {
                let at = base.distance(to: hit.assumingMemoryBound(to: UInt8.self))
                let end = at + needle.count
                from = end
                // 다른 id 의 앞부분과 겹치지 않게 끝 글자 확인
                guard end >= b.count || [UInt8(ascii: "|"), 9, 10].contains(b[end]) else { continue }
                var line = at
                while line > 0, b[line - 1] != 10 { line -= 1 }
                guard b[line] == UInt8(ascii: "S"), b[line + 1] == 9 else { continue }
                // statLines 는 오름차순이라 이분 탐색
                var lo = 0, hi = statLines.count - 1
                while lo <= hi {
                    let mid = (lo + hi) / 2
                    let v = Int(statLines[mid])
                    if v == line { return mid }
                    if v < line { lo = mid + 1 } else { hi = mid - 1 }
                }
            }
            return nil
        }
    }

    /// 영어 ref → 스탯 번호(설명 글용, 드물게 불려서 줄을 차례로 본다)
    public func statIndex(ref: String) -> Int? {
        let q = Array(ref.utf8)
        return bytes.withUnsafeBytes { raw in
            let b = raw.bindMemory(to: UInt8.self)
            return statLines.firstIndex { Self.field(b, Int($0), 1).map { Self.equal(b, $0, q) } ?? false }
        }
    }

    /// 스탯 번호 → 이 언어의 대표 문구(숫자 자리는 #). 설명 글에 쓴다.
    public func text(statIndex: Int) -> String? {
        guard let i = matchStat.firstIndex(of: Int32(statIndex)) else { return nil }
        return bytes.withUnsafeBytes { raw in
            let b = raw.bindMemory(to: UInt8.self)
            return Self.field(b, Int(matchLines[i]), 1).flatMap { Self.string(b, $0) }
        }
    }

    // MARK: - 줄 읽기

    private func item(at i: Int) -> ItemInfo {
        bytes.withUnsafeBytes { raw in
            let b = raw.bindMemory(to: UInt8.self)
            let line = Int(itemLines[i])
            func s(_ k: Int) -> String? { Self.field(b, line, k).flatMap { Self.string(b, $0) } }
            return ItemInfo(name: s(1)!, ref: s(2)!, ns: ItemInfo.Namespace(rawValue: s(3)!)!,
                            category: s(4), tradeTag: s(5), uniqueBase: s(6))
        }
    }

    private func stat(at i: Int) -> StatInfo {
        bytes.withUnsafeBytes { raw in
            let b = raw.bindMemory(to: UInt8.self)
            let line = Int(statLines[i])
            func s(_ k: Int) -> String? { Self.field(b, line, k).flatMap { Self.string(b, $0) } }
            return StatInfo(ref: s(1)!, better: Int(s(2) ?? "1") ?? 1, isOption: s(3) == "1", packedIds: s(4) ?? "")
        }
    }

    /// 색인에서 key 와 같은 칸을 가진 번호들(파일 순서)
    private func find(_ index: HashIndex, key: String, column: Int, lines: [Int32]) -> [Int] {
        // TSV 는 \ · 탭 · 줄바꿈을 이스케이프해 두었으므로 찾는 말도 같게 바꿔 바이트로 비교
        var k = key
        if k.contains(where: { $0 == "\\" || $0 == "\t" || $0 == "\n" }) {
            k = k.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\t", with: "\\t")
                .replacingOccurrences(of: "\n", with: "\\n")
        }
        let q = Array(k.utf8)
        return bytes.withUnsafeBytes { raw in
            let b = raw.bindMemory(to: UInt8.self)
            var h: UInt32 = 2166136261
            for c in q { h = (h ^ UInt32(c)) &* 16777619 }
            return index.candidates(hash: h)
                .filter { i in Self.field(b, Int(lines[Int(i)]), column).map { Self.equal(b, $0, q) } ?? false }
                .map(Int.init)
                .sorted()
        }
    }

    /// 줄 안 k번째 칸(탭 구분)의 바이트 범위
    private static func field(_ b: UnsafeBufferPointer<UInt8>, _ line: Int, _ k: Int) -> Range<Int>? {
        var i = line, start = line, col = 0
        while i < b.count, b[i] != 10 {
            if b[i] == 9 {
                if col == k { return start..<i }
                col += 1
                start = i + 1
            }
            i += 1
        }
        return col == k ? start..<i : nil
    }

    private static func string(_ b: UnsafeBufferPointer<UInt8>, _ r: Range<Int>) -> String? {
        guard !r.isEmpty else { return nil }
        let s = String(decoding: UnsafeBufferPointer(rebasing: b[r]), as: UTF8.self)
        guard s.contains("\\") else { return s }
        return s.replacingOccurrences(of: "\\n", with: "\n").replacingOccurrences(of: "\\t", with: "\t")
            .replacingOccurrences(of: "\\\\", with: "\\")
    }

    private static func equal(_ b: UnsafeBufferPointer<UInt8>, _ r: Range<Int>, _ q: [UInt8]) -> Bool {
        guard r.count == q.count else { return false }
        return q.withUnsafeBytes { memcmp(b.baseAddress! + r.lowerBound, $0.baseAddress!, q.count) == 0 }
    }

    private static func hash(_ b: UnsafeBufferPointer<UInt8>, _ r: Range<Int>) -> UInt32 {
        var h: UInt32 = 2166136261 // FNV-1a
        for i in r { h = (h ^ UInt32(b[i])) &* 16777619 }
        return h
    }
}

/// 열린 주소 해시표. 칸에는 번호만(Int32) 넣고, 같은지 비교는 부르는 쪽이 원래 줄을 보고 한다.
struct HashIndex: Sendable {
    private var slots: [Int32]
    private let mask: Int

    init(count: Int) {
        var size = 16
        while size < count * 2 { size <<= 1 }
        slots = [Int32](repeating: -1, count: size)
        mask = size - 1
    }

    mutating func insert(_ entry: Int32, hash: UInt32) {
        var s = Int(hash) & mask
        while slots[s] >= 0 { s = (s + 1) & mask }
        slots[s] = entry
    }

    /// 같은 해시 자리에서 시작해 빈칸까지 — 같은 키를 가진 번호가 모두 이 안에 있다
    func candidates(hash: UInt32) -> [Int32] {
        var out: [Int32] = []
        var s = Int(hash) & mask
        while slots[s] >= 0 {
            out.append(slots[s])
            s = (s + 1) & mask
        }
        return out
    }
}

/// 사전을 필요할 때만 읽고, 한동안 안 쓰면 내린다(가볍게 원칙).
public final class GameDataStore: @unchecked Sendable {
    private let directory: URL
    private let idleRelease: TimeInterval
    private let lock = NSLock()
    private var loaded: [Lang: GameData] = [:]
    private var releaseWork: DispatchWorkItem?

    /// 기본 3분: 템 하나 보고 다음 템을 볼 때까지 보통 몇 분 안이라 다시 읽는 일(약 0.1초)은 드물고, 게임 중 대기 메모리는 빨리 줄어든다.
    public init(directory: URL, idleRelease: TimeInterval = 180) {
        self.directory = directory
        self.idleRelease = idleRelease
    }

    public func data(for lang: Lang) throws -> GameData {
        lock.lock(); defer { lock.unlock() }
        scheduleRelease()
        if let d = loaded[lang] { return d }
        let d = try GameData.load(url: directory.appendingPathComponent("\(lang.rawValue).tsv"))
        loaded[lang] = d
        return d
    }

    public var isLoaded: Bool {
        lock.lock(); defer { lock.unlock() }
        return !loaded.isEmpty
    }

    public func releaseNow() {
        lock.lock()
        let had = !loaded.isEmpty
        loaded.removeAll()
        lock.unlock()
        // 풀어 둔 malloc 페이지를 OS 에 바로 돌려준다(안 하면 footprint 가 그대로 남는다)
        if had { malloc_zone_pressure_relief(nil, 0) }
    }

    private func scheduleRelease() {
        releaseWork?.cancel()
        let work = DispatchWorkItem { [weak self] in self?.releaseNow() }
        releaseWork = work
        DispatchQueue.global(qos: .utility).asyncAfter(deadline: .now() + idleRelease, execute: work)
    }
}

public enum PriceError: Error, LocalizedError, Equatable {
    case dataCorrupted
    case notAnItem
    case unknownItem(String)
    case rateLimited(seconds: Int)
    case http(Int, String)
    case api(String)
    case network(String)

    public var errorDescription: String? {
        switch self {
        case .dataCorrupted: return "내장 데이터가 손상됨"
        case .notAnItem: return "템 텍스트가 아님(게임 창에서 템 위에 마우스를 올리고 다시)"
        case .unknownItem(let n): return "모르는 템: \(n)"
        case .rateLimited(let s): return "거래소 대기 \(s)초 — 요청 한도를 넘지 않게 기다리는 중"
        case .http(let code, let msg): return "거래소 오류 \(code): \(msg)"
        case .api(let msg): return "거래소: \(msg)"
        case .network(let msg): return "네트워크 오류: \(msg)"
        }
    }
}
