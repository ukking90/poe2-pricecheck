import Foundation

/// 옵션 한 줄을 스탯 사전과 맞춘다.
/// 방식(EE2 parser/stat-translations.ts 와 같음): 숫자를 `#`로 바꾼 문자열을 사전에서 찾는다.
/// 숫자 일부가 문구의 일부인 경우(예: "영광의 40%를 유지")를 위해 일부 숫자를 그대로 둔 조합도 시도한다.
struct StatMatcher {
    let data: GameData

    struct Match {
        let statIndex: Int
        let value: Double?
        let rollMin: Double?
        let rollMax: Double?
    }

    private struct Num {
        let range: Range<String.Index>
        let literal: String
        let value: Double
        let min: Double?
        let max: Double?
    }

    // 값 + (선택) 고급 복사 범위 "56(50-70)" / "+12(9-12)" / "-3(-5--1)"
    private static let numberRegex = try! NSRegularExpression(
        pattern: #"(?<![\d)])([+-]?\d+(?:\.\d+)?)(?:\(([+-]?[\d.]+)(?:-([+-]?[\d.]+))?\))?"#)

    func match(_ line: String, type: ModType) -> Match? {
        var text = line.replacingOccurrences(of: "()", with: "")
            .replacingOccurrences(of: "(...)", with: "")
        text = text.trimmingCharacters(in: .whitespaces)
        let nums = Self.numbers(in: text)

        // 숫자 n개 중 그대로 둘 번호 집합. 많이 바꾼 것부터 시도한다.
        let n = min(nums.count, 4)
        var subsets: [[Int]] = []
        for keep in 0...n {
            subsets.append(contentsOf: Self.combinations(n, keep))
        }
        for keepIdx in subsets {
            var out = ""
            var cursor = text.startIndex
            var replaced: [Num] = []
            for (i, num) in nums.enumerated() {
                out += text[cursor..<num.range.lowerBound]
                if i < n, !keepIdx.contains(i) {
                    out += "#"
                    replaced.append(num)
                } else {
                    out += num.literal
                }
                cursor = num.range.upperBound
            }
            out += text[cursor...]
            if let m = lookup(out, type: type, replaced: replaced) { return m }
        }
        return nil
    }

    private func lookup(_ key: String, type: ModType, replaced: [Num]) -> Match? {
        guard let hits = data.matchers(for: key) else { return nil }
        // 이 옵션 종류에 거래 id가 있는 후보를 먼저, 없으면 explicit 로 대신
        let preferred = hits.first { data.stats[Int($0.stat)].tradeId(type.rawValue) != nil }
            ?? hits.first { data.stats[Int($0.stat)].tradeId(ModType.explicit.rawValue) != nil }
            ?? hits.first
        guard let hit = preferred else { return nil }
        var value: Double?
        var lo: Double?
        var hi: Double?
        if !replaced.isEmpty {
            value = replaced.map(\.value).reduce(0, +) / Double(replaced.count)
            let mins = replaced.compactMap(\.min)
            let maxs = replaced.compactMap(\.max)
            if mins.count == replaced.count { lo = mins.reduce(0, +) / Double(mins.count) }
            if maxs.count == replaced.count { hi = maxs.reduce(0, +) / Double(maxs.count) }
        } else if let f = hit.fixedValue {
            value = f
        }
        if hit.negate, let v = value {
            value = -v
            let l = lo
            lo = hi.map { -$0 }
            hi = l.map { -$0 }
        }
        return Match(statIndex: Int(hit.stat), value: value, rollMin: lo, rollMax: hi)
    }

    private static func numbers(in text: String) -> [Num] {
        let ns = text as NSString
        return numberRegex.matches(in: text, range: NSRange(location: 0, length: ns.length)).compactMap { m in
            guard let r = Range(m.range, in: text) else { return nil }
            let v = Double(ns.substring(with: m.range(at: 1))) ?? 0
            var lo: Double?
            var hi: Double?
            if m.range(at: 2).location != NSNotFound {
                lo = Double(ns.substring(with: m.range(at: 2)))
                hi = m.range(at: 3).location != NSNotFound ? Double(ns.substring(with: m.range(at: 3))) : lo
            }
            return Num(range: r, literal: String(text[r]), value: v, min: lo, max: hi)
        }
    }

    private static func combinations(_ n: Int, _ k: Int) -> [[Int]] {
        if k == 0 { return [[]] }
        if k > n { return [] }
        var result: [[Int]] = []
        func rec(_ start: Int, _ acc: [Int]) {
            if acc.count == k { result.append(acc); return }
            guard start < n else { return }
            for i in start..<n { rec(i + 1, acc + [i]) }
        }
        rec(0, [])
        return result
    }
}
