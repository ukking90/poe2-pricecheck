import Foundation

/// 거래소 레이트리밋. 서버가 주는 헤더를 그대로 따른다.
///   X-Rate-Limit-Rules: Ip            (또는 "Account,Ip")
///   X-Rate-Limit-Ip: 5:10:60,15:60:300,30:300:1800   (최대 횟수:기간초:위반 시 차단초)
///   X-Rate-Limit-Ip-State: 1:10:0,1:60:0,1:300:0    (현재 횟수:기간초:남은 차단초)
/// EE2 web/price-check/trade/common.ts adjustRateLimits() 와 같은 생각이지만, 대기열을 길게 만들지 않고
/// 기다릴 시간이 길면 바로 "몇 초 뒤 다시"를 알려 준다(게임 중 멈춤 방지).
public actor RateLimiter {
    public struct Rule: Equatable, Sendable {
        public let max: Int
        public let period: TimeInterval
        public let penalty: TimeInterval
    }

    /// 종류(search/fetch/exchange/data)별 규칙과 보낸 시각 기록
    private var rules: [String: [Rule]] = [:]
    private var history: [String: [Date]] = [:]
    private var blockedUntil: [String: Date] = [:]
    /// 서버 시계·지연 차이를 덮는 여유(EE2 apiLatencySeconds 와 같은 용도)
    private let slack: TimeInterval = 1
    /// 메뉴(메인 스레드)가 기다리지 않고 읽는 사본. 바뀔 때마다 덮어쓴다.
    public nonisolated let view = Box(View())

    /// 헤더를 받기 전 첫 요청용 보수적 기본값(카카오 거래소 검색 헤더 실측값 중 가장 엄한 것들)
    static let defaults: [Rule] = [
        Rule(max: 5, period: 10, penalty: 60),
        Rule(max: 15, period: 60, penalty: 300),
        Rule(max: 30, period: 300, penalty: 1800),
    ]

    public init() {}

    /// 보내도 되면 기다릴 시간(초)을 돌려주고 자리를 잡는다. maxWait 보다 오래 기다려야 하면 던진다.
    public func reserve(_ kind: String, maxWait: TimeInterval, now: Date = Date()) throws -> TimeInterval {
        if let until = blockedUntil[kind], until > now {
            throw PriceError.rateLimited(seconds: Int(until.timeIntervalSince(now).rounded(.up)))
        }
        let ruleSet = rules[kind] ?? Self.defaults
        var past = (history[kind] ?? []).filter { now.timeIntervalSince($0) < (ruleSet.map(\.period).max() ?? 0) + slack }
        var wait: TimeInterval = 0
        for rule in ruleSet {
            let window = rule.period + slack
            let inWindow = past.filter { now.timeIntervalSince($0) < window }.sorted()
            if inWindow.count >= rule.max {
                // 가장 오래된 기록이 창 밖으로 나갈 때까지
                let idx = inWindow.count - rule.max
                wait = max(wait, window - now.timeIntervalSince(inWindow[idx]))
            }
        }
        if wait > maxWait { throw PriceError.rateLimited(seconds: Int(wait.rounded(.up))) }
        past.append(now.addingTimeInterval(wait))
        history[kind] = past
        publish()
        return wait
    }

    /// 응답 헤더로 규칙·상태를 맞춘다.
    public func update(_ kind: String, headers: [String: String], now: Date = Date()) {
        let h = Dictionary(uniqueKeysWithValues: headers.map { ($0.key.lowercased(), $0.value) })
        guard let ruleNames = h["x-rate-limit-rules"] else { return }
        var newRules: [Rule] = []
        var states: [(count: Int, period: TimeInterval, restricted: TimeInterval)] = []
        var maxState = 0
        for name in ruleNames.split(separator: ",").map({ $0.trimmingCharacters(in: .whitespaces).lowercased() }) {
            guard let limitStr = h["x-rate-limit-\(name)"] else { continue }
            let limits = Self.parse(limitStr)
            newRules.append(contentsOf: limits.map { Rule(max: $0.0, period: $0.1, penalty: $0.2) })
            if let stateStr = h["x-rate-limit-\(name)-state"] {
                states += Self.parse(stateStr).map { (Int($0.0), $0.1, $0.2) }
            }
        }
        // 묶음(Account, Ip)과 상관없이 모든 창을 기간순으로 본다: 한 묶음의 긴 창 횟수가 다른 묶음의 짧은 창에 섞이지 않게
        var shorter: TimeInterval?
        for s in states.sorted(by: { $0.period < $1.period }) {
            // 여러 창이 함께 막혔으면(또는 이미 더 긴 차단이 있으면) 가장 긴 것
            if s.restricted > 0 { block(kind, until: now.addingTimeInterval(s.restricted)) }
            // 서버가 센 횟수가 우리 기록보다 많으면(다른 도구·브라우저 사용 등) 맞춰 준다.
            // 모자란 만큼은 바로 짧은 창 밖(짧은 창 길이 + 여유 전)에 둔다: 6시간 창 횟수가 10초 창을 막지 않게.
            let ours = (history[kind] ?? []).filter { now.timeIntervalSince($0) < s.period + slack }.count
            if s.count > ours {
                let at = shorter.map { now.addingTimeInterval(-($0 + slack)) } ?? now
                history[kind, default: []].append(contentsOf: Array(repeating: at, count: s.count - ours))
            }
            if shorter.map({ s.period > $0 }) ?? true { shorter = s.period }
            maxState = max(maxState, s.count)
        }
        if !newRules.isEmpty { rules[kind] = newRules }
        publish(heard: now)
    }

    /// 429 를 받았을 때
    public func penalize(_ kind: String, retryAfter: TimeInterval, now: Date = Date()) {
        block(kind, until: now.addingTimeInterval(max(retryAfter, 10)))
        publish()
    }

    /// 차단은 늘 더 긴 쪽으로만 합친다(짧은 Retry-After 가 상태의 긴 차단을 덮지 않게)
    private func block(_ kind: String, until: Date) {
        blockedUntil[kind] = max(blockedUntil[kind] ?? .distantPast, until)
    }

    public func currentRules(_ kind: String) -> [Rule] { rules[kind] ?? Self.defaults }

    /// 배경 요청 하나를 보내도 모든 창에서 한도의 `share`(기본 1/3) 이하만 쓰는지.
    /// 사용자·다른 도구가 쓴 횟수(서버 상태로 맞춘 것)까지 센다. 남은 2/3 는 늘 사용자 조회 몫.
    /// 어느 종류든 차단 중이면 false.
    public func allowsBackground(_ kind: String, share: Double = 1.0 / 3, now: Date = Date()) -> Bool {
        if blockedRemaining(now: now) != nil { return false }
        let past = history[kind] ?? []
        return (rules[kind] ?? Self.defaults).allSatisfy { r in
            let used = past.filter { now.timeIntervalSince($0) < r.period + slack }.count
            return Double(used + 1) <= Double(r.max) * share + 1e-9
        }
    }

    /// 어느 종류든 차단(서버 상태의 남은 차단초 또는 429) 중이면 가장 긴 남은 초
    public func blockedRemaining(now: Date = Date()) -> TimeInterval? {
        blockedUntil.values.map { $0.timeIntervalSince(now) }.filter { $0 > 0 }.max()
    }

    private func publish(heard: Date? = nil) {
        let r = rules, h = history, b = blockedUntil
        view.update { v in
            v.rules = r
            v.history = h
            v.blockedUntil = b
            if let heard { v.heardAt = heard }
        }
    }

    /// 메뉴 표시용 사본
    public struct View: Sendable {
        var rules: [String: [Rule]] = [:]
        var history: [String: [Date]] = [:]
        var blockedUntil: [String: Date] = [:]
        /// 마지막으로 서버 한도 헤더를 받은 때
        public var heardAt: Date?
        let slack: TimeInterval = 1

        /// 종류별로 남은 횟수가 가장 적은 창(같으면 짧은 창) = 지금 바로 보낼 수 있는 횟수. 서버 규칙을 받은 종류만.
        public func headroom(now: Date = Date()) -> [Headroom] {
            var out: [Headroom] = []
            for (kind, ruleSet) in rules.sorted(by: { $0.key < $1.key }) {
                let past = history[kind] ?? []
                var blocked: TimeInterval?
                if let until = blockedUntil[kind], until > now { blocked = until.timeIntervalSince(now) }
                var best: Headroom?
                for r in ruleSet {
                    let used = past.filter { now.timeIntervalSince($0) < r.period + slack }.count
                    let h = Headroom(kind: kind, left: Swift.max(0, r.max - used), max: r.max, period: r.period, blockedFor: blocked)
                    if let b = best, b.left < h.left || (b.left == h.left && b.period <= h.period) { continue }
                    best = h
                }
                if let best { out.append(best) }
            }
            return out
        }
    }

    public struct Headroom: Sendable, Equatable {
        public let kind: String
        public let left: Int
        public let max: Int
        public let period: TimeInterval
        /// 차단 중이면 남은 초
        public let blockedFor: TimeInterval?
    }

    static func parse(_ s: String) -> [(Int, TimeInterval, TimeInterval)] {
        s.split(separator: ",").compactMap { part in
            let f = part.split(separator: ":").map { String($0).trimmingCharacters(in: .whitespaces) }
            guard f.count >= 3, let a = Int(f[0]), let b = Double(f[1]), let c = Double(f[2]) else { return nil }
            return (a, b, c)
        }
    }
}
