import XCTest
@testable import PriceCore

final class FairTests: XCTestCase {
    static let fixtures = URL(fileURLWithPath: #filePath).deletingLastPathComponent().appendingPathComponent("Fixtures")

    static func listings(_ name: String) throws -> [Listing] {
        let data = try Data(contentsOf: fixtures.appendingPathComponent(name))
        let json = try JSONSerialization.jsonObject(with: data) as! [String: Any]
        return (json["result"] as! [[String: Any]]).compactMap(TradeClient.listing)
    }

    /// 카카오 거래소 매물 응답(실제 응답에서 판매자 이름만 지움) → 옵션 stat id·값
    func testListingDetailFromKakao() throws {
        let ls = try Self.listings("kakao_fetch_boots.json")
        XCTAssertEqual(ls.count, 5)
        let d = try XCTUnwrap(ls[0].detail)
        XCTAssertEqual(d.evasion, 157)
        XCTAssertEqual(d.energyShield, 60)
        XCTAssertEqual(d.mods.count, 5)
        XCTAssertEqual(d.mods[0].statId, "explicit.stat_53045048")
        XCTAssertEqual(d.mods[0].value, 19)
        // 굴림 범위가 음수면 음수(능력치 요구사항 20% 감소)
        XCTAssertEqual(d.mods[3].value, -20)
        // 글자 숫자 평균은 "1초마다"의 1 이 섞임 → ParsedItem 으로 바꿀 때 매처로 바로잡는다
        let cls = try XCTUnwrap(FairClass.of(category: "Boots"))
        let item = try XCTUnwrap(ParsedItem.from(listing: ls[0], data: ParserTests.ko, cls: cls))
        XCTAssertEqual(item.mods.first { $0.tradeId == d.mods[4].statId }?.value, 1.6)
        XCTAssertEqual(item.mods.first { $0.tradeId == d.mods[3].statId }?.value, -20)
    }

    /// 매물 → ParsedItem → 특징: 스탯 id 로 사전을 찾고, 방어구 지역 옵션은 최종 수치에 들어 있으니 빼고, 저항은 합계로
    func testListingToFeatures() throws {
        let ls = try Self.listings("kakao_fetch_boots.json")
        let cls = try XCTUnwrap(FairClass.of(category: "Boots"))
        let item = try XCTUnwrap(ParsedItem.from(listing: ls[3], data: ParserTests.ko, cls: cls))
        let refs = item.mods.compactMap(\.statRef)
        XCTAssertTrue(refs.contains("#% increased Movement Speed"), "\(refs)")
        XCTAssertTrue(refs.contains("# to maximum Life"), "\(refs)")
        let bag = FairFeatures.bag(item, cls: cls)
        XCTAssertEqual(bag["#% increased Movement Speed"], 15)
        XCTAssertEqual(bag["# to maximum Life"], 71)
        XCTAssertEqual(bag["pseudo:res"], 20)
        XCTAssertEqual(bag["prop:ar"], 116)
        XCTAssertEqual(bag["prop:ev"], 103)
        XCTAssertNil(bag["#% increased Armour and Evasion"], "지역 방어 옵션은 최종 수치에 이미 들어 있음")
        XCTAssertEqual(item.baseInfo?.category, "Boots")

        let bow = try Self.listings("kakao_fetch_crossbow.json")
        let xcls = try XCTUnwrap(FairClass.of(category: "Crossbow"))
        let x = try XCTUnwrap(ParsedItem.from(listing: bow[0], data: ParserTests.ko, cls: xcls))
        let xb = FairFeatures.bag(x, cls: xcls)
        XCTAssertEqual(xb["prop:pdps"], 91)
        XCTAssertEqual(xb["prop:edps"], 69.55)
        XCTAssertNil(xb.keys.first { $0.hasPrefix("Adds # to # ") }, "피해 추가 옵션은 DPS 에 들어 있음")
    }

    func testRidgeRecoversWeights() {
        var rng = SplitMix(seed: 1)
        var X: [[Double]] = [], y: [Double] = []
        for _ in 0..<200 {
            let a = rng.next(), b = rng.next()
            X.append([a, b])
            y.append(1 + 2 * a - b)
        }
        let (w, b) = Ridge.fit(X, y, lambda: 0.001)
        XCTAssertEqual(w[0], 2, accuracy: 0.01)
        XCTAssertEqual(w[1], -1, accuracy: 0.01)
        XCTAssertEqual(b, 1, accuracy: 0.01)
    }

    /// 핵심 옵션 둘이 같이 높을 때 값이 크게 뛰는 시장을 흉내 낸 표본 → 그 둘을 핵심으로 잡고, 지금 방식보다 오차가 작아야 한다
    func testTrainerFindsKeyModsAndCombination() throws {
        let cls = try XCTUnwrap(FairClass.of(category: "Ring"))
        var rng = SplitMix(seed: 7)
        var samples: [FairTrainer.Sample] = []
        for i in 0..<120 {
            let life = 30 + 70 * rng.next(), rarity = 5 + 20 * rng.next(), str = 5 + 25 * rng.next()
            let hasLife = rng.next() < 0.7, hasRarity = rng.next() < 0.6
            var mods: [ParsedMod] = [mod("# to Strength", "explicit.stat_4080418644", str)]
            if hasLife { mods.append(mod("# to maximum Life", "explicit.stat_3299347043", life)) }
            if hasRarity { mods.append(mod("#% increased Rarity of Items found", "explicit.stat_3917489142", rarity)) }
            let l = hasLife ? (life - 30) / 70 : 0, r = hasRarity ? (rarity - 5) / 20 : 0
            let logPrice = -4 + 1.0 * l + 1.0 * r + 3.0 * l * r + 0.3 * (rng.next() - 0.5)
            var item = ParsedItem(lang: .en, itemClass: "Rings", rarity: .rare, name: "r\(i)", baseType: "Ruby Ring",
                                  info: nil, baseInfo: ItemInfo(name: "Ruby Ring", ref: "Ruby Ring", ns: .item, category: "Ring",
                                                                tradeTag: nil, uniqueBase: nil))
            item.mods = mods
            samples.append(.init(id: "s\(i)", item: item, bag: FairFeatures.bag(item, cls: cls), price: exp(logPrice)))
        }
        let r = FairTrainer.fit(samples, cls: cls, league: "Test")
        let m = try XCTUnwrap(r.model, r.reason ?? "")
        let top = m.features.sorted { $0.weight > $1.weight }.prefix(2).map(\.key)
        XCTAssertEqual(Set(top), ["# to maximum Life", "#% increased Rarity of Items found"])
        XCTAssertFalse(m.pairs.isEmpty, "조합 항이 있어야 함")
        XCTAssertLessThan(m.cvError, m.baselineError, "새 방식이 지금 방식보다 오차가 작아야 함")

        // 생명력·희귀도 둘 다 높은 템이 하나만 높은 템보다 훨씬 비싸게
        let both = ["# to maximum Life": 100.0, "#% increased Rarity of Items found": 25.0]
        let one = ["# to maximum Life": 100.0]
        XCTAssertGreaterThan(m.score(both) - m.score(one), log(3))
    }

    func testFairEstimateAdjustsComps() throws {
        let ls = try Self.listings("kakao_fetch_boots.json")
        let cls = try XCTUnwrap(FairClass.of(category: "Boots"))
        // 생명력만 값을 올린다고 배운 모델
        let model = FairModel(tradeCategory: cls.tradeCategory, league: "L", fittedAt: Date(), sampleCount: 100,
                              features: [.init(key: "# to maximum Life", scale: 100, weight: 1.0, mean: 0.3)],
                              pairs: [], highKeys: [], highWeight: 0, highMean: 0, cvError: 0.5, baselineError: 0.8,
                              evaluated: 30, enabled: true)
        var mine = try XCTUnwrap(ParsedItem.from(listing: ls[3], data: ParserTests.ko, cls: cls)) // 생명력 71
        let prices = Dictionary(uniqueKeysWithValues: ls.map { ($0.id, 1.0) })
        let base = try XCTUnwrap(FairEstimator.estimate(item: mine, cls: cls, model: model, listings: ls,
                                                        listingDivine: prices, data: ParserTests.ko))
        mine.mods = mine.mods.filter { $0.statRef != "# to maximum Life" }
        let noLife = try XCTUnwrap(FairEstimator.estimate(item: mine, cls: cls, model: model, listings: ls,
                                                          listingDivine: prices, data: ParserTests.ko))
        XCTAssertGreaterThan(base.divine, noLife.divine)
        XCTAssertEqual(base.reasons.first?.label, "생명력 최대치 +71")
        XCTAssertTrue(noLife.reasons.first?.missing ?? false)
        XCTAssertEqual(base.comps, 5)
    }

    func testLearnerPriorityOrder() async {
        let l = FairLearner(fileURL: nil)
        await l.noteLookup("accessory.ring")
        await l.noteLookup("accessory.ring")
        await l.noteLookup("armour.helmet")
        let order = await l.priorityOrder()
        XCTAssertEqual(Array(order.prefix(4)), ["weapon.crossbow", "accessory.ring", "armour.helmet", "armour.boots"])
        XCTAssertEqual(Set(order).count, FairClass.all.count)
    }

    func testLearnerStopsWhenTradeIsBlocked() async throws {
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig())
        await p.fair.attach(p)
        await p.fair.setPolite(false)
        await p.limiter.update("search", headers: ["X-Rate-Limit-Rules": "Ip", "X-Rate-Limit-Ip": "15:60:300",
                                                   "X-Rate-Limit-Ip-State": "16:60:300"])
        do {
            try await p.fair.waitTurn("fetch")
            XCTFail("차단 중에는 배경 요청을 하지 않아야 함")
        } catch let FairLearner.Paused.blocked(s) {
            XCTAssertEqual(Double(s), 300, accuracy: 1)
        }
        XCTAssertEqual(FairLearner.blockSeconds(FairLearner.Paused.blocked(seconds: 300)), 300)
        XCTAssertEqual(FairLearner.blockSeconds(PriceError.rateLimited(seconds: 12)), 12)
        XCTAssertNil(FairLearner.blockSeconds(PriceError.api("x")))
    }

    private func mod(_ ref: String, _ id: String, _ v: Double) -> ParsedMod {
        ParsedMod(text: ref.replacingOccurrences(of: "#", with: String(Int(v))), type: .explicit, statRef: ref, tradeId: id,
                  value: v, rollMin: nil, rollMax: nil, tier: nil, better: 1, isOption: false)
    }
}

/// 테스트용 고정 난수
struct SplitMix {
    var state: UInt64
    init(seed: UInt64) { state = seed }
    mutating func next() -> Double {
        state &+= 0x9E37_79B9_7F4A_7C15
        var z = state
        z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
        z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
        return Double((z ^ (z >> 31)) >> 11) / Double(1 << 53)
    }
}
