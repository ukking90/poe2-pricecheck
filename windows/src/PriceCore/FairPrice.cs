using System.Text.RegularExpressions;

namespace PriceCore;

// 적정가 추정(맥 앱 FairPrice.swift 를 옮김)
// - 템 종류마다 "옵션이 값에 주는 영향(상대 비중)"을 실제 매물 표본으로 배운다(FairTrainer).
// - 조회할 때는 그 비중으로 지금 올라온 비슷한 매물 가격을 보정해 적정가를 낸다(FairEstimator).
// - 디스크에는 비중(가격 아님)만 남는다. 가격·매물은 메모리에서만 쓴다.

/// <summary>적정가를 배우는 템 종류(거래소 category 단위)</summary>
public sealed record FairClass(string TradeCategory, string Label)
{
    public bool IsWeapon => TradeCategory.StartsWith("weapon.", StringComparison.Ordinal);
    public bool IsArmour => TradeCategory.StartsWith("armour.", StringComparison.Ordinal) && TradeCategory != "armour.quiver";

    /// <summary>사전 category → 거래소 category</summary>
    private static readonly (string Category, FairClass Class)[] Table =
    [
        ("Crossbow", new("weapon.crossbow", "석궁")), ("Bow", new("weapon.bow", "활")), ("Warstaff", new("weapon.warstaff", "육척봉")),
        ("Spear", new("weapon.spear", "창")), ("One Hand Mace", new("weapon.onemace", "한손 철퇴")),
        ("Two Hand Mace", new("weapon.twomace", "양손 철퇴")), ("Sceptre", new("weapon.sceptre", "셉터")), ("Wand", new("weapon.wand", "마법봉")),
        ("Staff", new("weapon.staff", "지팡이")), ("Talisman", new("weapon.talisman", "부적")),
        ("Body Armour", new("armour.chest", "갑옷")), ("Boots", new("armour.boots", "장화")), ("Gloves", new("armour.gloves", "장갑")),
        ("Helmet", new("armour.helmet", "투구")), ("Shield", new("armour.shield", "방패")), ("Targe", new("armour.shield", "방패")),
        ("Buckler", new("armour.buckler", "버클러")), ("Focus", new("armour.focus", "집중구")), ("Quiver", new("armour.quiver", "화살통")),
        ("Ring", new("accessory.ring", "반지")), ("Amulet", new("accessory.amulet", "목걸이")), ("Belt", new("accessory.belt", "허리띠")),
    ];

    public static FairClass? OfItem(string? category) => Table.FirstOrDefault(r => r.Category == category).Class;
    public static FairClass? OfTrade(string tradeCategory) => All.FirstOrDefault(c => c.TradeCategory == tradeCategory);
    /// <summary>학습 대상 전부(표 순서, 중복 category 는 한 번)</summary>
    public static readonly IReadOnlyList<FairClass> All = [.. Table.Select(r => r.Class).DistinctBy(c => c.TradeCategory)];
}

/// <summary>템 → 숫자(특징)</summary>
public static class FairFeatures
{
    /// <summary>템을 "특징 이름 → 값"으로. 무기는 DPS, 방어구는 최종 방어 수치를 쓰고 그 안에 든 지역 옵션은 뺀다.</summary>
    public static Dictionary<string, double> Bag(ParsedItem item, FairClass cls)
    {
        Dictionary<string, double> b = [];
        void Positive(string key, double? v) { if (v > 0) b[key] = v.Value; }
        if (cls.IsWeapon)
        {
            Positive("prop:pdps", item.Weapon.Pdps);
            Positive("prop:edps", item.Weapon.Edps);
        }
        if (cls.IsArmour)
        {
            Positive("prop:ar", item.Armour.Armour);
            Positive("prop:ev", item.Armour.Evasion);
            Positive("prop:es", item.Armour.EnergyShield);
        }
        foreach (var m in item.Mods)
        {
            if (m.IsOption || m.StatRef is not { } r || m.Value is not { } v) continue;
            if (cls.IsWeapon && QueryBuilder.IsLocalWeaponMod(r)) continue;
            if (cls.IsArmour && QueryBuilder.IsLocalDefenceMod(r)) continue;
            double times = r switch
            {
                "#% to Fire Resistance" or "#% to Cold Resistance" or "#% to Lightning Resistance" => 1,
                "#% to all Elemental Resistances" => 3,
                _ => 0,
            };
            var key = times > 0 ? "pseudo:res" : r;
            b[key] = b.GetValueOrDefault(key) + (times > 0 ? v * times : v);
        }
        return b;
    }

    /// <summary>거래소 매물 → ParsedItem(종류·옵션·수치만). 적정가 학습·검증용.
    /// 옵션 글자 대신 거래소 스탯 id 로 사전을 찾으므로 언어와 무관하다.</summary>
    public static ParsedItem? ItemOf(Listing listing, GameData data, FairClass cls)
    {
        if (listing.Detail is not { } d) return null;
        var baseInfo = data.ItemsNamed(d.BaseType).FirstOrDefault(x => x.Ns == ItemInfo.Space.Item);
        var item = new ParsedItem
        {
            Lang = data.Lang, ItemClass = cls.Label, Rarity = d.Rarity == "Magic" ? Rarity.Magic : Rarity.Rare,
            Name = d.BaseType, BaseType = d.BaseType, Info = baseInfo, BaseInfo = baseInfo,
            ItemLevel = listing.ItemLevel, IsCorrupted = listing.Corrupted,
        };
        // DPS 만 맞으면 되므로 (값, 값) × 초당 1회로 넣는다
        if (d.Pdps is { } p && p > 0) { item.Weapon.Physical = (p, p); item.Weapon.AttacksPerSecond = 1; }
        if (d.Edps is { } e && e > 0) { item.Weapon.Elemental = [(e, e)]; item.Weapon.AttacksPerSecond = 1; }
        (item.Armour.Armour, item.Armour.Evasion, item.Armour.EnergyShield) = ((int?)d.Armour, (int?)d.Evasion, (int?)d.EnergyShield);
        var matcher = new StatMatcher(data);
        foreach (var m in d.Mods)
        {
            if (data.StatIndexOfTradeId(m.StatId) is not { } si) continue;
            var st = data.Stat(si);
            if (st.IsOption) continue; // 선택형(스킬 부여 등)은 값이 글자에 없어 뺀다
            var type = ModTypes.Parse(m.Type) ?? ModType.Explicit;
            // 값은 템 텍스트와 같은 매처로 읽는다("1초마다 생명력 1.6 재생"의 1 은 문구). 같은 스탯이 아니면 숫자 평균.
            var value = matcher.Find(m.Text, type) is { } hit && hit.StatIndex == si ? hit.Value : m.Value;
            item.Mods.Add(new ParsedMod(m.Text, type, st.Ref, m.StatId, value, null, null, null, st.Better, false));
        }
        return item;
    }
}

/// <summary>배운 비중(디스크에 남는 것: 가격 없이 비중만)</summary>
/// <param name="HighKeys">"높은 굴림 핵심 옵션 개수"에 쓰는 특징 번호</param>
/// <param name="CvError">표본 안 교차 검증: 로그 오차 중앙값(새 방식)</param>
/// <param name="BaselineError">표본 안 교차 검증: 로그 오차 중앙값(지금 방식)</param>
/// <param name="Trash">빠른 버림 경계(점수). 쓰는 곳은 실시간 검증을 통과한 종류의 희귀 템뿐이다.</param>
/// <param name="Live">실시간 검증 결과. 켬/끔은 이것으로만 정한다(표본 안 검증은 실측과 어긋났다).</param>
public sealed record FairModel(string TradeCategory, string League, DateTime FittedAt, int SampleCount,
    IReadOnlyList<FairModel.Feature> Features, IReadOnlyList<FairModel.Pair> Pairs, IReadOnlyList<int> HighKeys, double HighWeight,
    double HighMean, double CvError, double BaselineError, int Evaluated, bool Enabled,
    IReadOnlyList<FairModel.TrashBoundary>? Trash = null, FairModel.LiveCheck? Live = null)
{
    /// <param name="Scale">값 ÷ Scale 로 0~1 근처에 맞춘다(표본 상위 10% 값)</param>
    /// <param name="Weight">log(가격)에 주는 영향(정규화 값 1당). 가격이 아니라 비율이다.</param>
    /// <param name="Mean">표본 평균(정규화 값). "보통 템보다 얼마나" 설명용</param>
    public sealed record Feature(string Key, double Scale, double Weight, double Mean);

    /// <summary>핵심 옵션 둘이 같이 높을 때의 추가 영향(조합 효과)</summary>
    public sealed record Pair(int A, int B, double Weight, double Mean);

    public sealed record LiveCheck(double FairError, double BaselineError, int Evaluated, DateTime CheckedAt);

    /// <param name="Precision">경계 아래 표본 중 기준 이하 비율</param>
    /// <param name="Lower">그 비율의 Wilson 하한(한쪽 95%). 없는 경계는 예전 규칙으로 만든 것이라 쓰지 않는다.</param>
    public sealed record TrashBoundary(double Exalted, double Score, double Precision, int Count, double? Lower = null);

    /// <summary>실시간 검증에서 지금 방식보다 나았을 때만 화면에 쓴다</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Usable => Live is { Evaluated: >= 10 } l && l.FairError < l.BaselineError;

    internal const double HighThreshold = 0.75;

    /// <summary>기준(엑잘) 이하로 쓸 수 있는 가장 큰 경계(기준보다 큰 경계, 예전 규칙 경계는 쓰지 않음)</summary>
    public TrashBoundary? BoundaryAtMost(double exalted) =>
        (Trash ?? []).Where(b => b.Exalted <= exalted + 1e-9 && b.Lower != null).MaxBy(b => b.Exalted);

    private double[] Normalized(IReadOnlyDictionary<string, double> bag) =>
        [.. Features.Select(f => Math.Max(-3, Math.Min(3, bag.GetValueOrDefault(f.Key) / f.Scale)))];

    private double HighCount(double[] x) => HighKeys.Count(k => x[k] >= HighThreshold);

    /// <summary>상대 점수(log 가격 차이만 의미 있음, 절편 없음)</summary>
    public double Score(IReadOnlyDictionary<string, double> bag)
    {
        var x = Normalized(bag);
        double s = 0;
        for (int i = 0; i < Features.Count; i++) s += Features[i].Weight * x[i];
        foreach (var p in Pairs) s += p.Weight * x[p.A] * x[p.B];
        return s + HighWeight * HighCount(x);
    }

    /// <summary>특징별 기여(보통 템 대비 log 비율). 조합 항은 관련 특징에 나눠 준다.</summary>
    public List<(string Key, double Value)> Contributions(IReadOnlyDictionary<string, double> bag)
    {
        var x = Normalized(bag);
        var c = Features.Select((f, i) => f.Weight * (x[i] - f.Mean)).ToArray();
        foreach (var p in Pairs)
        {
            double d = p.Weight * (x[p.A] * x[p.B] - p.Mean) / 2;
            c[p.A] += d;
            c[p.B] += d;
        }
        var hits = HighKeys.Where(k => x[k] >= HighThreshold).ToList();
        double hd = HighWeight * (HighCount(x) - HighMean);
        foreach (int k in hits) c[k] += hd / hits.Count;
        return [.. Features.Select((f, i) => (f.Key, c[i]))];
    }
}

/// <summary>표본 → 비중</summary>
public static class FairTrainer
{
    /// <param name="Price">디바인(메모리에서만)</param>
    public sealed record Sample(string Id, ParsedItem Item, IReadOnlyDictionary<string, double> Bag, double Price);

    /// <param name="PureError">절편까지 쓴 순수 모델 오차(참고)</param>
    public sealed record Report(FairModel? Model, int Samples, int Features, double? PureError, string? Reason);

    /// <summary>빠른 버림 경계를 구하는 기준들(엑잘). 설정 기준 이하 중 가장 큰 것을 쓴다.</summary>
    private static readonly double[] TrashLevels = [0.5, 1, 2, 3, 5];
    /// <summary>경계 아래 표본 중 기준 이하 비율의 Wilson 하한이 이 이상이어야 한다</summary>
    private const double TrashPrecision = 0.95;
    /// <summary>Wilson 하한의 z(한쪽 95%)</summary>
    private const double TrashZ = 1.645;
    private const int TrashMinCount = 20;
    /// <summary>경계 바로 아래 이만큼은 그 구간만 따로 봐도 95% 이상이어야 한다(누적 비율이 앞쪽 싼 템에 가려지지 않게)</summary>
    private const int TrashWindow = 10;

    /// <summary>비율 cheap/n 의 Wilson 점수 하한</summary>
    internal static double WilsonLower(int cheap, int n)
    {
        if (n <= 0) return 0;
        double nn = n, p = cheap / nn, z2 = TrashZ * TrashZ;
        return (p + z2 / (2 * nn) - TrashZ * Math.Sqrt((p * (1 - p) + z2 / (4 * nn)) / nn)) / (1 + z2 / nn);
    }

    /// <summary>표본이 너무 적으면 Model 이 null. exaltedPerDivine 이 있으면 빠른 버림 경계도 구한다.</summary>
    public static Report Fit(IEnumerable<Sample> all, FairClass cls, string league, DateTime? now = null, double? exaltedPerDivine = null)
    {
        var samples = all.Where(s => s.Price > 0).ToList();
        if (samples.Count < 40) return new Report(null, samples.Count, 0, null, $"표본 부족({samples.Count}개)");
        var spec = Spec.Make(samples);
        if (spec.Keys.Count == 0) return new Report(null, samples.Count, 0, null, "공통 옵션 없음");
        // 1) 조합 항 없이 → 2) 상위 핵심 옵션으로 조합 항을 붙여 → 교차 검증으로 나은 쪽
        var top = new Config(spec, [], 3).Fit(samples).TopKeys(samples, 4);
        List<Config> candidates = [];
        foreach (double lambda in new[] { 1.0, 3, 10 })
        {
            candidates.Add(new Config(spec, [], lambda));
            if (top.Count >= 2) candidates.Add(new Config(spec, top, lambda));
        }
        var (best, eval) = candidates.Select(c => (c, e: c.CrossValidate(samples))).ToList().MinBy(p => p.e.Pure);
        var final = best.Fit(best.Trim(samples));
        bool enabled = eval.Evaluated >= 20 && eval.NewError < eval.BaselineError * 0.95;
        var trash = exaltedPerDivine is { } ex && ex > 0 ? TrashBoundaries(eval.Oof, final.B, ex) : null;
        var model = final.ToModel(cls, league, now ?? DateTime.UtcNow, samples, eval, enabled, trash);
        return new Report(model, samples.Count, spec.Keys.Count, eval.Pure, null);
    }

    /// <summary>교차 검증 예측(떼어 둔 템의 예측 log 가격, 실제 가격)으로 기준별 경계 점수를 구한다.
    /// 예측이 낮은 쪽부터 쌓은 앞부분 중 아래 셋을 모두 지키는 가장 긴 것의 끝을 경계로 한다.
    /// - 20개 이상
    /// - 기준 이하 비율의 Wilson 하한(한쪽 95%) ≥ 95% → 전부 싸도 52개는 있어야 한다
    /// - 경계 바로 아래 10개도 따로 95% 이상(= 10개 모두 기준 이하)
    /// simplified: 지금 표본(5엑잘 이하 20개)으로는 이 조건을 넘는 경계가 거의 생기지 않는다 = 빠른 버림이 사실상 꺼지고 늘 조회한다.
    ///             켜려면 싼 가격대 표본을 더 모아야 한다(맥 앱과 같음).</summary>
    internal static List<FairModel.TrashBoundary> TrashBoundaries(IEnumerable<(double Pred, double Price)> oof, double intercept, double exaltedPerDivine)
    {
        var sorted = oof.OrderBy(o => o.Pred).ToList();
        List<FairModel.TrashBoundary> found = [];
        foreach (double level in TrashLevels)
        {
            double limit = level / exaltedPerDivine * 1.0001;
            int cheap = 0;
            FairModel.TrashBoundary? best = null;
            for (int k = 1; k <= sorted.Count; k++)
            {
                if (sorted[k - 1].Price <= limit) cheap++;
                if (k < TrashMinCount) continue;
                double lower = WilsonLower(cheap, k);
                int tail = sorted.GetRange(k - TrashWindow, TrashWindow).Count(o => o.Price <= limit);
                if (lower >= TrashPrecision && (double)tail / TrashWindow >= TrashPrecision)
                    best = new FairModel.TrashBoundary(level, sorted[k - 1].Pred - intercept, (double)cheap / k, k, lower);
            }
            if (best != null) found.Add(best);
        }
        return found;
    }

    /// <summary>특징 목록·정규화 기준</summary>
    private sealed record Spec(IReadOnlyList<string> Keys, IReadOnlyList<double> Scales)
    {
        public static Spec Make(List<Sample> samples)
        {
            Dictionary<string, List<double>> values = [];
            foreach (var s in samples)
            {
                foreach (var (k, v) in s.Bag)
                {
                    if (v == 0) continue;
                    if (!values.TryGetValue(k, out var list)) values[k] = list = [];
                    list.Add(Math.Abs(v));
                }
            }
            int minCount = Math.Max(4, (int)(samples.Count * 0.06));
            var keys = values.Where(p => p.Value.Count >= minCount).OrderByDescending(p => p.Value.Count)
                .ThenBy(p => p.Key, StringComparer.Ordinal).Take(40).Select(p => p.Key).ToList();
            var scales = keys.Select(k =>
            {
                var v = values[k].Order().ToList();
                return Math.Max(v[Math.Min(v.Count - 1, (int)(v.Count * 0.9))], 1e-6);
            }).ToList();
            return new Spec(keys, scales);
        }

        public double[] X(IReadOnlyDictionary<string, double> bag) =>
            [.. Keys.Select((k, i) => Math.Max(-3, Math.Min(3, bag.GetValueOrDefault(k) / Scales[i])))];
    }

    private sealed record Eval(double Pure, double NewError, double BaselineError, int Evaluated, List<(double Pred, double Price)> Oof);

    /// <summary>학습 설정 한 벌(조합 항에 쓸 핵심 옵션, 능형 회귀 세기)</summary>
    private sealed record Config(Spec Spec, IReadOnlyList<int> Top, double Lambda)
    {
        public List<(int A, int B)> Pairs { get; } = [.. Top.SelectMany((a, i) => Top.Skip(i + 1).Select(b => (a, b)))];

        public double[] Row(IReadOnlyDictionary<string, double> bag)
        {
            var x = Spec.X(bag);
            return [.. x, .. Pairs.Select(p => x[p.A] * x[p.B]), .. Top.Count == 0 ? [] : new double[] { HighCount(x) }];
        }

        public double HighCount(double[] x) => Top.Count(k => x[k] >= FairModel.HighThreshold);

        public Fitted Fit(List<Sample> samples)
        {
            var (w, b) = Ridge.Fit([.. samples.Select(s => Row(s.Bag))], [.. samples.Select(s => Math.Log(s.Price))], Lambda);
            return new Fitted(this, w, b);
        }

        /// <summary>잔차가 큰(가격 낚시·실수) 매물을 한 번 걸러 낸다</summary>
        public List<Sample> Trim(List<Sample> samples)
        {
            var f = Fit(samples);
            var r = samples.Select(s => Math.Log(s.Price) - f.PredictLog(s.Bag)).ToList();
            double med = Stats.Median(r);
            double sigma = 1.4826 * Stats.Median([.. r.Select(v => Math.Abs(v - med))]);
            if (!(sigma > 0)) return samples;
            var kept = samples.Where((_, i) => Math.Abs(r[i] - med) <= 3 * sigma).ToList();
            return kept.Count >= samples.Count / 2 ? kept : samples;
        }

        /// <summary>5겹 교차 검증. 지금 방식(핵심 조건을 만족하는 가장 싼 매물 5개의 가운데)과 새 방식(같은 비교 매물을 비중으로 보정)을
        /// 같은 떼어 둔 매물에 대해 비교한다.</summary>
        public Eval CrossValidate(List<Sample> samples)
        {
            List<double> pure = [], newE = [], baseE = [];
            List<(double, double)> oof = [];
            const int folds = 5;
            for (int k = 0; k < folds; k++)
            {
                var test = samples.Where((_, i) => i % folds == k).ToList();
                var train = samples.Where((_, i) => i % folds != k).ToList();
                var f = Fit(Trim(train));
                foreach (var h in test)
                {
                    double y = Math.Log(h.Price), pred = f.PredictLog(h.Bag);
                    pure.Add(Math.Abs(pred - y));
                    oof.Add((pred, h.Price));
                    var comps = Comps.Find(h.Item, train);
                    if (comps.Count == 0) continue;
                    double baseline = comps[Math.Min(comps.Count, 5) / 2].Price;
                    double sh = f.Relative(h.Bag);
                    newE.Add(Math.Abs(Math.Log(Stats.Median([.. comps.Select(c => c.Price * Math.Exp(sh - f.Relative(c.Bag)))])) - y));
                    baseE.Add(Math.Abs(Math.Log(baseline) - y));
                }
            }
            return new Eval(Stats.Median(pure), newE.Count == 0 ? double.PositiveInfinity : Stats.Median(newE),
                            baseE.Count == 0 ? double.PositiveInfinity : Stats.Median(baseE), newE.Count, oof);
        }
    }

    private sealed record Fitted(Config Config, double[] W, double B)
    {
        public double Relative(IReadOnlyDictionary<string, double> bag)
        {
            var row = Config.Row(bag);
            double s = 0;
            for (int i = 0; i < W.Length; i++) s += W[i] * row[i];
            return s;
        }
        public double PredictLog(IReadOnlyDictionary<string, double> bag) => B + Relative(bag);

        /// <summary>값을 크게 올리는 핵심 옵션(영향 × 퍼짐이 큰 것, 양수만)</summary>
        public List<int> TopKeys(List<Sample> samples, int count)
        {
            var xs = samples.Select(s => Config.Spec.X(s.Bag)).ToList();
            return [.. Enumerable.Range(0, Config.Spec.Keys.Count).Select(i => (i, v: W[i] * Stats.Std([.. xs.Select(x => x[i])])))
                .Where(p => p.v > 0).OrderByDescending(p => p.v).Take(count).Select(p => p.i)];
        }

        public FairModel ToModel(FairClass cls, string league, DateTime now, List<Sample> samples, Eval eval, bool enabled,
                                 List<FairModel.TrashBoundary>? trash)
        {
            var spec = Config.Spec;
            var xs = samples.Select(s => spec.X(s.Bag)).ToList();
            double Mean(Func<double[], double> f) => xs.Aggregate(0.0, (s, x) => s + f(x)) / Math.Max(xs.Count, 1);
            int p = spec.Keys.Count;
            return new FairModel(cls.TradeCategory, league, now, samples.Count,
                [.. spec.Keys.Select((k, i) => new FairModel.Feature(k, spec.Scales[i], W[i], Mean(x => x[i])))],
                [.. Config.Pairs.Select((ab, j) => new FairModel.Pair(ab.A, ab.B, W[p + j], Mean(x => x[ab.A] * x[ab.B])))],
                Config.Top, Config.Top.Count == 0 ? 0 : W[p + Config.Pairs.Count], Config.Top.Count == 0 ? 0 : Mean(Config.HighCount),
                eval.NewError, eval.BaselineError, eval.Evaluated, enabled, trash);
        }
    }
}

/// <summary>비교 매물(지금 방식의 조건을 그대로 흉내)</summary>
internal static class Comps
{
    /// <summary>item 의 핵심 조건(QueryBuilder)을 만족하는 표본, 싼 순. 없으면 조건 하나 풀어서 한 번 더(앱과 같음).</summary>
    public static List<FairTrainer.Sample> Find(ParsedItem item, List<FairTrainer.Sample> pool)
    {
        var plan = QueryBuilder.Plan(item);
        var found = pool.Where(s => Passes(plan, s.Item)).ToList();
        if (found.Count == 0 && plan.Relaxed() is { } looser) found = [.. pool.Where(s => Passes(looser, s.Item))];
        return [.. found.OrderBy(s => s.Price).Take(10)];
    }

    private static readonly FairClass AnyAccessory = new("accessory.any", "");

    private static bool Passes(SearchPlan plan, ParsedItem item)
    {
        foreach (var f in plan.Filters.Where(f => f.Enabled))
        {
            double? v = f.Id switch
            {
                "equipment_filters.pdps" => item.Weapon.Pdps,
                "equipment_filters.edps" => item.Weapon.Edps,
                "equipment_filters.dps" => item.Weapon.Dps,
                "equipment_filters.ar" => item.Armour.Armour,
                "equipment_filters.ev" => item.Armour.Evasion,
                "equipment_filters.es" => item.Armour.EnergyShield,
                QueryBuilder.TotalResist => FairFeatures.Bag(item, AnyAccessory).TryGetValue("pseudo:res", out var r) ? r : null,
                _ => item.Mods.Where(m => m.TradeId == f.Id && m.Value != null).Select(m => m.Value!.Value).ToList() is { Count: > 0 } vals
                    ? vals.Aggregate(0.0, (a, b) => a + b) : null,
            };
            if (v is not { } value || value < f.Min || value > f.Max) return false;
        }
        return true;
    }
}

public enum Confidence { High, Medium, Low }

public static class Confidences
{
    public static string Label(this Confidence c) => c switch { Confidence.High => "높음", Confidence.Medium => "보통", _ => "낮음" };
}

/// <summary>조회할 때 보이는 적정가</summary>
/// <param name="Improvement">지금 방식 대비 오차가 얼마나 줄었는지(0.2 = 20% 작음)</param>
public sealed record FairEstimate(double Divine, double Low, double High, Confidence Confidence, string ConfidenceWhy,
                                  IReadOnlyList<FairEstimate.Reason> Reasons, int Comps, int SampleCount, DateTime FittedAt, double Improvement)
{
    /// <param name="Label">쉬운 말 이름("이동 속도 25% 증가", "물리 DPS 213")</param>
    /// <param name="Short">짧은 이름(미리보기용, 숫자 뺌)</param>
    /// <param name="Effect">보통 템 대비 값 영향(+0.4 = 40% 비쌈)</param>
    public sealed record Reason(string Label, string Short, double Effect, bool Missing);
}

/// <param name="Label">템 종류 이름(석궁…)</param>
public sealed record FairStatus(FairStatus.Kinds Kind, string Label = "", FairEstimate? Estimate = null)
{
    public enum Kinds
    {
        /// <summary>적정가 대상 아님(화폐·고유템 등)</summary>
        NotApplicable,
        /// <summary>이 종류는 아직 배우지 않음(배경 학습 대기)</summary>
        NotLearned,
        /// <summary>배웠지만 지금 방식보다 낫지 않아 꺼 둠</summary>
        Disabled,
        /// <summary>배웠지만 실시간 검증 전이라 꺼 둠</summary>
        Unverified,
        /// <summary>비교할 매물이 없음</summary>
        NoComps,
        Ready,
    }
    public static readonly FairStatus NotApplicable = new(Kinds.NotApplicable);
    public static FairStatus Ready(FairEstimate e) => new(Kinds.Ready, "", e);
}

public static partial class FairEstimator
{
    public static FairEstimate? Estimate(ParsedItem item, FairClass cls, FairModel model, IEnumerable<Listing> listings,
                                         IReadOnlyDictionary<string, double> listingDivine, GameData data)
    {
        var mine = FairFeatures.Bag(item, cls);
        double sMine = model.Score(mine);
        List<double> adjusted = [], shifts = [];
        foreach (var l in listings)
        {
            if (!listingDivine.TryGetValue(l.Id, out var price) || price <= 0 || FairFeatures.ItemOf(l, data, cls) is not { } other) continue;
            double shift = sMine - model.Score(FairFeatures.Bag(other, cls));
            shifts.Add(shift);
            adjusted.Add(price * Math.Exp(shift));
        }
        if (adjusted.Count == 0) return null;
        adjusted.Sort();
        double mid = Stats.Median(adjusted), lo = Stats.Quantile(adjusted, 0.25), hi = Stats.Quantile(adjusted, 0.75);

        // 믿을 만함: 비교 매물 수, 보정값끼리의 퍼짐, 보정 폭
        List<string> problems = [];
        if (adjusted.Count < 5) problems.Add($"비교 매물 {adjusted.Count}개뿐");
        if (lo > 0 && hi / lo > 2) problems.Add("비교 매물 값 차이 큼");
        if (Stats.Median([.. shifts.Select(Math.Abs)]) > Math.Log(2)) problems.Add("비슷한 매물이 적어 보정 폭 큼");
        var confidence = problems.Count switch { 0 => Confidence.High, 1 => Confidence.Medium, _ => Confidence.Low };
        var why = problems.Count == 0 ? $"비교 매물 {adjusted.Count}개, 값이 고름" : string.Join(" · ", problems);

        // 값을 만든 옵션: 보통 템 대비 기여가 큰 순
        var reasons = model.Contributions(mine).Where(c => Math.Abs(c.Value) >= Math.Log(1.05))
            .OrderByDescending(c => Math.Abs(c.Value)).Take(3).Select(c =>
            {
                var (label, shortName, missing) = Describe(c.Key, item, mine, data);
                return new FairEstimate.Reason(label, shortName, Math.Exp(c.Value) - 1, missing);
            }).ToList();
        double improvement = model.Live is { } live ? (live.BaselineError > 0 ? 1 - live.FairError / live.BaselineError : 0)
            : model.BaselineError > 0 ? 1 - model.CvError / model.BaselineError : 0;
        return new FairEstimate(mid, lo, hi, confidence, why, reasons, adjusted.Count, model.SampleCount, model.FittedAt, improvement);
    }

    /// <summary>특징 이름 → (쉬운 말, 짧은 말, 내 템에 없는지)</summary>
    private static (string, string, bool) Describe(string key, ParsedItem item, Dictionary<string, double> bag, GameData data)
    {
        bool have = bag.TryGetValue(key, out var v);
        string? name = key switch
        {
            "prop:pdps" => "물리 DPS", "prop:edps" => "원소 DPS", "prop:ar" => "방어도", "prop:ev" => "회피", "prop:es" => "에너지 보호막",
            "pseudo:res" => "원소 저항 합계", _ => null,
        };
        if (name != null)
            return have ? ($"{name} {(key == "pseudo:res" ? $"+{(long)v}%" : $"{(long)v}")}", name, false) : ($"{name} 없음", name, true);
        if (have && item.Mods.FirstOrDefault(m => m.StatRef == key) is { } mod) return (mod.Text, Short(mod.Text), false);
        var text = data.StatIndexOfRef(key) is { } i ? data.StatText(i) ?? key : key;
        var plain = Short(Text.Trim(text.Replace("#", "").Replace("  ", " ")));
        return ($"{plain} 없음", plain, true);
    }

    [GeneratedRegex(@"[+-]?\d+(?:\.\d+)?%?", RegexOptions.CultureInvariant)]
    private static partial Regex Numbers();

    /// <summary>"이동 속도 25% 증가" → "이동 속도 증가"</summary>
    private static string Short(string s) =>
        string.Join(" ", Numbers().Replace(s, "").Replace("~", "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
}

internal static class Stats
{
    public static double Median(List<double> v) => Quantile([.. v.Order()], 0.5);

    /// <summary>정렬된 배열의 분위수(선형 보간)</summary>
    public static double Quantile(List<double> sorted, double q)
    {
        if (sorted.Count == 0) return double.NaN;
        double pos = q * (sorted.Count - 1);
        int i = (int)pos;
        double f = pos - i;
        return i + 1 < sorted.Count ? sorted[i] * (1 - f) + sorted[i + 1] * f : sorted[i];
    }

    public static double Std(List<double> v)
    {
        if (v.Count <= 1) return 0;
        double m = v.Aggregate(0.0, (a, b) => a + b) / v.Count;
        return Math.Sqrt(v.Aggregate(0.0, (a, b) => a + (b - m) * (b - m)) / (v.Count - 1));
    }
}

/// <summary>능형 회귀(절편 포함, 절편은 벌점 없음). 특징 수십 개라 정규방정식 + 촐레스키로 충분하다.</summary>
internal static class Ridge
{
    public static (double[] W, double B) Fit(double[][] X, double[] y, double lambda)
    {
        int n = X.Length, p = n == 0 ? 0 : X[0].Length;
        if (n == 0 || p == 0) return (new double[p], y.Length == 0 ? 0 : y.Aggregate(0.0, (a, b) => a + b) / y.Length);
        var xm = Enumerable.Range(0, p).Select(j => X.Aggregate(0.0, (s, row) => s + row[j]) / n).ToArray();
        double ym = y.Aggregate(0.0, (a, b) => a + b) / n;
        var A = new double[p * p];
        var c = new double[p];
        for (int r = 0; r < n; r++)
        {
            var row = X[r];
            double yr = y[r] - ym;
            for (int i = 0; i < p; i++)
            {
                double xi = row[i] - xm[i];
                c[i] += xi * yr;
                for (int j = i; j < p; j++) A[i * p + j] += xi * (row[j] - xm[j]);
            }
        }
        for (int i = 0; i < p; i++)
        {
            A[i * p + i] += lambda;
            for (int j = 0; j < i; j++) A[i * p + j] = A[j * p + i];
        }
        var w = Solve(A, c, p) ?? new double[p];
        double dot = 0;
        for (int i = 0; i < p; i++) dot += w[i] * xm[i];
        return (w, ym - dot);
    }

    /// <summary>대칭 양의 정부호 A·x = c (촐레스키)</summary>
    private static double[]? Solve(double[] A, double[] c, int p)
    {
        var L = new double[p * p];
        for (int i = 0; i < p; i++)
        {
            for (int j = 0; j <= i; j++)
            {
                double s = A[i * p + j];
                for (int k = 0; k < j; k++) s -= L[i * p + k] * L[j * p + k];
                if (i == j)
                {
                    if (!(s > 1e-12)) return null;
                    L[i * p + i] = Math.Sqrt(s);
                }
                else L[i * p + j] = s / L[j * p + j];
            }
        }
        var z = new double[p];
        for (int i = 0; i < p; i++)
        {
            double s = c[i];
            for (int k = 0; k < i; k++) s -= L[i * p + k] * z[k];
            z[i] = s / L[i * p + i];
        }
        var x = new double[p];
        for (int i = p - 1; i >= 0; i--)
        {
            double s = z[i];
            for (int k = i + 1; k < p; k++) s -= L[k * p + i] * x[k];
            x[i] = s / L[i * p + i];
        }
        return x;
    }
}
