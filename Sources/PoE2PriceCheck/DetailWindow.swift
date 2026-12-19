import AppKit
import PriceCore

/// 상세 창(AppKit). 캐시를 쓰지 않고 열 때·다시 검색할 때마다 거래소에 새로 묻는다.
/// SwiftUI 대신 AppKit 으로 짠 이유: SwiftUI 창을 한 번 열면 앱 메모리가 약 16MB 늘고 닫아도 돌아오지 않았다(실측).
/// 쓸 때만 만들고, 닫으면 창·뷰·상태를 모두 놓는다.
@MainActor
final class DetailWindowController: NSObject, NSWindowDelegate {
    private var panel: NSPanel?
    private var item: ParsedItem?
    private var pricer: Pricer?
    private var quote: PriceQuote?
    private var plan: SearchPlan?
    private var loading = false
    private var error: String?
    /// 조회가 실패해도(차단 등) 보이는 내 장비 비교(로컬 계산, 교차검증 N5)
    private var localGear: GearResult?
    private var localFlask: FlaskResult?
    private var dirty = false
    private var searchTask: Task<Void, Never>?
    var onClosed: (() -> Void)?

    static let width: CGFloat = 440
    static let height: CGFloat = 640

    func open(item: ParsedItem, pricer: Pricer, near point: NSPoint) {
        searchTask?.cancel()
        self.item = item
        self.pricer = pricer
        quote = nil
        plan = nil
        error = nil
        localGear = nil
        localFlask = nil
        dirty = false
        loading = false

        let p = panel ?? makePanel()
        panel = p
        let screen = NSScreen.screens.first { NSMouseInRect(point, $0.frame, false) } ?? NSScreen.main
        if let f = screen?.visibleFrame ?? screen?.frame {
            // 마우스 반대편에 띄워 템을 가리지 않게
            let x = point.x > f.midX ? f.minX + 40 : f.maxX - Self.width - 40
            p.setFrameOrigin(NSPoint(x: x, y: f.midY - Self.height / 2))
        }
        search(usePlan: false)
        p.orderFrontRegardless()
    }

    func close() { panel?.close() }

    func windowWillClose(_ notification: Notification) {
        searchTask?.cancel()
        searchTask = nil
        panel?.contentView = nil
        panel = nil
        item = nil
        pricer = nil
        quote = nil
        plan = nil
        onClosed?()
    }

    // MARK: - 동작

    private func search(usePlan: Bool) {
        guard let item, let pricer, !loading else { return }
        loading = true
        error = nil
        render()
        let p = usePlan ? plan : nil
        searchTask = Task { [weak self] in
            do {
                let q = try await pricer.detail(item, plan: p)
                guard let self, !Task.isCancelled else { return }
                self.quote = q
                if let qp = q.plan { self.plan = qp }
                self.dirty = false
            } catch {
                guard let self, !Task.isCancelled else { return }
                self.error = error.localizedDescription
                if self.quote == nil {
                    self.localGear = pricer.gearResult(item)
                    self.localFlask = pricer.flaskResult(item)
                }
            }
            self?.loading = false
            self?.render()
        }
    }

    @objc private func researchPressed() { search(usePlan: true) }
    @objc private func closePressed() { close() }
    @objc private func openWebPressed() { if let u = quote?.webURL { NSWorkspace.shared.open(u) } }

    @objc private func filterToggled(_ sender: NSButton) {
        guard let id = sender.identifier?.rawValue, let i = plan?.filters.firstIndex(where: { $0.id == id }) else { return }
        plan?.filters[i].enabled = sender.state == .on
        dirty = true
        render()
    }

    @objc private func statusChanged(_ sender: NSSegmentedControl) {
        plan?.status = ["securable", "online", "any"][max(0, sender.selectedSegment)]
        dirty = true
        render()
    }

    // MARK: - 그리기
    // simplified: 상태가 바뀔 때마다 내용 전체를 다시 만든다(뷰 수십 개라 가볍다). 그래서 조건을 바꾸면 매물 목록 스크롤이 맨 위로 돌아간다.
    //             불편하면 머리줄·조건·목록을 따로 두고 바뀐 부분만 갈아 끼우면 된다.

    private func makePanel() -> NSPanel {
        let p = NSPanel(contentRect: NSRect(x: 0, y: 0, width: Self.width, height: Self.height),
                        styleMask: [.titled, .closable, .nonactivatingPanel, .fullSizeContentView, .utilityWindow],
                        backing: .buffered, defer: true)
        p.titleVisibility = .hidden
        p.titlebarAppearsTransparent = true
        p.level = .floating
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        p.isReleasedWhenClosed = false
        p.hidesOnDeactivate = false
        p.isMovableByWindowBackground = true
        p.delegate = self
        return p
    }

    private func render() {
        guard let panel, let item else { return }
        let root = NSStackView()
        root.orientation = .vertical
        root.alignment = .leading
        root.spacing = 10
        root.edgeInsets = NSEdgeInsets(top: 28, left: 14, bottom: 14, right: 14)

        root.addArrangedSubview(header(item))
        if let q = quote, let s = saleView(q) { root.addArrangedSubview(s) }
        if let q = quote, let f = fairView(q) { root.addArrangedSubview(f) }
        let gears = (quote?.gear ?? localGear)?.all ?? []
        for (i, g) in gears.enumerated() {
            // 무기 1번·2번을 다 보일 때는 매물 목록이 눌리지 않게 줄을 줄이고 출처 줄은 마지막에 한 번만
            root.addArrangedSubview(gearView(g, rows: gears.count > 1 ? 3 : 6, source: i == gears.count - 1))
        }
        let flask = (quote?.flask ?? localFlask).map(flaskView)
        if let flask { root.addArrangedSubview(Self.fitted(flask)) }
        if let plan { root.addArrangedSubview(filtersView(plan)) }
        let sep = NSBox()
        sep.boxType = .separator
        root.addArrangedSubview(sep)
        let list = listingsView()
        root.addArrangedSubview(list)
        root.addArrangedSubview(footer())

        for v in root.arrangedSubviews {
            v.translatesAutoresizingMaskIntoConstraints = false
            v.widthAnchor.constraint(equalTo: root.widthAnchor, constant: -28).isActive = true
        }
        list.setContentHuggingPriority(.defaultLow, for: .vertical)
        list.setContentCompressionResistancePriority(.defaultLow, for: .vertical)
        // 옵션이 많은 고유 플라스크여도 매물 목록은 남긴다(모자란 높이는 비교 칸이 스크롤로 내놓음)
        if flask != nil { list.heightAnchor.constraint(greaterThanOrEqualToConstant: 90).isActive = true }

        let container = NSView(frame: NSRect(x: 0, y: 0, width: Self.width, height: Self.height))
        root.translatesAutoresizingMaskIntoConstraints = false
        container.addSubview(root)
        NSLayoutConstraint.activate([
            root.leadingAnchor.constraint(equalTo: container.leadingAnchor),
            root.trailingAnchor.constraint(equalTo: container.trailingAnchor),
            root.topAnchor.constraint(equalTo: container.topAnchor),
            root.bottomAnchor.constraint(equalTo: container.bottomAnchor),
            container.widthAnchor.constraint(equalToConstant: Self.width),
            container.heightAnchor.constraint(equalToConstant: Self.height),
        ])
        panel.contentView = container
    }

    private func header(_ item: ParsedItem) -> NSView {
        let row = NSStackView()
        row.orientation = .horizontal
        row.alignment = .top
        row.spacing = 10
        if let q = quote { row.addArrangedSubview(Self.badge(q.verdict)) }

        let texts = NSStackView()
        texts.orientation = .vertical
        texts.alignment = .leading
        texts.spacing = 2
        texts.addArrangedSubview(Self.label(item.displayName, size: 13, weight: .semibold))
        if let q = quote {
            texts.addArrangedSubview(Self.label(q.headline, size: 17, weight: .bold,
                                                color: q.verdict == .valuable ? .systemOrange : .labelColor))
            texts.addArrangedSubview(Self.label(sourceLine(q), size: 11, color: .secondaryLabelColor))
            if let n = q.note { texts.addArrangedSubview(Self.label(n, size: 11, color: .secondaryLabelColor)) }
            if let check = q.checkLine {
                texts.addArrangedSubview(Self.label(check,
                                                    size: 11, weight: .semibold, color: .systemOrange))
            }
        } else if loading {
            texts.addArrangedSubview(Self.label("거래소에 실시간 조회 중…", size: 12, color: .secondaryLabelColor))
        }
        if let e = error { texts.addArrangedSubview(Self.label(e, size: 12, color: .systemRed)) }
        row.addArrangedSubview(texts)

        let spacer = NSView()
        spacer.setContentHuggingPriority(.init(1), for: .horizontal)
        row.addArrangedSubview(spacer)
        let close = NSButton(image: NSImage(systemSymbolName: "xmark.circle.fill", accessibilityDescription: "닫기")!,
                             target: self, action: #selector(closePressed))
        close.isBordered = false
        close.contentTintColor = .secondaryLabelColor
        close.toolTip = "닫기"
        close.setAccessibilityLabel("닫기")
        row.addArrangedSubview(close)
        return row
    }

    /// 적정가 칸: 값·범위·믿음, 값을 만든 옵션 3개, 배운 근거
    private func fairView(_ q: PriceQuote) -> NSView? {
        let box = NSStackView()
        box.orientation = .vertical
        box.alignment = .leading
        box.spacing = 2
        switch q.fair {
        case .notApplicable:
            return nil
        case .ready(let e):
            box.addArrangedSubview(Self.label("적정가 \(q.text(e.divine))  (\(q.text(e.low)) ~ \(q.text(e.high)))",
                                              size: 15, weight: .bold, color: .systemTeal))
            box.addArrangedSubview(Self.label("믿을 만함 \(e.confidence.rawValue) — \(e.confidenceWhy)", size: 11,
                                              color: .secondaryLabelColor))
            if !e.reasons.isEmpty {
                box.addArrangedSubview(Self.label("값을 만든 옵션(보통 템과 비교)", size: 11, weight: .semibold))
            }
            for r in e.reasons {
                let pct = Int((r.effect * 100).rounded())
                let row = NSStackView()
                row.orientation = .horizontal
                row.spacing = 6
                let tag = Self.label(pct >= 0 ? "+\(pct)%" : "\(pct)%", size: 12, weight: .bold,
                                     color: pct >= 0 ? .systemGreen : .systemRed)
                tag.widthAnchor.constraint(equalToConstant: 52).isActive = true
                tag.alignment = .right
                row.addArrangedSubview(tag)
                row.addArrangedSubview(Self.label(r.label, size: 12))
                box.addArrangedSubview(row)
            }
            let f = DateFormatter()
            f.dateFormat = "M/d HH:mm"
            var basis = "매물 \(e.comps)개를 배운 비중으로 보정 · 표본 \(e.sampleCount)개로 \(f.string(from: e.fittedAt)) 배움"
            if e.improvement > 0 { basis += " · 지금 방식보다 오차 \(Int((e.improvement * 100).rounded()))% 작음" }
            box.addArrangedSubview(Self.label(basis, size: 10, color: .tertiaryLabelColor))
        default:
            guard let line = PreviewController.fairLine(q) else { return nil }
            box.addArrangedSubview(Self.label(line, size: 12, color: .secondaryLabelColor))
        }
        return box
    }

    /// 판매가 추천: 빨리 팔리는 가격 / 적정가
    private func saleView(_ q: PriceQuote) -> NSView? {
        guard let s = q.sale else { return nil }
        let box = NSStackView()
        box.orientation = .vertical
        box.alignment = .leading
        box.spacing = 1
        if q.saleIsReferenceOnly {
            // "확인 필요": 값이 과소평가일 수 있어 싸게 내놓지 않게 참고용으로만
            box.addArrangedSubview(Self.label("판매 추천(참고용 — 확인 필요라 싸게 내놓기 전에 위 까닭을 확인): 빨리 팔림 \(q.text(s.quick)) · 적정가 \(q.text(s.fair))",
                                              size: 12, color: .systemOrange))
        } else {
            box.addArrangedSubview(Self.label("판매 추천: 빨리 팔림 \(q.text(s.quick)) · 적정가 \(q.text(s.fair))", size: 14, weight: .bold))
        }
        box.addArrangedSubview(Self.label(s.fromEstimate
            ? "빨리 = 비슷한 매물 싼 쪽 두 번째와 적정가 범위 아래쪽 중 낮은 값 · 적정가 = 배운 비중으로 보정한 값"
            : "빨리 = 비슷한 매물 싼 쪽 두 번째 · 적정가 = 싼 5개의 가운데(이 종류는 적정가 추정 전·꺼 둠)",
            size: 10, color: .tertiaryLabelColor))
        return box
    }

    /// 내 장비와 비교(로컬): 항목별 지금 → 이 템, 저항 합계 변화
    private func gearView(_ g: GearResult, rows limit: Int = 6, source: Bool = true) -> NSView {
        let box = NSStackView()
        box.orientation = .vertical
        box.alignment = .leading
        box.spacing = 2
        guard let v = g.verdict else {
            box.addArrangedSubview(Self.label(g.line + " \(Settings.shared.rememberHotKey.display)", size: 12, color: .secondaryLabelColor))
            return box
        }
        let pts = Int(g.score.rounded())
        box.addArrangedSubview(Self.label("내 장비 대비(\(g.slot.label)\(g.slot == .ring1 || g.slot == .ring2 || g.slot == .weapon || g.slot == .weapon2 ? " 대신" : "")): \(v.rawValue)  (\(pts >= 0 ? "+" : "")\(pts)점)",
                                          size: 13, weight: .bold, color: PreviewController.gearColor(v)))
        func num(_ x: Double) -> String { x == x.rounded() ? String(Int(x)) : String(format: "%.1f", x) }
        for r in g.rows.prefix(limit) {
            let row = NSStackView()
            row.orientation = .horizontal
            row.spacing = 6
            let tag = Self.label("\(r.points >= 0 ? "+" : "")\(Int(r.points.rounded()))점", size: 11, weight: .bold,
                                 color: r.points >= 0 ? .systemGreen : .systemRed)
            tag.widthAnchor.constraint(equalToConstant: 52).isActive = true
            tag.alignment = .right
            row.addArrangedSubview(tag)
            row.addArrangedSubview(Self.label("\(r.label)  \(num(r.current)) → \(num(r.candidate))", size: 12))
            box.addArrangedSubview(row)
        }
        let res = g.resists.map { "\($0.label.split(separator: " ").first ?? "") \(num($0.before))→\(num($0.after))" }.joined(separator: " · ")
        let offset = Settings.shared.resistOffset.isEmpty ? "장비 합계만" : "캐릭터 창 값으로 보정"
        box.addArrangedSubview(Self.label("저항 합계: \(res) (상한 \(num(g.cap))%, \(offset))", size: 11, color: .secondaryLabelColor))
        if source, let p = pricer?.profile {
            box.addArrangedSubview(Self.label("기준: Maxroll \(p.label) 가이드 \(p.sources.count)개(\(p.checked) 확인) · 점수 비중은 추정",
                                              size: 10, color: .tertiaryLabelColor))
        }
        return box
    }

    /// 플라스크·호신부(로컬): 내 것과 다른 점, 이 템 옵션의 지금 값과 최고 값, 많이 쓴 종류. 점수와 판정은 없다
    func flaskView(_ f: FlaskResult) -> NSView {
        let box = NSStackView()
        box.orientation = .vertical
        box.alignment = .leading
        box.spacing = 2
        let width = Self.width - 28 - 18 // 18: 넘칠 때 나오는 스크롤 막대 자리
        for (i, line) in f.lines.enumerated() {
            // 내 것만 있는 옵션은 여기 말고는 볼 곳이 없으므로 줄 수를 막지 않는다
            box.addArrangedSubview(Self.wrapped(line + (f.missing ? " \(Settings.shared.rememberHotKey.display)" : ""), size: 12, width: width, lines: 0,
                                                weight: i == 0 && !f.missing ? .bold : .regular, color: f.missing ? .secondaryLabelColor : .labelColor))
        }
        if !f.options.isEmpty {
            box.addArrangedSubview(Self.label("이 템의 옵션 — 지금 값과 최고 값", size: 11, weight: .semibold, color: .secondaryLabelColor))
            for o in f.options { box.addArrangedSubview(Self.wrapped(o, size: 12, width: width)) }
        }
        if let p = f.popular { box.addArrangedSubview(Self.popularView(p, width: width)) }
        return box
    }

    /// 상위권이 많이 쓴 종류와 내게 없는 종류(상세와 내 장비 창이 같이 쓴다)
    static func popularView(_ p: FlaskPopular, width: CGFloat, source: Bool = true) -> NSView {
        let box = NSStackView()
        box.orientation = .vertical
        box.alignment = .leading
        box.spacing = 1
        box.addArrangedSubview(wrapped(p.title, size: 11, width: width, weight: .semibold, color: .secondaryLabelColor))
        box.addArrangedSubview(wrapped(p.kinds, size: 12, width: width))
        box.addArrangedSubview(wrapped(p.missing, size: 12, width: width, weight: .semibold))
        if source { box.addArrangedSubview(wrapped(p.source, size: 10, width: width, color: .tertiaryLabelColor)) }
        return box
    }

    private func sourceLine(_ q: PriceQuote) -> String {
        var s = "실시간 · \(q.source.rawValue)"
        if let t = q.total { s += " \(t)건" }
        let f = DateFormatter()
        f.dateFormat = "HH:mm:ss"
        return s + " · " + f.string(from: q.fetchedAt)
    }

    private func filtersView(_ plan: SearchPlan) -> NSView {
        let box = NSStackView()
        box.orientation = .vertical
        box.alignment = .leading
        box.spacing = 4

        let top = NSStackView()
        top.orientation = .horizontal
        top.addArrangedSubview(Self.label("검색 조건", size: 12, weight: .bold))
        let spacer = NSView()
        spacer.setContentHuggingPriority(.init(1), for: .horizontal)
        top.addArrangedSubview(spacer)
        let seg = NSSegmentedControl(labels: ["즉시 구매", "접속 중", "전체"], trackingMode: .selectOne,
                                     target: self, action: #selector(statusChanged(_:)))
        seg.selectedSegment = ["securable", "online", "any"].firstIndex(of: plan.status) ?? 0
        seg.controlSize = .small
        top.addArrangedSubview(seg)
        box.addArrangedSubview(top)
        top.translatesAutoresizingMaskIntoConstraints = false
        top.widthAnchor.constraint(equalTo: box.widthAnchor).isActive = true

        let rows = NSStackView()
        rows.orientation = .vertical
        rows.alignment = .leading
        rows.spacing = 2
        if plan.filters.isEmpty {
            rows.addArrangedSubview(Self.label("옵션 조건 없음(이름·바탕 템으로 검색)", size: 11, color: .secondaryLabelColor))
        }
        for f in plan.filters {
            var title = f.label
            if let m = f.min { title += "   ≥ \(Self.fmt(SearchPlan.round(m)))" }
            if let m = f.max { title += "   ≤ \(Self.fmt(SearchPlan.round(m)))" }
            let cb = NSButton(checkboxWithTitle: title, target: self, action: #selector(filterToggled(_:)))
            cb.state = f.enabled ? .on : .off
            cb.identifier = NSUserInterfaceItemIdentifier(f.id)
            cb.font = .systemFont(ofSize: 11)
            cb.lineBreakMode = .byTruncatingTail
            rows.addArrangedSubview(cb)
        }
        let scroll = Self.scroll(rows)
        let h = min(CGFloat(max(plan.filters.count, 1)) * 20 + 4, 150)
        scroll.heightAnchor.constraint(equalToConstant: h).isActive = true
        box.addArrangedSubview(scroll)
        scroll.widthAnchor.constraint(equalTo: box.widthAnchor).isActive = true
        return box
    }

    private func listingsView() -> NSView {
        let rows = NSStackView()
        rows.orientation = .vertical
        rows.alignment = .leading
        rows.spacing = 4
        let rel = RelativeDateTimeFormatter()
        rel.locale = Locale(identifier: "ko_KR")
        rel.unitsStyle = .short
        if let q = quote {
            for l in q.listings {
                let r = NSStackView()
                r.orientation = .horizontal
                r.alignment = .firstBaseline
                r.spacing = 8
                let price = Self.label("\(Self.fmt(l.amount)) \(Money.shortName(l.currency))", size: 13, weight: .bold)
                price.widthAnchor.constraint(equalToConstant: 92).isActive = true
                r.addArrangedSubview(price)
                if let d = q.listingDivine[l.id] {
                    let conv = Self.label("≈ \(q.text(d))", size: 11, color: .secondaryLabelColor)
                    conv.widthAnchor.constraint(equalToConstant: 84).isActive = true
                    r.addArrangedSubview(conv)
                }
                if let s = l.stock { r.addArrangedSubview(Self.label("재고 \(s)", size: 11, color: .secondaryLabelColor)) }
                if let lv = l.itemLevel { r.addArrangedSubview(Self.label("iLv \(lv)", size: 11, color: .secondaryLabelColor)) }
                let spacer = NSView()
                spacer.setContentHuggingPriority(.init(1), for: .horizontal)
                r.addArrangedSubview(spacer)
                if let d = l.indexed { r.addArrangedSubview(Self.label(rel.localizedString(for: d, relativeTo: Date()), size: 11, color: .secondaryLabelColor)) }
                r.toolTip = l.mods.joined(separator: "\n")
                rows.addArrangedSubview(r)
                r.translatesAutoresizingMaskIntoConstraints = false
                r.widthAnchor.constraint(equalTo: rows.widthAnchor).isActive = true
            }
            if q.listings.isEmpty, !loading {
                rows.addArrangedSubview(Self.label("매물 없음 — 조건을 끄고 다시 검색해 보세요", size: 12, color: .secondaryLabelColor))
            }
        }
        return Self.scroll(rows)
    }

    private func footer() -> NSView {
        let row = NSStackView()
        row.orientation = .horizontal
        row.spacing = 8
        let again = NSButton(title: dirty ? "바뀐 조건으로 다시 검색" : "다시 검색", target: self, action: #selector(researchPressed))
        again.image = NSImage(systemSymbolName: "arrow.clockwise", accessibilityDescription: nil)
        again.imagePosition = .imageLeading
        again.isEnabled = !loading
        row.addArrangedSubview(again)
        if loading {
            let spin = NSProgressIndicator()
            spin.style = .spinning
            spin.controlSize = .small
            spin.startAnimation(nil)
            row.addArrangedSubview(spin)
        }
        let spacer = NSView()
        spacer.setContentHuggingPriority(.init(1), for: .horizontal)
        row.addArrangedSubview(spacer)
        if quote?.webURL != nil {
            row.addArrangedSubview(NSButton(title: "거래소 웹에서 열기", target: self, action: #selector(openWebPressed)))
        }
        return row
    }

    // MARK: - 도우미

    static func label(_ s: String, size: CGFloat, weight: NSFont.Weight = .regular, color: NSColor = .labelColor) -> NSTextField {
        let l = NSTextField(labelWithString: s)
        l.font = .systemFont(ofSize: size, weight: weight)
        l.textColor = color
        l.lineBreakMode = .byTruncatingTail
        l.maximumNumberOfLines = 1
        l.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        return l
    }

    /// 폭을 넘으면 다음 줄로 넘기는 글. lines 줄도 넘으면 끝에 "…"(0 이면 막지 않음)
    static func wrapped(_ s: String, size: CGFloat, width: CGFloat, lines: Int = 3, weight: NSFont.Weight = .regular, color: NSColor = .labelColor) -> NSTextField {
        let l = label(s, size: size, weight: weight, color: color)
        l.lineBreakMode = .byWordWrapping
        l.maximumNumberOfLines = lines
        l.cell?.truncatesLastVisibleLine = true
        l.preferredMaxLayoutWidth = width
        return l
    }

    static func badge(_ v: Verdict) -> NSView {
        let l = NSTextField(labelWithString: v.label)
        l.font = .systemFont(ofSize: v == .valuable ? 16 : 13, weight: .heavy)
        l.textColor = .white
        let box = NSView()
        box.wantsLayer = true
        box.layer?.cornerRadius = 6
        box.layer?.backgroundColor = PreviewController.color(v).cgColor
        l.translatesAutoresizingMaskIntoConstraints = false
        box.addSubview(l)
        NSLayoutConstraint.activate([
            l.leadingAnchor.constraint(equalTo: box.leadingAnchor, constant: 8),
            l.trailingAnchor.constraint(equalTo: box.trailingAnchor, constant: -8),
            l.topAnchor.constraint(equalTo: box.topAnchor, constant: 4),
            l.bottomAnchor.constraint(equalTo: box.bottomAnchor, constant: -4),
        ])
        return box
    }

    /// 위에서부터 쌓이는 세로 스크롤
    static func scroll(_ content: NSView) -> NSScrollView {
        let doc = FlippedView()
        content.translatesAutoresizingMaskIntoConstraints = false
        doc.addSubview(content)
        let sv = NSScrollView()
        sv.drawsBackground = false
        sv.hasVerticalScroller = true
        sv.autohidesScrollers = true
        sv.documentView = doc
        doc.translatesAutoresizingMaskIntoConstraints = false
        NSLayoutConstraint.activate([
            content.leadingAnchor.constraint(equalTo: doc.leadingAnchor),
            content.trailingAnchor.constraint(equalTo: doc.trailingAnchor),
            content.topAnchor.constraint(equalTo: doc.topAnchor),
            content.bottomAnchor.constraint(equalTo: doc.bottomAnchor),
            doc.widthAnchor.constraint(equalTo: sv.contentView.widthAnchor),
            doc.topAnchor.constraint(equalTo: sv.contentView.topAnchor),
            doc.leadingAnchor.constraint(equalTo: sv.contentView.leadingAnchor),
        ])
        return sv
    }

    /// 자리가 있으면 내용 높이 그대로, 모자라면 줄어들며 스크롤 막대가 보인다(더 있다는 표시)
    static func fitted(_ content: NSView) -> NSScrollView {
        let sv = scroll(content)
        sv.scrollerStyle = .legacy
        let h = sv.heightAnchor.constraint(equalTo: content.heightAnchor)
        h.priority = .init(700) // 제목 등 다른 글(750)보다 먼저 줄어든다
        h.isActive = true
        sv.heightAnchor.constraint(lessThanOrEqualTo: content.heightAnchor).isActive = true
        return sv
    }

    static func fmt(_ v: Double) -> String {
        v == v.rounded() ? String(Int(v)) : String(format: "%.1f", v)
    }
}

final class FlippedView: NSView {
    override var isFlipped: Bool { true }
}
