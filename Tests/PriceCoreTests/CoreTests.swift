import XCTest
@testable import PriceCore

final class CoreTests: XCTestCase {
    func testRateLimiterFollowsHeaders() async throws {
        let rl = RateLimiter()
        let t0 = Date(timeIntervalSince1970: 1_000_000)
        await rl.update("search", headers: [
            "X-Rate-Limit-Rules": "Ip",
            "X-Rate-Limit-Ip": "2:10:60,15:60:300",
            "X-Rate-Limit-Ip-State": "1:10:0,1:60:0",
        ], now: t0)
        let rules = await rl.currentRules("search")
        XCTAssertEqual(rules.first, RateLimiter.Rule(max: 2, period: 10, penalty: 60))
        // 서버가 1회 셌으니 한 번 더는 바로
        let w1 = try await rl.reserve("search", maxWait: 3, now: t0)
        XCTAssertEqual(w1, 0)
        // 세 번째는 10초(+여유 1초) 창이 지나야 → maxWait 3초면 바로 실패
        do {
            _ = try await rl.reserve("search", maxWait: 3, now: t0)
            XCTFail("기다려야 함")
        } catch let PriceError.rateLimited(seconds) {
            XCTAssertEqual(seconds, 11)
        }
        // 기다릴 수 있으면 기다릴 시간을 돌려준다
        let w2 = try await rl.reserve("search", maxWait: 20, now: t0)
        XCTAssertEqual(w2, 11, accuracy: 0.01)
    }

    /// 서버가 알려 준 긴 창(6시간) 횟수는 짧은 창(10초)을 막지 않아야 한다
    func testRateLimiterLongWindowStateDoesNotBlockShortWindow() async throws {
        let rl = RateLimiter()
        let t0 = Date(timeIntervalSince1970: 2_000_000)
        await rl.update("search", headers: [
            "X-Rate-Limit-Rules": "Ip",
            "X-Rate-Limit-Ip": "5:10:60,15:60:300,30:300:1800,600:21600:3600",
            "X-Rate-Limit-Ip-State": "1:10:0,3:60:0,10:300:0,80:21600:0",
        ], now: t0)
        let w = try await rl.reserve("search", maxWait: 3, now: t0)
        XCTAssertEqual(w, 0)
        // 가장 빠듯한 창은 10초(서버 1 + 방금 1 = 5회 중 2회 → 3회 남음). 6시간 80회는 짧은 창에 섞이지 않는다
        let h = rl.view.get.headroom(now: t0)
        XCTAssertEqual(h, [RateLimiter.Headroom(kind: "search", left: 3, max: 5, period: 10, blockedFor: nil)])
    }

    func testBackgroundUsesAtMostAThirdOfEachWindow() async throws {
        let rl = RateLimiter()
        let t0 = Date(timeIntervalSince1970: 3_000_000)
        let rules = "5:10:60,15:60:300,30:300:1800"
        func state(_ s: String, _ t: Date) async {
            await rl.update("search", headers: ["X-Rate-Limit-Rules": "Ip", "X-Rate-Limit-Ip": rules, "X-Rate-Limit-Ip-State": s], now: t)
        }
        await state("0:10:0,0:60:0,0:300:0", t0)
        var ok = await rl.allowsBackground("search", now: t0)
        XCTAssertTrue(ok)
        // 10초 창 5회의 1/3 = 1.67 → 이미 1회 쓰였으면 배경은 안 보냄
        _ = try await rl.reserve("search", maxWait: 0, now: t0)
        ok = await rl.allowsBackground("search", now: t0)
        XCTAssertFalse(ok)
        // 10초 창이 지나면 다시 됨(60초 창 15회의 1/3 = 5회 중 1회)
        ok = await rl.allowsBackground("search", now: t0.addingTimeInterval(12))
        XCTAssertTrue(ok)
        // 사용자·다른 도구가 60초 창에 5회를 썼으면(서버 상태) 배경은 멈춤
        let t1 = t0.addingTimeInterval(20)
        await state("0:10:0,5:60:0,5:300:0", t1)
        ok = await rl.allowsBackground("search", now: t1)
        XCTAssertFalse(ok)
    }

    func testBlockedStateStopsBackgroundAndShowsCountdown() async throws {
        let rl = RateLimiter()
        let t0 = Date(timeIntervalSince1970: 4_000_000)
        await rl.update("search", headers: ["X-Rate-Limit-Rules": "Ip", "X-Rate-Limit-Ip": "5:10:60,15:60:300",
                                            "X-Rate-Limit-Ip-State": "1:10:0,16:60:300"], now: t0)
        let b = await rl.blockedRemaining(now: t0.addingTimeInterval(10))
        XCTAssertEqual(b ?? 0, 290, accuracy: 0.01)
        // 검색이 막히면 매물 받기 배경 요청도 하지 않는다
        let fetchOK = await rl.allowsBackground("fetch", now: t0.addingTimeInterval(10))
        XCTAssertFalse(fetchOK)
        XCTAssertEqual(rl.view.get.headroom(now: t0.addingTimeInterval(10)).first?.blockedFor ?? 0, 290, accuracy: 0.01)
        // 사용자 조회는 기다리지 않고 남은 초를 바로 받는다(미리보기 카운트다운)
        do { _ = try await rl.reserve("search", maxWait: 3, now: t0.addingTimeInterval(10)); XCTFail("차단 중") }
        catch let PriceError.rateLimited(s) { XCTAssertEqual(s, 290) }
        let after = await rl.blockedRemaining(now: t0.addingTimeInterval(301))
        XCTAssertNil(after)
    }

    // 검증 B1: 짧은 Retry-After 가 상태의 더 긴 차단을 덮지 않는다
    func testPenaltyKeepsLongerBlock() async {
        let rl = RateLimiter()
        let t0 = Date(timeIntervalSince1970: 5_000_000)
        await rl.update("search", headers: ["X-Rate-Limit-Rules": "Ip", "X-Rate-Limit-Ip": "30:300:1800",
                                            "X-Rate-Limit-Ip-State": "31:300:1800"], now: t0)
        await rl.penalize("search", retryAfter: 60, now: t0)
        let b = await rl.blockedRemaining(now: t0)
        XCTAssertEqual(b ?? 0, 1800, accuracy: 0.01)
    }

    // 검증 B2: 여러 창이 함께 막히면 가장 긴 차단
    func testSeveralBlockedWindowsUseLongest() async {
        let rl = RateLimiter()
        let t0 = Date(timeIntervalSince1970: 5_100_000)
        await rl.update("search", headers: ["X-Rate-Limit-Rules": "Ip", "X-Rate-Limit-Ip": "5:10:60,15:60:300",
                                            "X-Rate-Limit-Ip-State": "6:10:1800,16:60:300"], now: t0)
        let b = await rl.blockedRemaining(now: t0)
        XCTAssertEqual(b ?? 0, 1800, accuracy: 0.01)
    }

    // 검증 B3: Account·Ip 두 묶음이면 한 묶음의 긴 창 횟수가 다른 묶음의 짧은 창에 섞이지 않는다
    func testTwoRuleGroupsDoNotMixWindows() async throws {
        let rl = RateLimiter()
        let t0 = Date(timeIntervalSince1970: 5_200_000)
        await rl.update("search", headers: [
            "X-Rate-Limit-Rules": "Account,Ip",
            "X-Rate-Limit-Account": "3:5:60,40:300:600", "X-Rate-Limit-Account-State": "1:5:0,20:300:0",
            "X-Rate-Limit-Ip": "5:10:60,15:60:300", "X-Rate-Limit-Ip-State": "1:10:0,1:60:0",
        ], now: t0)
        let w = try await rl.reserve("search", maxWait: 3, now: t0)
        XCTAssertEqual(w, 0)
    }

    // 검증 B4: 메뉴 여유는 남은 횟수가 가장 적은 창(지금 바로 보낼 수 있는 횟수)
    func testHeadroomShowsFewestLeft() async {
        let rl = RateLimiter()
        let t0 = Date(timeIntervalSince1970: 5_300_000)
        await rl.update("search", headers: ["X-Rate-Limit-Rules": "Ip",
                                            "X-Rate-Limit-Ip": "5:10:60,15:60:300,30:300:1800,600:21600:3600",
                                            "X-Rate-Limit-Ip-State": "2:10:0,4:60:0,25:300:0,550:21600:0"], now: t0)
        let h = rl.view.get.headroom(now: t0).first
        XCTAssertEqual(h?.left, 3)
        XCTAssertEqual(h?.period, 10)
    }

    func testCacheEntryTTL() {
        let c = TTLCache<String, Int>(ttl: 300, maxEntries: 4)
        let t = Date()
        c.set("cheap", 1, ttl: 3600, now: t)
        c.set("normal", 2, now: t)
        XCTAssertEqual(c.get("cheap", now: t.addingTimeInterval(3000)), 1)
        XCTAssertNil(c.get("normal", now: t.addingTimeInterval(301)))
    }

    func testRateLimiterPenalty() async {
        let rl = RateLimiter()
        let now = Date()
        await rl.update("fetch", headers: ["x-rate-limit-rules": "Ip", "x-rate-limit-ip": "5:10:60",
                                           "x-rate-limit-ip-state": "6:10:60"], now: now)
        do { _ = try await rl.reserve("fetch", maxWait: 100, now: now); XCTFail() } catch let PriceError.rateLimited(s) {
            XCTAssertEqual(s, 60)
        } catch { XCTFail("\(error)") }
    }

    func testCacheExpiresAfterTTL() {
        let c = TTLCache<String, Int>(ttl: 300, maxEntries: 2)
        let t = Date()
        c.set("a", 1, now: t)
        XCTAssertEqual(c.get("a", now: t.addingTimeInterval(299)), 1)
        XCTAssertNil(c.get("a", now: t.addingTimeInterval(301)))
        c.set("a", 1, now: t); c.set("b", 2, now: t.addingTimeInterval(1)); c.set("c", 3, now: t.addingTimeInterval(2))
        XCTAssertEqual(c.count, 2)
        XCTAssertNil(c.get("a", now: t.addingTimeInterval(3)), "가장 오래된 것부터 버림")
    }

    func testVerdict() {
        let r = VerdictRule(trashBelowExalted: 2, valuableFromDivine: 1)
        XCTAssertEqual(r.judge(divine: 1.2, exaltedPerDivine: 150), .valuable)
        XCTAssertEqual(r.judge(divine: 0.1, exaltedPerDivine: 150), .sell)   // 15 엑잘
        XCTAssertEqual(r.judge(divine: 0.005, exaltedPerDivine: 150), .trash) // 0.75 엑잘
        XCTAssertEqual(r.judge(divine: nil, exaltedPerDivine: 150), .unknown)
    }

    func testMoneyFormat() {
        XCTAssertEqual(Money.format(divine: 1.43, exaltedPerDivine: 150), "1.4 디바인")
        XCTAssertEqual(Money.format(divine: 0.2, exaltedPerDivine: 150), "30 엑잘")
        XCTAssertEqual(Money.format(divine: 0.01, exaltedPerDivine: 150), "1.5 엑잘")
    }

    func testRelaxDropsWeakestFilter() {
        let plan = SearchPlan(name: nil, type: "x", rarity: nil, status: "securable", corrupted: nil, gemLevelMin: nil,
                              waystoneTierMin: nil, filters: [
                                SearchFilter(id: "a", label: "a", kind: .stat("a"), min: 1, enabled: true, weight: 9),
                                SearchFilter(id: "b", label: "b", kind: .stat("b"), min: 1, enabled: true, weight: 5),
                              ])
        let r = plan.relaxed()
        XCTAssertEqual(r?.filters.filter(\.enabled).map(\.id), ["a"])
        XCTAssertNil(r?.relaxed())
    }

    func testNinjaNameMap() {
        let json: [String: Any] = [
            "items": [["id": "exalted", "name": "Exalted Orb"], ["id": "divine", "name": "Divine Orb"]],
            "lines": [["id": "exalted", "primaryValue": 0.0066]],
        ]
        let m = NinjaClient.nameMap(json)
        XCTAssertEqual(m["Exalted Orb"], 0.0066)
        XCTAssertEqual(m["Divine Orb"], 1)
    }
}
