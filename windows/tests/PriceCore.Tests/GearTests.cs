using System.Globalization;
using static PriceCore.Tests.Fixture;

namespace PriceCore.Tests;

/// <summary>내 장비 비교·빠른 버림·판매가 추천</summary>
public class GearTests
{
    private static string GearFile() => Path.Combine(TempDir(), "my-gear.json");
    private static ParsedItem Gear(string category, params (string, double)[] mods) => Item(category, category, mods.Select(m => Mod(m.Item1, m.Item2)));
    private static ParsedItem Weapon(double dps, params (string, double)[] mods)
    {
        var item = Gear("Crossbow", mods);
        item.Weapon.Physical = (dps, dps);
        item.Weapon.AttacksPerSecond = 1;
        return item;
    }

    [Fact]
    public void ProfileFromMaxrollHasSourcesAndBasis()
    {
        Assert.Equal(2, Profile.Sources.Count);
        Assert.All(Profile.Sources, s => Assert.StartsWith("https://maxroll.gg/poe2/build-guides/", s.Url));
        Assert.Equal("2026-12-15", Profile.Checked);
        Assert.Equal(75, Profile.ResistCap);
        Assert.All(Profile.Weights, w => Assert.NotEmpty(w.Basis));
        // 인용은 출처 id 가 있어야 한다
        Assert.All(Profile.Quotes, q => Assert.Contains(q.SourceId, Profile.Sources.Select(s => s.Id)));
    }

    [Fact]
    public void RememberAndCompareBoots()
    {
        var p = Offline(gearFile: GearFile());
        // 낀 것: 마법 장화(이동 속도 15%, 회피 120)
        Assert.Equal(GearSlot.Boots, p.RememberGear(Text("ko_magic_boots"))?.Slot);
        // 후보: 희귀 장화(이동 속도 25%, 생명력 65, 화염 28·냉기 21)
        var r = p.GearResultFor(p.Parse(Text("ko_rare_boots_advanced")))!;
        Assert.Equal(GearVerdict.Better, r.Verdict);
        Assert.Equal(10, r.Rows.First(x => x.Key == "ms").Delta);
        Assert.Equal(65, r.Rows.First(x => x.Key == "life").Delta);
        Assert.Equal(28, r.Resists[0].After);
        Assert.StartsWith("내 장비 대비: 교체 추천 — ", r.Line);

        // 반대로 끼고 있으면 별로
        var p2 = Offline(gearFile: GearFile());
        p2.RememberGear(Text("ko_rare_boots_advanced"));
        Assert.Equal(GearVerdict.Worse, p2.GearResultFor(p2.Parse(Text("ko_magic_boots")))!.Verdict);
    }

    [Fact]
    public void MissingSlotAndFileRoundTrip()
    {
        var file = GearFile();
        var p = Offline(gearFile: file);
        p.RememberGear(Text("ko_magic_boots"));
        // 장화만 기억 → 석궁은 "무기 기억 전"
        Assert.Equal("무기", p.GearResultFor(p.Parse(Text("ko_rare_crossbow")))?.Missing);
        // 다시 열어도 남아 있고(텍스트만), 지우면 파일도 없어진다
        var again = new MyGear(file);
        Assert.Equal(Text("ko_magic_boots"), again.Entries[GearSlot.Boots].Text);
        again.Clear();
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void ResistanceOverCapCountsZero()
    {
        // 지금 화염 저항 합계 90(상한 75 넘음): 장화 30 + 반지 60
        var gear = new Dictionary<GearSlot, ParsedItem>
        {
            [GearSlot.Boots] = Gear("Boots", ("#% to Fire Resistance", 30)), [GearSlot.Ring1] = Gear("Ring", ("#% to Fire Resistance", 60)),
        };
        // 화염 저항 대신 생명력 20 인 장화: 90 → 60, 상한 아래로 15 떨어짐 → -30점, 생명력 +20점
        var r = GearCompare.Compare(Gear("Boots", ("# to maximum Life", 20)), gear, Profile)!;
        Assert.Equal((90, 60), (r.Resists[0].Before, r.Resists[0].After));
        Assert.Equal(-10, r.Score, 0.001);
        Assert.Equal(GearVerdict.Similar, r.Verdict);
        // 넘친 저항 15 까지만 잃는 장화는 저항 점수 0
        var cand2 = Gear("Boots", ("#% to Fire Resistance", 15), ("# to maximum Life", 20));
        var r2 = GearCompare.Compare(cand2, gear, Profile)!;
        Assert.Equal(20, r2.Score, 0.001);
        Assert.Equal(GearVerdict.Better, r2.Verdict);
        // 장비 밖 저항 보정(-30)을 주면 같은 장화도 상한 아래로 떨어진다
        var r3 = GearCompare.Compare(cand2, gear, Profile, new Dictionary<string, double> { ["res.fire"] = -30 })!;
        Assert.True(r3.Score < r2.Score);
    }

    [Fact]
    public void RingsUseTwoSlotsAndReplaceOlder()
    {
        var g = new MyGear(null);
        var ring = Item("Ring", "Ruby Ring");
        var t0 = Epoch(1000);
        Assert.Equal(GearSlot.Ring1, g.Remember("a", ring, now: t0));
        Assert.Equal(GearSlot.Ring2, g.Remember("b", ring, now: t0.AddSeconds(1)));
        Assert.Equal(GearSlot.Ring1, g.Remember("a", ring, now: t0.AddSeconds(2))); // 같은 반지는 그대로
        Assert.Equal(GearSlot.Ring1, g.Remember("c", ring, now: t0.AddSeconds(3))); // 오래된 칸을 바꿈
        Assert.Equal("b", g.Entries[GearSlot.Ring2].Text);
    }

    /// <summary>2번 무기 칸: 고른 칸에 기억, 같은 텍스트면 묻지 않고 그 칸, 다른 무기면 칸을 묻는다</summary>
    [Fact]
    public void RememberWeaponIntoSecondSlot()
    {
        var file = GearFile();
        var p = Offline(gearFile: file);
        string set1 = Text("ko_rare_crossbow"), set2 = Text("en_crossbow_simple");
        Assert.NotNull(p.GearNeedsWeaponChoice(set1)); // 무기 칸이 비어 있어도 묻는다
        Assert.Equal(GearSlot.Weapon, p.RememberGear(set1, GearSlot.Weapon)?.Slot);
        Assert.NotNull(p.GearNeedsWeaponChoice(set2)); // 다른 무기는 칸을 묻는다
        Assert.Equal(GearSlot.Weapon2, p.RememberGear(set2, GearSlot.Weapon2)?.Slot);
        Assert.Equal(set1, p.MyGear.Entries[GearSlot.Weapon].Text); // 1번 무기는 그대로
        Assert.Null(p.GearNeedsWeaponChoice(set2)); // 같은 텍스트는 묻지 않음
        Assert.Equal(GearSlot.Weapon2, p.RememberGear(set2)?.Slot); // 같은 텍스트는 그 칸 그대로
        Assert.Null(p.GearNeedsWeaponChoice(Text("ko_magic_boots"))); // 무기가 아니면 묻지 않음
        // 다시 열어도 두 칸 다 남는다
        var again = new MyGear(file);
        Assert.Equal((set1, set2), (again.Entries[GearSlot.Weapon].Text, again.Entries[GearSlot.Weapon2].Text));
        // 무기 후보는 기억한 두 칸과 각각 비교한다(1번 먼저)
        var r = p.GearResultFor(p.Parse(Text("en_rare_bow_advanced")))!;
        Assert.Equal([GearSlot.Weapon, GearSlot.Weapon2], r.All.Select(x => x.Slot));
        Assert.All(r.All, x => Assert.NotNull(x.Verdict));
    }

    /// <summary>2번 무기 칸이 생기기 전 파일(무기 한 칸)도 그대로 읽히고, 2번 무기를 더해도 다른 칸은 남는다</summary>
    [Fact]
    public void OldGearFileWithoutWeapon2StillLoads()
    {
        var file = GearFile();
        string[] names = ["amulet", "belt", "body", "boots", "gloves", "helmet", "ring1", "ring2", "weapon"];
        File.WriteAllText(file, "{\n  \"slots\" : {\n" + string.Join(",\n", names.Select(n =>
            $"    \"{n}\" : {{\n      \"savedAt\" : \"2026-12-16T14:48:21Z\",\n      \"text\" : \"{n}-text\"\n    }}")) + "\n  },\n  \"version\" : 1\n}");
        var g = new MyGear(file);
        Assert.Equal(9, g.Entries.Count);
        Assert.Equal("weapon-text", g.Entries[GearSlot.Weapon].Text); // 예전 무기는 1번 무기
        Assert.DoesNotContain(GearSlot.Weapon2, g.Entries.Keys);
        var bow = Item("Crossbow", "Siege Crossbow");
        Assert.True(g.NeedsWeaponChoice("set2-text", bow));
        Assert.Equal(GearSlot.Weapon2, g.Remember("set2-text", bow, GearSlot.Weapon2));
        var again = new MyGear(file);
        Assert.Equal(10, again.Entries.Count);
        Assert.Equal("weapon-text", again.Entries[GearSlot.Weapon].Text);
        Assert.Equal("set2-text", again.Entries[GearSlot.Weapon2].Text);
        Assert.Equal(DateTime.Parse("2026-12-16T14:48:21Z", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal),
                     again.Entries[GearSlot.Ring2].SavedAt);
        // 칸을 고르지 않으면 1번 무기(같은 텍스트면 그 칸)
        Assert.Equal(GearSlot.Weapon2, g.Remember("set2-text", bow));
        Assert.Equal(GearSlot.Weapon, g.Remember("other-text", bow));
    }

    private static string Slot(string name, string at = "2026-12-16T14:48:21Z") => $"\"{name}\":{{\"savedAt\":\"{at}\",\"text\":\"{name}-text\"}}";
    private static string SlotFile(params string[] slots) => $"{{\"version\":1,\"slots\":{{{string.Join(",", slots)}}}}}";
    private static string FlaskFile(string gearFile) => gearFile.Replace("my-gear.json", "my-gear-flasks.json");
    private static int FileCount(string file) => Directory.GetFiles(Path.GetDirectoryName(file)!).Length;

    /// <summary>읽지 못한 장비 파일은 다음에 기억할 때 덮어쓰지 않고 이름을 바꿔 남긴다</summary>
    [Theory]
    [InlineData("""{"version":1,"slots":{"belt":{"savedAt":"2026-12-16T14:48:21Z","text":"belt-te""")]
    [InlineData("")]
    [InlineData("  \n")]
    [InlineData("{}")]
    [InlineData("""{"version":1,"slots":[]}""")]
    [InlineData("""{"version":1,"slots":{"belt":"belt-text"}}""")]
    [InlineData("""{"version":1,"slots":{"belt":{"text":"짝 없는 글자 \ud800"}}}""")]
    public void BrokenGearFileIsNotOverwritten(string broken)
    {
        var file = GearFile();
        File.WriteAllText(file, broken);
        var p = Offline(gearFile: file);
        p.RememberGear(Text("ko_magic_boots"));
        // 새로 기억한 것은 원래 이름의 파일에 있고, 어느 파일을 남겼는지 알린다
        Assert.Equal([GearSlot.Boots], new MyGear(file).Entries.Keys);
        var kept = Assert.Single(p.MyGear.ProblemFiles);
        Assert.Equal(broken, File.ReadAllText(kept));
        Assert.Matches(@"^my-gear\.broken-\d{4}-\d\d-\d\d-\d{6}\.json$", Path.GetFileName(kept));
        Assert.Equal($"읽지 못한 장비 파일을 남겨 둠: {Path.GetFileName(kept)}", p.MyGear.Problem);
        Assert.Equal(p.MyGear.Problem, p.GearSheet().Problem);
        // 한 번 남긴 뒤에는 더 만들지 않는다
        p.RememberGear(Text("ko_rare_boots_advanced"));
        Assert.Equal(2, FileCount(file));
    }

    /// <summary>깨진 글자가 든 파일도 남긴다. 메모장이 BOM 을 붙이거나 UTF-16 으로 저장한 파일은 멀쩡한 것으로 읽는다(윈도우에서 손으로 고친 경우)</summary>
    [Fact]
    public void FileEncodings()
    {
        var good = SlotFile(Slot("belt"), Slot("ring1")).Replace("belt-text", "허리띠").Replace(",", ",\r\n");
        foreach (var code in new System.Text.Encoding[] { new System.Text.UTF8Encoding(false), new System.Text.UTF8Encoding(true), System.Text.Encoding.Unicode, System.Text.Encoding.BigEndianUnicode })
        {
            var file = GearFile();
            File.WriteAllText(file, good, code);
            var g = new MyGear(file);
            Assert.Null(g.Problem);
            Assert.Equal("허리띠", g.Entries[GearSlot.Belt].Text);
            Assert.Equal(2, g.Entries.Count);
        }
        var bad = GearFile();
        byte[] bytes = [.. System.Text.Encoding.UTF8.GetBytes(good)];
        bytes[Array.IndexOf(bytes, (byte)0xED)] = 0xFF; // "허"의 첫 바이트
        File.WriteAllBytes(bad, bytes);
        var p = Offline(gearFile: bad);
        Assert.NotNull(p.MyGear.Problem);
        p.RememberGear(Text("ko_magic_boots"));
        Assert.Equal(bytes, File.ReadAllBytes(Assert.Single(p.MyGear.ProblemFiles)));
    }

    /// <summary>칸 하나만 잘못된 파일: 나머지 칸은 읽고, 쓰기 전에는 파일을 건드리지 않고, 쓸 때 원본을 남긴다. 플라스크 파일도 같다</summary>
    [Fact]
    public void OneBadSlotKeepsTheRest()
    {
        var file = GearFile();
        var flasks = FlaskFile(file);
        var gear = SlotFile(Slot("belt"), Slot("ring1"), "\"helmet\":{\"savedAt\":\"2026-12-16T14:48:21Z\"}");
        // 날짜만 없는 칸은 글이 있으니 읽은 것으로 친다
        var charms = SlotFile(Slot("charm1"), "\"charm2\":{\"text\":\"charm2-text\"}");
        File.WriteAllText(file, gear);
        File.WriteAllText(flasks, charms);
        var p = Offline(gearFile: file);
        Assert.Equal([GearSlot.Belt, GearSlot.Ring1, GearSlot.Charm1, GearSlot.Charm2], p.MyGear.Entries.Keys.Order());
        Assert.Equal(DateTime.UnixEpoch, p.MyGear.Entries[GearSlot.Charm2].SavedAt);
        Assert.Equal("장비 파일을 다 읽지 못함: my-gear.json — 다음에 기억할 때 이름을 바꿔 남김", p.MyGear.Problem);
        Assert.Equal(gear, File.ReadAllText(file)); // 읽기만 해서는 바뀌지 않음

        p.RememberGear(Text("ko_magic_boots"));
        Assert.Equal([GearSlot.Boots, GearSlot.Belt, GearSlot.Ring1, GearSlot.Charm1, GearSlot.Charm2], new MyGear(file).Entries.Keys.Order());
        Assert.Equal(gear, File.ReadAllText(p.MyGear.ProblemFiles[0]));
        Assert.Equal(charms, File.ReadAllText(flasks));

        // 플라스크 파일이 잘렸을 때도 장비 칸은 그대로고 원본이 남는다
        File.WriteAllText(flasks, charms[..60]);
        var q = Offline(gearFile: file);
        Assert.Equal([GearSlot.Boots, GearSlot.Belt, GearSlot.Ring1], q.MyGear.Entries.Keys.Order());
        q.RememberGear(Text("ko_life_flask_magic"));
        Assert.StartsWith("my-gear-flasks.broken-", Path.GetFileName(q.MyGear.ProblemFiles[0]));
        Assert.Equal(charms[..60], File.ReadAllText(q.MyGear.ProblemFiles[0]));
        Assert.Equal([GearSlot.Boots, GearSlot.Belt, GearSlot.Ring1, GearSlot.LifeFlask], new MyGear(file).Entries.Keys.Order());
    }

    /// <summary>지우기도 읽지 못한 파일은 남긴다. 파일을 옮기거나 쓸 수 없으면 읽지 못한 파일을 덮어쓰지 않고 알린다</summary>
    [Fact]
    public void UnreadableFileSurvivesClearAndReadOnlyFolder()
    {
        var file = GearFile();
        var dir = Path.GetDirectoryName(file)!;
        File.WriteAllText(file, "깨짐");
        Pricer p;
        using (Hold())
        {
            p = Offline(gearFile: file);
            p.RememberGear(Text("ko_magic_boots"));
        }
        Assert.Equal("깨짐", File.ReadAllText(file));
        Assert.True(p.MyGear.HasUnsaved);
        Assert.Contains("장비 파일에 쓰지 못함: my-gear.json", p.MyGear.Problem);
        // 다시 쓸 수 있게 되면 남기고 쓴다
        p.RememberGear(Text("ko_rare_boots_advanced"));
        Assert.False(p.MyGear.HasUnsaved);
        Assert.Single(new MyGear(file).Entries);

        File.WriteAllText(file, "또 깨짐");
        var q = new MyGear(file);
        q.Clear();
        Assert.False(File.Exists(file));
        Assert.Equal("또 깨짐", File.ReadAllText(q.ProblemFiles[0]));
        Assert.Equal(2, FileCount(file)); // 남긴 파일 둘은 이름이 겹치지 않음

        // 윈도우는 다른 프로그램이 파일을 쥔 것, 맥은 폴더에 쓸 수 없는 것으로 흉내 낸다
        IDisposable Hold()
        {
            if (OperatingSystem.IsWindows()) return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            return new Free(() => { if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); });
        }
    }
    private sealed class Free(Action run) : IDisposable { public void Dispose() => run(); }

    /// <summary>켤 때 못 읽은 파일을 앱을 켜 둔 채 되살리면: 바로 다시 읽고, 다음에 기억해도 되살린 칸이 남는다. 플라스크 파일도 같다</summary>
    [Fact]
    public void RestoredGearFileIsMergedNotOverwritten()
    {
        var file = GearFile();
        var flasks = FlaskFile(file);
        foreach (var f in new[] { file, flasks }) File.WriteAllText(f, """{"version":1,"slots":{"belt":{"te""");
        var p = Offline(gearFile: file);
        Assert.Equal("장비 파일을 다 읽지 못함: my-gear.json, my-gear-flasks.json — 다음에 기억할 때 이름을 바꿔 남김", p.MyGear.Problem);

        // 되살리면 기억하기 전에도 보이고 알림이 사라진다. 반지는 빈 칸인 줄 알고 1번을 덮지 않는다
        File.WriteAllText(file, SlotFile(Slot("belt"), Slot("boots"), Slot("ring1"), Slot("ring2", "2026-12-15T00:00:00Z"), Slot("relic9")));
        Assert.Equal([GearSlot.Boots, GearSlot.Belt, GearSlot.Ring1, GearSlot.Ring2], p.MyGear.Entries.Keys.Order());
        Assert.Equal("장비 파일을 다 읽지 못함: my-gear-flasks.json — 다음에 기억할 때 이름을 바꿔 남김", p.MyGear.Problem);
        Assert.Equal(GearSlot.Ring2, p.RememberGear(Text("en_ring_implicit_advanced"))?.Slot);
        p.RememberGear(Text("ko_rare_boots_advanced"));
        File.WriteAllText(flasks, SlotFile(Slot("charm1"), Slot("charm2"), Slot("lifeFlask")));
        Assert.Equal(GearSlot.Charm3, p.RememberGear(Text("ko_charm_unique"))?.Slot);
        Assert.Null(p.MyGear.Problem);
        Assert.Equal(2, FileCount(file)); // 멀쩡한 파일은 이름을 바꿔 남기지 않음
        var again = new MyGear(file).Entries;
        Assert.Equal([GearSlot.Boots, GearSlot.Belt, GearSlot.Ring1, GearSlot.Ring2, GearSlot.LifeFlask, .. GearSlots.Charms], again.Keys.Order());
        Assert.Equal("ring1-text", again[GearSlot.Ring1].Text);
        Assert.Equal(Text("ko_rare_boots_advanced"), again[GearSlot.Boots].Text);
        Assert.Contains("relic9-text", File.ReadAllText(file)); // 모르는 칸도 남음
    }

    /// <summary>파일에는 초까지만 적힌다. 같은 초면 파일 쪽(손으로 고친 글)이 남고, 파일이 더 오래된 것이면 앱이 기억한 것이 남는다</summary>
    [Theory]
    [InlineData("2026-12-16T14:48:20Z", false)]
    [InlineData("2026-12-16T14:48:21Z", true)]
    [InlineData("2026-12-16T14:48:22Z", true)]
    public void SameSecondKeepsTheFile(string inFile, bool fileWins)
    {
        var file = GearFile();
        var g = new MyGear(file);
        var boots = Offline().Parse(Text("ko_magic_boots"));
        g.Remember("앱이 기억한 글", boots, now: new DateTime(2026, 12, 16, 14, 48, 21, 700, DateTimeKind.Utc));
        File.WriteAllText(file, SlotFile(Slot("boots", inFile)));
        Assert.Equal(fileWins ? "boots-text" : "앱이 기억한 글", g.Entries[GearSlot.Boots].Text);
    }

    /// <summary>읽지 못한 파일의 이름을 바꾸지 못하면, 쓸 수는 있어도 덮어쓰지 않고 알린다. 남길 이름을 폴더가 차지한 것으로 흉내 낸다</summary>
    [Fact]
    public void UnreadableFileIsNotOverwrittenWhenItCannotBeRenamed()
    {
        var file = GearFile();
        var dir = Path.GetDirectoryName(file)!;
        File.WriteAllText(file, "깨짐");
        var names = Enumerable.Range(-1, 30).Select(s => Path.Combine(dir, $"my-gear.broken-{DateTime.Now.AddSeconds(s).ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture)}.json")).ToList();
        foreach (var n in names) Directory.CreateDirectory(n);
        var p = Offline(gearFile: file);
        p.RememberGear(Text("ko_magic_boots"));
        Assert.Equal("깨짐", File.ReadAllText(file));
        Assert.Contains("장비 파일에 쓰지 못함: my-gear.json", p.MyGear.Problem);
        Assert.Contains(GearSlot.Boots, p.MyGear.Entries.Keys); // 켜 있는 동안은 기억함
        // 이름을 바꿀 수 있게 되면 남기고 쓴다
        foreach (var n in names) Directory.Delete(n);
        p.RememberGear(Text("ko_rare_boots_advanced"));
        Assert.False(p.MyGear.HasUnsaved);
        Assert.Equal("깨짐", File.ReadAllText(Assert.Single(p.MyGear.ProblemFiles)));
    }

    /// <summary>깨진 파일을 남긴 뒤, 남긴 파일을 고쳐 제자리에 되돌려 놓아도 같다. 같은 칸이면 나중에 기억한 것이 남는다</summary>
    [Fact]
    public void KeptFilePutBackWhileRunning()
    {
        var file = GearFile();
        File.WriteAllText(file, "깨짐");
        var p = Offline(gearFile: file);
        p.RememberGear(Text("ko_magic_boots"));
        File.Delete(p.MyGear.ProblemFiles[0]);
        File.WriteAllText(file, SlotFile(Slot("belt"), Slot("boots")));
        Assert.Null(p.MyGear.Problem); // 남긴 파일이 없어졌으면 알리지 않음
        p.RememberGear(Text("ko_rare_crossbow"), GearSlot.Weapon);
        var again = new MyGear(file).Entries;
        Assert.Equal([GearSlot.Weapon, GearSlot.Boots, GearSlot.Belt], again.Keys.Order());
        Assert.Equal(("belt-text", Text("ko_magic_boots")), (again[GearSlot.Belt].Text, again[GearSlot.Boots].Text));
        // 지우면 되살린 파일도 지운다
        p.MyGear.Clear();
        Assert.Empty(p.MyGear.Entries);
        Assert.Equal(0, FileCount(file));
    }

    /// <summary>무기 비교: 기억한 무기 칸마다 한 줄(1번·2번 무기 대신). 저항은 그 칸의 무기 세트만 센다. 다른 부위는 그대로.</summary>
    [Fact]
    public void WeaponCompareShowsEachRememberedSlot()
    {
        ParsedItem set1 = Weapon(300), set2 = Weapon(100, ("#% to Fire Resistance", 40)), cand = Weapon(200);
        var boots = Gear("Boots", ("#% to Fire Resistance", 30));
        GearResult? Compare(ParsedItem c, Dictionary<GearSlot, ParsedItem> gear) => GearCompare.Compare(c, gear, Profile);

        // 1번만 기억: 1번 무기와 한 줄
        var one = Compare(cand, new() { [GearSlot.Weapon] = set1 })!;
        Assert.Equal([GearSlot.Weapon], one.All.Select(r => r.Slot));
        Assert.Equal(GearVerdict.Worse, one.Verdict);
        Assert.StartsWith("내 장비 대비 (1번 무기 대신): 별로 — 무기 DPS ", one.Line);
        // 2번만 기억: 2번 무기와 비교(무기 DPS 비중도 2번 칸에 적용)
        var two = Compare(cand, new() { [GearSlot.Weapon2] = set2 })!;
        Assert.Equal([GearSlot.Weapon2], two.All.Select(r => r.Slot));
        Assert.Equal(100, two.Rows.First(r => r.Key == "dps").Delta);
        Assert.StartsWith("내 장비 대비 (2번 무기 대신): 교체 추천", two.Line);

        // 둘 다 기억: 두 줄(1번 → 2번)
        Dictionary<GearSlot, ParsedItem> gear = new() { [GearSlot.Weapon] = set1, [GearSlot.Weapon2] = set2, [GearSlot.Boots] = boots };
        var both = Compare(cand, gear)!.All.ToList();
        Assert.Equal([GearSlot.Weapon, GearSlot.Weapon2], both.Select(r => r.Slot));
        Assert.Equal([GearVerdict.Worse, GearVerdict.Better], both.Select(r => r.Verdict!.Value));
        Assert.StartsWith("내 장비 대비 (1번 무기 대신): 별로", both[0].Line);
        Assert.StartsWith("내 장비 대비 (2번 무기 대신): 교체 추천", both[1].Line);
        // 저항: 1번과 비교할 땐 1번 세트(장화 30), 2번과 비교할 땐 2번 세트(장화 30 + 2번 무기 40)
        Assert.Equal(30, both[0].Resists[0].Before);
        Assert.Equal((70, 30), (both[1].Resists[0].Before, both[1].Resists[0].After));
        Assert.Equal(Math.Log(2) * 400 - 80, both[1].Score, 0.001);

        // 다른 부위: 한 줄 그대로, 2번 무기 저항은 세지 않음
        var b = Compare(Gear("Boots", ("# to maximum Life", 20)), gear)!;
        Assert.Empty(b.Also);
        Assert.Equal(GearSlot.Boots, b.Slot);
        Assert.Equal(30, b.Resists[0].Before);
        Assert.StartsWith("내 장비 대비: ", b.Line);
        // 무기를 하나도 기억하지 않았으면 "무기 기억 전"
        Assert.Equal("무기", Compare(cand, new() { [GearSlot.Boots] = boots })?.Missing);
    }

    /// <summary>경계는 Wilson 하한(한쪽 95%) ≥ 95%, 20개 이상, 경계 바로 아래 10개도 95% 이상</summary>
    [Fact]
    public void TrashBoundaryNeedsWilsonLowerAndCleanTail()
    {
        static IEnumerable<(double, double)> Run(int n, Func<int, double> pred, Func<int, double> price) =>
            Enumerable.Range(0, n).Select(i => (pred(i), price(i)));
        static FairModel.TrashBoundary? One(IEnumerable<(double, double)> oof, double intercept) =>
            FairTrainer.TrashBoundaries(oof, intercept, 100).FirstOrDefault(b => b.Exalted == 1);

        Assert.Equal(20 / (20 + 1.645 * 1.645), FairTrainer.WilsonLower(20, 20), 1e-9);
        // 싼 표본 10개뿐이면 경계 없음
        Assert.Empty(FairTrainer.TrashBoundaries(Run(10, i => i * 0.1, _ => 0.005).Concat(Run(20, i => 2 + i * 0.1, _ => 0.5)), 1, 100));
        // 싼 표본 60개 연속 → 경계 60번째(Wilson 하한 60/62.7 ≈ 95.7%)
        var one = One(Run(60, i => i * 0.01, _ => 0.005).Concat(Run(20, i => 2 + i * 0.1, _ => 0.5)), 1)!;
        Assert.Equal((60, 1), (one.Count, one.Precision));
        Assert.Equal(0.59 - 1, one.Score, 1e-9);
        Assert.True(one.Lower >= 0.95);
        // 싼 90개 뒤 10개가 반만 싸면 90번째에서 멈춘다
        var m = One(Run(90, i => i * 0.01, _ => 0.005).Concat(Run(10, i => 1 + i * 0.01, i => i % 2 == 0 ? 0.5 : 0.005))
                        .Concat(Run(10, i => 2 + i * 0.1, _ => 0.5)), 0)!;
        Assert.Equal(90, m.Count);
        Assert.Equal(0.89, m.Score, 1e-9);
    }

    private static readonly FairModel.LiveCheck Passed = new(0.8, 1.0, 20, DateTime.UtcNow);

    private static FairModel RingModel(FairModel.LiveCheck? live = null, IReadOnlyList<FairModel.TrashBoundary>? trash = null) =>
        new("accessory.ring", "L", DateTime.UtcNow, 100, [new("# to maximum Life", 100, 1, 0.3)], [], [], 0, 0, 0.5, 0.8, 30, false,
            trash ?? [new(1, 0.5, 1, 60, 0.957), new(5, 0.8, 0.99, 80, 0.95)], live);

    /// <summary>반지 비중을 앱 비중 파일에 두고, check 가 있으면 같은 비중으로 실시간 검증 파일에도 기록한 Pricer</summary>
    private static Pricer RingPricer(FairModel.LiveCheck? check, IReadOnlyList<FairModel.TrashBoundary>? trash = null)
    {
        var p = Offline(new PricerConfig { League = "L" }, fairFile: Path.Combine(TempDir(), "fair-weights.json"));
        var m = RingModel(trash: trash);
        p.Fair.Adopt(m);
        if (check != null) Assert.True(p.Fair.RecordLive("accessory.ring", "L", check, m));
        return p;
    }

    /// <param name="advanced">고급 복사로 받은 템(티어를 앎). 일반 복사 희귀템은 빠른 버림을 하지 않는다</param>
    private static ParsedItem Ring(double life, Rarity rarity = Rarity.Rare, int? tier = null, bool advanced = true) =>
        Item("Ring", "Ruby Ring", [Mod("# to maximum Life", life, tier)], rarity, advanced);

    private static PriceQuote? Quick(Pricer p, ParsedItem item) => p.QuickTrash(item, p.Config, null);

    [Fact]
    public void QuickTrashSkipsTradeOnlyBelowBoundary()
    {
        var p = RingPricer(Passed);
        // 기준 1엑잘: 점수 0.2 ≤ 0.5 → 학습 판단으로 버림(5엑잘 경계는 기준보다 커서 쓰지 않음)
        var q = Quick(p, Ring(20))!;
        Assert.Equal((QuoteSource.Learned, Verdict.Trash), (q.Source, q.Verdict));
        Assert.Equal("1 엑잘 이하로 보임", q.Headline);
        Assert.Equal("학습 판단(경계 아래 표본 60개 중 100%가 1엑잘 이하) — 거래소 조회 안 함 · 상세는 실시간", q.Note);
        // 점수 0.7 은 1엑잘 경계 위 → 평소처럼 조회(null)
        Assert.Null(Quick(p, Ring(70)));
        // 리그가 바뀌면 바로 버린다(앱 비중과 검증 파일의 비중 모두)
        Assert.Null(p.Fair.Model("accessory.ring", "Other"));
        Assert.Null(p.Fair.Model("accessory.ring", "L"));
        Assert.Empty(p.Fair.LiveChecks());
    }

    /// <summary>실시간 검증을 통과하지 않은 종류는 빠른 버림을 하지 않고 조회한다. 예전 규칙 경계(Lower 없음)도 쓰지 않는다.</summary>
    [Fact]
    public void QuickTrashOnlyAfterLiveCheckPassed()
    {
        Assert.Null(Quick(RingPricer(null), Ring(20))); // 실시간 검증 전
        Assert.Null(Quick(RingPricer(new(1.2, 1.0, 20, DateTime.UtcNow)), Ring(20))); // 실시간 검증에서 짐
        Assert.Null(Quick(RingPricer(Passed, [new(1, 0.5, 0.97, 12)]), Ring(20))); // 예전 규칙으로 만든 경계
        // 비중 파일 안에 붙어 있는 검증은 인정하지 않는다
        var p = RingPricer(null);
        p.Fair.Adopt(RingModel(Passed));
        Assert.Null(Quick(p, Ring(20)));
        Assert.Null(p.Fair.Model("accessory.ring", "L")?.Live);
    }

    /// <summary>마법 템은 학습 표본(희귀)과 달라 늘 조회한다</summary>
    [Fact]
    public void QuickTrashRareOnly()
    {
        var p = RingPricer(Passed);
        Assert.Null(Quick(p, Ring(20, Rarity.Magic)));
        Assert.NotNull(Quick(p, Ring(20)));
    }

    /// <summary>과소평가 방지: 핵심 옵션이 높은 티어로 붙은 템은 학습 판단으로 버리지 않고 조회한다</summary>
    [Fact]
    public void QuickTrashSkipsHighTierKeyOptions()
    {
        var p = RingPricer(Passed);
        Assert.Null(Quick(p, Ring(20, tier: 1)));
        Assert.NotNull(Quick(p, Ring(20, tier: 6)));
    }

    /// <summary>일반 복사(티어 모름) 희귀템은 학습 판단으로 버리지 않고 조회한다(과소평가 방지)</summary>
    [Fact]
    public void QuickTrashSkipsSimpleCopy()
    {
        var p = RingPricer(Passed);
        Assert.Null(Quick(p, Ring(20, advanced: false)));
        Assert.Equal(Verdict.Trash, Quick(p, Ring(20))?.Verdict);
    }

    /// <summary>빠른 버림으로 끝난 조회도 학습 순서(많이 본 종류 먼저)에 센다</summary>
    [Fact]
    public void QuickTrashCountsLookup()
    {
        var p = RingPricer(Passed);
        int next = FairLearner.BuildPriority.Length;
        Assert.NotEqual("accessory.ring", p.Fair.PriorityOrder()[next]);
        Quick(p, Ring(20));
        Assert.Equal("accessory.ring", p.Fair.PriorityOrder()[next]);
    }

    /// <summary>실시간 검증은 7일 지나면 버린다 → 앱 비중으로 돌아가 꺼진다</summary>
    [Fact]
    public void LiveCheckExpires()
    {
        var now = DateTime.UtcNow;
        Assert.True(RingPricer(Passed with { CheckedAt = now.AddDays(-6) }).Fair.Model("accessory.ring", "L", now)?.Usable);
        var m = RingPricer(Passed with { CheckedAt = now.AddDays(-8) }).Fair.Model("accessory.ring", "L", now);
        Assert.NotNull(m); // 비중은 남고
        Assert.Null(m.Live); // 검증만 버린다
        Assert.False(m.Usable);
    }

    private static PriceQuote Quote(int? total = null, DateTime? at = null) =>
        new() { Source = QuoteSource.Trade, Divine = 0.01, ExaltedPerDivine = 100, Verdict = Verdict.Trash, Total = total, FetchedAt = at ?? DateTime.UtcNow };

    /// <summary>캐시 문구는 받아 온 지 몇 분인지(싼 템은 60분까지 캐시)</summary>
    [Fact]
    public void CacheLabelShowsAge()
    {
        var now = DateTime.UtcNow;
        var q = Quote(at: now.AddMinutes(-42));
        Assert.Null(q.CacheLabel(now));
        q.FromCache = true;
        Assert.Equal("캐시(42분 전)", q.CacheLabel(now));
        Assert.Equal("캐시(1분 안)", q.CacheLabel(q.FetchedAt.AddSeconds(30)));
    }

    /// <summary>거래소 대기 중에도 내 장비 비교(로컬)는 나온다. 거래소 기록은 남지 않는다.</summary>
    [Fact]
    public void WaitingStillShowsGear()
    {
        var p = Offline(gearFile: GearFile());
        p.RememberGear(Text("ko_magic_boots"));
        var cand = p.Parse(Text("ko_rare_boots_advanced"));
        var now = DateTime.UtcNow;
        var w = p.Waiting(PriceError.RateLimited(120), cand, now)!.Value;
        Assert.Equal(now.AddSeconds(120), w.Until);
        Assert.Equal(GearVerdict.Better, w.Gear?.Verdict);
        Assert.Null(p.Waiting(PriceError.NotAnItem(), cand)); // 대기 오류가 아니면 null
        Assert.Null(p.Waiting(PriceError.RateLimited(5), null)!.Value.Gear);
        Assert.Null(p.Limiter.HeardAt); // 거래소를 부르지 않음
    }

    /// <summary>조건을 푸는 두 번째 검색도 요청마다 pace(1/3 규칙)를 거친다</summary>
    [Fact]
    public async Task PacedQuoteWaitsBeforeRelaxedSearch()
    {
        var plan = QueryBuilder.Plan(Parse("ko_rare_boots_advanced"));
        Assert.NotNull(plan.Relaxed());
        List<string> paced = [];
        List<SearchPlan> asked = [];
        Task Pace(string k) { paced.Add(k); return Task.CompletedTask; }
        await Pricer.PacedQuote(plan, Pace, p => { asked.Add(p); return Task.FromResult(Quote(asked.Count == 1 ? 0 : 5)); });
        Assert.Equal(["search", "fetch", "search", "fetch"], paced);
        Assert.Equal(2, asked.Count);
        Assert.Equal(plan.Relaxed(), asked[^1]);
        // 첫 검색에 매물이 있으면 한 번만
        paced.Clear();
        await Pricer.PacedQuote(plan, Pace, _ => Task.FromResult(Quote(3)));
        Assert.Equal(["search", "fetch"], paced);
    }

    [Fact]
    public void FairShownOnlyAfterLiveCheck()
    {
        var m = new FairModel("armour.gloves", "L", DateTime.UtcNow, 100, [], [], [], 0, 0, 0.5, 1.5, 40, true);
        var now = DateTime.UtcNow;
        Assert.False(m.Usable); // 표본 안 검증만으로는 켜지 않는다
        Assert.False((m with { Live = new(1.2, 1.0, 20, now) }).Usable); // 실시간에서 지면 끔
        Assert.True((m with { Live = new(0.9, 1.0, 20, now) }).Usable);
        Assert.False((m with { Live = new(0.9, 1.0, 5, now) }).Usable); // 실시간 비교가 10개 미만이면 끔
    }

    private static FairModel BootsModel(DateTime fittedAt, double weight) =>
        new("armour.boots", "L", fittedAt, 100, [new("# to maximum Life", 100, weight, 0.3)], [], [], 0, 0, 0.5, 1.5, 40, true);

    [Fact]
    public void LiveCheckFileSurvivesWeightsRewrite()
    {
        var l = new FairLearner(Path.Combine(TempDir(), "fair-weights.json"));
        var now = DateTime.UtcNow;
        var check = new FairModel.LiveCheck(0.8, 1.0, 20, now);
        l.Adopt(BootsModel(now, 1)); // 앱이 비중 파일을 다시 쓴 상황(검증 정보 없음)
        Assert.Null(l.Model("armour.boots", "L")?.Live);
        l.RecordLive("armour.boots", "L", check, BootsModel(now, 2));
        l.Adopt(BootsModel(now, 1)); // 다시 써도 검증 파일은 그대로
        var got = l.Model("armour.boots", "L")!;
        Assert.True(got.Usable);
        Assert.Equal(2, got.Features[0].Weight); // 검증한 비중을 쓴다
        // 다른 리그 검증은 쓰지 않는다
        l.RecordLive("armour.boots", "Other", check, BootsModel(now, 2));
        Assert.Null(l.Model("armour.boots", "L")?.Live);
    }

    /// <summary>앱(다른 리그 항목 정리)과 CLI(검증 기록)가 같은 fair-live.json 을 동시에 고쳐 써도 기록이 사라지지 않는다</summary>
    [Fact]
    public async Task LiveFileConcurrentWritersKeepEveryEntry()
    {
        var dir = TempDir();
        var weights = Path.Combine(dir, "fair-weights.json");
        FairLearner cli = new(weights), app = new(weights);
        var m = RingModel();
        const int n = 150;
        int refused = 0;
        await Task.WhenAll(
            Task.Run(() => { for (int i = 0; i < n; i++) if (!cli.RecordLive($"c{i}", "L", Passed, m)) refused++; }),
            Task.Run(() =>
            {
                for (int i = 0; i < n; i++)
                {
                    app.RecordLive($"o{i}", "Other", Passed, m);
                    app.Model("armour.boots", "L"); // 다른 리그 항목 정리
                }
                app.Model("armour.boots", "L");
            }));
        var all = FairLearner.ReadLive(Path.Combine(dir, "fair-live.json"));
        // 잠금을 못 잡아 쓰지 않은 것은 false 로 알려 준다. 썼다고 한 것은 하나도 사라지지 않아야 한다
        Assert.Equal(n - refused, all.Keys.Count(k => k.StartsWith('c')));
        Assert.True(refused < n / 10, $"잠금 실패가 너무 많음: {refused}");
    }

    /// <summary>다른 쪽이 잠금을 쥐고 멈춰도 오래 기다리지 않고 쓰지 않고 넘어간다. 못 쓰면 false.</summary>
    [Fact]
    public void LiveLockGivesUpQuicklyAndReportsFailure()
    {
        var dir = TempDir();
        var live = Path.Combine(dir, "fair-live.json");
        var l = new FairLearner(Path.Combine(dir, "fair-weights.json"));
        var m = RingModel();
        Assert.True(l.RecordLive("accessory.ring", "L", Passed, m));
        // 다른 프로세스가 잠금을 쥔 채 멈춘 상황
        using (new FileStream(Path.Combine(dir, "fair-live.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var t = System.Diagnostics.Stopwatch.StartNew();
            Assert.False(l.RecordLive("armour.boots", "L", Passed, m)); // 잠금을 못 잡으면 실패를 알린다
            Assert.True(t.Elapsed.TotalSeconds < 1, "오래 기다리지 않는다");
            Assert.DoesNotContain("armour.boots", FairLearner.ReadLive(live).Keys);
            // 앱 조회(리그가 바뀌어 다른 리그 항목을 지우려는 경로)도 멈추지 않고, 잠금을 못 잡았으니 지우지 않는다
            t.Restart();
            l.Model("accessory.ring", "Other");
            Assert.True(t.Elapsed.TotalSeconds < 1);
            Assert.Contains("accessory.ring", FairLearner.ReadLive(live).Keys);
        }
        // 풀리면 쓴다
        Assert.True(l.RecordLive("armour.boots", "L", Passed, m));
        Assert.Contains("armour.boots", FairLearner.ReadLive(live).Keys);
        // 검증 파일 위치가 없으면 실패
        Assert.False(new FairLearner(null).RecordLive("accessory.ring", "L", Passed, m));
    }

    /// <summary>검증 결과는 검증한 비중으로만 켠다(앱 메모리의 다른 비중에 붙이지 않음)</summary>
    [Fact]
    public void LiveCheckUsesOnlyVerifiedWeights()
    {
        var dir = TempDir();
        var l = new FairLearner(Path.Combine(dir, "fair-weights.json"));
        var now = DateTime.UtcNow;
        // 앱 메모리에는 예전 비중(실시간에서 졌던 것)
        l.Adopt(BootsModel(now.AddHours(-2), 1));
        // 예전 형식 검증(비중 없음)은 쓰지 않는다
        File.WriteAllText(Path.Combine(dir, "fair-live.json"),
            """{"armour.boots":{"league":"L","check":{"fairError":0.8,"baselineError":1.0,"evaluated":20,"checkedAt":"NOW"}}}"""
                .Replace("NOW", now.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)));
        var got = l.Model("armour.boots", "L", now)!;
        Assert.Null(got.Live); // 어느 비중을 검증했는지 모르는 결과
        Assert.False(got.Usable);
        // 검증한 비중과 함께 기록하면 그 비중으로 켠다
        l.RecordLive("armour.boots", "L", new(0.8, 1.0, 20, now), BootsModel(now, 3));
        got = l.Model("armour.boots", "L", now.AddSeconds(60))!;
        Assert.True(got.Usable);
        Assert.Equal(3, got.Features[0].Weight);
        // 앱이 다시 배워도 7일 동안은 검증한 비중을 쓰고, 지나면 새 비중으로 돌아가 꺼진다
        l.Adopt(BootsModel(now.AddDays(3), 5));
        Assert.Equal(3, l.Model("armour.boots", "L", now.AddDays(4))!.Features[0].Weight);
        got = l.Model("armour.boots", "L", now.AddDays(8))!;
        Assert.Equal(5, got.Features[0].Weight);
        Assert.Null(got.Live);
    }

    [Fact]
    public void SaleAdvice()
    {
        var ls = Enumerable.Range(1, 6).Select(i => new Listing($"l{i}", i, "divine", null, "s", null, false, [], null)).ToList();
        var q = new PriceQuote
        {
            Source = QuoteSource.Trade, Divine = 3, MinDivine = 1, ExaltedPerDivine = 100, Verdict = Verdict.Valuable, Listings = ls,
            ListingDivine = ls.ToDictionary(l => l.Id, l => l.Amount), Total = 6,
        };
        Assert.Equal(new PriceCore.SaleAdvice(2, 3, false), PriceCore.SaleAdvice.Make(q));
        q.Fair = FairStatus.Ready(new(4, 1.5, 5, Confidence.Medium, "", [], 6, 100, DateTime.UtcNow, 0.1));
        Assert.Equal(new PriceCore.SaleAdvice(1.5, 4, true), PriceCore.SaleAdvice.Make(q));
    }
}
