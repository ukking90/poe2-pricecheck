import Foundation

// 적정가 추정
// - 템 종류마다 "옵션이 값에 주는 영향(상대 비중)"을 실제 매물 표본으로 배운다(FairTrainer).
// - 조회할 때는 그 비중으로 지금 올라온 비슷한 매물 가격을 보정해 적정가를 낸다(FairEstimator).
// - 디스크에는 비중(가격 아님)만 남는다. 가격·매물은 메모리에서만 쓴다.

// MARK: - 종류

/// 적정가를 배우는 템 종류(거래소 category 단위)
public struct FairClass: Sendable, Hashable {
    /// 거래소 category 옵션(weapon.crossbow …)
    public let tradeCategory: String
    /// 화면용 이름
    public let label: String

    public var isWeapon: Bool { tradeCategory.hasPrefix("weapon.") }
    public var isArmour: Bool { tradeCategory.hasPrefix("armour.") && tradeCategory != "armour.quiver" }

    /// 사전 category → 거래소 category (EE2 price-check/trade/pathofexile-trade.ts:41-93 표와 같은 짝)
    static let table: [(String, String, String)] = [
        ("Crossbow", "weapon.crossbow", "석궁"), ("Bow", "weapon.bow", "활"), ("Warstaff", "weapon.warstaff", "육척봉"),
        ("Spear", "weapon.spear", "창"), ("One Hand Mace", "weapon.onemace", "한손 철퇴"),
        ("Two Hand Mace", "weapon.twomace", "양손 철퇴"), ("Sceptre", "weapon.sceptre", "셉터"), ("Wand", "weapon.wand", "마법봉"),
        ("Staff", "weapon.staff", "지팡이"), ("Talisman", "weapon.talisman", "부적"),
        ("Body Armour", "armour.chest", "갑옷"), ("Boots", "armour.boots", "장화"), ("Gloves", "armour.gloves", "장갑"),
        ("Helmet", "armour.helmet", "투구"), ("Shield", "armour.shield", "방패"), ("Targe", "armour.shield", "방패"),
        ("Buckler", "armour.buckler", "버클러"), ("Focus", "armour.focus", "집중구"), ("Quiver", "armour.quiver", "화살통"),
        ("Ring", "accessory.ring", "반지"), ("Amulet", "accessory.amulet", "목걸이"), ("Belt", "accessory.belt", "허리띠"),
    ]

    public static func of(category: String?) -> FairClass? {
        guard let c = category, let row = table.first(where: { $0.0 == c }) else { return nil }
        return FairClass(tradeCategory: row.1, label: row.2)
    }

    public static func of(tradeCategory: String) -> FairClass? {
        table.first { $0.1 == tradeCategory }.map { FairClass(tradeCategory: $0.1, label: $0.2) }
    }

    /// 학습 대상 전부(표 순서, 중복 category 는 한 번)
    public static var all: [FairClass] {
        var seen = Set<String>()
        return table.compactMap { seen.insert($0.1).inserted ? FairClass(tradeCategory: $0.1, label: $0.2) : nil }
    }
}

// MARK: - 템 → 숫자(특징)

public enum FairFeatures {
    static let resRefs: [String: Double] = ["#% to Fire Resistance": 1, "#% to Cold Resistance": 1,
                                            "#% to Lightning Resistance": 1, "#% to all Elemental Resistances": 3]

    /// 템을 "특징 이름 → 값"으로. 무기는 DPS, 방어구는 최종 방어 수치를 쓰고 그 안에 든 지역 옵션은 뺀다(QueryBuilder 와 같은 생각).
    public static func bag(_ item: ParsedItem, cls: FairClass) -> [String: Double] {
        var b: [String: Double] = [:]
        if cls.isWeapon {
            if let p = item.weapon.pdps, p > 0 { b["prop:pdps"] = p }
            if let e = item.weapon.edps, e > 0 { b["prop:edps"] = e }
        }
        if cls.isArmour {
            if let v = item.armour.armour, v > 0 { b["prop:ar"] = Double(v) }
            if let v = item.armour.evasion, v > 0 { b["prop:ev"] = Double(v) }
            if let v = item.armour.energyShield, v > 0 { b["prop:es"] = Double(v) }
        }
        for m in item.mods where !m.isOption {
            guard let ref = m.statRef, let v = m.value else { continue }
            if cls.isWeapon, QueryBuilder.isLocalWeaponMod(ref) { continue }
            if cls.isArmour, QueryBuilder.isLocalDefenceMod(ref) { continue }
            if let k = resRefs[ref] { b["pseudo:res", default: 0] += v * k; continue }
            b[ref, default: 0] += v
        }
        return b
    }
}

extension ParsedItem {
    /// 거래소 매물 → ParsedItem(종류·옵션·수치만). 적정가 학습·검증용.
    /// 옵션 글자 대신 거래소 스탯 id 로 사전을 찾으므로 언어와 무관하다.
    static func from(listing: Listing, data: GameData, cls: FairClass) -> ParsedItem? {
        guard let d = listing.detail else { return nil }
        let base = data.items(named: d.baseType).first { $0.ns == .item }
        var item = ParsedItem(lang: data.lang, itemClass: cls.label, rarity: d.rarity == "Magic" ? .magic : .rare,
                              name: d.baseType, baseType: d.baseType, info: base, baseInfo: base)
        item.itemLevel = listing.itemLevel
        item.isCorrupted = listing.corrupted
        // DPS 만 맞으면 되므로 (값, 값) × 초당 1회로 넣는다
        if let p = d.pdps, p > 0 { item.weapon.physical = (p, p); item.weapon.attacksPerSecond = 1 }
        if let e = d.edps, e > 0 { item.weapon.elemental = [(e, e)]; item.weapon.attacksPerSecond = 1 }
        item.armour.armour = d.armour.map { Int($0) }
        item.armour.evasion = d.evasion.map { Int($0) }
        item.armour.energyShield = d.energyShield.map { Int($0) }
        let matcher = StatMatcher(data: data)
        for m in d.mods {
            guard let si = data.statIndex(tradeId: m.statId) else { continue }
            let st = data.stats[si]
            guard !st.isOption else { continue } // 선택형(스킬 부여 등)은 값이 글자에 없어 뺀다
            let type = ModType(rawValue: m.type) ?? .explicit
            // 값은 템 텍스트와 같은 매처로 읽는다("1초마다 생명력 1.6 재생"의 1 은 문구). 같은 스탯이 아니면 숫자 평균.
            let hit = matcher.match(m.text, type: type)
            let value = hit?.statIndex == si ? hit?.value : m.value
            item.mods.append(ParsedMod(text: m.text, type: type, statRef: st.ref, tradeId: m.statId, value: value,
                                       rollMin: nil, rollMax: nil, tier: nil, better: st.better, isOption: false))
        }
        return item
    }
}

// MARK: - 모델(디스크에 남는 것: 가격 없이 비중만)

public struct FairModel: Codable, Sendable {
    public struct Feature: Codable, Sendable {
        public let key: String
        /// 값 ÷ scale 로 0~1 근처에 맞춘다(표본 상위 10% 값)
        public let scale: Double
        /// log(가격)에 주는 영향(정규화 값 1당). 가격이 아니라 비율이다.
        public let weight: Double
        /// 표본 평균(정규화 값). "보통 템보다 얼마나" 설명용
        public let mean: Double
    }
    /// 핵심 옵션 둘이 같이 높을 때의 추가 영향(조합 효과)
    public struct Pair: Codable, Sendable {
        public let a: Int
        public let b: Int
        public let weight: Double
        public let mean: Double
    }
    public let tradeCategory: String
    public let league: String
    public let fittedAt: Date
    public let sampleCount: Int
    public let features: [Feature]
    public let pairs: [Pair]
    /// "높은 굴림 핵심 옵션 개수"에 쓰는 특징 번호와 그 영향
    public let highKeys: [Int]
    public let highWeight: Double
    public let highMean: Double
    /// 표본 안 교차 검증: 로그 오차 중앙값(새 방식 / 지금 방식)
    public let cvError: Double
    public let baselineError: Double
    public let evaluated: Int
    /// 지금 방식보다 나을 때만 켠다
    public let enabled: Bool
    /// 빠른 버림 경계: 점수가 이 값 이하인 템은 표본 교차 검증에서 기준(엑잘) 이하였다(규칙은 FairTrainer.trashBoundaries).
    /// 가격이 아니라 점수 하나다(비중과 같이 3일 갱신·7일 폐기, 리그 바뀌면 폐기).
    /// 쓰는 곳은 실시간 검증을 통과한(usable) 종류의 희귀 템뿐이다(Pricer.quickTrash).
    public var trash: [TrashBoundary]? = nil
    /// 실시간 검증(떼어 둔 매물로 지금 방식과 적정가를 실제 거래소 매물에 비교한 로그 오차 중앙값). 가격 아님.
    /// 표본 안 교차 검증은 지금 방식에 불리하게 치우쳐(비교 매물이 시장의 가장 싼 매물이 아님) 실측과 어긋났다:
    /// 석궁·반지는 표본 안에서 적정가가 나았지만 실시간 비교에서는 졌다. 그래서 켬/끔은 이것으로만 정한다.
    public var live: LiveCheck? = nil

    public struct LiveCheck: Codable, Sendable, Equatable {
        public let fairError: Double
        public let baselineError: Double
        public let evaluated: Int
        public let checkedAt: Date
        public init(fairError: Double, baselineError: Double, evaluated: Int, checkedAt: Date) {
            self.fairError = fairError
            self.baselineError = baselineError
            self.evaluated = evaluated
            self.checkedAt = checkedAt
        }
    }

    /// 실시간 검증에서 지금 방식보다 나았을 때만 화면에 쓴다
    public var usable: Bool { live.map { $0.evaluated >= 10 && $0.fairError < $0.baselineError } ?? false }

    public struct TrashBoundary: Codable, Sendable, Equatable {
        public let exalted: Double
        public let score: Double
        /// 경계 아래 표본 중 기준 이하 비율과 그 개수(화면 문구 "경계 아래 표본 N개 중 X%")
        public let precision: Double
        public let count: Int
        /// 그 비율의 Wilson 하한(한쪽 95%). 이 값이 없는 경계는 예전 규칙(누적 95%·8개)으로 만든 것이라 쓰지 않는다.
        public var lower: Double? = nil
    }

    static let highThreshold = 0.75

    /// 검증 결과만 바꾼 사본(실시간 비교로 켬/끔을 정할 때)
    public func with(cvError: Double, baselineError: Double, evaluated: Int, enabled: Bool) -> FairModel {
        FairModel(tradeCategory: tradeCategory, league: league, fittedAt: fittedAt, sampleCount: sampleCount, features: features,
                  pairs: pairs, highKeys: highKeys, highWeight: highWeight, highMean: highMean, cvError: cvError,
                  baselineError: baselineError, evaluated: evaluated, enabled: enabled, trash: trash, live: live)
    }

    /// 기준(엑잘) 이하로 쓸 수 있는 가장 큰 경계(기준보다 큰 경계, 예전 규칙 경계는 쓰지 않음)
    public func trashBoundary(atMost exalted: Double) -> TrashBoundary? {
        (trash ?? []).filter { $0.exalted <= exalted + 1e-9 && $0.lower != nil }.max { $0.exalted < $1.exalted }
    }

    func normalized(_ bag: [String: Double]) -> [Double] {
        features.map { f in max(-3, min(3, (bag[f.key] ?? 0) / f.scale)) }
    }

    func highCount(_ x: [Double]) -> Double {
        Double(highKeys.filter { x[$0] >= Self.highThreshold }.count)
    }

    /// 상대 점수(log 가격 차이만 의미 있음, 절편 없음)
    public func score(_ bag: [String: Double]) -> Double {
        let x = normalized(bag)
        var s = 0.0
        for (i, f) in features.enumerated() { s += f.weight * x[i] }
        for p in pairs { s += p.weight * x[p.a] * x[p.b] }
        return s + highWeight * highCount(x)
    }

    /// 특징별 기여(보통 템 대비 log 비율). 조합 항은 관련 특징에 나눠 준다.
    public func contributions(_ bag: [String: Double]) -> [(key: String, value: Double)] {
        let x = normalized(bag)
        var c = features.enumerated().map { (i, f) in f.weight * (x[i] - f.mean) }
        for p in pairs {
            let d = p.weight * (x[p.a] * x[p.b] - p.mean) / 2
            c[p.a] += d
            c[p.b] += d
        }
        let hits = highKeys.filter { x[$0] >= Self.highThreshold }
        let hd = highWeight * (highCount(x) - highMean)
        if !hits.isEmpty { for k in hits { c[k] += hd / Double(hits.count) } }
        return features.indices.map { (features[$0].key, c[$0]) }
    }
}

// MARK: - 학습

public enum FairTrainer {
    public struct Sample: Sendable {
        public let id: String
        public let item: ParsedItem
        public let bag: [String: Double]
        /// 디바인(메모리에서만)
        public let price: Double
    }

    public struct Report: Sendable {
        public let model: FairModel?
        public let samples: Int
        public let features: Int
        /// 절편까지 쓴 순수 모델 오차(참고)
        public let pureError: Double?
        public let reason: String?
    }

    /// 빠른 버림 경계를 구하는 기준들(엑잘). 설정 기준 이하 중 가장 큰 것을 쓴다.
    static let trashLevels: [Double] = [0.5, 1, 2, 3, 5]
    /// 경계 아래 표본 중 기준 이하 비율의 Wilson 하한이 이 이상이어야 한다(교차검증 N1, 2026-12-15)
    static let trashPrecision = 0.95
    /// Wilson 하한의 z(한쪽 95%)
    static let trashZ = 1.645
    static let trashMinCount = 20
    /// 경계 바로 아래 이만큼은 그 구간만 따로 봐도 95% 이상이어야 한다(누적 비율이 앞쪽 싼 템에 가려지지 않게)
    static let trashWindow = 10

    /// 비율 cheap/n 의 Wilson 점수 하한
    static func wilsonLower(_ cheap: Int, _ n: Int, z: Double = trashZ) -> Double {
        guard n > 0 else { return 0 }
        let nn = Double(n), p = Double(cheap) / nn, z2 = z * z
        return (p + z2 / (2 * nn) - z * ((p * (1 - p) + z2 / (4 * nn)) / nn).squareRoot()) / (1 + z2 / nn)
    }

    /// 표본 → 모델. 표본이 너무 적으면 nil. exaltedPerDivine 이 있으면 빠른 버림 경계도 구한다.
    public static func fit(_ all: [Sample], cls: FairClass, league: String, now: Date = Date(),
                           exaltedPerDivine: Double? = nil) -> Report {
        let samples = all.filter { $0.price > 0 }
        guard samples.count >= 40 else {
            return Report(model: nil, samples: samples.count, features: 0, pureError: nil, reason: "표본 부족(\(samples.count)개)")
        }
        let spec = Spec.make(samples)
        guard !spec.keys.isEmpty else {
            return Report(model: nil, samples: samples.count, features: 0, pureError: nil, reason: "공통 옵션 없음")
        }
        // 1) 조합 항 없이 → 2) 상위 핵심 옵션으로 조합 항을 붙여 → 교차 검증으로 나은 쪽
        let plain = Config(spec: spec, top: [], lambda: 3)
        let plainFit = plain.fit(samples)
        let top = plainFit.topKeys(spec: spec, samples: samples, count: 4)
        var candidates: [Config] = []
        for lambda in [1.0, 3, 10] {
            candidates.append(Config(spec: spec, top: [], lambda: lambda))
            if top.count >= 2 { candidates.append(Config(spec: spec, top: top, lambda: lambda)) }
        }
        let scored = candidates.map { c in (c, c.crossValidate(samples).pure) }
        let best = scored.min { $0.1 < $1.1 }!.0
        let eval = best.crossValidate(samples)
        let final = best.fit(Config.trim(samples, with: best))
        let enabled = eval.evaluated >= 20 && eval.newError < eval.baselineError * 0.95
        let trash = exaltedPerDivine.flatMap { $0 > 0 ? trashBoundaries(eval.oof, intercept: final.b, exaltedPerDivine: $0) : nil }
        let model = final.model(cls: cls, league: league, now: now, sampleCount: samples.count,
                                cvError: eval.newError, baselineError: eval.baselineError, evaluated: eval.evaluated,
                                enabled: enabled, samples: samples, trash: trash)
        return Report(model: model, samples: samples.count, features: spec.keys.count, pureError: eval.pure, reason: nil)
    }

    /// 교차 검증 예측(떼어 둔 템의 예측 log 가격, 실제 가격)으로 기준별 경계 점수를 구한다.
    /// 예측이 낮은 쪽부터 쌓은 앞부분 중 아래 셋을 모두 지키는 가장 긴 것의 끝을 경계로 한다.
    /// - 20개 이상
    /// - 기준 이하 비율의 Wilson 하한(한쪽 95%) ≥ 95% → 전부 싸도 52개는 있어야 한다
    /// - 경계 바로 아래 10개도 따로 95% 이상(= 10개 모두 기준 이하)
    /// simplified: 표본이 가격대마다 20개라(FairLearner.bands, 5엑잘 이하는 20개뿐) 지금 표본으로는 이 조건을 넘는
    ///             경계가 거의 생기지 않는다 = 빠른 버림이 사실상 꺼지고 늘 조회한다(값나가는 템을 버릴 위험보다 낫다).
    ///             켜려면 싼 가격대 표본을 더 모아야 한다(요청이 늘어 사용자 승인 필요).
    static func trashBoundaries(_ oof: [(pred: Double, price: Double)], intercept: Double,
                                exaltedPerDivine: Double) -> [FairModel.TrashBoundary] {
        let sorted = oof.sorted { $0.pred < $1.pred }
        return trashLevels.compactMap { level in
            let limit = level / exaltedPerDivine * 1.0001
            let isCheap = sorted.map { $0.price <= limit }
            var cheap = 0
            var best: (k: Int, cheap: Int, lower: Double)?
            for k in stride(from: 1, through: sorted.count, by: 1) {
                if isCheap[k - 1] { cheap += 1 }
                guard k >= trashMinCount else { continue }
                let lower = wilsonLower(cheap, k)
                let tail = isCheap[(k - trashWindow)..<k].filter { $0 }.count
                if lower >= trashPrecision, Double(tail) / Double(trashWindow) >= trashPrecision { best = (k, cheap, lower) }
            }
            guard let b = best else { return nil }
            return FairModel.TrashBoundary(exalted: level, score: sorted[b.k - 1].pred - intercept,
                                           precision: Double(b.cheap) / Double(b.k), count: b.k, lower: b.lower)
        }
    }

    /// 특징 목록·정규화 기준
    struct Spec {
        let keys: [String]
        let scales: [Double]

        static func make(_ samples: [Sample]) -> Spec {
            var count: [String: Int] = [:]
            var values: [String: [Double]] = [:]
            for s in samples {
                for (k, v) in s.bag where v != 0 {
                    count[k, default: 0] += 1
                    values[k, default: []].append(abs(v))
                }
            }
            let minCount = max(4, Int(Double(samples.count) * 0.06))
            let keys = count.filter { $0.value >= minCount }.sorted { $0.value != $1.value ? $0.value > $1.value : $0.key < $1.key }
                .prefix(40).map(\.key)
            let scales = keys.map { k -> Double in
                let v = values[k]!.sorted()
                return max(v[min(v.count - 1, Int(Double(v.count) * 0.9))], 1e-6)
            }
            return Spec(keys: keys, scales: scales)
        }

        func x(_ bag: [String: Double]) -> [Double] {
            keys.indices.map { max(-3, min(3, (bag[keys[$0]] ?? 0) / scales[$0])) }
        }
    }

    /// 학습 설정 한 벌(조합 항에 쓸 핵심 옵션, 능형 회귀 세기)
    struct Config {
        let spec: Spec
        let top: [Int]
        let lambda: Double

        var pairs: [(Int, Int)] {
            var out: [(Int, Int)] = []
            for i in top.indices { for j in top.indices where j > i { out.append((top[i], top[j])) } }
            return out
        }

        func row(_ bag: [String: Double]) -> [Double] {
            let x = spec.x(bag)
            var r = x
            for (a, b) in pairs { r.append(x[a] * x[b]) }
            if !top.isEmpty { r.append(Double(top.filter { x[$0] >= FairModel.highThreshold }.count)) }
            return r
        }

        func fit(_ samples: [Sample]) -> Fitted {
            let X = samples.map { row($0.bag) }
            let y = samples.map { log($0.price) }
            let (w, b) = Ridge.fit(X, y, lambda: lambda)
            return Fitted(config: self, w: w, b: b)
        }

        /// 잔차가 큰(가격 낚시·실수) 매물을 한 번 걸러 낸다
        static func trim(_ samples: [Sample], with c: Config) -> [Sample] {
            let f = c.fit(samples)
            let r = samples.map { log($0.price) - f.predictLog($0.bag) }
            let med = Stats.median(r)
            let sigma = 1.4826 * Stats.median(r.map { abs($0 - med) })
            guard sigma > 0 else { return samples }
            let kept = zip(samples, r).filter { abs($0.1 - med) <= 3 * sigma }.map(\.0)
            return kept.count >= samples.count / 2 ? kept : samples
        }

        struct Eval {
            var pure: Double
            var newError: Double
            var baselineError: Double
            var evaluated: Int
            /// 떼어 둔 템마다 (예측 log 가격, 실제 가격) — 메모리에서만
            var oof: [(pred: Double, price: Double)] = []
        }

        /// 5겹 교차 검증. 지금 방식(핵심 조건을 만족하는 가장 싼 매물 5개의 가운데)과 새 방식(같은 비교 매물을 비중으로 보정)을
        /// 같은 떼어 둔 매물에 대해 비교한다.
        func crossValidate(_ samples: [Sample]) -> Eval {
            var pure: [Double] = [], newE: [Double] = [], baseE: [Double] = []
            var oof: [(pred: Double, price: Double)] = []
            let folds = 5
            for k in 0..<folds {
                let test = samples.enumerated().filter { $0.offset % folds == k }.map(\.element)
                let train = samples.enumerated().filter { $0.offset % folds != k }.map(\.element)
                let f = fit(Self.trim(train, with: self))
                for h in test {
                    let y = log(h.price)
                    let pred = f.predictLog(h.bag)
                    pure.append(abs(pred - y))
                    oof.append((pred, h.price))
                    let comps = Comps.find(for: h.item, in: train)
                    guard !comps.isEmpty else { continue }
                    let head = Array(comps.prefix(5))
                    let baseline = head[head.count / 2].price
                    let sh = f.relative(h.bag)
                    let adjusted = comps.map { $0.price * exp(sh - f.relative($0.bag)) }
                    newE.append(abs(log(Stats.median(adjusted)) - y))
                    baseE.append(abs(log(baseline) - y))
                }
            }
            return Eval(pure: Stats.median(pure), newError: newE.isEmpty ? .infinity : Stats.median(newE),
                        baselineError: baseE.isEmpty ? .infinity : Stats.median(baseE), evaluated: newE.count, oof: oof)
        }
    }

    struct Fitted {
        let config: Config
        let w: [Double]
        let b: Double

        func relative(_ bag: [String: Double]) -> Double {
            zip(w, config.row(bag)).reduce(0) { $0 + $1.0 * $1.1 }
        }
        func predictLog(_ bag: [String: Double]) -> Double { b + relative(bag) }

        /// 값을 크게 올리는 핵심 옵션(영향 × 퍼짐이 큰 것, 양수만)
        func topKeys(spec: Spec, samples: [Sample], count: Int) -> [Int] {
            let xs = samples.map { spec.x($0.bag) }
            return spec.keys.indices.map { i -> (Int, Double) in
                let col = xs.map { $0[i] }
                return (i, w[i] * Stats.std(col))
            }
            .filter { $0.1 > 0 }
            .sorted { $0.1 > $1.1 }
            .prefix(count).map(\.0)
        }

        func model(cls: FairClass, league: String, now: Date, sampleCount: Int, cvError: Double, baselineError: Double,
                   evaluated: Int, enabled: Bool, samples: [Sample], trash: [FairModel.TrashBoundary]? = nil) -> FairModel {
            let spec = config.spec
            let xs = samples.map { spec.x($0.bag) }
            let n = Double(max(xs.count, 1))
            let means = spec.keys.indices.map { i in xs.reduce(0) { $0 + $1[i] } / n }
            let p = spec.keys.count
            let pairs = config.pairs.enumerated().map { (j, ab) in
                FairModel.Pair(a: ab.0, b: ab.1, weight: w[p + j], mean: xs.reduce(0) { $0 + $1[ab.0] * $1[ab.1] } / n)
            }
            let highW = config.top.isEmpty ? 0 : w[p + config.pairs.count]
            let highMean = config.top.isEmpty ? 0
                : xs.reduce(0) { acc, x in acc + Double(config.top.filter { x[$0] >= FairModel.highThreshold }.count) } / n
            return FairModel(tradeCategory: cls.tradeCategory, league: league, fittedAt: now, sampleCount: sampleCount,
                             features: spec.keys.indices.map {
                                 FairModel.Feature(key: spec.keys[$0], scale: spec.scales[$0], weight: w[$0], mean: means[$0])
                             },
                             pairs: pairs, highKeys: config.top, highWeight: highW, highMean: highMean,
                             cvError: cvError, baselineError: baselineError, evaluated: evaluated, enabled: enabled,
                             trash: trash)
        }
    }
}

// MARK: - 비교 매물(지금 방식의 조건을 그대로 흉내)

enum Comps {
    /// item 의 핵심 조건(QueryBuilder)을 만족하는 표본, 싼 순. 없으면 조건 하나 풀어서 한 번 더(앱과 같음).
    static func find(for item: ParsedItem, in pool: [FairTrainer.Sample]) -> [FairTrainer.Sample] {
        let plan = QueryBuilder.plan(for: item)
        var found = pool.filter { passes(plan, $0.item) }
        if found.isEmpty, let looser = plan.relaxed() { found = pool.filter { passes(looser, $0.item) } }
        return Array(found.sorted { $0.price < $1.price }.prefix(10))
    }

    static func passes(_ plan: SearchPlan, _ item: ParsedItem) -> Bool {
        for f in plan.filters where f.enabled {
            let v: Double?
            switch f.kind {
            case .prop(let path):
                switch path {
                case "equipment_filters.pdps": v = item.weapon.pdps
                case "equipment_filters.edps": v = item.weapon.edps
                case "equipment_filters.dps": v = item.weapon.dps
                case "equipment_filters.ar": v = item.armour.armour.map(Double.init)
                case "equipment_filters.ev": v = item.armour.evasion.map(Double.init)
                case "equipment_filters.es": v = item.armour.energyShield.map(Double.init)
                default: v = nil
                }
            case .stat(let id):
                if id == "pseudo.pseudo_total_elemental_resistance" {
                    v = FairFeatures.bag(item, cls: FairClass(tradeCategory: "accessory.any", label: "")).first { $0.key == "pseudo:res" }?.value
                } else {
                    let vals = item.mods.filter { $0.tradeId == id }.compactMap(\.value)
                    v = vals.isEmpty ? nil : vals.reduce(0, +)
                }
            }
            guard let value = v else { return false }
            if let m = f.min, value < m { return false }
            if let m = f.max, value > m { return false }
        }
        return true
    }
}

// MARK: - 조회할 때: 적정가

public struct FairEstimate: Sendable {
    public enum Confidence: String, Sendable { case high = "높음", medium = "보통", low = "낮음" }
    public struct Reason: Sendable {
        /// 쉬운 말 이름("이동 속도 25% 증가", "물리 DPS 213")
        public let label: String
        /// 짧은 이름(미리보기용, 숫자 뺌)
        public let short: String
        /// 보통 템 대비 값 영향(+0.4 = 40% 비쌈)
        public let effect: Double
        public let missing: Bool
    }
    public let divine: Double
    public let low: Double
    public let high: Double
    public let confidence: Confidence
    public let confidenceWhy: String
    public let reasons: [Reason]
    public let comps: Int
    public let sampleCount: Int
    public let fittedAt: Date
    /// 지금 방식 대비 오차가 얼마나 줄었는지(교차 검증, 0.2 = 20% 작음)
    public let improvement: Double
}

public enum FairStatus: Sendable {
    /// 적정가 대상 아님(화폐·고유템 등)
    case notApplicable
    /// 이 종류는 아직 배우지 않음(배경 학습 대기)
    case notLearned(String)
    /// 배웠지만 지금 방식보다 낫지 않아 꺼 둠
    case disabled(String)
    /// 배웠지만 실시간 검증 전이라 꺼 둠
    case unverified(String)
    /// 비교할 매물이 없음
    case noComps
    case ready(FairEstimate)
}

public enum FairEstimator {
    public static func estimate(item: ParsedItem, cls: FairClass, model: FairModel, listings: [Listing],
                                listingDivine: [String: Double], data: GameData) -> FairEstimate? {
        let mine = FairFeatures.bag(item, cls: cls)
        let sMine = model.score(mine)
        var adjusted: [Double] = []
        var shifts: [Double] = []
        for l in listings {
            guard let price = listingDivine[l.id], price > 0,
                  let other = ParsedItem.from(listing: l, data: data, cls: cls) else { continue }
            let shift = sMine - model.score(FairFeatures.bag(other, cls: cls))
            shifts.append(shift)
            adjusted.append(price * exp(shift))
        }
        guard !adjusted.isEmpty else { return nil }
        let sorted = adjusted.sorted()
        let mid = Stats.median(sorted)
        let lo = Stats.quantile(sorted, 0.25), hi = Stats.quantile(sorted, 0.75)

        // 믿을 만함: 비교 매물 수, 보정값끼리의 퍼짐, 보정 폭
        var problems: [String] = []
        if adjusted.count < 5 { problems.append("비교 매물 \(adjusted.count)개뿐") }
        if lo > 0, hi / lo > 2 { problems.append("비교 매물 값 차이 큼") }
        if Stats.median(shifts.map(abs)) > log(2) { problems.append("비슷한 매물이 적어 보정 폭 큼") }
        let conf: FairEstimate.Confidence = problems.isEmpty ? .high : problems.count == 1 ? .medium : .low
        let why = problems.isEmpty ? "비교 매물 \(adjusted.count)개, 값이 고름" : problems.joined(separator: " · ")

        // 값을 만든 옵션: 보통 템 대비 기여가 큰 순
        let contrib = model.contributions(mine).filter { abs($0.value) >= log(1.05) }
            .sorted { abs($0.value) > abs($1.value) }.prefix(3)
        let reasons = contrib.map { c in
            let (label, short, missing) = describe(c.key, item: item, bag: mine, data: data)
            return FairEstimate.Reason(label: label, short: short, effect: exp(c.value) - 1, missing: missing)
        }
        let improvement = model.live.map { $0.baselineError > 0 ? 1 - $0.fairError / $0.baselineError : 0 }
            ?? (model.baselineError > 0 ? 1 - model.cvError / model.baselineError : 0)
        return FairEstimate(divine: mid, low: lo, high: hi, confidence: conf, confidenceWhy: why, reasons: Array(reasons),
                            comps: adjusted.count, sampleCount: model.sampleCount, fittedAt: model.fittedAt,
                            improvement: improvement)
    }

    /// 특징 이름 → (쉬운 말, 짧은 말, 내 템에 없는지)
    static func describe(_ key: String, item: ParsedItem, bag: [String: Double], data: GameData) -> (String, String, Bool) {
        let v = bag[key]
        let props: [String: String] = ["prop:pdps": "물리 DPS", "prop:edps": "원소 DPS", "prop:ar": "방어도",
                                       "prop:ev": "회피", "prop:es": "에너지 보호막", "pseudo:res": "원소 저항 합계"]
        if let name = props[key] {
            guard let v else { return ("\(name) 없음", name, true) }
            let shown = key == "pseudo:res" ? "+\(Int(v))%" : "\(Int(v))"
            return ("\(name) \(shown)", name, false)
        }
        if v != nil, let m = item.mods.first(where: { $0.statRef == key }) {
            return (m.text, short(m.text), false)
        }
        let text = data.statIndex(ref: key).flatMap { data.text(statIndex: $0) } ?? key
        let plain = text.replacingOccurrences(of: "#", with: "").replacingOccurrences(of: "  ", with: " ")
            .trimmingCharacters(in: .whitespaces)
        return ("\(short(plain)) 없음", short(plain), true)
    }

    /// "이동 속도 25% 증가" → "이동 속도 증가"
    static func short(_ s: String) -> String {
        s.replacingOccurrences(of: #"[+-]?\d+(?:\.\d+)?%?"#, with: "", options: .regularExpression)
            .replacingOccurrences(of: "~", with: "")
            .split(separator: " ").joined(separator: " ")
    }
}

// MARK: - 수학 도우미

enum Stats {
    static func median(_ v: [Double]) -> Double { quantile(v.sorted(), 0.5) }

    /// 정렬된 배열의 분위수(선형 보간)
    static func quantile(_ sorted: [Double], _ q: Double) -> Double {
        guard !sorted.isEmpty else { return .nan }
        let pos = q * Double(sorted.count - 1)
        let i = Int(pos), f = pos - Double(i)
        return i + 1 < sorted.count ? sorted[i] * (1 - f) + sorted[i + 1] * f : sorted[i]
    }

    static func std(_ v: [Double]) -> Double {
        guard v.count > 1 else { return 0 }
        let m = v.reduce(0, +) / Double(v.count)
        return (v.reduce(0) { $0 + ($1 - m) * ($1 - m) } / Double(v.count - 1)).squareRoot()
    }
}

/// 능형 회귀(절편 포함, 절편은 벌점 없음). 특징 수십 개라 정규방정식 + 촐레스키로 충분하다.
enum Ridge {
    static func fit(_ X: [[Double]], _ y: [Double], lambda: Double) -> (w: [Double], b: Double) {
        let n = X.count, p = X.first?.count ?? 0
        guard n > 0, p > 0 else { return ([Double](repeating: 0, count: p), y.isEmpty ? 0 : y.reduce(0, +) / Double(y.count)) }
        let xm = (0..<p).map { j in X.reduce(0) { $0 + $1[j] } / Double(n) }
        let ym = y.reduce(0, +) / Double(n)
        var A = [Double](repeating: 0, count: p * p)
        var c = [Double](repeating: 0, count: p)
        for r in 0..<n {
            let row = X[r]
            let yr = y[r] - ym
            for i in 0..<p {
                let xi = row[i] - xm[i]
                c[i] += xi * yr
                for j in i..<p { A[i * p + j] += xi * (row[j] - xm[j]) }
            }
        }
        for i in 0..<p {
            A[i * p + i] += lambda
            for j in 0..<i { A[i * p + j] = A[j * p + i] }
        }
        let w = solve(A, c, p) ?? [Double](repeating: 0, count: p)
        let b = ym - zip(w, xm).reduce(0) { $0 + $1.0 * $1.1 }
        return (w, b)
    }

    /// 대칭 양의 정부호 A·x = c (촐레스키)
    static func solve(_ A: [Double], _ c: [Double], _ p: Int) -> [Double]? {
        var L = [Double](repeating: 0, count: p * p)
        for i in 0..<p {
            for j in 0...i {
                var s = A[i * p + j]
                for k in 0..<j { s -= L[i * p + k] * L[j * p + k] }
                if i == j {
                    guard s > 1e-12 else { return nil }
                    L[i * p + i] = s.squareRoot()
                } else {
                    L[i * p + j] = s / L[j * p + j]
                }
            }
        }
        var z = [Double](repeating: 0, count: p)
        for i in 0..<p {
            var s = c[i]
            for k in 0..<i { s -= L[i * p + k] * z[k] }
            z[i] = s / L[i * p + i]
        }
        var x = [Double](repeating: 0, count: p)
        for i in stride(from: p - 1, through: 0, by: -1) {
            var s = z[i]
            for k in (i + 1)..<p { s -= L[k * p + i] * x[k] }
            x[i] = s / L[i * p + i]
        }
        return x
    }
}
