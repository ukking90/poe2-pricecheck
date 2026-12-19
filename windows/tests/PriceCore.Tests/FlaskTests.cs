using System.Text.Json;
using static PriceCore.Tests.Fixture;

namespace PriceCore.Tests;

/// <summary>플라스크·호신부: 읽기, 칸(저장·호환), 비교, 옵션 최고 값, 많이 쓴 종류(맥 시험 FlaskTests 와 같은 사례).
/// 영어 샘플은 실제 복사 형식에 맞춰 지은 것, 한국어 샘플은 poe2db 한국어 쪽에 실린 게임 문구로 지은 것이다(실제 복사본 아님).</summary>
public class FlaskTests
{
    private static string GearFile() => Path.Combine(TempDir(), "my-gear.json");
    private static readonly FlaskGuide Guide = new(DataDir);
    private static FlaskResult Result(Pricer p, string fixture) => p.FlaskResultFor(Parse(fixture))!;

    // 읽기

    [Fact]
    public void ReadsFlaskPropertiesInBothLanguages()
    {
        var i = Parse("ko_life_flask_magic_advanced");
        Assert.Equal(GearSlot.LifeFlask, GearSlots.Of(i));
        Assert.Equal("Ultimate Life Flask", i.BaseInfo?.Ref);
        Assert.Equal(20, i.Quality);
        Assert.Equivalent(new FlaskProps { Life = 1104, Seconds = 3, ChargesUsed = 7, ChargesMax = 75 }, i.Flask, strict: true);
        Assert.Equal([1, 4], i.Mods.Select(m => m.Tier));
        Assert.Equal([29, -22], i.Mods.Select(m => m.Value));

        i = Parse("ko_mana_flask_normal");
        Assert.Equal(GearSlot.ManaFlask, GearSlots.Of(i));
        Assert.Equivalent(new FlaskProps { Mana = 310, Seconds = 3, ChargesUsed = 10, ChargesMax = 75 }, i.Flask, strict: true);

        // 천 단위 쉼표
        i = Parse("en_life_flask_magic_advanced");
        Assert.Equal(GearSlot.LifeFlask, GearSlots.Of(i));
        Assert.Equivalent(new FlaskProps { Life = 1642, Seconds = 4, ChargesUsed = 10, ChargesMax = 75 }, i.Flask, strict: true);
        // 고유 마나 플라스크: "every 2 Seconds"
        i = Parse("en_mana_flask_unique_advanced");
        Assert.Equal(GearSlot.ManaFlask, GearSlots.Of(i));
        Assert.Equal("Lavianga's Spirits", i.Info?.Ref);
        Assert.Equivalent(new FlaskProps { Mana = 46, Seconds = 2, Repeats = true, ChargesUsed = 10, ChargesMax = 75 }, i.Flask, strict: true);
    }

    [Fact]
    public void ReadsCharmPropertiesInBothLanguages()
    {
        var i = Parse("ko_charm_magic_advanced");
        Assert.Equal(GearSlot.Charm1, GearSlots.Of(i));
        Assert.Equal("Thawing Charm", i.BaseInfo?.Ref);
        Assert.Equivalent(new FlaskProps { Seconds = 3.69, ChargesUsed = 29, ChargesMax = 40, Effects = ["동결에 면역"] }, i.Flask, strict: true);
        Assert.Equal((ModType.Implicit, "Used when you become Frozen"), (i.Mods[0].Type, i.Mods[0].StatRef));

        // 쉼표를 소수점으로 쓰는 지역 설정, 속성 칸의 저항은 옵션(늘 받는 저항)이 아님
        i = Parse("en_charm_magic");
        Assert.Equivalent(new FlaskProps { Seconds = 5.54, ChargesUsed = 20, ChargesMax = 66, Effects = ["+25% to Cold Resistance"] }, i.Flask, strict: true);
        Assert.True(i.IsCorrupted);
        // 퀄리티 줄이 없으면 이 칸을 건너뛸 다른 까닭이 없다
        var plain = new ItemParser(En).Parse(Text("en_charm_magic").Replace("Quality: +5% (augmented)\n", ""));
        Assert.Null(plain.Quality);
        Assert.Equivalent(i.Flask, plain.Flask, strict: true);
        Assert.Equal(["Used when you take Cold damage from a Hit", "#% increased Duration", "#% increased maximum Charges"], plain.Mods.Select(m => m.StatRef));
        i = Parse("en_charm_normal");
        Assert.Equal("Stone Charm", i.BaseInfo?.Ref);
        Assert.Equal(12, i.Quality);
        Assert.Equal(3.36, i.Flask?.Seconds);

        // 사전에 없는 새 호신부도 종류 줄로 알아본다
        i = Parse("ko_charm_new_base");
        Assert.Null(i.BaseInfo);
        Assert.Equal(GearSlot.Charm1, GearSlots.Of(i));
        Assert.Equal("Cleansing Charm", Guide.BaseRefOf(i));
    }

    /// <summary>사전에 없는 옵션 줄은 말없이 빠지지 않고 원문 그대로 남는다. 설명 글은 옵션이 아니다.</summary>
    [Fact]
    public void UnknownOptionLineIsKept()
    {
        var i = new ItemParser(Ko).Parse(Text("ko_life_flask_magic_advanced").Replace("회복량의 29(28-30)%를 즉시 회복", "처음 보는 옵션 12(10-15)% 증가"));
        Assert.Equal(["처음 보는 옵션 12% 증가"], i.Flask!.UnreadOptions);
        Assert.Contains("처음 보는 옵션 12% 증가", Guide.Options(i).Select(o => o.Detail));
        Assert.Empty(Parse("en_charm_magic").Flask!.UnreadOptions);
    }

    // 데이터 파일

    /// <summary>옵션 표의 모든 옵션·종류 이름이 두 언어 사전과 맞고, 많이 쓴 종류의 이름·바탕도 사전과 같다</summary>
    [Fact]
    public void DataFilesMatchDictionaries()
    {
        var (t, u) = (Guide.Table!, Guide.Popularity!);
        Assert.Equal((12, 12, 9, 3), (t.Options["lifeFlask"].Count, t.Options["manaFlask"].Count, t.Options["charm"].Count, t.Options.Count));
        // 사전 파일의 S 줄(스탯)에 적힌 영어 이름
        var stats = new[] { "ko", "en" }.Select(l => File.ReadLines(Path.Combine(DataDir, l + ".tsv")).Select(x => x.Split('\t')).Where(f => f[0] == "S").Select(f => f[1]).ToHashSet()).ToList();
        foreach (var s in t.Options.Values.SelectMany(o => o).SelectMany(o => o.Stats))
        {
            Assert.All(stats, d => Assert.Contains(s.Ref, d));
            Assert.Equal(s.Label.Contains('#'), s.Best != null);
        }
        // 사전에 아직 없는 바탕 템은 이 둘뿐이다
        Assert.Equal(["Anemic Flask", "Cleansing Charm"], t.Bases.Where(b => Ko.ItemsRef(b.Ref).FirstOrDefault()?.Name != b.Name).Select(b => b.Ref));
        Assert.All(t.Bases.Where(b => b.Slot == "charm"), b => Assert.True(b.Short != null && b.When != null));
        Assert.Equal(("2026-12-17", 95, 268), (u.Checked, u.MinLevel, u.Sample));
        foreach (var uses in u.Uses.Values)
        {
            Assert.Equal(uses.Select(x => x.Count).OrderDescending(), uses.Select(x => x.Count));
            foreach (var use in uses)
            {
                var info = Ko.ItemsRef(use.Ref).First();
                Assert.Equal((use.Name, use.BaseRef), (info.Name, info.UniqueBase ?? info.Ref));
            }
        }
        Assert.Equal(8, u.Uses["charm"].Count);
    }

    /// <summary>지금 값 / 최고 값: 등급을 알면 등급으로, 모르면 값으로 최고인지 본다. 감소형은 음수로.</summary>
    [Fact]
    public void OptionShowsNowAndBest()
    {
        static List<string> D(string name) => [.. Guide.Options(Parse(name)).Select(o => o.Detail)];
        Assert.Equal(["회복량의 29% 즉시 회복 (1등급) — 최고 등급(28~30%)", "사용당 충전 소모 -22% (4등급) — 최고 1등급은 -30~-32%(아이템 레벨 83부터)"], D("ko_life_flask_magic_advanced"));
        // 두 줄짜리 옵션은 한 줄짜리 "회복량 증가"와 섞지 않는다
        Assert.Equal(["회복량 -50%, 전부 즉시 회복 — 등급이 하나뿐인 옵션", "얻는 충전량 +44% — 최고 1등급은 +63~70%(아이템 레벨 82부터)"], D("ko_life_flask_magic"));
        Assert.Equal(["지속시간 +32% — 최고 1등급은 +36~40%(아이템 레벨 78부터)", "충전 최대치 +65% — 최고 등급(+63~70%)"], D("en_charm_magic"));
        Assert.Equal("1초마다 충전 0.25 (1등급) — 최고 등급(0.25)", D("en_life_flask_magic_advanced")[^1]);
        // 고유템은 마법 옵션 표가 아니라 그 고유의 범위
        Assert.Equal(["This Flask cannot be Used but applies its Effect constantly", "회복량 -75% — 이 고유의 범위 -70~-80%"], D("en_mana_flask_unique_advanced"));
        // 발동 조건은 옵션이 아니다
        Assert.Empty(D("en_charm_normal"));
    }

    /// <summary>옵션 표의 순서가 바뀌어도(자료를 다시 만들 때) 두 줄짜리 옵션을 한 줄짜리로 보지 않는다</summary>
    [Fact]
    public void OptionTableOrderDoesNotMatter()
    {
        var dir = TempDir();
        var table = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(DataDir, "flask-charm-options.json")))!;
        var options = table["options"]!.AsObject();
        foreach (var key in options.Select(p => p.Key).ToList())
            options[key] = new System.Text.Json.Nodes.JsonArray([.. options[key]!.AsArray().Reverse().Select(o => o!.DeepClone())]);
        File.WriteAllText(Path.Combine(dir, "flask-charm-options.json"), table.ToJsonString());
        Assert.Equal(["회복량 -50%, 전부 즉시 회복 — 등급이 하나뿐인 옵션", "얻는 충전량 +44% — 최고 1등급은 +63~70%(아이템 레벨 82부터)"],
                     new FlaskGuide(dir).OptionLines(Parse("ko_life_flask_magic")));
    }

    // 비교

    [Fact]
    public void LifeFlaskComparesOnlyWithLifeFlask()
    {
        var p = Offline();
        // 내 장비를 하나도 기억하지 않았으면 비교 줄이 없다(많이 쓴 종류는 상세에 보인다)
        Assert.Empty(Result(p, "ko_life_flask_magic_advanced").Lines);
        Assert.NotNull(Result(p, "ko_life_flask_magic_advanced").Popular);
        // 마나 플라스크만 기억: 생명력과 견주지 않는다
        Assert.Equal(GearSlot.ManaFlask, p.RememberGear(Text("ko_mana_flask_normal"))?.Slot);
        Assert.Equal(["내 장비: 생명력 플라스크 기억 전 — 장착한 템 위에서 '내 장비로 기억'"], Result(p, "ko_life_flask_magic_advanced").Lines);
        Assert.Equal(GearSlot.LifeFlask, p.RememberGear(Text("ko_life_flask_magic"))?.Slot);
        Assert.Equal(
        [
            "내 장비 대비: 회복량 355(5초)→1104(3초) · 사용당 충전 10→7 · 퀄리티 0→20%", "이 템만 있는 옵션: 회복량의 29% 즉시 회복",
            "내 것만 있는 옵션: 회복량 -50%, 전부 즉시 회복, 얻는 충전량 +44%",
        ], Result(p, "ko_life_flask_magic_advanced").Lines);
        // 같은 템이면 차이 없음
        Assert.Equal(["내 장비 대비: 차이 없음"], Result(p, "ko_life_flask_magic").Lines);
        // 되풀이하는 고유 마나 플라스크는 회복량끼리 견주지 않고 둘 다 적는다
        Assert.Equal("내 장비 대비: 회복량 310(3초)→46(2초마다)", Result(p, "en_mana_flask_unique_advanced").Lines[0]);
    }

    /// <summary>회복 줄의 문구가 짐작과 달라 못 읽으면 "차이 없음"이라고 하지 않는다</summary>
    [Fact]
    public void UnreadRecoveryLineIsNotCalledSame()
    {
        var p = Offline();
        IReadOnlyList<string> Lines(string text) => p.FlaskResultFor(p.Parse(text))!.Lines;
        var mine = Text("ko_life_flask_magic_advanced");
        p.RememberGear(mine);
        // 무엇을 못 읽었는지 원문과 함께 보인다. 읽은 수치의 차이는 그대로
        var other = mine.Replace("3초 동안 1104 (augmented) 생명력 회복", "5초 동안 생명력 355 (augmented) 회복");
        Assert.Equal(["내 장비 대비: 읽은 수치는 같음", "읽지 못함: 이 템의 회복 줄「5초 동안 생명력 355 회복」"], Lines(other));
        Assert.Equal("내 장비 대비: 사용당 충전 7→10", Lines(other.Replace("중 7 (augmented) 소모", "중 10 소모"))[0]);
        // 내 것을 못 읽었을 때, 내 장비 화면
        p.RememberGear(other);
        Assert.Equal("읽지 못함: 내 것의 회복 줄「5초 동안 생명력 355 회복」", Lines(mine)[^1]);
        Assert.Equal("사용당 충전 7(최대 75) · 퀄리티 20% · 회복 줄을 읽지 못함 · 5초 동안 생명력 355 회복", p.GearSheet().Groups[1].Rows[0].Lines[0]);
        // 같은 글이어도 못 읽은 줄이 있으면 같다고 하지 않는다
        Assert.Equal(2, Lines(other).Count);
        // 세 줄을 모두 못 읽음
        Assert.Equal("내 장비 대비: 수치를 견줄 수 없음",
                     Lines(mine.Replace("3초 동안 1104 (augmented) 생명력 회복\n사용 시 충전 75 중 7 (augmented) 소모\n현재 충전량: 75", "모르는 줄"))[0]);
    }

    /// <summary>호신부의 지속·충전 줄, 옵션 줄도 못 읽으면 같다고 하지 않는다. 뜻을 모르는 속성 줄은 글이 다르면 다르다고 한다</summary>
    [Fact]
    public void UnreadCharmLinesAndOptionsAreNamed()
    {
        var p = Offline();
        var mine = Text("ko_charm_unique");
        p.RememberGear(mine, GearSlot.Charm1);
        IReadOnlyList<string> Lines(string a, string b) => p.FlaskResultFor(p.Parse(mine.Replace(a, b)))!.Lines;
        Assert.Equal(["내 해동 호신부(1번) 대비: 읽은 수치는 같음", "읽지 못함: 이 템의 지속 줄「지속 5초 / 동결에 면역」"], Lines("3초 지속", "지속 5초"));
        Assert.Equal("읽지 못함: 이 템의 충전 줄「충전 40/40 사용 / 동결에 면역」", Lines("사용 시 충전 40 중 40 소모", "충전 40/40 사용")[^1]);
        Assert.Equal(["내 해동 호신부(1번) 대비: 그 밖의 속성 「동결에 면역」→「냉각에 면역」"], Lines("동결에 면역", "냉각에 면역"));
        // 옵션을 하나도 못 읽으면 "내 것만 있는 옵션"이라고 하지 않는다
        Assert.Equal(["내 해동 호신부(1번) 대비: 읽은 수치는 같음", "읽지 못함: 이 템의 옵션 줄"],
                     Lines("적 처치 시 22%의 확률로 충전 획득\n사용 시 에너지 보호막 재충전 시작", "모르는 옵션"));
        Assert.Equal(["내 해동 호신부(1번) 대비: 차이 없음"], Lines("현재 충전량: 0", "현재 충전량: 33"));
        // 일반 등급은 옵션이 없는 것이 맞다
        p.RememberGear(Text("en_charm_normal"), GearSlot.Charm2);
        Assert.Equal(["내 돌 호신부(2번) 대비: 차이 없음"], Result(p, "en_charm_normal").Lines);
    }

    [Fact]
    public void CharmComparesSameKindOtherwiseShowsJobs()
    {
        var p = Offline();
        Assert.Equal(GearSlot.Charm1, p.RememberGear(Text("ko_charm_unique"), GearSlot.Charm1)?.Slot);
        Assert.Equal(GearSlot.Charm2, p.RememberGear(Text("en_charm_normal"), GearSlot.Charm2)?.Slot);
        // 같은 해동(고유 ↔ 마법): 수치와 옵션 차이
        Assert.Equal(["내 해동 호신부(1번) 대비: 지속시간 3→3.69초 · 사용당 충전 40→29", "내 것만 있는 옵션: 처치 시 22%로 충전 획득, 사용 시 에너지 보호막 재충전 시작"],
                     Result(p, "ko_charm_magic_advanced").Lines);
        // 다른 종류: 하는 일만. 사전에 없는 새 호신부도 된다
        Assert.Equal(["내 호신부와 하는 일이 다름 — 이 템: 정화(저주받을 때)", "내 것: 태동하는 희망·해동(동결될 때) · 돌(기절할 때)"], Result(p, "ko_charm_new_base").Lines);
        // 어느 줄에도 낫다·별로가 없다
        foreach (var n in new[] { "ko_charm_magic_advanced", "ko_charm_new_base", "en_charm_magic", "en_charm_normal" })
        {
            foreach (var w in new[] { "추천", "별로", "비슷", "점" }) Assert.DoesNotContain(w, string.Concat(Result(p, n).Lines));
            Assert.Null(p.GearResultFor(Parse(n))); // 점수 비교에는 들어가지 않음
        }
    }

    /// <summary>같은 옵션의 값이 다르면 한 번에, 미확인이면 옵션을 안다고 하지 않는다</summary>
    [Fact]
    public void OptionValueChangeAndUnidentified()
    {
        var p = Offline();
        var text = Text("ko_life_flask_magic");
        p.RememberGear(text);
        Assert.Equal(["내 장비 대비: 수치는 같음", "옵션: 얻는 충전량 +44%→+66%"], p.FlaskResultFor(p.Parse(text.Replace("충전량 44% 증가", "충전량 66% 증가")))!.Lines);
        Assert.Equal("옵션: 미확인이라 비교 못 함", p.FlaskResultFor(p.Parse(text.Replace("회복량 50% 감소\n즉시 회복\n충전량 44% 증가", "미확인")))!.Lines[^1]);
    }

    [Fact]
    public void PopularKindsAndWhatIsMissing()
    {
        var p = Offline();
        p.RememberGear(Text("ko_charm_unique"), GearSlot.Charm1);
        var c = Result(p, "en_charm_normal").Popular!;
        Assert.Equal("상위권이 많이 쓴 호신부 — 젬링 95레벨 이상 268명이 낀 개수", c.Title);
        // 고유 태동하는 희망을 끼면 해동도 있는 것(하는 일이 같다)
        Assert.Equal("해동 199 ✓ · 은 106 · 소화 81 · 돌 81 ◀이 템 · 황금 71 · 태동하는 희망(해동) 46 ✓ · 도끼의 추락(은) 45 · 유토피아를 위해(돌) 36", c.Kinds);
        Assert.Equal("내게 없는 종류: 은 · 소화 · 돌 · 황금 (낄 수 있는 칸은 허리띠에 따라 1~3개)", c.Missing);
        Assert.StartsWith("poe.ninja 2026-12-17, 젬링 군단병", c.Source);
        // 마법 해동만 있으면 고유 태동하는 희망은 있는 것으로 치지 않는다
        var m = Offline();
        m.RememberGear(Text("ko_charm_magic_advanced"), GearSlot.Charm1);
        var k = Result(m, "en_charm_normal").Popular!.Kinds;
        Assert.Contains("해동 199 ✓", k);
        Assert.Contains("태동하는 희망(해동) 46 ·", k);

        p.RememberGear(Text("ko_life_flask_magic"));
        var f = Result(p, "ko_life_flask_magic_advanced").Popular!;
        Assert.Equal("극한의 생명력 플라스크 259 ◀이 템", f.Kinds);
        Assert.Equal("내 것은 위 종류가 아님: 가르강튀아 생명력 플라스크", f.Missing);
        Assert.Equal("내 마나 플라스크: 기억 전", Result(p, "ko_mana_flask_normal").Popular!.Missing);
    }

    [Fact]
    public void GearSheetListsEverySlotWithOptions()
    {
        var p = Offline();
        p.RememberGear(Text("ko_magic_boots"));
        p.RememberGear(Text("ko_life_flask_magic_advanced"));
        p.RememberGear(Text("en_charm_magic"), GearSlot.Charm2);
        var g = p.GearSheet().Groups;
        Assert.Equal(Enum.GetValues<GearSlot>().Select(s => s.Label()), g.SelectMany(x => x.Rows).Select(r => r.Label)); // 모든 칸이 한 번씩
        Assert.NotNull(g[0].Rows.First(r => r.Label == "장화").Name);
        Assert.Equal("3초 동안 회복량 1104 · 사용당 충전 7(최대 75) · 퀄리티 20%", g[1].Rows[0].Lines[0]);
        Assert.Equal("내 것도 위 종류: 극한의 생명력 플라스크", g[1].Popular?.Missing);
        Assert.Null(g[2].Rows[0].Name);
        Assert.Equal("냉기 명중 피해를 받을 때 사용 · 5.54초 지속 · 사용당 충전 20(최대 66) · 퀄리티 5% · +25% to Cold Resistance", g[3].Rows[1].Lines[0]);
        Assert.DoesNotContain("◀", g[3].Popular!.Kinds);
    }

    /// <summary>데이터 파일이 없어도(설치가 덜 됨) 비교는 원문으로 된다</summary>
    [Fact]
    public void WorksWithoutDataFiles()
    {
        var r = FlaskCompare.Compare(Parse("ko_charm_magic_advanced"), new Dictionary<GearSlot, ParsedItem> { [GearSlot.Charm1] = Parse("ko_charm_unique") },
                                     new FlaskGuide(Path.Combine(TempDir(), "없음")))!;
        Assert.StartsWith("내 호신부(1번) 대비: 지속시간 3→3.69초", r.Lines[0]);
        Assert.Null(r.Popular);
    }

    /// <summary>거래소 대기 중에도 비교가 보인다. 호신부의 저항은 장비 저항 합계에 세지 않는다.</summary>
    [Fact]
    public void WaitingShowsFlaskAndCharmResistanceIsNotCounted()
    {
        var p = Offline();
        p.RememberGear(Text("en_charm_magic"), GearSlot.Charm1);
        var w = p.Waiting(PriceError.RateLimited(5), Parse("en_charm_normal"))!.Value;
        Assert.Equal(2, w.Flask?.Lines.Count);
        Assert.Null(w.Gear);
        Assert.Empty(p.GearResistTotals());
    }

    // 칸 고르기와 저장

    [Fact]
    public void CharmSlotChoice()
    {
        var p = Offline();
        string thaw = Text("ko_charm_unique"), stone = Text("en_charm_normal");
        Assert.Equal(GearSlots.Charms, p.GearSlotChoices(thaw)?.Slots); // 비어 있어도 묻는다(무기와 같음)
        Assert.Equal(GearSlot.Charm2, p.RememberGear(thaw, GearSlot.Charm2)?.Slot);
        // 충전을 써서 "현재 충전량"만 달라진 같은 호신부는 묻지 않고 그 칸
        var used = thaw.Replace("현재 충전량: 0", "현재 충전량: 25");
        Assert.Null(p.GearSlotChoices(used));
        Assert.Equal(GearSlot.Charm2, p.RememberGear(used)?.Slot);
        Assert.Single(p.MyGear.Entries);
        Assert.Equal(GearSlots.Charms, p.GearSlotChoices(stone)?.Slots);
        // 안 고르고 부르면 빈 칸부터, 다 찼으면 오래된 칸
        Assert.Equal(GearSlot.Charm1, p.RememberGear(stone)?.Slot);
        Assert.Equal(GearSlot.Charm3, p.RememberGear(Text("en_charm_magic"))?.Slot);
        Assert.Equal(GearSlot.Charm2, p.RememberGear(Text("ko_charm_new_base"))?.Slot);
        // 플라스크는 칸이 하나라 묻지 않고 바꾼다. 무기는 예전처럼 1번·2번만
        Assert.Null(p.GearSlotChoices(Text("ko_life_flask_magic")));
        Assert.Equal([GearSlot.Weapon, GearSlot.Weapon2], p.GearSlotChoices(Text("ko_rare_crossbow"))?.Slots);
        Assert.Null(p.GearSlotChoices(Text("ko_magic_boots")));
    }

    private static readonly string[] OldSlots = ["amulet", "belt", "body", "boots", "gloves", "helmet", "offhand", "ring1", "ring2", "weapon", "weapon2"];
    private static void WriteOldFile(string path, params string[] names) => File.WriteAllText(path, JsonSerializer.Serialize(new
    {
        slots = names.ToDictionary(n => n, n => new { savedAt = "2026-12-16T14:48:21Z", text = n + "-text" }), version = 1,
    }));

    /// <summary>플라스크·호신부 칸이 없던 예전 파일: 11칸을 그대로 읽고, 플라스크를 기억해도 예전 파일은 한 글자도 바뀌지 않는다</summary>
    [Fact]
    public void OldFileLoadsAndIsNotRewrittenByFlasks()
    {
        var file = GearFile();
        WriteOldFile(file, OldSlots);
        var before = File.ReadAllBytes(file);
        var p = Offline(gearFile: file);
        Assert.Equal(11, p.MyGear.Entries.Count);
        p.RememberGear(Text("ko_life_flask_magic"));
        p.RememberGear(Text("ko_charm_unique"), GearSlot.Charm3);
        Assert.Equal(before, File.ReadAllBytes(file));
        // 다시 열면 둘 다 있다
        var again = new MyGear(file);
        Assert.Equal(13, again.Entries.Count);
        foreach (var n in OldSlots) Assert.Equal(n + "-text", again.Entries[GearSlots.Parse(n)!.Value].Text);
        Assert.Equal(Text("ko_charm_unique"), again.Entries[GearSlot.Charm3].Text);
        // 장비를 바꿔 기억해도 플라스크 파일은 그대로
        Assert.Equal("my-gear-flasks.json", Path.GetFileName(again.FlaskFilePath));
        var flasks = File.ReadAllBytes(again.FlaskFilePath!);
        p.RememberGear(Text("ko_magic_boots"));
        Assert.Equal(flasks, File.ReadAllBytes(again.FlaskFilePath!));
        // 맥 앱과 같은 칸 이름
        using var doc = JsonDocument.Parse(flasks);
        Assert.Equal(["charm3", "lifeFlask"], doc.RootElement.GetProperty("slots").EnumerateObject().Select(x => x.Name).Order());
    }

    /// <summary>예전 앱이 새 파일을 만남: 예전 앱은 my-gear.json 을 자기가 아는 11칸만으로 다시 쓴다. 그래도 플라스크·호신부는 남는다</summary>
    [Fact]
    public void OldAppRewritingGearFileKeepsFlasks()
    {
        var file = GearFile();
        var p = Offline(gearFile: file);
        p.RememberGear(Text("ko_magic_boots"));
        p.RememberGear(Text("ko_mana_flask_normal"));
        p.RememberGear(Text("en_charm_normal"), GearSlot.Charm1);
        // my-gear.json 에는 예전 앱이 모르는 칸이 하나도 없다
        using (var old = JsonDocument.Parse(File.ReadAllBytes(file)))
        {
            Assert.Equal(["boots"], old.RootElement.GetProperty("slots").EnumerateObject().Select(x => x.Name));
            Assert.Equal(1, old.RootElement.GetProperty("version").GetInt32());
        }
        // 예전 앱이 투구를 더해 다시 씀
        WriteOldFile(file, "boots", "helmet");
        var after = new MyGear(file);
        Assert.Equal([GearSlot.Helmet, GearSlot.Boots, GearSlot.ManaFlask, GearSlot.Charm1], after.Entries.Keys.Order());
        // 지우기는 두 파일 모두
        after.Clear();
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!));
    }

    /// <summary>더 새로운 앱이 쓴 모르는 칸은 다시 쓸 때도 남긴다</summary>
    [Fact]
    public void UnknownSlotsSurviveRewrite()
    {
        var file = GearFile();
        WriteOldFile(file, "boots", "relic9");
        var p = Offline(gearFile: file);
        Assert.Equal([GearSlot.Boots], p.MyGear.Entries.Keys);
        p.RememberGear(Text("ko_magic_boots"));
        using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
        var slots = doc.RootElement.GetProperty("slots");
        Assert.Equal(["boots", "relic9"], slots.EnumerateObject().Select(x => x.Name).Order());
        Assert.Equal(("relic9-text", "2026-12-16T14:48:21Z"), (slots.GetProperty("relic9").GetProperty("text").GetString(), slots.GetProperty("relic9").GetProperty("savedAt").GetString()));
    }
}
