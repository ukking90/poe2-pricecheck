import Foundation

/// 거래소 검색에 넣는 조건 하나(상세보기에서 켜고 끌 수 있음)
public struct SearchFilter: Sendable, Identifiable, Equatable {
    public enum Kind: Sendable, Equatable {
        /// 스탯 id (explicit.stat_…, pseudo.…)
        case stat(String)
        /// 템 속성 필터 경로 "equipment_filters.pdps"
        case prop(String)
    }
    public let id: String
    public let label: String
    public let kind: Kind
    public var min: Double?
    public var max: Double?
    public var option: Double?
    public var enabled: Bool
    public let weight: Int
}

/// 거래소 검색 계획. 같은 계획이면 같은 요청(캐시 키).
public struct SearchPlan: Sendable, Equatable {
    public var name: String?
    public var type: String?
    public var rarity: String?
    public var status: String
    public var corrupted: Bool?
    public var gemLevelMin: Int?
    public var waystoneTierMin: Int?
    public var filters: [SearchFilter]

    public var enabledCount: Int { filters.filter(\.enabled).count }

    public func body() -> [String: Any] {
        var statFilters: [[String: Any]] = []
        var groups: [String: [String: Any]] = [:]
        func put(_ group: String, _ key: String, _ value: Any) {
            var g = groups[group] ?? [:]
            g[key] = value
            groups[group] = g
        }
        for f in filters where f.enabled {
            var v: [String: Any] = [:]
            if let m = f.min { v["min"] = Self.round(m) }
            if let m = f.max { v["max"] = Self.round(m) }
            if let o = f.option { v["option"] = Int(o) }
            switch f.kind {
            case .stat(let id):
                var row: [String: Any] = ["id": id, "disabled": false]
                if !v.isEmpty { row["value"] = v }
                statFilters.append(row)
            case .prop(let path):
                let parts = path.split(separator: ".").map(String.init)
                put(parts[0], parts[1], v)
            }
        }
        if let r = rarity { put("type_filters", "rarity", ["option": r]) }
        if let c = corrupted { put("misc_filters", "corrupted", ["option": c ? "true" : "false"]) }
        if let g = gemLevelMin { put("misc_filters", "gem_level", ["min": g]) }
        if let t = waystoneTierMin { put("map_filters", "map_tier", ["min": t]) }

        var query: [String: Any] = [
            "status": ["option": status],
            "stats": [["type": "and", "filters": statFilters]],
        ]
        if let name { query["name"] = name }
        if let type { query["type"] = type }
        if !groups.isEmpty {
            query["filters"] = groups.mapValues { ["filters": $0] }
        }
        return ["query": query, "sort": ["price": "asc"]]
    }

    public var cacheKey: String {
        let data = (try? JSONSerialization.data(withJSONObject: body(), options: [.sortedKeys])) ?? Data()
        return String(decoding: data, as: UTF8.self)
    }

    /// 매물이 없을 때: 가장 덜 중요한 조건 하나를 끈 계획
    public func relaxed() -> SearchPlan? {
        let enabled = filters.enumerated().filter { $0.element.enabled }
        guard enabled.count > 1, let weakest = enabled.min(by: { $0.element.weight < $1.element.weight }) else { return nil }
        var copy = self
        copy.filters[weakest.offset].enabled = false
        return copy
    }

    public static func round(_ v: Double) -> Double {
        v.magnitude >= 10 ? v.rounded(.down) : (v * 10).rounded(.down) / 10
    }
}

/// 템 → 검색 계획. 희귀템은 "핵심 옵션"을 골라 자동으로 켠다(EE2 는 사용자가 고르는 방식).
public enum QueryBuilder {
    static let weaponCategories: Set<String> = ["Bow", "Crossbow", "Dagger", "Flail", "One Hand Axe", "One Hand Mace",
        "One Hand Sword", "Two Hand Axe", "Two Hand Mace", "Two Hand Sword", "Warstaff", "Spear", "Staff", "Wand",
        "Sceptre", "Talisman", "TrapTool"]
    static let armourCategories: Set<String> = ["Body Armour", "Boots", "Gloves", "Helmet", "Shield", "Buckler", "Focus", "Targe"]

    /// 검색 범위: 내 템 값의 몇 % 이상인 매물과 비교할지
    public static var rollRatio = 0.85

    public static func plan(for item: ParsedItem, status: String = "securable") -> SearchPlan {
        var plan = SearchPlan(name: nil, type: item.baseType ?? item.name, rarity: nil, status: status,
                              corrupted: nil, gemLevelMin: nil, waystoneTierMin: nil, filters: [])
        switch item.rarity {
        case .unique:
            if !item.isUnidentified { plan.name = item.name }
            plan.rarity = "unique"
            plan.corrupted = item.isCorrupted
            plan.filters = modFilters(item, enableTop: 0)
        case .rare:
            plan.rarity = "nonunique"
            plan.filters = keyFilters(item, maxEnabled: 4)
        case .magic:
            plan.rarity = "nonunique"
            plan.filters = keyFilters(item, maxEnabled: 2)
        case .normal:
            plan.rarity = "normal"
        case .gem:
            plan.type = item.name
            if let lv = item.gemLevel { plan.gemLevelMin = lv }
        case .currency, .divinationCard, .unknown:
            plan.type = item.name
            // 미가공 젬(희귀도가 화폐로 오는 경우)도 레벨 조건을 붙인다
            if let lv = item.gemLevel { plan.gemLevelMin = lv }
        }
        if let tier = item.waystoneTier { plan.waystoneTierMin = tier }
        return plan
    }

    // MARK: - 핵심 옵션 고르기

    static func keyFilters(_ item: ParsedItem, maxEnabled: Int) -> [SearchFilter] {
        let category = item.baseInfo?.category ?? ""
        let isWeapon = weaponCategories.contains(category)
        let isArmour = armourCategories.contains(category)
        var out: [SearchFilter] = []
        var skipRefs = Set<String>()

        // 무기: 피해 관련 옵션 대신 DPS 하나로
        if isWeapon, let dps = item.weapon.dps {
            let p = item.weapon.pdps ?? 0, e = item.weapon.edps ?? 0
            let (path, label, v) = p >= e * 2 ? ("equipment_filters.pdps", "물리 DPS", p)
                : e >= p * 2 ? ("equipment_filters.edps", "원소 DPS", e) : ("equipment_filters.dps", "DPS", dps)
            out.append(SearchFilter(id: path, label: "\(label) \(Int(v))", kind: .prop(path),
                                    min: v * rollRatio, enabled: false, weight: 9))
            for m in item.mods where isLocalWeaponMod(m.statRef) { skipRefs.insert(m.statRef ?? "") }
        }
        // 방어구: 방어 옵션 대신 최종 방어도·회피·보호막 수치로
        if isArmour {
            let props: [(String, String, Int?)] = [("equipment_filters.ar", "방어도", item.armour.armour),
                                                    ("equipment_filters.ev", "회피", item.armour.evasion),
                                                    ("equipment_filters.es", "에너지 보호막", item.armour.energyShield)]
            let hasDefenceMods = item.mods.contains { isLocalDefenceMod($0.statRef) && $0.type == .explicit }
            for (path, label, value) in props {
                guard let v = value, v > 0 else { continue }
                out.append(SearchFilter(id: path, label: "\(label) \(v)", kind: .prop(path),
                                        min: Double(v) * rollRatio, enabled: false, weight: hasDefenceMods ? 7 : 3))
            }
            for m in item.mods where isLocalDefenceMod(m.statRef) { skipRefs.insert(m.statRef ?? "") }
        }

        // 원소 저항은 합계(pseudo) 하나로
        var resTotal = 0.0
        for m in item.mods {
            guard let ref = m.statRef, let v = m.value else { continue }
            if ref == "#% to Fire Resistance" || ref == "#% to Cold Resistance" || ref == "#% to Lightning Resistance" {
                resTotal += v; skipRefs.insert(ref)
            } else if ref == "#% to all Elemental Resistances" {
                resTotal += v * 3; skipRefs.insert(ref)
            }
        }
        if resTotal > 0 {
            out.append(SearchFilter(id: "pseudo.pseudo_total_elemental_resistance", label: "원소 저항 합계 +\(Int(resTotal))%",
                                    kind: .stat("pseudo.pseudo_total_elemental_resistance"),
                                    min: resTotal * rollRatio, enabled: false, weight: resTotal >= 60 ? 7 : 5))
        }

        for m in item.mods where !skipRefs.contains(m.statRef ?? "") {
            guard let f = filter(for: m, weight: weight(m.statRef, category: category)) else { continue }
            if !out.contains(where: { $0.id == f.id }) { out.append(f) }
        }

        // 무게가 큰 것부터 maxEnabled 개 켬(5 이상만, 없으면 3 이상 2개까지)
        let ranked = out.indices.sorted { a, b in
            out[a].weight != out[b].weight ? out[a].weight > out[b].weight : goodness(out[a], item) > goodness(out[b], item)
        }
        var enabled = 0
        for i in ranked where out[i].weight >= 5 && enabled < maxEnabled {
            out[i].enabled = true; enabled += 1
        }
        if enabled == 0 {
            for i in ranked where out[i].weight >= 3 && enabled < min(2, maxEnabled) {
                out[i].enabled = true; enabled += 1
            }
        }
        return ranked.map { out[$0] }
    }

    static func modFilters(_ item: ParsedItem, enableTop: Int) -> [SearchFilter] {
        item.mods.compactMap { filter(for: $0, weight: weight($0.statRef, category: item.baseInfo?.category ?? "")) }
    }

    static func filter(for m: ParsedMod, weight: Int) -> SearchFilter? {
        guard let id = m.tradeId else { return nil }
        var f = SearchFilter(id: id, label: m.text, kind: .stat(id), min: nil, max: nil, option: nil, enabled: false, weight: weight)
        if m.isOption {
            f.option = m.value
        } else if let v = m.value {
            // 스킬 레벨 +2 처럼 작은 정수는 깎지 않고 그대로(1.7 같은 어색한 하한 방지)
            let exact = v.magnitude < 10 && v == v.rounded()
            if m.better > 0 { f.min = exact ? v : v * rollRatio } else if m.better < 0 { f.max = exact ? v : v / rollRatio }
        }
        return f
    }

    /// 고급 복사로 범위를 알면 최대치에 가까울수록 높게
    static func goodness(_ f: SearchFilter, _ item: ParsedItem) -> Double {
        guard case .stat(let id) = f.kind, let m = item.mods.first(where: { $0.tradeId == id }),
              let v = m.value, let lo = m.rollMin, let hi = m.rollMax, hi > lo else { return 0.5 }
        return (v - lo) / (hi - lo)
    }

    /// 옵션별 중요도(0~10). 영어 ref 기준이라 언어와 무관.
    /// simplified: 손으로 정한 규칙이다. 빌드별 가치(예: 석궁 투사체 레벨)를 반영하려면 poe.ninja 빌드 통계로 가중치를 배우는 방향이 낫다.
    public static func weight(_ ref: String?, category: String) -> Int {
        guard let r = ref?.lowercased() else { return 0 }
        let rules: [(String, Int)] = [
            ("to level of all", 10), ("movement speed", 9), ("to maximum life", 8), ("to spirit", 8),
            ("damage as extra", 7), ("critical damage bonus", 7), ("attack speed", 7), ("cast speed", 7),
            ("spell damage", 7), ("projectile damage", 7), ("to maximum energy shield", 7), ("critical hit chance", 6),
            ("rarity of items", 6), ("chaos resistance", 6), ("resistance", 6), ("increased energy shield", 6),
            ("increased armour", 5), ("increased evasion", 5), ("to armour", 5), ("to evasion", 5),
            ("elemental damage", 5), ("physical damage", 5), ("fire damage", 5), ("cold damage", 5), ("lightning damage", 5),
            ("all attributes", 5), ("maximum mana", 4), ("leech", 3), ("strength", 3), ("dexterity", 3), ("intelligence", 3),
            ("accuracy", 2), ("regeneration", 2), ("on kill", 2), ("light radius", 0), ("stun", 1),
            ("attribute requirements", 0), ("thorns", 1),
        ]
        for (needle, w) in rules where r.contains(needle) { return w }
        return 3
    }

    static func isLocalWeaponMod(_ ref: String?) -> Bool {
        guard let r = ref else { return false }
        return r.hasPrefix("Adds # to # ") || r == "#% increased Physical Damage" || r == "#% increased Attack Speed"
    }

    static func isLocalDefenceMod(_ ref: String?) -> Bool {
        guard let r = ref else { return false }
        let local = ["#% increased Armour", "#% increased Evasion Rating", "#% increased Energy Shield",
                     "# to Armour", "# to Evasion Rating", "# to maximum Energy Shield",
                     "#% increased Armour and Evasion", "#% increased Armour and Energy Shield",
                     "#% increased Evasion and Energy Shield", "#% increased Armour, Evasion and Energy Shield"]
        return local.contains(r)
    }
}
