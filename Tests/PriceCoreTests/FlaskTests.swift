import XCTest
@testable import PriceCore

/// 플라스크·호신부: 읽기, 칸(저장·호환), 비교, 옵션 최고 값, 많이 쓴 종류
/// 영어 샘플은 실제 복사 형식에 맞춰 지은 것, 한국어 샘플은 poe2db 한국어 쪽에 실린 게임 문구로 지은 것이다(실제 복사본 아님).
final class FlaskTests: XCTestCase {
    func fixture(_ name: String) throws -> String {
        try String(contentsOf: GearTests.fixtures.appendingPathComponent(name + ".txt"), encoding: .utf8)
    }

    func tempGear() -> URL {
        FileManager.default.temporaryDirectory.appendingPathComponent("flask-\(UUID().uuidString)/my-gear.json")
    }

    func pricer(_ url: URL? = nil) -> Pricer {
        Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig(), gearFile: url)
    }

    func item(_ name: String) throws -> ParsedItem { try pricer().parse(try fixture(name)) }

    // MARK: - 읽기

    func testReadsFlaskPropertiesInBothLanguages() throws {
        var i = try item("ko_life_flask_magic_advanced")
        XCTAssertEqual(GearSlot.of(i), .lifeFlask)
        XCTAssertEqual(i.baseInfo?.ref, "Ultimate Life Flask")
        XCTAssertEqual(i.quality, 20)
        XCTAssertEqual(i.flask, FlaskProps(life: 1104, seconds: 3, chargesUsed: 7, chargesMax: 75))
        XCTAssertEqual(i.mods.map(\.tier), [1, 4])
        XCTAssertEqual(i.mods.map(\.value), [29, -22])

        i = try item("ko_mana_flask_normal")
        XCTAssertEqual(GearSlot.of(i), .manaFlask)
        XCTAssertEqual(i.flask, FlaskProps(mana: 310, seconds: 3, chargesUsed: 10, chargesMax: 75))

        // 천 단위 쉼표
        i = try item("en_life_flask_magic_advanced")
        XCTAssertEqual(GearSlot.of(i), .lifeFlask)
        XCTAssertEqual(i.flask, FlaskProps(life: 1642, seconds: 4, chargesUsed: 10, chargesMax: 75))
        // 고유 마나 플라스크: "every 2 Seconds"
        i = try item("en_mana_flask_unique_advanced")
        XCTAssertEqual(GearSlot.of(i), .manaFlask)
        XCTAssertEqual(i.info?.ref, "Lavianga's Spirits")
        XCTAssertEqual(i.flask, FlaskProps(mana: 46, seconds: 2, repeats: true, chargesUsed: 10, chargesMax: 75))
    }

    func testReadsCharmPropertiesInBothLanguages() throws {
        var i = try item("ko_charm_magic_advanced")
        XCTAssertEqual(GearSlot.of(i), .charm1)
        XCTAssertEqual(i.baseInfo?.ref, "Thawing Charm")
        XCTAssertEqual(i.flask, FlaskProps(seconds: 3.69, chargesUsed: 29, chargesMax: 40, effects: ["동결에 면역"]))
        XCTAssertEqual(i.mods.first?.type, .implicit)
        XCTAssertEqual(i.mods.first?.statRef, "Used when you become Frozen")

        // 쉼표를 소수점으로 쓰는 지역 설정, 속성 칸의 저항은 옵션(늘 받는 저항)이 아님
        i = try item("en_charm_magic")
        XCTAssertEqual(i.flask, FlaskProps(seconds: 5.54, chargesUsed: 20, chargesMax: 66, effects: ["+25% to Cold Resistance"]))
        XCTAssertTrue(i.isCorrupted)
        // 퀄리티 줄이 없으면 이 칸을 건너뛸 다른 까닭이 없다
        let plain = try pricer().parse(try fixture("en_charm_magic").replacingOccurrences(of: "Quality: +5% (augmented)\n", with: ""))
        XCTAssertEqual(plain.flask, i.flask)
        XCTAssertEqual(plain.mods.map(\.statRef), ["Used when you take Cold damage from a Hit", "#% increased Duration", "#% increased maximum Charges"])
        i = try item("en_charm_normal")
        XCTAssertEqual(i.baseInfo?.ref, "Stone Charm")
        XCTAssertEqual(i.quality, 12)
        XCTAssertEqual(i.flask?.seconds, 3.36)

        // 사전에 없는 새 호신부도 종류 줄로 알아본다
        i = try item("ko_charm_new_base")
        XCTAssertNil(i.baseInfo)
        XCTAssertEqual(GearSlot.of(i), .charm1)
        XCTAssertEqual(pricer().flaskGuide.baseRef(i), "Cleansing Charm")
    }

    /// 사전에 없는 옵션 줄은 말없이 빠지지 않고 원문 그대로 남는다. 설명 글은 옵션이 아니다.
    func testUnknownOptionLineIsKept() throws {
        let p = pricer()
        let text = try fixture("ko_life_flask_magic_advanced").replacingOccurrences(of: "회복량의 29(28-30)%를 즉시 회복", with: "처음 보는 옵션 12(10-15)% 증가")
        let i = try p.parse(text)
        XCTAssertEqual(i.flask?.unreadOptions, ["처음 보는 옵션 12% 증가"])
        XCTAssertTrue(p.flaskGuide.options(i).map(\.detail).contains("처음 보는 옵션 12% 증가"))
        XCTAssertEqual(try item("en_charm_magic").flask?.unreadOptions, [])
    }

    // MARK: - 데이터 파일

    /// 옵션 표의 모든 옵션·종류 이름이 두 언어 사전과 맞고, 많이 쓴 종류의 이름·바탕도 사전과 같다
    func testDataFilesMatchDictionaries() throws {
        let g = FlaskGuide(directory: ParserTests.dataDir)
        let t = try XCTUnwrap(g.table), u = try XCTUnwrap(g.usage)
        XCTAssertEqual(t.options.mapValues(\.count), ["lifeFlask": 12, "manaFlask": 12, "charm": 9])
        for s in t.options.values.flatMap({ $0 }).flatMap(\.stats) {
            for d in [ParserTests.ko, ParserTests.en] { XCTAssertNotNil(d.statIndex(ref: s.ref), s.ref) }
            XCTAssertEqual(s.label.contains("#"), s.best != nil, s.label)
        }
        // 사전에 아직 없는 바탕 템은 이 둘뿐이다
        XCTAssertEqual(t.bases.filter { ParserTests.ko.items(ref: $0.ref).first?.name != $0.name }.map(\.ref), ["Anemic Flask", "Cleansing Charm"])
        XCTAssertTrue(t.bases.filter { $0.slot == "charm" }.allSatisfy { $0.short != nil && $0.when != nil })
        XCTAssertEqual(u.checked, "2026-12-17")
        XCTAssertEqual([u.minLevel, u.sample], [95, 268])
        for (slot, uses) in u.uses {
            XCTAssertEqual(uses.map(\.count), uses.map(\.count).sorted(by: >), slot)
            for use in uses {
                let info = try XCTUnwrap(ParserTests.ko.items(ref: use.ref).first, use.ref)
                XCTAssertEqual(info.name, use.name)
                XCTAssertEqual(info.uniqueBase ?? info.ref, use.base)
            }
        }
        XCTAssertEqual(u.uses["charm"]?.count, 8)
    }

    /// 지금 값 / 최고 값: 등급을 알면 등급으로, 모르면 값으로 최고인지 본다. 감소형은 음수로.
    func testOptionShowsNowAndBest() throws {
        let g = pricer().flaskGuide
        func d(_ name: String) throws -> [String] { g.options(try item(name)).map(\.detail) }
        XCTAssertEqual(try d("ko_life_flask_magic_advanced"), [
            "회복량의 29% 즉시 회복 (1등급) — 최고 등급(28~30%)",
            "사용당 충전 소모 -22% (4등급) — 최고 1등급은 -30~-32%(아이템 레벨 83부터)"])
        // 두 줄짜리 옵션은 한 줄짜리 "회복량 증가"와 섞지 않는다
        XCTAssertEqual(try d("ko_life_flask_magic"), [
            "회복량 -50%, 전부 즉시 회복 — 등급이 하나뿐인 옵션",
            "얻는 충전량 +44% — 최고 1등급은 +63~70%(아이템 레벨 82부터)"])
        XCTAssertEqual(try d("en_charm_magic"), [
            "지속시간 +32% — 최고 1등급은 +36~40%(아이템 레벨 78부터)", "충전 최대치 +65% — 최고 등급(+63~70%)"])
        XCTAssertEqual(try d("en_life_flask_magic_advanced").last, "1초마다 충전 0.25 (1등급) — 최고 등급(0.25)")
        // 고유템은 마법 옵션 표가 아니라 그 고유의 범위
        XCTAssertEqual(try d("en_mana_flask_unique_advanced"), [
            "This Flask cannot be Used but applies its Effect constantly", "회복량 -75% — 이 고유의 범위 -70~-80%"])
        // 발동 조건은 옵션이 아니다
        XCTAssertEqual(try d("en_charm_normal"), [])
    }

    // MARK: - 비교

    func testLifeFlaskComparesOnlyWithLifeFlask() throws {
        let p = pricer()
        let cand = try item("ko_life_flask_magic_advanced")
        // 내 장비를 하나도 기억하지 않았으면 비교 줄이 없다(많이 쓴 종류는 상세에 보인다)
        XCTAssertEqual(p.flaskResult(cand)?.lines, [])
        XCTAssertNotNil(p.flaskResult(cand)?.popular)
        // 마나 플라스크만 기억: 생명력과 견주지 않는다
        XCTAssertEqual(try p.rememberGear(try fixture("ko_mana_flask_normal"))?.slot, .manaFlask)
        XCTAssertEqual(p.flaskResult(cand)?.lines, ["내 장비: 생명력 플라스크 기억 전 — 장착한 템 위에서 '내 장비로 기억'"])
        XCTAssertEqual(try p.rememberGear(try fixture("ko_life_flask_magic"))?.slot, .lifeFlask)
        XCTAssertEqual(p.flaskResult(cand)?.lines, [
            "내 장비 대비: 회복량 355(5초)→1104(3초) · 사용당 충전 10→7 · 퀄리티 0→20%",
            "이 템만 있는 옵션: 회복량의 29% 즉시 회복",
            "내 것만 있는 옵션: 회복량 -50%, 전부 즉시 회복, 얻는 충전량 +44%"])
        // 같은 템이면 차이 없음
        XCTAssertEqual(p.flaskResult(try item("ko_life_flask_magic"))?.lines, ["내 장비 대비: 차이 없음"])
        // 되풀이하는 고유 마나 플라스크는 회복량끼리 견주지 않고 둘 다 적는다
        XCTAssertEqual(p.flaskResult(try item("en_mana_flask_unique_advanced"))?.lines.first,
                       "내 장비 대비: 회복량 310(3초)→46(2초마다)")
    }

    /// 회복 줄의 문구가 짐작과 달라 못 읽으면 "차이 없음"이라고 하지 않는다
    func testUnreadRecoveryLineIsNotCalledSame() throws {
        let p = pricer()
        let mine = try fixture("ko_life_flask_magic_advanced")
        _ = try p.rememberGear(mine)
        let other = mine.replacingOccurrences(of: "3초 동안 1104 (augmented) 생명력 회복", with: "5초 동안 생명력 355 (augmented) 회복")
        XCTAssertNotEqual(p.flaskResult(try p.parse(other))?.lines, ["내 장비 대비: 차이 없음"])
        // 무엇을 못 읽었는지 원문과 함께 보인다. 읽은 수치의 차이는 그대로
        XCTAssertEqual(p.flaskResult(try p.parse(other))?.lines, ["내 장비 대비: 읽은 수치는 같음", "읽지 못함: 이 템의 회복 줄「5초 동안 생명력 355 회복」"])
        let more = other.replacingOccurrences(of: "중 7 (augmented) 소모", with: "중 10 소모")
        XCTAssertEqual(p.flaskResult(try p.parse(more))?.lines.first, "내 장비 대비: 사용당 충전 7→10")
        // 내 것을 못 읽었을 때, 내 장비 화면
        _ = try p.rememberGear(other)
        XCTAssertEqual(p.flaskResult(try p.parse(mine))?.lines.last, "읽지 못함: 내 것의 회복 줄「5초 동안 생명력 355 회복」")
        XCTAssertEqual(p.gearSheet().groups[1].rows[0].lines.first, "사용당 충전 7(최대 75) · 퀄리티 20% · 회복 줄을 읽지 못함 · 5초 동안 생명력 355 회복")
        // 같은 글이어도 못 읽은 줄이 있으면 같다고 하지 않는다
        XCTAssertEqual(p.flaskResult(try p.parse(other))?.lines.count, 2)
        // 세 줄을 모두 못 읽음
        let none = mine.replacingOccurrences(of: "3초 동안 1104 (augmented) 생명력 회복\n사용 시 충전 75 중 7 (augmented) 소모\n현재 충전량: 75", with: "모르는 줄")
        XCTAssertEqual(p.flaskResult(try p.parse(none))?.lines.first, "내 장비 대비: 수치를 견줄 수 없음")
    }

    /// 호신부의 지속·충전 줄, 옵션 줄도 못 읽으면 같다고 하지 않는다. 뜻을 모르는 속성 줄은 글이 다르면 다르다고 한다
    func testUnreadCharmLinesAndOptionsAreNamed() throws {
        let p = pricer()
        let mine = try fixture("ko_charm_unique")
        _ = try p.rememberGear(mine, slot: .charm1)
        func lines(_ a: String, _ b: String) throws -> [String] { p.flaskResult(try p.parse(mine.replacingOccurrences(of: a, with: b)))?.lines ?? [] }
        XCTAssertEqual(try lines("3초 지속", "지속 5초"), ["내 해동 호신부(1번) 대비: 읽은 수치는 같음", "읽지 못함: 이 템의 지속 줄「지속 5초 / 동결에 면역」"])
        XCTAssertEqual(try lines("사용 시 충전 40 중 40 소모", "충전 40/40 사용").last, "읽지 못함: 이 템의 충전 줄「충전 40/40 사용 / 동결에 면역」")
        XCTAssertEqual(try lines("동결에 면역", "냉각에 면역"), ["내 해동 호신부(1번) 대비: 그 밖의 속성 「동결에 면역」→「냉각에 면역」"])
        // 옵션을 하나도 못 읽으면 "내 것만 있는 옵션"이라고 하지 않는다
        XCTAssertEqual(try lines("적 처치 시 22%의 확률로 충전 획득\n사용 시 에너지 보호막 재충전 시작", "모르는 옵션"),
                       ["내 해동 호신부(1번) 대비: 읽은 수치는 같음", "읽지 못함: 이 템의 옵션 줄"])
        XCTAssertEqual(try lines("현재 충전량: 0", "현재 충전량: 33"), ["내 해동 호신부(1번) 대비: 차이 없음"])
        // 일반 등급은 옵션이 없는 것이 맞다
        _ = try p.rememberGear(try fixture("en_charm_normal"), slot: .charm2)
        XCTAssertEqual(p.flaskResult(try item("en_charm_normal"))?.lines, ["내 돌 호신부(2번) 대비: 차이 없음"])
    }

    func testCharmComparesSameKindOtherwiseShowsJobs() throws {
        let p = pricer()
        XCTAssertEqual(try p.rememberGear(try fixture("ko_charm_unique"), slot: .charm1)?.slot, .charm1)
        XCTAssertEqual(try p.rememberGear(try fixture("en_charm_normal"), slot: .charm2)?.slot, .charm2)
        // 같은 해동(고유 ↔ 마법): 수치와 옵션 차이
        XCTAssertEqual(p.flaskResult(try item("ko_charm_magic_advanced"))?.lines, [
            "내 해동 호신부(1번) 대비: 지속시간 3→3.69초 · 사용당 충전 40→29",
            "내 것만 있는 옵션: 처치 시 22%로 충전 획득, 사용 시 에너지 보호막 재충전 시작"])
        // 다른 종류: 하는 일만. 사전에 없는 새 호신부도 된다
        XCTAssertEqual(p.flaskResult(try item("ko_charm_new_base"))?.lines, [
            "내 호신부와 하는 일이 다름 — 이 템: 정화(저주받을 때)",
            "내 것: 태동하는 희망·해동(동결될 때) · 돌(기절할 때)"])
        // 어느 줄에도 낫다·별로가 없다
        for n in ["ko_charm_magic_advanced", "ko_charm_new_base", "en_charm_magic", "en_charm_normal"] {
            let r = try XCTUnwrap(p.flaskResult(try item(n)))
            for w in ["추천", "별로", "비슷", "점"] { XCTAssertFalse(r.lines.joined().contains(w), r.lines.joined()) }
            XCTAssertNil(p.gearResult(try item(n)), "점수 비교에는 들어가지 않음")
        }
    }

    /// 같은 옵션의 값이 다르면 한 번에, 미확인이면 옵션을 안다고 하지 않는다
    func testOptionValueChangeAndUnidentified() throws {
        let p = pricer()
        let text = try fixture("ko_life_flask_magic")
        _ = try p.rememberGear(text)
        XCTAssertEqual(p.flaskResult(try p.parse(text.replacingOccurrences(of: "충전량 44% 증가", with: "충전량 66% 증가")))?.lines,
                       ["내 장비 대비: 수치는 같음", "옵션: 얻는 충전량 +44%→+66%"])
        let un = text.replacingOccurrences(of: "회복량 50% 감소\n즉시 회복\n충전량 44% 증가", with: "미확인")
        XCTAssertEqual(p.flaskResult(try p.parse(un))?.lines.last, "옵션: 미확인이라 비교 못 함")
    }

    func testPopularKindsAndWhatIsMissing() throws {
        let p = pricer()
        _ = try p.rememberGear(try fixture("ko_charm_unique"), slot: .charm1)
        let c = try XCTUnwrap(p.flaskResult(try item("en_charm_normal"))?.popular)
        XCTAssertEqual(c.title, "상위권이 많이 쓴 호신부 — 젬링 95레벨 이상 268명이 낀 개수")
        // 고유 태동하는 희망을 끼면 해동도 있는 것(하는 일이 같다)
        XCTAssertEqual(c.kinds, "해동 199 ✓ · 은 106 · 소화 81 · 돌 81 ◀이 템 · 황금 71 · 태동하는 희망(해동) 46 ✓ · 도끼의 추락(은) 45 · 유토피아를 위해(돌) 36")
        XCTAssertEqual(c.missing, "내게 없는 종류: 은 · 소화 · 돌 · 황금 (낄 수 있는 칸은 허리띠에 따라 1~3개)")
        XCTAssertTrue(c.source.hasPrefix("poe.ninja 2026-12-17, 젬링 군단병"))
        // 마법 해동만 있으면 고유 태동하는 희망은 있는 것으로 치지 않는다
        let m = pricer()
        _ = try m.rememberGear(try fixture("ko_charm_magic_advanced"), slot: .charm1)
        let k = try XCTUnwrap(m.flaskResult(try item("en_charm_normal"))?.popular?.kinds)
        XCTAssertTrue(k.contains("해동 199 ✓") && k.contains("태동하는 희망(해동) 46 ·"), k)

        _ = try p.rememberGear(try fixture("ko_life_flask_magic"))
        let f = try XCTUnwrap(p.flaskResult(try item("ko_life_flask_magic_advanced"))?.popular)
        XCTAssertEqual(f.kinds, "극한의 생명력 플라스크 259 ◀이 템")
        XCTAssertEqual(f.missing, "내 것은 위 종류가 아님: 가르강튀아 생명력 플라스크")
        XCTAssertEqual(p.flaskResult(try item("ko_mana_flask_normal"))?.popular?.missing, "내 마나 플라스크: 기억 전")
    }

    func testGearSheetListsEverySlotWithOptions() throws {
        let p = pricer()
        _ = try p.rememberGear(try fixture("ko_magic_boots"))
        _ = try p.rememberGear(try fixture("ko_life_flask_magic_advanced"))
        _ = try p.rememberGear(try fixture("en_charm_magic"), slot: .charm2)
        let s = p.gearSheet()
        XCTAssertEqual(s.groups.flatMap(\.rows).map(\.label), GearSlot.allCases.map(\.label), "모든 칸이 한 번씩")
        XCTAssertNotNil(s.groups[0].rows.first { $0.label == "장화" }?.name)
        XCTAssertEqual(s.groups[1].rows[0].lines.first, "3초 동안 회복량 1104 · 사용당 충전 7(최대 75) · 퀄리티 20%")
        XCTAssertEqual(s.groups[1].popular?.missing, "내 것도 위 종류: 극한의 생명력 플라스크")
        XCTAssertNil(s.groups[2].rows[0].name)
        XCTAssertEqual(s.groups[3].rows[1].lines.first, "냉기 명중 피해를 받을 때 사용 · 5.54초 지속 · 사용당 충전 20(최대 66) · 퀄리티 5% · +25% to Cold Resistance")
        XCTAssertEqual(s.groups[3].popular?.kinds.contains("◀"), false)
    }

    /// 데이터 파일이 없어도(설치가 덜 됨) 비교는 원문으로 된다
    func testWorksWithoutDataFiles() throws {
        let g = FlaskGuide(directory: URL(fileURLWithPath: "/nonexistent"))
        let r = FlaskCompare.compare(try item("ko_charm_magic_advanced"), gear: [.charm1: try item("ko_charm_unique")], guide: g)
        XCTAssertEqual(r?.lines.first?.hasPrefix("내 호신부(1번) 대비: 지속시간 3→3.69초"), true, "\(r?.lines ?? [])")
        XCTAssertNil(r?.popular)
    }

    /// 거래소 대기 중에도 비교가 보인다. 호신부의 저항은 장비 저항 합계에 세지 않는다.
    func testWaitingShowsFlaskAndCharmResistanceIsNotCounted() throws {
        let p = pricer()
        _ = try p.rememberGear(try fixture("en_charm_magic"), slot: .charm1)
        let w = p.waiting(for: PriceError.rateLimited(seconds: 5), item: try item("en_charm_normal"))
        XCTAssertEqual(w?.flask?.lines.count, 2)
        XCTAssertNil(w?.gear)
        XCTAssertTrue(p.gearResistTotals().isEmpty)
    }

    // MARK: - 칸 고르기와 저장

    func testCharmSlotChoice() throws {
        let p = pricer()
        let thaw = try fixture("ko_charm_unique"), stone = try fixture("en_charm_normal")
        XCTAssertEqual(try p.gearSlotChoices(thaw)?.slots, GearSlot.charms, "비어 있어도 묻는다(무기와 같음)")
        XCTAssertEqual(try p.rememberGear(thaw, slot: .charm2)?.slot, .charm2)
        // 충전을 써서 "현재 충전량"만 달라진 같은 호신부는 묻지 않고 그 칸
        let used = thaw.replacingOccurrences(of: "현재 충전량: 0", with: "현재 충전량: 25")
        XCTAssertNil(try p.gearSlotChoices(used))
        XCTAssertEqual(try p.rememberGear(used)?.slot, .charm2)
        XCTAssertEqual(p.myGear.entries.count, 1)
        XCTAssertEqual(try p.gearSlotChoices(stone)?.slots, GearSlot.charms)
        // 안 고르고 부르면 빈 칸부터, 다 찼으면 오래된 칸
        XCTAssertEqual(try p.rememberGear(stone)?.slot, .charm1)
        XCTAssertEqual(try p.rememberGear(try fixture("en_charm_magic"))?.slot, .charm3)
        XCTAssertEqual(try p.rememberGear(try fixture("ko_charm_new_base"))?.slot, .charm2)
        // 플라스크는 칸이 하나라 묻지 않고 바꾼다. 무기는 예전처럼 1번·2번만
        XCTAssertNil(try p.gearSlotChoices(try fixture("ko_life_flask_magic")))
        XCTAssertEqual(try p.gearSlotChoices(try fixture("ko_rare_crossbow"))?.slots, [.weapon, .weapon2])
        XCTAssertNil(try p.gearSlotChoices(try fixture("ko_magic_boots")))
    }

    /// 플라스크·호신부 칸이 없던 예전 파일: 11칸을 그대로 읽고, 플라스크를 기억해도 예전 파일은 한 글자도 바뀌지 않는다
    func testOldFileLoadsAndIsNotRewrittenByFlasks() throws {
        let url = tempGear()
        let names = ["amulet", "belt", "body", "boots", "gloves", "helmet", "offhand", "ring1", "ring2", "weapon", "weapon2"]
        try writeOldFile(url, names)
        let before = try Data(contentsOf: url)
        let p = pricer(url)
        XCTAssertEqual(p.myGear.entries.count, 11)
        _ = try p.rememberGear(try fixture("ko_life_flask_magic"))
        _ = try p.rememberGear(try fixture("ko_charm_unique"), slot: .charm3)
        XCTAssertEqual(try Data(contentsOf: url), before)
        // 다시 열면 둘 다 있다
        let again = MyGear(fileURL: url)
        XCTAssertEqual(again.entries.count, 13)
        for n in names { XCTAssertEqual(again.entries[GearSlot(rawValue: n)!]?.text, "\(n)-text") }
        XCTAssertEqual(again.entries[.charm3]?.text, try fixture("ko_charm_unique"))
        // 장비를 바꿔 기억해도 플라스크 파일은 그대로
        let flasks = try Data(contentsOf: try XCTUnwrap(again.flaskFileURL))
        _ = try p.rememberGear(try fixture("ko_magic_boots"))
        XCTAssertEqual(try Data(contentsOf: try XCTUnwrap(again.flaskFileURL)), flasks)
    }

    /// 예전 앱이 새 파일을 만남: 예전 앱은 my-gear.json 을 자기가 아는 11칸만으로 다시 쓴다. 그래도 플라스크·호신부는 남는다
    func testOldAppRewritingGearFileKeepsFlasks() throws {
        let url = tempGear()
        let p = pricer(url)
        _ = try p.rememberGear(try fixture("ko_magic_boots"))
        _ = try p.rememberGear(try fixture("ko_mana_flask_normal"))
        _ = try p.rememberGear(try fixture("en_charm_normal"), slot: .charm1)
        // my-gear.json 에는 예전 앱이 모르는 칸이 하나도 없다
        struct Old: Decodable { struct E: Decodable { let text: String }; let version: Int; let slots: [String: E] }
        let old = try JSONDecoder().decode(Old.self, from: Data(contentsOf: url))
        XCTAssertEqual(Array(old.slots.keys), ["boots"])
        XCTAssertEqual(old.version, 1)
        // 예전 앱이 투구를 더해 다시 씀
        try writeOldFile(url, ["boots", "helmet"])
        let after = MyGear(fileURL: url)
        XCTAssertEqual(Set(after.entries.keys), [.boots, .helmet, .manaFlask, .charm1])
        // 지우기는 두 파일 모두
        after.clear()
        for u in [after.fileURL, after.flaskFileURL] { XCTAssertFalse(FileManager.default.fileExists(atPath: u!.path)) }
    }

    /// 더 새로운 앱이 쓴 모르는 칸은 다시 쓸 때도 남긴다
    func testUnknownSlotsSurviveRewrite() throws {
        let url = tempGear()
        try writeOldFile(url, ["boots", "relic9"])
        let p = pricer(url)
        XCTAssertEqual(Array(p.myGear.entries.keys), [.boots])
        _ = try p.rememberGear(try fixture("ko_magic_boots"))
        let raw = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? [String: Any])
        let slots = try XCTUnwrap(raw["slots"] as? [String: [String: String]])
        XCTAssertEqual(Set(slots.keys), ["boots", "relic9"])
        XCTAssertEqual(slots["relic9"]?["text"], "relic9-text")
        XCTAssertEqual(slots["relic9"]?["savedAt"], "2026-12-16T14:48:21Z")
    }

    private func writeOldFile(_ url: URL, _ names: [String]) throws {
        let slots = names.map { "    \"\($0)\" : {\n      \"savedAt\" : \"2026-12-16T14:48:21Z\",\n      \"text\" : \"\($0)-text\"\n    }" }
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try ("{\n  \"slots\" : {\n" + slots.joined(separator: ",\n") + "\n  },\n  \"version\" : 1\n}").write(to: url, atomically: true, encoding: .utf8)
    }
}
