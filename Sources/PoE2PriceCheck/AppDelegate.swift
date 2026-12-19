import AppKit
import PriceCore

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    private var statusItem: NSStatusItem?
    private let hotKeys = HotKeyCenter()
    private let preview = PreviewController()
    private var detail: DetailWindowController?
    private var settingsWindow: SettingsWindowController?
    private var gearWindow: GearWindowController?
    private var pricer: Pricer!
    private var busy = false
    private var hotKeyProblem: String?

    func applicationDidFinishLaunching(_ notification: Notification) {
        let dataDir = Bundle.main.resourceURL!.appendingPathComponent("data")
        let settings = Settings.shared
        pricer = Pricer(dataDirectory: dataDir, config: settings.pricerConfig, cookie: {
            // 사용자가 넣은 경우에만 키체인을 연다
            Settings.shared.hasCookie ? Keychain.read() : nil
        }, fairFile: FairLearner.defaultFileURL, gearFile: MyGear.defaultFileURL)
        // 적정가 비중은 앱이 켜져 있는 동안 미리 천천히 배운다(조회할 때 배우지 않음).
        // 리그를 아직 모르면(첫 실행) 첫 조회로 리그가 정해진 뒤 시작한다: 엉뚱한 리그를 배우거나 비중을 버리지 않게.
        if !settings.league.isEmpty { pricer.startLearning() }

        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        item.button?.image = NSImage(systemSymbolName: "tag.circle", accessibilityDescription: "PoE2 시세")
        item.button?.image?.isTemplate = true
        let menu = NSMenu()
        menu.delegate = self
        item.menu = menu
        statusItem = item

        preview.onClick = { [weak self] item in self?.openDetail(item) }
        registerHotKeys()
        NotificationCenter.default.addObserver(forName: .settingsChanged, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                self.pricer.config = Settings.shared.pricerConfig
                self.registerHotKeys()
                // 리그가 정해지면(첫 조회·설정) 배경 학습 시작. 이미 돌고 있으면 아무것도 안 함
                if !Settings.shared.league.isEmpty { self.pricer.startLearning() }
            }
        }

        // 권한 요청 창은 실행 직후가 아니라 단축키를 처음 쓸 때 띄운다(게임 중 갑자기 뜨지 않게)
    }

    /// poe2pricecheck://price?mode=preview|detail|remember&text=<템 텍스트>
    /// 게임 없이 확인·자동화할 때 쓴다(키 입력·클립보드를 건드리지 않음).
    func application(_ application: NSApplication, open urls: [URL]) {
        for url in urls where url.scheme == "poe2pricecheck" {
            let q = URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems ?? []
            guard let text = q.first(where: { $0.name == "text" })?.value else { continue }
            let mode = q.first(where: { $0.name == "mode" })?.value
            if mode == "remember" { remember(text, at: NSEvent.mouseLocation); continue }
            priceText(text, detail: mode == "detail")
        }
    }

    private func registerHotKeys() {
        let s = Settings.shared
        let failed = hotKeys.register([
            (s.previewHotKey, { [weak self] in Task { @MainActor in self?.runPreview() } }),
            (s.detailHotKey, { [weak self] in Task { @MainActor in self?.runDetailFromGame() } }),
            (s.rememberHotKey, { [weak self] in Task { @MainActor in self?.runRememberFromGame() } }),
        ])
        hotKeyProblem = failed.isEmpty ? nil : "단축키 등록 실패: \(failed.joined(separator: ", ")) (다른 앱이 사용 중)"
    }

    // MARK: - 메뉴(열 때마다 새로 만듦: 평소엔 아무것도 갱신하지 않음)

    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        let s = Settings.shared
        menu.addItem(withTitle: "PoE2 시세 확인", action: nil, keyEquivalent: "")
        menu.addItem(withTitle: "미리보기 \(s.previewHotKey.display) · 상세보기 \(s.detailHotKey.display) · 내 장비로 기억 \(s.rememberHotKey.display)",
                     action: nil, keyEquivalent: "")
        menu.addItem(withTitle: "리그: \(s.league.isEmpty ? "(첫 조회 때 자동 선택)" : s.league)", action: nil, keyEquivalent: "")
        if let p = hotKeyProblem { menu.addItem(withTitle: p, action: nil, keyEquivalent: "") }
        let fp = pricer.fair.progress.get
        var learn = "적정가 학습: \(fp.learned)/\(fp.total) 종류"
        if let c = fp.current { learn += " · 지금 \(c)" } else if let l = fp.last { learn += " · 최근 \(l)" }
        menu.addItem(withTitle: learn, action: nil, keyEquivalent: "")
        menu.addItem(withTitle: Self.headroomLine(pricer.limiterView.headroom()), action: nil, keyEquivalent: "")
        menu.addItem(.separator())
        if ItemCopier.isTrusted {
            menu.addItem(withTitle: "손쉬운 사용 권한: 허용됨", action: nil, keyEquivalent: "")
        } else {
            add(menu, "⚠️ 손쉬운 사용 권한 필요 — 열기", #selector(openAccessibility))
        }
        add(menu, "클립보드의 템 시세 보기", #selector(priceClipboard))
        let gear = pricer.myGear.entries
        menu.addItem(.separator())
        menu.addItem(withTitle: gear.isEmpty ? "내 장비: 아직 없음 — 장착한 템 위에서 \(s.rememberHotKey.display)"
                                             : "내 장비: \(gear.count)부위 기억됨 (\(GearSlot.allCases.filter { gear[$0] != nil }.map(\.label).joined(separator: "·")))",
                     action: nil, keyEquivalent: "")
        for line in pricer.myGear.problem?.components(separatedBy: "\n") ?? [] { add(menu, "⚠️ \(line)", #selector(revealGearProblem)) }
        add(menu, "내 장비 보기…", #selector(openGear))
        add(menu, "클립보드의 템을 내 장비로 기억", #selector(rememberClipboard))
        if !gear.isEmpty {
            add(menu, "내 장비 파일 위치 열기", #selector(revealGear))
            add(menu, "내 장비 기억 지우기", #selector(clearGear))
        }
        add(menu, "설정…", #selector(openSettings), ",")
        add(menu, "캐시 비우기(시세 메모리 캐시: 5분, 싼 템은 설정 시간)", #selector(clearCache))
        menu.addItem(.separator())
        add(menu, "종료", #selector(quit), "q")
    }

    /// 앱이 받은 거래소 한도 상태(X-Rate-Limit-*-State)로 남은 조회 여유. 종류마다 가장 빠듯한 창.
    static func headroomLine(_ hs: [RateLimiter.Headroom]) -> String {
        if hs.isEmpty { return "남은 조회 여유: 아직 거래소 조회 전" }
        if let b = hs.compactMap(\.blockedFor).max() {
            return "⛔ 거래소 대기 \(Int(b.rounded(.up)))초 (한도 초과로 차단됨)"
        }
        let names = ["search": "검색", "fetch": "매물 받기", "exchange": "교환"]
        let parts = hs.map { h in "\(names[h.kind] ?? h.kind) \(h.left)/\(h.max)회(\(Int(h.period))초)" }
        return "남은 조회 여유: " + parts.joined(separator: " · ")
    }

    private func add(_ menu: NSMenu, _ title: String, _ sel: Selector, _ key: String = "") {
        let it = NSMenuItem(title: title, action: sel, keyEquivalent: key)
        it.target = self
        menu.addItem(it)
    }

    @objc private func openAccessibility() {
        ItemCopier.requestTrust()
        ItemCopier.openAccessibilitySettings()
    }

    @objc private func openSettings() {
        if settingsWindow == nil {
            let w = SettingsWindowController()
            w.onClosed = { [weak self] in
                self?.settingsWindow = nil
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) { malloc_zone_pressure_relief(nil, 0) }
            }
            settingsWindow = w
        }
        settingsWindow?.show(pricer: pricer)
    }

    @objc private func openGear() {
        if gearWindow == nil {
            let w = GearWindowController()
            w.onClosed = { [weak self] in
                self?.gearWindow = nil
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) { malloc_zone_pressure_relief(nil, 0) }
            }
            gearWindow = w
        }
        gearWindow?.show(pricer: pricer)
    }

    @objc private func clearCache() {
        pricer.config = Settings.shared.pricerConfig // 설정을 다시 넣으면 미리보기 캐시가 비워진다
        pricer.store.releaseNow()
    }

    @objc private func quit() { NSApp.terminate(nil) }

    func applicationWillTerminate(_ notification: Notification) {
        // 조회 횟수(종류 순서용)를 비중 파일에 남기고 학습을 멈춘다. 최대 1초만 기다림.
        let done = DispatchSemaphore(value: 0)
        let fair = pricer.fair
        Task.detached { await fair.stop(); done.signal() }
        _ = done.wait(timeout: .now() + 1)
    }

    @objc private func rememberClipboard() {
        guard let text = NSPasteboard.general.string(forType: .string) else { return }
        remember(text, at: NSEvent.mouseLocation)
    }

    @objc private func revealGear() {
        let urls = [pricer.myGear.fileURL, pricer.myGear.flaskFileURL].compactMap { $0 }
            .filter { FileManager.default.fileExists(atPath: $0.path) }
        if !urls.isEmpty { NSWorkspace.shared.activateFileViewerSelecting(urls) }
    }

    /// 읽지 못했거나 이름을 바꿔 남긴 장비 파일(없으면 장비 파일) 위치
    @objc private func revealGearProblem() {
        let urls = pricer.myGear.problemFiles
        if urls.isEmpty { revealGear() } else { NSWorkspace.shared.activateFileViewerSelecting(urls) }
    }

    @objc private func clearGear() {
        pricer.myGear.clear()
        gearWindow?.refresh()
    }

    /// 내 장비로 기억(텍스트만 로컬 파일에). 거래소 호출 없음.
    /// 무기·호신부는 같은 템이 이미 한 칸에 있으면 그 칸, 아니면 어느 칸에 둘지 묻는다(slot: 고른 칸).
    private func remember(_ text: String, at mouse: NSPoint, slot: GearSlot? = nil) {
        do {
            if slot == nil, let ask = try pricer.gearSlotChoices(text) {
                askSlot(text, item: ask.item, slots: ask.slots, at: mouse)
                return
            }
            let before = pricer.myGear.problem
            if let r = try pricer.rememberGear(text, slot: slot) {
                // 읽지 못한 파일을 이번에 남겼거나 쓰지 못했으면 바로 알린다(남겼다는 말은 한 번만)
                let problem = pricer.myGear.problem.flatMap { $0 == before && !pricer.myGear.hasUnsaved ? nil : "\n" + $0 } ?? ""
                preview.show(.message("내 장비로 기억: \(r.slot.label) — \(r.item.displayName)" + problem), at: mouse,
                             autoHide: problem.isEmpty ? 2.5 : 8)
                gearWindow?.refresh()
            } else {
                preview.show(.message("장비가 아니라 기억하지 않았어요"), at: mouse, autoHide: 2.5)
            }
        } catch {
            showError(error, at: mouse)
        }
    }

    /// 무기·호신부 칸 고르기(클릭). Esc·마우스를 멀리·시간이 지나면 기억하지 않는다.
    private func askSlot(_ text: String, item: ParsedItem, slots: [GearSlot], at mouse: NSPoint) {
        let held = slots.map { s in
            let it = pricer.myGear.entries[s].flatMap { try? pricer.parse($0.text) }
            return "\(s.label) \(it.map { s.isCharm ? pricer.flaskGuide.kindName($0) : $0.name } ?? "비어 있음")"
        }
        let options: [(label: String, run: () -> Void)] = slots.map { s in
            (s.label, { [weak self] in self?.remember(text, at: mouse, slot: s) })
        }
        preview.show(.choice(title: "어느 \(slots[0].isCharm ? "호신부" : "무기") 칸에 기억할까요? — \(item.displayName)",
                             note: "지금: " + held.joined(separator: " · "), options: options),
                     at: mouse, autoHide: 10)
    }

    /// 게임 밖(거래소 웹·커뮤니티)에서 직접 복사한 템 텍스트
    @objc private func priceClipboard() {
        guard let text = NSPasteboard.general.string(forType: .string) else { return }
        priceText(text, detail: false)
    }

    private func priceText(_ text: String, detail detailMode: Bool) {
        let mouse = NSEvent.mouseLocation
        Task {
            var parsed: ParsedItem?
            do {
                try await ensureLeague()
                let item = try pricer.parse(text)
                parsed = item
                if detailMode { openDetail(item); return }
                preview.show(.loading(item.displayName), at: mouse, autoHide: nil)
                let q = try await pricer.preview(item)
                preview.show(.result(item, q), autoHide: Settings.shared.previewSeconds)
            } catch {
                showError(error, at: mouse, item: parsed)
            }
        }
    }

    // MARK: - 단축키 동작

    private func copyAndParse() async -> ParsedItem? {
        let mouse = NSEvent.mouseLocation
        do {
            let text = try await ItemCopier.copyItemText(mode: Settings.shared.copyMode)
            try await ensureLeague()
            return try pricer.parse(text)
        } catch ItemCopier.Failure.noAccessibility {
            preview.show(.message("손쉬운 사용 권한이 필요해요 — 메뉴바 아이콘 > 권한 열기"), at: mouse, autoHide: 4)
            ItemCopier.requestTrust()
        } catch ItemCopier.Failure.nothingCopied {
            let mode = Settings.shared.copyMode
            preview.show(.message(CopySetting.nothingCopiedMessage(mode: mode.rawValue)), at: mouse,
                         autoHide: mode == .advanced ? 4 : 2.5)
        } catch {
            showError(error, at: mouse)
        }
        return nil
    }

    /// 오류 표시. 거래소 한도 대기면 남은 초를 1초마다 줄여 보이고, 템을 알면 내 장비 비교(로컬)도 함께 보인다.
    private func showError(_ error: Error, at point: NSPoint? = nil, item: ParsedItem? = nil) {
        if let w = pricer.waiting(for: error, item: item) {
            preview.show(.waiting(until: w.until, gear: w.gear, flask: w.flask), at: point,
                         autoHide: max(Settings.shared.previewSeconds, 4))
        } else if let lines = item.flatMap({ pricer.flaskResult($0) })?.lines, !lines.isEmpty {
            // 거래소가 모르는 새 호신부(정화의 호신부 등)도 내 것과 다른 점은 보인다
            preview.show(.message(([error.localizedDescription] + lines).joined(separator: "\n")), at: point,
                         autoHide: Settings.shared.previewSeconds)
        } else {
            preview.show(.message(error.localizedDescription), at: point, autoHide: 3)
        }
    }

    private func ensureLeague() async throws {
        let s = Settings.shared
        guard s.league.isEmpty else { return }
        if let d = Pricer.defaultLeague(try await pricer.leagues(lang: .ko)) {
            s.league = d.id
            pricer.config = s.pricerConfig
        }
    }

    private func runPreview() {
        guard !busy else { return }
        busy = true
        let mouse = NSEvent.mouseLocation
        Task {
            defer { busy = false }
            guard let item = await copyAndParse() else { return }
            preview.show(.loading(item.displayName), at: mouse, autoHide: nil)
            do {
                let q = try await pricer.preview(item)
                preview.show(.result(item, q), autoHide: Settings.shared.previewSeconds)
            } catch {
                showError(error, item: item)
            }
        }
    }

    /// 장착한 템 위에서: Ctrl+C 한 번으로 텍스트를 받아 내 장비로 기억
    private func runRememberFromGame() {
        guard !busy else { return }
        busy = true
        let mouse = NSEvent.mouseLocation
        Task {
            defer { busy = false }
            do {
                let text = try await ItemCopier.copyItemText(mode: Settings.shared.copyMode)
                remember(text, at: mouse)
            } catch ItemCopier.Failure.noAccessibility {
                preview.show(.message("손쉬운 사용 권한이 필요해요 — 메뉴바 아이콘 > 권한 열기"), at: mouse, autoHide: 4)
                ItemCopier.requestTrust()
            } catch {
                let mode = Settings.shared.copyMode
                preview.show(.message(CopySetting.nothingCopiedMessage(mode: mode.rawValue, equipped: true)), at: mouse,
                             autoHide: mode == .advanced ? 4 : 2.5)
            }
        }
    }

    private func runDetailFromGame() {
        guard !busy else { return }
        busy = true
        Task {
            defer { busy = false }
            guard let item = await copyAndParse() else { return }
            preview.hide()
            openDetail(item)
        }
    }

    private func openDetail(_ item: ParsedItem) {
        if detail == nil {
            let d = DetailWindowController()
            d.onClosed = { [weak self] in
                self?.detail = nil
                // 창이 실제로 풀린 다음(다음 런루프) 빈 malloc 페이지를 OS 에 돌려준다
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) { malloc_zone_pressure_relief(nil, 0) }
            }
            detail = d
        }
        detail?.open(item: item, pricer: pricer, near: NSEvent.mouseLocation)
    }
}
