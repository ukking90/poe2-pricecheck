import XCTest
@testable import PriceCore

/// 과소평가 방지(사용자 원칙 2026-12-15): 싸게 판정할 때만 비대칭으로 조심한다
final class UnderpriceTests: XCTestCase {
    func fixture(_ name: String) throws -> String {
        try String(contentsOf: GearTests.fixtures.appendingPathComponent(name), encoding: .utf8)
    }

    /// advanced: 고급 복사로 받은 템(티어를 앎)
    func crossbow(_ mods: [ParsedMod], rarity: Rarity = .rare, advanced: Bool = true) -> ParsedItem {
        var it = ParsedItem(lang: .en, itemClass: "Crossbows", rarity: rarity, name: "c", baseType: "Bombard Crossbow", info: nil,
                            baseInfo: ItemInfo(name: "Bombard Crossbow", ref: "Bombard Crossbow", ns: .item, category: "Crossbow",
                                               tradeTag: nil, uniqueBase: nil))
        it.mods = mods
        it.isAdvancedCopy = advanced
        return it
    }

    func mod(_ ref: String, _ value: Double, tier: Int?, type: ModType = .explicit) -> ParsedMod {
        ParsedMod(text: ref.replacingOccurrences(of: "#", with: "\(Int(value))"), type: type, statRef: ref, tradeId: nil,
                  value: value, rollMin: nil, rollMax: nil, tier: tier, better: 1, isOption: false)
    }

    /// 버려(0.5엑잘) 판정, 비교 매물 comps 개
    func trashQuote(comps: Int = 5, verdict: Verdict = .trash, divine: Double = 0.005) -> PriceQuote {
        let ls = (0..<comps).map { Listing(id: "l\($0)", amount: 0.5, currency: "exalted", indexed: nil, account: "s",
                                           itemLevel: nil, corrupted: false, mods: [], stock: nil) }
        let prices = Dictionary(uniqueKeysWithValues: ls.map { ($0.id, 0.005) })
        return PriceQuote(source: .trade, divine: divine, minDivine: divine, stackDivine: nil, exaltedPerDivine: 100,
                          verdict: verdict, listings: ls, listingDivine: prices, total: comps, queryId: "q", webURL: nil,
                          plan: nil, note: nil, fetchedAt: Date(), fromCache: false)
    }

    func estimate(high: Double, confidence: FairEstimate.Confidence) -> FairEstimate {
        FairEstimate(divine: 0.006, low: 0.004, high: high, confidence: confidence, confidenceWhy: "", reasons: [],
                     comps: 5, sampleCount: 100, fittedAt: Date(), improvement: 0.1)
    }

    func testCheckLabel() {
        XCTAssertEqual(Verdict.check.label, "확인 필요")
    }

    /// 핵심 옵션(투사체 레벨·생명력 등 중요도 5 이상)이 T1~T2 면 "버려" 대신 "확인 필요"
    func testHighTierKeyOptionTurnsTrashIntoCheck() {
        let rule = VerdictRule()
        var q = trashQuote()
        UnderpriceGuard.apply(&q, item: crossbow([mod("# to Level of all Projectile Skills", 3, tier: 1)]), rule: rule)
        XCTAssertEqual(q.verdict, .check)
        XCTAssertEqual(q.checkReasons, ["핵심 옵션 높은 티어(T1) 1개"])
        // 낮은 티어, 덜 중요한 옵션, 암시 옵션, 고급 복사인데 그 옵션만 티어 줄이 없는 것은 그대로 버려
        for m in [mod("# to Level of all Projectile Skills", 1, tier: 5), mod("# to Accuracy Rating", 300, tier: 1),
                  mod("# to maximum Life", 80, tier: 1, type: .implicit), mod("# to maximum Life", 80, tier: nil)] {
            var t = trashQuote()
            UnderpriceGuard.apply(&t, item: crossbow([m]), rule: rule)
            XCTAssertEqual(t.verdict, .trash, m.text)
            XCTAssertTrue(t.checkReasons.isEmpty)
        }
    }

    /// 비교 매물이 적거나 조건을 풀어 찾은 값이면 확인 필요
    func testFewCompsOrRelaxedSearchTurnsTrashIntoCheck() {
        let item = crossbow([])
        var few = trashQuote(comps: 2)
        UnderpriceGuard.apply(&few, item: item, rule: VerdictRule())
        XCTAssertEqual(few.verdict, .check)
        XCTAssertEqual(few.checkReasons, ["비슷한 매물 2개뿐"])
        var relaxed = trashQuote()
        relaxed.relaxed = true
        UnderpriceGuard.apply(&relaxed, item: item, rule: VerdictRule())
        XCTAssertEqual(relaxed.verdict, .check)
        XCTAssertEqual(relaxed.checkReasons, ["조건 하나 풀어서 찾은 값"])
        var plain = trashQuote()
        UnderpriceGuard.apply(&plain, item: item, rule: VerdictRule())
        XCTAssertEqual(plain.verdict, .trash)
    }

    /// 적정가 범위 위쪽이 "버려" 기준 이상이거나 믿음이 낮으면 확인 필요
    func testFairUpperOrLowConfidenceTurnsTrashIntoCheck() {
        let item = crossbow([])
        var upper = trashQuote()
        upper.fair = .ready(estimate(high: 0.03, confidence: .high)) // 높게는 3엑잘 ≥ 기준 2엑잘
        UnderpriceGuard.apply(&upper, item: item, rule: VerdictRule())
        XCTAssertEqual(upper.verdict, .check)
        XCTAssertEqual(upper.checkReasons, ["적정가 높게는 3.0 엑잘"])
        var low = trashQuote()
        low.fair = .ready(estimate(high: 0.01, confidence: .low))
        UnderpriceGuard.apply(&low, item: item, rule: VerdictRule())
        XCTAssertEqual(low.verdict, .check)
        XCTAssertEqual(low.checkReasons, ["적정가 믿음 낮음"])
        var sure = trashQuote()
        sure.fair = .ready(estimate(high: 0.01, confidence: .medium))
        UnderpriceGuard.apply(&sure, item: item, rule: VerdictRule())
        XCTAssertEqual(sure.verdict, .trash, "위쪽도 기준 아래이고 믿음도 보통이면 버려")
    }

    /// 비대칭: 팔아·비쌈은 건드리지 않는다(과대평가는 상세 실시간에서 바로잡힘)
    func testOnlyTrashIsGuarded() {
        let item = crossbow([mod("# to Level of all Projectile Skills", 3, tier: 1)])
        for v in [Verdict.sell, .valuable, .unknown] {
            var q = trashQuote(comps: 1, verdict: v)
            UnderpriceGuard.apply(&q, item: item, rule: VerdictRule())
            XCTAssertEqual(q.verdict, v)
            XCTAssertTrue(q.checkReasons.isEmpty)
        }
    }

    /// L2: 일반 복사(티어 모름) 희귀템은 "버려" 대신 "확인 필요(티어 모름)". 마법템·미감정 희귀템은 그대로
    func testSimpleCopyRareTurnsTrashIntoCheck() throws {
        var q = trashQuote()
        UnderpriceGuard.apply(&q, item: crossbow([mod("# to maximum Life", 80, tier: nil)], advanced: false), rule: VerdictRule())
        XCTAssertEqual(q.verdict, .check)
        XCTAssertEqual(q.checkReasons, ["티어 모름(고급 복사 아님)"])
        var magic = trashQuote()
        UnderpriceGuard.apply(&magic, item: crossbow([], rarity: .magic, advanced: false), rule: VerdictRule())
        XCTAssertEqual(magic.verdict, .trash)
        var unid = crossbow([], advanced: false)
        unid.isUnidentified = true
        var u = trashQuote()
        UnderpriceGuard.apply(&u, item: unid, rule: VerdictRule())
        XCTAssertEqual(u.verdict, .trash, "미감정은 옵션이 없어 티어와 무관")
        // 실제 텍스트: 일반 복사 석궁은 티어 모름, 고급 복사 장화는 티어를 앎
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig())
        let simple = try p.parse(try fixture("ko_rare_crossbow.txt"))
        let advanced = try p.parse(try fixture("ko_rare_boots_advanced.txt"))
        XCTAssertTrue(UnderpriceGuard.tierUnknown(simple))
        XCTAssertFalse(UnderpriceGuard.tierUnknown(advanced))
    }

    /// L1: 고유템(poe.ninja)이 "변형별 값 차이 큼"·"매물 적음"이면 "버려" 대신 "확인 필요". 메모는 둘 다 보인다
    func testNinjaUniqueDoubtsTurnTrashIntoCheck() throws {
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig())
        let unique = try p.parse(try fixture("ko_unique_focus.txt"))
        XCTAssertEqual(unique.rarity, .unique)
        var q = Pricer.ninjaPriced(value: 0.005, stackSize: nil, doubts: ["변형별 값 차이 큼", "매물 적음(3)"],
                                   exaltedPerDivine: 100, rule: VerdictRule())
        XCTAssertEqual(q.verdict, .trash)
        XCTAssertEqual(q.note, "변형별 값 차이 큼 · 매물 적음(3) — 상세보기로 확인")
        UnderpriceGuard.apply(&q, item: unique, rule: VerdictRule())
        XCTAssertEqual(q.verdict, .check)
        XCTAssertEqual(q.checkReasons, ["변형별 값 차이 큼", "매물 적음(3)"])
        var sure = Pricer.ninjaPriced(value: 0.005, stackSize: nil, doubts: [], exaltedPerDivine: 100, rule: VerdictRule())
        XCTAssertNil(sure.note)
        UnderpriceGuard.apply(&sure, item: unique, rule: VerdictRule())
        XCTAssertEqual(sure.verdict, .trash, "poe.ninja 가 확실하면 버려")
        var sell = Pricer.ninjaPriced(value: 0.5, stackSize: nil, doubts: ["매물 적음(2)"], exaltedPerDivine: 100, rule: VerdictRule())
        UnderpriceGuard.apply(&sell, item: unique, rule: VerdictRule())
        XCTAssertEqual(sell.verdict, .sell, "팔아는 그대로(메모만)")
    }

    /// L3: 캐시 적중 때도 지금 템으로 상향 규칙을 다시 본다(캐시 키에는 티어·복사 방식이 없음)
    func testCacheHitReappliesGuardForThisItem() async throws {
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig(league: "L"))
        let advanced = try p.parse(try fixture("ko_rare_boots_advanced.txt"))
        XCTAssertFalse(UnderpriceGuard.highTierKeys(advanced).isEmpty, "고정 파일: 이동 속도 T2")
        // 일반 복사로 얻은 "버려"(까닭 없음)가 같은 키로 캐시에 있음
        p.previewCache.set(p.previewKey(advanced, p.config), trashQuote())
        let hit = try await p.previewInner(advanced)
        XCTAssertTrue(hit.fromCache)
        XCTAssertEqual(hit.verdict, .check)
        XCTAssertEqual(hit.checkReasons.first, "핵심 옵션 높은 티어(T2) 1개")
        // 여러 번 적용해도 같다(확인 필요 → 되돌려 다시 따짐), 까닭 없는 템이면 버려로
        var q = hit
        UnderpriceGuard.apply(&q, item: advanced, rule: VerdictRule())
        XCTAssertEqual(q.checkReasons, hit.checkReasons)
        UnderpriceGuard.apply(&q, item: crossbow([]), rule: VerdictRule())
        XCTAssertEqual(q.verdict, .trash)
        XCTAssertTrue(q.checkReasons.isEmpty)
    }

    /// 확인 필요면 싼 판매가 추천을 미리보기에서 숨기고 상세에서는 참고용
    func testSaleHiddenOrReferenceOnlyWhenCheck() {
        var q = trashQuote()
        q.sale = SaleAdvice.make(q)
        XCTAssertNotNil(q.previewSale)
        XCTAssertFalse(q.saleIsReferenceOnly)
        q.relaxed = true
        UnderpriceGuard.apply(&q, item: crossbow([]), rule: VerdictRule())
        XCTAssertEqual(q.verdict, .check)
        XCTAssertNil(q.previewSale, "미리보기에는 안 보임")
        XCTAssertTrue(q.saleIsReferenceOnly, "상세에서는 참고용")
        XCTAssertNotNil(q.sale)
    }

    /// 복사 키 기본은 고급 복사. 지금 설정의 옛 기본값(일반 복사)은 한 번만 고급 복사로 옮기고, 그 뒤 고른 값은 유지
    func testCopySettingMigration() {
        XCTAssertEqual(CopySetting.defaultValue, "Ctrl+Alt+C")
        XCTAssertEqual(CopySetting.migrated(stored: "Ctrl+C", done: false), "Ctrl+Alt+C")
        XCTAssertNil(CopySetting.migrated(stored: "Ctrl+Alt+C", done: false))
        XCTAssertNil(CopySetting.migrated(stored: nil, done: false), "저장 안 됨 → 새 기본값(고급)")
        XCTAssertNil(CopySetting.migrated(stored: "Ctrl+C", done: true), "옮긴 뒤 사용자가 고른 일반 복사는 유지")
    }

    /// M1: 미감정 고유는 이름 없이 베이스로 찾아 같은 베이스의 싼 고유와 비교된다 → 후보가 2개 이상이면 늘 "확인 필요"
    /// (고정 파일은 직접 만든 텍스트, 게임 실물 아님)
    func testUnidentifiedUniqueWithManyCandidatesIsCheck() throws {
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig())
        let jewel = try p.parse(try fixture("en_unique_jewel_unidentified.txt"))
        XCTAssertTrue(jewel.isUnidentified)
        XCTAssertEqual(jewel.uniqueCandidates.count, 8, "Diamond 에 붙는 고유 8종")
        XCTAssertTrue(jewel.uniqueCandidates.contains { $0.ref == "Megalomaniac" })
        XCTAssertNil(QueryBuilder.plan(for: jewel).name, "거래소는 이름 없이 베이스로 찾음")
        let rule = VerdictRule()
        // 버려 → 확인 필요, 후보 중 최고가도
        var trash = trashQuote()
        trash.candidateTop = .init(name: "Megalomaniac", divine: 2)
        UnderpriceGuard.apply(&trash, item: jewel, rule: rule)
        XCTAssertEqual(trash.verdict, .check)
        XCTAssertEqual(trash.checkReasons, ["미감정 고유, 후보 8개", "후보 중 최고가 Megalomaniac 2.0 디바인"])
        XCTAssertEqual(trash.checkLine, "싸게 나왔지만 확인: 미감정 고유, 후보 8개 · 후보 중 최고가 Megalomaniac 2.0 디바인")
        // 팔아·?도 확인 필요(값이 이 템 것이 아님), 비쌈은 하한이라 그대로
        for v in [Verdict.sell, .unknown] {
            var q = trashQuote(verdict: v, divine: 0.3)
            UnderpriceGuard.apply(&q, item: jewel, rule: rule)
            XCTAssertEqual(q.verdict, .check, "\(v)")
            XCTAssertEqual(q.checkLine, "확인: 미감정 고유, 후보 8개")
            UnderpriceGuard.apply(&q, item: jewel, rule: rule)
            XCTAssertEqual(q.judged, v, "다시 적용해도 원래 판정을 기억")
            UnderpriceGuard.apply(&q, item: crossbow([]), rule: rule)
            XCTAssertEqual(q.verdict, v, "다른 템으로 다시 따지면 원래 판정으로")
            XCTAssertNil(q.checkLine)
        }
        var valuable = trashQuote(verdict: .valuable, divine: 3)
        UnderpriceGuard.apply(&valuable, item: jewel, rule: rule)
        XCTAssertEqual(valuable.verdict, .valuable)
        // 감정된 고유는 후보를 세지 않는다
        let focus = try p.parse(try fixture("ko_unique_focus.txt"))
        XCTAssertTrue(focus.uniqueCandidates.isEmpty)
    }

    /// N1: 후보를 0~1개로 세면(베이스를 데이터에서 못 찾음·데이터에 없는 새 고유) "버려" 대신 "확인 필요(후보 모름)".
    /// 후보 1개의 "팔아"는 그대로(베이스 검색이 곧 그 고유일 가능성이 큼)
    func testUnidentifiedUniqueWithFewCandidatesIsNotTrash() throws {
        let data = try GameDataStore(directory: ParserTests.dataDir).data(for: .en)
        XCTAssertEqual(data.uniques(onBase: "Diamond").count, 8)
        XCTAssertEqual(data.uniques(onBase: "Aberrant Sledge").count, 1)
        var one = ParsedItem(lang: .en, itemClass: "Two Hand Maces", rarity: .unique, name: "Aberrant Sledge",
                             baseType: "Aberrant Sledge", info: nil, baseInfo: nil)
        one.isUnidentified = true
        one.uniqueCandidates = data.uniques(onBase: "Aberrant Sledge")
        var q = trashQuote()
        UnderpriceGuard.apply(&q, item: one, rule: VerdictRule())
        XCTAssertEqual(q.verdict, .check)
        XCTAssertEqual(q.checkReasons, ["미감정 고유, 후보 모름"])
        var sell = trashQuote(verdict: .sell, divine: 0.3)
        UnderpriceGuard.apply(&sell, item: one, rule: VerdictRule())
        XCTAssertEqual(sell.verdict, .sell)
        // 데이터에 없는 베이스: 파서가 후보 0개로 셈
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig())
        let unknown = try p.parse(try fixture("en_unique_jewel_unidentified.txt").replacingOccurrences(of: "\nDiamond\n", with: "\nNo Such Jewel\n"))
        XCTAssertNil(unknown.baseInfo)
        XCTAssertTrue(unknown.uniqueCandidates.isEmpty)
        var t = trashQuote()
        UnderpriceGuard.apply(&t, item: unknown, rule: VerdictRule())
        XCTAssertEqual(t.verdict, .check)
        XCTAssertEqual(t.checkLine, "싸게 나왔지만 확인: 미감정 고유, 후보 모름")
    }

    /// N2: 미리보기는 후보 최고가(poe.ninja)를 시간 제한까지만 기다리고 판정을 먼저 보인다
    func testCandidateTopWaitsOnlyUntilTimeout() async throws {
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig(league: "L"))
        let jewel = try p.parse(try fixture("en_unique_jewel_unidentified.txt"))
        XCTAssertEqual(Pricer.previewTopTimeout, 3)
        // 느린 poe.ninja: 0.2초 제한이면 기다리지 않고 최고가 없이
        var slow = trashQuote()
        let started = Date()
        await p.noteCandidateTop(&slow, jewel, p.config, timeout: 0.2) {
            try? await Task.sleep(nanoseconds: 3_000_000_000)
            return ("Megalomaniac", 2)
        }
        XCTAssertLessThan(Date().timeIntervalSince(started), 1.5)
        XCTAssertNil(slow.candidateTop)
        UnderpriceGuard.apply(&slow, item: jewel, rule: VerdictRule())
        XCTAssertEqual(slow.verdict, .check, "판정은 최고가 없이도 확인 필요")
        XCTAssertEqual(slow.checkReasons, ["미감정 고유, 후보 8개"])
        // 빠르면 최고가를 붙임
        var fast = trashQuote()
        await p.noteCandidateTop(&fast, jewel, p.config, timeout: 2) { ("Megalomaniac", 2) }
        XCTAssertEqual(fast.candidateTop, .init(name: "Megalomaniac", divine: 2))
        // 캐시 적중 때는 받아 둔 목록만 본다: 받아 둔 게 없으면 요청 없이 바로 nil
        var cached = trashQuote()
        await p.noteCandidateTop(&cached, jewel, p.config, cachedOnly: true)
        XCTAssertNil(cached.candidateTop)
    }

    func testWithinReturnsFirstOfValueOrTimeout() async {
        let v = await Pricer.within(1) { 7 }
        XCTAssertEqual(v, 7)
        let late: Int? = await Pricer.within(0.05) {
            try? await Task.sleep(nanoseconds: 500_000_000)
            return 7
        }
        XCTAssertNil(late)
    }

    /// N3: 젬 미리보기 캐시 키에 레벨·품질
    func testGemPreviewKeyHasLevelAndQuality() {
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig())
        func gem(_ level: Int, _ quality: Int?) -> ParsedItem {
            var it = ParsedItem(lang: .en, itemClass: "Skill Gems", rarity: .gem, name: "Fireball", baseType: nil,
                                info: ItemInfo(name: "Fireball", ref: "Fireball", ns: .gem, category: "Active Skill Gem",
                                               tradeTag: nil, uniqueBase: nil), baseInfo: nil)
            it.gemLevel = level
            it.quality = quality
            return it
        }
        XCTAssertNotEqual(p.previewKey(gem(15, nil), p.config), p.previewKey(gem(20, nil), p.config))
        XCTAssertNotEqual(p.previewKey(gem(20, nil), p.config), p.previewKey(gem(20, 20), p.config))
        XCTAssertEqual(p.previewKey(gem(20, 20), p.config), p.previewKey(gem(20, 20), p.config))
    }

    /// 후보 중 최고가: 후보에 든 이름만, 변형이 여럿이면 가장 높은 줄
    func testTopUniqueAmongCandidates() {
        let map: [String: [NinjaClient.UniqueLine]] = [
            "Megalomaniac": [.init(baseType: "Diamond", corrupted: false, value: 1.5, listings: 40),
                             .init(baseType: "Diamond", corrupted: false, value: 4, listings: 2)],
            "From Nothing": [.init(baseType: "Diamond", corrupted: false, value: 3, listings: 10)],
            "Not A Candidate": [.init(baseType: "Diamond", corrupted: false, value: 99, listings: 10)],
        ]
        let top = NinjaClient.top(in: map, refs: ["From Nothing", "Megalomaniac", "Missing"], baseRef: "Diamond", corrupted: false)
        XCTAssertEqual(top?.ref, "Megalomaniac")
        XCTAssertEqual(top?.value, 4)
        XCTAssertNil(NinjaClient.top(in: map, refs: ["Missing"], baseRef: "Diamond", corrupted: false))
    }

    /// 미가공 젬: 희귀도가 화폐로 와도 레벨을 읽고 레벨별 항목(poe.ninja 이름·교환 태그)으로 찾는다(교차검증 1ea43d0 L1)
    /// (고정 파일은 직접 만든 텍스트, 게임 실물 아님)
    func testUncutGemKeepsLevelEvenWhenRarityIsCurrency() throws {
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig())
        let ko = try p.parse(try fixture("ko_uncut_skill_gem.txt"))
        XCTAssertEqual(ko.rarity, .currency)
        XCTAssertEqual(ko.gemLevel, 20)
        XCTAssertEqual(ko.info?.ref, "Uncut Skill Gem (Level 20)")
        XCTAssertEqual(ko.info?.tradeTag, "uncut-skill-gem-20")
        XCTAssertTrue(p.usesExchange(ko), "레벨별 교환 태그로 거래소 교환")
        XCTAssertEqual(QueryBuilder.plan(for: ko).gemLevelMin, 20)
        let en = try p.parse(try fixture("en_uncut_skill_gem.txt"))
        XCTAssertEqual(en.info?.ref, "Uncut Skill Gem (Level 19)")
        XCTAssertNotEqual(p.previewKey(ko, p.config), p.previewKey(en, p.config), "레벨이 다르면 캐시도 따로")
        // 희귀도 줄이 젬이어도 같게
        let asGem = try p.parse(try fixture("ko_uncut_skill_gem.txt").replacingOccurrences(of: "희귀도: 화폐", with: "희귀도: 젬"))
        XCTAssertEqual(asGem.rarity, .gem)
        XCTAssertEqual(asGem.info?.ref, "Uncut Skill Gem (Level 20)")
        XCTAssertEqual(asGem.gemLevel, 20)
    }

    /// 고급 복사가 게임에 안 들어가 아무것도 복사되지 않으면 복사 키 설정을 알려 준다
    func testNothingCopiedMessageSuggestsCopyKey() {
        XCTAssertEqual(CopySetting.nothingCopiedMessage(mode: "Ctrl+C"), "템을 못 읽었어요 — 템 위에 마우스를 올리고 다시")
        let adv = CopySetting.nothingCopiedMessage(mode: "Ctrl+Alt+C")
        XCTAssertTrue(adv.hasPrefix("템을 못 읽었어요 — 템 위에 마우스를 올리고 다시\n"))
        XCTAssertTrue(adv.contains("템 복사 키를 Ctrl+C 로"))
        XCTAssertTrue(CopySetting.nothingCopiedMessage(mode: "Ctrl+Alt+C", equipped: true).hasPrefix("템을 못 읽었어요 — 장착한 템 위에"))
    }

    /// 미리보기 적정가 줄은 가운데 값과 범위 위쪽을 보인다(아래쪽은 상세에서)
    func testFairPreviewLineShowsUpperEnd() {
        let q = trashQuote()
        let line = q.fairPreviewLine(FairEstimate(divine: 0.5, low: 0.2, high: 1.6, confidence: .medium, confidenceWhy: "",
                                                  reasons: [], comps: 5, sampleCount: 100, fittedAt: Date(), improvement: 0.1))
        XCTAssertEqual(line, "적정가 50 엑잘 · 높게는 1.6 디바인 · 믿음 보통")
        XCTAssertFalse(line.contains("20 엑잘"), "아래쪽은 미리보기에 안 보임")
    }
}
