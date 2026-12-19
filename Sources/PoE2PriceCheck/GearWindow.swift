import AppKit
import PriceCore

/// 내 장비 창(AppKit): 칸마다 기억한 템, 플라스크·호신부는 옵션의 지금 값과 최고 값·많이 쓴 종류.
/// 내용은 PriceCore 의 GearSheet 가 만들고 여기서는 그리기만 한다. 거래소를 부르지 않는다.
/// 열 때 만들고 닫으면 창·뷰를 모두 놓는다.
@MainActor
final class GearWindowController: NSObject, NSWindowDelegate {
    private var window: NSWindow?
    private var pricer: Pricer?
    var onClosed: (() -> Void)?

    static let width: CGFloat = 460
    static let height: CGFloat = 640

    func show(pricer: Pricer) {
        self.pricer = pricer
        if window == nil {
            let w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: Self.width, height: Self.height),
                             styleMask: [.titled, .closable], backing: .buffered, defer: true)
            w.title = "내 장비"
            w.isReleasedWhenClosed = false
            w.delegate = self
            w.center()
            window = w
        }
        refresh()
        NSApp.activate(ignoringOtherApps: true)
        window?.makeKeyAndOrderFront(nil)
    }

    /// 창이 열려 있을 때 기억이 바뀌면 다시 그린다
    func refresh() {
        guard let window, let pricer else { return }
        window.contentView = Self.content(pricer.gearSheet(), hotKey: Settings.shared.rememberHotKey.display)
    }

    func windowWillClose(_ notification: Notification) {
        window?.contentView = nil
        window = nil
        pricer = nil
        onClosed?()
    }

    static func content(_ sheet: GearSheet, hotKey: String) -> NSView {
        typealias D = DetailWindowController
        let inner = width - 40
        let root = NSStackView()
        root.orientation = .vertical
        root.alignment = .leading
        root.spacing = 4
        root.edgeInsets = NSEdgeInsets(top: 14, left: 16, bottom: 14, right: 16)
        root.addArrangedSubview(D.wrapped("장착한 템 위에서 \(hotKey) 를 누르면 그 칸에 기억합니다.", size: 11, width: inner, color: .secondaryLabelColor))
        if let p = sheet.problem { root.addArrangedSubview(D.wrapped("⚠️ " + p, size: 12, width: inner, lines: 0, weight: .medium, color: .systemOrange)) }
        for (i, g) in sheet.groups.enumerated() {
            if !g.title.isEmpty {
                root.setCustomSpacing(12, after: root.arrangedSubviews.last!)
                root.addArrangedSubview(D.label(g.title, size: 13, weight: .bold))
            }
            for r in g.rows {
                let row = NSStackView()
                row.orientation = .horizontal
                row.alignment = .firstBaseline
                row.spacing = 8
                let slot = D.label(r.label, size: 12, color: .secondaryLabelColor)
                slot.widthAnchor.constraint(equalToConstant: 92).isActive = true
                row.addArrangedSubview(slot)
                row.addArrangedSubview(D.wrapped(r.name ?? "기억 전", size: 12, width: inner - 100, weight: r.name == nil ? .regular : .medium,
                                                 color: r.name == nil ? .tertiaryLabelColor : .labelColor))
                root.addArrangedSubview(row)
                for line in r.lines {
                    let l = NSStackView(views: [D.wrapped(line, size: 11, width: inner - 100, color: .secondaryLabelColor)])
                    l.edgeInsets = NSEdgeInsets(top: 0, left: 100, bottom: 0, right: 0)
                    root.addArrangedSubview(l)
                }
            }
            if let p = g.popular {
                root.setCustomSpacing(6, after: root.arrangedSubviews.last!)
                let v = D.popularView(p, width: inner, source: i == sheet.groups.count - 1) // 출처는 마지막에 한 번만
                root.addArrangedSubview(v)
                root.setCustomSpacing(10, after: v)
            }
        }
        if let s = sheet.source { root.addArrangedSubview(D.wrapped(s, size: 10, width: inner, color: .tertiaryLabelColor)) }
        let scroll = D.scroll(root)
        scroll.frame = NSRect(x: 0, y: 0, width: width, height: height)
        return scroll
    }
}
