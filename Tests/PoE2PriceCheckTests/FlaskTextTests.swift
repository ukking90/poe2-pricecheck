import AppKit
import XCTest
@testable import PoE2PriceCheck
@testable import PriceCore

/// 플라스크·호신부 비교 글이 화면에서 말없이 잘리지 않는지. 뷰만 만들고 창은 띄우지 않는다.
@MainActor
final class FlaskTextTests: XCTestCase {
    nonisolated static let root = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
    nonisolated static let dataDir = root.appendingPathComponent("../../Resources/data").standardized

    func pricer() -> Pricer { Pricer(dataDirectory: Self.dataDir, config: PricerConfig()) }
    func fixture(_ name: String) throws -> String {
        try String(contentsOf: Self.root.appendingPathComponent("../PriceCoreTests/Fixtures/\(name).txt"), encoding: .utf8)
    }

    func labels(_ v: NSView) -> [NSTextField] { ((v as? NSTextField).map { [$0] } ?? []) + v.subviews.flatMap(labels) }

    /// 다 보이려면 줄이 더 필요한 글
    func clipped(_ l: NSTextField) -> Bool {
        let all = NSTextField(labelWithString: l.stringValue)
        all.font = l.font
        all.lineBreakMode = l.maximumNumberOfLines == 1 ? .byTruncatingTail : .byWordWrapping
        all.maximumNumberOfLines = l.maximumNumberOfLines == 1 ? 1 : 0
        all.preferredMaxLayoutWidth = l.preferredMaxLayoutWidth
        return all.fittingSize.height > l.fittingSize.height + 1 || (l.maximumNumberOfLines == 1 && all.fittingSize.width > 420)
    }

    func quote(_ i: ParsedItem, _ p: Pricer) -> PriceQuote {
        var q = PriceQuote(source: .trade, divine: 0.1, minDivine: nil, stackDivine: nil, exaltedPerDivine: 200, verdict: .sell, listings: [],
                           listingDivine: [:], total: 3, queryId: nil, webURL: nil, plan: nil, note: nil, fetchedAt: Date(), fromCache: false)
        q.flask = p.flaskResult(i)
        return q
    }

    /// 미리보기·상세에서 잘린 글이 있으면 끝에 "…"가 붙고, "내 것만"은 늘 줄 맨 앞에서 시작해 보인다
    func check(_ mine: String, _ other: String, file: StaticString = #filePath, line: UInt = #line) throws -> (preview: NSView, detail: NSView) {
        let p = pricer()
        _ = try p.rememberGear(mine)
        let i = try p.parse(other), q = quote(i, p)
        let preview = PreviewController().makeContent(.result(i, q)), detail = DetailWindowController().flaskView(try XCTUnwrap(q.flask))
        for (name, view) in [("미리보기", preview), ("상세", detail)] {
            let all = labels(view)
            for l in all where clipped(l) {
                XCTAssertTrue(l.maximumNumberOfLines == 1 || l.cell?.truncatesLastVisibleLine == true, "\(name): 표시 없이 잘림 — \(l.stringValue)", file: file, line: line)
            }
            XCTAssertTrue(all.contains { $0.stringValue.hasPrefix("내 것만") }, "\(name): 내 것만 있는 옵션이 자기 줄에 없음", file: file, line: line)
        }
        return (preview, detail)
    }

    /// 옵션이 많은 고유 ↔ 문구가 긴 옵션 두 개짜리 마법. 상세에서는 하나도 잘리지 않는다
    func testLongOptionsAreNotCutSilently() throws {
        let unique = try fixture("ko_life_flask_unique_advanced"), magic = try fixture("ko_life_flask_magic_long")
        for (mine, other) in [(magic, unique), (unique, magic)] {
            let v = try check(mine, other)
            XCTAssertEqual(labels(v.detail).filter(clipped).map(\.stringValue), [], "상세에서는 다 보여야 함")
        }
    }

    /// 생명력 플라스크의 최고 등급 옵션으로 만든 짝 모두: 미리보기에서 하나도 잘리지 않는다
    func testEveryMagicPairFitsInPreview() throws {
        let p = pricer()
        let opts = try XCTUnwrap(p.flaskGuide.table?.options["lifeFlask"])
        let ko = try p.store.data(for: .ko)
        // 옵션 → 한국어 줄(값은 최고 값)
        func text(_ o: FlaskGuide.Option) throws -> String {
            try o.stats.map { s in
                let v = s.best?[1] ?? 0
                let hit = try XCTUnwrap(ko.statIndex(ref: s.ref).flatMap { ko.text(statIndex: $0) }, s.ref)
                // 사전의 대표 문구는 늘어나는 쪽이라 줄어드는 값이면 반대말로
                let line = v < 0 ? hit.replacingOccurrences(of: "증가", with: "감소") : hit
                return line.replacingOccurrences(of: "#", with: v == v.rounded() ? String(Int(abs(v))) : String(abs(v)))
            }.joined(separator: "\n")
        }
        func item(_ a: FlaskGuide.Option, _ b: FlaskGuide.Option) throws -> ParsedItem {
            let i = try p.parse("""
            아이템 종류: 생명력 플라스크
            아이템 희귀도: 마법
            극한의 생명력 플라스크
            --------
            3초 동안 920 생명력 회복
            사용 시 충전 75 중 10 소모
            --------
            아이템 레벨: 84
            --------
            \(try text(a))
            \(try text(b))
            """)
            XCTAssertEqual(i.mods.count, a.stats.count + b.stats.count)
            return i
        }
        let pre = opts.filter { $0.gen == "prefix" }, suf = opts.filter { $0.gen == "suffix" }
        let items = try pre.flatMap { a in try suf.map { try item(a, $0) } }
        XCTAssertEqual(items.count, 35)
        var pairs = 0, bad: [String] = []
        for m in items {
            for i in items where i.mods != m.mods {
                pairs += 1
                var q = quote(i, p)
                q.flask = FlaskCompare.compare(i, gear: [.lifeFlask: m], guide: p.flaskGuide)
                let cut = labels(PreviewController().makeContent(.result(i, q))).filter(clipped)
                if !cut.isEmpty { bad.append(cut[0].stringValue) }
            }
        }
        XCTAssertEqual(bad.count, 0, "\(pairs)짝 가운데 \(bad.count)짝 잘림. 예: \(bad.first ?? "")")
    }
}
