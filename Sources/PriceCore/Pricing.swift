import Foundation

/// 한눈 판정
public enum Verdict: String, Sendable {
    /// check: 싸게 나왔지만 과소평가일 수 있어 "버려" 대신 직접 확인을 권함(UnderpriceGuard)
    case trash, sell, valuable, unknown, check

    public var label: String {
        switch self {
        case .trash: return "버려"
        case .sell: return "팔아"
        case .valuable: return "비쌈!"
        case .unknown: return "?"
        case .check: return "확인 필요"
        }
    }
}

public struct VerdictRule: Sendable, Equatable {
    /// 이 엑잘 미만이면 "버려"
    public var trashBelowExalted: Double
    /// 이 디바인 이상이면 "비쌈!"
    public var valuableFromDivine: Double

    public init(trashBelowExalted: Double = 2, valuableFromDivine: Double = 1) {
        self.trashBelowExalted = trashBelowExalted
        self.valuableFromDivine = valuableFromDivine
    }

    public func judge(divine: Double?, exaltedPerDivine: Double) -> Verdict {
        guard let d = divine else { return .unknown }
        if d >= valuableFromDivine { return .valuable }
        if exaltedPerDivine > 0, d * exaltedPerDivine < trashBelowExalted { return .trash }
        return .sell
    }
}

public enum Money {
    /// 디바인 값 → "1.4 디바인" / "35 엑잘" / "0.3 엑잘"
    public static func format(divine: Double, exaltedPerDivine: Double) -> String {
        if divine >= 1 || exaltedPerDivine <= 0 {
            return divine >= 10 ? "\(Int(divine.rounded())) 디바인" : String(format: "%.1f 디바인", divine)
        }
        let ex = divine * exaltedPerDivine
        if ex >= 10 { return "\(Int(ex.rounded())) 엑잘" }
        if ex >= 1 { return String(format: "%.1f 엑잘", ex) }
        return String(format: "%.2f 엑잘", ex)
    }

    /// 거래소 화폐 id 한국어 짧은 이름(표시용)
    public static func shortName(_ id: String) -> String {
        switch id {
        case "divine": return "디바인"
        case "exalted": return "엑잘"
        case "chaos": return "카오스"
        case "alch": return "연금술"
        case "annul": return "소멸"
        case "regal": return "리갈"
        case "vaal": return "바알"
        case "chance": return "기회"
        case "aug": return "확대"
        case "transmute": return "진화"
        case "mirror": return "거울"
        default: return id
        }
    }
}

/// 조회 결과
public struct PriceQuote: Sendable {
    public enum Source: String, Sendable {
        case ninja = "poe.ninja 평균"
        case trade = "거래소 매물"
        case exchange = "거래소 화폐 교환"
        /// 배운 비중으로 판단(거래소 조회 안 함)
        case learned = "학습 판단"
    }
    public let source: Source
    /// 대표 가격(한 개, 디바인). 판정 기준
    public let divine: Double?
    /// 가장 싼 매물(디바인)
    public let minDivine: Double?
    /// 묶음(중첩 개수) 전체 값
    public let stackDivine: Double?
    public let exaltedPerDivine: Double
    /// 판정. 과소평가 방지로 "버려"가 "확인 필요"로 바뀔 수 있어 var
    public var verdict: Verdict
    public let listings: [Listing]
    public let listingDivine: [String: Double]
    public let total: Int?
    public let queryId: String?
    public let webURL: URL?
    public let plan: SearchPlan?
    public let note: String?
    public let fetchedAt: Date
    public var fromCache: Bool
    /// 적정가(희귀·마법 장비만). 배운 비중 + 이 조회의 실시간 매물로 계산
    public var fair: FairStatus = .notApplicable
    /// 판매가 추천(거래소 매물 조회일 때만)
    public var sale: SaleAdvice?
    /// 학습 판단으로 버린 템의 기준(엑잘)
    public var learnedBelowExalted: Double?
    /// 내 장비와 비교(로컬). 캐시에 넣지 않고 조회 때마다 새로 계산
    public var gear: GearResult?
    /// 플라스크·호신부: 내 것과 무엇이 다른지(로컬). gear 와 같이 조회 때마다 새로 계산
    public var flask: FlaskResult?
    /// "확인 필요"로 올린 까닭(UnderpriceGuard)
    public var checkReasons: [String] = []
    /// 비슷한 매물이 없어 조건 하나를 풀어 찾은 값(비교가 덜 정확)
    public var relaxed = false
    /// 시세 출처가 알려 준 불확실함(poe.ninja 고유템: 변형별 값 차이 큼·매물 적음). "버려"면 "확인 필요" 까닭이 된다
    public var priceDoubts: [String] = []
    /// "확인 필요"로 올리기 전 판정(UnderpriceGuard 가 다시 따질 때 되돌림)
    public var judged: Verdict?
    /// 미감정 고유: 같은 베이스 후보 중 poe.ninja 값이 가장 높은 것
    public var candidateTop: CandidateTop?

    public struct CandidateTop: Sendable, Equatable {
        public let name: String
        public let divine: Double
        public init(name: String, divine: Double) { self.name = name; self.divine = divine }
    }

    /// "확인 필요" 까닭 줄. 싸게 나와서 올렸으면 "싸게 나왔지만 확인", 그 밖(미감정 고유 등)은 "확인"
    public var checkLine: String? {
        guard !checkReasons.isEmpty else { return nil }
        return (judged == .trash ? "싸게 나왔지만 확인: " : "확인: ") + checkReasons.joined(separator: " · ")
    }

    public func text(_ d: Double) -> String { Money.format(divine: d, exaltedPerDivine: exaltedPerDivine) }

    /// 미리보기에 보일 판매가 추천. "확인 필요"면 싸게 내놓지 않게 숨긴다(상세에서 '참고용'으로 보임)
    public var previewSale: SaleAdvice? { verdict == .check ? nil : sale }
    /// 판매가 추천이 참고용인지("확인 필요": 값이 과소평가일 수 있음)
    public var saleIsReferenceOnly: Bool { verdict == .check && sale != nil }

    /// 미리보기 적정가 줄(비대칭: 가운데 값과 범위 위쪽만, 아래쪽은 상세에서). 과소평가를 피하려고 위쪽을 같이 보인다.
    public func fairPreviewLine(_ e: FairEstimate) -> String {
        "적정가 \(text(e.divine)) · 높게는 \(text(e.high)) · 믿음 \(e.confidence.rawValue)"
    }

    /// 캐시에서 꺼낸 값이면 받아 온 지 얼마나 됐는지(싼 템은 60분까지 캐시라 "5분 내"가 아님, 교차검증 N4)
    public func cacheLabel(now: Date = Date()) -> String? {
        guard fromCache else { return nil }
        let minutes = Int(max(0, now.timeIntervalSince(fetchedAt)) / 60)
        return minutes < 1 ? "캐시(1분 안)" : "캐시(\(minutes)분 전)"
    }

    /// 미리보기 한 줄
    public var headline: String {
        if source == .learned, let ex = learnedBelowExalted {
            return (ex == ex.rounded() ? String(Int(ex)) : String(format: "%.1f", ex)) + " 엑잘 이하로 보임"
        }
        guard let d = divine else { return note ?? "시세 정보 없음" }
        var s = text(d)
        if let m = minDivine, m < d * 0.8 { s = "\(text(m)) ~ \(s)" }
        if let st = stackDivine, st > (d * 1.5) { s += " · 묶음 \(text(st))" }
        return s
    }
}

/// 판매가 추천: 빨리 팔리는 가격과 적정가(디바인)
public struct SaleAdvice: Sendable, Equatable {
    /// 빨리 팔리는 가격: 비슷한 매물 싼 쪽 5개 중 두 번째(적정가 범위 아래쪽이 더 낮으면 그 값)
    public let quick: Double
    /// 적정가: 적정가 추정이 켜진 종류면 그 값, 아니면 싼 5개의 가운데
    public let fair: Double
    /// 적정가가 적정가 추정에서 왔는지
    public let fromEstimate: Bool

    public static func make(_ q: PriceQuote) -> SaleAdvice? {
        guard q.source == .trade else { return nil }
        let values = q.listings.compactMap { q.listingDivine[$0.id] }.sorted()
        guard let first = values.first else { return nil }
        let head = Array(values.prefix(5))
        var quick = head.count >= 2 ? head[1] : first
        var fair = q.divine ?? head[head.count / 2]
        var fromEstimate = false
        if case .ready(let e) = q.fair {
            fair = e.divine
            quick = min(quick, e.low)
            fromEstimate = true
        }
        return SaleAdvice(quick: min(quick, fair), fair: fair, fromEstimate: fromEstimate)
    }
}

/// 과소평가 방지: 아주 비싼 장비를 싸다고 잘못 판정하지 않는 것이 먼저다.
/// 싸게 판정("버려")할 때만 따진다. 비싸게 본 것은 상세보기(실시간)에서 바로잡히므로 그대로 둔다.
public enum UnderpriceGuard {
    /// 이 티어 이하(1이 가장 높음)면 높은 티어
    public static let highTier = 2
    /// 핵심 옵션: 검색 조건 고르기와 같은 중요도(QueryBuilder.weight) 이 이상
    public static let keyWeight = 5
    /// 비교 매물이 이보다 적으면 값이 불확실
    public static let minComps = 3

    /// 일반 복사(Ctrl+C)로 받은 감정된 희귀템: 옵션 티어를 모른다
    public static let unknownTierReason = "티어 모름(고급 복사 아님)"

    /// 티어를 모르는 감정된 희귀템인지(고급 복사가 아니면 높은 티어 핵심 옵션을 볼 수 없다)
    public static func tierUnknown(_ item: ParsedItem) -> Bool {
        item.rarity == .rare && !item.isUnidentified && !item.isAdvancedCopy
    }

    /// 핵심 옵션이 높은 티어로 붙은 것. 고급 복사로 티어를 알 때만 안다.
    /// 일반 복사면 tierUnknown 으로 따로 "확인 필요"(희귀템).
    /// simplified: 마법템은 일반 복사여도 올리지 않는다(지시 범위: 희귀템). 넓히려면 tierUnknown 에 마법템을 더한다.
    public static func highTierKeys(_ item: ParsedItem) -> [ParsedMod] {
        let category = item.baseInfo?.category ?? ""
        return item.mods.filter { m in
            guard let t = m.tier, t <= highTier, m.type != .implicit, m.type != .enchant else { return false }
            return QueryBuilder.weight(m.statRef, category: category) >= keyWeight
        }
    }

    /// "버려"를 "확인 필요"로 올릴 까닭(없으면 빈 배열)
    public static func reasons(_ q: PriceQuote, item: ParsedItem, rule: VerdictRule) -> [String] {
        var out: [String] = []
        let high = highTierKeys(item)
        if let best = high.compactMap(\.tier).min() {
            out.append("핵심 옵션 높은 티어(T\(best)) \(high.count)개")
        }
        if tierUnknown(item) { out.append(unknownTierReason) }
        out += q.priceDoubts
        out += unidentifiedUnique(q, item: item)
        // 후보를 0~1개로 셌으면(베이스를 데이터에서 못 찾음·데이터에 없는 새 고유) 어느 고유인지 확신할 수 없다(교차검증 d6026c1 N1)
        if item.rarity == .unique, item.isUnidentified, item.uniqueCandidates.count < 2 { out.append(unknownCandidatesReason) }
        if q.source == .trade {
            let comps = q.listings.filter { q.listingDivine[$0.id] != nil }.count
            if comps < minComps { out.append("비슷한 매물 \(comps)개뿐") }
            if q.relaxed { out.append("조건 하나 풀어서 찾은 값") }
        }
        if case .ready(let e) = q.fair {
            if e.confidence == .low { out.append("적정가 믿음 낮음") }
            if q.exaltedPerDivine > 0, e.high * q.exaltedPerDivine >= rule.trashBelowExalted {
                out.append("적정가 높게는 \(q.text(e.high))")
            }
        }
        return out
    }

    /// 미감정 고유인데 후보를 0~1개로 셈: "버려"면 확인 필요
    public static let unknownCandidatesReason = "미감정 고유, 후보 모름"

    /// 미감정 고유이고 그 베이스에 고유가 2개 이상: 거래소는 이름 없이 베이스로 찾아 같은 베이스의 싼 고유와 비교된다.
    /// 그래서 값이 이 템의 것이 아니다 → "미감정 고유, 후보 N개"와 후보 중 최고가
    public static func unidentifiedUnique(_ q: PriceQuote, item: ParsedItem) -> [String] {
        guard item.rarity == .unique, item.isUnidentified, item.uniqueCandidates.count >= 2 else { return [] }
        var out = ["미감정 고유, 후보 \(item.uniqueCandidates.count)개"]
        if let top = q.candidateTop { out.append("후보 중 최고가 \(top.name) \(q.text(top.divine))") }
        return out
    }

    /// "버려"일 때 까닭이 하나라도 있으면 "확인 필요"로 올린다.
    /// 미감정 고유(후보 2개 이상)는 "팔아"·"?"도 올린다: 값이 같은 베이스의 다른 고유 것이라서. "비쌈!"은 이미 하한이라 그대로.
    /// 여러 번 불러도 된다: 올리기 전 판정(judged)으로 되돌린 뒤 지금 템으로 다시 따진다(캐시 적중 때 다시 적용, 교차검증 L3).
    public static func apply(_ q: inout PriceQuote, item: ParsedItem, rule: VerdictRule) {
        if let j = q.judged { q.verdict = j; q.judged = nil; q.checkReasons = [] }
        let r: [String]
        switch q.verdict {
        case .trash: r = reasons(q, item: item, rule: rule)
        case .sell, .unknown: r = unidentifiedUnique(q, item: item)
        default: return
        }
        guard !r.isEmpty else { return }
        q.judged = q.verdict
        q.verdict = .check
        q.checkReasons = r
    }
}
