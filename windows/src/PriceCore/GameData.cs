using System.Runtime;
using System.Text;

namespace PriceCore;

/// <summary>아이템 사전 한 줄. Ref 는 영어 원래 이름(poe.ninja 조회 키).</summary>
public sealed record ItemInfo(string Name, string Ref, ItemInfo.Space Ns, string? Category, string? TradeTag, string? UniqueBase)
{
    public enum Space { Item = 'I', Gem = 'G', Unique = 'U' }
}

/// <summary>스탯(옵션) 사전 한 줄.</summary>
/// <param name="Better">1: 높을수록 좋음, -1: 낮을수록 좋음, 0: 상관없음</param>
/// <param name="PackedIds">"explicit=explicit.stat_1|rune=rune.stat_1"</param>
public sealed record StatInfo(string Ref, int Better, bool IsOption, string PackedIds)
{
    /// <summary>옵션 종류(explicit, implicit, rune …) → 거래소 스탯 id</summary>
    public string? TradeId(string type)
    {
        foreach (var part in PackedIds.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq >= 0 && part.AsSpan(0, eq).SequenceEqual(type)) return part[(eq + 1)..];
        }
        return null;
    }
    public string? TradeId(ModType type) => TradeId(type.Id());
}

internal readonly record struct MatcherHit(int Stat, double? FixedValue, bool Negate);

/// <summary>아이템·스탯 사전. 시세가 아닌 고정 데이터라 앱에 같이 들어 있다(맥 앱과 같은 Resources/data/*.tsv).
/// 맥 앱처럼 파일 바이트를 그대로 들고 줄 위치·해시 색인만 int 배열로 둔다. 항목은 찾을 때 그 줄만 읽어 만든다.</summary>
public sealed class GameData
{
    public Lang Lang { get; }
    private readonly byte[] _b;
    private readonly int[] _itemLines, _statLines, _matchLines;
    /// <summary>M 줄이 속한 스탯 번호(바로 앞 S 줄)</summary>
    private readonly int[] _matchStat;
    private readonly HashIndex _byName, _byRef, _byMatcher;
    /// <summary>마법 템 이름에서 바탕 템을 찾을 때 쓰는 아이템 번호(이름 긴 것부터)</summary>
    private readonly int[] _baseOrder;

    public static GameData Load(string path) => new(File.ReadAllBytes(path));

    /// <summary>줄 단위 형식(tools/build_data.py write_tsv 참고)</summary>
    public GameData(byte[] tsv)
    {
        _b = tsv;
        Lang? lang = null;
        List<int> items = [], stats = [], mLines = [], mStat = [];
        // 1) 줄 나누기·종류 가르기
        int start = 0;
        while (start < _b.Length)
        {
            int end = Array.IndexOf(_b, (byte)'\n', start);
            if (end < 0) end = _b.Length;
            int line = start;
            start = end + 1;
            if (end - line < 2) continue;
            char kind = (char)_b[line];
            bool tab = _b[line + 1] == '\t';
            if (kind == 'I' && tab)
            {
                var ns = Field(line, 3);
                if (ns.Length != 1 || !"IGU".Contains((char)ns[0]) || Field(line, 1).IsEmpty || Field(line, 2).IsEmpty) continue;
                items.Add(line);
            }
            else if (kind == 'S' && tab)
            {
                if (!Field(line, 1).IsEmpty) stats.Add(line);
            }
            else if (kind == 'M' && tab)
            {
                if (stats.Count == 0 || Field(line, 1).IsEmpty) continue;
                mLines.Add(line);
                mStat.Add(stats.Count - 1);
            }
            else if (kind == '#' && Field(line, 0).SequenceEqual("#lang"u8))
            {
                lang = Str(Field(line, 1)) switch { "ko" => PriceCore.Lang.Ko, "en" => PriceCore.Lang.En, _ => null };
            }
        }
        if (lang is null || items.Count == 0 || stats.Count == 0) throw PriceError.DataCorrupted();
        Lang = lang.Value;
        (_itemLines, _statLines, _matchLines, _matchStat) = ([.. items], [.. stats], [.. mLines], [.. mStat]);

        // 2) 색인
        _byName = new HashIndex(items.Count);
        _byRef = new HashIndex(items.Count);
        List<(int Idx, int Len)> bases = [];
        for (int i = 0; i < _itemLines.Length; i++)
        {
            var name = Field(_itemLines[i], 1);
            _byName.Insert(i, Hash(name));
            _byRef.Insert(i, Hash(Field(_itemLines[i], 2)));
            if (Field(_itemLines[i], 3)[0] == 'I' && !Field(_itemLines[i], 4).IsEmpty) bases.Add((i, name.Length));
        }
        _byMatcher = new HashIndex(_matchLines.Length);
        for (int i = 0; i < _matchLines.Length; i++) _byMatcher.Insert(i, Hash(Field(_matchLines[i], 1)));
        // 바이트 길이로 정렬해도 "다른 이름을 품은 긴 이름이 먼저"는 그대로 지켜진다
        _baseOrder = [.. bases.OrderByDescending(b => b.Len).ThenBy(b => b.Idx).Select(b => b.Idx)];
    }

    public List<ItemInfo> ItemsNamed(string name) => [.. Find(_byName, name, 1, _itemLines).Select(ItemAt)];
    public List<ItemInfo> ItemsRef(string @ref) => [.. Find(_byRef, @ref, 2, _itemLines).Select(ItemAt)];

    /// <summary>이 베이스(영어 ref)에 붙는 고유템들(ref 중복 없이, 파일 순서). 미감정 고유의 후보를 셀 때만 쓴다.</summary>
    public List<ItemInfo> UniquesOnBase(string baseRef)
    {
        var q = Encoding.UTF8.GetBytes(baseRef);
        List<ItemInfo> hits = [];
        for (int i = 0; i < _itemLines.Length; i++)
        {
            var ns = Field(_itemLines[i], 3);
            if (ns[0] == 'U' && Field(_itemLines[i], 6).SequenceEqual(q)) hits.Add(ItemAt(i));
        }
        return [.. hits.DistinctBy(h => h.Ref)];
    }

    /// <summary>마법 템 이름(접두·접미 포함)에서 바탕 템 이름을 찾는다.</summary>
    public ItemInfo? BaseTypeInMagicName(string name)
    {
        ReadOnlySpan<byte> q = Encoding.UTF8.GetBytes(name);
        foreach (int idx in _baseOrder)
        {
            var b = Field(_itemLines[idx], 1);
            if (q.IndexOf(b) >= 0) return ItemsNamed(Str(b)!).FirstOrDefault();
        }
        return null;
    }

    /// <summary>스탯 번호 → StatInfo</summary>
    public StatInfo Stat(int i)
    {
        int line = _statLines[i];
        return new StatInfo(Str(Field(line, 1))!, Text.Int(Str(Field(line, 2)) ?? "1") ?? 1, Str(Field(line, 3)) == "1",
                            Str(Field(line, 4)) ?? "");
    }

    /// <summary>매처 문장(숫자는 #)에 맞는 스탯 후보. 파일 순서 그대로.</summary>
    internal List<MatcherHit> Matchers(string key) =>
        [.. Find(_byMatcher, key, 1, _matchLines).Select(i => new MatcherHit(_matchStat[i],
            Str(Field(_matchLines[i], 2)) is { } s ? Text.Double(s) : null, Field(_matchLines[i], 3).SequenceEqual("1"u8)))];

    /// <summary>거래소 스탯 id(explicit.stat_…) → 스탯 번호. 파일에서 "=id" 를 바로 찾는다(따로 색인을 두지 않음).</summary>
    public int? StatIndexOfTradeId(string id)
    {
        var needle = Encoding.UTF8.GetBytes("=" + id);
        int from = 0;
        while (from < _b.Length)
        {
            int hit = _b.AsSpan(from).IndexOf(needle);
            if (hit < 0) return null;
            int at = from + hit, end = at + needle.Length;
            from = end;
            // 다른 id 의 앞부분과 겹치지 않게 끝 글자 확인
            if (end < _b.Length && _b[end] is not ((byte)'|' or (byte)'\t' or (byte)'\n')) continue;
            int line = Array.LastIndexOf(_b, (byte)'\n', at) + 1;
            if (_b[line] != 'S' || _b[line + 1] != '\t') continue;
            int i = Array.BinarySearch(_statLines, line); // 오름차순
            if (i >= 0) return i;
        }
        return null;
    }

    /// <summary>영어 ref → 스탯 번호(설명 글용, 드물게 불려서 줄을 차례로 본다)</summary>
    public int? StatIndexOfRef(string @ref)
    {
        var q = Encoding.UTF8.GetBytes(@ref);
        for (int i = 0; i < _statLines.Length; i++) if (Field(_statLines[i], 1).SequenceEqual(q)) return i;
        return null;
    }

    /// <summary>스탯 번호 → 이 언어의 대표 문구(숫자 자리는 #). 설명 글에 쓴다.</summary>
    public string? StatText(int statIndex)
    {
        int i = Array.IndexOf(_matchStat, statIndex);
        return i < 0 ? null : Str(Field(_matchLines[i], 1));
    }

    private ItemInfo ItemAt(int i)
    {
        int line = _itemLines[i];
        return new ItemInfo(Str(Field(line, 1))!, Str(Field(line, 2))!, (ItemInfo.Space)Field(line, 3)[0],
                            Str(Field(line, 4)), Str(Field(line, 5)), Str(Field(line, 6)));
    }

    /// <summary>색인에서 key 와 같은 칸을 가진 번호들(파일 순서)</summary>
    private List<int> Find(HashIndex index, string key, int column, int[] lines)
    {
        // TSV 는 \ · 탭 · 줄바꿈을 이스케이프해 두었으므로 찾는 말도 같게 바꿔 바이트로 비교
        var q = Encoding.UTF8.GetBytes(key.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\n", "\\n"));
        List<int> hits = [.. index.Candidates(Hash(q)).Where(i => Field(lines[i], column).SequenceEqual(q))];
        hits.Sort();
        return hits;
    }

    /// <summary>줄 안 k번째 칸(탭 구분). 없으면 빈 칸</summary>
    private ReadOnlySpan<byte> Field(int line, int k)
    {
        int i = line, start = line, col = 0;
        while (i < _b.Length && _b[i] != '\n')
        {
            if (_b[i] == '\t')
            {
                if (col == k) return _b.AsSpan(start, i - start);
                col++;
                start = i + 1;
            }
            i++;
        }
        return col == k ? _b.AsSpan(start, i - start) : default;
    }

    private static string? Str(ReadOnlySpan<byte> r)
    {
        if (r.IsEmpty) return null;
        var s = Encoding.UTF8.GetString(r);
        return s.Contains('\\') ? s.Replace("\\n", "\n").Replace("\\t", "\t").Replace("\\\\", "\\") : s;
    }

    private static uint Hash(ReadOnlySpan<byte> r)
    {
        uint h = 2166136261; // FNV-1a
        foreach (var c in r) h = (h ^ c) * 16777619;
        return h;
    }
}

/// <summary>열린 주소 해시표. 칸에는 번호만 넣고, 같은지 비교는 부르는 쪽이 원래 줄을 보고 한다.</summary>
internal sealed class HashIndex
{
    private readonly int[] _slots;
    private readonly int _mask;

    public HashIndex(int count)
    {
        int size = 16;
        while (size < count * 2) size <<= 1;
        _slots = new int[size];
        Array.Fill(_slots, -1);
        _mask = size - 1;
    }

    public void Insert(int entry, uint hash)
    {
        int s = (int)(hash & (uint)_mask);
        while (_slots[s] >= 0) s = (s + 1) & _mask;
        _slots[s] = entry;
    }

    /// <summary>같은 해시 자리에서 시작해 빈칸까지 — 같은 키를 가진 번호가 모두 이 안에 있다</summary>
    public IEnumerable<int> Candidates(uint hash)
    {
        for (int s = (int)(hash & (uint)_mask); _slots[s] >= 0; s = (s + 1) & _mask) yield return _slots[s];
    }
}

/// <summary>사전을 필요할 때만 읽고, 한동안(기본 3분) 안 쓰면 내린다.</summary>
public sealed class GameDataStore(string directory, double idleReleaseSeconds = 180)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Lang, GameData> _loaded = [];
    private Timer? _release;

    public GameData Data(Lang lang)
    {
        lock (_gate)
        {
            _release ??= new Timer(_ => ReleaseNow());
            _release.Change(TimeSpan.FromSeconds(idleReleaseSeconds), Timeout.InfiniteTimeSpan);
            if (_loaded.TryGetValue(lang, out var d)) return d;
            return _loaded[lang] = GameData.Load(Path.Combine(directory, $"{lang.Code()}.tsv"));
        }
    }

    public bool IsLoaded { get { lock (_gate) return _loaded.Count > 0; } }

    public void ReleaseNow()
    {
        lock (_gate)
        {
            if (_loaded.Count == 0) return;
            _loaded.Clear();
        }
        // 사전(약 1MB)은 큰 개체라 저절로는 늦게 돌아온다. 한 번만 바로 정리한다
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }
}
