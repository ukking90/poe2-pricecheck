using System.Text;
using static PriceCore.Tests.Fixture;

namespace PriceCore.Tests;

/// <summary>디바인 노래: 노래 찾는 순서, 게임 폴더 알아보기, 세팅하기·빼기, 필터 줄. 노래 대신 직접 만든 소리 없는 mp3 를 쓴다</summary>
public class DivineSongTests
{
    private static readonly DateTime At = new(2026, 12, 30, 1, 2, 3);
    private const string Song = DivineSong.FileName, Line = FilterText.SoundLine, Mark = FilterText.Mark;

    /// <summary>소리 없는 mp3(MPEG1 Layer3 128kbps 44.1kHz). seed 가 다르면 내용이 다르다</summary>
    private static byte[] Silence(byte seed = 0)
    {
        var data = new byte[417 * 10];
        for (int i = 0; i < data.Length; i += 417) new byte[] { 0xFF, 0xFB, 0x90, 0x00 }.CopyTo(data, i);
        data[^1] = seed;
        return data;
    }
    private static string Put(string folder, string name, byte[] data) { Directory.CreateDirectory(folder); var p = Path.Combine(folder, name); File.WriteAllBytes(p, data); return p; }
    private static string Put(string folder, string name, string text) => Put(folder, name, Encoding.UTF8.GetBytes(text));
    private static (string Folder, string Song) Game() { var t = TempDir(); return (Directory.CreateDirectory(Path.Combine(t, "game")).FullName, Put(t, "골라 둔 노래.mp3", Silence(1))); }
    private static string[] Names(string folder) => [.. Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)];
    private static string Insert(string text) => Encoding.UTF8.GetString(Insert(Encoding.UTF8.GetBytes(text)));
    private static byte[] Insert(byte[] data) { var t = new FilterText(data); t.Insert(); return t.ToBytes(); }
    private static byte[] Remove(byte[] data) { var t = new FilterText(data); t.Remove(); return t.ToBytes(); }

    // 노래 찾기

    [Fact]
    public void PickedThenAppFolderThenDownloads()
    {
        string t = TempDir(), app = Path.Combine(t, "app"), down = Path.Combine(t, "down"), picked = Put(t, "내 노래.mp3", Silence());
        Assert.Equal(new(null, false), DivineSong.Find("", app, down));
        Assert.Equal(new(null, false), DivineSong.Find("", app, null)); // 다운로드 폴더를 모를 때
        var d = Put(down, Song, Silence());
        Assert.Equal(d, DivineSong.Find("", app, down).Usable);
        var a = Put(app, Song, Silence());
        Assert.Equal(a, DivineSong.Find("", app, down).Usable);
        Assert.Equal(picked, DivineSong.Find(picked, app, down).Usable);
        File.Delete(picked);
        var gone = DivineSong.Find(picked, app, down); // 고른 것이 없어지면 기본 노래로 바꾸지 않는다
        Assert.Equal((picked, true, null), (gone.Path, gone.Missing, gone.Usable));
    }

    [Fact]
    public void FindsGameFolderFromDocumentsOrPicked()
    {
        string docs = TempDir(), game = Path.Combine(docs, "My Games", "Path of Exile 2");
        Assert.Null(DivineSong.GameFolder(docs));
        Assert.Null(DivineSong.GameFolder(null));
        Assert.Null(DivineSong.GameFolder(""));
        Directory.CreateDirectory(game);
        foreach (var near in new[] { docs, Path.Combine(docs, "My Games"), game }) Assert.Equal(game, DivineSong.GameFolder(near));
        // 게임을 깐 폴더는 이름이 같아도 아니다. 설정 파일이 있으면 다른 자리라도 맞다
        var installed = Directory.CreateDirectory(Path.Combine(docs, "Games", "Path of Exile 2")).FullName;
        Assert.Null(DivineSong.GameFolder(installed));
        Put(installed, "poe2_production_Config.ini", "");
        Assert.Equal(installed, DivineSong.GameFolder(installed));
    }

    // 세팅하기 · 빼기

    [Fact]
    public void SetCopiesAndUnsetRemovesOnlyOurs()
    {
        var (game, song) = Game();
        Assert.Equal(DivineSong.State.None, DivineSong.Installed(game, song));
        var (copied, report) = DivineSong.Set(song, game, [], null, At);
        Assert.Equal(["노래를 넣었어요.", DivineSong.ApplyNote], report);
        Assert.Equal(File.ReadAllBytes(song), File.ReadAllBytes(Path.Combine(game, Song)));
        Assert.Equal([Song], Names(game));
        Assert.Equal(DivineSong.State.Same, DivineSong.Installed(game, song));
        Assert.Equal(DivineSong.State.Different, DivineSong.Installed(game, null));
        (var again, report) = DivineSong.Set(song, game, [], copied, At);
        Assert.Equal((copied, "노래는 이미 들어 있어요."), (again, report[0]));
        (copied, report) = DivineSong.Unset(game, copied, At);
        Assert.Null(copied);
        Assert.Equal(["노래를 뺐어요. 뺀 노래는 divine-power.removed-2026-12-30-010203.mp3 로 남겼어요.", DivineSong.ApplyNote], report);
        Assert.Equal(["divine-power.removed-2026-12-30-010203.mp3"], Names(game)); // 고른 원본이 이미 없으면 마지막 한 벌이다
        Assert.Equal(File.ReadAllBytes(song), File.ReadAllBytes(Path.Combine(game, Names(game)[0])));
        Assert.Equal(["앱이 넣은 것이 없어요."], DivineSong.Unset(game, null, At).Report);
        Assert.True(File.Exists(song));
        (copied, _) = DivineSong.Set(song, game, [], null, At);
        DivineSong.Unset(game, copied, At); // 같은 초에 또 빼도 앞에 뺀 것을 덮지 않는다
        Assert.Equal(["divine-power.removed-2026-12-30-010203-2.mp3", "divine-power.removed-2026-12-30-010203.mp3"], Names(game));
    }

    /// <summary>다른 내용이 있으면 백업하고, 앱이 여러 번 바꿔도 [빼기]는 맨 처음 것으로 되돌린다</summary>
    [Fact]
    public void BacksUpAndRestoresTheUsersOwn()
    {
        var (game, song) = Game();
        var dest = Put(game, Song, Silence(9));
        var other = Put(TempDir(), "b.mp3", Silence(2));
        Assert.Equal(DivineSong.State.Different, DivineSong.Installed(game, song)); // 길이가 같고 내용만 다름
        var (copied, report) = DivineSong.Set(song, game, [], null, At);
        Assert.Equal("노래를 바꿨어요. 전에 있던 노래는 divine-power.before-2026-12-30-010203.mp3 로 남겼어요.", report[0]);
        (copied, report) = DivineSong.Set(other, game, [], copied, At);
        Assert.Contains("divine-power.before-2026-12-30-010203-2.mp3", report[0]); // 같은 초에 또 해도 앞 백업을 덮지 않는다
        Assert.Equal(Silence(2), File.ReadAllBytes(dest));
        (copied, report) = DivineSong.Unset(game, copied, At);
        Assert.Equal("노래를 빼고, 전에 있던 노래로 되돌렸어요. 뺀 노래는 divine-power.removed-2026-12-30-010203.mp3 로 남겼어요.", report[0]);
        Assert.Null(copied);
        Assert.Equal(Silence(9), File.ReadAllBytes(dest));
        Assert.Equal(Silence(2), File.ReadAllBytes(Path.Combine(game, "divine-power.removed-2026-12-30-010203.mp3")));
        Assert.Equal(4, Names(game).Length); // 백업은 저절로 지우지 않는다
    }

    /// <summary>백업이 없는 것과 읽지 못한 것은 다르다. 읽지 못하면 빼지도 않고 기록을 남겨, 나중에 다시 누르면 되돌아온다</summary>
    [Fact]
    public void MissingBackupIsNotUnreadableBackup()
    {
        var (game, song) = Game();
        var dest = Put(game, Song, Silence(9));
        var (copied, _) = DivineSong.Set(song, game, [], null, At);
        var backup = Path.Combine(game, copied!.Backup!);
        IReadOnlyList<string> report;
        using (Unreadable(backup))
        {
            (var kept, report) = DivineSong.Unset(game, copied, At);
            Assert.Equal(copied, kept);
            Assert.Equal([$"전에 있던 노래의 백업({copied.Backup})을 읽지 못해, 노래를 빼지 않고 두었어요."], report);
            Assert.Equal(File.ReadAllBytes(song), File.ReadAllBytes(dest));
            Assert.Equal(2, Names(game).Length);
        }
        DivineSong.Unset(game, copied, At);
        Assert.Equal(Silence(9), File.ReadAllBytes(dest));

        (copied, _) = DivineSong.Set(song, game, [], null, At);
        File.Delete(Path.Combine(game, copied!.Backup!));
        (var none, report) = DivineSong.Unset(game, copied, At);
        Assert.Null(none);
        Assert.StartsWith($"노래를 뺐어요. 전에 있던 노래의 백업({copied.Backup})이 없어 되돌리지는 못했어요. 뺀 노래는 divine-power.removed-", report[0]);
        Assert.False(File.Exists(dest));
    }

    /// <summary>잠시 읽지 못하는 파일: 윈도우에서는 혼자 쥐고, 맥에서는 읽기 권한을 뺀다</summary>
    private static IDisposable Unreadable(string path)
    {
        if (OperatingSystem.IsWindows()) return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        File.SetUnixFileMode(path, UnixFileMode.None);
        return new Readable(path);
    }
    private sealed class Readable(string path) : IDisposable { public void Dispose() { if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); } }

    /// <summary>링크이면 고치지 않는다: 폴더 밖 원본도 링크도 그대로다. 가리키는 파일이 없는 링크도 같다</summary>
    [Fact]
    public void LinksAreLeftAlone()
    {
        var (game, song) = Game();
        const string rule = "Show\nPlayAlertSound 6 300\n";
        string outside = TempDir(), mine = Put(outside, "아끼는 노래.mp3", Silence(9)), online = Put(outside, "online.filter", rule), dest = Path.Combine(game, Song), linked = Path.Combine(game, "링크.filter");
        File.CreateSymbolicLink(dest, mine);
        File.CreateSymbolicLink(linked, online);
        var plain = Put(game, "a.filter", rule);
        var e = Assert.Throws<DivineSong.Failure>(() => DivineSong.Set(song, game, [linked, plain], null, At));
        Assert.Equal("게임 폴더의 divine-power.mp3 가 다른 파일을 가리키는 링크라서 고치지 않았어요", e.Message);
        Assert.Equal(3, Names(game).Length); // 백업도 만들지 않는다
        Assert.Equal(rule, File.ReadAllText(plain));

        Assert.Equal(["노래는 이미 들어 있어요.", "a.filter: 1곳에 넣었어요"], DivineSong.Set(mine, game, [plain], null, At).Report.SkipLast(1)); // 내용이 같으면 링크여도 필터는 한다
        var record = new DivineSong.Copied(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Silence(9))), null);
        var (copied, report) = DivineSong.Unset(game, record, At);
        Assert.Equal((record, "게임 폴더의 노래는 링크라서 고치지 않았어요."), (copied, report[0])); // 노래와 기록은 두고 필터의 줄은 뺀다
        Assert.Equal(["a.filter: 1곳에서 뺐어요", DivineSong.ApplyNote], report.Skip(1));
        Assert.Equal(rule, File.ReadAllText(plain));
        Assert.Equal(Silence(9), File.ReadAllBytes(mine));
        Assert.Equal(mine, new FileInfo(dest).LinkTarget);

        File.Delete(mine);
        Assert.Throws<DivineSong.Failure>(() => DivineSong.Set(song, game, [], null, At));
        Assert.Equal(mine, new FileInfo(dest).LinkTarget);
        Assert.False(File.Exists(mine));

        File.Delete(dest);
        (_, report) = DivineSong.Set(song, game, [linked, plain], null, At);
        Assert.Equal(["링크.filter: 링크라서 고치지 않았어요", "a.filter: 1곳에 넣었어요"], report.Skip(1).SkipLast(1));
        File.WriteAllBytes(online, Insert(File.ReadAllBytes(online))); // 표시가 들어 있는 원본도 [빼기]가 건드리지 않는다
        (_, report) = DivineSong.Unset(game, null, At);
        Assert.Contains("링크.filter: 링크라서 고치지 않았어요", report);
        Assert.Contains(Mark, File.ReadAllText(online));
        Assert.Equal(online, new FileInfo(linked).LinkTarget);
    }

    /// <summary>읽고 쓰는 사이에 다른 프로그램이 저장했으면 그 내용을 지키고 알린다</summary>
    [Fact]
    public void FilterSavedMeanwhileIsKept()
    {
        var (game, _) = Game();
        var f = Put(game, "a.filter", "Show\nPlayAlertSound 6 300\n");
        const string theirs = "Show\nPlayAlertSound 6 300\nSetFontSize 45\n";
        string Edit(FilterText t, Action meanwhile) { t.Insert(); meanwhile(); return "1곳에 넣었어요"; }
        Assert.Equal("필터가 방금 바뀌었어요. 다시 눌러 주세요", DivineSong.Change(f, At, t => Edit(t, () => File.WriteAllText(f, theirs))));
        Assert.Equal(theirs, File.ReadAllText(f));
        Assert.Equal("Show\nPlayAlertSound 6 300\n", File.ReadAllText(Path.Combine(game, "a.filter.before-divine-2026-12-30-010203"))); // 처음 읽은 내용의 백업은 남는다
        Assert.Equal("1곳에 넣었어요", DivineSong.Change(f, At, t => Edit(t, () => { })));
        Assert.Contains(Line, File.ReadAllText(f));
        Assert.StartsWith("고치지 못했어요(", DivineSong.Change(f, At, t => { t.Remove(); File.Delete(f); return null; }));
        Assert.False(File.Exists(f)); // 그 사이 지운 것을 되살리지 않는다
    }

    [Fact]
    public void LeavesFilesTheUserPutThere()
    {
        var (game, song) = Game();
        var dest = Put(game, Song, File.ReadAllBytes(song)); // 사용자가 직접 넣은 같은 노래
        var (copied, _) = DivineSong.Set(song, game, [], null, At);
        Assert.Null(copied);
        Assert.Equal("게임 폴더의 노래는 앱이 넣은 그대로가 아니라서 두었어요.", DivineSong.Unset(game, copied, At).Report[0]);
        Assert.True(File.Exists(dest));
        // 앱이 넣은 뒤 사용자가 바꾼 것
        File.Delete(dest);
        (copied, _) = DivineSong.Set(song, game, [], null, At);
        File.WriteAllBytes(dest, Silence(7));
        DivineSong.Unset(game, copied, At);
        Assert.Equal(Silence(7), File.ReadAllBytes(dest));
    }

    [Fact]
    public void BadSongChangesNothing()
    {
        var (game, _) = Game();
        var filter = Put(game, "a.filter", "Show\n\tPlayAlertSound 6 300\n");
        Assert.Throws<DivineSong.Failure>(() => DivineSong.Set(Put(TempDir(), "x.mp3", ""), game, [filter], null, At));
        Assert.Throws<DivineSong.Failure>(() => DivineSong.Set(Path.Combine(game, "없음.mp3"), game, [filter], null, At));
        Assert.Equal(["a.filter"], Names(game));
        Assert.Equal("Show\n\tPlayAlertSound 6 300\n", File.ReadAllText(filter));
    }

    [Fact]
    public void OnlyChosenFiltersChangeAndAllOfOursGo()
    {
        var (game, song) = Game();
        const string rule = "Show\r\n\tPlayAlertSound 6 300\r\n";
        string a = Put(game, "a.filter", rule), b = Put(game, "B.FILTER", rule), c = Put(game, "c.filter", "Show\n\tPlayAlertSound 2 300\n");
        Put(game, "메모.txt", rule);
        Assert.Equal([new(a, 0), new(b, 0), new(c, 0)], DivineSong.Filters(game));
        var (copied, report) = DivineSong.Set(song, game, [a, c], null, At);
        Assert.Equal(["a.filter: 1곳에 넣었어요", "c.filter: 소리 6 규칙이 없어 고치지 않았어요"], report.Skip(1).SkipLast(1));
        Assert.Equal($"Show\r\n\tPlayAlertSound 6 300\r\n\t{Line}\r\n\t{Mark}\r\n", File.ReadAllText(a));
        Assert.Equal(rule, File.ReadAllText(b));
        Assert.Equal(rule, File.ReadAllText(Path.Combine(game, "a.filter.before-divine-2026-12-30-010203")));
        Assert.Equal([new(a, 1), new(b, 0), new(c, 0)], DivineSong.Filters(game)); // 백업은 필터 목록에 나오지 않는다
        (_, report) = DivineSong.Set(song, game, [a], copied, At);
        Assert.Equal("a.filter: 1곳은 이미 들어 있어요", report[1]);
        Assert.Single(Names(game), n => n.StartsWith("a.filter.before-divine-"));
        // 이름을 바꿔 둔 필터에서도 앱이 넣은 줄을 알아본다. 체크와 상관없이 모든 필터에서 뺀다
        File.Move(a, Path.Combine(game, "옮김.filter"));
        (_, report) = DivineSong.Unset(game, copied, At);
        Assert.Contains("옮김.filter: 1곳에서 뺐어요", report);
        Assert.Equal(rule, File.ReadAllText(Path.Combine(game, "옮김.filter")));
        Assert.Contains("옮김.filter.before-divine-2026-12-30-010203", Names(game));
    }

    // 필터 줄

    [Theory]
    [InlineData("PlayAlertSound 6 300", true)]
    [InlineData("\tPlayAlertSound  6", true)]
    [InlineData("    PlayAlertSound 6 50 # 큰 것", true)]
    [InlineData("#PlayAlertSound 6 300", false)]
    [InlineData("# PlayAlertSound 6 300", false)]
    [InlineData("PlayAlertSoundPositional 6 300", false)]
    [InlineData("PlayAlertSound 16 300", false)]
    [InlineData("PlayAlertSound 1 6", false)]
    [InlineData("PlayAlertSound None", false)]
    public void FindsOnlySound6(string rule, bool found)
    {
        var indent = rule[..^rule.TrimStart().Length];
        Assert.Equal($"Show\n{rule}\n" + (found ? $"{indent}{Line}\n{indent}{Mark}\n" : ""), Insert($"Show\n{rule}\n"));
    }

    /// <summary>블록 안에 이미 있는 소리는 앞에 있든 뒤에 있든, 어떤 파일이든 그대로 둔다. 다음 블록에는 영향이 없다</summary>
    [Fact]
    public void KeepsBlocksWithTheirOwnSound()
    {
        var text = string.Join('\n', "Show # $type->currency", "PlayAlertSound 6 300", "CustomAlertSound \"mine.mp3\" 100", "Hide", "CustomAlertSoundOptional \"divine-power.mp3\" 50", "PlayAlertSound 6 300",
            "Show", "PlayAlertSound 6 300", "#CustomAlertSound \"꺼 둔 것.mp3\"", "PlayAlertSound 6 100", "Show", "PlayAlertSound 3 300", "");
        var t = new FilterText(Encoding.UTF8.GetBytes(text));
        Assert.Equal((3, 1, 1, 1), t.Insert());
        Assert.Equal(text.Replace("PlayAlertSound 6 300\n#Custom", $"PlayAlertSound 6 300\n{Line}\n{Mark}\n#Custom"), Encoding.UTF8.GetString(t.ToBytes()));
        Assert.Equal((3, 0, 2, 1), t.Insert());
    }

    public static TheoryData<string> Texts => new(
        "Show\n\tPlayAlertSound 6 300\n", "Show\r\n\tPlayAlertSound 6 300\r\n\tSetFontSize 45\r\n\r\n# 끝", "Show\r\n\tPlayAlertSound 6 300", "PlayAlertSound 6",
        "Show\r\n PlayAlertSound 6 300\nHide\n\tPlayAlertSound 6 300\r\n섞인 줄바꿈\r\n", "# 한국어 주석\nShow\n\tBaseType == \"신성한 오브\"\n\tPlayAlertSound 6 300\n\n\n", "", "\n");

    /// <summary>넣었다 빼면 바이트까지 처음과 같다: UTF-8(BOM 있음·없음), UTF-16 두 가지, CP949</summary>
    [Theory, MemberData(nameof(Texts))]
    public void RoundTripsEveryEncoding(string text)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        foreach (var e in new[] { new UTF8Encoding(false), new UTF8Encoding(true), new UnicodeEncoding(false, true), new UnicodeEncoding(true, true), Encoding.GetEncoding(949) })
        {
            byte[] data = [.. e.GetPreamble(), .. e.GetBytes(text)], set = Insert(data);
            Assert.Equal(data, Remove(set));
            Assert.Equal(set, Insert(set));
            int rules = text.Split('\n').Count(l => l.Trim().StartsWith("PlayAlertSound 6"));
            var shown = e.GetString(set).TrimStart('\uFEFF');
            Assert.Equal(rules, shown.Split('\n').Count(l => l.TrimEnd('\r').TrimStart() == Line));
        }
    }

    [Fact]
    public void BrokenBytesSurvive()
    {
        var random = new Random(6);
        for (int n = 0; n < 200; n++)
        {
            var noise = new byte[random.Next(0, 60)];
            random.NextBytes(noise);
            byte[] rule = Encoding.ASCII.GetBytes("\nShow\n\tPlayAlertSound 6 300\n"), data = [.. noise, .. rule, .. noise];
            if (noise is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..]) continue;
            Assert.Equal(data, new FilterText(data).ToBytes());
            Assert.Equal(data, Remove(Insert(data)));
            byte[] lone = [0xFF, 0xFE, 0x00, 0xD8, .. Encoding.Unicode.GetBytes("\nShow\nPlayAlertSound 6 300\n"), 0x00, 0xDC]; // 짝이 없는 글자
            Assert.Equal(lone, Remove(Insert(lone)));
            Assert.NotEqual(lone, Insert(lone));
        }
    }

    [Fact]
    public void RemovesOnlyMarkedLines()
    {
        // 사용자가 쓴 같은 줄(표시 없음)은 두고, 음량을 고쳤어도 앱이 넣은 줄은 뺀다. 표시만 남았으면 표시만 지운다
        var text = $"Show\n{Line}\nShow\nPlayAlertSound 6 300\nCustomAlertSoundOptional \"divine-power.mp3\" 100\n  {Mark}\nShow\nPlayAlertSound 6 300\n{Mark}\nSetFontSize 45\n";
        var t = new FilterText(Encoding.UTF8.GetBytes(text));
        Assert.Equal(2, t.Remove());
        Assert.Equal($"Show\n{Line}\nShow\nPlayAlertSound 6 300\nShow\nPlayAlertSound 6 300\nSetFontSize 45\n", Encoding.UTF8.GetString(t.ToBytes()));
    }

    /// <summary>쓰지 못하는 필터가 있어도 나머지는 하고, 그 필터는 그대로다</summary>
    [Fact]
    public void OneFailingFilterDoesNotStopOthers()
    {
        var (game, song) = Game();
        const string rule = "Show\nPlayAlertSound 6 300\n";
        var good = Put(game, "good.filter", rule);
        var (_, report) = DivineSong.Set(song, game, [Path.Combine(game, "없어진.filter"), good], null, At);
        Assert.Equal(["없어진.filter: 고치지 못했어요(없어진.filter 를 읽지 못했어요)", "good.filter: 1곳에 넣었어요"], report.Skip(1).SkipLast(1));
    }
}
