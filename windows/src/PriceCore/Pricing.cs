namespace PriceCore;

/// <summary>한눈 판정. Check: 싸게 나왔지만 과소평가일 수 있어 "버려" 대신 직접 확인을 권함(UnderpriceGuard)</summary>
public enum Verdict { Trash, Sell, Valuable, Unknown, Check }

public static class Verdicts
{
    public static string Label(this Verdict v) => v switch
    {
        Verdict.Trash => "버려", Verdict.Sell => "팔아", Verdict.Valuable => "비쌈!", Verdict.Check => "확인 필요", _ => "?",
    };
}

/// <param name="TrashBelowExalted">이 엑잘 미만이면 "버려"</param>
/// <param name="ValuableFromDivine">이 디바인 이상이면 "비쌈!"</param>
public sealed record VerdictRule(double TrashBelowExalted = 2, double ValuableFromDivine = 1)
{
    public Verdict Judge(double? divine, double exaltedPerDivine) =>
        divine is not { } d ? Verdict.Unknown
        : d >= ValuableFromDivine ? Verdict.Valuable
        : exaltedPerDivine > 0 && d * exaltedPerDivine < TrashBelowExalted ? Verdict.Trash
        : Verdict.Sell;
}

public static class Money
{
    /// <summary>디바인 값 → "1.4 디바인" / "35 엑잘" / "0.3 엑잘"</summary>
    public static string Format(double divine, double exaltedPerDivine)
    {
        if (divine >= 1 || exaltedPerDivine <= 0)
            return divine >= 10 ? $"{(long)Text.Round(divine)} 디바인" : $"{Text.Fixed(divine, 1)} 디바인";
        double ex = divine * exaltedPerDivine;
        return ex >= 10 ? $"{(long)Text.Round(ex)} 엑잘" : $"{Text.Fixed(ex, ex >= 1 ? 1 : 2)} 엑잘";
    }

    /// <summary>거래소 화폐 id 한국어 짧은 이름(표시용)</summary>
    public static string ShortName(string id) => id switch
    {
        "divine" => "디바인", "exalted" => "엑잘", "chaos" => "카오스", "alch" => "연금술", "annul" => "소멸", "regal" => "리갈",
        "vaal" => "바알", "chance" => "기회", "aug" => "확대", "transmute" => "진화", "mirror" => "거울", _ => id,
    };
}

/// <summary>시세 출처. Learned: 배운 비중으로 판단(거래소 조회 안 함)</summary>
public enum QuoteSource { Ninja, Trade, Exchange, Learned }

public static class QuoteSources
{
    public static string Label(this QuoteSource s) => s switch
    {
        QuoteSource.Ninja => "poe.ninja 평균", QuoteSource.Trade => "거래소 매물", QuoteSource.Exchange => "거래소 화폐 교환", _ => "학습 판단",
    };
}

/// <summary>조회 결과. 캐시에 넣고 꺼낼 때는 얕은 사본(with {})을 쓴다 — 목록은 바꾸지 않고 새로 끼운다.</summary>
public sealed record PriceQuote
{
    public required QuoteSource Source { get; init; }
    /// <summary>대표 가격(한 개, 디바인). 판정 기준</summary>
    public double? Divine { get; init; }
    /// <summary>가장 싼 매물(디바인)</summary>
    public double? MinDivine { get; init; }
    /// <summary>묶음(중첩 개수) 전체 값</summary>
    public double? StackDivine { get; init; }
    public double ExaltedPerDivine { get; init; }
    /// <summary>판정. 과소평가 방지로 "버려"가 "확인 필요"로 바뀔 수 있다</summary>
    public Verdict Verdict { get; set; }
    public IReadOnlyList<Listing> Listings { get; init; } = [];
    public IReadOnlyDictionary<string, double> ListingDivine { get; init; } = new Dictionary<string, double>();
    public int? Total { get; init; }
    public string? QueryId { get; init; }
    public string? WebUrl { get; init; }
    public SearchPlan? Plan { get; init; }
    public string? Note { get; init; }
    public DateTime FetchedAt { get; init; } = DateTime.UtcNow;
    public bool FromCache { get; set; }
    /// <summary>적정가(희귀·마법 장비만). 배운 비중 + 이 조회의 실시간 매물로 계산</summary>
    public FairStatus Fair { get; set; } = FairStatus.NotApplicable;
    /// <summary>판매가 추천(거래소 매물 조회일 때만)</summary>
    public SaleAdvice? Sale { get; set; }
    /// <summary>학습 판단으로 버린 템의 기준(엑잘)</summary>
    public double? LearnedBelowExalted { get; init; }
    /// <summary>내 장비와 비교(로컬). 캐시에 넣지 않고 조회 때마다 새로 계산</summary>
    public GearResult? Gear { get; set; }
    /// <summary>플라스크·호신부: 내 것과 무엇이 다른지(로컬). Gear 와 같이 조회 때마다 새로 계산</summary>
    public FlaskResult? Flask { get; init; }
    /// <summary>"확인 필요"로 올린 까닭(UnderpriceGuard)</summary>
    public IReadOnlyList<string> CheckReasons { get; set; } = [];
    /// <summary>비슷한 매물이 없어 조건 하나를 풀어 찾은 값(비교가 덜 정확)</summary>
    public bool Relaxed { get; set; }
    /// <summary>시세 출처가 알려 준 불확실함(poe.ninja 고유템: 변형별 값 차이 큼·매물 적음). "버려"면 "확인 필요" 까닭이 된다</summary>
    public IReadOnlyList<string> PriceDoubts { get; init; } = [];
    /// <summary>"확인 필요"로 올리기 전 판정(UnderpriceGuard 가 다시 따질 때 되돌림)</summary>
    public Verdict? Judged { get; set; }
    /// <summary>미감정 고유: 같은 베이스 후보 중 poe.ninja 값이 가장 높은 것</summary>
    public CandidateTop? Top { get; set; }

    public sealed record CandidateTop(string Name, double Divine);

    /// <summary>"확인 필요" 까닭 줄. 싸게 나와서 올렸으면 "싸게 나왔지만 확인", 그 밖(미감정 고유 등)은 "확인"</summary>
    public string? CheckLine => CheckReasons.Count == 0 ? null
        : (Judged == Verdict.Trash ? "싸게 나왔지만 확인: " : "확인: ") + string.Join(" · ", CheckReasons);

    public string Format(double divine) => Money.Format(divine, ExaltedPerDivine);

    /// <summary>미리보기에 보일 판매가 추천. "확인 필요"면 싸게 내놓지 않게 숨긴다(상세에서 '참고용'으로 보임)</summary>
    public SaleAdvice? PreviewSale => Verdict == Verdict.Check ? null : Sale;
    public bool SaleIsReferenceOnly => Verdict == Verdict.Check && Sale != null;

    /// <summary>미리보기 적정가 줄(비대칭: 가운데 값과 범위 위쪽만, 아래쪽은 상세에서). 과소평가를 피하려고 위쪽을 같이 보인다.</summary>
    public string FairPreviewLine(FairEstimate e) => $"적정가 {Format(e.Divine)} · 높게는 {Format(e.High)} · 믿음 {e.Confidence.Label()}";

    /// <summary>캐시에서 꺼낸 값이면 받아 온 지 얼마나 됐는지</summary>
    public string? CacheLabel(DateTime? now = null)
    {
        if (!FromCache) return null;
        int minutes = (int)(Math.Max(0, ((now ?? DateTime.UtcNow) - FetchedAt).TotalSeconds) / 60);
        return minutes < 1 ? "캐시(1분 안)" : $"캐시({minutes}분 전)";
    }

    /// <summary>미리보기 한 줄</summary>
    public string Headline
    {
        get
        {
            if (Source == QuoteSource.Learned && LearnedBelowExalted is { } ex) return $"{Text.Short(ex)} 엑잘 이하로 보임";
            if (Divine is not { } d) return Note ?? "시세 정보 없음";
            var s = Format(d);
            if (MinDivine is { } m && m < d * 0.8) s = $"{Format(m)} ~ {s}";
            if (StackDivine is { } st && st > d * 1.5) s += $" · 묶음 {Format(st)}";
            return s;
        }
    }
}

/// <summary>판매가 추천: 빨리 팔리는 가격과 적정가(디바인)</summary>
/// <param name="Quick">비슷한 매물 싼 쪽 5개 중 두 번째(적정가 범위 아래쪽이 더 낮으면 그 값)</param>
/// <param name="Fair">적정가 추정이 켜진 종류면 그 값, 아니면 싼 5개의 가운데</param>
/// <param name="FromEstimate">적정가가 적정가 추정에서 왔는지</param>
public sealed record SaleAdvice(double Quick, double Fair, bool FromEstimate)
{
    public static SaleAdvice? Make(PriceQuote q)
    {
        if (q.Source != QuoteSource.Trade) return null;
        var head = q.Listings.Where(l => q.ListingDivine.ContainsKey(l.Id)).Select(l => q.ListingDivine[l.Id]).Order().Take(5).ToList();
        if (head.Count == 0) return null;
        double quick = head.Count >= 2 ? head[1] : head[0];
        if (q.Fair.Estimate is { } e) return new SaleAdvice(Math.Min(Math.Min(quick, e.Low), e.Divine), e.Divine, true);
        double fair = q.Divine ?? head[head.Count / 2];
        return new SaleAdvice(Math.Min(quick, fair), fair, false);
    }
}

/// <summary>과소평가 방지: 아주 비싼 장비를 싸다고 잘못 판정하지 않는 것이 먼저다.
/// 싸게 판정("버려")할 때만 따진다. 비싸게 본 것은 상세보기(실시간)에서 바로잡히므로 그대로 둔다.</summary>
public static class UnderpriceGuard
{
    /// <summary>이 티어 이하(1이 가장 높음)면 높은 티어</summary>
    private const int HighTier = 2;
    /// <summary>핵심 옵션: 검색 조건 고르기와 같은 중요도(QueryBuilder.Weight) 이 이상</summary>
    private const int KeyWeight = 5;
    /// <summary>비교 매물이 이보다 적으면 값이 불확실</summary>
    private const int MinComps = 3;

    /// <summary>티어를 모르는 감정된 희귀템인지(일반 복사면 높은 티어 핵심 옵션을 볼 수 없다)</summary>
    public static bool TierUnknown(ParsedItem item) => item is { Rarity: Rarity.Rare, IsUnidentified: false, IsAdvancedCopy: false };

    /// <summary>핵심 옵션이 높은 티어로 붙은 것. 고급 복사로 티어를 알 때만 안다.
    /// simplified: 마법템은 일반 복사여도 올리지 않는다(맥 앱과 같음). 넓히려면 TierUnknown 에 마법템을 더한다.</summary>
    public static List<ParsedMod> HighTierKeys(ParsedItem item) =>
        [.. item.Mods.Where(m => m.Tier is <= HighTier && m.Type is not (ModType.Implicit or ModType.Enchant)
                                 && QueryBuilder.Weight(m.StatRef) >= KeyWeight)];

    /// <summary>"버려"를 "확인 필요"로 올릴 까닭(없으면 빈 목록)</summary>
    private static List<string> Reasons(PriceQuote q, ParsedItem item, VerdictRule rule)
    {
        List<string> why = [];
        var high = HighTierKeys(item);
        if (high.Count > 0) why.Add($"핵심 옵션 높은 티어(T{high.Min(m => m.Tier)}) {high.Count}개");
        if (TierUnknown(item)) why.Add("티어 모름(고급 복사 아님)");
        why.AddRange(q.PriceDoubts);
        why.AddRange(UnidentifiedUnique(q, item));
        // 후보를 0~1개로 셌으면(베이스를 데이터에서 못 찾음·데이터에 없는 새 고유) 어느 고유인지 확신할 수 없다
        if (item is { Rarity: Rarity.Unique, IsUnidentified: true, UniqueCandidates.Count: < 2 }) why.Add("미감정 고유, 후보 모름");
        if (q.Source == QuoteSource.Trade)
        {
            int comps = q.Listings.Count(l => q.ListingDivine.ContainsKey(l.Id));
            if (comps < MinComps) why.Add($"비슷한 매물 {comps}개뿐");
            if (q.Relaxed) why.Add("조건 하나 풀어서 찾은 값");
        }
        if (q.Fair.Estimate is { } e)
        {
            if (e.Confidence == Confidence.Low) why.Add("적정가 믿음 낮음");
            if (q.ExaltedPerDivine > 0 && e.High * q.ExaltedPerDivine >= rule.TrashBelowExalted) why.Add($"적정가 높게는 {q.Format(e.High)}");
        }
        return why;
    }

    /// <summary>미감정 고유이고 그 베이스에 고유가 2개 이상: 거래소는 이름 없이 베이스로 찾아 같은 베이스의 싼 고유와 비교된다.
    /// 그래서 값이 이 템의 것이 아니다 → "미감정 고유, 후보 N개"와 후보 중 최고가</summary>
    private static List<string> UnidentifiedUnique(PriceQuote q, ParsedItem item)
    {
        if (item is not { Rarity: Rarity.Unique, IsUnidentified: true, UniqueCandidates.Count: >= 2 }) return [];
        List<string> why = [$"미감정 고유, 후보 {item.UniqueCandidates.Count}개"];
        if (q.Top is { } top) why.Add($"후보 중 최고가 {top.Name} {q.Format(top.Divine)}");
        return why;
    }

    /// <summary>"버려"일 때 까닭이 하나라도 있으면 "확인 필요"로 올린다.
    /// 미감정 고유(후보 2개 이상)는 "팔아"·"?"도 올린다: 값이 같은 베이스의 다른 고유 것이라서. "비쌈!"은 이미 하한이라 그대로.
    /// 여러 번 불러도 된다: 올리기 전 판정(Judged)으로 되돌린 뒤 지금 템으로 다시 따진다(캐시 적중 때 다시 적용).</summary>
    public static void Apply(PriceQuote q, ParsedItem item, VerdictRule rule)
    {
        if (q.Judged is { } j) (q.Verdict, q.Judged, q.CheckReasons) = (j, null, []);
        var why = q.Verdict switch
        {
            Verdict.Trash => Reasons(q, item, rule),
            Verdict.Sell or Verdict.Unknown => UnidentifiedUnique(q, item),
            _ => [],
        };
        if (why.Count == 0) return;
        (q.Judged, q.Verdict, q.CheckReasons) = (q.Verdict, Verdict.Check, why);
    }
}
