import Foundation

public struct League: Sendable, Equatable, Hashable {
    public let id: String
    public let text: String
}

public struct SearchResult: Sendable {
    public let id: String
    public let result: [String]
    public let total: Int
}

/// 거래소 매물 한 건
public struct Listing: Sendable, Identifiable, Equatable {
    public let id: String
    public let amount: Double
    public let currency: String
    public let indexed: Date?
    public let account: String
    public let itemLevel: Int?
    public let corrupted: Bool
    public let mods: [String]
    /// 화폐 일괄 거래(exchange)일 때: 이 가격에 살 수 있는 개수
    public let stock: Int?
    /// 적정가 계산용 상세(장비 매물일 때만). 가격·매물은 메모리에서만 쓴다.
    public var detail: ListingDetail? = nil
}

/// 매물 템의 옵션·수치(거래소 fetch 응답 item.extended·*Mods)
public struct ListingDetail: Sendable, Equatable {
    public struct Mod: Sendable, Equatable {
        /// explicit, implicit, rune, desecrated, fractured, enchant, crafted
        public let type: String
        /// 거래소 스탯 id(explicit.stat_…)
        public let statId: String
        /// 표시 글자(마크업 뺀 것)
        public let text: String
        /// 줄의 숫자 평균(두 숫자면 평균). 굴림 범위가 음수면 음수
        public let value: Double?
    }
    public let baseType: String
    public let rarity: String
    public let mods: [Mod]
    public let pdps: Double?
    public let edps: Double?
    public let armour: Double?
    public let evasion: Double?
    public let energyShield: Double?
}

/// 거래소 API(/api/trade2). 카카오 거래소와 해외 거래소가 같은 형식이다.
/// 출처: EE2 web/price-check/trade/pathofexile-trade.ts requestTradeResultList(), requestResults()
public final class TradeClient: @unchecked Sendable {
    public let host: String
    let limiter: RateLimiter
    let cookie: @Sendable () -> String?
    /// 미리보기 중에 이보다 오래 기다려야 하면 바로 실패(게임 흐름 방해 안 하게)
    public var maxWait: TimeInterval = 3

    public init(host: String, limiter: RateLimiter, cookie: @escaping @Sendable () -> String? = { nil }) {
        self.host = host
        self.limiter = limiter
        self.cookie = cookie
    }

    static func enc(_ s: String) -> String {
        s.addingPercentEncoding(withAllowedCharacters: .urlPathAllowed.subtracting(CharacterSet(charactersIn: "/"))) ?? s
    }

    public func leagues() async throws -> [League] {
        let url = URL(string: "https://\(host)/api/trade2/data/leagues")!
        let json = try await call("data", try HTTP.request(url, cookie: cookie()))
        guard let arr = json["result"] as? [[String: Any]] else { throw PriceError.api("리그 목록 형식이 다름") }
        return arr.compactMap { d in
            guard let id = d["id"] as? String else { return nil }
            return League(id: id, text: d["text"] as? String ?? id)
        }
    }

    public func search(league: String, body: [String: Any]) async throws -> SearchResult {
        let url = URL(string: "https://\(host)/api/trade2/search/\(Self.enc(league))")!
        let json = try await call("search", try HTTP.request(url, method: "POST", json: body, cookie: cookie()))
        guard let id = json["id"] as? String else { throw PriceError.api("검색 결과 형식이 다름") }
        return SearchResult(id: id, result: json["result"] as? [String] ?? [], total: json["total"] as? Int ?? 0)
    }

    public func fetch(ids: [String], queryId: String) async throws -> [Listing] {
        guard !ids.isEmpty else { return [] }
        let url = URL(string: "https://\(host)/api/trade2/fetch/\(ids.prefix(10).joined(separator: ","))?query=\(queryId)")!
        let json = try await call("fetch", try HTTP.request(url, cookie: cookie()))
        let rows = json["result"] as? [Any] ?? []
        return rows.compactMap { $0 as? [String: Any] }.compactMap(Self.listing)
    }

    /// 화폐 일괄 거래 검색. want: 사려는 것(거래 태그), have: 내는 것
    public func exchange(league: String, want: String, have: [String]) async throws -> (SearchResult, [Listing]) {
        let url = URL(string: "https://\(host)/api/trade2/exchange/\(Self.enc(league))")!
        let body: [String: Any] = [
            "query": ["status": ["option": "online"], "have": have, "want": [want]],
            "sort": ["have": "asc"],
            "engine": "new",
        ]
        let json = try await call("exchange", try HTTP.request(url, method: "POST", json: body, cookie: cookie()))
        let id = json["id"] as? String ?? ""
        var listings: [Listing] = []
        if let result = json["result"] as? [String: Any] {
            for (key, value) in result {
                guard let row = value as? [String: Any], let listing = row["listing"] as? [String: Any],
                      let offers = listing["offers"] as? [[String: Any]], let offer = offers.first,
                      let ex = offer["exchange"] as? [String: Any], let it = offer["item"] as? [String: Any],
                      let pay = (ex["amount"] as? NSNumber)?.doubleValue, let get = (it["amount"] as? NSNumber)?.doubleValue,
                      get > 0
                else { continue }
                let account = (listing["account"] as? [String: Any])?["name"] as? String ?? ""
                listings.append(Listing(id: key, amount: pay / get, currency: ex["currency"] as? String ?? "",
                                        indexed: Self.date(listing["indexed"]), account: account, itemLevel: nil,
                                        corrupted: false, mods: [], stock: (it["stock"] as? NSNumber)?.intValue))
            }
        }
        return (SearchResult(id: id, result: listings.map(\.id), total: json["total"] as? Int ?? listings.count), listings)
    }

    /// 거래소 웹에서 같은 검색 열기
    public func webURL(league: String, queryId: String, exchange: Bool = false) -> URL? {
        URL(string: "https://\(host)/trade2/\(exchange ? "exchange" : "search")/poe2/\(Self.enc(league))/\(queryId)")
    }

    // MARK: -

    private func call(_ kind: String, _ req: URLRequest) async throws -> [String: Any] {
        let wait = try await limiter.reserve(kind, maxWait: maxWait)
        if wait > 0 { try await Task.sleep(nanoseconds: UInt64(wait * 1_000_000_000)) }
        let (data, resp) = try await HTTP.send(req)
        await limiter.update(kind, headers: HTTP.headers(resp))
        if resp.statusCode == 429 {
            let retry = Double(resp.value(forHTTPHeaderField: "Retry-After") ?? "") ?? 60
            await limiter.penalize(kind, retryAfter: retry)
            throw PriceError.rateLimited(seconds: Int(retry))
        }
        let json = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] ?? [:]
        if let err = json["error"] as? [String: Any] {
            throw PriceError.api(err["message"] as? String ?? "알 수 없는 오류")
        }
        guard (200..<300).contains(resp.statusCode) else {
            throw PriceError.http(resp.statusCode, HTTPURLResponse.localizedString(forStatusCode: resp.statusCode))
        }
        return json
    }

    static func listing(_ row: [String: Any]) -> Listing? {
        guard let id = row["id"] as? String, let listing = row["listing"] as? [String: Any] else { return nil }
        let price = listing["price"] as? [String: Any]
        let item = row["item"] as? [String: Any] ?? [:]
        let account = (listing["account"] as? [String: Any])?["name"] as? String ?? ""
        var mods: [String] = []
        for key in ["implicitMods", "explicitMods", "runeMods", "desecratedMods", "fracturedMods", "craftedMods"] {
            mods += (item[key] as? [Any] ?? []).compactMap { ($0 as? String) ?? (($0 as? [String: Any])?["description"] as? String) }
        }
        return Listing(id: id,
                       amount: (price?["amount"] as? NSNumber)?.doubleValue ?? 0,
                       currency: price?["currency"] as? String ?? "",
                       indexed: date(listing["indexed"]),
                       account: account,
                       itemLevel: (item["ilvl"] as? NSNumber)?.intValue,
                       corrupted: item["corrupted"] as? Bool ?? false,
                       mods: mods.map(stripMarkup),
                       stock: (item["stackSize"] as? NSNumber)?.intValue,
                       detail: detail(item))
    }

    static let modKeys: [(String, String)] = [("implicitMods", "implicit"), ("explicitMods", "explicit"), ("runeMods", "rune"),
                                               ("desecratedMods", "desecrated"), ("fracturedMods", "fractured"),
                                               ("enchantMods", "enchant"), ("craftedMods", "crafted")]

    /// 옵션 줄마다 스탯 id·숫자를 읽는다. 옛 형식(글자만)이면 nil
    static func detail(_ item: [String: Any]) -> ListingDetail? {
        let ext = item["extended"] as? [String: Any] ?? [:]
        func num(_ k: String) -> Double? { (ext[k] as? NSNumber)?.doubleValue }
        var mods: [ListingDetail.Mod] = []
        var sawObject = false
        for (key, type) in modKeys {
            for case let m as [String: Any] in item[key] as? [Any] ?? [] {
                sawObject = true
                guard let desc = m["description"] as? String, let hash = m["hash"] as? String else { continue }
                let text = stripMarkup(desc)
                let id = hash.hasPrefix("stat.") ? String(hash.dropFirst(5)) : hash
                var negative = false
                if let tiers = m["mods"] as? [[String: Any]], let mags = tiers.first?["magnitudes"] as? [[String: Any]] {
                    negative = !mags.isEmpty && mags.allSatisfy { (Double($0["max"] as? String ?? "") ?? 0) < 0 }
                }
                mods.append(.init(type: type, statId: id, text: text, value: averageNumber(text).map { negative ? -abs($0) : $0 }))
            }
        }
        guard sawObject else { return nil }
        return ListingDetail(baseType: item["baseType"] as? String ?? "", rarity: item["rarity"] as? String ?? "",
                             mods: mods, pdps: num("pdps"), edps: num("edps"),
                             armour: num("ar"), evasion: num("ev"), energyShield: num("es"))
    }

    private static let numberRegex = try! NSRegularExpression(pattern: #"\d+(?:\.\d+)?"#)

    /// "냉기 피해 5~12 추가" → 8.5, "정확도 +151" → 151
    static func averageNumber(_ s: String) -> Double? {
        let ns = s as NSString
        let vals = numberRegex.matches(in: s, range: NSRange(location: 0, length: ns.length))
            .compactMap { Double(ns.substring(with: $0.range)) }
        return vals.isEmpty ? nil : vals.reduce(0, +) / Double(vals.count)
    }

    static func date(_ any: Any?) -> Date? {
        guard let s = any as? String else { return nil }
        return ISO8601DateFormatter().date(from: s)
    }

    /// "[Rune|Runes]" 같은 표시용 마크업을 글자만 남긴다
    static func stripMarkup(_ s: String) -> String {
        s.replacingOccurrences(of: #"\[([^\]|]+)\|([^\]]+)\]"#, with: "$2", options: .regularExpression)
            .replacingOccurrences(of: #"\[([^\]]+)\]"#, with: "$1", options: .regularExpression)
    }
}
