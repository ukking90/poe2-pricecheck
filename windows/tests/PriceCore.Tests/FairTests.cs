using static PriceCore.Tests.Fixture;

namespace PriceCore.Tests;

public class FairTests
{
    /// <summary>카카오 거래소 매물 응답(실제 응답에서 판매자 이름만 지움) → 옵션 stat id·값</summary>
    [Fact]
    public void ListingDetailFromKakao()
    {
        var ls = Listings("kakao_fetch_boots");
        Assert.Equal(5, ls.Count);
        var d = ls[0].Detail!;
        Assert.Equal((157, 60, 5), (d.Evasion, d.EnergyShield, d.Mods.Count));
        Assert.Equal(("explicit.stat_53045048", 19), (d.Mods[0].StatId, d.Mods[0].Value));
        // 굴림 범위가 음수면 음수(능력치 요구사항 20% 감소)
        Assert.Equal(-20, d.Mods[3].Value);
        // 글자 숫자 평균은 "1초마다"의 1 이 섞임 → ParsedItem 으로 바꿀 때 매처로 바로잡는다
        var item = FairFeatures.ItemOf(ls[0], Ko, FairClass.OfItem("Boots")!)!;
        Assert.Equal(1.6, item.Mods.First(m => m.TradeId == d.Mods[4].StatId).Value);
        Assert.Equal(-20, item.Mods.First(m => m.TradeId == d.Mods[3].StatId).Value);
    }

    /// <summary>매물 → ParsedItem → 특징: 스탯 id 로 사전을 찾고, 방어구 지역 옵션은 최종 수치에 들어 있으니 빼고, 저항은 합계로</summary>
    [Fact]
    public void ListingToFeatures()
    {
        var cls = FairClass.OfItem("Boots")!;
        var item = FairFeatures.ItemOf(Listings("kakao_fetch_boots")[3], Ko, cls)!;
        var refs = item.Mods.Select(m => m.StatRef).ToList();
        Assert.Contains("#% increased Movement Speed", refs);
        Assert.Contains("# to maximum Life", refs);
        var bag = FairFeatures.Bag(item, cls);
        Assert.Equal(15, bag["#% increased Movement Speed"]);
        Assert.Equal(71, bag["# to maximum Life"]);
        Assert.Equal(20, bag["pseudo:res"]);
        Assert.Equal(116, bag["prop:ar"]);
        Assert.Equal(103, bag["prop:ev"]);
        Assert.DoesNotContain("#% increased Armour and Evasion", bag.Keys); // 지역 방어 옵션은 최종 수치에 이미 들어 있음
        Assert.Equal("Boots", item.BaseInfo?.Category);

        var xcls = FairClass.OfItem("Crossbow")!;
        var xb = FairFeatures.Bag(FairFeatures.ItemOf(Listings("kakao_fetch_crossbow")[0], Ko, xcls)!, xcls);
        Assert.Equal(91, xb["prop:pdps"]);
        Assert.Equal(69.55, xb["prop:edps"]);
        Assert.DoesNotContain(xb.Keys, k => k.StartsWith("Adds # to # ")); // 피해 추가 옵션은 DPS 에 들어 있음
    }

    [Fact]
    public void RidgeRecoversWeights()
    {
        var rng = new SplitMix(1);
        List<double[]> X = [];
        List<double> y = [];
        for (int i = 0; i < 200; i++)
        {
            double a = rng.Next(), b = rng.Next();
            X.Add([a, b]);
            y.Add(1 + 2 * a - b);
        }
        var (w, c) = Ridge.Fit([.. X], [.. y], 0.001);
        Assert.Equal(2, w[0], 0.01);
        Assert.Equal(-1, w[1], 0.01);
        Assert.Equal(1, c, 0.01);
    }

    /// <summary>핵심 옵션 둘이 같이 높을 때 값이 크게 뛰는 시장을 흉내 낸 표본 → 그 둘을 핵심으로 잡고, 지금 방식보다 오차가 작아야 한다</summary>
    [Fact]
    public void TrainerFindsKeyModsAndCombination()
    {
        var cls = FairClass.OfItem("Ring")!;
        var rng = new SplitMix(7);
        List<FairTrainer.Sample> samples = [];
        for (int i = 0; i < 120; i++)
        {
            double life = 30 + 70 * rng.Next(), rarity = 5 + 20 * rng.Next(), str = 5 + 25 * rng.Next();
            bool hasLife = rng.Next() < 0.7, hasRarity = rng.Next() < 0.6;
            List<ParsedMod> mods = [Mod("# to Strength", str, tradeId: "explicit.stat_4080418644")];
            if (hasLife) mods.Add(Mod("# to maximum Life", life, tradeId: "explicit.stat_3299347043"));
            if (hasRarity) mods.Add(Mod("#% increased Rarity of Items found", rarity, tradeId: "explicit.stat_3917489142"));
            double l = hasLife ? (life - 30) / 70 : 0, r = hasRarity ? (rarity - 5) / 20 : 0;
            double logPrice = -4 + 1.0 * l + 1.0 * r + 3.0 * l * r + 0.3 * (rng.Next() - 0.5);
            var item = Item("Ring", "Ruby Ring", mods);
            samples.Add(new($"s{i}", item, FairFeatures.Bag(item, cls), Math.Exp(logPrice)));
        }
        var m = FairTrainer.Fit(samples, cls, "Test").Model!;
        Assert.Equal(new HashSet<string> { "# to maximum Life", "#% increased Rarity of Items found" },
                     m.Features.OrderByDescending(f => f.Weight).Take(2).Select(f => f.Key).ToHashSet());
        Assert.NotEmpty(m.Pairs); // 조합 항이 있어야 함
        Assert.True(m.CvError < m.BaselineError, "새 방식이 지금 방식보다 오차가 작아야 함");

        // 생명력·희귀도 둘 다 높은 템이 하나만 높은 템보다 훨씬 비싸게
        var both = new Dictionary<string, double> { ["# to maximum Life"] = 100, ["#% increased Rarity of Items found"] = 25 };
        var one = new Dictionary<string, double> { ["# to maximum Life"] = 100 };
        Assert.True(m.Score(both) - m.Score(one) > Math.Log(3));
    }

    [Fact]
    public void FairEstimateAdjustsComps()
    {
        var ls = Listings("kakao_fetch_boots");
        var cls = FairClass.OfItem("Boots")!;
        // 생명력만 값을 올린다고 배운 모델
        var model = new FairModel(cls.TradeCategory, "L", DateTime.UtcNow, 100, [new("# to maximum Life", 100, 1, 0.3)], [], [], 0, 0, 0.5, 0.8, 30, true);
        var mine = FairFeatures.ItemOf(ls[3], Ko, cls)!; // 생명력 71
        var prices = ls.ToDictionary(l => l.Id, _ => 1.0);
        var withLife = FairEstimator.Estimate(mine, cls, model, ls, prices, Ko)!;
        mine.Mods = [.. mine.Mods.Where(m => m.StatRef != "# to maximum Life")];
        var noLife = FairEstimator.Estimate(mine, cls, model, ls, prices, Ko)!;
        Assert.True(withLife.Divine > noLife.Divine);
        Assert.Equal("생명력 최대치 +71", withLife.Reasons[0].Label);
        Assert.True(noLife.Reasons[0].Missing);
        Assert.Equal(5, withLife.Comps);
    }

    [Fact]
    public void LearnerPriorityOrder()
    {
        var l = new FairLearner(null);
        l.NoteLookup("accessory.ring");
        l.NoteLookup("accessory.ring");
        l.NoteLookup("armour.helmet");
        var order = l.PriorityOrder();
        Assert.Equal(["weapon.crossbow", "accessory.ring", "armour.helmet", "armour.boots"], order.Take(4));
        Assert.Equal(FairClass.All.Count, order.ToHashSet().Count);
    }

    [Fact]
    public async Task LearnerStopsWhenTradeIsBlocked()
    {
        var p = Offline();
        p.Fair.Polite = false;
        p.Limiter.Update("search", new Dictionary<string, string>
        {
            ["x-rate-limit-rules"] = "Ip", ["x-rate-limit-ip"] = "15:60:300", ["x-rate-limit-ip-state"] = "16:60:300",
        });
        var e = await Assert.ThrowsAsync<FairLearner.PausedException>(() => p.Fair.WaitTurn("fetch"));
        Assert.InRange(e.Seconds, 299, 301);
        Assert.Equal(300, FairLearner.BlockSeconds(new FairLearner.PausedException(300)));
        Assert.Equal(12, FairLearner.BlockSeconds(PriceError.RateLimited(12)));
        Assert.Null(FairLearner.BlockSeconds(PriceError.Api("x")));
    }
}
