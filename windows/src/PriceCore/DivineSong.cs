using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PriceCore;

/// <summary>디바인 노래: 고른 mp3 를 게임 사용자 폴더에 divine-power.mp3 로 넣고, 고른 내 컴퓨터 필터의 소리 6 규칙이 그것을 쓰게 한다(맥 앱 DivineSong 과 같은 규칙).
/// 노래 파일은 앱에 들어 있지 않고, 내려받지도 않는다(남의 저작물).</summary>
public static class DivineSong
{
    public const string FileName = "divine-power.mp3";
    private const string ConfigName = "poe2_production_Config.ini";
    public const string ApplyNote = "게임을 다시 켜거나 옵션에서 필터를 다시 고르면 적용돼요.";

    // 고른 노래

    /// <summary>Path 가 null 이면 아직 없음. Missing 은 사용자가 고른 파일이 없어진 것</summary>
    public readonly record struct Song(string? Path, bool Missing)
    {
        public string? Usable => Missing ? null : Path;
    }

    /// <summary>노래를 찾는 순서는 여기 한 곳에만 둔다: 고른 것 → 앱 자료 폴더 → 다운로드 폴더.
    /// 고른 파일이 없어지면 기본 노래로 바꾸지 않고 알린다</summary>
    public static Song Find(string picked, string appFolder, string? downloads)
    {
        if (picked.Length > 0) return new(picked, !File.Exists(picked));
        return new(new[] { appFolder, downloads }.OfType<string>().Select(f => Path.Combine(f, FileName)).FirstOrDefault(File.Exists), false);
    }

    // 게임 사용자 폴더(문서\My Games\Path of Exile 2)

    /// <summary>문서 폴더나 사용자가 고른 폴더에서 게임 사용자 폴더를 알아본다(그 폴더, 바로 위 폴더, 문서 폴더). 아니면 null</summary>
    public static string? GameFolder(string? near) => string.IsNullOrEmpty(near) ? null
        : new[] { near, Path.Combine(near, "Path of Exile 2"), Path.Combine(near, "My Games", "Path of Exile 2") }.FirstOrDefault(IsGameFolder);

    /// <summary>게임을 깐 폴더도 이름이 "Path of Exile 2"일 수 있으므로, 게임 설정 파일이 있거나 My Games 안이어야 한다</summary>
    private static bool IsGameFolder(string folder)
    {
        var d = new DirectoryInfo(folder);
        return d.Exists && (File.Exists(Path.Combine(folder, ConfigName))
            || (d.Name.Equals("Path of Exile 2", StringComparison.OrdinalIgnoreCase) && d.Parent?.Name.Equals("My Games", StringComparison.OrdinalIgnoreCase) == true));
    }

    // 지금 상태

    public enum State { None, Same, Different }

    /// <summary>게임 폴더의 노래가 지금 고른 노래와 내용이 같은지. 고른 노래가 없으면 다른 것으로 본다</summary>
    public static State Installed(string folder, string? song)
    {
        var dest = new FileInfo(Path.Combine(folder, FileName));
        if (!dest.Exists) return State.None;
        return song != null && new FileInfo(song) is { Exists: true } s && s.Length == dest.Length
            && SafeFile.Read(song) is { } a && SafeFile.Read(dest.FullName) is { } b && a.AsSpan().SequenceEqual(b) ? State.Same : State.Different;
    }

    /// <param name="Ours">앱이 줄을 넣어 둔 곳의 수</param>
    public readonly record struct Filter(string Path, int Ours);

    /// <summary>폴더 안 내 컴퓨터 필터(이름 순서)</summary>
    public static IReadOnlyList<Filter> Filters(string folder) => [.. FilterFiles(folder).Select(f => new Filter(f, SafeFile.Read(f) is { } d ? new FilterText(d).Remove() : 0))];

    private static string[] FilterFiles(string folder)
    {
        try
        {
            return [.. Directory.EnumerateFiles(folder).Where(f => Path.GetExtension(f).Equals(".filter", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(f).StartsWith('.'))
                .Order(StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    // 세팅하기 · 빼기

    /// <summary>앱이 게임 폴더에 넣은 노래. 뺄 때 이것과 내용이 같아야 뺀다</summary>
    /// <param name="Backup">덮기 전에 있던 (앱이 넣지 않은) 노래의 백업 파일 이름</param>
    public sealed record Copied(string Sha, string? Backup);

    /// <summary>할 수 없는 까닭(그대로 화면에 보인다)</summary>
    public sealed class Failure(string message) : Exception(message);

    /// <summary>노래를 넣고, 고른 필터에만 줄을 넣는다. 노래를 못 넣으면 던지고 필터도 고치지 않는다</summary>
    /// <param name="filters">고른 필터의 전체 경로</param>
    /// <param name="copied">앞서 이 폴더에 넣은 기록(다른 폴더의 것을 주면 안 된다)</param>
    /// <returns>다음에 넘겨줄 기록과 화면에 보일 말</returns>
    public static (Copied? Copied, IReadOnlyList<string> Report) Set(string song, string folder, IEnumerable<string> filters, Copied? copied, DateTime? now = null)
    {
        var data = Read(song);
        if (data.Length == 0) throw new Failure("노래 파일이 비어 있어요");
        var dest = Path.Combine(folder, FileName);
        var at = now ?? DateTime.Now;
        List<string> report = [];
        var link = IsLink(dest);
        var old = link ? SafeFile.Read(dest) : File.Exists(dest) ? Read(dest) : null; // 가리키는 파일이 없는 링크는 읽지 못한다
        if (old != null && old.AsSpan().SequenceEqual(data)) report.Add("노래는 이미 들어 있어요.");
        else if (link) throw new Failure($"게임 폴더의 {FileName} 가 다른 파일을 가리키는 링크라서 고치지 않았어요");
        else if (old == null)
        {
            Write(dest, data);
            copied = new(Hash(data), null);
            report.Add("노래를 넣었어요.");
        }
        else
        {
            var kept = BackUp(old, folder, "divine-power.before-", ".mp3", at);
            Write(dest, data);
            // 앱이 넣었던 노래를 앱이 다시 바꾸는 것이면, 되돌릴 것은 여전히 맨 처음 것이다
            copied = new(Hash(data), copied?.Sha == Hash(old) ? copied.Backup : kept);
            report.Add($"노래를 바꿨어요. 전에 있던 노래는 {kept} 로 남겼어요.");
        }
        foreach (var f in filters)
            report.Add($"{Path.GetFileName(f)}: " + Change(f, at, text =>
            {
                var (rules, added, already, other) = text.Insert();
                if (rules == 0) return "소리 6 규칙이 없어 고치지 않았어요";
                return string.Join(", ", new[] { (added, "에 넣었어요"), (already, "은 이미 들어 있어요"), (other, "은 다른 소리가 있어 그대로 두었어요") }
                    .Where(p => p.Item1 > 0).Select(p => $"{p.Item1}곳{p.Item2}"));
            }));
        report.Add(ApplyNote);
        return (copied, report);
    }

    /// <summary>앱이 넣은 것만 뺀다: 앱이 복사한 그대로인 노래(이름을 바꿔 남기고, 백업이 있으면 되돌림)와, 폴더 안 모든 필터에서 앱이 표시해 둔 줄</summary>
    public static (Copied? Copied, IReadOnlyList<string> Report) Unset(string folder, Copied? copied, DateTime? now = null)
    {
        var dest = Path.Combine(folder, FileName);
        List<string> report = [];
        bool changed = false;
        var at = now ?? DateTime.Now;
        if (IsLink(dest)) report.Add("게임 폴더의 노래는 링크라서 고치지 않았어요.");
        else if (!File.Exists(dest)) copied = null;
        else if (copied == null || Hash(Read(dest)) != copied.Sha) report.Add("게임 폴더의 노래는 앱이 넣은 그대로가 아니라서 두었어요.");
        else
        {
            var backup = copied.Backup is { } b && File.Exists(Path.Combine(folder, b)) ? Path.Combine(folder, b) : null;
            var before = backup == null ? null : SafeFile.Read(backup);
            // 되돌리지 못하면 빼지도 않는다: 기록이 남아, 백업을 읽을 수 있게 된 뒤 다시 누르면 되돌아온다
            if (backup != null && before == null) report.Add($"전에 있던 노래의 백업({copied.Backup})을 읽지 못해, 노래를 빼지 않고 두었어요.");
            else
            {
                // 고른 원본이 이미 없으면 이것이 마지막 한 벌일 수 있어 지우지 않는다
                string kept = FreeName(folder, "divine-power.removed-", ".mp3", at), aside = Path.Combine(folder, kept);
                if (!Move(dest, aside)) throw new Failure($"{FileName} 의 이름을 바꾸지 못했어요. 게임이 쓰는 중이면 게임을 끄고 다시 눌러 주세요");
                if (before != null)
                {
                    try { Write(dest, before); }
                    catch (Failure) { Move(aside, dest); throw; }
                }
                report.Add((before != null ? "노래를 빼고, 전에 있던 노래로 되돌렸어요."
                    : copied.Backup == null ? "노래를 뺐어요." : $"노래를 뺐어요. 전에 있던 노래의 백업({copied.Backup})이 없어 되돌리지는 못했어요.") + $" 뺀 노래는 {kept} 로 남겼어요.");
                (copied, changed) = (null, true);
            }
        }
        foreach (var f in FilterFiles(folder))
        {
            var says = Change(f, at, text => text.Remove() is > 0 and var n ? $"{n}곳에서 뺐어요" : null);
            if (says == null) continue;
            report.Add($"{Path.GetFileName(f)}: {says}");
            changed = true;
        }
        if (changed) report.Add(ApplyNote);
        else if (report.Count == 0) report.Add("앱이 넣은 것이 없어요.");
        return (copied, report);
    }

    /// <summary>필터 하나를 고친다. 바뀔 때만 백업하고 쓴다. 필터 하나가 안 돼도 나머지는 한다.
    /// 링크는 고치지 않는다(폴더 밖 원본이나 온라인 필터가 바뀌지 않게). 그 사이 다른 프로그램이 저장했으면 쓰지 않는다</summary>
    internal static string? Change(string file, DateTime now, Func<FilterText, string?> edit)
    {
        try
        {
            var old = Read(file);
            var text = new FilterText(old);
            var says = edit(text);
            var data = text.ToBytes();
            if (data.AsSpan().SequenceEqual(old)) return says;
            if (IsLink(file)) return "링크라서 고치지 않았어요";
            BackUp(old, Path.GetDirectoryName(file)!, Path.GetFileName(file) + ".before-divine-", "", now);
            if (!Read(file).AsSpan().SequenceEqual(old)) return "필터가 방금 바뀌었어요. 다시 눌러 주세요";
            Write(file, data);
            return says;
        }
        catch (Failure e) { return $"고치지 못했어요({e.Message})"; }
    }

    // 파일

    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    private static byte[] Read(string path) => SafeFile.Read(path) ?? throw new Failure($"{Path.GetFileName(path)} 를 읽지 못했어요");
    private static void Write(string path, byte[] data)
    {
        if (!SafeFile.Write(path, data)) throw new Failure($"{Path.GetFileName(path)} 를 쓰지 못했어요. 읽기 전용이거나 다른 프로그램이 막고 있을 수 있어요");
    }

    /// <summary>링크(심볼릭 링크)인지. 가리키는 파일이 없어도 링크다. OneDrive 에만 있는 파일은 링크가 아니다</summary>
    private static bool IsLink(string path) => new FileInfo(path).LinkTarget != null;

    private static bool Move(string from, string to)
    {
        try { File.Move(from, to); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>아직 없는 이름: 앞-날짜-시각.확장자(같은 초면 뒤에 -2, -3)</summary>
    private static string FreeName(string folder, string name, string extension, DateTime now)
    {
        var stem = name + now.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture);
        var free = stem + extension;
        for (int n = 2; File.Exists(Path.Combine(folder, free)); n++) free = $"{stem}-{n}{extension}";
        return free;
    }

    /// <summary>고치기 전 내용을 같은 폴더에 남긴다. 저절로 지우지 않는다</summary>
    private static string BackUp(byte[] data, string folder, string name, string extension, DateTime now)
    {
        var kept = FreeName(folder, name, extension, now);
        Write(Path.Combine(folder, kept), data);
        return kept;
    }
}

/// <summary>필터 파일을 줄로 나눈 것. 바이트(UTF-16 이면 두 바이트)를 한 글자로 그대로 옮겨 다뤄,
/// 인코딩(UTF-8·CP949·UTF-16)과 줄바꿈(섞여 있어도)이 고치지 않은 줄에서 그대로 남는다.
/// simplified: 표시(BOM) 없는 UTF-16 은 알아보지 못해 "소리 6 규칙이 없음"이 된다(고치지 않으므로 안전). 그런 필터가 나오면 널 바이트로 알아낸다</summary>
public sealed class FilterText
{
    public const string SoundLine = $"CustomAlertSoundOptional \"{DivineSong.FileName}\" 300", Mark = "# PoE2PriceCheck";

    private readonly record struct Row(string Body, string End)
    {
        public string Indent => Body[..(Body.Length - Body.AsSpan().TrimStart(" \t").Length)];
        /// <summary>빈칸으로 나눈 낱말(첫 줄 앞의 BOM 은 뺀다). ASCII 만 견준다</summary>
        public string[] Words => (Body.StartsWith("\u00EF\u00BB\u00BF", StringComparison.Ordinal) ? Body[3..] : Body.TrimStart('\uFEFF')).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        public bool IsMark => string.Join(' ', Words) == Mark;
        public bool StartsWith(params ReadOnlySpan<string> words) => Words.AsSpan() is var w && w.Length >= words.Length && w[..words.Length].SequenceEqual(words);
    }
    private enum Unit { Byte, Little, Big }

    private readonly Unit _unit;
    private readonly List<Row> _rows = [];

    public FilterText(byte[] data)
    {
        _unit = data.Length % 2 != 0 ? Unit.Byte : data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) ? Unit.Little : data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]) ? Unit.Big : Unit.Byte;
        // Encoding.Unicode 는 짝이 안 맞는 글자를 바꿔 버리므로 두 바이트를 그대로 옮긴다
        var text = _unit == Unit.Byte ? Encoding.Latin1.GetString(data) : new string(MemoryMarshal.Cast<byte, char>(_unit == Unit.Big ? Swap(data) : data));
        for (int from = 0; from < text.Length;)
        {
            int nl = text.IndexOf('\n', from), next = nl < 0 ? text.Length : nl + 1, end = nl < 0 ? text.Length : nl > from && text[nl - 1] == '\r' ? nl - 1 : nl;
            _rows.Add(new(text[from..end], text[end..next]));
            from = next;
        }
    }

    public byte[] ToBytes()
    {
        var text = string.Concat(_rows.Select(r => r.Body + r.End));
        if (_unit == Unit.Byte) return Encoding.Latin1.GetBytes(text);
        var data = MemoryMarshal.AsBytes(text.AsSpan()).ToArray();
        return _unit == Unit.Big ? Swap(data) : data;
    }

    private static byte[] Swap(byte[] data)
    {
        var to = new byte[data.Length];
        for (int i = 0; i + 1 < data.Length; i += 2) (to[i], to[i + 1]) = (data[i + 1], data[i]);
        return to;
    }

    /// <summary>블록(Show·Hide·Minimal 부터 다음 것 앞까지)마다 소리 6 줄 바로 아래에 노래 줄과 표시 줄을 넣는다.
    /// 다른 소리(CustomAlertSound, CustomAlertSoundOptional)가 이미 있는 블록은 그대로 둔다.</summary>
    /// <returns>소리 6 블록 수 = 새로 넣음 + 같은 줄이 이미 있음 + 다른 소리가 있음</returns>
    public (int Rules, int Added, int Already, int Other) Insert()
    {
        List<int> at = [];
        int rules = 0, already = 0;
        for (int from = 0, to; from < _rows.Count; from = to)
        {
            for (to = from + 1; to < _rows.Count && !(_rows[to].StartsWith("Show") || _rows[to].StartsWith("Hide") || _rows[to].StartsWith("Minimal")); to++) { }
            if (_rows.FindIndex(from, to - from, r => r.StartsWith("PlayAlertSound", "6")) is var six && six < 0) continue;
            rules++;
            var custom = _rows[from..to].Where(r => r.StartsWith("CustomAlertSound") || r.StartsWith("CustomAlertSoundOptional")).ToList();
            if (custom.Count == 0) at.Add(six);
            else if (custom.Any(IsSong)) already++;
        }
        foreach (int i in Enumerable.Reverse(at))
        {
            var row = _rows[i];
            bool last = row.End.Length == 0; // 줄바꿈 없이 끝나는 파일은 넣은 뒤에도 그렇게 끝나게
            var end = !last ? row.End : i > 0 ? _rows[i - 1].End : "\n";
            _rows[i] = row with { End = end };
            _rows.InsertRange(i + 1, [new(row.Indent + SoundLine, end), new(row.Indent + Mark, last ? "" : end)]);
        }
        return (rules, at.Count, already, rules - at.Count - already);
    }

    private static bool IsSong(Row r) => r.StartsWith("CustomAlertSoundOptional", $"\"{DivineSong.FileName}\"");

    /// <summary>표시 줄과 바로 위 노래 줄만 지운다. 위가 노래 줄이 아니면(사용자가 지웠으면) 표시 줄만 지운다</summary>
    /// <returns>뺀 곳의 수</returns>
    public int Remove()
    {
        List<Row> kept = [];
        int removed = 0;
        foreach (var r in _rows)
        {
            if (!r.IsMark) { kept.Add(r); continue; }
            removed++;
            if (kept.Count > 0 && IsSong(kept[^1])) kept.RemoveAt(kept.Count - 1);
            if (r.End.Length == 0 && kept.Count > 0) kept[^1] = kept[^1] with { End = "" };
        }
        _rows.Clear();
        _rows.AddRange(kept);
        return removed;
    }
}
