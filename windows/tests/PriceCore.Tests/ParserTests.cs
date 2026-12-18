using System.Text.Json;
using static PriceCore.Tests.Fixture;

namespace PriceCore.Tests;

/// <summary>한국어 샘플은 EE2 의 한국어 데이터로 만든 형식이다(실제 게임 복사본 아님 — 추정 형식).</summary>
public class ParserTests
{
    private static ParsedMod? Stat(ParsedItem item, string statRef) => item.Mods.FirstOrDefault(m => m.StatRef == statRef);

    [Fact]
    public void KoreanRareCrossbow()
    {
        var item = Parse("ko_rare_crossbow");
        Assert.Equal(Lang.Ko, item.Lang);
        Assert.Equal(Rarity.Rare, item.Rarity);
        Assert.Equal("재앙 쇠뇌", item.Name);
        Assert.Equal("포격 석궁", item.BaseType);
        Assert.Equal("Bombard Crossbow", item.BaseInfo?.Ref);
        Assert.Equal("Crossbow", item.BaseInfo?.Category);
        Assert.Equal(64, item.ItemLevel);
        Assert.Equal(45, item.RequiredLevel);
        Assert.Equal(20, item.Quality);
        Assert.Equal((52 + 207) / 2.0 * 1.65, item.Weapon.Pdps!.Value, 0.01);
        Assert.Empty(item.UnknownLines);

        var rune = item.Mods.First(m => m.Type == ModType.Rune);
        Assert.Equal("rune.stat_1509134228", rune.TradeId);
        Assert.Equal(20, rune.Value);

        Assert.Equal("explicit.stat_1509134228",
                     item.Mods.First(m => m.Type == ModType.Explicit && m.StatRef == "#% increased Physical Damage").TradeId);
        Assert.Equal(21, Stat(item, "Adds # to # Fire Damage")?.Value); // (15+27)/2
        Assert.Equal(2, Stat(item, "# to Level of all Projectile Skills")?.Value);
        Assert.Equal(120, Stat(item, "# to Accuracy Rating")?.Value);
        Assert.NotNull(Stat(item, "#% increased Light Radius"));
    }

    [Fact]
    public void KoreanRareCrossbowPlanPicksDpsAndSkillLevel()
    {
        var item = Parse("ko_rare_crossbow");
        var plan = QueryBuilder.Plan(item);
        var enabled = plan.Filters.Where(f => f.Enabled).Select(f => f.Id).ToList();
        Assert.Contains("equipment_filters.pdps", enabled);
        Assert.Contains("explicit.stat_1202301673", enabled); // 투사체 스킬 레벨
        Assert.DoesNotContain("explicit.stat_1509134228", enabled); // 물리% 는 DPS 로 대신
        Assert.DoesNotContain(plan.Filters, f => f.Label.Contains("시야") && f.Enabled);
        Assert.Equal("포격 석궁", plan.Type);
        Assert.Equal("nonunique", plan.Rarity);

        using var body = JsonDocument.Parse(plan.Body());
        var pdps = body.RootElement.GetProperty("query").GetProperty("filters").GetProperty("equipment_filters").GetProperty("filters")
            .GetProperty("pdps").GetProperty("min").GetDouble();
        Assert.Equal(Math.Floor(item.Weapon.Pdps!.Value * 0.85), pdps);
    }

    [Fact]
    public void KoreanAdvancedBoots()
    {
        var item = Parse("ko_rare_boots_advanced");
        Assert.True(item.IsAdvancedCopy);
        Assert.Equal("Lizardscale Boots", item.BaseInfo?.Ref);
        Assert.Equal(210, item.Armour.Evasion);
        var ms = Stat(item, "#% increased Movement Speed")!;
        Assert.Equal((25, 25, 29, 2), (ms.Value, ms.RollMin, ms.RollMax, ms.Tier));
        Assert.Equal(28, Stat(item, "#% to Fire Resistance")?.Value);
        Assert.Equal(65, Stat(item, "# to maximum Life")?.Value);
        Assert.Empty(item.UnknownLines);

        var plan = QueryBuilder.Plan(item);
        Assert.Equal(new HashSet<string>
        {
            "explicit.stat_2250533757", "explicit.stat_3299347043", "equipment_filters.ev", "pseudo.pseudo_total_elemental_resistance",
        }, plan.Filters.Where(f => f.Enabled).Select(f => f.Id).ToHashSet());
        Assert.Equal(49 * 0.85, plan.Filters.First(f => f.Id == QueryBuilder.TotalResist).Min!.Value, 0.001);
    }

    [Fact]
    public void KoreanUnique()
    {
        var item = Parse("ko_unique_focus");
        Assert.Equal(Rarity.Unique, item.Rarity);
        Assert.Equal("The Eternal Spark", item.Info?.Ref);
        Assert.Equal("Crystal Focus", item.Info?.UniqueBase);
        Assert.Equal("Crystal Focus", item.BaseInfo?.Ref);
        Assert.Equal(5, Stat(item, "#% to Maximum Lightning Resistance")?.Value);
        Assert.Equal(40, Stat(item, "#% increased Mana Regeneration Rate while stationary")?.Value);
        Assert.Equal(2, item.UnknownLines.Count); // 맛 글귀는 옵션이 아님
        var plan = QueryBuilder.Plan(item);
        Assert.Equal(("영원한 불꽃", "결정 집중구", false), (plan.Name, plan.Type, plan.Corrupted));
    }

    [Fact]
    public void KoreanCurrency()
    {
        var item = Parse("ko_currency_divine");
        Assert.Equal(Rarity.Currency, item.Rarity);
        Assert.Equal("Divine Orb", item.Info?.Ref);
        Assert.Equal("divine", item.Info?.TradeTag);
        Assert.Equal(3, item.StackSize);
        Assert.Empty(item.Mods);
    }

    [Fact]
    public void KoreanMagicFindsBaseInName()
    {
        var item = Parse("ko_magic_boots");
        Assert.Equal(Rarity.Magic, item.Rarity);
        Assert.Equal("도마뱀비늘 장화", item.BaseType);
        Assert.Equal(15, Stat(item, "#% increased Movement Speed")?.Value);
    }

    [Fact]
    public void EnglishRareBowAdvanced()
    {
        var item = Parse("en_rare_bow_advanced");
        Assert.Equal(Lang.En, item.Lang);
        Assert.Equal("Rider Bow", item.BaseInfo?.Ref);
        Assert.Equal(80, item.ItemLevel);
        Assert.Equal(51, item.RequiredLevel);
        Assert.Equal(3, item.Weapon.Elemental.Count);
        var light = Stat(item, "Adds # to # Lightning Damage")!;
        Assert.Equal((43.5, 31.5, 47, 4), (light.Value, light.RollMin, light.RollMax, light.Tier));
        Assert.Equal(57, Stat(item, "# to Accuracy Rating")?.Value);
        Assert.Empty(item.UnknownLines);
        // 물리 58 / 원소 103 DPS 로 어느 한쪽이 2배를 넘지 않으니 전체 DPS 로 찾는다
        Assert.Equal((31.5 + 11 + 43.5) * 1.2, item.Weapon.Edps!.Value, 0.01);
        Assert.Contains(QueryBuilder.Plan(item).Filters, f => f.Id == "equipment_filters.dps" && f.Enabled);
    }

    [Fact]
    public void EnglishImplicitAndPseudoResist()
    {
        var item = Parse("en_ring_implicit_advanced");
        var m = Stat(item, "#% to all Elemental Resistances")!;
        Assert.Equal(ModType.Implicit, m.Type);
        Assert.Equal("implicit.stat_2901986750", m.TradeId);
        Assert.Equal("원소 저항 합계 +39%", QueryBuilder.Plan(item).Filters.First(f => f.Id == QueryBuilder.TotalResist).Label);
    }

    [Fact]
    public void EnglishUnique()
    {
        var item = Parse("en_unique_focus_advanced");
        Assert.Equal("The Eternal Spark", item.Info?.Ref);
        Assert.Equal(ItemInfo.Space.Unique, item.Info?.Ns);
        Assert.Equal(5, item.Mods.Count);
    }

    [Fact]
    public void EnglishSimpleMarkers()
    {
        var item = Parse("en_crossbow_simple");
        Assert.Equal(1043, item.Weapon.Physical?.Hi);
        Assert.Equal(36, item.Mods.First(m => m.Type == ModType.Rune).Value);
        Assert.Equal("Grenade Skills Fire an additional Projectile", item.Mods.First(m => m.Type == ModType.Implicit).StatRef);
        Assert.StartsWith("desecrated.", item.Mods.First(m => m.Type == ModType.Desecrated).TradeId);
        Assert.StartsWith("fractured.", item.Mods.First(m => m.Type == ModType.Fractured).TradeId);
        Assert.Equal(3, Stat(item, "# to Level of all Projectile Skills")?.Value);
    }

    [Fact]
    public void NotAnItem()
    {
        Assert.Equal(PriceError.Kinds.NotAnItem, Assert.Throws<PriceError>(() => new ItemParser(Ko).Parse("그냥 복사한 글자")).Kind);
        Assert.Null(ClientStrings.Detect("hello"));
    }
}
