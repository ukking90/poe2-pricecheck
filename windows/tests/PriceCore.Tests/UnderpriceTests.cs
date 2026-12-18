using System.Diagnostics;
using static PriceCore.Tests.Fixture;

namespace PriceCore.Tests;

/// <summary>과소평가 방지(사용자 원칙 2026-12-15): 싸게 판정할 때만 비대칭으로 조심한다</summary>
public class UnderpriceTests
{
    private static readonly VerdictRule Rule = new();

    private static ParsedItem Crossbow(IEnumerable<ParsedMod>? mods = null, Rarity rarity = Rarity.Rare, bool advanced = true) =>
        Item("Crossbow", "Bombard Crossbow", mods, rarity, advanced);

    /// <summary>버려(0.5엑잘) 판정, 비교 매물 comps 개</summary>
    private static PriceQuote Quote(int comps = 5, Verdict verdict = Verdict.Trash, double divine = 0.005)
    {
        var ls = Enumerable.Range(0, comps).Select(i => new Listing($"l{i}", 0.5, "exalted", null, "s", null, false, [], null)).ToList();
        return new PriceQuote
        {
            Source = QuoteSource.Trade, Divine = divine, MinDivine = divine, ExaltedPerDivine = 100, Verdict = verdict, Listings = ls,
            ListingDivine = ls.ToDictionary(l => l.Id, _ => 0.005), Total = comps,
        };
    }

    private static PriceQuote Guarded(PriceQuote q, ParsedItem item) { UnderpriceGuard.Apply(q, item, Rule); return q; }

    private static FairStatus Estimate(double high, Confidence c) => FairStatus.Ready(new(0.006, 0.004, high, c, "", [], 5, 100, DateTime.UtcNow, 0.1));

    private static void IsCheck(PriceQuote q, params string[] reasons)
    {
        Assert.Equal(Verdict.Check, q.Verdict);
        Assert.Equal(reasons, q.CheckReasons);
    }

    [Fact]
    public void CheckLabel() => Assert.Equal("확인 필요", Verdict.Check.Label());

    /// <summary>핵심 옵션(투사체 레벨·생명력 등 중요도 5 이상)이 T1~T2 면 "버려" 대신 "확인 필요"</summary>
    [Fact]
    public void HighTierKeyOptionTurnsTrashIntoCheck()
    {
        IsCheck(Guarded(Quote(), Crossbow([Mod("# to Level of all Projectile Skills", 3, 1)])), "핵심 옵션 높은 티어(T1) 1개");
        // 낮은 티어, 덜 중요한 옵션, 암시 옵션, 고급 복사인데 그 옵션만 티어 줄이 없는 것은 그대로 버려
        foreach (var m in new[]
        {
            Mod("# to Level of all Projectile Skills", 1, 5), Mod("# to Accuracy Rating", 300, 1),
            Mod("# to maximum Life", 80, 1, ModType.Implicit), Mod("# to maximum Life", 80),
        })
        {
            var t = Guarded(Quote(), Crossbow([m]));
            Assert.Equal(Verdict.Trash, t.Verdict);
            Assert.Empty(t.CheckReasons);
        }
    }

    /// <summary>비교 매물이 적거나 조건을 풀어 찾은 값이면 확인 필요</summary>
    [Fact]
    public void FewCompsOrRelaxedSearchTurnsTrashIntoCheck()
    {
        IsCheck(Guarded(Quote(2), Crossbow()), "비슷한 매물 2개뿐");
        IsCheck(Guarded(Quote() with { Relaxed = true }, Crossbow()), "조건 하나 풀어서 찾은 값");
        Assert.Equal(Verdict.Trash, Guarded(Quote(), Crossbow()).Verdict);
    }

    /// <summary>적정가 범위 위쪽이 "버려" 기준 이상이거나 믿음이 낮으면 확인 필요</summary>
    [Fact]
    public void FairUpperOrLowConfidenceTurnsTrashIntoCheck()
    {
        // 높게는 3엑잘 ≥ 기준 2엑잘
        IsCheck(Guarded(Quote() with { Fair = Estimate(0.03, Confidence.High) }, Crossbow()), "적정가 높게는 3.0 엑잘");
        IsCheck(Guarded(Quote() with { Fair = Estimate(0.01, Confidence.Low) }, Crossbow()), "적정가 믿음 낮음");
        // 위쪽도 기준 아래이고 믿음도 보통이면 버려
        Assert.Equal(Verdict.Trash, Guarded(Quote() with { Fair = Estimate(0.01, Confidence.Medium) }, Crossbow()).Verdict);
    }

    /// <summary>비대칭: 팔아·비쌈은 건드리지 않는다(과대평가는 상세 실시간에서 바로잡힘)</summary>
    [Fact]
    public void OnlyTrashIsGuarded()
    {
        var item = Crossbow([Mod("# to Level of all Projectile Skills", 3, 1)]);
        foreach (var v in new[] { Verdict.Sell, Verdict.Valuable, Verdict.Unknown })
        {
            var q = Guarded(Quote(1, v), item);
            Assert.Equal(v, q.Verdict);
            Assert.Empty(q.CheckReasons);
        }
    }

    /// <summary>일반 복사(티어 모름) 희귀템은 "버려" 대신 "확인 필요(티어 모름)". 마법템·미감정 희귀템은 그대로</summary>
    [Fact]
    public void SimpleCopyRareTurnsTrashIntoCheck()
    {
        IsCheck(Guarded(Quote(), Crossbow([Mod("# to maximum Life", 80)], advanced: false)), "티어 모름(고급 복사 아님)");
        Assert.Equal(Verdict.Trash, Guarded(Quote(), Crossbow(rarity: Rarity.Magic, advanced: false)).Verdict);
        var unidentified = Crossbow(advanced: false);
        unidentified.IsUnidentified = true;
        Assert.Equal(Verdict.Trash, Guarded(Quote(), unidentified).Verdict); // 미감정은 옵션이 없어 티어와 무관
        // 실제 텍스트: 일반 복사 석궁은 티어 모름, 고급 복사 장화는 티어를 앎
        Assert.True(UnderpriceGuard.TierUnknown(Parse("ko_rare_crossbow")));
        Assert.False(UnderpriceGuard.TierUnknown(Parse("ko_rare_boots_advanced")));
    }

    /// <summary>고유템(poe.ninja)이 "변형별 값 차이 큼"·"매물 적음"이면 "버려" 대신 "확인 필요". 메모는 둘 다 보인다</summary>
    [Fact]
    public void NinjaUniqueDoubtsTurnTrashIntoCheck()
    {
        var unique = Parse("ko_unique_focus");
        var q = Pricer.NinjaPriced(0.005, null, ["변형별 값 차이 큼", "매물 적음(3)"], 100, Rule);
        Assert.Equal(Verdict.Trash, q.Verdict);
        Assert.Equal("변형별 값 차이 큼 · 매물 적음(3) — 상세보기로 확인", q.Note);
        IsCheck(Guarded(q, unique), "변형별 값 차이 큼", "매물 적음(3)");
        var sure = Pricer.NinjaPriced(0.005, null, [], 100, Rule);
        Assert.Null(sure.Note);
        Assert.Equal(Verdict.Trash, Guarded(sure, unique).Verdict); // poe.ninja 가 확실하면 버려
        Assert.Equal(Verdict.Sell, Guarded(Pricer.NinjaPriced(0.5, null, ["매물 적음(2)"], 100, Rule), unique).Verdict); // 팔아는 그대로(메모만)
    }

    /// <summary>캐시 적중 때도 지금 템으로 상향 규칙을 다시 본다(캐시 키에는 티어·복사 방식이 없음)</summary>
    [Fact]
    public async Task CacheHitReappliesGuardForThisItem()
    {
        var p = Offline(new PricerConfig { League = "L" });
        var advanced = p.Parse(Text("ko_rare_boots_advanced"));
        Assert.NotEmpty(UnderpriceGuard.HighTierKeys(advanced)); // 고정 파일: 이동 속도 T2
        // 일반 복사로 얻은 "버려"(까닭 없음)가 같은 키로 캐시에 있음
        p.PreviewCache.Set(Pricer.PreviewKey(advanced, p.Config), Quote());
        var hit = await p.PreviewInner(advanced);
        Assert.True(hit.FromCache);
        Assert.Equal(Verdict.Check, hit.Verdict);
        Assert.Equal("핵심 옵션 높은 티어(T2) 1개", hit.CheckReasons[0]);
        // 여러 번 적용해도 같다(확인 필요 → 되돌려 다시 따짐), 까닭 없는 템이면 버려로
        var before = hit.CheckReasons;
        Assert.Equal(before, Guarded(hit, advanced).CheckReasons);
        Guarded(hit, Crossbow());
        Assert.Equal(Verdict.Trash, hit.Verdict);
        Assert.Empty(hit.CheckReasons);
    }

    /// <summary>확인 필요면 싼 판매가 추천을 미리보기에서 숨기고 상세에서는 참고용</summary>
    [Fact]
    public void SaleHiddenOrReferenceOnlyWhenCheck()
    {
        var q = Quote();
        q.Sale = SaleAdvice.Make(q);
        Assert.NotNull(q.PreviewSale);
        Assert.False(q.SaleIsReferenceOnly);
        q.Relaxed = true;
        Guarded(q, Crossbow());
        Assert.Equal(Verdict.Check, q.Verdict);
        Assert.Null(q.PreviewSale); // 미리보기에는 안 보임
        Assert.True(q.SaleIsReferenceOnly); // 상세에서는 참고용
        Assert.NotNull(q.Sale);
    }

    /// <summary>복사 키 기본은 고급 복사. 맥 시험 testCopySettingMigration 가운데 이 줄만 옮겼다: "옛 설정 옮기기"는 윈도우판에 옛 설정이 없어
    /// 기능 자체가 없다</summary>
    [Fact]
    public void CopySettingDefaultIsAdvanced() => Assert.Equal("Ctrl+Alt+C", CopySetting.Default);

    /// <summary>미감정 고유는 이름 없이 베이스로 찾아 같은 베이스의 싼 고유와 비교된다 → 후보가 2개 이상이면 늘 "확인 필요"</summary>
    [Fact]
    public void UnidentifiedUniqueWithManyCandidatesIsCheck()
    {
        var jewel = Parse("en_unique_jewel_unidentified");
        Assert.True(jewel.IsUnidentified);
        Assert.Equal(8, jewel.UniqueCandidates.Count); // Diamond 에 붙는 고유 8종
        Assert.Contains(jewel.UniqueCandidates, c => c.Ref == "Megalomaniac");
        Assert.Null(QueryBuilder.Plan(jewel).Name); // 거래소는 이름 없이 베이스로 찾음
        // 버려 → 확인 필요, 후보 중 최고가도
        var trash = Guarded(Quote() with { Top = new("Megalomaniac", 2) }, jewel);
        IsCheck(trash, "미감정 고유, 후보 8개", "후보 중 최고가 Megalomaniac 2.0 디바인");
        Assert.Equal("싸게 나왔지만 확인: 미감정 고유, 후보 8개 · 후보 중 최고가 Megalomaniac 2.0 디바인", trash.CheckLine);
        // 팔아·?도 확인 필요(값이 이 템 것이 아님), 비쌈은 하한이라 그대로
        foreach (var v in new[] { Verdict.Sell, Verdict.Unknown })
        {
            var q = Guarded(Quote(verdict: v, divine: 0.3), jewel);
            Assert.Equal(Verdict.Check, q.Verdict);
            Assert.Equal("확인: 미감정 고유, 후보 8개", q.CheckLine);
            Assert.Equal(v, Guarded(q, jewel).Judged); // 다시 적용해도 원래 판정을 기억
            Assert.Equal(v, Guarded(q, Crossbow()).Verdict); // 다른 템으로 다시 따지면 원래 판정으로
            Assert.Null(q.CheckLine);
        }
        Assert.Equal(Verdict.Valuable, Guarded(Quote(verdict: Verdict.Valuable, divine: 3), jewel).Verdict);
        Assert.Empty(Parse("ko_unique_focus").UniqueCandidates); // 감정된 고유는 후보를 세지 않는다
    }

    /// <summary>후보를 0~1개로 세면 "버려" 대신 "확인 필요(후보 모름)". 후보 1개의 "팔아"는 그대로</summary>
    [Fact]
    public void UnidentifiedUniqueWithFewCandidatesIsNotTrash()
    {
        Assert.Equal(8, En.UniquesOnBase("Diamond").Count);
        Assert.Single(En.UniquesOnBase("Aberrant Sledge"));
        var one = new ParsedItem
        {
            Lang = Lang.En, Rarity = Rarity.Unique, Name = "Aberrant Sledge", BaseType = "Aberrant Sledge", IsUnidentified = true,
            UniqueCandidates = En.UniquesOnBase("Aberrant Sledge"),
        };
        IsCheck(Guarded(Quote(), one), "미감정 고유, 후보 모름");
        Assert.Equal(Verdict.Sell, Guarded(Quote(verdict: Verdict.Sell, divine: 0.3), one).Verdict);
        // 데이터에 없는 베이스: 파서가 후보 0개로 셈
        var unknown = new ItemParser(En).Parse(Text("en_unique_jewel_unidentified").Replace("\nDiamond\n", "\nNo Such Jewel\n"));
        Assert.Null(unknown.BaseInfo);
        Assert.Empty(unknown.UniqueCandidates);
        Assert.Equal("싸게 나왔지만 확인: 미감정 고유, 후보 모름", Guarded(Quote(), unknown).CheckLine);
    }

    /// <summary>미리보기는 후보 최고가(poe.ninja)를 시간 제한까지만 기다리고 판정을 먼저 보인다</summary>
    [Fact]
    public async Task CandidateTopWaitsOnlyUntilTimeout()
    {
        var p = Offline(new PricerConfig { League = "L" });
        var jewel = Parse("en_unique_jewel_unidentified");
        Assert.Equal(3, Pricer.PreviewTopTimeout);
        // 느린 poe.ninja: 0.2초 제한이면 기다리지 않고 최고가 없이
        var slow = Quote();
        var t = Stopwatch.StartNew();
        await p.NoteCandidateTop(slow, jewel, p.Config, 0.2, fetch: async () => { await Task.Delay(3000); return ("Megalomaniac", 2); });
        Assert.True(t.Elapsed.TotalSeconds < 1.5);
        Assert.Null(slow.Top);
        IsCheck(Guarded(slow, jewel), "미감정 고유, 후보 8개"); // 판정은 최고가 없이도 확인 필요
        // 빠르면 최고가를 붙임
        var fast = Quote();
        await p.NoteCandidateTop(fast, jewel, p.Config, 2, fetch: () => Task.FromResult<(string, double)?>(("Megalomaniac", 2)));
        Assert.Equal(new("Megalomaniac", 2), fast.Top);
        // 캐시 적중 때는 받아 둔 목록만 본다: 받아 둔 게 없으면 요청 없이 바로 null
        var cached = Quote();
        await p.NoteCandidateTop(cached, jewel, p.Config, cachedOnly: true);
        Assert.Null(cached.Top);
    }

    [Fact]
    public async Task WithinReturnsFirstOfValueOrTimeout()
    {
        Assert.Equal(7, await Pricer.Within<int?>(1, () => Task.FromResult<int?>(7)));
        Assert.Null(await Pricer.Within<int?>(0.05, async () => { await Task.Delay(500); return 7; }));
    }

    /// <summary>젬 미리보기 캐시 키에 레벨·품질</summary>
    [Fact]
    public void GemPreviewKeyHasLevelAndQuality()
    {
        static string Key(int level, int? quality) => Pricer.PreviewKey(new ParsedItem
        {
            Lang = Lang.En, Rarity = Rarity.Gem, Name = "Fireball", GemLevel = level, Quality = quality,
            Info = new("Fireball", "Fireball", ItemInfo.Space.Gem, "Active Skill Gem", null, null),
        }, new PricerConfig());
        Assert.NotEqual(Key(15, null), Key(20, null));
        Assert.NotEqual(Key(20, null), Key(20, 20));
        Assert.Equal(Key(20, 20), Key(20, 20));
    }

    /// <summary>후보 중 최고가: 후보에 든 이름만, 변형이 여럿이면 가장 높은 줄</summary>
    [Fact]
    public void TopUniqueAmongCandidates()
    {
        Dictionary<string, List<NinjaClient.UniqueLine>> map = new()
        {
            ["Megalomaniac"] = [new("Diamond", false, 1.5, 40), new("Diamond", false, 4, 2)],
            ["From Nothing"] = [new("Diamond", false, 3, 10)],
            ["Not A Candidate"] = [new("Diamond", false, 99, 10)],
        };
        Assert.Equal(("Megalomaniac", 4), NinjaClient.Top(map, ["From Nothing", "Megalomaniac", "Missing"], "Diamond", false));
        Assert.Null(NinjaClient.Top(map, ["Missing"], "Diamond", false));
    }

    /// <summary>미가공 젬: 희귀도가 화폐로 와도 레벨을 읽고 레벨별 항목(poe.ninja 이름·교환 태그)으로 찾는다</summary>
    [Fact]
    public void UncutGemKeepsLevelEvenWhenRarityIsCurrency()
    {
        var cfg = new PricerConfig();
        var ko = Parse("ko_uncut_skill_gem");
        Assert.Equal((Rarity.Currency, 20), (ko.Rarity, ko.GemLevel));
        Assert.Equal(("Uncut Skill Gem (Level 20)", "uncut-skill-gem-20"), (ko.Info?.Ref, ko.Info?.TradeTag));
        Assert.True(Pricer.UsesExchange(ko)); // 레벨별 교환 태그로 거래소 교환
        Assert.Equal(20, QueryBuilder.Plan(ko).GemLevelMin);
        var en = Parse("en_uncut_skill_gem");
        Assert.Equal("Uncut Skill Gem (Level 19)", en.Info?.Ref);
        Assert.NotEqual(Pricer.PreviewKey(ko, cfg), Pricer.PreviewKey(en, cfg)); // 레벨이 다르면 캐시도 따로
        // 희귀도 줄이 젬이어도 같게
        var asGem = new ItemParser(Ko).Parse(Text("ko_uncut_skill_gem").Replace("희귀도: 화폐", "희귀도: 젬"));
        Assert.Equal((Rarity.Gem, "Uncut Skill Gem (Level 20)", 20), (asGem.Rarity, asGem.Info?.Ref, asGem.GemLevel));
    }

    /// <summary>고급 복사가 게임에 안 들어가 아무것도 복사되지 않으면 복사 키 설정을 알려 준다</summary>
    [Fact]
    public void NothingCopiedMessageSuggestsCopyKey()
    {
        Assert.Equal("템을 못 읽었어요 — 템 위에 마우스를 올리고 다시", CopySetting.NothingCopiedMessage("Ctrl+C"));
        var adv = CopySetting.NothingCopiedMessage("Ctrl+Alt+C");
        Assert.StartsWith("템을 못 읽었어요 — 템 위에 마우스를 올리고 다시\n", adv);
        Assert.Contains("템 복사 키를 Ctrl+C 로", adv);
        Assert.StartsWith("템을 못 읽었어요 — 장착한 템 위에", CopySetting.NothingCopiedMessage("Ctrl+Alt+C", equipped: true));
    }

    /// <summary>미리보기 적정가 줄은 가운데 값과 범위 위쪽을 보인다(아래쪽은 상세에서)</summary>
    [Fact]
    public void FairPreviewLineShowsUpperEnd()
    {
        var line = Quote().FairPreviewLine(new(0.5, 0.2, 1.6, Confidence.Medium, "", [], 5, 100, DateTime.UtcNow, 0.1));
        Assert.Equal("적정가 50 엑잘 · 높게는 1.6 디바인 · 믿음 보통", line);
        Assert.DoesNotContain("20 엑잘", line); // 아래쪽은 미리보기에 안 보임
    }
}
