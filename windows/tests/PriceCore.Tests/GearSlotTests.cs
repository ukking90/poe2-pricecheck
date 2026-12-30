using System.Text.Json;
using static PriceCore.Tests.Fixture;

namespace PriceCore.Tests;

/// <summary>2번 보조 손(offhand2)과 반지 3(ring3): 기억·고르기·비교·지우기, 예전 파일과의 호환(맥 앱 GearSlotTests 를 옮김)</summary>
public class GearSlotTests
{
    private static string GearFile() => Path.Combine(TempDir(), "my-gear.json");
    private static ParsedItem Gear(string category, params (string, double)[] mods) => Item(category, category, mods.Select(m => Mod(m.Item1, m.Item2)));
    private static ParsedItem Fire(string category, double v) => Gear(category, ("#% to Fire Resistance", v));
    private static string Slot(string n, string? text = null) => $"\"{n}\":{{\"savedAt\":\"2026-12-16T14:48:21Z\",\"text\":{JsonSerializer.Serialize(text ?? $"{n}-text")}}}";
    private static void Write(string file, params IEnumerable<string> slots) => File.WriteAllText(file, $"{{\"version\":1,\"slots\":{{{string.Join(",", slots)}}}}}");
    private static IEnumerable<string> Saved(string file)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
        return [.. doc.RootElement.GetProperty("slots").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)];
    }
    private static Pricer New(string file, bool threeRings = false) => Offline(new PricerConfig { ThreeRings = threeRings }, gearFile: file);

    // 2번 보조 손

    /// <summary>2번 무기와 같다: 어느 칸인지 묻고, 고른 칸에만 넣고, 둘 다 있으면 한 줄씩 비교한다</summary>
    [Fact]
    public void SecondOffhandDoesNotOverwriteFirst()
    {
        var file = GearFile();
        var p = New(file);
        string set1 = Text("ko_unique_focus"), set2 = Text("en_unique_focus_advanced");
        Assert.Equal([GearSlot.Offhand, GearSlot.Offhand2], p.GearSlotChoices(set1)?.Slots); // 비어 있어도 묻는다(무기와 같음)
        Assert.Equal(GearSlot.Offhand, p.RememberGear(set1, GearSlot.Offhand)?.Slot);
        Assert.Equal([GearSlot.Offhand, GearSlot.Offhand2], p.GearSlotChoices(set2)?.Slots);
        Assert.Equal(GearSlot.Offhand2, p.RememberGear(set2, GearSlot.Offhand2)?.Slot);
        foreach (var t in new[] { set1, set2 }) Assert.Null(p.GearSlotChoices(t)); // 같은 템은 묻지 않고 그 칸
        Assert.Equal(GearSlot.Offhand2, p.RememberGear(set2)?.Slot);
        Assert.Equal(["offhand", "offhand2"], Saved(file)); // my-gear.json 만 읽어도 둘 다 보인다
        var again = new MyGear(file).Entries;
        Assert.Equal((set1, set2), (again[GearSlot.Offhand].Text, again[GearSlot.Offhand2].Text));
        Assert.Equal(["1번 보조 손", "2번 보조 손"], p.GearSheet().Groups[0].Rows.Where(r => r.Name != null).Select(r => r.Label));

        var both = p.GearResultFor(p.Parse(set1))!;
        Assert.Equal([GearSlot.Offhand, GearSlot.Offhand2], both.All.Select(r => r.Slot));
        Assert.StartsWith("내 장비 대비 (2번 보조 손 대신): ", both.Also[0].Line);
        Assert.Equal("2번 보조 손 대신", both.Also[0].Versus);
        p.MyGear.Clear();
        Assert.Empty(p.MyGear.Entries);
        Assert.False(File.Exists(file));
    }

    /// <summary>보조 손이 한 칸이던 때 기억한 2번 세트 보조 손: 같은 템이라도 2번이 비어 있으면 물어서 옮길 수 있다</summary>
    [Fact]
    public void OffhandFromOldFileCanMoveToSecondSet()
    {
        string file = GearFile(), text = Text("ko_unique_focus");
        Write(file, Slot("offhand", text), Slot("weapon"), Slot("weapon2"));
        var p = New(file);
        Assert.Equal([GearSlot.Offhand, GearSlot.Offhand2], p.GearSlotChoices(text)?.Slots);
        Assert.Equal(GearSlot.Offhand, p.RememberGear(text, GearSlot.Offhand)?.Slot);
        Assert.Equal(["offhand", "weapon", "weapon2"], Saved(file)); // 1번을 고르면 그대로
        Assert.Equal(GearSlot.Offhand2, p.RememberGear(text, GearSlot.Offhand2)?.Slot);
        Assert.Equal(["offhand2", "weapon", "weapon2"], Saved(file)); // 한 템이 두 칸에 남지 않는다
        Assert.DoesNotContain(GearSlot.Offhand, new MyGear(file).Entries.Keys);
        Assert.Null(p.GearSlotChoices(text));
    }

    /// <summary>2번 칸도 1번 칸과 같은 셈법: 지역 방어 옵션은 두 번 세지 않고, 보조 손 비중을 쓰고, 저항은 그 세트만</summary>
    [Fact]
    public void SecondOffhandComparesLikeFirst()
    {
        ParsedItem mine = Fire("Buckler", 20),
            cand = Gear("Buckler", ("#% to Fire Resistance", 30), ("#% increased Evasion Rating", 90), ("Adds # to # Physical Damage to Attacks", 5));
        GearResult Compare(ParsedItem c, Dictionary<GearSlot, ParsedItem> gear) => GearCompare.Compare(c, gear, Profile)!;
        GearResult one = Compare(cand, new() { [GearSlot.Offhand] = mine }), two = Compare(cand, new() { [GearSlot.Offhand2] = mine });
        Assert.Equal(one.Rows, two.Rows);
        Assert.Equal(one.Score, two.Score);
        Assert.Contains("addedAttack", two.Rows.Select(r => r.Key)); // 보조 손에서만 세는 비중
        Assert.StartsWith("내 장비 대비 (1번 보조 손 대신): ", one.Line);

        // 세트마다 저항 합계가 따로: 1번(장화 30 + 1번 세트 10+20), 2번(장화 30 + 2번 세트 5+40)
        Dictionary<GearSlot, ParsedItem> gear = new()
        {
            [GearSlot.Boots] = Fire("Boots", 30), [GearSlot.Weapon] = Fire("Spear", 10), [GearSlot.Offhand] = Fire("Buckler", 20),
            [GearSlot.Weapon2] = Fire("Spear", 5), [GearSlot.Offhand2] = Fire("Shield", 40),
        };
        var r = Compare(Fire("Buckler", 0), gear);
        Assert.Equal([60.0, 75], r.All.Select(x => x.Resists[0].Before));
        Assert.Equal([40.0, 35], r.All.Select(x => x.Resists[0].After));
        Assert.Equal([60.0, 75], Compare(Fire("Spear", 0), gear).All.Select(x => x.Resists[0].Before));
        // 다른 부위는 1번 세트를 든 것으로
        Assert.Equal(60, Compare(Fire("Boots", 30), gear).Resists[0].Before);
        Assert.Equal("보조 손", Compare(cand, new() { [GearSlot.Boots] = Fire("Boots", 30) }).Missing);
    }

    // 반지 3

    /// <summary>켜면 세 칸을 같은 규칙으로: 같은 반지는 그 칸 → 빈 칸 → 오래된 칸. 끄면 예전과 같이 두 칸만 쓴다</summary>
    [Fact]
    public void ThirdRingFollowsRingRuleOnlyWhenOn()
    {
        var ring = Item("Ring", "Ring");
        var g = new MyGear(null);
        GearSlot? Remember(string t, double at, bool three) => g.Remember(t, ring, now: Epoch(1000 + at), threeRings: three);
        Assert.Equal(GearSlot.Ring1, Remember("a", 0, false));
        Assert.Equal(GearSlot.Ring2, Remember("b", 1, false));
        Assert.Equal(GearSlot.Ring3, Remember("c", 2, true)); // 두 칸을 기억해 둔 뒤 켜면 셋째는 빈 칸으로
        Assert.Equal(GearSlot.Ring3, Remember("c", 3, true)); // 같은 반지는 그대로
        Assert.Equal(GearSlot.Ring1, Remember("d", 4, true)); // 다 찼으면 오래된 칸
        Assert.Equal(["d", "b", "c"], GearSlots.Rings(true).Select(s => g.Entries[s].Text));
        // 끄면 반지 3 은 건드리지 않고, 가장 오래됐어도 바꾸지 않는다
        Assert.Equal(GearSlot.Ring2, Remember("e", 5, false));
        Assert.Equal(GearSlot.Ring1, Remember("f", 6, false));
        Assert.Equal("c", g.Entries[GearSlot.Ring3].Text);
        Assert.Empty(g.SlotChoices("g", ring)); // 반지는 켜도 묻지 않는다
    }

    [Fact]
    public void ThirdRingInCompareAndTotals()
    {
        static ParsedItem Ring(double life, double fire = 0) => Gear("Ring", ("# to maximum Life", life), ("#% to Fire Resistance", fire));
        Dictionary<GearSlot, ParsedItem> two = new() { [GearSlot.Ring1] = Ring(50), [GearSlot.Ring2] = Ring(40) },
            three = new(two) { [GearSlot.Ring3] = Ring(10, 20) };
        GearResult Compare(Dictionary<GearSlot, ParsedItem> gear, bool on) => GearCompare.Compare(Ring(60), gear, Profile, threeRings: on)!;
        // 두 개 끼는 캐릭터: 반지 3 이 남아 있어도 비교·저항에 세지 않는다
        foreach (var gear in new[] { two, three })
        {
            var r = Compare(gear, false);
            Assert.Equal((GearSlot.Ring2, 0), (r.Slot, r.Resists[0].Before));
            Assert.Equal(20, r.Score, 0.001);
        }
        // 세 개 끼는 캐릭터: 셋째 칸이 비었으면 거기에, 다 찼으면 바꿨을 때 가장 나은 칸
        var empty = Compare(two, true);
        Assert.Equal(GearSlot.Ring3, empty.Slot);
        Assert.Equal(60, empty.Score, 0.001);
        var full = Compare(three, true);
        Assert.Equal((GearSlot.Ring2, 20), (full.Slot, full.Resists[0].Before)); // 반지 3 은 불 저항 20(40점)을 잃어 +10점, 반지 2 는 +20점
        Assert.StartsWith("내 장비 대비 (반지 ", GearCompare.Compare(Ring(60, 20), three, Profile, threeRings: true)!.Line);
        Assert.Equal("반지", GearCompare.Compare(Ring(60), new Dictionary<GearSlot, ParsedItem> { [GearSlot.Ring3] = Ring(10) }, Profile)!.Missing);
    }

    /// <summary>앱이 부르는 길 그대로: 켜면 my-gear.json 에 ring3 이 생기고 저항 합계에 들어가고, 끄면 빠지고, 지우면 모두 지워진다</summary>
    [Fact]
    public void ThirdRingThroughPricer()
    {
        var file = GearFile();
        Write(file, Slot("ring1"), Slot("ring2"));
        var p = New(file, threeRings: true);
        Assert.Equal(GearSlot.Ring3, p.RememberGear(Text("en_ring_implicit_advanced"))?.Slot);
        Assert.Equal(["ring1", "ring2", "ring3"], Saved(file));
        Assert.NotEmpty(p.GearResistTotals());
        GearSheet.Row Ring3() => p.GearSheet().Groups[0].Rows.First(r => r.Label == "반지 3");
        Assert.NotNull(Ring3().Name);
        Assert.Empty(Ring3().Lines);
        p.Config = p.Config with { ThreeRings = false };
        Assert.Empty(p.GearResistTotals());
        Assert.Single(Ring3().Lines); // 꺼져 있으면 까닭을 적는다
        p.MyGear.Clear();
        Assert.False(File.Exists(file));
    }

    // 파일

    /// <summary>새 칸이 없던 파일: 있던 칸을 모두 그대로 읽고, 새 칸을 더해도 한 칸도 바뀌지 않는다. 플라스크 파일은 건드리지 않는다</summary>
    [Fact]
    public void OldFileKeepsEverySlotWhenNewSlotsAreAdded()
    {
        var file = GearFile();
        string[] names = ["amulet", "belt", "body", "boots", "gloves", "helmet", "offhand", "ring1", "ring2", "weapon", "weapon2"];
        Write(file, names.Append("relic9").Select(n => Slot(n)));
        var flasks = Path.Combine(Path.GetDirectoryName(file)!, "my-gear-flasks.json");
        Write(flasks, Slot("charm1"), Slot("lifeFlask"));
        var before = File.ReadAllBytes(flasks);
        var p = New(file, threeRings: true);
        Assert.Equal(names.Concat(["charm1", "lifeFlask"]).Order(StringComparer.Ordinal), p.MyGear.Entries.Keys.Select(s => s.Id()).Order(StringComparer.Ordinal));
        Assert.Null(p.MyGear.Problem);
        Assert.Equal(GearSlot.Offhand2, p.RememberGear(Text("ko_unique_focus"), GearSlot.Offhand2)?.Slot);
        Assert.Equal(GearSlot.Ring3, p.RememberGear(Text("en_ring_implicit_advanced"))?.Slot);
        Assert.Equal(names.Concat(["relic9", "offhand2", "ring3"]).Order(StringComparer.Ordinal), Saved(file));
        var again = new MyGear(file).Entries;
        foreach (var n in names) Assert.Equal($"{n}-text", again[GearSlots.Parse(n)!.Value].Text);
        Assert.Equal(before, File.ReadAllBytes(flasks));
    }
}
