namespace PriceCore;

public sealed record PricerConfig
{
    public string League { get; init; } = "Standard";
    /// <summary>거래소 주소. null 이면 템 언어로 고른다(한국어 → 카카오 거래소)</summary>
    public string? HostOverride { get; init; }
    /// <summary>securable: 즉시 구매 가능만, online: 접속 중 판매자, any: 전부</summary>
    public string Status { get; init; } = "securable";
    public VerdictRule Verdict { get; init; } = new();
    /// <summary>싼 템 기준(엑잘). 학습 판단으로 이 값 이하면 거래소를 부르지 않고 "버려", 시세가 이 값 이하면 미리보기 캐시를 길게</summary>
    public double CheapExalted { get; init; } = 1;
    /// <summary>싼 템 미리보기 캐시 시간(분). 그 밖은 5분</summary>
    public double CheapCacheMinutes { get; init; } = 60;
    /// <summary>내 장비 비교: 장비 밖 원소 저항(패시브·액트 감소 등). 키 res.fire/res.cold/res.lightning. 모르면 비움.</summary>
    public IReadOnlyDictionary<string, double> ResistOffset { get; init; } = new Dictionary<string, double>();
    /// <summary>내 장비: 반지를 3개 끼는지(리추얼리스트 「펼쳐진 손가락」). 아니면 반지는 두 칸만 쓴다</summary>
    public bool ThreeRings { get; init; }
}

/// <summary>조회 순서를 정하는 곳.
/// - 미리보기: 5분 메모리 캐시 사용. 화폐·고유템은 poe.ninja 로 즉시, 나머지는 거래소 매물.
/// - 상세보기: 캐시를 읽지 않고 매번 거래소에 새로 조회(결과로 미리보기 캐시는 갱신).</summary>
public sealed class Pricer
{
    public GameDataStore Store { get; }
    public NinjaClient Ninja { get; }
    public RateLimiter Limiter { get; }
    /// <summary>적정가 비중 배경 학습(디스크에는 비중만)</summary>
    public FairLearner Fair { get; }
    /// <summary>내 장비(부위별 템 텍스트, 사용자가 단축키로 기억한 것)</summary>
    public MyGear MyGear { get; }
    /// <summary>빌드 우선순위(Maxroll 기준, 처음 쓸 때 한 번 읽음). 못 읽으면 null</summary>
    public BuildProfile? Profile => _profile.Value;
    /// <summary>플라스크·호신부 옵션 표와 많이 쓴 종류(처음 쓸 때 한 번 읽음)</summary>
    public FlaskGuide FlaskGuide => _flaskGuide.Value;

    internal TtlCache<string, PriceQuote> PreviewCache { get; } = new(300, 64);
    private readonly Http _http;
    private readonly Func<string?> _cookie;
    private readonly Lazy<BuildProfile?> _profile;
    private readonly Lazy<FlaskGuide> _flaskGuide;
    private volatile PricerConfig _config;

    /// <param name="limitFile">거래소 차단이 풀리는 때를 적어 두는 파일(앱을 다시 켜도 지키게)</param>
    public Pricer(string dataDirectory, PricerConfig config, Func<string?>? cookie = null, string? fairFile = null, string? gearFile = null,
                  Http? http = null, string? limitFile = null)
    {
        Limiter = new RateLimiter(limitFile);
        _http = http ?? new Http();
        _config = config;
        _cookie = cookie ?? (() => null);
        Store = new GameDataStore(dataDirectory);
        Ninja = new NinjaClient(_http);
        Fair = new FairLearner(fairFile);
        Fair.Attach(this);
        MyGear = new MyGear(gearFile);
        _flaskGuide = new(() => new FlaskGuide(dataDirectory));
        _profile = new(() =>
        {
            try { return BuildProfile.Load(Path.Combine(dataDirectory, "build-crossbow-tactician.json")); }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { return null; }
        });
    }

    /// <summary>바꾸면 미리보기 캐시를 비운다</summary>
    public PricerConfig Config
    {
        get => _config;
        set { _config = value; PreviewCache.Clear(); }
    }

    // 내 장비

    /// <summary>장착한 템 텍스트를 내 장비로 기억한다. 장비가 아니면 null. slot: 사용자가 고른 칸(무기·보조 손 1번·2번, 호신부 1~3).</summary>
    public (GearSlot Slot, ParsedItem Item)? RememberGear(string text, GearSlot? slot = null)
    {
        var item = Parse(text);
        return MyGear.Remember(text, item, slot, threeRings: Config.ThreeRings) is { } s ? (s, item) : null;
    }

    /// <summary>무기를 기억하기 전에 1번·2번 칸을 물어야 하면 그 템. 같은 텍스트가 이미 한 칸에 있으면 null(그 칸을 그대로 쓴다).</summary>
    public ParsedItem? GearNeedsWeaponChoice(string text)
    {
        var item = Parse(text);
        return MyGear.NeedsWeaponChoice(text, item) ? item : null;
    }

    /// <summary>기억하기 전에 어느 칸인지 물어야 하면 그 템과 고를 칸들(무기·보조 손 1번·2번, 호신부 1~3). 아니면 null</summary>
    public (ParsedItem Item, IReadOnlyList<GearSlot> Slots)? GearSlotChoices(string text)
    {
        var item = Parse(text);
        return MyGear.SlotChoices(text, item) is { Count: > 0 } slots ? (item, slots) : null;
    }

    /// <summary>기억한 내 장비의 원소 저항 합계(불/냉/번). 설정에서 장비 밖 저항을 구할 때 쓴다.</summary>
    public Dictionary<string, double> GearResistTotals()
    {
        Dictionary<string, double> t = [];
        // 2번 세트(무기·보조 손)는 빼고 센다: 비교와 같이 평소 1번 세트를 든 것으로 본다(추정)
        var rings = GearSlots.Rings(Config.ThreeRings);
        foreach (var (s, item) in MyGear.Parsed(Parse).Where(p => !p.Key.IsSecondSet() && (!p.Key.IsRing() || rings.Contains(p.Key))))
            foreach (var (k, v) in GearStats.Of(item, s)) if (GearStats.Elements.Contains(k)) t[k] = t.GetValueOrDefault(k) + v;
        return t;
    }

    /// <summary>내 장비와 비교(로컬, 거래소 호출 없음). 내 장비를 하나도 기억하지 않았으면 null.</summary>
    public GearResult? GearResultFor(ParsedItem item) =>
        GearSlots.Of(item) == null || MyGear.Entries.Count == 0 || Profile is not { } profile ? null
            : GearCompare.Compare(item, MyGear.Parsed(Parse), profile, Config.ResistOffset, Config.ThreeRings);

    /// <summary>플라스크·호신부를 내 것과 비교(로컬, 거래소 호출 없음). 플라스크·호신부가 아니면 null.</summary>
    public FlaskResult? FlaskResultFor(ParsedItem item) =>
        GearSlots.Of(item)?.IsFlaskOrCharm() == true ? FlaskCompare.Compare(item, MyGear.Parsed(Parse), FlaskGuide) : null;

    /// <summary>내 장비 화면에 보일 내용</summary>
    public GearSheet GearSheet() => PriceCore.GearSheet.Make(MyGear.Parsed(Parse), FlaskGuide, MyGear.Problem, Config.ThreeRings);

    // 공통

    public ParsedItem Parse(string text) =>
        ClientStrings.Detect(text) is { } lang ? new ItemParser(Store.Data(lang)).Parse(text) : throw PriceError.NotAnItem();

    internal TradeClient Client(Lang lang, double maxWait) =>
        new(Config.HostOverride ?? lang.DefaultTradeHost(), Limiter, _http, _cookie, maxWait);

    public Task<List<League>> Leagues(Lang lang = Lang.Ko) => Client(lang, 5).Leagues();

    public static League? DefaultLeague(IReadOnlyList<League> leagues) =>
        leagues.FirstOrDefault(l => l.Id is not ("Standard" or "Hardcore") && !l.Id.StartsWith("HC ", StringComparison.Ordinal))
        ?? leagues.FirstOrDefault();

    /// <summary>사용자 조회 동안 배경 학습을 멈춰 둔다</summary>
    private async Task<PriceQuote> AsUser(ParsedItem item, Func<Task<PriceQuote>> body)
    {
        Fair.UserBegan();
        try { return await body() with { Gear = GearResultFor(item), Flask = FlaskResultFor(item) }; }
        finally { Fair.UserEnded(); }
    }

    private async Task<NinjaClient.Rates?> RatesOrNull(string league)
    {
        try { return await Ninja.GetRates(league); } catch (PriceError) { return null; }
    }

    // 미리보기

    public Task<PriceQuote> Preview(ParsedItem item) => AsUser(item, () => PreviewInner(item));

    internal async Task<PriceQuote> PreviewInner(ParsedItem item)
    {
        var cfg = Config;
        var key = PreviewKey(item, cfg);
        if (PreviewCache.TryGet(key, out var cached))
        {
            var hit = cached with { FromCache = true };
            // 미감정 고유: 처음엔 시간 제한으로 최고가가 빠졌을 수 있다. 그사이 받아 둔 poe.ninja 목록에서만 채운다(요청 없음)
            if (hit.Top == null) await NoteCandidateTop(hit, item, cfg, cachedOnly: true);
            // 캐시 키(검색 계획)에는 티어·복사 방식이 없다: 지금 템으로 상향 규칙을 다시 본다(로컬 계산)
            UnderpriceGuard.Apply(hit, item, cfg.Verdict);
            return hit;
        }
        var rates = await RatesOrNull(cfg.League);
        PriceQuote quote;
        if (await NinjaQuote(item, cfg, rates) is { } priced) quote = priced;
        else if (UsesExchange(item)) quote = await ExchangeQuote(item, cfg, rates, 3);
        // 학습 판단으로 확실히 싼 템: 거래소를 부르지 않는다(상세는 실시간)
        else if (QuickTrash(item, cfg, rates) is { } quick) return quick;
        else
        {
            quote = await TradeQuote(item, QueryBuilder.Plan(item, cfg.Status), cfg, rates, 3, relax: true);
            quote.Fair = FairStatusFor(item, quote, cfg);
            quote.Sale = SaleAdvice.Make(quote);
        }
        // 미리보기는 poe.ninja 가 느려도 오래 기다리지 않는다: 시간이 지나면 판정(확인 필요)만 먼저 보인다
        await NoteCandidateTop(quote, item, cfg, PreviewTopTimeout);
        // 고유템(poe.ninja)도 같은 상향 규칙을 거친다
        UnderpriceGuard.Apply(quote, item, cfg.Verdict);
        PreviewCache.Set(key, quote with { }, CacheSeconds(quote, cfg));
        return quote;
    }

    /// <summary>미리보기에서 후보 최고가(poe.ninja)를 기다리는 최대 시간(초)</summary>
    internal const double PreviewTopTimeout = 3;

    /// <summary>미감정 고유(후보 2개 이상)면 후보 중 poe.ninja 최고가를 붙인다(거래소 요청 없음, poe.ninja 고유 목록 하나)</summary>
    /// <param name="timeout">이만큼(초)만 기다린다. 받기는 뒤에서 계속되어 목록이 오면 캐시에 남는다(다음 미리보기·캐시 적중에서 씀)</param>
    /// <param name="cachedOnly">받아 둔 목록만 본다(요청 없음)</param>
    /// <param name="fetch">시험용으로 바꿔 끼우는 찾기(기본은 poe.ninja)</param>
    internal async Task NoteCandidateTop(PriceQuote q, ParsedItem item, PricerConfig cfg, double? timeout = null, bool cachedOnly = false,
                                         Func<Task<(string Ref, double Value)?>>? fetch = null)
    {
        if (item is not { Rarity: Rarity.Unique, IsUnidentified: true, UniqueCandidates.Count: >= 2 }) return;
        var find = fetch ?? (() => Ninja.TopUnique(item.UniqueCandidates.Select(c => c.Ref), item.BaseInfo?.Ref, item.BaseInfo?.Category,
                                                   item.IsCorrupted, cfg.League, cachedOnly));
        async Task<(string Ref, double Value)?> Quiet()
        {
            try { return await find(); } catch (PriceError) { return null; }
        }
        if ((timeout is { } t ? await Within(t, Quiet) : await Quiet()) is not { } top) return;
        q.Top = new(item.UniqueCandidates.FirstOrDefault(c => c.Ref == top.Ref)?.Name ?? top.Ref, top.Value);
    }

    /// <summary>op 를 seconds 까지만 기다린다. 넘으면 기본값이고 op 는 뒤에서 끝까지 돈다(취소하지 않음: 받은 결과가 캐시에 남게)</summary>
    internal static async Task<T?> Within<T>(double seconds, Func<Task<T?>> op)
    {
        var work = op();
        return await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(seconds))) == work ? await work : default;
    }

    /// <summary>시세가 싼 템 기준 이하면 길게(기본 60분), 아니면 5분. 메모리에만.</summary>
    internal double CacheSeconds(PriceQuote q, PricerConfig cfg) =>
        q.Divine is { } d && q.ExaltedPerDivine > 0 && d * q.ExaltedPerDivine <= cfg.CheapExalted
            ? Math.Max(PreviewCache.Ttl, cfg.CheapCacheMinutes * 60) : PreviewCache.Ttl;

    /// <summary>빠른 버림: 배운 비중의 점수가 기준(엑잘) 경계 아래인 희귀 장비. 경계가 없거나 애매하면 null(평소처럼 조회).
    /// - 희귀만: 학습 표본이 희귀뿐이라 마법 템(제작용 베이스)은 늘 조회한다
    /// - 실시간 검증을 통과한(Usable) 종류만
    /// - 핵심 옵션이 높은 티어로 붙은 템, 티어를 모르는 템(일반 복사)은 조회한다(과소평가 방지)</summary>
    internal PriceQuote? QuickTrash(ParsedItem item, PricerConfig cfg, NinjaClient.Rates? rates)
    {
        if (item.Rarity != Rarity.Rare || item.IsUnidentified || UnderpriceGuard.TierUnknown(item) || UnderpriceGuard.HighTierKeys(item).Count > 0
            || FairClass.OfItem(item.BaseInfo?.Category) is not { } cls
            || Fair.Model(cls.TradeCategory, cfg.League) is not { Usable: true } model
            || model.BoundaryAtMost(cfg.CheapExalted) is not { } b
            || model.Score(FairFeatures.Bag(item, cls)) > b.Score) return null;
        // 빠른 버림으로 끝난 조회도 학습 순서(많이 본 종류 먼저)에 센다
        Fair.NoteLookup(cls.TradeCategory);
        return new PriceQuote
        {
            Source = QuoteSource.Learned, ExaltedPerDivine = rates?.ExaltedPerDivine ?? 0, Verdict = Verdict.Trash, LearnedBelowExalted = b.Exalted,
            Note = $"학습 판단(경계 아래 표본 {b.Count}개 중 {(int)Text.Round(b.Precision * 100)}%가 {Text.Short(b.Exalted)}엑잘 이하)"
                + " — 거래소 조회 안 함 · 상세는 실시간",
        };
    }

    /// <summary>적정가: 배운 비중으로 이 조회의 매물 가격을 보정(새 요청 없음)</summary>
    private FairStatus FairStatusFor(ParsedItem item, PriceQuote quote, PricerConfig cfg)
    {
        if (item.Rarity is not (Rarity.Rare or Rarity.Magic) || FairClass.OfItem(item.BaseInfo?.Category) is not { } cls) return FairStatus.NotApplicable;
        Fair.NoteLookup(cls.TradeCategory);
        var model = Fair.Model(cls.TradeCategory, cfg.League);
        if (model == null) return new(FairStatus.Kinds.NotLearned, cls.Label);
        if (model.Live == null) return new(FairStatus.Kinds.Unverified, cls.Label);
        if (!model.Usable) return new(FairStatus.Kinds.Disabled, cls.Label);
        return FairEstimator.Estimate(item, cls, model, quote.Listings, quote.ListingDivine, Store.Data(item.Lang)) is { } e
            ? FairStatus.Ready(e) : new(FairStatus.Kinds.NoComps);
    }

    // 상세보기(항상 실시간)

    public Task<PriceQuote> Detail(ParsedItem item, SearchPlan? plan = null) => AsUser(item, async () =>
    {
        var cfg = Config;
        var rates = await RatesOrNull(cfg.League);
        PriceQuote quote;
        if (plan == null && UsesExchange(item)) quote = await ExchangeQuote(item, cfg, rates, 15);
        else
        {
            quote = await TradeQuote(item, plan ?? QueryBuilder.Plan(item, cfg.Status), cfg, rates, 15, relax: plan == null);
            quote.Fair = FairStatusFor(item, quote, cfg);
            quote.Sale = SaleAdvice.Make(quote);
            await NoteCandidateTop(quote, item, cfg);
            UnderpriceGuard.Apply(quote, item, cfg.Verdict);
        }
        // 상세 결과로 미리보기 캐시를 갱신(같은 기본 계획일 때만)
        if ((plan == null || plan == QueryBuilder.Plan(item, cfg.Status)) && !IsNinjaPriced(item))
            PreviewCache.Set(PreviewKey(item, cfg), quote with { }, CacheSeconds(quote, cfg));
        return quote;
    });

    /// <summary>검증용(CLI): 같은 실시간 매물로 지금 방식(가장 싼 5개의 가운데)과 적정가를 함께 계산. exclude = 떼어 둔 매물 자신</summary>
    /// <param name="pace">요청마다 먼저 부른다("search"/"fetch"). CLI 는 배경 학습과 같은 1/3 규칙으로 기다린다.</param>
    public async Task<(double? Baseline, FairEstimate? Fair, int Comps)> CompareLive(ParsedItem item, string exclude, FairModel model,
                                                                                    FairClass cls, Func<string, Task> pace)
    {
        var cfg = Config;
        var rates = await RatesOrNull(cfg.League);
        var q = await PacedQuote(QueryBuilder.Plan(item, cfg.Status), pace, p => TradeQuote(item, p, cfg, rates, 600, relax: false));
        var listings = q.Listings.Where(l => l.Id != exclude).ToList();
        var s = Summarize(listings, q.Total ?? 0, null, null, q.Plan, null, QuoteSource.Trade, cfg, rates);
        return (s.Divine, FairEstimator.Estimate(item, cls, model, listings, s.ListingDivine, Store.Data(item.Lang)), listings.Count);
    }

    /// <summary>검색 → 없으면 조건 하나 풀어 한 번 더. 요청(검색·가져오기) 전마다 pace 를 먼저 부른다.</summary>
    internal static async Task<PriceQuote> PacedQuote(SearchPlan plan, Func<string, Task> pace, Func<SearchPlan, Task<PriceQuote>> quote)
    {
        await pace("search");
        await pace("fetch");
        var q = await quote(plan);
        if (q.Total != 0 || plan.Relaxed() is not { } looser) return q;
        await pace("search");
        await pace("fetch");
        return await quote(looser);
    }

    /// <summary>거래소 대기 오류면 (끝나는 시각, 내 장비 비교). 장비 비교는 로컬 계산이라 차단 중에도 보인다.</summary>
    public (DateTime Until, GearResult? Gear, FlaskResult? Flask)? Waiting(Exception error, ParsedItem? item, DateTime? now = null) =>
        error is PriceError { Kind: PriceError.Kinds.RateLimited } e
            ? ((now ?? DateTime.UtcNow).AddSeconds(e.Seconds), item == null ? null : GearResultFor(item), item == null ? null : FlaskResultFor(item)) : null;

    private static bool IsNinjaPriced(ParsedItem item) => item.Rarity switch
    {
        Rarity.Currency or Rarity.Gem or Rarity.DivinationCard => true,
        Rarity.Unique => !item.IsUnidentified && item.Info?.Ns == ItemInfo.Space.Unique,
        _ => false,
    };

    internal static bool UsesExchange(ParsedItem item) =>
        item.Info?.TradeTag != null && item.Rarity is Rarity.Currency or Rarity.Gem or Rarity.DivinationCard or Rarity.Unknown;

    internal static string PreviewKey(ParsedItem item, PricerConfig cfg)
    {
        if (IsNinjaPriced(item))
        {
            // 젬은 레벨·품질마다 값이 달라(poe.ninja 에 없으면 레벨 조건 거래소 검색) 키에 넣는다
            var gem = item.Rarity == Rarity.Gem ? $"|lv{item.GemLevel ?? 0}|q{item.Quality ?? 0}" : "";
            return $"ninja|{cfg.League}|{item.Info?.Ref ?? item.Name}|{item.BaseInfo?.Ref}|{item.IsCorrupted}|{item.StackSize ?? 1}{gem}";
        }
        return $"trade|{cfg.HostOverride ?? item.Lang.DefaultTradeHost()}|{cfg.League}|{QueryBuilder.Plan(item, cfg.Status).Body()}";
    }

    private async Task<PriceQuote?> NinjaQuote(ParsedItem item, PricerConfig cfg, NinjaClient.Rates? rates)
    {
        if (!IsNinjaPriced(item) || item.Info is not { } info) return null;
        double? value;
        List<string> doubts = [];
        try
        {
            if (item.Rarity == Rarity.Unique)
            {
                var baseRef = item.BaseInfo?.Ref ?? info.UniqueBase;
                var category = item.BaseInfo?.Category
                    ?? (baseRef == null ? null : Store.Data(item.Lang).ItemsRef(baseRef).FirstOrDefault()?.Category);
                var u = await Ninja.GetUniquePrice(info.Ref, baseRef, category, item.IsCorrupted, cfg.League);
                value = u?.Value;
                if (u is { Ambiguous: true }) doubts.Add("변형별 값 차이 큼");
                if (u is { Listings: < 5 }) doubts.Add($"매물 적음({u.Listings})");
            }
            else value = await Ninja.ExchangePrice(info.Ref, info.Category, info.Ns == ItemInfo.Space.Gem, cfg.League);
        }
        catch (PriceError) { return null; }
        return value is { } v ? NinjaPriced(v, item.StackSize, doubts, rates?.ExaltedPerDivine ?? 0, cfg.Verdict) : null;
    }

    /// <summary>poe.ninja 값으로 만든 결과. 불확실함(doubts)은 메모와 함께 PriceDoubts 로 남겨 "버려"면 "확인 필요"가 되게 한다</summary>
    internal static PriceQuote NinjaPriced(double value, int? stackSize, IReadOnlyList<string> doubts, double exaltedPerDivine, VerdictRule rule)
    {
        double? stack = stackSize * value;
        return new PriceQuote
        {
            Source = QuoteSource.Ninja, Divine = value, StackDivine = stack, ExaltedPerDivine = exaltedPerDivine,
            Verdict = rule.Judge(Math.Max(value, stack ?? 0), exaltedPerDivine), PriceDoubts = doubts,
            Note = doubts.Count == 0 ? null : string.Join(" · ", doubts) + " — 상세보기로 확인",
        };
    }

    private async Task<PriceQuote> TradeQuote(ParsedItem item, SearchPlan plan, PricerConfig cfg, NinjaClient.Rates? rates, double maxWait, bool relax)
    {
        var client = Client(item.Lang, maxWait);
        var used = plan;
        var result = await client.Search(cfg.League, plan.Body());
        string? note = null;
        if (result.Total == 0 && relax && plan.Relaxed() is { } looser)
        {
            // 비슷한 매물이 없으면 가장 덜 중요한 조건 하나를 풀어 한 번만 더(레이트리밋 아끼기)
            used = looser;
            result = await client.Search(cfg.League, looser.Body());
            note = "조건 하나 풀어서 찾음";
        }
        var listings = await client.Fetch(result.Result, result.Id);
        var q = Summarize(listings, result.Total, result.Id, client.WebUrl(cfg.League, result.Id), used, note, QuoteSource.Trade, cfg, rates);
        q.Relaxed = used != plan;
        return q;
    }

    private async Task<PriceQuote> ExchangeQuote(ParsedItem item, PricerConfig cfg, NinjaClient.Rates? rates, double maxWait)
    {
        var tag = item.Info?.TradeTag ?? throw PriceError.UnknownItem(item.Name);
        var client = Client(item.Lang, maxWait);
        var (result, listings) = await client.Exchange(cfg.League, tag, tag == "exalted" ? "divine" : "exalted");
        var q = Summarize([.. listings.OrderBy(l => l.Amount).Take(20)], result.Total, result.Id, client.WebUrl(cfg.League, result.Id, exchange: true),
                          null, null, QuoteSource.Exchange, cfg, rates);
        if (q.Divine is not { } d || item.StackSize is not { } n || n <= 1) return q;
        return q with { StackDivine = d * n, Note = null, Verdict = cfg.Verdict.Judge(d * n, q.ExaltedPerDivine) };
    }

    private static PriceQuote Summarize(IReadOnlyList<Listing> listings, int total, string? queryId, string? webUrl, SearchPlan? plan, string? note,
                                        QuoteSource source, PricerConfig cfg, NinjaClient.Rates? rates)
    {
        double exaltedPerDivine = rates?.ExaltedPerDivine ?? 0;
        Dictionary<string, double> perListing = [];
        foreach (var l in listings) if (rates?.DivineValueById.TryGetValue(l.Currency, out var unit) == true) perListing[l.Id] = unit * l.Amount;
        var values = perListing.Values.Order().ToList();
        // 대표값: 싼 쪽 5개의 가운데(가격 낚시 한두 건에 휘둘리지 않게)
        double? typical = values.Count == 0 ? null : values[Math.Min(values.Count, 5) / 2];
        if (listings.Count == 0) note = (note == null ? "" : note + " · ") + "비슷한 매물 없음";
        else if (values.Count == 0) note = "화폐 환산 실패(poe.ninja 응답 없음)";
        return new PriceQuote
        {
            Source = source, Divine = typical, MinDivine = values.Count == 0 ? null : values[0], ExaltedPerDivine = exaltedPerDivine,
            Verdict = cfg.Verdict.Judge(typical, exaltedPerDivine), Listings = listings, ListingDivine = perListing, Total = total,
            QueryId = queryId, WebUrl = webUrl, Plan = plan, Note = note,
        };
    }
}
