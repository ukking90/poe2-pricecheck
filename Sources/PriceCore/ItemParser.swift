import Foundation

/// Ctrl+C(간단) / Ctrl+Alt+C(고급) 로 복사한 템 텍스트를 읽는다.
/// 구조는 EE2 renderer/src/parser/Parser.ts 를 따랐다:
/// "--------" 로 나뉜 구역마다 이름판 → 속성(피해·방어) → 요구 사항 → 아이템 레벨 → 옵션 순으로 본다.
public struct ItemParser {
    public let data: GameData

    public init(data: GameData) { self.data = data }

    static let separator = "--------"
    // 간단 복사에서 줄 끝에 붙는 옵션 종류 표식(EE2 advanced-mod-desc.ts, 언어와 무관하게 영어로 붙음)
    static let markers: [(String, ModType)] = [
        (" (implicit)", .implicit), (" (enchant)", .enchant), (" (added rune)", .rune), (" (rune)", .rune),
        (" (crafted)", .crafted), (" (fractured)", .fractured), (" (desecrated)", .desecrated),
    ]

    public func parse(_ clipboard: String) throws -> ParsedItem {
        guard let lang = ClientStrings.detect(clipboard) else { throw PriceError.notAnItem }
        let s = ClientStrings.of(lang)
        let text = clipboard.replacingOccurrences(of: "\u{200b}", with: "")
        var sections: [[String]] = [[]]
        for raw in text.components(separatedBy: .newlines) {
            let line = raw.trimmingCharacters(in: .whitespaces)
            if line == Self.separator { sections.append([]) } else if !line.isEmpty { sections[sections.count - 1].append(line) }
        }
        sections.removeAll { $0.isEmpty }
        guard !sections.isEmpty else { throw PriceError.notAnItem }

        // "아이템 착용 불가" 줄이 이름판을 둘로 나누는 경우
        if sections.count > 1, sections[0].count == 3, sections[0][2] == s.cannotUseItem {
            sections[1].insert(contentsOf: sections[0].prefix(2), at: 0)
            sections.removeFirst()
        }

        // 이름판
        var header = sections.removeFirst()
        var itemClass = ""
        if let first = header.first, first.hasPrefix(s.itemClass) {
            itemClass = String(first.dropFirst(s.itemClass.count))
            header.removeFirst()
        }
        var rarityText = ""
        if let first = header.first, first.hasPrefix(s.rarity) {
            rarityText = String(first.dropFirst(s.rarity.count))
            header.removeFirst()
        }
        guard var name = header.first else { throw PriceError.notAnItem }
        var baseType: String? = header.count > 1 ? header[1] : nil

        let rarity: Rarity
        switch rarityText {
        case s.rarityNormal, s.rarityQuest: rarity = .normal
        case s.rarityMagic: rarity = .magic
        case s.rarityRare: rarity = .rare
        case s.rarityUnique: rarity = .unique
        case s.rarityCurrency: rarity = .currency
        case s.rarityGem: rarity = .gem
        case s.rarityDivCard: rarity = .divinationCard
        default: rarity = .unknown
        }

        let isUnidentified = sections.contains { $0.count == 1 && $0[0].hasPrefix(s.unidentifiedPrefix) }

        // 사전에서 찾기
        var info: ItemInfo?
        var baseInfo: ItemInfo?
        switch rarity {
        case .normal:
            if name.hasPrefix(s.superiorPrefix), data.items(named: name).isEmpty {
                name = String(name.dropFirst(s.superiorPrefix.count))
            }
            baseInfo = data.items(named: name).first
            baseType = name
            info = baseInfo
        case .magic:
            baseInfo = data.baseType(inMagicName: name)
            baseType = baseInfo?.name
            info = baseInfo
        case .rare:
            if let b = baseType { baseInfo = data.items(named: b).first }
            if baseInfo == nil, isUnidentified { baseInfo = data.items(named: name).first; baseType = name }
            info = baseInfo
        case .unique:
            if isUnidentified || baseType == nil {
                baseInfo = data.items(named: name).first(where: { $0.ns == .item })
                baseType = name
                info = baseInfo
            } else {
                baseInfo = baseType.flatMap { data.items(named: $0).first(where: { $0.ns == .item }) }
                let candidates = data.items(named: name).filter { $0.ns == .unique }
                info = candidates.first(where: { $0.uniqueBase == baseInfo?.ref }) ?? candidates.first
            }
        case .currency, .gem, .divinationCard, .unknown:
            info = data.items(named: name).first ?? baseType.flatMap { data.items(named: $0).first }
            // 미가공 젬은 레벨별 항목("Uncut Skill Gem (Level 20)")이 따로 있다: poe.ninja 이름·거래소 교환 태그가 레벨별이라
            // 레벨 없는 항목으로 찾으면 레벨이 빠진 값(낮은 레벨 시세)이 나온다(교차검증 1ea43d0 L1)
            if info?.category == Self.uncutGemCategory, let ref = info?.ref, let lv = Self.gemLevel(in: sections, s),
               let leveled = data.items(ref: "\(ref) (Level \(lv))").first {
                info = leveled
            }
            baseInfo = info
        }

        var item = ParsedItem(lang: lang, itemClass: itemClass, rarity: rarity, name: name, baseType: baseType,
                              info: info, baseInfo: baseInfo)
        item.isUnidentified = isUnidentified
        if rarity == .unique, isUnidentified, let base = baseInfo?.ref {
            item.uniqueCandidates = data.uniques(onBase: base)
        }

        let matcher = StatMatcher(data: data)
        let hasMods = [.normal, .magic, .rare, .unique].contains(rarity)
        for section in sections {
            let small = parseSmallSection(section, s, &item)
            let props = parseProperties(section, s, &item)
            let flask = parseFlask(section, s, &item)
            if small || props || flask { continue }
            if hasMods { parseMods(section, s, matcher, &item) }
        }
        return item
    }

    // MARK: - 작은 구역(레벨·타락 등)

    /// 미가공 젬(스킬·정신력·보조) 사전 분류. 희귀도 줄이 젬이 아니어도(화폐 등) 레벨을 읽는다
    static let uncutGemCategory = "UncutSkillGem"

    /// "레벨: 20" / "Level: 20" 줄(젬 레벨)
    static func gemLevel(in sections: [[String]], _ s: ClientStrings) -> Int? {
        for section in sections {
            for line in section where line.hasPrefix(s.gemLevel) { return firstInt(line.dropFirst(s.gemLevel.count)) }
        }
        return nil
    }

    private func parseSmallSection(_ section: [String], _ s: ClientStrings, _ item: inout ParsedItem) -> Bool {
        var used = false
        for line in section {
            if line.hasPrefix(s.itemLevel) {
                item.itemLevel = Self.int(line.dropFirst(s.itemLevel.count)); used = true
            } else if line.hasPrefix(s.requires) {
                // "요구 사항: 레벨 45, 힘 100" / "Requires: Level 51, 103 (augmented) Dex"
                item.requiredLevel = Self.firstInt(line.dropFirst(s.requires.count)); used = true
            } else if line.hasPrefix(s.stackSize) {
                let part = line.dropFirst(s.stackSize.count).split(separator: "/").first ?? ""
                item.stackSize = Self.int(part); used = true
            } else if line.hasPrefix(s.waystoneTier) {
                item.waystoneTier = Self.int(line.dropFirst(s.waystoneTier.count)); used = true
            } else if item.rarity == .gem || item.info?.category == Self.uncutGemCategory, line.hasPrefix(s.gemLevel) {
                item.gemLevel = Self.firstInt(line.dropFirst(s.gemLevel.count)); used = true
            } else if line.hasPrefix(s.quality) {
                item.quality = Self.firstInt(line.dropFirst(s.quality.count)); used = true
            } else if s.infoPrefixes.contains(where: { line.hasPrefix($0) }) {
                used = true
            }
        }
        if section.count == 1 {
            let l = section[0]
            if l == s.corrupted || l == s.doubleCorrupted || l == s.unmodifiable { item.isCorrupted = true; return true }
            if l == s.mirrored { item.isMirrored = true; return true }
            if l == s.sanctified { return true }
            if l.hasPrefix(s.unidentifiedPrefix) { return true }
        }
        return used
    }

    // MARK: - 무기·방어구 속성

    private func parseProperties(_ section: [String], _ s: ClientStrings, _ item: inout ParsedItem) -> Bool {
        var used = false
        for line in section {
            if line.hasPrefix(s.physicalDamage) {
                item.weapon.physical = Self.range(line.dropFirst(s.physicalDamage.count)); used = true
            } else if line.hasPrefix(s.elementalDamage) {
                for part in line.dropFirst(s.elementalDamage.count).components(separatedBy: ", ") {
                    if let r = Self.range(Substring(part)) { item.weapon.elemental.append(r) }
                }
                used = true
            } else if line.hasPrefix(s.fireDamage) || line.hasPrefix(s.coldDamage) || line.hasPrefix(s.lightningDamage) {
                let prefixLen = [s.fireDamage, s.coldDamage, s.lightningDamage].first { line.hasPrefix($0) }!.count
                if let r = Self.range(line.dropFirst(prefixLen)) { item.weapon.elemental.append(r) }
                used = true
            } else if line.hasPrefix(s.attackSpeed) {
                item.weapon.attacksPerSecond = Self.double(line.dropFirst(s.attackSpeed.count)); used = true
            } else if line.hasPrefix(s.critChance) {
                item.weapon.critChance = Self.double(line.dropFirst(s.critChance.count)); used = true
            } else if line.hasPrefix(s.armour) {
                item.armour.armour = Self.int(line.dropFirst(s.armour.count)); used = true
            } else if line.hasPrefix(s.evasion) {
                item.armour.evasion = Self.int(line.dropFirst(s.evasion.count)); used = true
            } else if line.hasPrefix(s.energyShield) {
                item.armour.energyShield = Self.int(line.dropFirst(s.energyShield.count)); used = true
            } else if line.hasPrefix(s.spirit) {
                item.armour.spirit = Self.int(line.dropFirst(s.spirit.count)); used = true
            }
        }
        return used
    }

    // MARK: - 플라스크·호신부 속성

    /// 회복·지속·충전 줄이 있는 구역. 같은 구역의 모르는 줄은 호신부가 하는 일이다:
    /// "+25% to Cold Resistance" 같은 줄을 옵션으로 읽으면 늘 받는 저항처럼 세므로 따로 둔다.
    private func parseFlask(_ section: [String], _ s: ClientStrings, _ item: inout ParsedItem) -> Bool {
        guard GearSlot.of(item)?.isFlaskOrCharm == true else { return false }
        var f = FlaskProps()
        var found = false
        for raw in section {
            let line = raw.replacingOccurrences(of: " (augmented)", with: "")
            if let g = Self.groups(s.flaskRecovery, line) {
                if ["생명력", "Life"].contains(g["kind"]) { f.life = Self.decimal(g["n"]) } else { f.mana = Self.decimal(g["n"]) }
                f.seconds = Self.decimal(g["s"])
                f.repeats = ["마다", "every"].contains(g["every"])
                found = true
            } else if let g = Self.groups(s.flaskDuration, line) {
                f.seconds = Self.decimal(g["s"]); found = true
            } else if let g = Self.groups(s.flaskCharges, line) {
                f.chargesUsed = Self.decimal(g["u"]); f.chargesMax = Self.decimal(g["m"]); found = true
            } else if !line.hasPrefix(s.flaskCurrent), !line.hasPrefix(s.quality) {
                f.effects.append(line)
            }
        }
        guard found else { return false }
        item.flask = f
        return true
    }

    // MARK: - 옵션

    private func parseMods(_ section: [String], _ s: ClientStrings, _ matcher: StatMatcher, _ item: inout ParsedItem) {
        // 고급 복사: "{ 접두어 속성 부여 "이름" (등급: 1) — 태그 }" 다음 줄들이 그 옵션
        var groupType: ModType = .explicit
        var groupTier: Int?
        var lines: [(String, ModType, Int?)] = []
        var hasHeader = false
        let modsBefore = item.mods.count
        var missed: [String] = []
        for raw in section {
            if raw.hasPrefix("{"), raw.hasSuffix("}") {
                item.isAdvancedCopy = true
                hasHeader = true
                (groupType, groupTier) = Self.modHeader(raw, s)
                continue
            }
            if raw.hasPrefix("("), raw.hasSuffix(")") { continue } // 설명 글(리마인더)
            if raw.hasPrefix(s.grantsSkill) { continue }
            var line = raw
            var type = groupType
            for (marker, t) in Self.markers where line.hasSuffix(marker) {
                line = String(line.dropLast(marker.count)); type = t; break
            }
            if line.hasSuffix(s.unscalableValue) { line = String(line.dropLast(s.unscalableValue.count)) }
            lines.append((line, type, groupTier))
        }

        var i = 0
        while i < lines.count {
            let (line, type, tier) = lines[i]
            if let m = matcher.match(line, type: type) {
                item.mods.append(makeMod(line, type, tier, m))
                i += 1
                continue
            }
            // 두 줄짜리 옵션
            if i + 1 < lines.count, let m = matcher.match(line + "\n" + lines[i + 1].0, type: type) {
                item.mods.append(makeMod(line + " / " + lines[i + 1].0, type, tier, m))
                i += 2
                continue
            }
            item.unknownLines.append(line)
            if type != .implicit { missed.append(line) }
            i += 1
        }
        // 머리줄({ 접두어 … })이 있거나 다른 줄이 옵션으로 읽힌 구역이면 못 읽은 줄도 옵션이다(설명·맛 글귀 구역과 가름)
        if item.flask != nil, hasHeader || item.mods.count > modsBefore {
            item.flask?.unreadOptions += missed.map(Self.withoutRolls)
        }
    }

    /// 고급 복사의 굴림 범위를 뗀다: "37(31-38)% 증가" → "37% 증가"
    static func withoutRolls(_ text: String) -> String {
        text.replacingOccurrences(of: #"\([+-]?[\d.]+(-[+-]?[\d.]+)?\)"#, with: "", options: .regularExpression)
    }

    private func makeMod(_ text: String, _ type: ModType, _ tier: Int?, _ m: StatMatcher.Match) -> ParsedMod {
        let stat = data.stats[m.statIndex]
        let id = stat.tradeId(type.rawValue) ?? stat.tradeId(ModType.explicit.rawValue)
        return ParsedMod(text: Self.withoutRolls(text), type: type, statRef: stat.ref, tradeId: id, value: m.value,
                         rollMin: m.rollMin, rollMax: m.rollMax, tier: tier, better: stat.better, isOption: stat.isOption)
    }

    static func modHeader(_ raw: String, _ s: ClientStrings) -> (ModType, Int?) {
        let body = raw.dropFirst().dropLast().trimmingCharacters(in: .whitespaces)
        let head = body.components(separatedBy: "\u{2014}").first ?? body
        var type: ModType = .explicit
        if head.hasPrefix(s.implicitModifier) { type = .implicit }
        else if head.hasPrefix(s.corruptedModifier) || head.hasPrefix(s.enchantModifier) { type = .enchant }
        else if head.contains(s.fracturedModifier) { type = .fractured }
        else if head.contains(s.desecratedModifier) { type = .desecrated }
        else if head.hasPrefix(s.craftedModifier) { type = .crafted }
        var tier: Int?
        if let r = head.range(of: "(\(s.tierWord): ") {
            tier = firstInt(head[r.upperBound...])
        }
        return (type, tier)
    }

    // MARK: - 숫자 도우미

    /// 정규식의 이름 붙은 칸들. 안 맞으면 nil
    static func groups(_ pattern: String, _ line: String) -> [String: String]? {
        guard let re = try? NSRegularExpression(pattern: pattern),
              let m = re.firstMatch(in: line, range: NSRange(line.startIndex..., in: line)) else { return nil }
        var out: [String: String] = [:]
        for name in ["n", "s", "u", "m", "kind", "every"] where pattern.contains("(?<\(name)>") {
            if let r = Range(m.range(withName: name), in: line) { out[name] = String(line[r]) }
        }
        return out
    }

    /// "1,104" → 1104, "3.60" → 3.6, "3,30"(쉼표를 소수점으로 쓰는 지역 설정) → 3.3
    static func decimal(_ s: String?) -> Double? {
        guard let s else { return nil }
        let thousands = s.range(of: #"^\d{1,3}(,\d{3})+(\.\d+)?$"#, options: .regularExpression) != nil
        return Double(s.replacingOccurrences(of: ",", with: thousands ? "" : "."))
    }

    static func digitsOnly<S: StringProtocol>(_ s: S) -> String {
        String(s.prefix { $0 != "(" }.filter { $0.isNumber || $0 == "." })
    }

    static func int<S: StringProtocol>(_ s: S) -> Int? { Int(digitsOnly(s)) }

    static func double<S: StringProtocol>(_ s: S) -> Double? { Double(digitsOnly(s)) }

    static func firstInt<S: StringProtocol>(_ s: S) -> Int? {
        var digits = ""
        for ch in s {
            if ch.isNumber { digits.append(ch) } else if ch == ",", !digits.isEmpty { continue } else if !digits.isEmpty { break }
        }
        return Int(digits)
    }

    /// "36-61", "1,043-2,000 (augmented)", "27-36 (fire)" → (lo, hi)
    static func range(_ s: Substring) -> (Double, Double)? {
        let head = s.prefix { $0 != "(" }.replacingOccurrences(of: ",", with: "")
        let parts = head.split(separator: "-").map { $0.trimmingCharacters(in: .whitespaces) }
        guard parts.count == 2, let a = Double(parts[0]), let b = Double(parts[1]) else { return nil }
        return (a, b)
    }
}
