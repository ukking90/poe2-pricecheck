import Foundation

public struct PricerConfig: Sendable, Equatable {
    public var league: String
    /// 거래소 주소. nil 이면 템 언어로 고른다(한국어 → 카카오 거래소)
    public var hostOverride: String?
    /// securable: 즉시 구매 가능만, online: 접속 중 판매자, any: 전부
    public var status: String
    public var verdict: VerdictRule
    /// 싼 템 기준(엑잘). 학습 판단으로 이 값 이하면 거래소를 부르지 않고 "버려", 시세가 이 값 이하면 미리보기 캐시를 길게
    public var cheapExalted: Double
    /// 싼 템 미리보기 캐시 시간(분). 그 밖은 5분
    public var cheapCacheMinutes: Double
    /// 내 장비 비교: 장비 밖 원소 저항(패시브·액트 감소 등). 키 res.fire/res.cold/res.lightning. 모르면 비움.
    public var resistOffset: [String: Double] = [:]

    public func with(resistOffset: [String: Double]) -> PricerConfig {
        var c = self
        c.resistOffset = resistOffset
        return c
    }

    public init(league: String = "Standard", hostOverride: String? = nil, status: String = "securable",
                verdict: VerdictRule = VerdictRule(), cheapExalted: Double = 1, cheapCacheMinutes: Double = 60) {
        self.league = league
        self.hostOverride = hostOverride
        self.status = status
        self.verdict = verdict
        self.cheapExalted = cheapExalted
        self.cheapCacheMinutes = cheapCacheMinutes
    }
}

/// 조회 순서를 정하는 곳.
/// - 미리보기: 5분 메모리 캐시 사용. 화폐·고유템은 poe.ninja 로 즉시, 나머지는 거래소 매물.
/// - 상세보기: 캐시를 읽지 않고 매번 거래소에 새로 조회(결과로 미리보기 캐시는 갱신).
public final class Pricer: @unchecked Sendable {
    public let store: GameDataStore
    let ninja: NinjaClient
    let limiter = RateLimiter()
    let previewCache = TTLCache<String, PriceQuote>(ttl: 300, maxEntries: 64)
    private let lock = NSLock()
    private var _config: PricerConfig
    private let cookie: @Sendable () -> String?
    /// 적정가 비중 배경 학습(디스크에는 비중만)
    public let fair: FairLearner
    /// 내 장비(부위별 템 텍스트, 사용자가 단축키로 기억한 것)
    public let myGear: MyGear
    private var _profile: BuildProfile?
    private var profileLoaded = false
    private var _flaskGuide: FlaskGuide?

    public init(dataDirectory: URL, config: PricerConfig, cookie: @escaping @Sendable () -> String? = { nil },
                fairFile: URL? = nil, gearFile: URL? = nil) {
        store = GameDataStore(directory: dataDirectory)
        ninja = NinjaClient(ttl: 300)
        _config = config
        self.cookie = cookie
        fair = FairLearner(fileURL: fairFile)
        myGear = MyGear(fileURL: gearFile)
        profileURL = dataDirectory.appendingPathComponent("build-crossbow-tactician.json")
        self.dataDirectory = dataDirectory
    }
    private let profileURL: URL
    private let dataDirectory: URL

    /// 빌드 우선순위(Maxroll 기준, 처음 쓸 때 한 번 읽음)
    public var profile: BuildProfile? {
        lock.lock(); defer { lock.unlock() }
        if !profileLoaded { profileLoaded = true; _profile = try? BuildProfile.load(profileURL) }
        return _profile
    }

    /// 플라스크·호신부 옵션 표와 많이 쓴 종류(처음 쓸 때 한 번 읽음)
    public var flaskGuide: FlaskGuide {
        lock.lock(); defer { lock.unlock() }
        if let g = _flaskGuide { return g }
        let g = FlaskGuide(directory: dataDirectory)
        _flaskGuide = g
        return g
    }

    /// 장착한 템 텍스트를 내 장비로 기억한다. 장비가 아니면 nil. slot: 사용자가 고른 칸(무기 1번·2번, 호신부 1~3).
    public func rememberGear(_ text: String, slot: GearSlot? = nil) throws -> (slot: GearSlot, item: ParsedItem)? {
        let item = try parse(text)
        guard let slot = myGear.remember(text, item: item, slot: slot) else { return nil }
        return (slot, item)
    }

    /// 무기를 기억하기 전에 1번·2번 칸을 물어야 하면 그 템. 같은 텍스트가 이미 한 칸에 있으면 nil(그 칸을 그대로 쓴다).
    public func gearNeedsWeaponChoice(_ text: String) throws -> ParsedItem? {
        let item = try parse(text)
        return myGear.needsWeaponChoice(text, item: item) ? item : nil
    }

    /// 기억하기 전에 어느 칸인지 물어야 하면 그 템과 고를 칸들(무기 1번·2번, 호신부 1~3). 아니면 nil
    public func gearSlotChoices(_ text: String) throws -> (item: ParsedItem, slots: [GearSlot])? {
        let item = try parse(text)
        let slots = myGear.slotChoices(text, item: item)
        return slots.isEmpty ? nil : (item, slots)
    }

    /// 기억한 내 장비의 원소 저항 합계(불/냉/번). 설정에서 장비 밖 저항을 구할 때 쓴다.
    public func gearResistTotals() -> [String: Double] {
        var t: [String: Double] = [:]
        // 2번 무기는 빼고 센다: 비교(evaluate)와 같이 평소 1번 세트를 든 것으로 본다(추정)
        for (s, it) in myGear.parsed({ try self.parse($0) }) where s != .weapon2 {
            for (k, v) in GearStats.of(it, slot: s) where GearStats.elements.contains(k) { t[k, default: 0] += v }
        }
        return t
    }

    /// 내 장비와 비교(로컬, 거래소 호출 없음). 내 장비를 하나도 기억하지 않았으면 nil.
    public func gearResult(_ item: ParsedItem) -> GearResult? {
        guard GearSlot.of(item) != nil, !myGear.entries.isEmpty, let profile else { return nil }
        let gear = myGear.parsed { try self.parse($0) }
        return GearCompare.compare(item, gear: gear, profile: profile, resistOffset: config.resistOffset)
    }

    /// 플라스크·호신부를 내 것과 비교(로컬, 거래소 호출 없음). 플라스크·호신부가 아니면 nil.
    public func flaskResult(_ item: ParsedItem) -> FlaskResult? {
        guard GearSlot.of(item)?.isFlaskOrCharm == true else { return nil }
        return FlaskCompare.compare(item, gear: myGear.parsed { try self.parse($0) }, guide: flaskGuide)
    }

    /// 내 장비 화면에 보일 내용
    public func gearSheet() -> GearSheet {
        GearSheet.make(gear: myGear.parsed { try self.parse($0) }, guide: flaskGuide, problem: myGear.problem)
    }

    /// 앱이 켜져 있는 동안 적정가 비중을 미리 배운다(조회 때 배우지 않음)
    public func startLearning(delay: TimeInterval = 30) {
        Task { [fair] in
            await fair.attach(self)
            await fair.start(delay: delay)
        }
    }

    /// 메뉴용: 거래소 한도 상태 사본(기다리지 않고 읽음)
    public var limiterView: RateLimiter.View { limiter.view.get }

    public var config: PricerConfig {
        get { lock.lock(); defer { lock.unlock() }; return _config }
        set { lock.lock(); _config = newValue; lock.unlock(); previewCache.removeAll() }
    }

    public func parse(_ text: String) throws -> ParsedItem {
        guard let lang = ClientStrings.detect(text) else { throw PriceError.notAnItem }
        return try ItemParser(data: store.data(for: lang)).parse(text)
    }

    func client(for lang: Lang, maxWait: TimeInterval) -> TradeClient {
        let c = TradeClient(host: config.hostOverride ?? lang.defaultTradeHost, limiter: limiter, cookie: cookie)
        c.maxWait = maxWait
        return c
    }

    public func leagues(lang: Lang = .ko) async throws -> [League] {
        try await client(for: lang, maxWait: 5).leagues()
    }

    public static func defaultLeague(_ leagues: [League]) -> League? {
        leagues.first { !["Standard", "Hardcore"].contains($0.id) && !$0.id.hasPrefix("HC ") } ?? leagues.first
    }

    // MARK: - 미리보기

    public func preview(_ item: ParsedItem) async throws -> PriceQuote {
        var q = try await asUser { try await self.previewInner(item) }
        q.gear = gearResult(item)
        q.flask = flaskResult(item)
        return q
    }

    /// 사용자 조회 동안 배경 학습을 멈춰 둔다
    func asUser<T>(_ body: () async throws -> T) async throws -> T {
        await fair.userBegan()
        do {
            let v = try await body()
            await fair.userEnded()
            return v
        } catch {
            await fair.userEnded()
            throw error
        }
    }

    func previewInner(_ item: ParsedItem) async throws -> PriceQuote {
        let cfg = config
        let key = previewKey(item, cfg)
        if var hit = previewCache.get(key) {
            hit.fromCache = true
            // 미감정 고유: 처음엔 시간 제한으로 최고가가 빠졌을 수 있다. 그사이 받아 둔 poe.ninja 목록에서만 채운다(요청 없음)
            if hit.candidateTop == nil { await noteCandidateTop(&hit, item, cfg, cachedOnly: true) }
            // 캐시 키(검색 계획)에는 티어·복사 방식이 없다: 지금 템으로 상향 규칙을 다시 본다(교차검증 L3, 로컬 계산)
            UnderpriceGuard.apply(&hit, item: item, rule: cfg.verdict)
            return hit
        }
        let rates = try? await ninja.rates(league: cfg.league)
        var quote: PriceQuote
        if let ninjaQuote = try await ninjaQuote(item, cfg, rates) {
            quote = ninjaQuote
        } else if usesExchange(item) {
            quote = try await exchangeQuote(item, cfg, rates, maxWait: 3)
        } else if let quick = await quickTrash(item, cfg, rates) {
            // 학습 판단으로 확실히 싼 템: 거래소를 부르지 않는다(상세는 실시간)
            return quick
        } else {
            quote = try await tradeQuote(item, QueryBuilder.plan(for: item, status: cfg.status), cfg, rates, maxWait: 3, relax: true)
            quote.fair = await fairStatus(item, quote, cfg)
            quote.sale = SaleAdvice.make(quote)
        }
        // 미리보기는 poe.ninja 가 느려도 오래 기다리지 않는다: 시간이 지나면 판정(확인 필요)만 먼저 보인다
        await noteCandidateTop(&quote, item, cfg, timeout: Self.previewTopTimeout)
        // 고유템(poe.ninja)도 같은 상향 규칙을 거친다(교차검증 L1)
        UnderpriceGuard.apply(&quote, item: item, rule: cfg.verdict)
        previewCache.set(key, quote, ttl: cacheTTL(quote, cfg))
        return quote
    }

    /// 미리보기에서 후보 최고가(poe.ninja)를 기다리는 최대 시간. HTTP 제한(12초)까지 기다리지 않는다(교차검증 d6026c1 N2)
    static let previewTopTimeout: TimeInterval = 3

    typealias TopFetch = @Sendable () async -> (ref: String, value: Double)?

    /// 미감정 고유(후보 2개 이상)면 후보 중 poe.ninja 최고가를 붙인다(거래소 요청 없음, poe.ninja 고유 목록 하나)
    /// - timeout: 이만큼만 기다린다. 받기는 뒤에서 계속되어 목록이 오면 캐시에 남는다(다음 미리보기·캐시 적중에서 씀)
    /// - cachedOnly: 받아 둔 목록만 본다(요청 없음)
    /// - fetch: 테스트용으로 바꿔 끼우는 찾기(기본은 poe.ninja)
    func noteCandidateTop(_ q: inout PriceQuote, _ item: ParsedItem, _ cfg: PricerConfig, timeout: TimeInterval? = nil,
                          cachedOnly: Bool = false, fetch: TopFetch? = nil) async {
        guard item.rarity == .unique, item.isUnidentified, item.uniqueCandidates.count >= 2 else { return }
        let cands = item.uniqueCandidates
        let ninja = self.ninja, league = cfg.league
        let find: TopFetch = fetch ?? {
            try? await ninja.topUnique(refs: cands.map(\.ref), baseRef: item.baseInfo?.ref, category: item.baseInfo?.category,
                                       corrupted: item.isCorrupted, league: league, cachedOnly: cachedOnly)
        }
        let top = if let timeout { await Self.within(timeout, find) } else { await find() }
        guard let top else { return }
        q.candidateTop = .init(name: cands.first { $0.ref == top.ref }?.name ?? top.ref, divine: top.value)
    }

    /// op 를 seconds 까지만 기다린다. 넘으면 nil 이고 op 는 뒤에서 끝까지 돈다(취소하지 않음: 받은 결과가 캐시에 남게)
    static func within<T: Sendable>(_ seconds: TimeInterval, _ op: @escaping @Sendable () async -> T?) async -> T? {
        let once = Once()
        return await withCheckedContinuation { (c: CheckedContinuation<T?, Never>) in
            let timer = Task {
                try? await Task.sleep(nanoseconds: UInt64(max(0, seconds) * 1_000_000_000))
                if once.claim() { c.resume(returning: nil) }
            }
            Task {
                let v = await op()
                if once.claim() { timer.cancel(); c.resume(returning: v) }
            }
        }
    }

    /// 한 번만 이기게(먼저 온 쪽만 continuation 을 끝냄)
    final class Once: @unchecked Sendable {
        private let lock = NSLock()
        private var done = false
        func claim() -> Bool {
            lock.lock(); defer { lock.unlock() }
            if done { return false }
            done = true
            return true
        }
    }

    /// 시세가 싼 템 기준 이하면 길게(기본 60분), 아니면 5분. 메모리에만.
    func cacheTTL(_ q: PriceQuote, _ cfg: PricerConfig) -> TimeInterval {
        guard let d = q.divine, q.exaltedPerDivine > 0, d * q.exaltedPerDivine <= cfg.cheapExalted else { return previewCache.ttl }
        return max(previewCache.ttl, cfg.cheapCacheMinutes * 60)
    }

    /// 빠른 버림: 배운 비중의 점수가 기준(엑잘) 경계 아래인 희귀 장비. 경계가 없거나 애매하면 nil(평소처럼 조회).
    /// - 희귀만: 학습 표본이 희귀뿐이라 마법 템(제작용 베이스)은 늘 조회한다(교차검증 N2)
    /// - 실시간 검증을 통과한(usable) 종류만: 그 전에는 조회한다(교차검증 N1)
    /// - 핵심 옵션이 높은 티어로 붙은 템, 티어를 모르는 템(일반 복사)은 조회한다(과소평가 방지, UnderpriceGuard)
    func quickTrash(_ item: ParsedItem, _ cfg: PricerConfig, _ rates: NinjaClient.Rates?) async -> PriceQuote? {
        guard item.rarity == .rare, !item.isUnidentified, !UnderpriceGuard.tierUnknown(item),
              UnderpriceGuard.highTierKeys(item).isEmpty,
              let cls = FairClass.of(category: item.baseInfo?.category),
              let model = await fair.model(for: cls.tradeCategory, league: cfg.league), model.usable,
              let b = model.trashBoundary(atMost: cfg.cheapExalted),
              model.score(FairFeatures.bag(item, cls: cls)) <= b.score
        else { return nil }
        // 빠른 버림으로 끝난 조회도 학습 순서(많이 본 종류 먼저)에 센다(교차검증 N7)
        await fair.noteLookup(cls.tradeCategory)
        var q = PriceQuote(source: .learned, divine: nil, minDivine: nil, stackDivine: nil,
                           exaltedPerDivine: rates?.exaltedPerDivine ?? 0,
                           verdict: .trash, listings: [], listingDivine: [:], total: nil, queryId: nil, webURL: nil, plan: nil,
                           note: Self.trashNote(b), fetchedAt: Date(), fromCache: false)
        q.learnedBelowExalted = b.exalted
        return q
    }

    /// 빠른 버림 근거 문구(사실 그대로: 경계 아래 표본 수와 그중 기준 이하 비율)
    static func trashNote(_ b: FairModel.TrashBoundary) -> String {
        let level = b.exalted == b.exalted.rounded() ? String(Int(b.exalted)) : String(format: "%.1f", b.exalted)
        return "학습 판단(경계 아래 표본 \(b.count)개 중 \(Int((b.precision * 100).rounded()))%가 \(level)엑잘 이하)"
            + " — 거래소 조회 안 함 · 상세는 실시간"
    }

    /// 적정가: 배운 비중으로 이 조회의 매물 가격을 보정(새 요청 없음)
    func fairStatus(_ item: ParsedItem, _ quote: PriceQuote, _ cfg: PricerConfig) async -> FairStatus {
        guard item.rarity == .rare || item.rarity == .magic, let cls = FairClass.of(category: item.baseInfo?.category)
        else { return .notApplicable }
        await fair.noteLookup(cls.tradeCategory)
        guard let model = await fair.model(for: cls.tradeCategory, league: cfg.league) else { return .notLearned(cls.label) }
        guard model.live != nil else { return .unverified(cls.label) }
        guard model.usable else { return .disabled(cls.label) }
        guard let data = try? store.data(for: item.lang),
              let est = FairEstimator.estimate(item: item, cls: cls, model: model, listings: quote.listings,
                                               listingDivine: quote.listingDivine, data: data)
        else { return .noComps }
        return .ready(est)
    }

    // MARK: - 상세보기(항상 실시간)

    public func detail(_ item: ParsedItem, plan: SearchPlan?) async throws -> PriceQuote {
        var q = try await asUser { try await self.detailInner(item, plan: plan) }
        q.gear = gearResult(item)
        q.flask = flaskResult(item)
        return q
    }

    func detailInner(_ item: ParsedItem, plan: SearchPlan?) async throws -> PriceQuote {
        let cfg = config
        let rates = try? await ninja.rates(league: cfg.league)
        var quote: PriceQuote
        if plan == nil, usesExchange(item) {
            quote = try await exchangeQuote(item, cfg, rates, maxWait: 15)
        } else {
            let p = plan ?? QueryBuilder.plan(for: item, status: cfg.status)
            quote = try await tradeQuote(item, p, cfg, rates, maxWait: 15, relax: plan == nil)
            quote.fair = await fairStatus(item, quote, cfg)
            quote.sale = SaleAdvice.make(quote)
            await noteCandidateTop(&quote, item, cfg)
            UnderpriceGuard.apply(&quote, item: item, rule: cfg.verdict)
        }
        // 상세 결과로 미리보기 캐시를 갱신(같은 기본 계획일 때만)
        if plan == nil || plan == QueryBuilder.plan(for: item, status: cfg.status), !isNinjaPriced(item) {
            previewCache.set(previewKey(item, cfg), quote, ttl: cacheTTL(quote, cfg))
        }
        return quote
    }

    /// 검증용(CLI): 같은 실시간 매물로 지금 방식(가장 싼 5개의 가운데)과 적정가를 함께 계산. exclude = 떼어 둔 매물 자신
    /// pace: 요청마다 먼저 부른다("search"/"fetch"). CLI 는 배경 학습과 같은 1/3 규칙으로 기다린다.
    /// 조건을 푸는 두 번째 검색도 pace 를 거친다(교차검증 N6) — 그래서 tradeQuote 의 relax 대신 여기서 직접 푼다.
    public func compareLive(_ item: ParsedItem, exclude: String, model: FairModel, cls: FairClass,
                            pace: (String) async throws -> Void = { _ in }) async throws
        -> (baseline: Double?, fair: FairEstimate?, comps: Int) {
        let cfg = config
        let rates = try? await ninja.rates(league: cfg.league)
        let q = try await Self.pacedQuote(QueryBuilder.plan(for: item, status: cfg.status), pace: pace) {
            try await self.tradeQuote(item, $0, cfg, rates, maxWait: 600, relax: false)
        }
        let listings = q.listings.filter { $0.id != exclude }
        let s = summarize(listings: listings, total: q.total ?? 0, queryId: q.queryId ?? "", webURL: nil, plan: q.plan,
                          note: nil, source: .trade, cfg: cfg, rates: rates)
        let est = FairEstimator.estimate(item: item, cls: cls, model: model, listings: listings,
                                         listingDivine: s.listingDivine, data: try store.data(for: item.lang))
        return (s.divine, est, listings.count)
    }

    /// 검색 → 없으면 조건 하나 풀어 한 번 더. 요청(검색·가져오기) 전마다 pace 를 먼저 부른다(교차검증 N6).
    static func pacedQuote(_ plan: SearchPlan, pace: (String) async throws -> Void,
                           quote: (SearchPlan) async throws -> PriceQuote) async throws -> PriceQuote {
        try await pace("search")
        try await pace("fetch")
        let q = try await quote(plan)
        guard q.total == 0, let looser = plan.relaxed() else { return q }
        try await pace("search")
        try await pace("fetch")
        return try await quote(looser)
    }

    /// 거래소 대기 오류면 (끝나는 시각, 내 장비 비교). 장비 비교는 로컬 계산이라 차단 중에도 보인다(교차검증 N5).
    public func waiting(for error: Error, item: ParsedItem?, now: Date = Date()) -> (until: Date, gear: GearResult?, flask: FlaskResult?)? {
        guard case PriceError.rateLimited(let s) = error else { return nil }
        return (now.addingTimeInterval(TimeInterval(s)), item.flatMap { gearResult($0) }, item.flatMap { flaskResult($0) })
    }

    // MARK: -

    func isNinjaPriced(_ item: ParsedItem) -> Bool {
        switch item.rarity {
        case .currency, .gem, .divinationCard: return true
        case .unique: return !item.isUnidentified && item.info?.ns == .unique
        default: return false
        }
    }

    func usesExchange(_ item: ParsedItem) -> Bool {
        item.info?.tradeTag != nil && [.currency, .gem, .divinationCard, .unknown].contains(item.rarity)
    }

    func previewKey(_ item: ParsedItem, _ cfg: PricerConfig) -> String {
        if isNinjaPriced(item) {
            // 젬은 레벨·품질마다 값이 달라(poe.ninja 에 없으면 레벨 조건 거래소 검색) 키에 넣는다(교차검증 d6026c1 N3)
            let gem = item.rarity == .gem ? "|lv\(item.gemLevel ?? 0)|q\(item.quality ?? 0)" : ""
            return "ninja|\(cfg.league)|\(item.info?.ref ?? item.name)|\(item.baseInfo?.ref ?? "")|\(item.isCorrupted)|\(item.stackSize ?? 1)" + gem
        }
        let host = cfg.hostOverride ?? item.lang.defaultTradeHost
        return "trade|\(host)|\(cfg.league)|\(QueryBuilder.plan(for: item, status: cfg.status).cacheKey)"
    }

    func ninjaQuote(_ item: ParsedItem, _ cfg: PricerConfig, _ rates: NinjaClient.Rates?) async throws -> PriceQuote? {
        guard isNinjaPriced(item), let info = item.info else { return nil }
        let exPerDiv = rates?.exaltedPerDivine ?? 0
        var value: Double?
        var doubts: [String] = []
        if item.rarity == .unique {
            let baseRef = item.baseInfo?.ref ?? info.uniqueBase
            let category = item.baseInfo?.category ?? baseRef.flatMap { store.dataIfLoaded(item.lang)?.items(ref: $0).first?.category }
            if let u = try? await ninja.uniquePrice(ref: info.ref, baseRef: baseRef, category: category,
                                                    corrupted: item.isCorrupted, league: cfg.league) {
                value = u.value
                if u.ambiguous { doubts.append("변형별 값 차이 큼") }
                if u.listings < 5 { doubts.append("매물 적음(\(u.listings))") }
            }
        } else {
            value = try? await ninja.exchangePrice(ref: info.ref, category: info.category,
                                                   isGem: info.ns == .gem, league: cfg.league)
        }
        guard let v = value else { return nil }
        return Self.ninjaPriced(value: v, stackSize: item.stackSize, doubts: doubts, exaltedPerDivine: exPerDiv, rule: cfg.verdict)
    }

    /// poe.ninja 값으로 만든 결과. 불확실함(doubts)은 메모와 함께 priceDoubts 로 남겨 "버려"면 "확인 필요"가 되게 한다(교차검증 L1)
    static func ninjaPriced(value v: Double, stackSize: Int?, doubts: [String], exaltedPerDivine exPerDiv: Double,
                            rule: VerdictRule) -> PriceQuote {
        let stack = stackSize.map { Double($0) * v }
        var q = PriceQuote(source: .ninja, divine: v, minDivine: nil, stackDivine: stack, exaltedPerDivine: exPerDiv,
                           verdict: rule.judge(divine: max(v, stack ?? 0), exaltedPerDivine: exPerDiv),
                           listings: [], listingDivine: [:], total: nil, queryId: nil, webURL: nil, plan: nil,
                           note: doubts.isEmpty ? nil : doubts.joined(separator: " · ") + " — 상세보기로 확인",
                           fetchedAt: Date(), fromCache: false)
        q.priceDoubts = doubts
        return q
    }

    func tradeQuote(_ item: ParsedItem, _ plan: SearchPlan, _ cfg: PricerConfig, _ rates: NinjaClient.Rates?,
                    maxWait: TimeInterval, relax: Bool) async throws -> PriceQuote {
        let client = client(for: item.lang, maxWait: maxWait)
        var usedPlan = plan
        var result = try await client.search(league: cfg.league, body: plan.body())
        var note: String?
        if result.total == 0, relax, let looser = plan.relaxed() {
            // 비슷한 매물이 없으면 가장 덜 중요한 조건 하나를 풀어 한 번만 더(레이트리밋 아끼기)
            usedPlan = looser
            result = try await client.search(league: cfg.league, body: looser.body())
            note = "조건 하나 풀어서 찾음"
        }
        let listings = try await client.fetch(ids: Array(result.result.prefix(10)), queryId: result.id)
        var q = summarize(listings: listings, total: result.total, queryId: result.id,
                          webURL: client.webURL(league: cfg.league, queryId: result.id),
                          plan: usedPlan, note: note, source: .trade, cfg: cfg, rates: rates)
        q.relaxed = usedPlan != plan
        return q
    }

    func exchangeQuote(_ item: ParsedItem, _ cfg: PricerConfig, _ rates: NinjaClient.Rates?, maxWait: TimeInterval) async throws -> PriceQuote {
        guard let tag = item.info?.tradeTag else { throw PriceError.unknownItem(item.name) }
        let client = client(for: item.lang, maxWait: maxWait)
        let have = tag == "exalted" ? ["divine"] : ["exalted"]
        let (result, listings) = try await client.exchange(league: cfg.league, want: tag, have: have)
        let sorted = listings.sorted { $0.amount < $1.amount }
        var q = summarize(listings: Array(sorted.prefix(20)), total: result.total, queryId: result.id,
                          webURL: client.webURL(league: cfg.league, queryId: result.id, exchange: true),
                          plan: nil, note: nil, source: .exchange, cfg: cfg, rates: rates)
        if let d = q.divine, let n = item.stackSize, n > 1 {
            q = PriceQuote(source: q.source, divine: d, minDivine: q.minDivine, stackDivine: d * Double(n),
                           exaltedPerDivine: q.exaltedPerDivine,
                           verdict: cfg.verdict.judge(divine: d * Double(n), exaltedPerDivine: q.exaltedPerDivine),
                           listings: q.listings, listingDivine: q.listingDivine, total: q.total, queryId: q.queryId,
                           webURL: q.webURL, plan: nil, note: nil, fetchedAt: q.fetchedAt, fromCache: false)
        }
        return q
    }

    func summarize(listings: [Listing], total: Int, queryId: String, webURL: URL?, plan: SearchPlan?, note: String?,
                   source: PriceQuote.Source, cfg: PricerConfig, rates: NinjaClient.Rates?) -> PriceQuote {
        let exPerDiv = rates?.exaltedPerDivine ?? 0
        var perListing: [String: Double] = [:]
        for l in listings {
            if let unit = rates?.divineValueById[l.currency] { perListing[l.id] = unit * l.amount }
        }
        let values = listings.compactMap { perListing[$0.id] }.sorted()
        // 대표값: 싼 쪽 5개의 가운데(가격 낚시 한두 건에 휘둘리지 않게)
        let head = Array(values.prefix(5))
        let typical = head.isEmpty ? nil : head[head.count / 2]
        var finalNote = note
        if listings.isEmpty { finalNote = (note.map { $0 + " · " } ?? "") + "비슷한 매물 없음" }
        else if values.isEmpty { finalNote = "화폐 환산 실패(poe.ninja 응답 없음)" }
        return PriceQuote(source: source, divine: typical, minDivine: values.first, stackDivine: nil,
                          exaltedPerDivine: exPerDiv,
                          verdict: cfg.verdict.judge(divine: typical, exaltedPerDivine: exPerDiv),
                          listings: listings, listingDivine: perListing, total: total, queryId: queryId, webURL: webURL,
                          plan: plan, note: finalNote, fetchedAt: Date(), fromCache: false)
    }
}

extension GameDataStore {
    func dataIfLoaded(_ lang: Lang) -> GameData? { try? data(for: lang) }
}
