import Foundation

/// 적정가 비중을 앱이 켜져 있는 동안 미리, 천천히 배운다(사용자 지시: 조회할 때 배우지 말고 주기적으로).
///
/// - 순서: 빌드 관련 종류(석궁) → 많이 조회한 종류 → 주요 방어구·장신구 → 나머지 무기·방패류
/// - 한 종류 = 가격대 5개 검색 + 매물 받기 10번(약 100개), 요청 15회
/// - 사용자 조회 중이거나 끝난 지 15초 안이면 쉬고, 요청을 보내도 모든 한도 창에서 1/3 이하만 쓸 때만 보낸다
///   (검색은 20초, 매물 받기는 4초 간격 이상). 남은 2/3 는 늘 사용자 조회 몫이다.
/// - 거래소 차단(429·남은 차단초)이 보이면 하던 종류를 바로 그만두고, 차단이 풀린 뒤 10분 더 쉰다.
/// - 배운 비중은 3일 지나면 다시 배우고(오래된 것부터), 7일 지나면 버린다. 디스크에는 비중만.
public actor FairLearner {
    public struct Progress: Sendable {
        public var learned = 0
        public var total = FairClass.all.count
        public var current: String?
        public var last: String?
    }

    public static let refreshAfter: TimeInterval = 3 * 86_400
    /// 사용자 결정(2026-12-15): 배운 비중은 7일만 보관
    public static let expireAfter: TimeInterval = 7 * 86_400
    /// 사용자 빌드 관련(석궁 전술가) — 조회 횟수보다 먼저
    public static let buildPriority = ["weapon.crossbow"]
    /// 그다음 기본 순서
    static let defaultOrder = ["armour.boots", "armour.gloves", "armour.helmet", "armour.chest", "accessory.ring",
                               "accessory.amulet", "accessory.belt", "weapon.bow", "weapon.warstaff", "weapon.spear",
                               "weapon.sceptre", "weapon.wand", "weapon.staff", "weapon.onemace", "weapon.twomace",
                               "weapon.talisman", "armour.shield", "armour.buckler", "armour.focus", "armour.quiver"]
    /// 가격대(엑잘 환산). 구간마다 최신 매물을 받아 값이 구간 안에 고루 퍼지게 한다.
    static let bands: [(Double?, Double?)] = [(nil, 5), (5, 20), (20, 80), (80, 400), (400, nil)]
    static let perBand = 20
    /// 차단이 풀린 뒤 더 쉬는 시간
    static let blockCooldown: TimeInterval = 600

    /// 거래소 차단이 보여 학습을 멈춤(남은 차단초)
    public enum Paused: Error, LocalizedError, Equatable {
        case blocked(seconds: Int)
        public var errorDescription: String? {
            switch self { case .blocked(let s): return "거래소 대기 \(s)초 — 학습 멈춤" }
        }
    }

    weak var pricer: Pricer?
    private let fileURL: URL?
    private var models: [String: FairModel] = [:]
    private var lookups: [String: Int] = [:]
    private var failedUntil: [String: Date] = [:]
    /// 차단 뒤 학습 전체를 쉬는 때
    private var pausedUntil = Date.distantPast
    private var loop: Task<Void, Never>?
    private var userBusy = 0
    private var lastUser = Date.distantPast
    private var lastBackground: [String: Date] = [:]
    private var loaded = false
    /// 마지막 학습 기록(측정·보고용)
    public private(set) var lastRun: (cls: String, seconds: Double, requests: Int, samples: Int)?
    private var requestCount = 0
    /// 마지막 표본을 모을 때의 디바인 환산(빠른 버림 경계용, 메모리에서만)
    public private(set) var lastExaltedPerDivine: Double?
    /// 화면(메뉴)에서 동기적으로 읽는 진행 상황
    public nonisolated let progress = Box(Progress())
    /// false 면 사용자 양보·간격을 건너뜀(측정용 CLI). 레이트리밋은 항상 지킨다.
    public var polite = true

    init(fileURL: URL?) {
        self.fileURL = fileURL
    }

    public func attach(_ p: Pricer) { pricer = p }

    // MARK: - 바깥에서

    public func start(delay: TimeInterval = 30) {
        guard loop == nil else { return }
        loadIfNeeded()
        loop = Task(priority: .background) { [weak self] in
            try? await Task.sleep(nanoseconds: UInt64(delay * 1_000_000_000))
            await self?.run()
        }
    }

    public func stop() {
        loop?.cancel()
        loop = nil
        save()
    }

    public func setPolite(_ v: Bool) { polite = v }

    public func model(for tradeCategory: String, league: String, now: Date = Date()) -> FairModel? {
        loadIfNeeded()
        dropOtherLeagues(league)
        // 실시간 검증한 바로 그 비중이 검증 파일에 있으면 그것을 쓴다(검증 파일은 CLI 가 쓰고, 앱은 읽고 다른 리그 항목만 지움).
        // 검증 결과를 다른 비중(앱이 메모리에 든 예전 것, 다시 배운 것)에 붙이지 않는다 — 24fb7f0 설치본에서 실제로 그랬다.
        if let e = liveChecks(now: now)[tradeCategory], e.league == league, var vm = e.model, vm.league == league {
            vm.live = e.check
            return vm
        }
        guard var m = models[tradeCategory], m.league == league, now.timeIntervalSince(m.fittedAt) < Self.expireAfter
        else { return nil }
        // 비중 파일 안의 검증은 쓰지 않는다: 예전 CLI(211ed90·24fb7f0)가 실시간 비교하지 않은 전체 표본 비중에 붙여 썼다
        // (0a9100e 교차검증 L1). 검증은 검증 파일의 비중과 함께일 때만 인정한다.
        m.live = nil
        return m
    }

    // MARK: - 실시간 검증 파일(fair-live.json): CLI 가 쓰고 앱은 읽는다(리그가 바뀌면 다른 리그 항목만 지움). 오차 비율과 검증한 비중뿐, 가격 아님. 7일 지나면 안 씀.

    public struct LiveEntry: Codable, Sendable {
        public let league: String
        public let check: FairModel.LiveCheck
        /// 검증한 바로 그 비중. 없으면(24fb7f0 이전 형식) 어느 비중을 검증했는지 몰라 쓰지 않는다.
        public var model: FairModel? = nil
        public init(league: String, check: FairModel.LiveCheck, model: FairModel?) {
            self.league = league
            self.check = check
            self.model = model
        }
    }
    private var liveCache: (mtime: Date?, entries: [String: LiveEntry]) = (nil, [:])

    public var liveFileURL: URL? { fileURL?.deletingLastPathComponent().appendingPathComponent("fair-live.json") }

    func liveChecks(now: Date = Date()) -> [String: LiveEntry] {
        guard let url = liveFileURL else { return [:] }
        let mtime = (try? FileManager.default.attributesOfItem(atPath: url.path))?[.modificationDate] as? Date
        if mtime != liveCache.mtime {
            liveCache = (mtime, Self.readLive(url))
        }
        return liveCache.entries.filter { now.timeIntervalSince($0.value.check.checkedAt) < Self.expireAfter }
    }

    static func readLive(_ url: URL) -> [String: LiveEntry] {
        guard let data = try? Data(contentsOf: url) else { return [:] }
        let dec = JSONDecoder()
        dec.dateDecodingStrategy = .iso8601
        return (try? dec.decode([String: LiveEntry].self, from: data)) ?? [:]
    }

    /// CLI 검증 결과와 검증한 비중을 기록한다(같은 종류는 덮어씀). 기록하지 못했으면 false(잠금을 못 잡음·쓰기 실패).
    @discardableResult
    public func recordLive(_ tradeCategory: String, league: String, check: FairModel.LiveCheck, model: FairModel) -> Bool {
        guard let url = liveFileURL else { return false }
        var m = model
        m.live = nil
        let entry = LiveEntry(league: league, check: check, model: m)
        var ok = false
        withLiveLock {
            var all = Self.readLive(url)
            all[tradeCategory] = entry
            ok = writeLive(all)
        }
        return ok
    }

    /// 잠금을 잡으려고 기다리는 최대 횟수·간격(합쳐 0.2초). 못 잡으면 쓰지 않고 넘어간다.
    static let liveLockTries = 10
    static let liveLockPause: useconds_t = 20_000

    /// fair-live.json 을 읽고-고치고-쓰는 동안 다른 프로세스(앱·CLI)가 끼어들지 못하게 한다.
    /// 같은 폴더의 fair-live.lock 에 flock(빈 파일, 내용 없음). 읽기만 할 때는 잠그지 않는다(쓰기는 .atomic 이라 반쯤 쓴 파일을 읽지 않음).
    /// 기다림에 끝이 있다(0a0ddd0 교차검증): 다른 쪽이 잠금을 쥔 채 멈춰도 앱 조회가 멈추지 않게 LOCK_NB 로 짧게만 다시 해 본다.
    private func withLiveLock(_ body: () -> Void) {
        guard let url = liveFileURL else { return }
        let dir = url.deletingLastPathComponent()
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let fd = open(dir.appendingPathComponent("fair-live.lock").path, O_CREAT | O_RDWR, 0o644)
        guard fd >= 0 else { return } // 잠글 수 없으면 쓰지 않는다(덮어써서 기록을 잃는 것보다 낫다)
        defer { close(fd) }
        var locked = false
        for i in 0..<Self.liveLockTries {
            if flock(fd, LOCK_EX | LOCK_NB) == 0 { locked = true; break }
            if i + 1 < Self.liveLockTries { usleep(Self.liveLockPause) }
        }
        guard locked else { return }
        defer { flock(fd, LOCK_UN) }
        body()
    }

    /// 잠근 상태에서만 부른다(withLiveLock 안). 썼으면 true.
    @discardableResult
    private func writeLive(_ all: [String: LiveEntry]) -> Bool {
        guard let url = liveFileURL else { return false }
        let enc = JSONEncoder()
        enc.dateEncodingStrategy = .iso8601
        enc.outputFormatting = [.sortedKeys, .prettyPrinted]
        guard let data = try? enc.encode(all) else { return false }
        try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        defer { liveCache = (nil, [:]) }
        do { try data.write(to: url, options: .atomic) } catch { return false }
        return true
    }

    public func noteLookup(_ tradeCategory: String) { lookups[tradeCategory, default: 0] += 1 }

    public func userBegan() { userBusy += 1 }

    public func userEnded() {
        userBusy = max(0, userBusy - 1)
        lastUser = Date()
    }

    /// 한 종류를 지금 배운다(CLI 측정용). 앱에서는 run() 이 순서대로 부른다.
    public func learn(_ cls: FairClass, league: String) async throws -> FairTrainer.Report {
        loadIfNeeded()
        let t0 = Date()
        requestCount = 0
        updateProgress(current: cls.label)
        defer { updateProgress(current: .some(nil)) } // 바깥 nil 은 "그대로 둠"이라 안쪽 nil 로 지움
        let samples = try await sample(cls, league: league)
        let report = FairTrainer.fit(samples, cls: cls, league: league, exaltedPerDivine: lastExaltedPerDivine)
        lastRun = (cls.tradeCategory, Date().timeIntervalSince(t0), requestCount, samples.count)
        if let m = report.model {
            // 다시 배운 비중에는 예전 검증을 붙이지 않는다(검증한 비중은 검증 파일에 따로 있고 7일 동안 그쪽을 쓴다)
            models[cls.tradeCategory] = m
            save()
        }
        let current = report.model == nil ? nil : model(for: cls.tradeCategory, league: league)
        updateProgress(last: "\(cls.label): " + (current.map { m in
            m.live == nil ? "배움(실시간 검증 전이라 적정가는 꺼 둠)"
                : m.usable ? "배움 · 적정가 켬" : "배움 · 적정가 꺼 둠(지금 방식보다 낫지 않음)"
        } ?? (report.reason ?? "실패")))
        return report
    }

    /// 밖에서 배운 모델을 넣는다(CLI 검증 뒤 전체 표본으로 다시 배운 것)
    public func adopt(_ m: FairModel) {
        loadIfNeeded()
        models[m.tradeCategory] = m
        save()
    }

    /// 표본만 모은다(검증용)
    public func collect(_ cls: FairClass, league: String) async throws -> [FairTrainer.Sample] {
        try await sample(cls, league: league)
    }

    // MARK: - 순서

    private func run() async {
        while !Task.isCancelled {
            guard let pricer else { return }
            let league = pricer.config.league
            let now = Date()
            dropOtherLeagues(league)
            if pausedUntil > now {
                try? await Task.sleep(nanoseconds: UInt64(pausedUntil.timeIntervalSince(now) * 1_000_000_000))
                continue
            }
            if let cls = nextClass(league: league, now: now) {
                do {
                    let r = try await learn(cls, league: league)
                    if r.model == nil { failedUntil[cls.tradeCategory] = Date().addingTimeInterval(6 * 3600) }
                } catch is CancellationError {
                    return
                } catch let e where Self.blockSeconds(e) != nil {
                    // 차단(또는 한도에 닿아 기다려야 함): 종류 탓이 아니므로 그 종류는 벌하지 않고 전체를 쉰다
                    let s = Self.blockSeconds(e)!
                    pausedUntil = Date().addingTimeInterval(s + Self.blockCooldown)
                    updateProgress(last: "거래소 대기 \(Int(s))초 — 학습 멈춤, 약 \(Int((s + Self.blockCooldown) / 60))분 뒤 다시")
                } catch {
                    failedUntil[cls.tradeCategory] = Date().addingTimeInterval(3600)
                    updateProgress(last: "\(cls.label): \(error.localizedDescription)")
                }
            } else {
                // 모두 최신이면 가장 먼저 낡는 때까지(1분~6시간) 잔다 — 할 일 없을 때 CPU 0
                let due = models.values.filter { $0.league == league }
                    .map { $0.fittedAt.addingTimeInterval(Self.refreshAfter).timeIntervalSince(now) }
                let failed = failedUntil.values.map { $0.timeIntervalSince(now) }
                let wait = min(max((due + failed).filter { $0 > 0 }.min() ?? 6 * 3600, 60), 6 * 3600)
                try? await Task.sleep(nanoseconds: UInt64(wait * 1_000_000_000))
            }
        }
    }

    /// 리그가 바뀌면 다른 리그 비중·경계는 바로 버린다
    func dropOtherLeagues(_ league: String) {
        // 검증 파일의 다른 리그 항목(비중·경계)도 리그가 바뀌면 바로 버린다(위와 같은 폐기 규칙).
        // 캐시로 있는지만 보고, 지울 때는 잠근 뒤 파일을 다시 읽어 그 사이 CLI 가 쓴 기록을 덮지 않는다.
        if let url = liveFileURL, liveChecks().values.contains(where: { $0.league != league }) {
            withLiveLock {
                let all = Self.readLive(url)
                let keep = all.filter { $0.value.league == league }
                if keep.count != all.count { writeLive(keep) }
            }
        }
        guard models.values.contains(where: { $0.league != league }) else { return }
        models = models.filter { $0.value.league == league }
        save()
    }

    static func blockSeconds(_ e: Error) -> TimeInterval? {
        switch e {
        case Paused.blocked(let s): return TimeInterval(s)
        case PriceError.rateLimited(let s): return TimeInterval(s)
        default: return nil
        }
    }

    func nextClass(league: String, now: Date) -> FairClass? {
        let order = priorityOrder()
        return order.first { cat in
            if let f = failedUntil[cat], f > now { return false }
            guard let m = models[cat], m.league == league else { return true }
            return now.timeIntervalSince(m.fittedAt) >= Self.refreshAfter
        }.flatMap(FairClass.of(tradeCategory:))
    }

    /// 빌드 관련 → 많이 조회한 순 → 기본 순서
    func priorityOrder() -> [String] {
        var out = Self.buildPriority
        for (cat, _) in lookups.sorted(by: { $0.value != $1.value ? $0.value > $1.value : $0.key < $1.key }) where !out.contains(cat) {
            out.append(cat)
        }
        for cat in Self.defaultOrder + FairClass.all.map(\.tradeCategory) where !out.contains(cat) { out.append(cat) }
        return out
    }

    // MARK: - 표본 모으기

    private func sample(_ cls: FairClass, league: String) async throws -> [FairTrainer.Sample] {
        guard let pricer else { throw CancellationError() }
        let cfg = pricer.config
        // 자리가 없으면 기다리며 앞자리를 잡지 않고 바로 실패(사용자 조회 자리를 막지 않게)
        let client = pricer.client(for: .ko, maxWait: 1)
        let data = try pricer.store.data(for: .ko)
        let rates = try await pricer.ninja.rates(league: league)
        lastExaltedPerDivine = rates.exaltedPerDivine > 0 ? rates.exaltedPerDivine : nil
        var out: [FairTrainer.Sample] = []
        var seen = Set<String>()
        for (lo, hi) in Self.bands {
            try await turn("search")
            var price: [String: Any] = [:]
            if let lo { price["min"] = lo }
            if let hi { price["max"] = hi }
            let body: [String: Any] = [
                "query": [
                    "status": ["option": cfg.status],
                    "stats": [["type": "and", "filters": [Any]()]],
                    "filters": [
                        "type_filters": ["filters": ["category": ["option": cls.tradeCategory], "rarity": ["option": "rare"]]],
                        "misc_filters": ["filters": ["corrupted": ["option": "false"], "identified": ["option": "true"]]],
                        "trade_filters": ["filters": ["price": price]],
                    ],
                ],
                // 최신순: 싼 순이면 한 구간 매물이 모두 구간 아래 끝 값(예: 20엑잘)에 몰려 값을 배울 수 없다(실측)
                "sort": ["indexed": "desc"],
            ]
            requestCount += 1
            let result = try await client.search(league: league, body: body)
            // 받은 목록(최신 순 최대 100개)에서 고르게 perBand 개
            let ids = result.result
            let step = max(1, ids.count / Self.perBand)
            let picked = stride(from: 0, to: ids.count, by: step).prefix(Self.perBand).map { ids[$0] }
            for chunk in stride(from: 0, to: picked.count, by: 10).map({ Array(picked[$0..<min($0 + 10, picked.count)]) }) {
                try await turn("fetch")
                requestCount += 1
                for l in try await client.fetch(ids: chunk, queryId: result.id) where seen.insert(l.id).inserted {
                    guard let unit = rates.divineValueById[l.currency], l.amount > 0,
                          let item = ParsedItem.from(listing: l, data: data, cls: cls) else { continue }
                    out.append(FairTrainer.Sample(id: l.id, item: item, bag: FairFeatures.bag(item, cls: cls),
                                                  price: unit * l.amount))
                }
            }
        }
        return out
    }

    /// 배경 요청 차례: 차단이 보이면 바로 그만두고(Paused.blocked), 사용자가 조회 중이거나 막 끝났으면,
    /// 또는 보내면 어느 한도 창이든 1/3 을 넘으면 기다린다. 차단 확인과 1/3 규칙은 polite=false(CLI)여도 지킨다.
    private func turn(_ kind: String) async throws {
        guard let pricer else { throw CancellationError() }
        let spacing: TimeInterval = kind == "search" ? 20 : 4
        while true {
            try Task.checkCancellation()
            let now = Date()
            if let b = await pricer.limiter.blockedRemaining(now: now) {
                throw Paused.blocked(seconds: Int(b.rounded(.up)))
            }
            var wait: TimeInterval = 0
            if polite {
                if userBusy > 0 { wait = 5 }
                wait = max(wait, lastUser.addingTimeInterval(15).timeIntervalSince(now))
                wait = max(wait, (lastBackground[kind] ?? .distantPast).addingTimeInterval(spacing).timeIntervalSince(now))
            }
            if wait <= 0, !(await pricer.limiter.allowsBackground(kind, now: now)) { wait = 5 }
            if wait <= 0 { break }
            try await Task.sleep(nanoseconds: UInt64(wait * 1_000_000_000))
        }
        lastBackground[kind] = Date()
    }

    /// CLI 검증용: 배경 요청과 같은 규칙으로 차례를 기다린다
    public func waitTurn(_ kind: String) async throws { try await turn(kind) }

    // MARK: - 저장(비중만)

    struct File: Codable {
        var version = 1
        var models: [FairModel]
        var lookups: [String: Int]
    }

    private func loadIfNeeded() {
        guard !loaded else { return }
        loaded = true
        guard let url = fileURL, let data = try? Data(contentsOf: url) else { return }
        let dec = JSONDecoder()
        dec.dateDecodingStrategy = .iso8601
        guard let f = try? dec.decode(File.self, from: data) else { return }
        let now = Date()
        for m in f.models where now.timeIntervalSince(m.fittedAt) < Self.expireAfter { models[m.tradeCategory] = m }
        lookups = f.lookups
        updateProgress()
    }

    private func save() {
        guard let url = fileURL else { return }
        let now = Date()
        models = models.filter { now.timeIntervalSince($0.value.fittedAt) < Self.expireAfter }
        let enc = JSONEncoder()
        enc.dateEncodingStrategy = .iso8601
        enc.outputFormatting = [.sortedKeys]
        guard let data = try? enc.encode(File(models: Array(models.values).sorted { $0.tradeCategory < $1.tradeCategory },
                                              lookups: lookups)) else { return }
        try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try? data.write(to: url, options: .atomic)
        updateProgress()
    }

    private func updateProgress(current: String?? = nil, last: String? = nil) {
        let league = pricer?.config.league
        let n = models.values.filter { $0.league == league }.count
        progress.update { p in
            p.learned = n
            if let current { p.current = current }
            if let last { p.last = last }
        }
    }

    /// 앱 지원 폴더의 비중 파일
    public static var defaultFileURL: URL? {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first?
            .appendingPathComponent("PoE2PriceCheck/fair-weights.json")
    }
}

/// 잠금으로 감싼 값(액터 밖에서 동기적으로 읽기)
public final class Box<T>: @unchecked Sendable {
    private let lock = NSLock()
    private var value: T
    public init(_ v: T) { value = v }
    public var get: T { lock.lock(); defer { lock.unlock() }; return value }
    public func update(_ f: (inout T) -> Void) { lock.lock(); f(&value); lock.unlock() }
}
