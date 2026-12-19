import Foundation
import ObjectiveC
@testable import PriceCore

// 사용: ParityDump <cases.json> <Resources/data> <out 폴더> <스텁 포트>
let args = CommandLine.arguments
let cases = try JSONSerialization.jsonObject(with: Data(contentsOf: URL(fileURLWithPath: args[1]))) as! [String: Any]
let dataDir = URL(fileURLWithPath: args[2])
let outDir = URL(fileURLWithPath: args[3])
let port = args[4]
typealias Dict = [String: Any]

// MARK: - 네트워크를 로컬 스텁으로 돌리기

final class Forward: URLProtocol {
    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    override func stopLoading() {}
    override func startLoading() {
        var c = URLComponents(url: request.url!, resolvingAgainstBaseURL: false)!
        let host = c.host!
        (c.scheme, c.host, c.port) = ("http", "127.0.0.1", Int(port)!)
        var r = URLRequest(url: c.url!)
        r.httpMethod = request.httpMethod
        r.allHTTPHeaderFields = request.allHTTPHeaderFields
        r.setValue(host, forHTTPHeaderField: "X-Orig-Host")
        if let s = request.httpBodyStream {
            s.open()
            var body = Data(), buf = [UInt8](repeating: 0, count: 65536)
            while case let n = s.read(&buf, maxLength: buf.count), n > 0 { body.append(contentsOf: buf[0..<n]) }
            r.httpBody = body
        }
        URLSession.shared.dataTask(with: r) { d, resp, e in
            if let e { self.client?.urlProtocol(self, didFailWithError: e); return }
            self.client?.urlProtocol(self, didReceive: resp!, cacheStoragePolicy: .notAllowed)
            self.client?.urlProtocol(self, didLoad: d ?? Data())
            self.client?.urlProtocolDidFinishLoading(self)
        }.resume()
    }
}

extension URLSessionConfiguration {
    @objc class func parityEphemeral() -> URLSessionConfiguration {
        let c = parityEphemeral() // 바꿔 끼운 뒤라 원래 것을 부른다
        c.protocolClasses = [Forward.self]
        return c
    }
}
method_exchangeImplementations(class_getClassMethod(URLSessionConfiguration.self, NSSelectorFromString("ephemeralSessionConfiguration"))!,
                               class_getClassMethod(URLSessionConfiguration.self, #selector(URLSessionConfiguration.parityEphemeral))!)

// MARK: - 결과를 공통 모양으로

func clean(_ d: [String: Any?]) -> Dict { d.compactMapValues { $0 } }

func dump(_ i: ItemInfo?) -> Any? { i.map { clean(["name": $0.name, "ref": $0.ref, "ns": $0.ns.rawValue, "cat": $0.category, "tag": $0.tradeTag, "base": $0.uniqueBase]) } }

func dump(_ i: ParsedItem) -> Dict {
    clean(["lang": i.lang.rawValue, "cls": i.itemClass, "rarity": i.rarity.rawValue.lowercased(), "name": i.name, "base": i.baseType, "info": dump(i.info),
           "baseInfo": dump(i.baseInfo), "ilvl": i.itemLevel, "req": i.requiredLevel, "stack": i.stackSize, "q": i.quality, "gem": i.gemLevel,
           "tier": i.waystoneTier, "corrupted": i.isCorrupted, "unid": i.isUnidentified, "mirrored": i.isMirrored, "pdps": i.weapon.pdps,
           "edps": i.weapon.edps, "dps": i.weapon.dps, "crit": i.weapon.critChance, "ar": i.armour.armour, "ev": i.armour.evasion,
           "es": i.armour.energyShield, "spirit": i.armour.spirit, "advanced": i.isAdvancedCopy, "display": i.displayName, "unknown": i.unknownLines,
           "candidates": i.uniqueCandidates.map(\.ref), "gearSlot": GearSlot.of(i)?.rawValue,
           "flask": i.flask.map { f in clean(["life": f.life, "mana": f.mana, "s": f.seconds, "every": f.repeats, "used": f.chargesUsed, "max": f.chargesMax,
                                              "effects": f.effects, "unread": f.unreadOptions, "missing": f.missingLines(i)]) },
           "mods": i.mods.map { m in clean(["text": m.text, "type": m.type.rawValue, "ref": m.statRef, "id": m.tradeId, "v": m.value, "lo": m.rollMin,
                                            "hi": m.rollMax, "tier": m.tier, "better": m.better, "option": m.isOption]) }])
}

func dump(_ p: SearchPlan) -> Dict {
    ["body": p.body(), "filters": p.filters.map { f in
        clean(["id": f.id, "label": f.label, "min": f.min, "max": f.max, "option": f.option, "on": f.enabled, "w": f.weight]) }]
}

func dump(_ g: GearResult) -> Dict {
    clean(["verdict": g.verdict?.rawValue, "slot": g.slot.rawValue, "score": g.score, "missing": g.missing, "line": g.line, "cap": g.cap,
           "rows": g.rows.map { ["key": $0.key, "label": $0.label, "a": $0.current, "b": $0.candidate, "p": $0.points] as Dict },
           "resists": g.resists.map { ["label": $0.label, "before": $0.before, "after": $0.after] as Dict }, "also": g.also.map(dump)])
}

func dump(_ p: FlaskPopular) -> Dict { ["title": p.title, "kinds": p.kinds, "missing": p.missing, "source": p.source] }
func dump(_ f: FlaskResult) -> Dict {
    clean(["slot": f.slot.rawValue, "lines": f.lines, "missing": f.missing, "options": f.options, "popular": f.popular.map(dump)])
}
func dump(_ s: GearSheet) -> Dict {
    clean(["source": s.source, "problem": s.problem, "groups": s.groups.map { g in
        clean(["title": g.title, "popular": g.popular.map(dump), "rows": g.rows.map { clean(["label": $0.label, "name": $0.name, "lines": $0.lines]) }]) }])
}

func dump(_ f: FairStatus, _ q: PriceQuote) -> Any? {
    switch f {
    case .notApplicable: return nil
    case .notLearned(let l): return ["kind": "NotLearned", "label": l]
    case .disabled(let l): return ["kind": "Disabled", "label": l]
    case .unverified(let l): return ["kind": "Unverified", "label": l]
    case .noComps: return ["kind": "NoComps", "label": ""]
    case .ready(let e):
        return ["kind": "Ready", "label": "", "divine": e.divine, "low": e.low, "high": e.high, "conf": e.confidence.rawValue, "why": e.confidenceWhy,
                "comps": e.comps, "samples": e.sampleCount, "better": e.improvement, "line": q.fairPreviewLine(e),
                "reasons": e.reasons.map { ["label": $0.label, "short": $0.short, "effect": $0.effect, "missing": $0.missing] as Dict }] as Dict
    }
}

func dump(_ q: PriceQuote) -> Dict {
    clean(["source": q.source.rawValue, "divine": q.divine, "min": q.minDivine, "stack": q.stackDivine, "ex": q.exaltedPerDivine, "verdict": q.verdict.label,
           "judged": q.judged?.label, "listings": q.listings.map { l in clean(["id": l.id, "amount": l.amount, "cur": l.currency, "ilvl": l.itemLevel,
               "stock": l.stock, "mods": l.mods, "at": l.indexed?.timeIntervalSince1970, "divine": q.listingDivine[l.id]]) },
           "total": q.total, "query": q.queryId, "web": q.webURL?.absoluteString.removingPercentEncoding, "plan": q.plan.map(dump), "note": q.note,
           "cached": q.fromCache, "fair": dump(q.fair, q), "sale": q.sale.map { ["quick": $0.quick, "fair": $0.fair, "est": $0.fromEstimate] as Dict },
           "learnedBelow": q.learnedBelowExalted, "gear": q.gear.map(dump), "flask": q.flask.map(dump), "check": q.checkReasons, "checkLine": q.checkLine, "relaxed": q.relaxed,
           "doubts": q.priceDoubts, "top": q.candidateTop.map { ["name": $0.name, "divine": $0.divine] as Dict }, "headline": q.headline,
           "previewSale": q.previewSale != nil])
}

func dump(_ m: FairModel) -> Dict {
    clean(["cat": m.tradeCategory, "n": m.sampleCount, "highKeys": m.highKeys, "highW": m.highWeight, "highMean": m.highMean, "cv": m.cvError,
           "base": m.baselineError, "evaluated": m.evaluated, "enabled": m.enabled,
           "features": m.features.map { ["key": $0.key, "scale": $0.scale, "w": $0.weight, "mean": $0.mean] as Dict },
           "pairs": m.pairs.map { ["a": $0.a, "b": $0.b, "w": $0.weight, "mean": $0.mean] as Dict },
           "trash": m.trash?.map { clean(["ex": $0.exalted, "score": $0.score, "p": $0.precision, "n": $0.count, "lower": $0.lower]) }])
}

func dump(_ e: Error) -> Dict { ["error": e.localizedDescription] }

// MARK: - 실행

var out: [String: Dict] = [:]
func put(_ group: String, _ id: String, _ v: Any) { out[group, default: [:]][id] = v }

let sem = DispatchSemaphore(value: 0)
Task {
    let items = cases["items"] as! [[String: String]]
    let texts = Dictionary(uniqueKeysWithValues: items.map { ($0["id"]!, $0["text"]!) })
    let base = Pricer(dataDirectory: dataDir, config: PricerConfig())
    for i in items {
        do {
            let p = try base.parse(i["text"]!)
            put("1 템 읽기", i["id"]!, dump(p))
            put("2 검색 조건·요청 본문", i["id"]!, dump(QueryBuilder.plan(for: p)))
        } catch { put("1 템 읽기", i["id"]!, dump(error)) }
    }

    // 내 장비: 차례로 기억한 뒤 모든 템과 비교
    let gearFile = outDir.appendingPathComponent("my-gear.json")
    let g = Pricer(dataDirectory: dataDir, config: PricerConfig().with(resistOffset: ["res.fire": -20, "res.cold": 13.5]), gearFile: gearFile)
    for (n, x) in (cases["gear"] as! [Dict]).enumerated() {
        let slot = (x["slot"] as? String).flatMap(GearSlot.init(rawValue:))
        let ask = (try? g.gearNeedsWeaponChoice(x["text"] as! String)) != nil
        put("3 내 장비 기억·비교", "remember-\(n)", ["slot": (try? g.rememberGear(x["text"] as! String, slot: slot))??.slot.rawValue ?? "-", "ask": ask] as Dict)
    }
    put("3 내 장비 기억·비교", "totals", g.gearResistTotals())
    for i in items where !i["id"]!.hasPrefix("stress") {
        if let r = (try? g.parse(i["text"]!)).flatMap({ g.gearResult($0) }) { put("3 내 장비 기억·비교", i["id"]!, dump(r)) }
    }

    // 플라스크·호신부: 묶음마다 새 폴더에 차례로 기억한 뒤 모든 플라스크·호신부와 비교
    let flaskItems = items.filter { !$0["id"]!.hasPrefix("stress") }.map { ($0["id"]!, try! base.parse($0["text"]!)) }.filter { GearSlot.of($0.1)?.isFlaskOrCharm == true }
    for (n, set) in (cases["worn"] as! [[Dict]]).enumerated() {
        let p = Pricer(dataDirectory: dataDir, config: PricerConfig(), gearFile: outDir.appendingPathComponent("worn/\(n)/my-gear.json"))
        for (k, x) in set.enumerated() {
            let text = x["text"] as! String
            let ask = try! p.gearSlotChoices(text)?.slots.map(\.rawValue) ?? []
            let slot = (x["slot"] as? String).flatMap(GearSlot.init(rawValue:))
            put("3b 플라스크·호신부 기억·비교", "\(n)|remember-\(k)", ["ask": ask, "slot": try! p.rememberGear(text, slot: slot)?.slot.rawValue ?? "-"] as Dict)
        }
        put("3b 플라스크·호신부 기억·비교", "\(n)|sheet", dump(p.gearSheet()))
        for (id, item) in flaskItems { put("3b 플라스크·호신부 기억·비교", "\(n)|\(id)", dump(p.flaskResult(item)!)) }
    }

    // 요청 한도
    let rl = RateLimiter()
    for (n, o) in (cases["limiter"] as! [Dict]).enumerated() {
        let t = Date(timeIntervalSince1970: (o["t"] as! NSNumber).doubleValue), kind = o["kind"] as! String
        var r: Dict = [:]
        switch o["op"] as! String {
        case "reserve":
            do { r["wait"] = try await rl.reserve(kind, maxWait: (o["max"] as! NSNumber).doubleValue, now: t) }
            catch PriceError.rateLimited(let s) { r["refused"] = s } catch {}
        case "update": await rl.update(kind, headers: o["headers"] as! [String: String], now: t)
        default: await rl.penalize(kind, retryAfter: (o["retry"] as! NSNumber).doubleValue, now: t)
        }
        r["background"] = await rl.allowsBackground(kind, now: t)
        r["blocked"] = await rl.blockedRemaining(now: t)
        r["headroom"] = rl.view.get.headroom(now: t).map { clean(["kind": $0.kind, "left": $0.left, "max": $0.max, "period": $0.period, "blocked": $0.blockedFor]) }
        put("4 요청 한도(RateLimiter)", "\(n)", r)
    }

    for (n, m) in (cases["money"] as! [[NSNumber]]).enumerated() {
        let (d, e) = (m[0].doubleValue, m[1].doubleValue)
        put("5 값 표시·판정", "\(n)", ["text": Money.format(divine: d, exaltedPerDivine: e), "verdict": VerdictRule().judge(divine: d, exaltedPerDivine: e).label])
    }

    // 학습: 스텁 거래소에서 표본을 모아 실제 경로로 배운다
    let fairFile = outDir.appendingPathComponent("fair-weights.json")
    let learner = Pricer(dataDirectory: dataDir, config: PricerConfig(league: "Normal.learn"), fairFile: fairFile)
    await learner.fair.attach(learner)
    await learner.fair.setPolite(false)
    for cat in ["armour.boots", "weapon.crossbow", "accessory.ring"] {
        do {
            let r = try await learner.fair.learn(FairClass.of(tradeCategory: cat)!, league: "Normal.learn")
            put("6 적정가 학습", cat, clean(["samples": r.samples, "features": r.features, "pure": r.pureError, "reason": r.reason, "model": r.model.map(dump)]))
        } catch { put("6 적정가 학습", cat, dump(error)) }
    }

    // 조회: 상황마다 미리보기(두 번: 두 번째는 캐시)·상세
    for scenario in cases["scenarios"] as! [String] {
        for (n, id) in (cases["priced"] as! [String]).enumerated() {
            let league = "\(scenario).\(n)"
            let dir = outDir.appendingPathComponent("live")
            let p = Pricer(dataDirectory: dataDir, config: PricerConfig(league: league), fairFile: dir.appendingPathComponent("\(league)/fair-weights.json"), gearFile: gearFile)
            // 절반은 실시간 검증을 통과한 비중을 준다(적정가가 켜진 경우)
            if n % 2 == 0, scenario == "Normal" || scenario == "Empty" {
                for cat in ["armour.boots", "weapon.crossbow", "accessory.ring"] {
                    guard let m = await learner.fair.model(for: cat, league: "Normal.learn") else { continue }
                    let moved = FairModel(tradeCategory: m.tradeCategory, league: league, fittedAt: m.fittedAt, sampleCount: m.sampleCount, features: m.features,
                                          pairs: m.pairs, highKeys: m.highKeys, highWeight: m.highWeight, highMean: m.highMean, cvError: m.cvError,
                                          baselineError: m.baselineError, evaluated: m.evaluated, enabled: m.enabled, trash: [.init(exalted: 1, score: 0.3, precision: 1, count: 60, lower: 0.96)])
                    await p.fair.recordLive(cat, league: league, check: .init(fairError: 0.8, baselineError: 1, evaluated: n % 4 == 0 ? 20 : 5, checkedAt: Date()), model: moved)
                }
            }
            let item = try! p.parse(texts[id]!)
            for mode in ["preview", "again", "detail"] {
                let v: Dict
                do { v = dump(mode == "detail" ? try await p.detail(item, plan: nil) : try await p.preview(item)) } catch { v = dump(error) }
                put("7 시세 조회(\(scenario))", "\(id)|\(mode)", v)
            }
        }
    }
    try! JSONSerialization.data(withJSONObject: out, options: [.sortedKeys]).write(to: outDir.appendingPathComponent("out.json"))
    sem.signal()
}
sem.wait()
