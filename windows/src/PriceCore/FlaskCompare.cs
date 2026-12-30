using System.Text.Json;

namespace PriceCore;

// 플라스크·호신부 비교와 안내. 거래소를 부르지 않고 템 텍스트와 데이터 파일 두 개로만 본다.
// 낫다·별로(점수)를 정하지 않는다. 보이는 것은 셋뿐이다: 무엇이 다른지, 옵션의 지금 값과 최고 값, 상위권이 많이 쓴 종류.

/// <summary>데이터(Resources/data/flask-charm-*.json)</summary>
public sealed class FlaskGuide
{
    /// <summary>옵션 한 줄. Label 의 # 자리에 값이 들어가고 "+#"이면 부호를 붙인다</summary>
    /// <param name="Prop">템 속성 줄에 이미 반영되는 수치: amount 회복량, used 사용당 충전, max 충전 최대치, seconds 지속시간</param>
    /// <param name="Best">최고 등급의 범위(파서의 부호와 같음). 값이 없는 옵션이면 null</param>
    public sealed record Stat(string Ref, string Label, string? Prop = null, IReadOnlyList<double>? Best = null);
    /// <summary>접두·접미 하나(두 줄짜리면 Stats 가 둘)</summary>
    /// <param name="Level">최고 등급이 붙기 시작하는 아이템 레벨</param>
    public sealed record Option(string Gen, int Tiers, int Level, IReadOnlyList<Stat> Stats);
    /// <param name="Short">호신부만: 짧은 이름("해동")</param>
    /// <param name="When">호신부만: 발동하는 때("동결될 때")</param>
    public sealed record Base(string Ref, string Name, string Slot, string? Short = null, string? When = null);
    public sealed record OptionTable(string Checked, string Game, string Source, IReadOnlyList<string> Urls, string Note, IReadOnlyList<Base> Bases,
                                     IReadOnlyDictionary<string, IReadOnlyList<Option>> Options);
    public sealed record Use(string Ref, string Name, [property: System.Text.Json.Serialization.JsonPropertyName("base")] string BaseRef, int Count);
    public sealed record Usage(string Checked, string Source, string Url, string Build, string Short, int MinLevel, int Sample, string Note,
                               IReadOnlyDictionary<string, IReadOnlyList<Use>> Uses);

    /// <summary>파일이 없거나 깨졌으면 null(비교는 옵션 원문으로 그대로 된다)</summary>
    public OptionTable? Table { get; }
    public Usage? Popularity { get; }

    public FlaskGuide(string directory)
    {
        T? Read<T>(string name) where T : class
        {
            try { return SafeFile.Read(Path.Combine(directory, name)) is { } d ? JsonSerializer.Deserialize<T>(d, Json.FileOptions) : null; }
            catch (JsonException) { return null; }
        }
        Table = Read<OptionTable>("flask-charm-options.json");
        Popularity = Read<Usage>("flask-charm-usage.json");
    }

    /// <summary>데이터 파일에서 쓰는 칸 이름(호신부는 세 칸이 한 표)</summary>
    private static string Key(GearSlot slot) => slot.IsCharm() ? "charm" : slot.Id();

    // 종류

    /// <summary>바탕 템의 영어 이름(같은 종류인지 가르는 열쇠). 사전에 없으면 자료의 이름으로, 그래도 없으면 템에 적힌 이름으로</summary>
    internal string BaseRefOf(ParsedItem item) => BaseOf(item)?.Ref ?? item.BaseInfo?.Ref ?? item.BaseType ?? item.Name;

    internal Base? BaseOf(ParsedItem item)
    {
        if (item.BaseInfo?.Ref is { } r) return Table?.Bases.FirstOrDefault(b => b.Ref == r);
        var names = new[] { item.BaseType, item.Name }.OfType<string>().ToList();
        return Table?.Bases.Where(b => names.Any(n => n.Contains(b.Name, StringComparison.Ordinal) || n.Contains(b.Ref, StringComparison.Ordinal)))
            .MaxBy(b => b.Name.Length);
    }

    /// <summary>짧은 이름: 호신부는 "해동"(감정된 고유는 "태동하는 희망·해동"), 플라스크는 바탕 템 이름</summary>
    public string KindName(ParsedItem item)
    {
        var b = BaseOf(item);
        var kind = b?.Short ?? b?.Name ?? item.BaseType ?? item.Name;
        return item.Rarity == Rarity.Unique && !item.IsUnidentified ? $"{item.Name}·{kind}" : kind;
    }

    /// <summary>"해동(동결될 때)". 자료에 없는 호신부는 템에 적힌 고정 옵션을 그대로 쓴다</summary>
    internal string Job(ParsedItem item)
    {
        var when = BaseOf(item)?.When ?? item.Mods.FirstOrDefault(m => m.Type == ModType.Implicit)?.Text;
        return KindName(item) + (when == null ? "" : $"({when})");
    }

    // 옵션

    /// <summary>템의 옵션들. 마법 템이면 옵션 표에서 찾아 최고 등급을 붙이고, 고유템이면 고급 복사에 적힌 그 고유의 범위를 붙인다.</summary>
    internal List<FlaskOption> Options(ParsedItem item)
    {
        if (GearSlots.Of(item) is not { } slot) return [];
        var known = Table?.Options.GetValueOrDefault(Key(slot)) ?? [];
        // 발동 조건("Used when you become …")은 옵션이 아니다. 일반 복사에서 표식이 빠져도 옵션으로 세지 않는다
        var left = item.Mods.Where(m => m.Type != ModType.Implicit && !(slot.IsCharm() && m.StatRef?.StartsWith("Used when", StringComparison.Ordinal) == true)).ToList();
        List<FlaskOption> found = [];
        if (item.Rarity != Rarity.Unique)
        {
            // 두 줄짜리(예: 회복량 50% 감소 + 전부 즉시 회복)를 먼저 맞춰야 한 줄짜리 "회복량"으로 잘못 보지 않는다
            foreach (var o in known.OrderByDescending(o => o.Stats.Count))
            {
                var mods = o.Stats.Select(s => left.FirstOrDefault(m => m.StatRef == s.Ref && (s.Best == null || (m.Value ?? 0) * s.Best[0] > 0))).OfType<ParsedMod>().ToList();
                if (mods.Count != o.Stats.Count) continue;
                left.RemoveAll(mods.Contains);
                found.Add(new([.. o.Stats.Zip(mods, (s, m) => (s, m.Value))], mods[0].Tier, o));
            }
        }
        foreach (var m in left)
        {
            var s = known.SelectMany(o => o.Stats).FirstOrDefault(x => x.Ref == m.StatRef) ?? new Stat(m.Text, m.Text);
            found.Add(new([(s, m.Value)]) { Roll = m.RollMin is { } lo && m.RollMax is { } hi && lo != hi ? FlaskText.Span(s.Label, lo, hi) : null });
        }
        return [.. found, .. (item.Flask?.UnreadOptions ?? []).Select(t => new FlaskOption([(new Stat(t, t), null)]))];
    }

    /// <summary>화면에 보일 옵션 줄(지금 값과 최고 값)</summary>
    internal List<string> OptionLines(ParsedItem item) => OptionsUnread(item) ? ["옵션 줄을 읽지 못함"] : [.. Options(item).Select(o => o.Detail)];

    /// <summary>마법·고유는 옵션이 반드시 있다. 하나도 없으면 문구가 달라 못 읽은 것이다</summary>
    internal bool OptionsUnread(ParsedItem item) => item.Rarity is Rarity.Magic or Rarity.Unique && !item.IsUnidentified && Options(item).Count == 0;

    /// <summary>이 템에서 못 읽은 줄: "회복 줄「5초 동안 생명력 355 회복」", "옵션 줄"</summary>
    internal List<string> Unread(ParsedItem item)
    {
        var lines = item.Flask?.MissingLines(item) ?? ["속성 줄"];
        if (lines.Count > 0 && item.Flask is { Effects: { Count: > 0 } raw }) lines[^1] += $"「{raw.Join(" / ")}」";
        if (OptionsUnread(item)) lines.Add("옵션 줄");
        return lines;
    }

    // 많이 쓴 종류

    /// <summary>상위권이 많이 쓴 종류와 내게 없는 종류</summary>
    /// <param name="mine">기억한 같은 칸의 템들</param>
    /// <param name="current">지금 보는 템</param>
    internal FlaskPopular? Popular(GearSlot slot, IReadOnlyList<ParsedItem> mine, ParsedItem? current)
    {
        if (Popularity is not { } u || u.Uses.GetValueOrDefault(Key(slot)) is not { Count: > 0 } uses) return null;
        var what = slot.IsCharm() ? "호신부" : slot.Label();
        bool Matches(Use use, ParsedItem item) => use.Ref == use.BaseRef ? BaseRefOf(item) == use.BaseRef : item.Info?.Ref == use.Ref && !item.IsUnidentified;
        string? ShortOf(string baseRef) => Table?.Bases.FirstOrDefault(b => b.Ref == baseRef)?.Short;
        string Name(Use use) => ShortOf(use.BaseRef) is not { } s ? use.Name : use.Ref == use.BaseRef ? s : $"{use.Name}({s})";
        var kinds = uses.Select(use => $"{Name(use)} {use.Count}{(mine.Any(m => Matches(use, m)) ? " ✓" : "")}{(current != null && Matches(use, current) ? " ◀이 템" : "")}");
        string missing;
        if (mine.Count == 0) missing = $"내 {what}: 기억 전";
        else if (slot.IsCharm())
        {
            // 고유(태동하는 희망)도 바탕 종류(해동)로 센다: 하는 일이 같다
            var seen = mine.Select(BaseRefOf).ToHashSet();
            var lacking = uses.Where(use => seen.Add(use.BaseRef)).Select(use => ShortOf(use.BaseRef) ?? use.BaseRef).ToList();
            missing = lacking.Count == 0 ? "위 종류가 내게 모두 있음" : $"내게 없는 종류: {lacking.Join(" · ")} (낄 수 있는 칸은 허리띠에 따라 1~3개)";
        }
        else missing = (mine.Any(m => uses.Any(use => Matches(use, m))) ? "내 것도 위 종류: " : "내 것은 위 종류가 아님: ") + KindName(mine[0]);
        return new($"상위권이 많이 쓴 {what} — {u.Short} {u.MinLevel}레벨 이상 {u.Sample}명이 낀 개수", kinds.Join(" · "), missing,
                   $"{u.Source} {u.Checked}, {u.Build} · 많이 쓴 종류일 뿐, 어떤 옵션이 좋은지는 이 통계에 없음");
    }
}

/// <param name="Kinds">"해동 199 ✓ · 은 106 · 소화 81 ◀이 템" (✓ = 내게 있음)</param>
public sealed record FlaskPopular(string Title, string Kinds, string Missing, string Source);

/// <summary>옵션 하나</summary>
/// <param name="Tier">고급 복사에 적힌 등급(1이 최고)</param>
internal sealed record FlaskOption(IReadOnlyList<(FlaskGuide.Stat Stat, double? Value)> Parts, int? Tier = null, FlaskGuide.Option? Known = null)
{
    /// <summary>고유템: 이 옵션의 굴림 범위</summary>
    public string? Roll { get; init; }

    public string Key => Parts.Select(p => p.Stat.Ref).Join("\n");
    /// <summary>"얻는 충전량 +40%"</summary>
    public string Text => Parts.Select(p => FlaskText.Fill(p.Stat.Label, p.Value)).Join(", ");

    /// <summary>최고 등급인지. 일반 복사라 등급을 모르면 값으로 본다(두 줄짜리는 등급마다 달라지는 첫 줄로)</summary>
    private bool IsBest => Tier is { } t ? t == 1 : Parts is [{ Stat.Best: { } best, Value: { } v }, ..] && Math.Abs(v) >= Math.Abs(best[0]);

    /// <summary>상세 한 줄: 지금 값 / 이 옵션의 최고 값(사실만)</summary>
    public string Detail
    {
        get
        {
            if (Roll != null) return $"{Text} — 이 고유의 범위 {Roll}";
            if (Known is not { } o) return Text;
            if (o.Tiers == 1) return $"{Text} — 등급이 하나뿐인 옵션";
            var now = Tier is { } t ? $" ({t}등급)" : "";
            var best = Parts[0].Stat.Best is { } b ? FlaskText.Span(Parts[0].Stat.Label, b[0], b[1]) : "";
            return IsBest ? $"{Text}{now} — 최고 등급({best})" : $"{Text}{now} — 최고 1등급은 {best}(아이템 레벨 {o.Level}부터)";
        }
    }
}

/// <summary>값을 문구에 넣는 규칙</summary>
internal static class FlaskText
{
    /// <summary>부호 없이 소수 둘째 자리까지: 1104, 3.69, 0.5</summary>
    public static string Num(double v)
    {
        double a = Text.Round(Math.Abs(v) * 100) / 100;
        if (Text.IsWhole(a)) return Text.Fixed(a, 0);
        var s = Text.Fixed(a, 2);
        return s.EndsWith('0') ? s[..^1] : s;
    }

    /// <summary>"+#%" → "+40%" / "-26%", "#%" → "30%"</summary>
    public static string Fill(string label, double? v) => v is { } x ? Put(label, One(label, x)) : label;

    /// <summary>두 값의 변화: "+40%→+62%"</summary>
    public static string Change(string label, double a, double b) => Put(label, $"{One(label, a)}→{One(label, b)}");

    /// <summary>범위만: "+63~70%", "-30~-32%", "0.25"</summary>
    public static string Span(string label, double lo, double hi)
    {
        var (a, b) = Math.Abs(lo) <= Math.Abs(hi) ? (lo, hi) : (hi, lo);
        return a == b ? One(label, a) : $"{Sign(label, a)}{Num(a)}~{(b < 0 ? "-" : "")}{Num(b)}{Unit(label)}";
    }

    private static string Unit(string label) => label.Contains("#%") ? "%" : "";
    private static string Sign(string label, double v) => v < 0 ? "-" : label.Contains("+#") ? "+" : "";
    private static string One(string label, double v) => Sign(label, v) + Num(v) + Unit(label);
    private static string Put(string label, string value) =>
        new[] { "+#%", "#%", "+#", "#" }.FirstOrDefault(label.Contains) is { } hole ? label.Replace(hole, value) : label;
}

/// <param name="Lines">내 것과 무엇이 다른지. 수치, 못 읽은 줄, 값이 다른 옵션, 이 템만·내 것만 있는 옵션을 한 줄씩(없으면 뺌).
/// 내 장비를 하나도 기억하지 않았으면 비어 있다</param>
/// <param name="Missing">같은 칸 기억이 없어서 비교하지 못했는지</param>
/// <param name="Options">이 템의 옵션마다 지금 값과 최고 값(상세)</param>
/// <param name="Popular">많이 쓴 종류(상세)</param>
public sealed record FlaskResult(GearSlot Slot, IReadOnlyList<string> Lines, bool Missing, IReadOnlyList<string> Options, FlaskPopular? Popular);

public static class FlaskCompare
{
    /// <summary>같은 종류끼리만 비교한다: 생명력은 생명력, 마나는 마나, 호신부는 같은 바탕 종류. 다른 종류의 호신부면 하는 일만 보인다.</summary>
    public static FlaskResult? Compare(ParsedItem item, IReadOnlyDictionary<GearSlot, ParsedItem> gear, FlaskGuide guide)
    {
        if (GearSlots.Of(item) is not { } slot || !slot.IsFlaskOrCharm()) return null;
        var mine = (slot.IsCharm() ? GearSlots.Charms : [slot]).Where(gear.ContainsKey).Select(s => (Slot: s, Item: gear[s])).ToList();
        List<string> lines = [];
        if (mine.Count == 0)
        {
            if (gear.Count > 0) lines = [$"내 장비: {(slot.IsCharm() ? "호신부" : slot.Label())} 기억 전 — 장착한 템 위에서 '내 장비로 기억'"];
        }
        else if (slot.IsCharm())
        {
            foreach (var m in mine.Where(m => guide.BaseRefOf(m.Item) == guide.BaseRefOf(item)))
                lines.AddRange(Diff(m.Item, item, guide, $"{guide.BaseOf(m.Item)?.Name ?? "호신부"}({m.Slot.Id()[^1]}번)"));
            if (lines.Count == 0) lines = [$"내 호신부와 하는 일이 다름 — 이 템: {guide.Job(item)}", $"내 것: {mine.Select(m => guide.Job(m.Item)).Join(" · ")}"];
        }
        else lines = Diff(mine[0].Item, item, guide, "장비");
        return new(slot, lines, mine.Count == 0, guide.OptionLines(item), guide.Popular(slot, [.. mine.Select(m => m.Item)], item));
    }

    /// <summary>첫 줄은 속성 줄의 수치, 다음은 수치에 안 나타나는 옵션.
    /// 못 읽은 줄이 있으면 같다고 하지 않고 무엇을 못 읽었는지 적는다.</summary>
    private static List<string> Diff(ParsedItem mine, ParsedItem item, FlaskGuide guide, string name)
    {
        var nums = Numbers(mine, item);
        var unread = new[] { ("이 템의 ", guide.Unread(item)), ("내 것의 ", guide.Unread(mine)) }.Where(p => p.Item2.Count > 0).Select(p => p.Item1 + p.Item2.Join("·")).ToList();
        var options = OptionChanges(mine, item, guide);
        if (nums.Count == 0 && unread.Count == 0 && options.Count == 0) return [$"내 {name} 대비: 차이 없음"];
        var first = mine.Flask == null || item.Flask == null ? "수치를 견줄 수 없음"
            : nums.Count > 0 ? nums.Join(" · ") : unread.Count == 0 ? "수치는 같음" : "읽은 수치는 같음";
        if (unread.Count > 0) options.Insert(0, $"읽지 못함: {unread.Join(" / ")}");
        return [$"내 {name} 대비: {first}", .. options];
    }

    private static List<string> Numbers(ParsedItem a, ParsedItem b)
    {
        if (a.Flask is not { } x || b.Flask is not { } y) return [];
        List<string> changes = [];
        void Change(string label, double? p, double? q, string unit = "")
        {
            if (p is { } v && q is { } w && v != w) changes.Add($"{label} {FlaskText.Num(v)}→{FlaskText.Num(w)}{unit}");
        }
        if (x.Amount is { } p && y.Amount is { } q && x.Seconds is { } s && y.Seconds is { } t && (x.Repeats != y.Repeats || (p != q && s != t)))
        {
            // 시간이 다르면 회복량만 견줄 수 없으므로 붙여 적는다: "355(5초)→1104(3초)", "310(3초)→46(2초마다)"
            static string How(double amount, double seconds, bool repeats) => $"{FlaskText.Num(amount)}({FlaskText.Num(seconds)}초{(repeats ? "마다" : "")})";
            changes.Add($"회복량 {How(p, s, x.Repeats)}→{How(q, t, y.Repeats)}");
        }
        else
        {
            Change("회복량", x.Amount, y.Amount);
            Change(x.Amount == null && y.Amount == null ? "지속시간" : "회복 시간", x.Seconds, y.Seconds, "초");
        }
        Change("사용당 충전", x.ChargesUsed, y.ChargesUsed);
        Change("충전 최대치", x.ChargesMax, y.ChargesMax);
        Change("퀄리티", a.Quality ?? 0, b.Quality ?? 0, "%");
        // 뜻을 모르는 속성 줄도 글이 다르면 다르다고 한다(언어가 다르면 글로 견줄 수 없음)
        if (a.Lang == b.Lang && !x.Effects.SequenceEqual(y.Effects) && x.MissingLines(a).Count == 0 && y.MissingLines(b).Count == 0)
        {
            static string Raw(FlaskProps f) => f.Effects.Count == 0 ? "없음" : $"「{f.Effects.Join(" / ")}」";
            changes.Add($"그 밖의 속성 {Raw(x)}→{Raw(y)}");
        }
        return changes;
    }

    /// <summary>옵션 줄들: 값이 다른 것, 이 템만 있는 것, 내 것만 있는 것을 줄마다 나눈다(길어서 잘려도 다른 쪽이 사라지지 않게)</summary>
    private static List<string> OptionChanges(ParsedItem a, ParsedItem b, FlaskGuide guide)
    {
        if (a.IsUnidentified || b.IsUnidentified) return ["옵션: 미확인이라 비교 못 함"];
        // 옵션을 못 읽은 템과는 견주지 않는다: 다른 쪽 옵션이 모두 "한쪽만 있는 것"처럼 보인다(못 읽었다는 줄은 Diff 가 적음)
        if (guide.OptionsUnread(a) || guide.OptionsUnread(b)) return [];
        // 수치 줄에 이미 나타나는 옵션(회복량 증가 등)은 두 번 적지 않는다
        bool Shown(FlaskOption o) => o.Parts.All(p => p.Stat.Prop is { } k && new[] { a, b }.All(i => (k switch
        {
            "amount" => i.Flask?.Amount, "used" => i.Flask?.ChargesUsed, "max" => i.Flask?.ChargesMax, _ => i.Flask?.Seconds,
        }) != null));
        List<FlaskOption> x = [.. guide.Options(a).Where(o => !Shown(o))], y = [.. guide.Options(b).Where(o => !Shown(o))];
        List<string> changed = [];
        foreach (var o in x)
        {
            if (y.FirstOrDefault(n => n.Key == o.Key) is not { } n) continue;
            foreach (var (p, q) in o.Parts.Zip(n.Parts))
                if (p.Value is { } v && q.Value is { } w && v != w) changed.Add(FlaskText.Change(p.Stat.Label, v, w));
        }
        var only = y.Where(o => x.All(m => m.Key != o.Key)).Select(o => o.Text).ToList();
        var lost = x.Where(o => y.All(m => m.Key != o.Key)).Select(o => o.Text).ToList();
        return [.. new[] { ("옵션", changed), ("이 템만 있는 옵션", only), ("내 것만 있는 옵션", lost) }
            .Where(p => p.Item2.Count > 0).Select(p => $"{p.Item1}: {p.Item2.Join(", ")}")];
    }
}

/// <summary>내 장비 화면에 보일 내용</summary>
/// <param name="Source">옵션 최고 값의 출처</param>
/// <param name="Problem">장비 파일의 문제(읽지 못함·남겨 둠·쓰지 못함)</param>
public sealed record GearSheet(IReadOnlyList<GearSheet.Group> Groups, string? Source, string? Problem)
{
    /// <param name="Name">null 이면 기억 전</param>
    public sealed record Row(string Label, string? Name, IReadOnlyList<string> Lines);
    public sealed record Group(string Title, IReadOnlyList<Row> Rows, FlaskPopular? Popular);

    internal static GearSheet Make(IReadOnlyDictionary<GearSlot, ParsedItem> gear, FlaskGuide guide, string? problem = null, bool threeRings = false)
    {
        Row RowOf(GearSlot s)
        {
            var item = gear.GetValueOrDefault(s);
            return new(s.Label(), item?.DisplayName, item != null && s.IsFlaskOrCharm() ? [Summary(item, guide), .. guide.OptionLines(item)]
                : s == GearSlot.Ring3 && !threeRings ? ["반지를 3개 끼면 설정에서 '반지 3개'를 켜세요. 꺼져 있으면 이 칸은 기억·비교에 쓰지 않습니다."] : []);
        }
        Group GroupOf(string title, params GearSlot[] slots) => new(title, [.. slots.Select(RowOf)],
            slots[0].IsFlaskOrCharm() ? guide.Popular(slots[0], [.. slots.Where(gear.ContainsKey).Select(s => gear[s])], null) : null);
        // 허리띠에 적힌 호신부 슬롯 수(패시브로 늘 수 있어 참고로만 보인다)
        var belt = gear.TryGetValue(GearSlot.Belt, out var b) && CharmSlots(b) is > 0 and var n ? $" — 내 허리띠의 호신부 슬롯 {n}개" : "";
        return new([
            GroupOf("장비", [.. Enum.GetValues<GearSlot>().Where(s => !s.IsFlaskOrCharm())]),
            GroupOf("플라스크", GearSlot.LifeFlask), GroupOf("", GearSlot.ManaFlask),
            GroupOf("호신부" + belt, GearSlots.Charms),
        ], guide.Table is { } t ? $"옵션 최고 값: {t.Source} {t.Checked}, {t.Game}" : null, problem);
    }

    internal static int CharmSlots(ParsedItem belt) => (int)belt.Mods.Where(m => m.StatRef is "Has # Charm Slot" or "# Charm Slot").Sum(m => m.Value ?? 0);

    /// <summary>속성 한 줄: "3초 동안 회복량 1104 · 사용당 충전 10(최대 75) · 퀄리티 20%"</summary>
    internal static string Summary(ParsedItem item, FlaskGuide guide)
    {
        if (item.Flask is not { } f) return "속성 줄을 읽지 못함";
        List<string> parts = [];
        if (guide.BaseOf(item)?.When is { } when) parts.Add($"{when} 사용");
        if (f.Seconds is { } s) parts.Add(FlaskText.Num(s) + (f.Amount is { } a ? $"초{(f.Repeats ? "마다" : " 동안")} 회복량 {FlaskText.Num(a)}" : "초 지속"));
        if (f.ChargesUsed is { } used && f.ChargesMax is { } max) parts.Add($"사용당 충전 {FlaskText.Num(used)}(최대 {FlaskText.Num(max)})");
        if (item.Quality is { } q) parts.Add($"퀄리티 {q}%");
        return parts.Concat(f.MissingLines(item).Select(l => $"{l}을 읽지 못함")).Concat(f.Effects).Join(" · ");
    }
}
