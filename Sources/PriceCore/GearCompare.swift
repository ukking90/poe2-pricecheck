import Foundation

/// 내 장비와 비교(사용자 요청 2026-12-15, 기준: Maxroll 1.0 석궁 전술가 가이드).
/// 거래소를 부르지 않고 로컬에서만 판단한다: 기억한 내 장비 텍스트 + 빌드 우선순위 데이터.

// MARK: - 부위

public enum GearSlot: String, Codable, CaseIterable, Sendable {
    // simplified: 보조 손은 한 칸(2번 세트 보조 손 칸 없음, 두손 석궁 빌드라서). 필요하면 weapon2 처럼 offhand2 를 더한다.
    case weapon, weapon2, offhand, helmet, body, gloves, boots, belt, amulet, ring1, ring2

    public var label: String {
        switch self {
        case .weapon: return "1번 무기"
        case .weapon2: return "2번 무기"
        case .offhand: return "보조 손"
        case .helmet: return "투구"
        case .body: return "갑옷"
        case .gloves: return "장갑"
        case .boots: return "장화"
        case .belt: return "허리띠"
        case .amulet: return "목걸이"
        case .ring1: return "반지 1"
        case .ring2: return "반지 2"
        }
    }

    static let weaponCategories: Set<String> = ["Crossbow", "Bow", "Warstaff", "Spear", "One Hand Mace", "Two Hand Mace",
                                                "Sceptre", "Wand", "Staff", "Talisman", "Claw", "Dagger", "One Hand Sword",
                                                "Two Hand Sword", "One Hand Axe", "Two Hand Axe", "Flail"]
    static let offhandCategories: Set<String> = ["Quiver", "Shield", "Targe", "Buckler", "Focus"]

    /// 템 분류 → 부위. 반지는 ring1, 무기는 weapon(두 칸 중 어디인지는 저장소·비교가 정함). 장비가 아니면 nil.
    public static func of(_ item: ParsedItem) -> GearSlot? {
        guard let c = item.baseInfo?.category ?? item.info?.category else { return nil }
        if weaponCategories.contains(c) { return .weapon }
        if offhandCategories.contains(c) { return .offhand }
        switch c {
        case "Helmet": return .helmet
        case "Body Armour": return .body
        case "Gloves": return .gloves
        case "Boots": return .boots
        case "Belt": return .belt
        case "Amulet": return .amulet
        case "Ring": return .ring1
        default: return nil
        }
    }

    var isRing: Bool { self == .ring1 || self == .ring2 }
    /// 무기 세트 1번·2번(사용자 요청 2026-12-17: 2번 무기 칸)
    var isWeapon: Bool { self == .weapon || self == .weapon2 }
}

// MARK: - 빌드 우선순위 데이터(Resources/data/build-*.json)

public struct BuildProfile: Codable, Sendable {
    public struct Source: Codable, Sendable {
        public let id: String
        public let url: String
        public let title: String
        public let author: String
        public let patch: String
        public let updated: String
    }
    public struct Quote: Codable, Sendable {
        public let source: String
        public let topic: String
        public let text: String
    }
    /// 점수 비중(추정). unitLabel 당 points 점. 생명력 1 = 1점 기준.
    public struct Weight: Codable, Sendable {
        public let key: String
        public let label: String
        public let points: Double
        /// 이 부위에서만 셈(비면 모든 부위)
        public let slots: [String]?
        /// 근거: 가이드 인용 id 또는 "추정"
        public let basis: String
    }
    public let id: String
    public let label: String
    public let checked: String
    public let sources: [Source]
    public let quotes: [Quote]
    public let resistCap: Double
    public let resistCapBasis: String
    public let weights: [Weight]
    /// 이 점수 이상이면 교체 추천, -이 점수 이하면 별로
    public let verdictPoints: Double
    public let note: String

    public static func load(_ url: URL) throws -> BuildProfile {
        try JSONDecoder().decode(BuildProfile.self, from: Data(contentsOf: url))
    }

    func weight(_ key: String, slot: GearSlot) -> Weight? {
        weights.first { w in
            w.key == key && (w.slots == nil || w.slots!.contains(slot.rawValue) || (slot.isRing && w.slots!.contains("ring"))
                || (slot == .weapon2 && w.slots!.contains("weapon")))
        }
    }
}

// MARK: - 템 → 비교 수치

public enum GearStats {
    /// 원소 저항 ref → (불, 냉, 번) 배수. 카오스는 따로.
    static let resist: [String: (Double, Double, Double)] = [
        "#% to Fire Resistance": (1, 0, 0), "#% to Cold Resistance": (0, 1, 0), "#% to Lightning Resistance": (0, 0, 1),
        "#% to all Elemental Resistances": (1, 1, 1),
        "#% to Fire and Cold Resistances": (1, 1, 0), "#% to Fire and Lightning Resistances": (1, 0, 1),
        "#% to Cold and Lightning Resistances": (0, 1, 1),
        "#% to Fire and Chaos Resistances": (1, 0, 0), "#% to Cold and Chaos Resistances": (0, 1, 0),
        "#% to Lightning and Chaos Resistances": (0, 0, 1),
    ]
    static let chaos: Set<String> = ["#% to Chaos Resistance", "#% to Fire and Chaos Resistances",
                                     "#% to Cold and Chaos Resistances", "#% to Lightning and Chaos Resistances"]
    /// ref → 비교 키
    static let keys: [String: String] = [
        "# to maximum Life": "life", "#% increased maximum Life": "lifePct",
        "#% increased Movement Speed": "ms",
        "# to Level of all Projectile Skills": "projLevel",
        "Adds # to # Physical Damage to Attacks": "addedAttack", "Adds # to # Physical Damage": "addedAttack",
        "Adds # to # Fire Damage": "addedAttack", "Adds # to # Cold Damage": "addedAttack",
        "Adds # to # Lightning Damage": "addedAttack",
        "# to Strength": "str", "# to Strength and Dexterity": "str", "# to Strength and Intelligence": "str",
        "# to Dexterity": "dex", "# to Dexterity and Intelligence": "dex",
        "# to maximum Mana": "mana", "#% increased Mana Regeneration Rate": "manaRegen",
        "Gain # Mana per enemy killed": "manaOnKill",
        "#% increased Attack Speed": "attackSpeed",
        "# to Spirit": "spirit",
        "#% increased Rarity of Items found": "rarity",
    ]

    /// 템 하나의 비교 수치. 무기 지역 옵션(추가 피해·공속)은 DPS 에 이미 들어 있어 따로 세지 않는다.
    public static func of(_ item: ParsedItem, slot: GearSlot) -> [String: Double] {
        var v: [String: Double] = [:]
        if slot.isWeapon {
            if let d = item.weapon.dps, d > 0 { v["dps"] = d }
        }
        if let a = item.armour.armour, a > 0 { v["armour"] = Double(a) }
        if let e = item.armour.evasion, e > 0 { v["evasion"] = Double(e) }
        if let es = item.armour.energyShield, es > 0 { v["es"] = Double(es) }
        if let s = item.armour.spirit, s > 0 { v["spirit", default: 0] += Double(s) }
        for m in item.mods where !m.isOption {
            guard let ref = m.statRef, let x = m.value else { continue }
            if slot.isWeapon, QueryBuilder.isLocalWeaponMod(ref) { continue }
            if [.helmet, .body, .gloves, .boots, .offhand].contains(slot), QueryBuilder.isLocalDefenceMod(ref) { continue }
            if let r = resist[ref] {
                v["res.fire", default: 0] += x * r.0
                v["res.cold", default: 0] += x * r.1
                v["res.lightning", default: 0] += x * r.2
            }
            if chaos.contains(ref) { v["res.chaos", default: 0] += x }
            if resist[ref] != nil || chaos.contains(ref) { continue }
            if ref == "# to all Attributes" {
                v["str", default: 0] += x
                v["dex", default: 0] += x
                continue
            }
            if let k = keys[ref] { v[k, default: 0] += x }
        }
        return v
    }

    static let elements = ["res.fire", "res.cold", "res.lightning"]
}

// MARK: - 비교 결과

public struct GearResult: Sendable {
    public enum Verdict: String, Sendable {
        case better = "교체 추천"
        case similar = "비슷"
        case worse = "별로"
    }
    public struct Row: Sendable, Equatable {
        public let key: String
        public let label: String
        public let current: Double
        public let candidate: Double
        /// 점수(생명력 1 = 1점, 추정 비중)
        public let points: Double
        public var delta: Double { candidate - current }
    }
    public struct Resist: Sendable, Equatable {
        public let label: String
        public let before: Double
        public let after: Double
    }
    /// nil 이면 비교할 내 장비가 없음(missing 참고)
    public let verdict: Verdict?
    public let slot: GearSlot
    public let rows: [Row]
    public let resists: [Resist]
    public let cap: Double
    public let score: Double
    /// 같은 부위 기억이 없을 때 그 부위 이름
    public let missing: String?
    /// 무기: 1번·2번을 다 기억했으면 2번 무기와 비교한 결과(무기 세트는 바꿔 들며 따로 쓰므로 둘 다 보인다)
    public var also: [GearResult] = []
    /// 보일 결과들(이 결과 + also)
    public var all: [GearResult] { [self] + also }

    /// 미리보기 한 줄
    public var line: String {
        if let m = missing { return "내 장비: \(m) 기억 전 — 장착한 템 위에서 '내 장비로 기억'" }
        guard let v = verdict else { return "" }
        let top = rows.filter { abs($0.points) >= 1 }.sorted { abs($0.points) > abs($1.points) }.prefix(3)
        let parts = top.map { GearResult.short($0) }
        let vs = slot.isRing || slot.isWeapon ? " (\(slot.label) 대신)" : ""
        return "내 장비 대비\(vs): \(v.rawValue)" + (parts.isEmpty ? "" : " — " + parts.joined(separator: "·"))
    }

    static func short(_ r: Row) -> String {
        let d = r.delta
        let num = abs(d) >= 10 || d == d.rounded() ? String(Int(d.rounded())) : String(format: "%.1f", d)
        let sign = d > 0 ? "+" : ""
        let unit = r.key.hasPrefix("res.") || ["ms", "lifePct", "manaRegen", "attackSpeed", "rarity", "dpsPct"].contains(r.key) ? "%" : ""
        return "\(r.label) \(sign)\(num)\(unit)"
    }
}

public enum GearCompare {
    /// 후보 템을 같은 부위 내 장비와 비교. 반지는 두 칸 중 바꿨을 때 더 나은 쪽과 비교한다.
    /// 무기는 기억한 칸(1번·2번)마다 비교한다: 1번 결과에 2번 결과를 also 로 붙인다.
    /// resistOffset: 장비 밖 저항(패시브·액트 감소 등, 불/냉/번). 모르면 0(장비 합계만).
    public static func compare(_ candidate: ParsedItem, gear: [GearSlot: ParsedItem], profile: BuildProfile,
                               resistOffset: [String: Double] = [:]) -> GearResult? {
        guard let slot0 = GearSlot.of(candidate) else { return nil }
        let targets: [GearSlot] = slot0.isRing ? [.ring1, .ring2] : slot0.isWeapon ? [.weapon, .weapon2] : [slot0]
        let have = targets.filter { gear[$0] != nil }
        guard !have.isEmpty else {
            return GearResult(verdict: nil, slot: slot0, rows: [], resists: [], cap: profile.resistCap, score: 0,
                              missing: slot0.isRing ? "반지" : slot0.isWeapon ? "무기" : slot0.label)
        }
        if slot0.isWeapon {
            var rs = have.map { evaluate(candidate, replacing: $0, gear: gear, profile: profile, offset: resistOffset) }
            var first = rs.removeFirst()
            first.also = rs
            return first
        }
        // 반지 한 칸만 기억했으면 빈 칸이 있는 셈이라 그 칸에 끼는 것으로 본다
        let options: [GearSlot?] = slot0.isRing && have.count == 1 ? [nil] : have.map { Optional($0) }
        let results = options.map { evaluate(candidate, replacing: $0 ?? (slot0.isRing ? (have[0] == .ring1 ? .ring2 : .ring1) : slot0),
                                             gear: gear, profile: profile, offset: resistOffset) }
        return results.max { $0.score < $1.score }
    }

    static func evaluate(_ cand: ParsedItem, replacing slot: GearSlot, gear: [GearSlot: ParsedItem], profile: BuildProfile,
                         offset: [String: Double]) -> GearResult {
        let cur = gear[slot].map { GearStats.of($0, slot: slot) } ?? [:]
        let new = GearStats.of(cand, slot: slot)
        // 저항: 기억한 장비 전체 합계(+장비 밖 보정)에서 이 칸만 바꿨을 때. 상한을 넘는 부분은 0점.
        // 무기 세트는 한 번에 하나만 쓴다: 2번 무기 칸을 바꿀 때만 2번 세트, 그 밖에는 1번 세트 저항을 센다(추정: 평소 1번 세트).
        let otherSet: GearSlot = slot == .weapon2 ? .weapon : .weapon2
        var total: [String: Double] = [:]
        for (s, it) in gear where s != otherSet {
            for (k, x) in GearStats.of(it, slot: s) where k.hasPrefix("res.") { total[k, default: 0] += x }
        }
        let cap = profile.resistCap
        var resists: [GearResult.Resist] = []
        var rows: [GearResult.Row] = []
        let names = ["res.fire": "불 저항", "res.cold": "냉기 저항", "res.lightning": "번개 저항"]
        var resPoints = 0.0
        let rw = profile.weight("res", slot: slot)?.points ?? 0
        for e in GearStats.elements {
            let before = (total[e] ?? 0) + (offset[e] ?? 0)
            let after = before - (cur[e] ?? 0) + (new[e] ?? 0)
            resists.append(.init(label: names[e]!, before: before, after: after))
            let gain = min(after, cap) - min(before, cap)
            resPoints += gain * rw
            if (cur[e] ?? 0) != (new[e] ?? 0) {
                rows.append(.init(key: e, label: names[e]!, current: cur[e] ?? 0, candidate: new[e] ?? 0, points: gain * rw))
            }
        }
        // 그 밖: 수치 차이 × 비중. DPS 는 비율(로그)로 본다.
        let keys = Set(cur.keys).union(new.keys).filter { !$0.hasPrefix("res.") || $0 == "res.chaos" }
        for k in keys.sorted() {
            let a = cur[k] ?? 0, b = new[k] ?? 0
            guard a != b, let w = profile.weight(k, slot: slot) else { continue }
            var pts = (b - a) * w.points
            if k == "dps" {
                pts = a > 0 && b > 0 ? log(b / a) * 100 * w.points : (b > a ? 100 * w.points : -100 * w.points)
            }
            rows.append(.init(key: k, label: w.label, current: a, candidate: b, points: pts))
        }
        let score = rows.filter { !$0.key.hasPrefix("res.") || $0.key == "res.chaos" }.reduce(0) { $0 + $1.points } + resPoints
        let verdict: GearResult.Verdict = score >= profile.verdictPoints ? .better
            : score <= -profile.verdictPoints ? .worse : .similar
        return GearResult(verdict: verdict, slot: slot, rows: rows.sorted { abs($0.points) > abs($1.points) },
                          resists: resists, cap: cap, score: score, missing: nil)
    }
}

// MARK: - 내 장비(부위별 템 텍스트만 로컬 저장)

public final class MyGear: @unchecked Sendable {
    public struct Entry: Codable, Sendable {
        public let text: String
        public let savedAt: Date
    }
    struct File: Codable {
        var version = 1
        var slots: [String: Entry]
    }

    public let fileURL: URL?
    private let lock = NSLock()
    private var slots: [GearSlot: Entry] = [:]

    public init(fileURL: URL?) {
        self.fileURL = fileURL
        load()
    }

    public static var defaultFileURL: URL? {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first?
            .appendingPathComponent("PoE2PriceCheck/my-gear.json")
    }

    public var entries: [GearSlot: Entry] { lock.lock(); defer { lock.unlock() }; return slots }

    /// 기억: 반지는 빈 칸 → 없으면 오래된 칸을 바꾼다. 같은 텍스트면 그대로. 돌려주는 값은 저장한 칸.
    /// 무기는 고른 칸(slot: 1번·2번) → 안 골랐으면 같은 텍스트가 있는 칸(그대로) → 1번 무기.
    @discardableResult
    public func remember(_ text: String, item: ParsedItem, slot chosen: GearSlot? = nil, now: Date = Date()) -> GearSlot? {
        guard var slot = GearSlot.of(item) else { return nil }
        lock.lock()
        if slot.isRing {
            if let same = [GearSlot.ring1, .ring2].first(where: { slots[$0]?.text == text }) {
                lock.unlock()
                return same
            }
            if slots[.ring1] == nil { slot = .ring1 }
            else if slots[.ring2] == nil { slot = .ring2 }
            else { slot = slots[.ring1]!.savedAt <= slots[.ring2]!.savedAt ? .ring1 : .ring2 }
        }
        if slot.isWeapon {
            if let c = chosen, c.isWeapon {
                slot = c
            } else if let same = [GearSlot.weapon, .weapon2].first(where: { slots[$0]?.text == text }) {
                lock.unlock()
                return same
            }
        }
        slots[slot] = Entry(text: text, savedAt: now)
        lock.unlock()
        save()
        return slot
    }

    /// 무기를 기억하기 전에 1번·2번 칸을 물어야 하는지: 무기이고 같은 텍스트가 어느 칸에도 없을 때
    public func needsWeaponChoice(_ text: String, item: ParsedItem) -> Bool {
        guard GearSlot.of(item)?.isWeapon == true else { return false }
        let s = entries
        return !s.contains { $0.key.isWeapon && $0.value.text == text }
    }

    public func clear() {
        lock.lock(); slots.removeAll(); lock.unlock()
        if let url = fileURL { try? FileManager.default.removeItem(at: url) }
    }

    /// 기억한 텍스트를 다시 읽는다(읽지 못한 것은 뺌)
    public func parsed(_ parse: (String) throws -> ParsedItem) -> [GearSlot: ParsedItem] {
        var out: [GearSlot: ParsedItem] = [:]
        for (s, e) in entries { if let it = try? parse(e.text) { out[s] = it } }
        return out
    }

    private func load() {
        guard let url = fileURL, let data = try? Data(contentsOf: url) else { return }
        let dec = JSONDecoder()
        dec.dateDecodingStrategy = .iso8601
        guard let f = try? dec.decode(File.self, from: data) else { return }
        lock.lock()
        for (k, v) in f.slots { if let s = GearSlot(rawValue: k) { slots[s] = v } }
        lock.unlock()
    }

    private func save() {
        guard let url = fileURL else { return }
        let enc = JSONEncoder()
        enc.dateEncodingStrategy = .iso8601
        enc.outputFormatting = [.sortedKeys, .prettyPrinted]
        let snapshot = entries
        guard let data = try? enc.encode(File(slots: Dictionary(uniqueKeysWithValues: snapshot.map { ($0.key.rawValue, $0.value) })))
        else { return }
        try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try? data.write(to: url, options: .atomic)
    }
}
