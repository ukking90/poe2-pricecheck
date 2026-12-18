import XCTest
@testable import PriceCore

/// 한국어 샘플은 EE2 의 한국어 데이터(client_strings·stats)로 만든 형식이다(실제 게임 복사본 아님 — 추정 형식).
/// 영어 샘플은 EE2 renderer/specs/Parser/items.ts (MIT) 에서 옮겼다.
final class ParserTests: XCTestCase {
    static let root = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
    static let dataDir = root.appendingPathComponent("../../Resources/data").standardized
    static let ko = try! GameData.load(url: dataDir.appendingPathComponent("ko.tsv"))
    static let en = try! GameData.load(url: dataDir.appendingPathComponent("en.tsv"))

    func fixture(_ name: String) -> String {
        try! String(contentsOf: Self.root.appendingPathComponent("Fixtures/\(name).txt"), encoding: .utf8)
    }

    func parse(_ name: String) throws -> ParsedItem {
        let text = fixture(name)
        let data = ClientStrings.detect(text) == .ko ? Self.ko : Self.en
        return try ItemParser(data: data).parse(text)
    }

    func mod(_ item: ParsedItem, _ ref: String) -> ParsedMod? { item.mods.first { $0.statRef == ref } }

    // MARK: - 한국어

    func testKoreanRareCrossbow() throws {
        let item = try parse("ko_rare_crossbow")
        XCTAssertEqual(item.lang, .ko)
        XCTAssertEqual(item.rarity, .rare)
        XCTAssertEqual(item.name, "재앙 쇠뇌")
        XCTAssertEqual(item.baseType, "포격 석궁")
        XCTAssertEqual(item.baseInfo?.ref, "Bombard Crossbow")
        XCTAssertEqual(item.baseInfo?.category, "Crossbow")
        XCTAssertEqual(item.itemLevel, 64)
        XCTAssertEqual(item.requiredLevel, 45)
        XCTAssertEqual(item.quality, 20)
        XCTAssertEqual(item.weapon.pdps!, (52 + 207) / 2 * 1.65, accuracy: 0.01)
        XCTAssertEqual(item.unknownLines, [])

        let rune = try XCTUnwrap(item.mods.first { $0.type == .rune })
        XCTAssertEqual(rune.tradeId, "rune.stat_1509134228")
        XCTAssertEqual(rune.value, 20)

        XCTAssertEqual(item.mods.first { $0.type == .explicit && $0.statRef == "#% increased Physical Damage" }?.tradeId,
                       "explicit.stat_1509134228")
        XCTAssertEqual(mod(item, "Adds # to # Fire Damage")?.value, 21) // (15+27)/2
        XCTAssertEqual(mod(item, "# to Level of all Projectile Skills")?.value, 2)
        XCTAssertEqual(mod(item, "# to Accuracy Rating")?.value, 120)
        XCTAssertNotNil(mod(item, "#% increased Light Radius"))
    }

    func testKoreanRareCrossbowPlanPicksDpsAndSkillLevel() throws {
        let item = try parse("ko_rare_crossbow")
        let plan = QueryBuilder.plan(for: item)
        let enabled = plan.filters.filter(\.enabled).map(\.id)
        XCTAssertTrue(enabled.contains("equipment_filters.pdps"), "\(enabled)")
        XCTAssertTrue(enabled.contains("explicit.stat_1202301673"), "투사체 스킬 레벨: \(enabled)")
        XCTAssertFalse(enabled.contains("explicit.stat_1509134228"), "물리% 는 DPS 로 대신")
        XCTAssertFalse(plan.filters.contains { $0.label.contains("시야") && $0.enabled })
        XCTAssertEqual(plan.type, "포격 석궁")
        XCTAssertEqual(plan.rarity, "nonunique")

        let body = plan.body()
        let query = try XCTUnwrap(body["query"] as? [String: Any])
        let filters = try XCTUnwrap(query["filters"] as? [String: Any])
        let eq = try XCTUnwrap((filters["equipment_filters"] as? [String: Any])?["filters"] as? [String: Any])
        let pdps = try XCTUnwrap((eq["pdps"] as? [String: Any])?["min"] as? Double)
        XCTAssertEqual(pdps, (item.weapon.pdps! * 0.85).rounded(.down))
    }

    func testKoreanAdvancedBoots() throws {
        let item = try parse("ko_rare_boots_advanced")
        XCTAssertTrue(item.isAdvancedCopy)
        XCTAssertEqual(item.baseInfo?.ref, "Lizardscale Boots")
        XCTAssertEqual(item.armour.evasion, 210)
        let ms = try XCTUnwrap(mod(item, "#% increased Movement Speed"))
        XCTAssertEqual(ms.value, 25)
        XCTAssertEqual(ms.rollMin, 25)
        XCTAssertEqual(ms.rollMax, 29)
        XCTAssertEqual(ms.tier, 2)
        XCTAssertEqual(mod(item, "#% to Fire Resistance")?.value, 28)
        XCTAssertEqual(mod(item, "# to maximum Life")?.value, 65)
        XCTAssertEqual(item.unknownLines, [])

        let plan = QueryBuilder.plan(for: item)
        let enabled = Set(plan.filters.filter(\.enabled).map(\.id))
        XCTAssertEqual(enabled, ["explicit.stat_2250533757", "explicit.stat_3299347043", "equipment_filters.ev",
                                 "pseudo.pseudo_total_elemental_resistance"])
        let res = try XCTUnwrap(plan.filters.first { $0.id == "pseudo.pseudo_total_elemental_resistance" })
        XCTAssertEqual(res.min!, 49 * 0.85, accuracy: 0.001)
    }

    func testKoreanUnique() throws {
        let item = try parse("ko_unique_focus")
        XCTAssertEqual(item.rarity, .unique)
        XCTAssertEqual(item.info?.ref, "The Eternal Spark")
        XCTAssertEqual(item.info?.uniqueBase, "Crystal Focus")
        XCTAssertEqual(item.baseInfo?.ref, "Crystal Focus")
        XCTAssertEqual(mod(item, "#% to Maximum Lightning Resistance")?.value, 5)
        XCTAssertEqual(mod(item, "#% increased Mana Regeneration Rate while stationary")?.value, 40)
        // 맛 글귀는 옵션이 아님
        XCTAssertEqual(item.unknownLines.count, 2)
        let plan = QueryBuilder.plan(for: item)
        XCTAssertEqual(plan.name, "영원한 불꽃")
        XCTAssertEqual(plan.type, "결정 집중구")
        XCTAssertEqual(plan.corrupted, false)
    }

    func testKoreanCurrency() throws {
        let item = try parse("ko_currency_divine")
        XCTAssertEqual(item.rarity, .currency)
        XCTAssertEqual(item.info?.ref, "Divine Orb")
        XCTAssertEqual(item.info?.tradeTag, "divine")
        XCTAssertEqual(item.stackSize, 3)
        XCTAssertTrue(item.mods.isEmpty)
    }

    func testKoreanMagicFindsBaseInName() throws {
        let item = try parse("ko_magic_boots")
        XCTAssertEqual(item.rarity, .magic)
        XCTAssertEqual(item.baseType, "도마뱀비늘 장화")
        XCTAssertEqual(mod(item, "#% increased Movement Speed")?.value, 15)
    }

    // MARK: - 영어

    func testEnglishRareBowAdvanced() throws {
        let item = try parse("en_rare_bow_advanced")
        XCTAssertEqual(item.lang, .en)
        XCTAssertEqual(item.baseInfo?.ref, "Rider Bow")
        XCTAssertEqual(item.itemLevel, 80)
        XCTAssertEqual(item.requiredLevel, 51)
        XCTAssertEqual(item.weapon.elemental.count, 3)
        let light = try XCTUnwrap(mod(item, "Adds # to # Lightning Damage"))
        XCTAssertEqual(light.value, 43.5)
        XCTAssertEqual(light.rollMin, 31.5)
        XCTAssertEqual(light.rollMax, 47)
        XCTAssertEqual(light.tier, 4)
        XCTAssertEqual(mod(item, "# to Accuracy Rating")?.value, 57)
        XCTAssertEqual(item.unknownLines, [])
        let plan = QueryBuilder.plan(for: item)
        // 물리 58 / 원소 103 DPS 로 어느 한쪽이 2배를 넘지 않으니 전체 DPS 로 찾는다
        XCTAssertEqual(item.weapon.edps!, (31.5 + 11 + 43.5) * 1.2, accuracy: 0.01)
        XCTAssertTrue(plan.filters.contains { $0.id == "equipment_filters.dps" && $0.enabled }, "\(plan.filters.map(\.id))")
    }

    func testEnglishImplicitAndPseudoResist() throws {
        let item = try parse("en_ring_implicit_advanced")
        let implicit = try XCTUnwrap(mod(item, "#% to all Elemental Resistances"))
        XCTAssertEqual(implicit.type, .implicit)
        XCTAssertEqual(implicit.tradeId, "implicit.stat_2901986750")
        let plan = QueryBuilder.plan(for: item)
        let res = try XCTUnwrap(plan.filters.first { $0.id == "pseudo.pseudo_total_elemental_resistance" })
        XCTAssertEqual(res.label, "원소 저항 합계 +39%")
    }

    func testEnglishUnique() throws {
        let item = try parse("en_unique_focus_advanced")
        XCTAssertEqual(item.info?.ref, "The Eternal Spark")
        XCTAssertEqual(item.info?.ns, .unique)
        XCTAssertEqual(item.mods.count, 5)
    }

    func testEnglishSimpleMarkers() throws {
        let item = try parse("en_crossbow_simple")
        XCTAssertEqual(item.weapon.physical?.1, 1043)
        XCTAssertEqual(item.mods.first { $0.type == .rune }?.value, 36)
        XCTAssertEqual(item.mods.first { $0.type == .implicit }?.statRef, "Grenade Skills Fire an additional Projectile")
        XCTAssertEqual(item.mods.first { $0.type == .desecrated }?.tradeId?.hasPrefix("desecrated."), true)
        XCTAssertEqual(item.mods.first { $0.type == .fractured }?.tradeId?.hasPrefix("fractured."), true)
        XCTAssertEqual(mod(item, "# to Level of all Projectile Skills")?.value, 3)
    }

    func testNotAnItem() {
        XCTAssertThrowsError(try ItemParser(data: Self.ko).parse("그냥 복사한 글자")) { e in
            XCTAssertEqual(e as? PriceError, .notAnItem)
        }
        XCTAssertNil(ClientStrings.detect("hello"))
    }
}
