import Foundation

/// poe.ninja PoE2 시세(시간 단위로 모은 값). 화폐·고유템 "즉시 시세"에 쓴다.
/// EE2 는 자체 중계 서버(api.exiledexchange2.dev)를 거치지만, 여기서는 poe.ninja 를 직접,
/// 그리고 필요한 분류 하나만 받는다(가볍게). 받은 값은 메모리에만 5분 둔다.
public final class NinjaClient: @unchecked Sendable {
    /// 화폐 교환 시세 분류(EE2 namespaceMap.json 의 exchange 목록과 같음)
    static let exchangeTypes = ["Currency", "Fragments", "Abyss", "UncutGems", "LineageSupportGems", "Essences",
                                "Ultimatum", "Idols", "Runes", "Ritual", "Expedition", "Delirium", "Breach", "Verisium"]
    static let uniqueTypes = ["UniqueWeapons", "UniqueArmours", "UniqueAccessories", "UniqueFlasks", "UniqueCharms",
                              "UniqueJewels", "UniqueTablets", "UniqueSanctumRelics"]

    public struct Rates: Sendable {
        /// 1 디바인 = exaltedPerDivine 엑잘
        public let exaltedPerDivine: Double
        public let chaosPerDivine: Double
        /// 거래소 화폐 id(exalted, chaos, alch…) → 디바인 값
        public let divineValueById: [String: Double]
    }

    struct UniqueLine: Sendable {
        let baseType: String
        let corrupted: Bool
        let value: Double
        let listings: Int
    }

    private let exchangeCache: TTLCache<String, [String: Double]>
    private let uniqueCache: TTLCache<String, [String: [UniqueLine]]>
    private let ratesCache: TTLCache<String, Rates>

    public init(ttl: TimeInterval = 300) {
        exchangeCache = TTLCache(ttl: ttl, maxEntries: 16)
        uniqueCache = TTLCache(ttl: ttl, maxEntries: 4)
        ratesCache = TTLCache(ttl: ttl, maxEntries: 2)
    }

    // MARK: - 화폐 비율

    public func rates(league: String) async throws -> Rates {
        if let r = ratesCache.get(league) { return r }
        let json = try await get(exchange: "Currency", league: league)
        let core = json["core"] as? [String: Any] ?? [:]
        let coreRates = core["rates"] as? [String: Any] ?? [:]
        let ex = (coreRates["exalted"] as? NSNumber)?.doubleValue ?? 0
        let chaos = (coreRates["chaos"] as? NSNumber)?.doubleValue ?? 0
        var byId: [String: Double] = ["divine": 1]
        for line in json["lines"] as? [[String: Any]] ?? [] {
            if let id = line["id"] as? String, let v = (line["primaryValue"] as? NSNumber)?.doubleValue { byId[id] = v }
        }
        if ex > 0 { byId["exalted"] = 1 / ex }
        if chaos > 0 { byId["chaos"] = 1 / chaos }
        let r = Rates(exaltedPerDivine: ex, chaosPerDivine: chaos, divineValueById: byId)
        ratesCache.set(league, r)
        exchangeCache.set("\(league)|Currency", Self.nameMap(json))
        return r
    }

    // MARK: - 화폐류 단가(디바인)

    /// ref: 영어 이름, category: 아이템 사전 분류(가장 그럴듯한 분류부터 받는다)
    public func exchangePrice(ref: String, category: String?, isGem: Bool, league: String) async throws -> Double? {
        let first: [String]
        switch category {
        case "Omen": first = ["Ritual"]
        case "SoulCore": first = ["Runes", "Ultimatum", "Idols"]
        case "UncutSkillGem": first = ["UncutGems"]
        case "MapFragment", "PinnacleKey", "VaultKey", "Breachstone": first = ["Fragments"]
        case "Currency": first = ["Currency", "Essences", "Breach", "Delirium", "Expedition", "Verisium", "Abyss"]
        default: first = isGem ? ["LineageSupportGems"] : ["Currency"]
        }
        // 그럴듯한 분류부터 하나씩, 없으면 나머지는 한꺼번에 받아 본다(미리보기를 빠르게)
        for type in first {
            if let v = try await exchangeMap(type: type, league: league)[ref] { return v }
        }
        let rest = Self.exchangeTypes.filter { !first.contains($0) }
        return await withTaskGroup(of: Double?.self) { group in
            for t in rest { group.addTask { try? await self.exchangeMap(type: t, league: league)[ref] } }
            var found: Double?
            for await v in group where found == nil && v != nil { found = v }
            return found
        }
    }

    func exchangeMap(type: String, league: String) async throws -> [String: Double] {
        let key = "\(league)|\(type)"
        if let m = exchangeCache.get(key) { return m }
        let json = try await get(exchange: type, league: league)
        let map = Self.nameMap(json)
        exchangeCache.set(key, map)
        return map
    }

    static func nameMap(_ json: [String: Any]) -> [String: Double] {
        var nameById: [String: String] = [:]
        for it in json["items"] as? [[String: Any]] ?? [] {
            if let id = it["id"] as? String, let name = it["name"] as? String { nameById[id] = name }
        }
        var out: [String: Double] = [:]
        for line in json["lines"] as? [[String: Any]] ?? [] {
            guard let id = line["id"] as? String, let v = (line["primaryValue"] as? NSNumber)?.doubleValue,
                  let name = nameById[id] else { continue }
            out[name] = v
        }
        if nameById["divine"] != nil, out["Divine Orb"] == nil { out["Divine Orb"] = 1 }
        return out
    }

    // MARK: - 고유템(디바인)

    public struct UniquePrice: Sendable {
        public let value: Double
        public let listings: Int
        /// 같은 이름 중 값이 갈리는 변형이 있었는지
        public let ambiguous: Bool
    }

    public func uniquePrice(ref: String, baseRef: String?, category: String?, corrupted: Bool, league: String) async throws -> UniquePrice? {
        let guess = Self.uniqueType(for: category)
        let order = (guess.map { [$0] } ?? []) + Self.uniqueTypes.filter { $0 != guess }
        for type in order {
            let map = try await uniqueMap(type: type, league: league)
            guard var lines = map[ref], !lines.isEmpty else { continue }
            if let baseRef {
                let sameBase = lines.filter { $0.baseType == baseRef }
                if !sameBase.isEmpty { lines = sameBase }
            }
            let sameCorrupt = lines.filter { $0.corrupted == corrupted }
            if !sameCorrupt.isEmpty { lines = sameCorrupt }
            // 매물이 많은 줄을 대표로
            let best = lines.max { $0.listings < $1.listings }!
            let values = lines.map(\.value)
            let ambiguous = (values.max()! / max(values.min()!, 0.0001)) > 2
            return UniquePrice(value: best.value, listings: best.listings, ambiguous: ambiguous)
        }
        return nil
    }

    /// 미감정 고유의 후보(refs) 중 poe.ninja 값이 가장 높은 것. 변형이 여럿이면 가장 높은 줄(과소평가 방지).
    /// 가볍게: 베이스 분류에 맞는 고유 목록 하나만 본다(받은 목록은 5분 메모리 캐시).
    /// cachedOnly: 메모리에 받아 둔 목록만 본다(요청 없음, 없으면 nil)
    public func topUnique(refs: [String], baseRef: String?, category: String?, corrupted: Bool,
                          league: String, cachedOnly: Bool = false) async throws -> (ref: String, value: Double)? {
        guard let type = Self.uniqueType(for: category) else { return nil }
        let map: [String: [UniqueLine]]
        if cachedOnly {
            guard let m = uniqueCache.get("\(league)|\(type)") else { return nil }
            map = m
        } else {
            map = try await uniqueMap(type: type, league: league)
        }
        return Self.top(in: map, refs: refs, baseRef: baseRef, corrupted: corrupted)
    }

    static func top(in map: [String: [UniqueLine]], refs: [String], baseRef: String?,
                    corrupted: Bool) -> (ref: String, value: Double)? {
        var best: (ref: String, value: Double)?
        for ref in refs {
            guard var lines = map[ref], !lines.isEmpty else { continue }
            if let baseRef {
                let sameBase = lines.filter { $0.baseType == baseRef }
                if !sameBase.isEmpty { lines = sameBase }
            }
            let sameCorrupt = lines.filter { $0.corrupted == corrupted }
            if !sameCorrupt.isEmpty { lines = sameCorrupt }
            let v = lines.map(\.value).max()!
            if v > (best?.value ?? -1) { best = (ref, v) }
        }
        return best
    }

    func uniqueMap(type: String, league: String) async throws -> [String: [UniqueLine]] {
        let key = "\(league)|\(type)"
        if let m = uniqueCache.get(key) { return m }
        let url = URL(string: "https://poe.ninja/poe2/api/economy/stash/current/item/overview?league=\(Self.q(league))&type=\(type)")!
        let (data, resp) = try await HTTP.send(try HTTP.request(url))
        guard resp.statusCode == 200 else { throw PriceError.http(resp.statusCode, "poe.ninja") }
        let json = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] ?? [:]
        var map: [String: [UniqueLine]] = [:]
        for line in json["lines"] as? [[String: Any]] ?? [] {
            guard let name = line["name"] as? String, let v = (line["primaryValue"] as? NSNumber)?.doubleValue else { continue }
            map[name, default: []].append(UniqueLine(baseType: line["baseType"] as? String ?? "",
                                                     corrupted: line["corrupted"] as? Bool ?? false,
                                                     value: v, listings: line["listingCount"] as? Int ?? 0))
        }
        uniqueCache.set(key, map)
        return map
    }

    static func uniqueType(for category: String?) -> String? {
        switch category {
        case "Bow", "Crossbow", "Dagger", "Flail", "One Hand Axe", "One Hand Mace", "One Hand Sword", "Two Hand Axe",
             "Two Hand Mace", "Two Hand Sword", "Warstaff", "Spear", "Staff", "Wand", "Sceptre", "Talisman", "TrapTool":
            return "UniqueWeapons"
        case "Body Armour", "Boots", "Gloves", "Helmet", "Shield", "Buckler", "Focus", "Quiver", "Targe":
            return "UniqueArmours"
        case "Amulet", "Ring", "Belt": return "UniqueAccessories"
        case "Flask": return "UniqueFlasks"
        case "Charm": return "UniqueCharms"
        case "Jewel": return "UniqueJewels"
        case "Relic": return "UniqueSanctumRelics"
        case "TowerAugment": return "UniqueTablets"
        default: return nil
        }
    }

    // MARK: -

    private func get(exchange type: String, league: String) async throws -> [String: Any] {
        let url = URL(string: "https://poe.ninja/poe2/api/economy/exchange/current/overview?league=\(Self.q(league))&type=\(type)")!
        let (data, resp) = try await HTTP.send(try HTTP.request(url))
        guard resp.statusCode == 200 else { throw PriceError.http(resp.statusCode, "poe.ninja") }
        return (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] ?? [:]
    }

    static func q(_ s: String) -> String {
        s.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed.subtracting(CharacterSet(charactersIn: "&=+"))) ?? s
    }
}
