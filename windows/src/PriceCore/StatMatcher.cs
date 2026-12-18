using System.Text;
using System.Text.RegularExpressions;

namespace PriceCore;

/// <summary>옵션 한 줄을 스탯 사전과 맞춘다. 숫자를 `#`로 바꾼 문자열을 사전에서 찾는다.
/// 숫자 일부가 문구의 일부인 경우(예: "영광의 40%를 유지")를 위해 일부 숫자를 그대로 둔 조합도 시도한다.</summary>
internal sealed partial class StatMatcher(GameData data)
{
    public readonly record struct Match(int StatIndex, double? Value, double? RollMin, double? RollMax);

    private readonly record struct Num(int Start, int End, string Literal, double Value, double? Min, double? Max);

    // 값 + (선택) 고급 복사 범위 "56(50-70)" / "+12(9-12)" / "-3(-5--1)"
    [GeneratedRegex(@"(?<![\d)])([+-]?\d+(?:\.\d+)?)(?:\(([+-]?[\d.]+)(?:-([+-]?[\d.]+))?\))?", RegexOptions.CultureInvariant)]
    private static partial Regex NumberRegex();

    public Match? Find(string line, ModType type)
    {
        var text = PriceCore.Text.Trim(line.Replace("()", "").Replace("(...)", ""));
        var nums = Numbers(text);
        // 숫자 n개 중 그대로 둘 번호 집합. 많이 바꾼 것부터 시도한다.
        int n = Math.Min(nums.Count, 4);
        for (int keep = 0; keep <= n; keep++)
        {
            foreach (var keepIdx in Combinations(n, keep))
            {
                var key = new StringBuilder();
                int cursor = 0;
                List<Num> replaced = [];
                for (int i = 0; i < nums.Count; i++)
                {
                    var num = nums[i];
                    key.Append(text, cursor, num.Start - cursor);
                    if (i < n && !keepIdx.Contains(i)) { key.Append('#'); replaced.Add(num); }
                    else key.Append(num.Literal);
                    cursor = num.End;
                }
                key.Append(text, cursor, text.Length - cursor);
                if (Lookup(key.ToString(), type, replaced) is { } m) return m;
            }
        }
        return null;
    }

    private Match? Lookup(string key, ModType type, List<Num> replaced)
    {
        var hits = data.Matchers(key);
        if (hits.Count == 0) return null;
        // 이 옵션 종류에 거래 id가 있는 후보를 먼저, 없으면 explicit 로 대신
        int pick = hits.FindIndex(h => data.Stat(h.Stat).TradeId(type) != null);
        if (pick < 0) pick = hits.FindIndex(h => data.Stat(h.Stat).TradeId(ModType.Explicit) != null);
        var hit = hits[Math.Max(pick, 0)];
        double? value = null, lo = null, hi = null;
        if (replaced.Count > 0)
        {
            value = replaced.Aggregate(0.0, (s, r) => s + r.Value) / replaced.Count;
            if (replaced.All(r => r.Min != null)) lo = replaced.Aggregate(0.0, (s, r) => s + r.Min!.Value) / replaced.Count;
            if (replaced.All(r => r.Max != null)) hi = replaced.Aggregate(0.0, (s, r) => s + r.Max!.Value) / replaced.Count;
        }
        else value = hit.FixedValue;
        if (hit.Negate && value != null) (value, lo, hi) = (-value, -hi, -lo);
        return new Match(hit.Stat, value, lo, hi);
    }

    private static List<Num> Numbers(string text) =>
        [.. NumberRegex().Matches(text).Select(m =>
        {
            double? lo = null, hi = null;
            if (m.Groups[2].Success)
            {
                lo = PriceCore.Text.Double(m.Groups[2].Value);
                hi = m.Groups[3].Success ? PriceCore.Text.Double(m.Groups[3].Value) : lo;
            }
            return new Num(m.Index, m.Index + m.Length, m.Value, PriceCore.Text.Double(m.Groups[1].Value) ?? 0, lo, hi);
        })];

    /// <summary>0..n-1 에서 k 개 고르기(사전 순)</summary>
    private static IEnumerable<int[]> Combinations(int n, int k)
    {
        if (k == 0) return [[]];
        return Enumerable.Range(0, n).SelectMany(first =>
            Combinations(n - first - 1, k - 1).Select(rest => (int[])[first, .. rest.Select(r => r + first + 1)]));
    }
}
