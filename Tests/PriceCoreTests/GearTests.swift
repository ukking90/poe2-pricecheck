import XCTest
@testable import PriceCore

/// 내 장비 비교·빠른 버림·판매가 추천
final class GearTests: XCTestCase {
    static let fixtures = URL(fileURLWithPath: #filePath).deletingLastPathComponent().appendingPathComponent("Fixtures")

    func fixture(_ name: String) throws -> String {
        try String(contentsOf: Self.fixtures.appendingPathComponent(name), encoding: .utf8)
    }

    func tempFile(_ name: String) -> URL {
        FileManager.default.temporaryDirectory.appendingPathComponent("gear-\(UUID().uuidString)-\(name)")
    }

    func testProfileFromMaxrollHasSourcesAndBasis() throws {
        let p = try BuildProfile.load(ParserTests.dataDir.appendingPathComponent("build-crossbow-tactician.json"))
        XCTAssertEqual(p.sources.count, 2)
        XCTAssertTrue(p.sources.allSatisfy { $0.url.hasPrefix("https://maxroll.gg/poe2/build-guides/") })
        XCTAssertEqual(p.checked, "2026-12-15")
        XCTAssertEqual(p.resistCap, 75)
        XCTAssertTrue(p.weights.allSatisfy { !$0.basis.isEmpty })
        // 인용은 출처 id 가 있어야 한다
        let ids = Set(p.sources.map(\.id))
        XCTAssertTrue(p.quotes.allSatisfy { ids.contains($0.source) })
    }

    func testRememberAndCompareBoots() throws {
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig(), gearFile: tempFile("my-gear.json"))
        // 낀 것: 마법 장화(이동 속도 15%, 회피 120)
        let worn = try XCTUnwrap(try p.rememberGear(try fixture("ko_magic_boots.txt")))
        XCTAssertEqual(worn.slot, .boots)
        // 후보: 희귀 장화(이동 속도 25%, 생명력 65, 화염 28·냉기 21)
        let cand = try p.parse(try fixture("ko_rare_boots_advanced.txt"))
        let r = try XCTUnwrap(p.gearResult(cand))
        XCTAssertEqual(r.verdict, .better)
        XCTAssertEqual(r.rows.first { $0.key == "ms" }?.delta, 10)
        XCTAssertEqual(r.rows.first { $0.key == "life" }?.delta, 65)
        XCTAssertEqual(r.resists.first?.after, 28)
        XCTAssertTrue(r.line.hasPrefix("내 장비 대비: 교체 추천 — "), r.line)

        // 반대로 끼고 있으면 별로
        let p2 = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig(), gearFile: tempFile("my-gear.json"))
        _ = try p2.rememberGear(try fixture("ko_rare_boots_advanced.txt"))
        let r2 = try XCTUnwrap(p2.gearResult(try p2.parse(try fixture("ko_magic_boots.txt"))))
        XCTAssertEqual(r2.verdict, .worse)
    }

    func testMissingSlotAndFileRoundTrip() throws {
        let url = tempFile("my-gear.json")
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig(), gearFile: url)
        _ = try p.rememberGear(try fixture("ko_magic_boots.txt"))
        // 장화만 기억 → 석궁은 "무기 기억 전"
        let bow = try p.parse(try fixture("ko_rare_crossbow.txt"))
        XCTAssertEqual(p.gearResult(bow)?.missing, "무기")
        // 다시 열어도 남아 있고(텍스트만), 지우면 파일도 없어진다
        let again = MyGear(fileURL: url)
        XCTAssertEqual(again.entries[.boots]?.text, try fixture("ko_magic_boots.txt"))
        again.clear()
        XCTAssertFalse(FileManager.default.fileExists(atPath: url.path))
    }

    func testResistanceOverCapCountsZero() throws {
        let profile = try BuildProfile.load(ParserTests.dataDir.appendingPathComponent("build-crossbow-tactician.json"))
        func item(_ cat: String, _ mods: [(String, Double)]) -> ParsedItem {
            var it = ParsedItem(lang: .en, itemClass: cat, rarity: .rare, name: cat, baseType: cat, info: nil,
                                baseInfo: ItemInfo(name: cat, ref: cat, ns: .item, category: cat, tradeTag: nil, uniqueBase: nil))
            it.mods = mods.map { ParsedMod(text: $0.0, type: .explicit, statRef: $0.0, tradeId: nil, value: $0.1,
                                           rollMin: nil, rollMax: nil, tier: nil, better: 1, isOption: false) }
            return it
        }
        // 지금 화염 저항 합계 90(상한 75 넘음): 장화 30 + 반지 60
        let gear: [GearSlot: ParsedItem] = [
            .boots: item("Boots", [("#% to Fire Resistance", 30)]),
            .ring1: item("Ring", [("#% to Fire Resistance", 60)]),
        ]
        // 화염 저항 대신 생명력 20 인 장화: 90 → 60, 상한 아래로 15 떨어짐 → -30점, 생명력 +20점
        let cand = item("Boots", [("# to maximum Life", 20)])
        let r = try XCTUnwrap(GearCompare.compare(cand, gear: gear, profile: profile))
        XCTAssertEqual(r.resists.first?.before, 90)
        XCTAssertEqual(r.resists.first?.after, 60)
        XCTAssertEqual(r.score, -10, accuracy: 0.001)
        XCTAssertEqual(r.verdict, .similar)
        // 넘친 저항 15 까지만 잃는 장화는 저항 점수 0
        let cand2 = item("Boots", [("#% to Fire Resistance", 15), ("# to maximum Life", 20)])
        let r2 = try XCTUnwrap(GearCompare.compare(cand2, gear: gear, profile: profile))
        XCTAssertEqual(r2.score, 20, accuracy: 0.001)
        XCTAssertEqual(r2.verdict, .better)
        // 장비 밖 저항 보정(-30)을 주면 같은 장화도 상한 아래로 떨어진다
        let r3 = try XCTUnwrap(GearCompare.compare(cand2, gear: gear, profile: profile, resistOffset: ["res.fire": -30]))
        XCTAssertLessThan(r3.score, r2.score)
    }

    func testRingsUseTwoSlotsAndReplaceOlder() throws {
        let g = MyGear(fileURL: nil)
        let ring = ParsedItem(lang: .en, itemClass: "Rings", rarity: .rare, name: "r", baseType: "Ruby Ring", info: nil,
                              baseInfo: ItemInfo(name: "Ruby Ring", ref: "Ruby Ring", ns: .item, category: "Ring",
                                                 tradeTag: nil, uniqueBase: nil))
        let t0 = Date(timeIntervalSince1970: 1000)
        XCTAssertEqual(g.remember("a", item: ring, now: t0), .ring1)
        XCTAssertEqual(g.remember("b", item: ring, now: t0.addingTimeInterval(1)), .ring2)
        XCTAssertEqual(g.remember("a", item: ring, now: t0.addingTimeInterval(2)), .ring1, "같은 반지는 그대로")
        XCTAssertEqual(g.remember("c", item: ring, now: t0.addingTimeInterval(3)), .ring1, "오래된 칸을 바꿈")
        XCTAssertEqual(g.entries[.ring2]?.text, "b")
    }

    /// 2번 무기 칸: 고른 칸에 기억, 같은 텍스트면 묻지 않고 그 칸, 다른 무기면 칸을 묻는다
    func testRememberWeaponIntoSecondSlot() throws {
        let url = tempFile("my-gear.json")
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig(), gearFile: url)
        let set1 = try fixture("ko_rare_crossbow.txt"), set2 = try fixture("en_crossbow_simple.txt")
        XCTAssertNotNil(try p.gearNeedsWeaponChoice(set1), "무기 칸이 비어 있어도 묻는다")
        XCTAssertEqual(try p.rememberGear(set1, slot: .weapon)?.slot, .weapon)
        XCTAssertNotNil(try p.gearNeedsWeaponChoice(set2), "다른 무기는 칸을 묻는다")
        XCTAssertEqual(try p.rememberGear(set2, slot: .weapon2)?.slot, .weapon2)
        XCTAssertEqual(p.myGear.entries[.weapon]?.text, set1, "1번 무기는 그대로")
        XCTAssertNil(try p.gearNeedsWeaponChoice(set2), "같은 텍스트는 묻지 않음")
        XCTAssertEqual(try p.rememberGear(set2)?.slot, .weapon2, "같은 텍스트는 그 칸 그대로")
        XCTAssertNil(try p.gearNeedsWeaponChoice(try fixture("ko_magic_boots.txt")), "무기가 아니면 묻지 않음")
        // 다시 열어도 두 칸 다 남는다
        let again = MyGear(fileURL: url)
        XCTAssertEqual(again.entries[.weapon]?.text, set1)
        XCTAssertEqual(again.entries[.weapon2]?.text, set2)
        // 무기 후보는 기억한 두 칸과 각각 비교한다(1번 먼저)
        let r = try XCTUnwrap(p.gearResult(try p.parse(try fixture("en_rare_bow_advanced.txt"))))
        XCTAssertEqual(r.all.map(\.slot), [.weapon, .weapon2])
        XCTAssertTrue(r.all.allSatisfy { $0.verdict != nil })
    }

    /// 2번 무기 칸이 생기기 전 파일(무기 한 칸)도 그대로 읽히고, 2번 무기를 더해도 다른 칸은 남는다
    func testOldGearFileWithoutWeapon2StillLoads() throws {
        let url = tempFile("my-gear.json")
        let names = ["amulet", "belt", "body", "boots", "gloves", "helmet", "ring1", "ring2", "weapon"]
        let slots = names.map { "    \"\($0)\" : {\n      \"savedAt\" : \"2026-12-16T14:48:21Z\",\n      \"text\" : \"\($0)-text\"\n    }" }
        let old = "{\n  \"slots\" : {\n" + slots.joined(separator: ",\n") + "\n  },\n  \"version\" : 1\n}"
        try old.write(to: url, atomically: true, encoding: .utf8)
        let g = MyGear(fileURL: url)
        XCTAssertEqual(g.entries.count, 9)
        XCTAssertEqual(g.entries[.weapon]?.text, "weapon-text", "예전 무기는 1번 무기")
        XCTAssertNil(g.entries[.weapon2])
        let bow = ParsedItem(lang: .en, itemClass: "Crossbows", rarity: .rare, name: "b", baseType: "Siege Crossbow", info: nil,
                             baseInfo: ItemInfo(name: "Siege Crossbow", ref: "Siege Crossbow", ns: .item, category: "Crossbow",
                                                tradeTag: nil, uniqueBase: nil))
        XCTAssertTrue(g.needsWeaponChoice("set2-text", item: bow))
        XCTAssertEqual(g.remember("set2-text", item: bow, slot: .weapon2), .weapon2)
        let again = MyGear(fileURL: url)
        XCTAssertEqual(again.entries.count, 10)
        XCTAssertEqual(again.entries[.weapon]?.text, "weapon-text")
        XCTAssertEqual(again.entries[.weapon2]?.text, "set2-text")
        XCTAssertEqual(again.entries[.ring2]?.savedAt, ISO8601DateFormatter().date(from: "2026-12-16T14:48:21Z"))
        // 칸을 고르지 않은 예전 호출은 1번 무기(같은 텍스트면 그 칸)
        XCTAssertEqual(g.remember("set2-text", item: bow), .weapon2)
        XCTAssertEqual(g.remember("other-text", item: bow), .weapon)
    }

    /// 읽지 못한 장비 파일은 다음에 기억할 때 덮어쓰지 않고 이름을 바꿔 남긴다
    func testBrokenGearFileIsNotOverwritten() throws {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent("broken-\(UUID().uuidString)/my-gear.json")
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        let broken = "{\"version\":1,\"slots\":{\"belt\":{\"savedAt\":\"2026-12-16T14:48:21Z\",\"text\":\"belt-te"
        try broken.write(to: url, atomically: true, encoding: .utf8)
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig(), gearFile: url)
        _ = try p.rememberGear(try fixture("ko_magic_boots.txt"))
        let files = try FileManager.default.contentsOfDirectory(at: url.deletingLastPathComponent(), includingPropertiesForKeys: nil)
        XCTAssertTrue(files.contains { (try? String(contentsOf: $0, encoding: .utf8)) == broken }, "깨진 원본이 어디에도 안 남음")
        // 새로 기억한 것은 원래 이름의 파일에 있고, 어느 파일을 남겼는지 알린다
        XCTAssertEqual(Array(MyGear(fileURL: url).entries.keys), [.boots])
        let kept = try XCTUnwrap(p.myGear.problemFiles.first)
        XCTAssertTrue(kept.lastPathComponent.hasPrefix("my-gear.broken-"), kept.lastPathComponent)
        XCTAssertEqual(p.myGear.problem, "읽지 못한 장비 파일을 남겨 둠: \(kept.lastPathComponent)")
        XCTAssertEqual(p.gearSheet().problem, p.myGear.problem)
        // 한 번 남긴 뒤에는 더 만들지 않는다
        _ = try p.rememberGear(try fixture("ko_rare_boots_advanced.txt"))
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: url.deletingLastPathComponent().path).count, 2)
    }

    /// 칸 하나만 잘못된 파일: 나머지 칸은 읽고, 쓰기 전에는 파일을 건드리지 않고, 쓸 때 원본을 남긴다. 플라스크 파일도 같다
    func testOneBadSlotKeepsTheRest() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("bad-slot-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let url = dir.appendingPathComponent("my-gear.json"), flasks = dir.appendingPathComponent("my-gear-flasks.json")
        func slot(_ n: String) -> String { "\"\(n)\":{\"savedAt\":\"2026-12-16T14:48:21Z\",\"text\":\"\(n)-text\"}" }
        let gear = "{\"version\":1,\"slots\":{\(slot("belt")),\(slot("ring1")),\"helmet\":{\"savedAt\":\"2026-12-16T14:48:21Z\"}}}"
        // 날짜만 없는 칸은 글이 있으니 읽은 것으로 친다
        let charms = "{\"version\":1,\"slots\":{\(slot("charm1")),\"charm2\":{\"text\":\"charm2-text\"}}}"
        try gear.write(to: url, atomically: true, encoding: .utf8)
        try charms.write(to: flasks, atomically: true, encoding: .utf8)
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig(), gearFile: url)
        XCTAssertEqual(Set(p.myGear.entries.keys), [.belt, .ring1, .charm1, .charm2])
        XCTAssertEqual(p.myGear.problem, "장비 파일을 다 읽지 못함: my-gear.json — 다음에 기억할 때 이름을 바꿔 남김")
        XCTAssertEqual(try String(contentsOf: url, encoding: .utf8), gear, "읽기만 해서는 바뀌지 않음")

        _ = try p.rememberGear(try fixture("ko_magic_boots.txt"))
        XCTAssertEqual(Set(MyGear(fileURL: url).entries.keys), [.belt, .ring1, .boots, .charm1, .charm2])
        XCTAssertEqual(try String(contentsOf: try XCTUnwrap(p.myGear.problemFiles.first), encoding: .utf8), gear)
        XCTAssertEqual(try String(contentsOf: flasks, encoding: .utf8), charms)

        // 플라스크 파일이 잘렸을 때도 장비 칸은 그대로고 원본이 남는다
        let cut = String(charms.prefix(60))
        try cut.write(to: flasks, atomically: true, encoding: .utf8)
        let q = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig(), gearFile: url)
        XCTAssertEqual(Set(q.myGear.entries.keys), [.belt, .ring1, .boots])
        _ = try q.rememberGear(try fixture("ko_life_flask_magic.txt"))
        let kept = try XCTUnwrap(q.myGear.problemFiles.first)
        XCTAssertTrue(kept.lastPathComponent.hasPrefix("my-gear-flasks.broken-"))
        XCTAssertEqual(try String(contentsOf: kept, encoding: .utf8), cut)
        XCTAssertEqual(Set(MyGear(fileURL: url).entries.keys), [.belt, .ring1, .boots, .lifeFlask])
    }

    /// 지우기도 읽지 못한 파일은 남긴다. 폴더에 쓸 수 없으면 읽지 못한 파일을 덮어쓰지 않고 알린다
    func testUnreadableFileSurvivesClearAndReadOnlyFolder() throws {
        let fm = FileManager.default
        let dir = fm.temporaryDirectory.appendingPathComponent("readonly-\(UUID().uuidString)")
        try fm.createDirectory(at: dir, withIntermediateDirectories: true)
        let url = dir.appendingPathComponent("my-gear.json")
        try "깨짐".write(to: url, atomically: true, encoding: .utf8)
        let boots = try fixture("ko_magic_boots.txt")

        try fm.setAttributes([.posixPermissions: 0o500], ofItemAtPath: dir.path)
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig(), gearFile: url)
        _ = try p.rememberGear(boots)
        try fm.setAttributes([.posixPermissions: 0o700], ofItemAtPath: dir.path)
        XCTAssertEqual(try String(contentsOf: url, encoding: .utf8), "깨짐")
        XCTAssertTrue(p.myGear.hasUnsaved)
        XCTAssertEqual(p.myGear.problem?.contains("장비 파일에 쓰지 못함: my-gear.json"), true)
        // 다시 쓸 수 있게 되면 남기고 쓴다
        _ = try p.rememberGear(try fixture("ko_rare_boots_advanced.txt"))
        XCTAssertFalse(p.myGear.hasUnsaved)
        XCTAssertEqual(MyGear(fileURL: url).entries.count, 1)

        try "또 깨짐".write(to: url, atomically: true, encoding: .utf8)
        let q = MyGear(fileURL: url)
        q.clear()
        XCTAssertFalse(fm.fileExists(atPath: url.path))
        XCTAssertEqual(try String(contentsOf: try XCTUnwrap(q.problemFiles.first), encoding: .utf8), "또 깨짐")
        XCTAssertEqual(try fm.contentsOfDirectory(atPath: dir.path).count, 2, "남긴 파일 둘은 이름이 겹치지 않음")
    }

    /// 켤 때 못 읽은 파일을 앱을 켜 둔 채 되살리면: 바로 다시 읽고, 다음에 기억해도 되살린 칸이 남는다. 플라스크 파일도 같다
    func testRestoredGearFileIsMergedNotOverwritten() throws {
        func slot(_ n: String, _ at: String = "2026-12-16T14:48:21Z") -> String { "\"\(n)\":{\"savedAt\":\"\(at)\",\"text\":\"\(n)-text\"}" }
        func file(_ slots: String...) -> String { "{\"version\":1,\"slots\":{\(slots.joined(separator: ","))}}" }
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("restored-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let url = dir.appendingPathComponent("my-gear.json"), flasks = dir.appendingPathComponent("my-gear-flasks.json")
        func write(_ s: String, _ u: URL) throws { try s.write(to: u, atomically: true, encoding: .utf8) }
        for u in [url, flasks] { try write("{\"version\":1,\"slots\":{\"belt\":{\"te", u) }
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig(), gearFile: url)
        XCTAssertEqual(p.myGear.problem, "장비 파일을 다 읽지 못함: my-gear.json, my-gear-flasks.json — 다음에 기억할 때 이름을 바꿔 남김")
        let before = try fixture("ko_rare_boots_advanced.txt")

        // 되살리면 기억하기 전에도 보이고 알림이 사라진다. 반지는 빈 칸인 줄 알고 1번을 덮지 않는다
        try write(file(slot("belt"), slot("boots"), slot("ring1"), slot("ring2", "2026-12-15T00:00:00Z"), slot("relic9")), url)
        XCTAssertEqual(Set(p.myGear.entries.keys), [.belt, .boots, .ring1, .ring2])
        XCTAssertEqual(p.myGear.problem, "장비 파일을 다 읽지 못함: my-gear-flasks.json — 다음에 기억할 때 이름을 바꿔 남김")
        XCTAssertEqual(try p.rememberGear(try fixture("en_ring_implicit_advanced.txt"))?.slot, .ring2)
        _ = try p.rememberGear(before)
        try write(file(slot("charm1"), slot("charm2"), slot("lifeFlask")), flasks)
        XCTAssertEqual(try p.rememberGear(try fixture("ko_charm_unique.txt"))?.slot, .charm3)
        XCTAssertNil(p.myGear.problem)
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: dir.path).count, 2, "멀쩡한 파일은 이름을 바꿔 남기지 않음")
        let again = MyGear(fileURL: url)
        XCTAssertEqual(Set(again.entries.keys), [.belt, .boots, .ring1, .ring2, .lifeFlask, .charm1, .charm2, .charm3])
        XCTAssertEqual(again.entries[.ring1]?.text, "ring1-text")
        XCTAssertEqual(again.entries[.boots]?.text, before)
        XCTAssertTrue(try String(contentsOf: url, encoding: .utf8).contains("relic9-text"), "모르는 칸도 남음")
    }

    /// 깨진 파일을 남긴 뒤, 남긴 파일을 고쳐 제자리에 되돌려 놓아도 같다. 같은 칸이면 나중에 기억한 것이 남는다
    func testKeptFilePutBackWhileRunning() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("put-back-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let url = dir.appendingPathComponent("my-gear.json")
        try "깨짐".write(to: url, atomically: true, encoding: .utf8)
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig(), gearFile: url)
        let boots = try fixture("ko_magic_boots.txt")
        _ = try p.rememberGear(boots)
        let kept = try XCTUnwrap(p.myGear.problemFiles.first)
        try FileManager.default.removeItem(at: kept)
        let slots = ["belt", "boots"].map { "\"\($0)\":{\"savedAt\":\"2026-12-16T14:48:21Z\",\"text\":\"\($0)-text\"}" }.joined(separator: ",")
        try "{\"version\":1,\"slots\":{\(slots)}}".write(to: url, atomically: true, encoding: .utf8)
        XCTAssertNil(p.myGear.problem, "남긴 파일이 없어졌으면 알리지 않음")
        _ = try p.rememberGear(try fixture("ko_rare_crossbow.txt"), slot: .weapon)
        let again = MyGear(fileURL: url).entries
        XCTAssertEqual(Set(again.keys), [.belt, .boots, .weapon])
        XCTAssertEqual(again[.belt]?.text, "belt-text")
        XCTAssertEqual(again[.boots]?.text, boots)
        // 지우면 되살린 파일도 지운다
        p.myGear.clear()
        XCTAssertTrue(p.myGear.entries.isEmpty)
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: dir.path), [])
    }

    /// 무기 비교: 기억한 무기 칸마다 한 줄(1번·2번 무기 대신). 저항은 그 칸의 무기 세트만 센다. 다른 부위는 그대로.
    func testWeaponCompareShowsEachRememberedSlot() throws {
        let profile = try BuildProfile.load(ParserTests.dataDir.appendingPathComponent("build-crossbow-tactician.json"))
        func item(_ cat: String, dps: Double? = nil, _ mods: [(String, Double)] = []) -> ParsedItem {
            var it = ParsedItem(lang: .en, itemClass: cat, rarity: .rare, name: cat, baseType: cat, info: nil,
                                baseInfo: ItemInfo(name: cat, ref: cat, ns: .item, category: cat, tradeTag: nil, uniqueBase: nil))
            if let dps { it.weapon.physical = (dps, dps); it.weapon.attacksPerSecond = 1 }
            it.mods = mods.map { ParsedMod(text: $0.0, type: .explicit, statRef: $0.0, tradeId: nil, value: $0.1,
                                           rollMin: nil, rollMax: nil, tier: nil, better: 1, isOption: false) }
            return it
        }
        let set1 = item("Crossbow", dps: 300)
        let set2 = item("Crossbow", dps: 100, [("#% to Fire Resistance", 40)])
        let boots = item("Boots", [("#% to Fire Resistance", 30)])
        let cand = item("Crossbow", dps: 200)

        // 1번만 기억: 1번 무기와 한 줄
        let one = try XCTUnwrap(GearCompare.compare(cand, gear: [.weapon: set1], profile: profile))
        XCTAssertEqual(one.all.map(\.slot), [.weapon])
        XCTAssertEqual(one.verdict, .worse)
        XCTAssertTrue(one.line.hasPrefix("내 장비 대비 (1번 무기 대신): 별로 — 무기 DPS "), one.line)
        // 2번만 기억: 2번 무기와 비교(무기 DPS 비중도 2번 칸에 적용)
        let two = try XCTUnwrap(GearCompare.compare(cand, gear: [.weapon2: set2], profile: profile))
        XCTAssertEqual(two.all.map(\.slot), [.weapon2])
        XCTAssertEqual(two.rows.first { $0.key == "dps" }?.delta, 100)
        XCTAssertTrue(two.line.hasPrefix("내 장비 대비 (2번 무기 대신): 교체 추천"), two.line)

        // 둘 다 기억: 두 줄(1번 → 2번)
        let gear: [GearSlot: ParsedItem] = [.weapon: set1, .weapon2: set2, .boots: boots]
        let both = try XCTUnwrap(GearCompare.compare(cand, gear: gear, profile: profile))
        XCTAssertEqual(both.all.map(\.slot), [.weapon, .weapon2])
        XCTAssertEqual(both.all.map(\.verdict), [.worse, .better])
        XCTAssertTrue(both.all[0].line.hasPrefix("내 장비 대비 (1번 무기 대신): 별로"), both.all[0].line)
        XCTAssertTrue(both.all[1].line.hasPrefix("내 장비 대비 (2번 무기 대신): 교체 추천"), both.all[1].line)
        // 저항: 1번과 비교할 땐 1번 세트(장화 30), 2번과 비교할 땐 2번 세트(장화 30 + 2번 무기 40)
        XCTAssertEqual(both.resists.first?.before, 30)
        XCTAssertEqual(both.also.first?.resists.first?.before, 70)
        XCTAssertEqual(both.also.first?.resists.first?.after, 30)
        XCTAssertEqual(both.also.first?.score ?? 0, log(2) * 400 - 80, accuracy: 0.001)

        // 다른 부위: 한 줄 그대로, 2번 무기 저항은 세지 않음
        let b = try XCTUnwrap(GearCompare.compare(item("Boots", [("# to maximum Life", 20)]), gear: gear, profile: profile))
        XCTAssertTrue(b.also.isEmpty)
        XCTAssertEqual(b.slot, .boots)
        XCTAssertEqual(b.resists.first?.before, 30)
        XCTAssertTrue(b.line.hasPrefix("내 장비 대비: "), b.line)
        // 무기를 하나도 기억하지 않았으면 "무기 기억 전"
        XCTAssertEqual(GearCompare.compare(cand, gear: [.boots: boots], profile: profile)?.missing, "무기")
    }

    /// N1: 경계는 Wilson 하한(한쪽 95%) ≥ 95%, 20개 이상, 경계 바로 아래 10개도 95% 이상
    func testTrashBoundaryNeedsWilsonLowerAndCleanTail() {
        XCTAssertEqual(FairTrainer.wilsonLower(20, 20), 20 / (20 + 1.645 * 1.645), accuracy: 1e-9)
        // 싼 표본 10개뿐이면 경계 없음(예전 규칙은 8개로 경계를 만들었다)
        var few: [(pred: Double, price: Double)] = (0..<10).map { (Double($0) * 0.1, 0.005) }
        few += (0..<20).map { (2 + Double($0) * 0.1, 0.5) }
        XCTAssertTrue(FairTrainer.trashBoundaries(few, intercept: 1, exaltedPerDivine: 100).isEmpty)
        // 싼 표본 60개 연속 → 경계 60번째(Wilson 하한 60/62.7 ≈ 95.7%)
        var clean: [(pred: Double, price: Double)] = (0..<60).map { (Double($0) * 0.01, 0.005) }
        clean += (0..<20).map { (2 + Double($0) * 0.1, 0.5) }
        let one = FairTrainer.trashBoundaries(clean, intercept: 1, exaltedPerDivine: 100).first { $0.exalted == 1 }
        XCTAssertEqual(one?.count, 60)
        XCTAssertEqual(one?.precision, 1)
        XCTAssertEqual(one?.score ?? 0, 0.59 - 1, accuracy: 1e-9)
        XCTAssertGreaterThanOrEqual(one?.lower ?? 0, 0.95)
        // 교차검증 재현: 싼 90개 뒤 10개가 반만 싸면 예전 규칙은 100번째(누적 95%)까지 버렸다 → 이제 90번째에서 멈춘다
        var mixed: [(pred: Double, price: Double)] = (0..<90).map { (Double($0) * 0.01, 0.005) }
        for i in 0..<10 {
            let price: Double = i % 2 == 0 ? 0.5 : 0.005
            mixed.append((pred: 1 + Double(i) * 0.01, price: price))
        }
        mixed += (0..<10).map { (2 + Double($0) * 0.1, 0.5) }
        let m = FairTrainer.trashBoundaries(mixed, intercept: 0, exaltedPerDivine: 100).first { $0.exalted == 1 }
        XCTAssertEqual(m?.count, 90)
        XCTAssertEqual(m?.score ?? 0, 0.89, accuracy: 1e-9)
    }

    func ringModel(live: FairModel.LiveCheck?) -> FairModel {
        var model = FairModel(tradeCategory: "accessory.ring", league: "L", fittedAt: Date(), sampleCount: 100,
                              features: [.init(key: "# to maximum Life", scale: 100, weight: 1.0, mean: 0.3)],
                              pairs: [], highKeys: [], highWeight: 0, highMean: 0, cvError: 0.5, baselineError: 0.8,
                              evaluated: 30, enabled: false)
        model.trash = [.init(exalted: 1, score: 0.5, precision: 1, count: 60, lower: 0.957),
                       .init(exalted: 5, score: 0.8, precision: 0.99, count: 80, lower: 0.95)]
        model.live = live
        return model
    }

    /// 반지 비중을 앱 비중 파일에 두고, check 가 있으면 같은 비중으로 실시간 검증 파일에도 기록한 Pricer
    func ringPricer(check: FairModel.LiveCheck?, trash: [FairModel.TrashBoundary]? = nil) async -> Pricer {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("ring-\(UUID().uuidString)")
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig(league: "L"),
                       fairFile: dir.appendingPathComponent("fair-weights.json"))
        var m = ringModel(live: nil)
        if let trash { m.trash = trash }
        await p.fair.adopt(m)
        if let check { await p.fair.recordLive("accessory.ring", league: "L", check: check, model: m) }
        return p
    }

    static let passed = FairModel.LiveCheck(fairError: 0.8, baselineError: 1.0, evaluated: 20, checkedAt: Date())

    /// advanced: 고급 복사로 받은 템(티어를 앎). 일반 복사 희귀템은 빠른 버림을 하지 않는다
    func ring(_ life: Double, rarity: Rarity = .rare, tier: Int? = nil, advanced: Bool = true) -> ParsedItem {
        var it = ParsedItem(lang: .en, itemClass: "Rings", rarity: rarity, name: "r", baseType: "Ruby Ring", info: nil,
                            baseInfo: ItemInfo(name: "Ruby Ring", ref: "Ruby Ring", ns: .item, category: "Ring",
                                               tradeTag: nil, uniqueBase: nil))
        it.mods = [ParsedMod(text: "+\(Int(life)) to maximum Life", type: .explicit, statRef: "# to maximum Life",
                             tradeId: nil, value: life, rollMin: nil, rollMax: nil, tier: tier, better: 1, isOption: false)]
        it.isAdvancedCopy = advanced
        return it
    }

    func testQuickTrashSkipsTradeOnlyBelowBoundary() async throws {
        let p = await ringPricer(check: Self.passed)
        // 기준 1엑잘: 점수 0.2 ≤ 0.5 → 학습 판단으로 버림(5엑잘 경계는 기준보다 커서 쓰지 않음)
        let q = await p.quickTrash(ring(20), p.config, nil)
        XCTAssertEqual(q?.source, .learned)
        XCTAssertEqual(q?.verdict, .trash)
        XCTAssertEqual(q?.headline, "1 엑잘 이하로 보임")
        // 문구는 사실대로(N1): 경계 아래 표본 수와 그중 기준 이하 비율
        XCTAssertEqual(q?.note, "학습 판단(경계 아래 표본 60개 중 100%가 1엑잘 이하) — 거래소 조회 안 함 · 상세는 실시간")
        // 점수 0.7 은 1엑잘 경계 위 → 평소처럼 조회(nil)
        let none = await p.quickTrash(ring(70), p.config, nil)
        XCTAssertNil(none)
        // 리그가 바뀌면 바로 버린다(앱 비중과 검증 파일의 비중 모두)
        let other = await p.fair.model(for: "accessory.ring", league: "Other")
        XCTAssertNil(other)
        let gone = await p.fair.model(for: "accessory.ring", league: "L")
        XCTAssertNil(gone)
        let liveLeft = await p.fair.liveChecks()
        XCTAssertTrue(liveLeft.isEmpty)
    }

    /// N1: 실시간 검증을 통과하지 않은 종류는 빠른 버림을 하지 않고 조회한다. 예전 규칙 경계(lower 없음)도 쓰지 않는다.
    func testQuickTrashOnlyAfterLiveCheckPassed() async {
        var p = await ringPricer(check: nil)
        var q = await p.quickTrash(ring(20), p.config, nil)
        XCTAssertNil(q, "실시간 검증 전")
        p = await ringPricer(check: .init(fairError: 1.2, baselineError: 1.0, evaluated: 20, checkedAt: Date()))
        q = await p.quickTrash(ring(20), p.config, nil)
        XCTAssertNil(q, "실시간 검증에서 짐")
        p = await ringPricer(check: Self.passed, trash: [.init(exalted: 1, score: 0.5, precision: 0.97, count: 12)])
        q = await p.quickTrash(ring(20), p.config, nil)
        XCTAssertNil(q, "예전 규칙(누적 95%·8개)으로 만든 경계")
        // 예전 CLI 가 비중 파일 안에 붙여 둔 검증은 인정하지 않는다(0a9100e 교차검증 L1)
        p = await ringPricer(check: nil)
        await p.fair.adopt(ringModel(live: Self.passed))
        q = await p.quickTrash(ring(20), p.config, nil)
        XCTAssertNil(q, "비중 파일 안의 검증")
        let m = await p.fair.model(for: "accessory.ring", league: "L")
        XCTAssertNil(m?.live)
    }

    /// N2: 마법 템은 학습 표본(희귀)과 달라 늘 조회한다
    func testQuickTrashRareOnly() async {
        let p = await ringPricer(check: Self.passed)
        let magic = await p.quickTrash(ring(20, rarity: .magic), p.config, nil)
        XCTAssertNil(magic)
        let rare = await p.quickTrash(ring(20), p.config, nil)
        XCTAssertNotNil(rare)
    }

    /// 과소평가 방지: 핵심 옵션이 높은 티어로 붙은 템은 학습 판단으로 버리지 않고 조회한다
    func testQuickTrashSkipsHighTierKeyOptions() async {
        let p = await ringPricer(check: Self.passed)
        let skipped = await p.quickTrash(ring(20, tier: 1), p.config, nil)
        XCTAssertNil(skipped, "T1 생명력 → 조회")
        let trashed = await p.quickTrash(ring(20, tier: 6), p.config, nil)
        XCTAssertNotNil(trashed, "낮은 티어는 그대로 학습 판단")
    }

    /// N7: 빠른 버림으로 끝난 조회도 학습 순서(많이 본 종류 먼저)에 센다
    /// 일반 복사(티어 모름) 희귀템은 학습 판단으로 버리지 않고 조회한다(과소평가 방지, 교차검증 L2)
    func testQuickTrashSkipsSimpleCopy() async {
        let p = await ringPricer(check: Self.passed)
        let simple = await p.quickTrash(ring(20, advanced: false), p.config, nil)
        XCTAssertNil(simple, "티어를 모르면 거래소 조회")
        let advanced = await p.quickTrash(ring(20), p.config, nil)
        XCTAssertEqual(advanced?.verdict, .trash)
    }

    func testQuickTrashCountsLookup() async {
        let p = await ringPricer(check: Self.passed)
        var order = await p.fair.priorityOrder()
        XCTAssertNotEqual(order[FairLearner.buildPriority.count], "accessory.ring")
        _ = await p.quickTrash(ring(20), p.config, nil)
        order = await p.fair.priorityOrder()
        XCTAssertEqual(order[FairLearner.buildPriority.count], "accessory.ring")
    }

    /// N3: 실시간 검증은 7일 지나면 버린다 → 앱 비중으로 돌아가 꺼진다
    func testLiveCheckExpires() async {
        let now = Date()
        let six = await ringPricer(check: .init(fairError: 0.8, baselineError: 1.0, evaluated: 20,
                                                checkedAt: now.addingTimeInterval(-6 * 86_400)))
        var m = await six.fair.model(for: "accessory.ring", league: "L", now: now)
        XCTAssertEqual(m?.usable, true)
        let eight = await ringPricer(check: .init(fairError: 0.8, baselineError: 1.0, evaluated: 20,
                                                  checkedAt: now.addingTimeInterval(-8 * 86_400)))
        m = await eight.fair.model(for: "accessory.ring", league: "L", now: now)
        XCTAssertNotNil(m, "비중은 남고")
        XCTAssertNil(m?.live, "검증만 버린다")
        XCTAssertEqual(m?.usable, false)
    }

    /// N4: 캐시 문구는 받아 온 지 몇 분인지(싼 템은 60분까지 캐시)
    func testCacheLabelShowsAge() {
        let now = Date()
        var q = PriceQuote(source: .trade, divine: 0.01, minDivine: nil, stackDivine: nil, exaltedPerDivine: 100, verdict: .trash,
                           listings: [], listingDivine: [:], total: 3, queryId: nil, webURL: nil, plan: nil, note: nil,
                           fetchedAt: now.addingTimeInterval(-42 * 60), fromCache: false)
        XCTAssertNil(q.cacheLabel(now: now))
        q.fromCache = true
        XCTAssertEqual(q.cacheLabel(now: now), "캐시(42분 전)")
        XCTAssertEqual(q.cacheLabel(now: q.fetchedAt.addingTimeInterval(30)), "캐시(1분 안)")
    }

    /// N5: 거래소 대기 중에도 내 장비 비교(로컬)는 나온다. 거래소 기록은 남지 않는다.
    func testWaitingStillShowsGear() throws {
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig(), gearFile: tempFile("my-gear.json"))
        _ = try p.rememberGear(try fixture("ko_magic_boots.txt"))
        let cand = try p.parse(try fixture("ko_rare_boots_advanced.txt"))
        let now = Date()
        let w = try XCTUnwrap(p.waiting(for: PriceError.rateLimited(seconds: 120), item: cand, now: now))
        XCTAssertEqual(w.until, now.addingTimeInterval(120))
        XCTAssertEqual(w.gear?.verdict, .better)
        XCTAssertNil(p.waiting(for: PriceError.notAnItem, item: cand), "대기 오류가 아니면 nil")
        XCTAssertNil(p.waiting(for: PriceError.rateLimited(seconds: 5), item: nil)?.gear)
        XCTAssertNil(p.limiterView.heardAt, "거래소를 부르지 않음")
    }

    /// N6: 조건을 푸는 두 번째 검색도 요청마다 pace(1/3 규칙)를 거친다
    func testPacedQuoteWaitsBeforeRelaxedSearch() async throws {
        let p = Pricer(dataDirectory: ParserTests.dataDir, config: PricerConfig())
        let item = try p.parse(try fixture("ko_rare_boots_advanced.txt"))
        let plan = QueryBuilder.plan(for: item, status: "securable")
        XCTAssertNotNil(plan.relaxed())
        func quote(total: Int) -> PriceQuote {
            PriceQuote(source: .trade, divine: nil, minDivine: nil, stackDivine: nil, exaltedPerDivine: 100, verdict: .unknown,
                       listings: [], listingDivine: [:], total: total, queryId: nil, webURL: nil, plan: nil, note: nil,
                       fetchedAt: Date(), fromCache: false)
        }
        var paced: [String] = []
        var asked: [SearchPlan] = []
        _ = try await Pricer.pacedQuote(plan, pace: { paced.append($0) }) { p in
            asked.append(p)
            return quote(total: asked.count == 1 ? 0 : 5)
        }
        XCTAssertEqual(paced, ["search", "fetch", "search", "fetch"])
        XCTAssertEqual(asked.count, 2)
        XCTAssertEqual(asked.last, plan.relaxed())
        // 첫 검색에 매물이 있으면 한 번만
        paced = []; asked = []
        _ = try await Pricer.pacedQuote(plan, pace: { paced.append($0) }) { p in asked.append(p); return quote(total: 3) }
        XCTAssertEqual(paced, ["search", "fetch"])
    }

    func testFairShownOnlyAfterLiveCheck() {
        var m = FairModel(tradeCategory: "armour.gloves", league: "L", fittedAt: Date(), sampleCount: 100, features: [],
                          pairs: [], highKeys: [], highWeight: 0, highMean: 0, cvError: 0.5, baselineError: 1.5,
                          evaluated: 40, enabled: true)
        XCTAssertFalse(m.usable, "표본 안 검증만으로는 켜지 않는다")
        m.live = .init(fairError: 1.2, baselineError: 1.0, evaluated: 20, checkedAt: Date())
        XCTAssertFalse(m.usable, "실시간에서 지면 끔")
        m.live = .init(fairError: 0.9, baselineError: 1.0, evaluated: 20, checkedAt: Date())
        XCTAssertTrue(m.usable)
        m.live = .init(fairError: 0.9, baselineError: 1.0, evaluated: 5, checkedAt: Date())
        XCTAssertFalse(m.usable, "실시간 비교가 10개 미만이면 끔")
    }

    func bootsModel(fittedAt: Date, weight: Double) -> FairModel {
        FairModel(tradeCategory: "armour.boots", league: "L", fittedAt: fittedAt, sampleCount: 100,
                  features: [.init(key: "# to maximum Life", scale: 100, weight: weight, mean: 0.3)],
                  pairs: [], highKeys: [], highWeight: 0, highMean: 0, cvError: 0.5, baselineError: 1.5,
                  evaluated: 40, enabled: true)
    }

    func testLiveCheckFileSurvivesWeightsRewrite() async throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("live-\(UUID().uuidString)")
        let weights = dir.appendingPathComponent("fair-weights.json")
        let l = FairLearner(fileURL: weights)
        let now = Date()
        let verified = bootsModel(fittedAt: now, weight: 2)
        await l.adopt(bootsModel(fittedAt: now, weight: 1)) // 앱이 비중 파일을 다시 쓴 상황(검증 정보 없음)
        var got = await l.model(for: "armour.boots", league: "L")
        XCTAssertNil(got?.live)
        await l.recordLive("armour.boots", league: "L", check: .init(fairError: 0.8, baselineError: 1.0, evaluated: 20, checkedAt: now),
                           model: verified)
        await l.adopt(bootsModel(fittedAt: now, weight: 1)) // 다시 써도 검증 파일은 그대로
        got = await l.model(for: "armour.boots", league: "L")
        XCTAssertEqual(got?.usable, true)
        XCTAssertEqual(got?.features.first?.weight, 2, "검증한 비중을 쓴다")
        // 다른 리그 검증은 쓰지 않는다
        await l.recordLive("armour.boots", league: "Other", check: .init(fairError: 0.8, baselineError: 1.0, evaluated: 20, checkedAt: now),
                           model: verified)
        got = await l.model(for: "armour.boots", league: "L")
        XCTAssertNil(got?.live)
        try? FileManager.default.removeItem(at: dir)
    }

    /// a5dba06 교차검증: 앱(다른 리그 항목 정리)과 CLI(검증 기록)가 같은 fair-live.json 을 동시에 고쳐 써도 기록이 사라지지 않는다
    func testLiveFileConcurrentWritersKeepEveryEntry() async throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("live-\(UUID().uuidString)")
        let weights = dir.appendingPathComponent("fair-weights.json")
        let cli = FairLearner(fileURL: weights)
        let app = FairLearner(fileURL: weights)
        let m = ringModel(live: nil)
        let n = 150
        await withTaskGroup(of: Void.self) { g in
            g.addTask { for i in 0..<n { await cli.recordLive("c\(i)", league: "L", check: Self.passed, model: m) } }
            g.addTask {
                for i in 0..<n {
                    await app.recordLive("o\(i)", league: "Other", check: Self.passed, model: m)
                    _ = await app.model(for: "armour.boots", league: "L") // 다른 리그 항목 정리
                }
            }
        }
        let all = FairLearner.readLive(dir.appendingPathComponent("fair-live.json"))
        XCTAssertEqual(all.keys.filter { $0.hasPrefix("c") }.count, n, "CLI 기록 유실")
        XCTAssertTrue(all.keys.filter { $0.hasPrefix("o") }.isEmpty, "다른 리그 항목이 되살아남")
        try? FileManager.default.removeItem(at: dir)
    }

    /// 0a0ddd0 교차검증: 다른 쪽이 잠금을 쥐고 멈춰도 오래 기다리지 않고 쓰지 않고 넘어간다. 못 쓰면 false.
    func testLiveLockGivesUpQuicklyAndReportsFailure() async throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("live-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let liveURL = dir.appendingPathComponent("fair-live.json")
        let l = FairLearner(fileURL: dir.appendingPathComponent("fair-weights.json"))
        let m = ringModel(live: nil)
        let first = await l.recordLive("accessory.ring", league: "L", check: Self.passed, model: m)
        XCTAssertTrue(first)
        // 다른 프로세스가 잠금을 쥔 채 멈춘 상황
        let fd = open(dir.appendingPathComponent("fair-live.lock").path, O_CREAT | O_RDWR, 0o644)
        XCTAssertEqual(flock(fd, LOCK_EX), 0)
        let t0 = Date()
        let ok = await l.recordLive("armour.boots", league: "L", check: Self.passed, model: m)
        XCTAssertFalse(ok, "잠금을 못 잡으면 실패를 알린다")
        XCTAssertLessThan(Date().timeIntervalSince(t0), 1, "오래 기다리지 않는다")
        XCTAssertNil(FairLearner.readLive(liveURL)["armour.boots"])
        // 앱 조회(리그가 바뀌어 다른 리그 항목을 지우려는 경로)도 멈추지 않고, 잠금을 못 잡았으니 지우지 않는다
        let t1 = Date()
        _ = await l.model(for: "accessory.ring", league: "Other")
        XCTAssertLessThan(Date().timeIntervalSince(t1), 1)
        XCTAssertNotNil(FairLearner.readLive(liveURL)["accessory.ring"])
        // 풀리면 쓴다
        flock(fd, LOCK_UN)
        close(fd)
        let ok2 = await l.recordLive("armour.boots", league: "L", check: Self.passed, model: m)
        XCTAssertTrue(ok2)
        XCTAssertNotNil(FairLearner.readLive(liveURL)["armour.boots"])
        // 검증 파일 위치가 없으면(파일 없이 만든 학습기) 실패
        let none = await FairLearner(fileURL: nil).recordLive("accessory.ring", league: "L", check: Self.passed, model: m)
        XCTAssertFalse(none)
        try? FileManager.default.removeItem(at: dir)
    }

    /// 24fb7f0 설치본 결함: 검증 결과가 앱 메모리의 다른(예전) 비중에 붙었다. 이제 검증한 비중으로만 켠다.
    func testLiveCheckUsesOnlyVerifiedWeights() async throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("live-\(UUID().uuidString)")
        let l = FairLearner(fileURL: dir.appendingPathComponent("fair-weights.json"))
        let now = Date()
        // 앱 메모리에는 예전 비중(실시간에서 졌던 것)
        await l.adopt(bootsModel(fittedAt: now.addingTimeInterval(-7_200), weight: 1))
        // 예전 형식 검증(비중 없음)은 쓰지 않는다
        let legacy = #"{"armour.boots":{"league":"L","check":{"fairError":0.8,"baselineError":1.0,"evaluated":20,"checkedAt":"\#(ISO8601DateFormatter().string(from: now))"}}}"#
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        try Data(legacy.utf8).write(to: dir.appendingPathComponent("fair-live.json"))
        var got = await l.model(for: "armour.boots", league: "L", now: now)
        XCTAssertNotNil(got)
        XCTAssertNil(got?.live, "어느 비중을 검증했는지 모르는 결과")
        XCTAssertEqual(got?.usable, false)
        // 검증한 비중과 함께 기록하면 그 비중으로 켠다
        await l.recordLive("armour.boots", league: "L", check: .init(fairError: 0.8, baselineError: 1.0, evaluated: 20, checkedAt: now),
                           model: bootsModel(fittedAt: now, weight: 3))
        got = await l.model(for: "armour.boots", league: "L", now: now.addingTimeInterval(60))
        XCTAssertEqual(got?.usable, true)
        XCTAssertEqual(got?.features.first?.weight, 3)
        // 앱이 다시 배워도 7일 동안은 검증한 비중을 쓰고, 지나면 새 비중으로 돌아가 꺼진다
        await l.adopt(bootsModel(fittedAt: now.addingTimeInterval(3 * 86_400), weight: 5))
        got = await l.model(for: "armour.boots", league: "L", now: now.addingTimeInterval(4 * 86_400))
        XCTAssertEqual(got?.features.first?.weight, 3)
        got = await l.model(for: "armour.boots", league: "L", now: now.addingTimeInterval(8 * 86_400))
        XCTAssertEqual(got?.features.first?.weight, 5)
        XCTAssertNil(got?.live)
        try? FileManager.default.removeItem(at: dir)
    }

    func testSaleAdvice() {
        let ls = (1...6).map { Listing(id: "l\($0)", amount: Double($0), currency: "divine", indexed: nil, account: "s",
                                       itemLevel: nil, corrupted: false, mods: [], stock: nil) }
        let prices = Dictionary(uniqueKeysWithValues: ls.map { ($0.id, $0.amount) })
        var q = PriceQuote(source: .trade, divine: 3, minDivine: 1, stackDivine: nil, exaltedPerDivine: 100, verdict: .valuable,
                           listings: ls, listingDivine: prices, total: 6, queryId: "q", webURL: nil, plan: nil, note: nil,
                           fetchedAt: Date(), fromCache: false)
        XCTAssertEqual(SaleAdvice.make(q), SaleAdvice(quick: 2, fair: 3, fromEstimate: false))
        q.fair = .ready(FairEstimate(divine: 4, low: 1.5, high: 5, confidence: .medium, confidenceWhy: "", reasons: [],
                                     comps: 6, sampleCount: 100, fittedAt: Date(), improvement: 0.1))
        XCTAssertEqual(SaleAdvice.make(q), SaleAdvice(quick: 1.5, fair: 4, fromEstimate: true))
    }
}
