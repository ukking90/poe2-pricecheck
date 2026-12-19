import AppKit
import PriceCore

/// 마우스 옆 아주 작은 미리보기(판정 배지 + 대표 가격 한 줄).
/// - 게임 포커스를 뺏지 않는 패널(nonactivating), 전체화면 게임 위에도 뜸
/// - 몇 초 뒤 / 마우스가 멀어지면 / Esc 로 사라짐. 클릭하면 상세보기
/// - 보일 때만 만들고, 닫으면 창과 감시(monitor)를 모두 해제
final class PreviewController {
    enum State {
        case loading(String)
        case result(ParsedItem, PriceQuote)
        case message(String)
        /// 거래소 한도 때문에 기다려야 함: 남은 초를 1초마다 줄여 보인다. 내 장비 비교는 로컬이라 같이 보인다.
        case waiting(until: Date, gear: GearResult?, flask: FlaskResult?)
        /// 고르기(무기 1번·2번, 호신부 1~3 칸): 버튼을 누르면 그 동작을 한다
        case choice(title: String, note: String?, options: [(label: String, run: () -> Void)])
    }

    var onClick: ((ParsedItem) -> Void)?
    private var panel: NSPanel?
    private var monitors: [Any] = []
    private var hideWork: DispatchWorkItem?
    private var anchor: NSPoint = .zero
    private var currentItem: ParsedItem?
    /// 대기 카운트다운(보이는 동안만 돈다)
    private var tick: Timer?
    private weak var countdownField: NSTextField?
    /// 고르기 버튼과 그 동작(보이는 동안만)
    private var choiceButtons: [NSButton] = []
    private var choiceTargets: [ChoiceTarget] = []

    var isVisible: Bool { panel != nil }

    func show(_ state: State, at point: NSPoint? = nil, autoHide: TimeInterval?) {
        if let point { anchor = point }
        let content = makeContent(state)
        if case .result(let item, _) = state { currentItem = item } else { currentItem = nil }

        let p = panel ?? makePanel()
        panel = p
        p.contentView = content
        let size = content.fittingSize
        p.setContentSize(size)
        p.setFrameOrigin(origin(for: size))
        p.orderFrontRegardless()
        installMonitors()
        tick?.invalidate()
        tick = nil
        if case .waiting(let until, _, _) = state { startCountdown(until) }

        hideWork?.cancel()
        if let autoHide {
            let w = DispatchWorkItem { [weak self] in self?.hide() }
            hideWork = w
            DispatchQueue.main.asyncAfter(deadline: .now() + autoHide, execute: w)
        }
    }

    func hide() {
        hideWork?.cancel()
        hideWork = nil
        tick?.invalidate()
        tick = nil
        monitors.forEach { NSEvent.removeMonitor($0) }
        monitors.removeAll()
        panel?.orderOut(nil)
        panel = nil
        currentItem = nil
        choiceButtons = []
        choiceTargets = []
    }

    // MARK: -

    static func waitText(_ until: Date, now: Date = Date()) -> String {
        let s = Int(until.timeIntervalSince(now).rounded(.up))
        return s > 0 ? "거래소 대기 \(s)초" : "이제 다시 조회할 수 있어요"
    }

    private func startCountdown(_ until: Date) {
        let t = Timer(timeInterval: 1, repeats: true) { [weak self] timer in
            guard let self, let field = self.countdownField else { timer.invalidate(); return }
            field.stringValue = Self.waitText(until)
            if until <= Date() { timer.invalidate() }
        }
        RunLoop.main.add(t, forMode: .common)
        tick = t
    }

    private func makePanel() -> NSPanel {
        let p = ClickPanel(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: true)
        p.level = .popUpMenu
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient, .ignoresCycle]
        p.isOpaque = false
        p.backgroundColor = .clear
        p.hasShadow = true
        p.hidesOnDeactivate = false
        p.isReleasedWhenClosed = false
        p.onClick = { [weak self, weak p] in
            // 고르기: 누른 자리의 버튼(패널이 클릭을 먼저 받으므로 위치로 찾는다)
            let at = p?.clickPoint ?? NSEvent.mouseLocation
            if let b = self?.choiceButtons.first(where: { $0.window?.convertToScreen($0.convert($0.bounds, to: nil)).contains(at) == true }) {
                b.performClick(nil)
                return
            }
            guard let self, let item = self.currentItem else { self?.hide(); return }
            self.hide()
            self.onClick?(item)
        }
        return p
    }

    private func origin(for size: NSSize) -> NSPoint {
        let screen = NSScreen.screens.first { NSMouseInRect(anchor, $0.frame, false) } ?? NSScreen.main
        let frame = screen?.frame ?? NSRect(x: 0, y: 0, width: 1440, height: 900)
        var x = anchor.x + 14
        var y = anchor.y - size.height - 10
        if x + size.width > frame.maxX - 4 { x = anchor.x - size.width - 14 }
        if y < frame.minY + 4 { y = anchor.y + 14 }
        return NSPoint(x: max(frame.minX + 4, x), y: min(y, frame.maxY - size.height - 4))
    }

    private func installMonitors() {
        guard monitors.isEmpty else { return }
        // 마우스가 처음 자리에서 150px 넘게 멀어지면(패널 위로 가는 건 제외) 닫기
        if let m = NSEvent.addGlobalMonitorForEvents(matching: [.mouseMoved], handler: { [weak self] _ in
            guard let self, let p = self.panel else { return }
            let loc = NSEvent.mouseLocation
            if NSMouseInRect(loc, p.frame.insetBy(dx: -12, dy: -12), false) { return }
            if hypot(loc.x - self.anchor.x, loc.y - self.anchor.y) > 150 { self.hide() }
        }) { monitors.append(m) }
        if let m = NSEvent.addGlobalMonitorForEvents(matching: [.keyDown], handler: { [weak self] e in
            if e.keyCode == 53 { self?.hide() } // Esc
        }) { monitors.append(m) }
    }

    func makeContent(_ state: State) -> NSView {
        let bg = PreviewContentView()
        bg.onPress = { [weak self] in (self?.panel as? ClickPanel)?.onClick?() }
        choiceButtons = []
        choiceTargets = []
        if case .result(let item, let q) = state {
            bg.setAccessibilityLabel("\(q.verdict.label) \(q.headline) \(item.displayName) — 눌러서 상세보기")
        }
        bg.material = .hudWindow
        bg.blendingMode = .behindWindow
        bg.state = .active
        bg.wantsLayer = true
        bg.layer?.cornerRadius = 10
        bg.layer?.masksToBounds = true

        let row = NSStackView()
        row.orientation = .horizontal
        row.alignment = .centerY
        row.spacing = 8
        row.edgeInsets = NSEdgeInsets(top: 8, left: 10, bottom: 8, right: 12)

        let texts = NSStackView()
        texts.orientation = .vertical
        texts.alignment = .leading
        texts.spacing = 1

        switch state {
        case .loading(let name):
            let spin = NSProgressIndicator()
            spin.style = .spinning
            spin.controlSize = .small
            spin.startAnimation(nil)
            row.addArrangedSubview(spin)
            texts.addArrangedSubview(label(name, size: 12, weight: .medium))
            texts.addArrangedSubview(label("시세 조회 중…", size: 11, color: .secondaryLabelColor))
        case .message(let msg):
            // 줄마다 한 칸(라벨은 한 줄짜리): 둘째 줄부터는 도움말이라 작게
            for (i, line) in msg.components(separatedBy: "\n").enumerated() {
                texts.addArrangedSubview(i == 0 ? label(line, size: 12, weight: .medium)
                                                : wrapped(line, size: 11, width: 416, color: .secondaryLabelColor))
            }
        case .waiting(let until, let gear, let flask):
            let head = label(Self.waitText(until), size: 13, weight: .bold, color: .systemOrange)
            head.font = .monospacedDigitSystemFont(ofSize: 13, weight: .bold)
            countdownField = head
            texts.addArrangedSubview(head)
            texts.addArrangedSubview(label("요청 한도를 넘지 않게 기다리는 중", size: 11, color: .secondaryLabelColor))
            texts.addArrangedSubview(label("화폐·고유템과 최근에 본 템(캐시)은 지금도 보여요", size: 10, color: .tertiaryLabelColor))
            // 차단 중에도 내 장비 비교(로컬 계산)는 보인다(교차검증 N5)
            for g in gear?.all ?? [] where !g.line.isEmpty {
                texts.addArrangedSubview(label(g.line, size: 12, weight: g.verdict == nil ? .regular : .semibold,
                                               color: Self.gearColor(g.verdict)))
            }
            addFlask(flask, to: texts)
        case .choice(let title, let note, let options):
            // 버튼마다 손쉬운 사용 누르기도 되게 배경은 누르기 요소에서 뺀다
            bg.pressable = false
            texts.addArrangedSubview(label(title, size: 12, weight: .medium))
            if let note { texts.addArrangedSubview(wrapped(note, size: 11, color: .secondaryLabelColor)) }
            let buttons = NSStackView()
            buttons.orientation = .horizontal
            buttons.spacing = 8
            for o in options {
                let t = ChoiceTarget(o.run)
                let b = NSButton(title: o.label, target: t, action: #selector(ChoiceTarget.fire))
                choiceTargets.append(t)
                choiceButtons.append(b)
                buttons.addArrangedSubview(b)
            }
            texts.addArrangedSubview(buttons)
            texts.addArrangedSubview(label("Esc 또는 마우스를 멀리 = 기억 안 함", size: 10, color: .tertiaryLabelColor))
        case .result(let item, let q):
            row.addArrangedSubview(badge(q.verdict))
            texts.addArrangedSubview(label(q.headline, size: 14, weight: .bold,
                                           color: q.verdict == .valuable ? .systemOrange : .labelColor))
            var sub = item.displayName
            if let n = q.total, q.source != .ninja { sub += " · 매물 \(n)" }
            if let c = q.cacheLabel() { sub += " · " + c }
            texts.addArrangedSubview(label(sub, size: 11, color: .secondaryLabelColor))
            if let check = q.checkLine {
                // 과소평가 방지: 싸게 나왔지만 비쌀 수 있는 까닭(상세는 실시간)
                texts.addArrangedSubview(label(check + " — 클릭해 실시간 확인",
                                               size: 11, weight: .semibold, color: .systemOrange))
            }
            if let sale = q.previewSale {
                // 판매가 추천은 미리보기에 짧게. "확인 필요"면 싸게 내놓지 않게 숨김(상세에서 참고용)
                texts.addArrangedSubview(label("판매: 빨리 \(q.text(sale.quick)) · 적정 \(q.text(sale.fair))", size: 12, weight: .semibold))
            }
            if let fair = Self.fairLine(q) {
                let ready: Bool = { if case .ready = q.fair { return true } else { return false } }()
                texts.addArrangedSubview(label(fair, size: 12, weight: ready ? .semibold : .regular,
                                               color: ready ? .labelColor : .secondaryLabelColor))
            }
            for g in q.gear?.all ?? [] where !g.line.isEmpty {
                texts.addArrangedSubview(label(g.line, size: 12, weight: g.verdict == nil ? .regular : .semibold,
                                               color: Self.gearColor(g.verdict)))
            }
            addFlask(q.flask, to: texts)
            if let note = q.note { texts.addArrangedSubview(label(note, size: 10, color: .tertiaryLabelColor)) }
            texts.addArrangedSubview(label("클릭 = 상세보기", size: 10, color: .tertiaryLabelColor))
        }
        row.addArrangedSubview(texts)
        row.translatesAutoresizingMaskIntoConstraints = false
        bg.addSubview(row)
        NSLayoutConstraint.activate([
            row.leadingAnchor.constraint(equalTo: bg.leadingAnchor),
            row.trailingAnchor.constraint(equalTo: bg.trailingAnchor),
            row.topAnchor.constraint(equalTo: bg.topAnchor),
            row.bottomAnchor.constraint(equalTo: bg.bottomAnchor),
            bg.widthAnchor.constraint(lessThanOrEqualToConstant: 440),
        ])
        return bg
    }

    private func label(_ s: String, size: CGFloat, weight: NSFont.Weight = .regular, color: NSColor = .labelColor) -> NSTextField {
        let l = NSTextField(labelWithString: s)
        l.font = .systemFont(ofSize: size, weight: weight)
        l.textColor = color
        l.lineBreakMode = .byTruncatingTail
        l.maximumNumberOfLines = 1
        return l
    }

    /// 폭을 넘으면 둘째 줄로 넘기는 글(플라스크·호신부의 옵션 차이가 잘리지 않게). 두 줄도 넘으면 끝에 "…"
    /// width: 판정 배지 옆이면 350, 배지가 없는 알림이면 패널 폭(440)에서 여백을 뺀 값
    private func wrapped(_ s: String, size: CGFloat, width: CGFloat = 350, weight: NSFont.Weight = .regular, color: NSColor = .labelColor) -> NSTextField {
        let l = label(s, size: size, weight: weight, color: color)
        l.lineBreakMode = .byWordWrapping
        l.maximumNumberOfLines = 2
        l.cell?.truncatesLastVisibleLine = true
        l.preferredMaxLayoutWidth = width
        return l
    }

    /// 플라스크·호신부: 내 것과 다른 점. 낫다·별로를 정하지 않으므로 초록·빨강을 쓰지 않는다
    private func addFlask(_ f: FlaskResult?, to texts: NSStackView) {
        guard let f else { return }
        for (i, line) in f.lines.enumerated() {
            texts.addArrangedSubview(wrapped(line, size: 12, weight: i == 0 && !f.missing ? .semibold : .regular,
                                             color: f.missing ? .secondaryLabelColor : .labelColor))
        }
    }

    private func badge(_ v: Verdict) -> NSView {
        let l = NSTextField(labelWithString: v.label)
        l.font = .systemFont(ofSize: v == .valuable ? 15 : 13, weight: .heavy)
        l.textColor = .white
        l.alignment = .center
        let box = NSView()
        box.wantsLayer = true
        box.layer?.cornerRadius = 6
        box.layer?.backgroundColor = Self.color(v).cgColor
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

    static func gearColor(_ v: GearResult.Verdict?) -> NSColor {
        switch v {
        case .better: return .systemGreen
        case .worse: return .systemRed
        default: return .secondaryLabelColor
        }
    }

    /// 받침이 있으면 "은", 없으면 "는"(석궁은, 장화는).
    static func topicParticle(_ word: String) -> String {
        guard let v = word.unicodeScalars.last?.value, (0xAC00...0xD7A3).contains(v) else { return "은(는)" }
        return (v - 0xAC00) % 28 == 0 ? "는" : "은"
    }

    /// 미리보기 가격 줄 아래 한 줄
    static func fairLine(_ q: PriceQuote) -> String? {
        switch q.fair {
        case .notApplicable: return nil
        case .notLearned(let c): return "적정가: \(c) 학습 전 — 위 값은 비슷한 매물 기준"
        case .disabled(let c): return "적정가: \(c)\(topicParticle(c)) 아직 정확도가 낮아 꺼 둠"
        case .unverified(let c): return "적정가: \(c)\(topicParticle(c)) 실시간 검증 전이라 꺼 둠 — 위 값은 비슷한 매물 기준"
        case .noComps: return "적정가: 비교할 매물 없음"
        case .ready(let e):
            var s = q.fairPreviewLine(e)
            let up = e.reasons.filter { $0.effect > 0 }.prefix(2).map(\.short)
            if !up.isEmpty {
                s += " — " + up.joined(separator: "·") + " 덕분"
            } else if let d = e.reasons.first {
                s += " — " + d.short + (d.missing ? " 없음" : " 낮음")
            }
            return s
        }
    }

    static func color(_ v: Verdict) -> NSColor {
        switch v {
        case .trash: return .systemGray
        case .sell: return .systemGreen
        case .valuable: return .systemRed
        case .unknown: return .systemBlue
        case .check: return .systemOrange
        }
    }
}

/// 포커스를 뺏지 않고 클릭만 받는 패널
final class ClickPanel: NSPanel {
    var onClick: (() -> Void)?
    /// 처리 중인 클릭의 화면 위치(onClick 동안만)
    private(set) var clickPoint: NSPoint?
    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
    override func sendEvent(_ event: NSEvent) {
        if event.type == .leftMouseDown {
            clickPoint = convertPoint(toScreen: event.locationInWindow)
            onClick?()
            clickPoint = nil
            return
        }
        super.sendEvent(event)
    }
}

/// 미리보기 내용. 클릭과 손쉬운 사용(VoiceOver·자동화의 AXPress) 모두 상세보기로 이어진다.
final class PreviewContentView: NSVisualEffectView {
    var onPress: (() -> Void)?
    /// false 면 손쉬운 사용에서 안의 버튼(고르기)이 따로 보인다
    var pressable = true
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override func mouseDown(with event: NSEvent) { onPress?() }
    override func isAccessibilityElement() -> Bool { pressable }
    override func accessibilityRole() -> NSAccessibility.Role? { .button }
    override func accessibilityPerformPress() -> Bool { onPress?(); return true }
}

/// 고르기 버튼의 동작(NSButton 은 대상 객체가 있어야 함). 클릭·손쉬운 사용 누르기 모두 여기로 온다.
final class ChoiceTarget: NSObject {
    let run: () -> Void
    init(_ run: @escaping () -> Void) { self.run = run }
    // 동작이 미리보기를 바로 바꾸므로(이 버튼이 내려감) 이벤트 처리가 끝난 뒤 한다
    @objc func fire() { DispatchQueue.main.async { [run] in run() } }
}
