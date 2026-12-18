import AppKit
import PriceCore

/// 설정 창(AppKit). 열 때 만들고 닫으면 창·뷰·키 녹화 감시를 모두 놓는다.
/// SwiftUI 를 쓰지 않는 이유는 DetailWindow.swift 머리 주석 참고(메모리).
@MainActor
final class SettingsWindowController: NSObject, NSWindowDelegate, NSTextFieldDelegate {
    private let s = Settings.shared
    private var window: NSWindow?
    private var pricer: Pricer?
    private var monitor: Any?
    private var recording: Int? // 0: 미리보기, 1: 상세, 2: 내 장비로 기억
    private var leagues: [League] = []
    var onClosed: (() -> Void)?

    private var previewKeyLabel: NSTextField!
    private var detailKeyLabel: NSTextField!
    private var rememberKeyLabel: NSTextField!
    private var cheapField: NSTextField!
    private var cheapMinutesField: NSTextField!
    private var resistFields: [NSTextField] = []
    private var copyPopup: NSPopUpButton!
    private var leaguePopup: NSPopUpButton!
    private var statusPopup: NSPopUpButton!
    private var hostField: NSTextField!
    private var trashField: NSTextField!
    private var valuableField: NSTextField!
    private var secondsField: NSTextField!
    private var cookieField: NSSecureTextField!
    private var cookieSave: NSButton!
    private var cookieDelete: NSButton!
    private var cookieState: NSTextField!
    private var messageLabel: NSTextField!

    private static let statuses: [(String, String)] = [("securable", "즉시 구매 가능만"), ("online", "접속 중 판매자"), ("any", "전체")]

    func show(pricer: Pricer) {
        if let w = window { w.makeKeyAndOrderFront(nil); NSApp.activate(ignoringOtherApps: true); return }
        self.pricer = pricer
        let w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 540, height: 480),
                         styleMask: [.titled, .closable], backing: .buffered, defer: true)
        w.title = "PoE2 시세 확인 설정"
        w.isReleasedWhenClosed = false
        w.delegate = self
        let content = build()
        w.contentView = content
        w.setContentSize(content.fittingSize)
        w.center()
        window = w
        NSApp.activate(ignoringOtherApps: true)
        w.makeKeyAndOrderFront(nil)
        // 글자 칸에 자동 포커스를 주지 않는다: 누르기 전까지 입력기(필드 편집기)를 올리지 않아 메모리를 아낌
        w.makeFirstResponder(nil)
        loadLeagues()
    }

    func windowWillClose(_ notification: Notification) {
        stopRecording()
        window?.contentView = nil
        window = nil
        pricer = nil
        leagues = []
        onClosed?() // 컨트롤러째 놓아 뷰 참조(필드들)도 함께 풀리게
    }

    // MARK: - 화면

    private func build() -> NSView {
        previewKeyLabel = mono(s.previewHotKey.display)
        detailKeyLabel = mono(s.detailHotKey.display)
        rememberKeyLabel = mono(s.rememberHotKey.display)
        cheapField = number(s.cheapExalted)
        cheapMinutesField = number(s.cheapCacheMinutes)
        resistFields = (0..<3).map { i in
            let f = NSTextField(string: s.resistShown.map { Self.fmt($0[i]) } ?? "")
            f.placeholderString = ["불", "냉기", "번개"][i]
            f.alignment = .right
            f.widthAnchor.constraint(equalToConstant: 52).isActive = true
            return f
        }

        copyPopup = NSPopUpButton()
        copyPopup.addItems(withTitles: ["Ctrl+C (일반: 옵션 티어 모름)", "Ctrl+Alt+C (고급, 권장: 옵션 티어·범위 포함)"])
        copyPopup.selectItem(at: s.copyMode == .advanced ? 1 : 0)

        leaguePopup = NSPopUpButton()
        fillLeagues()
        let leagueLoad = NSButton(title: "불러오기", target: self, action: #selector(loadLeaguesPressed))

        statusPopup = NSPopUpButton()
        statusPopup.addItems(withTitles: Self.statuses.map(\.1))
        statusPopup.selectItem(at: Self.statuses.firstIndex { $0.0 == s.status } ?? 0)

        hostField = NSTextField(string: s.tradeHost)
        hostField.placeholderString = "비우면 자동(한국어 → poe.kakaogames.com)"
        trashField = number(s.trashBelowExalted)
        valuableField = number(s.valuableFromDivine)
        secondsField = number(s.previewSeconds)

        cookieField = NSSecureTextField()
        cookieField.placeholderString = "POESESSID"
        cookieField.delegate = self
        cookieSave = NSButton(title: "저장", target: self, action: #selector(saveCookie))
        cookieDelete = NSButton(title: "지우기", target: self, action: #selector(deleteCookie))
        cookieState = small("")
        messageLabel = small("")
        messageLabel.textColor = .systemOrange
        refreshCookie()

        let grid = NSGridView(views: [
            [section("단축키")],
            [NSTextField(labelWithString: "미리보기"), row(previewKeyLabel, button("바꾸기", #selector(recordPreview)))],
            [NSTextField(labelWithString: "상세보기"), row(detailKeyLabel, button("바꾸기", #selector(recordDetail)))],
            [NSTextField(labelWithString: "내 장비로 기억"), row(rememberKeyLabel, button("바꾸기", #selector(recordRemember)))],
            [NSTextField(labelWithString: "템 복사 키"), copyPopup],
            [NSGridCell.emptyContentView, small("고급 복사를 권장합니다. 옵션 티어를 알아야 비싼 템을 \"버려\"로 잘못 보지 않습니다.\n일반 복사로 받은 희귀템은 \"버려\" 대신 \"확인 필요(티어 모름)\"로 보입니다.\n게임에서 복사가 안 되면 Ctrl+C 로 바꾸세요.")],
            [section("거래소")],
            [NSTextField(labelWithString: "리그"), row(leaguePopup, leagueLoad)],
            [NSTextField(labelWithString: "매물 범위"), statusPopup],
            [NSTextField(labelWithString: "거래소 주소"), hostField],
            [section("판정 기준")],
            [NSTextField(labelWithString: "이 값 미만이면 \"버려\""), row(trashField, small("엑잘"))],
            [NSTextField(labelWithString: "이 값 이상이면 \"비쌈!\""), row(valuableField, small("디바인"))],
            [NSTextField(labelWithString: "미리보기 표시 시간"), row(secondsField, small("초"))],
            [NSTextField(labelWithString: "싼 템 기준"), row(cheapField, small("엑잘 이하: 학습 판단이면 조회 없이 \"버려\""))],
            [NSTextField(labelWithString: "싼 템 미리보기 캐시"), row(cheapMinutesField, small("분(그 밖은 5분, 메모리에만)"))],
            [section("내 장비 비교")],
            [small("캐릭터 창의 원소 저항을 넣으면 패시브·액트 감소까지 맞춰 비교합니다. 비우면 기억한 장비 합계만 씁니다.\n넣은 뒤 장비를 바꿨다면 다시 넣어 주세요.")],
            [NSTextField(labelWithString: "캐릭터 창 저항(%)"), row(resistFields[0], resistFields[1], resistFields[2])],
            [section("로그인 쿠키(선택)")],
            [small("거래소가 로그인을 요구할 때만 넣으세요.\n값은 키체인에만 저장되고 화면·로그에 다시 보이지 않습니다.")],
            [NSTextField(labelWithString: "POESESSID"), row(cookieField, cookieSave, cookieDelete, cookieState)],
        ])
        grid.rowSpacing = 8
        grid.columnSpacing = 12
        grid.column(at: 0).xPlacement = .trailing
        grid.rowAlignment = .firstBaseline
        for i in 0..<grid.numberOfRows where grid.row(at: i).numberOfCells > 0 {
            let r = grid.row(at: i)
            if r.cell(at: 1).contentView == nil {
                // 제목·설명 줄은 두 칸을 합친다
                r.mergeCells(in: NSRange(location: 0, length: 2))
                r.cell(at: 0).xPlacement = .leading
                if i > 0 { r.topPadding = 6 }
            }
        }
        hostField.widthAnchor.constraint(equalToConstant: 300).isActive = true
        cookieField.widthAnchor.constraint(equalToConstant: 180).isActive = true
        // 리그 이름이 길어도 창이 밀리지 않게 폭을 고정(긴 이름은 말줄임)
        leaguePopup.widthAnchor.constraint(equalToConstant: 280).isActive = true
        leaguePopup.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)

        let apply = NSButton(title: "적용", target: self, action: #selector(applyPressed))
        apply.keyEquivalent = "\r"
        let bottom = row(messageLabel, NSView(), apply)

        let root = NSStackView(views: [grid, bottom])
        root.orientation = .vertical
        root.alignment = .leading
        root.spacing = 14
        bottom.translatesAutoresizingMaskIntoConstraints = false
        bottom.widthAnchor.constraint(equalTo: root.widthAnchor).isActive = true
        // 바깥 여백은 감싸는 뷰에 제약으로 준다(창 내용 뷰에 바로 넣은 스택의 edgeInsets 는 무시됐음)
        let container = NSView()
        root.translatesAutoresizingMaskIntoConstraints = false
        container.addSubview(root)
        NSLayoutConstraint.activate([
            root.leadingAnchor.constraint(equalTo: container.leadingAnchor, constant: 20),
            root.trailingAnchor.constraint(equalTo: container.trailingAnchor, constant: -20),
            root.topAnchor.constraint(equalTo: container.topAnchor, constant: 18),
            root.bottomAnchor.constraint(equalTo: container.bottomAnchor, constant: -18),
        ])
        return container
    }

    private func section(_ t: String) -> NSTextField {
        let l = NSTextField(labelWithString: t)
        l.font = .boldSystemFont(ofSize: 13)
        return l
    }
    private func small(_ t: String) -> NSTextField {
        let l = NSTextField(labelWithString: t)
        l.font = .systemFont(ofSize: 11)
        l.textColor = .secondaryLabelColor
        return l
    }
    private func mono(_ t: String) -> NSTextField {
        let l = NSTextField(labelWithString: t)
        l.font = .monospacedSystemFont(ofSize: 13, weight: .regular)
        l.widthAnchor.constraint(greaterThanOrEqualToConstant: 220).isActive = true
        return l
    }
    private func number(_ v: Double) -> NSTextField {
        let f = NSTextField(string: Self.fmt(v))
        f.alignment = .right
        f.widthAnchor.constraint(equalToConstant: 60).isActive = true
        return f
    }
    private func button(_ t: String, _ a: Selector) -> NSButton { NSButton(title: t, target: self, action: a) }
    private func row(_ views: NSView...) -> NSStackView {
        let r = NSStackView(views: views)
        r.orientation = .horizontal
        r.spacing = 8
        r.alignment = .firstBaseline
        return r
    }
    private static func fmt(_ v: Double) -> String { v == v.rounded() ? String(Int(v)) : String(v) }

    private func say(_ m: String) { messageLabel?.stringValue = m }

    // MARK: - 단축키 녹화

    @objc private func recordPreview() { record(0) }
    @objc private func recordDetail() { record(1) }
    @objc private func recordRemember() { record(2) }

    private var keyLabels: [NSTextField?] { [previewKeyLabel, detailKeyLabel, rememberKeyLabel] }

    private func record(_ which: Int) {
        stopRecording()
        recording = which
        keyLabels[which]?.stringValue = "새 단축키를 누르세요(Esc 취소)"
        keyLabels[which]?.textColor = .systemOrange
        monitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] e in
            guard let self else { return e }
            if e.keyCode == 53 { self.stopRecording(); return nil } // Esc 취소
            if let k = HotKey.from(event: e) {
                switch which {
                case 0: self.s.previewHotKey = k
                case 1: self.s.detailHotKey = k
                default: self.s.rememberHotKey = k
                }
                self.say("")
                self.stopRecording()
            } else {
                self.say("Ctrl·Option·Shift·Cmd 중 하나를 함께 눌러 주세요")
            }
            return nil
        }
    }

    private func stopRecording() {
        if let m = monitor { NSEvent.removeMonitor(m) }
        monitor = nil
        recording = nil
        previewKeyLabel?.stringValue = s.previewHotKey.display
        detailKeyLabel?.stringValue = s.detailHotKey.display
        rememberKeyLabel?.stringValue = s.rememberHotKey.display
        keyLabels.forEach { $0?.textColor = .labelColor }
    }

    // MARK: - 리그

    @objc private func loadLeaguesPressed() { loadLeagues() }

    private func loadLeagues() {
        guard let pricer else { return }
        Task { [weak self] in
            do {
                let ls = try await pricer.leagues(lang: .ko)
                guard let self, self.window != nil else { return }
                self.leagues = ls
                if self.s.league.isEmpty, let d = Pricer.defaultLeague(ls) { self.s.league = d.id }
                self.fillLeagues()
            } catch {
                self?.say("리그 목록을 못 받음: \(error.localizedDescription)")
            }
        }
    }

    private func fillLeagues() {
        guard let p = leaguePopup else { return }
        p.removeAllItems()
        let current = s.league
        if leagues.isEmpty {
            p.addItem(withTitle: current.isEmpty ? "(불러오기 필요)" : current)
            p.lastItem?.representedObject = current
        }
        for l in leagues {
            p.addItem(withTitle: "\(l.text) (\(l.id))")
            p.lastItem?.representedObject = l.id
        }
        if let i = p.itemArray.firstIndex(where: { ($0.representedObject as? String) == current }) { p.selectItem(at: i) }
    }

    // MARK: - 쿠키(키체인)

    func controlTextDidChange(_ obj: Notification) { refreshCookie() }

    private func refreshCookie() {
        cookieSave.isEnabled = !cookieField.stringValue.isEmpty
        cookieDelete.isEnabled = s.hasCookie
        cookieState.stringValue = s.hasCookie ? "저장됨" : "없음"
    }

    @objc private func saveCookie() {
        let v = cookieField.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !v.isEmpty else { return }
        if Keychain.save(v) {
            s.hasCookie = true
            say("키체인에 저장함")
        } else {
            say("키체인 저장 실패")
        }
        cookieField.stringValue = ""
        refreshCookie()
    }

    @objc private func deleteCookie() {
        Keychain.delete()
        s.hasCookie = false
        say("키체인에서 지움")
        refreshCookie()
    }

    // MARK: - 적용

    @objc private func applyPressed() {
        s.copyMode = copyPopup.indexOfSelectedItem == 1 ? .advanced : .simple
        if let id = leaguePopup.selectedItem?.representedObject as? String { s.league = id }
        s.status = Self.statuses[max(0, statusPopup.indexOfSelectedItem)].0
        s.tradeHost = hostField.stringValue.trimmingCharacters(in: .whitespaces)
        var bad: [String] = []
        if let v = Double(trashField.stringValue), v >= 0 { s.trashBelowExalted = v } else { bad.append("버려 기준") }
        if let v = Double(valuableField.stringValue), v > 0 { s.valuableFromDivine = v } else { bad.append("비쌈 기준") }
        if let v = Double(secondsField.stringValue), v >= 1 { s.previewSeconds = v } else { bad.append("표시 시간") }
        if let v = Double(cheapField.stringValue), v >= 0 { s.cheapExalted = v } else { bad.append("싼 템 기준") }
        if let v = Double(cheapMinutesField.stringValue), v >= 5 { s.cheapCacheMinutes = v } else { bad.append("싼 템 캐시(5분 이상)") }
        let shown = resistFields.map { Double($0.stringValue.trimmingCharacters(in: .whitespaces)) }
        if resistFields.allSatisfy({ $0.stringValue.trimmingCharacters(in: .whitespaces).isEmpty }) {
            s.resistShown = nil
            s.resistOffset = [:]
        } else if shown.allSatisfy({ $0 != nil }), let pricer {
            // 장비 밖 저항 = 캐릭터 창 값 - 지금 기억한 장비 합계
            let gear = pricer.gearResistTotals()
            let keys = ["res.fire", "res.cold", "res.lightning"]
            s.resistShown = shown.map { $0! }
            s.resistOffset = Dictionary(uniqueKeysWithValues: keys.indices.map { (keys[$0], shown[$0]! - (gear[keys[$0]] ?? 0)) })
        } else {
            bad.append("캐릭터 창 저항(세 칸 모두 숫자)")
        }
        say(bad.isEmpty ? "적용함" : "숫자를 확인하세요: " + bad.joined(separator: ", "))
    }
}
