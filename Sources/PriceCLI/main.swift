import Foundation
import PriceCore

// 사용: pricecheck-cli <템 텍스트 파일> [리그] [--detail]
// 실제 거래소·poe.ninja 에 조회한다(레이트리밋 지킴). 로그인 쿠키는 쓰지 않는다.
let args = CommandLine.arguments
// 파일로 돌려도 줄마다 바로 쓴다(긴 실측을 중간에 멈춰도 그때까지 결과가 남게)
setvbuf(stdout, nil, _IOLBF, 0)

/// 이 프로세스의 physical footprint(MB) — Activity Monitor "메모리" 값과 같은 기준
func footprintMB() -> Double {
    var info = task_vm_info_data_t()
    var count = mach_msg_type_number_t(MemoryLayout<task_vm_info_data_t>.size / MemoryLayout<integer_t>.size)
    let kr = withUnsafeMutablePointer(to: &info) {
        $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) { task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count) }
    }
    return kr == KERN_SUCCESS ? Double(info.phys_footprint) / 1_048_576 : -1
}

// pricecheck-cli --mem : 사전(스탯·아이템) 한 언어를 읽을 때 늘어나는 메모리 실측
if args.count >= 2, args[1] == "--mem" {
    let dir = URL(fileURLWithPath: #filePath).deletingLastPathComponent().appendingPathComponent("../../Resources/data").standardized
    let before = footprintMB()
    let store = GameDataStore(directory: dir)
    let t0 = Date()
    _ = try store.data(for: .ko)
    let loaded = footprintMB()
    print(String(format: "사전 읽기 전 %.1fMB → 읽은 뒤 %.1fMB (+%.1fMB, %.0fms)", before, loaded, loaded - before, Date().timeIntervalSince(t0) * 1000))
    store.releaseNow()
    malloc_zone_pressure_relief(nil, 0)
    print(String(format: "내린 뒤 %.1fMB", footprintMB()))
    exit(0)
}
// pricecheck-cli --fair weapon.crossbow,armour.boots [--eval 12] [--save] [--fast]
//   적정가 비중 학습을 앱과 같은 방식으로 실제로 돌려 시간·요청 수·오차를 잰다.
//   --eval N: 표본의 1/5 을 떼어 두고, 그중 N개로 지금 방식 vs 적정가를 실시간 매물로 비교(템마다 검색·매물 받기 1번씩)
//   --save: 배운 비중을 앱 파일(~/Library/Application Support/PoE2PriceCheck/fair-weights.json)에 저장
//   --fast: 사용자 양보·간격 없이(레이트리밋, 한도 창 1/3 규칙, 차단 시 멈춤은 지킴)
if args.count >= 3, args[1] == "--fair" {
    let dir = URL(fileURLWithPath: #filePath).deletingLastPathComponent().appendingPathComponent("../../Resources/data").standardized
    let evalN = args.firstIndex(of: "--eval").flatMap { args.count > $0 + 1 ? Int(args[$0 + 1]) : nil } ?? 0
    let p = Pricer(dataDirectory: dir, config: PricerConfig(),
                   fairFile: args.contains("--save") ? FairLearner.defaultFileURL : nil)
    let done = DispatchSemaphore(value: 0)
    Task {
        do {
            p.config.league = Pricer.defaultLeague(try await p.leagues(lang: .ko))?.id ?? "Standard"
            let lg = p.config.league
            await p.fair.attach(p)
            if args.contains("--fast") { await p.fair.setPolite(false) }
            print("리그:", lg, String(format: "| 시작 메모리 %.1fMB", footprintMB()))
            for cat in args[2].split(separator: ",").map(String.init) {
                guard let cls = FairClass.of(tradeCategory: cat) else { print("모르는 종류:", cat); continue }
                let t0 = Date()
                if evalN == 0 {
                    let r = try await p.fair.learn(cls, league: lg)
                    let run = await p.fair.lastRun
                    print(String(format: "[%@] %.0f초, 요청 %d회, 표본 %d개, 특징 %d개, 메모리 %.1fMB", cls.label,
                                 run?.seconds ?? 0, run?.requests ?? 0, r.samples, r.features, footprintMB()))
                    if let m = r.model {
                        print(String(format: "  표본 안 검증 %d개: 새 방식 ×%.2f / 지금 방식 ×%.2f (순수 모델 ×%.2f) → %@",
                                     m.evaluated, exp(m.cvError), exp(m.baselineError), exp(r.pureError ?? 0), m.enabled ? "켬" : "끔"))
                        for f in m.features.sorted(by: { abs($0.weight) > abs($1.weight) }).prefix(6) {
                            print(String(format: "    %+.2f  %@", f.weight, f.key))
                        }
                    } else { print("  학습 안 됨:", r.reason ?? "") }
                    continue
                }
                let samples = try await p.fair.collect(cls, league: lg)
                let collectSec = Date().timeIntervalSince(t0)
                let hold = samples.enumerated().filter { $0.offset % 5 == 0 }.map(\.element)
                let train = samples.enumerated().filter { $0.offset % 5 != 0 }.map(\.element)
                let exPerDiv = await p.fair.lastExaltedPerDivine
                let r = FairTrainer.fit(train, cls: cls, league: lg, exaltedPerDivine: exPerDiv)
                print(String(format: "[%@] 표본 %d개 모으기 %.0f초(메모리 %.1fMB) → 학습 %d개 / 떼어 둠 %d개", cls.label,
                             samples.count, collectSec, footprintMB(), train.count, hold.count))
                guard let m = r.model else { print("  학습 안 됨:", r.reason ?? ""); continue }
                for b in m.trash ?? [] {
                    print(String(format: "  빠른 버림 경계 %.1f엑잘: 경계 아래 표본 %d개, 그중 기준 이하 %.0f%%(Wilson 하한 %.0f%%)",
                                 b.exalted, b.count, b.precision * 100, (b.lower ?? 0) * 100))
                }
                if m.trashBoundary(atMost: 1) == nil, let ex = exPerDiv {
                    let cheap = train.filter { $0.price * ex <= 1.0001 }.count
                    print("  빠른 버림(1엑잘) 경계 없음: 학습 표본 \(train.count)개 중 1엑잘 이하 \(cheap)개 — Wilson 하한 95%에는 연속 52개 이상 필요")
                }
                // 빠른 버림 실측: 떼어 둔 템 중 경계 아래로 판단한 것이 실제로 기준 이하였는지(거래소 추가 요청 없음)
                if let b = m.trashBoundary(atMost: 1), let ex = exPerDiv {
                    let flagged = hold.filter { m.score($0.bag) <= b.score }
                    let right = flagged.filter { $0.price * ex <= 1.0001 }.count
                    print("  빠른 버림(1엑잘) 떼어 둔 \(hold.count)개 중 \(flagged.count)개 버림 판단, 그중 실제 1엑잘 이하 \(right)개")
                }
                print(String(format: "  표본 안 검증 %d개: 새 ×%.2f / 지금 ×%.2f / 순수 모델 ×%.2f → %@", m.evaluated,
                             exp(m.cvError), exp(m.baselineError), exp(r.pureError ?? 0), m.enabled ? "켬" : "끔"))
                var newE: [Double] = [], baseE: [Double] = [], wins = 0
                for h in hold.prefix(evalN) {
                    // 앱 배경 학습과 같은 규칙(한도 창 1/3 이하, 차단이면 멈춤)으로 천천히: 같은 IP 를 쓰는 사용자 조회 몫을 남긴다.
                    // 조건을 푸는 두 번째 검색까지 요청마다 기다린다.
                    let c = try await p.compareLive(h.item, exclude: h.id, model: m, cls: cls,
                                                    pace: { try await p.fair.waitTurn($0) })
                    guard let b = c.baseline, let f = c.fair?.divine else { print("  - 비교 매물 없음"); continue }
                    let eb = abs(log(b / h.price)), ef = abs(log(f / h.price))
                    baseE.append(eb); newE.append(ef)
                    if ef < eb { wins += 1 }
                    print(String(format: "  - 실제 %.3f디바인 | 지금 %.3f(×%.2f) | 적정가 %.3f(×%.2f) 범위 %.3f~%.3f 믿음 %@",
                                 h.price, b, exp(eb), f, exp(ef), c.fair!.low, c.fair!.high, c.fair!.confidence.rawValue))
                }
                func med(_ v: [Double]) -> Double { let s = v.sorted(); return s.isEmpty ? .nan : s[s.count / 2] }
                print(String(format: "  ▶ 실시간 비교 %d개: 지금 방식 오차 ×%.2f, 적정가 오차 ×%.2f, 적정가가 더 가까운 경우 %d/%d",
                             newE.count, exp(med(baseE)), exp(med(newE)), wins, newE.count))
                if args.contains("--save") {
                    // 실시간 비교한 바로 그 비중(학습 80개)을 검증 결과와 함께 검증 파일에 둔다.
                    // 앱 비중 파일에는 쓰지 않는다: 실행 중인 앱과 서로 덮어쓰지 않게, 검증이 다른 비중에 붙지 않게.
                    let on = !newE.isEmpty && med(newE) < med(baseE)
                    let verified = m.with(cvError: med(newE), baselineError: med(baseE), evaluated: newE.count, enabled: on)
                    let check = FairModel.LiveCheck(fairError: med(newE), baselineError: med(baseE),
                                                    evaluated: newE.count, checkedAt: Date())
                    if await p.fair.recordLive(cls.tradeCategory, league: lg, check: check, model: verified) {
                        print("  저장:", on ? "켬(실시간 비교에서 더 정확)" : "끔(실시간 비교에서 낫지 않음)")
                    } else {
                        print("  저장 실패: 검증 파일을 쓰지 못함(잠금을 못 잡았거나 쓰기 오류) — 앱에는 반영 안 됨, 결과:", on ? "켬" : "끔")
                    }
                }
            }
        } catch {
            print("오류:", error.localizedDescription)
        }
        done.signal()
    }
    done.wait()
    exit(0)
}
guard args.count >= 2, let text = try? String(contentsOfFile: args[1], encoding: .utf8) else {
    print("사용: pricecheck-cli <템 텍스트 파일> [리그] [--detail]")
    exit(2)
}
let dataDir = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
    .appendingPathComponent("../../Resources/data").standardized
let league = args.count >= 3 && !args[2].hasPrefix("--") ? args[2] : nil
let pricer = Pricer(dataDirectory: dataDir, config: PricerConfig())

let sem = DispatchSemaphore(value: 0)
Task {
    do {
        let item = try pricer.parse(text)
        var lg = league ?? ""
        if lg.isEmpty { lg = Pricer.defaultLeague(try await pricer.leagues(lang: item.lang))?.id ?? "Standard" }
        pricer.config.league = lg
        print("리그:", lg, "| 템:", item.displayName, "| 희귀도:", item.rarity.rawValue, "| 옵션", item.mods.count, "개")
        for m in item.mods { print("  -", m.type.rawValue, m.text, "→", m.tradeId ?? "(id 없음)", m.value.map { String($0) } ?? "") }
        if !item.unknownLines.isEmpty { print("  못 읽은 줄:", item.unknownLines) }
        let t0 = Date()
        let q = args.contains("--detail") ? try await pricer.detail(item, plan: nil) : try await pricer.preview(item)
        print("판정:", q.verdict.label, "|", q.headline, "|", q.source.rawValue, String(format: "| %.2fs", Date().timeIntervalSince(t0)))
        if let p = q.plan { for f in p.filters { print("  [\(f.enabled ? "x" : " ")] \(f.label)  w\(f.weight)") } }
        for l in q.listings.prefix(5) { print("  매물:", l.amount, Money.shortName(l.currency), l.account) }
        if let n = q.note { print("메모:", n) }
        if let u = q.webURL { print("웹:", u.absoluteString) }
    } catch {
        print("오류:", error.localizedDescription)
    }
    sem.signal()
}
sem.wait()
