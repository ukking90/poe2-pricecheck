import Foundation

/// 플라스크·호신부 비교와 안내. 거래소를 부르지 않고 템 텍스트와 데이터 파일 두 개로만 본다.
/// 낫다·별로(점수)를 정하지 않는다. 보이는 것은 셋뿐이다:
/// 무엇이 다른지, 옵션의 지금 값과 최고 값, 상위권이 많이 쓴 종류.

// MARK: - 데이터(Resources/data/flask-charm-*.json)

public struct FlaskGuide: Sendable {
    /// 옵션 한 줄. label 의 # 자리에 값이 들어가고 "+#"이면 부호를 붙인다
    public struct Stat: Codable, Sendable {
        public let ref: String
        public let label: String
        /// 템 속성 줄에 이미 반영되는 수치: amount 회복량, used 사용당 충전, max 충전 최대치, seconds 지속시간
        public let prop: String?
        /// 최고 등급의 범위(파서의 부호와 같음). 값이 없는 옵션이면 nil
        public let best: [Double]?
    }
    /// 접두·접미 하나(두 줄짜리면 stats 가 둘)
    public struct Option: Codable, Sendable {
        public let gen: String
        public let tiers: Int
        /// 최고 등급이 붙기 시작하는 아이템 레벨
        public let level: Int
        public let stats: [Stat]
    }
    public struct Base: Codable, Sendable {
        public let ref: String
        public let name: String
        public let slot: String
        /// 호신부만: 짧은 이름("해동")과 발동하는 때("동결될 때")
        public let short: String?
        public let when: String?
    }
    public struct OptionTable: Codable, Sendable {
        public let checked: String
        public let game: String
        public let source: String
        public let urls: [String]
        public let note: String
        public let bases: [Base]
        public let options: [String: [Option]]
    }
    public struct Use: Codable, Sendable {
        public let ref: String
        public let name: String
        public let base: String
        public let count: Int
    }
    public struct Usage: Codable, Sendable {
        public let checked: String
        public let source: String
        public let url: String
        public let build: String
        public let short: String
        public let minLevel: Int
        public let sample: Int
        public let note: String
        public let uses: [String: [Use]]
    }

    /// 파일이 없거나 깨졌으면 nil(비교는 옵션 원문으로 그대로 된다)
    public let table: OptionTable?
    public let usage: Usage?

    public init(directory: URL) {
        func read<T: Decodable>(_ name: String) -> T? {
            (try? Data(contentsOf: directory.appendingPathComponent(name))).flatMap { try? JSONDecoder().decode(T.self, from: $0) }
        }
        table = read("flask-charm-options.json")
        usage = read("flask-charm-usage.json")
    }

    /// 데이터 파일에서 쓰는 칸 이름(호신부는 세 칸이 한 표)
    static func key(_ slot: GearSlot) -> String { slot.isCharm ? "charm" : slot.rawValue }

    // MARK: 종류

    /// 바탕 템의 영어 이름(같은 종류인지 가르는 열쇠). 사전에 없으면 자료의 이름으로, 그래도 없으면 템에 적힌 이름으로
    func baseRef(_ item: ParsedItem) -> String { base(item)?.ref ?? item.baseInfo?.ref ?? item.baseType ?? item.name }

    func base(_ item: ParsedItem) -> Base? {
        if let r = item.baseInfo?.ref { return table?.bases.first { $0.ref == r } }
        let names = [item.baseType, item.name].compactMap { $0 }
        return table?.bases.filter { b in names.contains { $0.contains(b.name) || $0.contains(b.ref) } }
            .max { $0.name.count < $1.name.count }
    }

    /// 짧은 이름: 호신부는 "해동"(감정된 고유는 "태동하는 희망·해동"), 플라스크는 바탕 템 이름
    public func kindName(_ item: ParsedItem) -> String {
        let b = base(item)
        let kind = b?.short ?? b?.name ?? item.baseType ?? item.name
        return item.rarity == .unique && !item.isUnidentified ? "\(item.name)·\(kind)" : kind
    }

    /// "해동(동결될 때)". 자료에 없는 호신부는 템에 적힌 고정 옵션을 그대로 쓴다
    func job(_ item: ParsedItem) -> String {
        let when = base(item)?.when ?? item.mods.first { $0.type == .implicit }?.text
        return kindName(item) + (when.map { "(\($0))" } ?? "")
    }

    // MARK: 옵션

    /// 템의 옵션들. 마법 템이면 옵션 표에서 찾아 최고 등급을 붙이고, 고유템이면 고급 복사에 적힌 그 고유의 범위를 붙인다.
    func options(_ item: ParsedItem) -> [FlaskOption] {
        guard let slot = GearSlot.of(item) else { return [] }
        let known = table?.options[Self.key(slot)] ?? []
        // 발동 조건("Used when you become …")은 옵션이 아니다. 일반 복사에서 표식이 빠져도 옵션으로 세지 않는다
        var left = item.mods.filter { $0.type != .implicit && !(slot.isCharm && $0.statRef?.hasPrefix("Used when") == true) }
        var out: [FlaskOption] = []
        if item.rarity != .unique {
            // 두 줄짜리(예: 회복량 50% 감소 + 전부 즉시 회복)를 먼저 맞춰야 한 줄짜리 "회복량"으로 잘못 보지 않는다
            for o in known.sorted(by: { $0.stats.count > $1.stats.count }) {
                let found = o.stats.compactMap { s in
                    left.first { $0.statRef == s.ref && (s.best == nil || ($0.value ?? 0) * s.best![0] > 0) }
                }
                guard found.count == o.stats.count else { continue }
                left.removeAll { found.contains($0) }
                out.append(FlaskOption(parts: zip(o.stats, found).map { ($0, $1.value) }, tier: found[0].tier, of: o))
            }
        }
        let labels = Dictionary(known.flatMap(\.stats).map { ($0.ref, $0) }, uniquingKeysWith: { a, _ in a })
        for m in left {
            let s = m.statRef.flatMap { labels[$0] } ?? Stat(ref: m.text, label: m.text, prop: nil, best: nil)
            var o = FlaskOption(parts: [(s, m.value)], tier: nil, of: nil)
            if let lo = m.rollMin, let hi = m.rollMax, lo != hi { o.roll = FlaskText.span(s.label, lo, hi) }
            out.append(o)
        }
        return out + (item.flask?.unreadOptions ?? []).map {
            FlaskOption(parts: [(Stat(ref: $0, label: $0, prop: nil, best: nil), nil)], tier: nil, of: nil)
        }
    }

    /// 화면에 보일 옵션 줄(지금 값과 최고 값)
    func optionLines(_ item: ParsedItem) -> [String] { optionsUnread(item) ? ["옵션 줄을 읽지 못함"] : options(item).map(\.detail) }

    /// 마법·고유는 옵션이 반드시 있다. 하나도 없으면 문구가 달라 못 읽은 것이다
    func optionsUnread(_ item: ParsedItem) -> Bool {
        [.magic, .unique].contains(item.rarity) && !item.isUnidentified && options(item).isEmpty
    }

    /// 이 템에서 못 읽은 줄: "회복 줄「5초 동안 생명력 355 회복」", "옵션 줄"
    func unread(_ item: ParsedItem) -> [String] {
        var out = item.flask.map { $0.missingLines(item) } ?? ["속성 줄"]
        if !out.isEmpty, let raw = item.flask?.effects, !raw.isEmpty { out[out.count - 1] += "「\(raw.joined(separator: " / "))」" }
        return out + (optionsUnread(item) ? ["옵션 줄"] : [])
    }

    // MARK: 많이 쓴 종류

    /// 상위권이 많이 쓴 종류와 내게 없는 종류. mine: 기억한 같은 칸의 템들, this: 지금 보는 템
    func popular(_ slot: GearSlot, mine: [ParsedItem], this: ParsedItem?) -> FlaskPopular? {
        guard let u = usage, let uses = u.uses[Self.key(slot)], !uses.isEmpty else { return nil }
        let what = slot.isCharm ? "호신부" : slot.label
        func matches(_ use: Use, _ item: ParsedItem) -> Bool {
            use.ref == use.base ? baseRef(item) == use.base : item.info?.ref == use.ref && !item.isUnidentified
        }
        func short(_ use: Use) -> String {
            guard let s = table?.bases.first(where: { $0.ref == use.base })?.short else { return use.name }
            return use.ref == use.base ? s : "\(use.name)(\(s))"
        }
        let kinds = uses.map { use in
            "\(short(use)) \(use.count)" + (mine.contains { matches(use, $0) } ? " ✓" : "") + (this.map { matches(use, $0) } == true ? " ◀이 템" : "")
        }
        var missing: String
        if mine.isEmpty {
            missing = "내 \(what): 기억 전"
        } else if slot.isCharm {
            // 고유(태동하는 희망)도 바탕 종류(해동)로 센다: 하는 일이 같다
            let have = Set(mine.map(baseRef))
            var seen = have
            let lacking = uses.filter { seen.insert($0.base).inserted }
                .map { use in table?.bases.first { $0.ref == use.base }?.short ?? use.base }
            missing = lacking.isEmpty ? "위 종류가 내게 모두 있음" : "내게 없는 종류: " + lacking.joined(separator: " · ")
                + " (낄 수 있는 칸은 허리띠에 따라 1~3개)"
        } else if mine.contains(where: { m in uses.contains { matches($0, m) } }) {
            missing = "내 것도 위 종류: \(kindName(mine[0]))"
        } else {
            missing = "내 것은 위 종류가 아님: \(kindName(mine[0]))"
        }
        return FlaskPopular(title: "상위권이 많이 쓴 \(what) — \(u.short) \(u.minLevel)레벨 이상 \(u.sample)명이 낀 개수",
                            kinds: kinds.joined(separator: " · "), missing: missing,
                            source: "\(u.source) \(u.checked), \(u.build) · 많이 쓴 종류일 뿐, 어떤 옵션이 좋은지는 이 통계에 없음")
    }
}

public struct FlaskPopular: Sendable, Equatable {
    public let title: String
    /// "해동 199 ✓ · 은 106 · 소화 81 ◀이 템" (✓ = 내게 있음)
    public let kinds: String
    public let missing: String
    public let source: String
}

// MARK: - 옵션 하나

public struct FlaskOption: Sendable {
    let parts: [(stat: FlaskGuide.Stat, value: Double?)]
    /// 고급 복사에 적힌 등급(1이 최고)
    public let tier: Int?
    let option: FlaskGuide.Option?
    /// 고유템: 이 옵션의 굴림 범위
    public var roll: String?

    init(parts: [(FlaskGuide.Stat, Double?)], tier: Int?, of option: FlaskGuide.Option?) {
        self.parts = parts.map { (stat: $0.0, value: $0.1) }
        self.tier = tier
        self.option = option
    }

    var key: String { parts.map(\.stat.ref).joined(separator: "\n") }
    /// "얻는 충전량 +40%"
    public var text: String { parts.map { FlaskText.fill($0.stat.label, $0.value) }.joined(separator: ", ") }

    /// 최고 등급인지. 일반 복사라 등급을 모르면 값으로 본다(두 줄짜리는 등급마다 달라지는 첫 줄로)
    var isBest: Bool {
        if let t = tier { return t == 1 }
        guard let p = parts.first, let best = p.stat.best, let v = p.value else { return false }
        return abs(v) >= abs(best[0])
    }

    /// 상세 한 줄: 지금 값 / 이 옵션의 최고 값(사실만)
    public var detail: String {
        if let r = roll { return "\(text) — 이 고유의 범위 \(r)" }
        guard let o = option else { return text }
        let now = tier.map { " (\($0)등급)" } ?? ""
        if o.tiers == 1 { return "\(text) — 등급이 하나뿐인 옵션" }
        let best = parts[0].stat.best.map { FlaskText.span(parts[0].stat.label, $0[0], $0[1]) } ?? ""
        return isBest ? "\(text)\(now) — 최고 등급(\(best))" : "\(text)\(now) — 최고 1등급은 \(best)(아이템 레벨 \(o.level)부터)"
    }
}

/// 값을 문구에 넣는 규칙
enum FlaskText {
    static func num(_ v: Double) -> String {
        let a = (abs(v) * 100).rounded() / 100
        if a == a.rounded() { return String(Int(a)) }
        let s = String(format: "%.2f", a)
        return s.hasSuffix("0") ? String(s.dropLast()) : s
    }

    /// "+#%" → "+40%" / "-26%", "#%" → "30%"
    static func fill(_ label: String, _ v: Double?) -> String {
        guard let v else { return label }
        return put(label, one(label, v))
    }

    /// 두 값의 변화: "+40%→+62%"
    static func change(_ label: String, _ a: Double, _ b: Double) -> String { put(label, one(label, a) + "→" + one(label, b)) }

    /// 범위만: "+63~70%", "-30~-32%", "0.25"
    static func span(_ label: String, _ lo: Double, _ hi: Double) -> String {
        let unit = label.contains("#%") ? "%" : ""
        let (a, b) = abs(lo) <= abs(hi) ? (lo, hi) : (hi, lo)
        return a == b ? one(label, a) : sign(label, a) + num(a) + "~" + (b < 0 ? "-" : "") + num(b) + unit
    }

    private static func sign(_ label: String, _ v: Double) -> String { v < 0 ? "-" : label.contains("+#") ? "+" : "" }
    private static func one(_ label: String, _ v: Double) -> String { sign(label, v) + num(v) + (label.contains("#%") ? "%" : "") }
    private static func put(_ label: String, _ value: String) -> String {
        for hole in ["+#%", "#%", "+#", "#"] where label.contains(hole) { return label.replacingOccurrences(of: hole, with: value) }
        return label
    }
}

// MARK: - 비교

public struct FlaskResult: Sendable {
    public let slot: GearSlot
    /// 내 것과 무엇이 다른지. 수치, 못 읽은 줄, 값이 다른 옵션, 이 템만·내 것만 있는 옵션을 한 줄씩(없으면 뺌).
    /// 내 장비를 하나도 기억하지 않았으면 비어 있다
    public let lines: [String]
    /// 같은 칸 기억이 없어서 비교하지 못했는지
    public let missing: Bool
    /// 이 템의 옵션마다 지금 값과 최고 값(상세)
    public let options: [String]
    /// 많이 쓴 종류(상세)
    public let popular: FlaskPopular?
}

public enum FlaskCompare {
    /// 같은 종류끼리만 비교한다: 생명력은 생명력, 마나는 마나, 호신부는 같은 바탕 종류. 다른 종류의 호신부면 하는 일만 보인다.
    public static func compare(_ item: ParsedItem, gear: [GearSlot: ParsedItem], guide: FlaskGuide) -> FlaskResult? {
        guard let slot = GearSlot.of(item), slot.isFlaskOrCharm else { return nil }
        let slots = slot.isCharm ? GearSlot.charms : [slot]
        let mine = slots.compactMap { s in gear[s].map { (slot: s, item: $0) } }
        var lines: [String] = []
        if mine.isEmpty {
            let what = slot.isCharm ? "호신부" : slot.label
            if !gear.isEmpty { lines = ["내 장비: \(what) 기억 전 — 장착한 템 위에서 '내 장비로 기억'"] }
        } else if slot.isCharm {
            let same = mine.filter { guide.baseRef($0.item) == guide.baseRef(item) }
            for m in same {
                lines += diff(mine: m.item, item, guide: guide, name: "\(guide.base(m.item)?.name ?? "호신부")(\(m.slot.rawValue.suffix(1))번)")
            }
            if same.isEmpty {
                lines = ["내 호신부와 하는 일이 다름 — 이 템: \(guide.job(item))",
                         "내 것: " + mine.map { guide.job($0.item) }.joined(separator: " · ")]
            }
        } else {
            lines = diff(mine: mine[0].item, item, guide: guide, name: "장비")
        }
        return FlaskResult(slot: slot, lines: lines, missing: mine.isEmpty, options: guide.optionLines(item),
                           popular: guide.popular(slot, mine: mine.map(\.item), this: item))
    }

    /// 첫 줄은 속성 줄의 수치, 다음은 수치에 안 나타나는 옵션.
    /// 못 읽은 줄이 있으면 같다고 하지 않고 무엇을 못 읽었는지 적는다.
    static func diff(mine: ParsedItem, _ item: ParsedItem, guide: FlaskGuide, name: String) -> [String] {
        let nums = numbers(mine, item)
        let unread = [("이 템", item), ("내 것", mine)].compactMap { who, i in
            let u = guide.unread(i)
            return u.isEmpty ? nil : "\(who)의 " + u.joined(separator: "·")
        }
        let opts = optionChanges(mine, item, guide: guide)
        if nums.isEmpty, unread.isEmpty, opts.isEmpty { return ["내 \(name) 대비: 차이 없음"] }
        let same = unread.isEmpty ? "수치는 같음" : "읽은 수치는 같음"
        return ["내 \(name) 대비: " + (mine.flask == nil || item.flask == nil ? "수치를 견줄 수 없음" : nums.isEmpty ? same : nums.joined(separator: " · "))]
            + (unread.isEmpty ? [] : ["읽지 못함: " + unread.joined(separator: " / ")]) + opts
    }

    static func numbers(_ a: ParsedItem, _ b: ParsedItem) -> [String] {
        guard let x = a.flask, let y = b.flask else { return [] }
        var out: [String] = []
        func change(_ label: String, _ p: Double?, _ q: Double?, _ unit: String = "") {
            if let p, let q, p != q { out.append("\(label) \(FlaskText.num(p))→\(FlaskText.num(q))\(unit)") }
        }
        if let p = x.amount, let q = y.amount, let s = x.seconds, let t = y.seconds, x.repeats != y.repeats || (p != q && s != t) {
            // 시간이 다르면 회복량만 견줄 수 없으므로 붙여 적는다: "355(5초)→1104(3초)", "310(3초)→46(2초마다)"
            func how(_ amount: Double, _ seconds: Double, _ repeats: Bool) -> String {
                "\(FlaskText.num(amount))(\(FlaskText.num(seconds))초\(repeats ? "마다" : ""))"
            }
            out.append("회복량 \(how(p, s, x.repeats))→\(how(q, t, y.repeats))")
        } else {
            change("회복량", x.amount, y.amount)
            change(x.amount == nil && y.amount == nil ? "지속시간" : "회복 시간", x.seconds, y.seconds, "초")
        }
        change("사용당 충전", x.chargesUsed, y.chargesUsed)
        change("충전 최대치", x.chargesMax, y.chargesMax)
        change("퀄리티", Double(a.quality ?? 0), Double(b.quality ?? 0), "%")
        // 뜻을 모르는 속성 줄도 글이 다르면 다르다고 한다(언어가 다르면 글로 견줄 수 없음)
        if a.lang == b.lang, x.effects != y.effects, x.missingLines(a).isEmpty, y.missingLines(b).isEmpty {
            func raw(_ f: FlaskProps) -> String { f.effects.isEmpty ? "없음" : "「\(f.effects.joined(separator: " / "))」" }
            out.append("그 밖의 속성 \(raw(x))→\(raw(y))")
        }
        return out
    }

    /// 옵션 줄들: 값이 다른 것, 이 템만 있는 것, 내 것만 있는 것을 줄마다 나눈다(길어서 잘려도 다른 쪽이 사라지지 않게)
    static func optionChanges(_ a: ParsedItem, _ b: ParsedItem, guide: FlaskGuide) -> [String] {
        if a.isUnidentified || b.isUnidentified { return ["옵션: 미확인이라 비교 못 함"] }
        // 옵션을 못 읽은 템과는 견주지 않는다: 다른 쪽 옵션이 모두 "한쪽만 있는 것"처럼 보인다(못 읽었다는 줄은 diff 가 적음)
        if guide.optionsUnread(a) || guide.optionsUnread(b) { return [] }
        // 수치 줄에 이미 나타나는 옵션(회복량 증가 등)은 두 번 적지 않는다
        func shown(_ o: FlaskOption) -> Bool {
            o.parts.allSatisfy { p in
                guard let k = p.stat.prop else { return false }
                return [a, b].allSatisfy { i in
                    switch k {
                    case "amount": return i.flask?.amount != nil
                    case "used": return i.flask?.chargesUsed != nil
                    case "max": return i.flask?.chargesMax != nil
                    default: return i.flask?.seconds != nil
                    }
                }
            }
        }
        let x = guide.options(a).filter { !shown($0) }, y = guide.options(b).filter { !shown($0) }
        var changed: [String] = []
        for o in x {
            guard let n = y.first(where: { $0.key == o.key }) else { continue }
            let parts = zip(o.parts, n.parts).compactMap { p, q -> String? in
                guard let v = p.value, let w = q.value, v != w else { return nil }
                return FlaskText.change(p.stat.label, v, w)
            }
            changed += parts
        }
        let only = y.filter { o in !x.contains { $0.key == o.key } }.map(\.text)
        let lost = x.filter { o in !y.contains { $0.key == o.key } }.map(\.text)
        return [("옵션", changed), ("이 템만 있는 옵션", only), ("내 것만 있는 옵션", lost)]
            .compactMap { head, list in list.isEmpty ? nil : "\(head): " + list.joined(separator: ", ") }
    }
}

// MARK: - 내 장비 화면에 보일 내용

public struct GearSheet: Sendable {
    public struct Row: Sendable {
        public let label: String
        /// nil 이면 기억 전
        public let name: String?
        public let lines: [String]
    }
    public struct Group: Sendable {
        public let title: String
        public let rows: [Row]
        public let popular: FlaskPopular?
    }
    public let groups: [Group]
    /// 옵션 최고 값의 출처
    public let source: String?
    /// 장비 파일의 문제(읽지 못함·남겨 둠·쓰지 못함)
    public let problem: String?

    static func make(gear: [GearSlot: ParsedItem], guide: FlaskGuide, problem: String? = nil) -> GearSheet {
        func row(_ s: GearSlot) -> Row {
            let it = gear[s]
            let lines = s.isFlaskOrCharm ? it.map { [summary($0, guide)] + guide.optionLines($0) } ?? [] : []
            return Row(label: s.label, name: it?.displayName, lines: lines)
        }
        func group(_ title: String, _ slots: [GearSlot]) -> Group {
            Group(title: title, rows: slots.map(row),
                  popular: slots[0].isFlaskOrCharm ? guide.popular(slots[0], mine: slots.compactMap { gear[$0] }, this: nil) : nil)
        }
        // 허리띠에 적힌 호신부 슬롯 수(패시브로 늘 수 있어 참고로만 보인다)
        let belt = gear[.belt].map(charmSlots).flatMap { $0 > 0 ? " — 내 허리띠의 호신부 슬롯 \($0)개" : nil } ?? ""
        return GearSheet(groups: [
            group("장비", GearSlot.allCases.filter { !$0.isFlaskOrCharm }),
            group("플라스크", [.lifeFlask]), group("", [.manaFlask]),
            group("호신부" + belt, GearSlot.charms),
        ], source: guide.table.map { "옵션 최고 값: \($0.source) \($0.checked), \($0.game)" }, problem: problem)
    }

    static func charmSlots(_ belt: ParsedItem) -> Int {
        Int(belt.mods.filter { ["Has # Charm Slot", "# Charm Slot"].contains($0.statRef) }.compactMap(\.value).reduce(0, +))
    }

    /// 속성 한 줄: "3초 동안 회복량 1104 · 사용당 충전 10(최대 75) · 퀄리티 20%"
    static func summary(_ item: ParsedItem, _ guide: FlaskGuide) -> String {
        guard let f = item.flask else { return "속성 줄을 읽지 못함" }
        var out: [String] = []
        if let w = guide.base(item)?.when { out.append("\(w) 사용") }
        if let s = f.seconds {
            out.append(f.amount.map { "\(FlaskText.num(s))초\(f.repeats ? "마다" : " 동안") 회복량 \(FlaskText.num($0))" } ?? "\(FlaskText.num(s))초 지속")
        }
        if let u = f.chargesUsed, let m = f.chargesMax { out.append("사용당 충전 \(FlaskText.num(u))(최대 \(FlaskText.num(m)))") }
        if let q = item.quality { out.append("퀄리티 \(q)%") }
        return (out + f.missingLines(item).map { "\($0)을 읽지 못함" } + f.effects).joined(separator: " · ")
    }
}
