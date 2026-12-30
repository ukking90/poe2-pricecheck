using System.Text.Json;

namespace PriceCore;

// 내 장비와 비교(기준: Maxroll 1.0 석궁 전술가 가이드).
// 거래소를 부르지 않고 로컬에서만 판단한다: 기억한 내 장비 텍스트 + 빌드 우선순위 데이터.

public enum GearSlot { Weapon, Weapon2, Offhand, Offhand2, Helmet, Body, Gloves, Boots, Belt, Amulet, Ring1, Ring2, Ring3, LifeFlask, ManaFlask, Charm1, Charm2, Charm3 }

public static class GearSlots
{
    /// <summary>파일·빌드 데이터에 쓰는 이름</summary>
    public static string Id(this GearSlot s) => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(s.ToString());
    public static GearSlot? Parse(string? id) => Enum.GetValues<GearSlot>().Where(s => s.Id() == id).Select(s => (GearSlot?)s).FirstOrDefault();

    public static string Label(this GearSlot s) => s switch
    {
        GearSlot.Weapon => "1번 무기", GearSlot.Weapon2 => "2번 무기", GearSlot.Offhand => "1번 보조 손", GearSlot.Offhand2 => "2번 보조 손", GearSlot.Helmet => "투구",
        GearSlot.Body => "갑옷", GearSlot.Gloves => "장갑", GearSlot.Boots => "장화", GearSlot.Belt => "허리띠",
        GearSlot.Amulet => "목걸이", GearSlot.Ring1 => "반지 1", GearSlot.Ring2 => "반지 2", GearSlot.Ring3 => "반지 3",
        GearSlot.LifeFlask => "생명력 플라스크", GearSlot.ManaFlask => "마나 플라스크",
        GearSlot.Charm1 => "호신부 1", GearSlot.Charm2 => "호신부 2", _ => "호신부 3",
    };

    /// <summary>반지 칸. 세 번째는 반지를 3개 끼는 캐릭터(리추얼리스트 「펼쳐진 손가락」)만 쓴다: 설정에서 켠다</summary>
    public static GearSlot[] Rings(bool three) => three ? [GearSlot.Ring1, GearSlot.Ring2, GearSlot.Ring3] : [GearSlot.Ring1, GearSlot.Ring2];
    public static bool IsRing(this GearSlot s) => s is GearSlot.Ring1 or GearSlot.Ring2 or GearSlot.Ring3;
    /// <summary>무기 세트 1번·2번</summary>
    public static bool IsWeapon(this GearSlot s) => s is GearSlot.Weapon or GearSlot.Weapon2;
    public static bool IsOffhand(this GearSlot s) => s is GearSlot.Offhand or GearSlot.Offhand2;
    /// <summary>무기 세트마다 한 칸씩 있는 부위(무기·보조 손)의 1번·2번 칸. 다른 부위면 빈 배열</summary>
    public static GearSlot[] SetSlots(this GearSlot s) =>
        s.IsWeapon() ? [GearSlot.Weapon, GearSlot.Weapon2] : s.IsOffhand() ? [GearSlot.Offhand, GearSlot.Offhand2] : [];
    public static bool IsSecondSet(this GearSlot s) => s is GearSlot.Weapon2 or GearSlot.Offhand2;
    /// <summary>칸 번호를 뺀 부위 이름</summary>
    public static string Kind(this GearSlot s) => s.IsRing() ? "반지" : s.IsWeapon() ? "무기" : s.IsOffhand() ? "보조 손" : s.IsCharm() ? "호신부" : s.Label();

    /// <summary>호신부 칸(착용할 수 있는 수는 허리띠에 따라 1~3)</summary>
    public static readonly GearSlot[] Charms = [GearSlot.Charm1, GearSlot.Charm2, GearSlot.Charm3];
    public static bool IsCharm(this GearSlot s) => Charms.Contains(s);
    /// <summary>점수로 비교하지 않는 칸(FlaskCompare 가 맡는다)</summary>
    public static bool IsFlaskOrCharm(this GearSlot s) => s is GearSlot.LifeFlask or GearSlot.ManaFlask || s.IsCharm();

    /// <summary>템 분류 → 부위. 반지는 Ring1, 무기는 Weapon, 보조 손은 Offhand, 호신부는 Charm1(여러 칸 중 어디인지는 저장소·비교가 정함). 장비가 아니면 null.</summary>
    public static GearSlot? Of(ParsedItem item)
    {
        // 플라스크·호신부는 종류 줄을 먼저 본다: 사전에 없는 새 바탕 템(정화의 호신부 등)도 알아보게
        var s = ClientStrings.Of(item.Lang);
        return item.ItemClass == s.LifeFlaskClass ? GearSlot.LifeFlask : item.ItemClass == s.ManaFlaskClass ? GearSlot.ManaFlask
            : item.ItemClass == s.CharmClass ? GearSlot.Charm1 : OfCategory(item);
    }

    private static GearSlot? OfCategory(ParsedItem item) => (item.BaseInfo?.Category ?? item.Info?.Category) switch
    {
        "Crossbow" or "Bow" or "Warstaff" or "Spear" or "One Hand Mace" or "Two Hand Mace" or "Sceptre" or "Wand" or "Staff"
            or "Talisman" or "Claw" or "Dagger" or "One Hand Sword" or "Two Hand Sword" or "One Hand Axe" or "Two Hand Axe"
            or "Flail" => GearSlot.Weapon,
        "Quiver" or "Shield" or "Targe" or "Buckler" or "Focus" => GearSlot.Offhand,
        "Helmet" => GearSlot.Helmet, "Body Armour" => GearSlot.Body, "Gloves" => GearSlot.Gloves, "Boots" => GearSlot.Boots,
        "Belt" => GearSlot.Belt, "Amulet" => GearSlot.Amulet, "Ring" => GearSlot.Ring1,
        "Flask" => item.BaseInfo?.Ref.EndsWith("Life Flask", StringComparison.Ordinal) == true ? GearSlot.LifeFlask : GearSlot.ManaFlask,
        "Charm" => GearSlot.Charm1, _ => null,
    };
}

/// <summary>빌드 우선순위 데이터(Resources/data/build-*.json)</summary>
/// <param name="VerdictPoints">이 점수 이상이면 교체 추천, -이 점수 이하면 별로</param>
public sealed record BuildProfile(string Id, string Label, string Checked, IReadOnlyList<BuildProfile.Source> Sources,
    IReadOnlyList<BuildProfile.Quote> Quotes, double ResistCap, string ResistCapBasis, IReadOnlyList<BuildProfile.Weight> Weights,
    double VerdictPoints, string Note)
{
    public sealed record Source(string Id, string Url, string Title, string Author, string Patch, string Updated);
    /// <param name="Text">가이드 원문 인용</param>
    public sealed record Quote([property: System.Text.Json.Serialization.JsonPropertyName("source")] string SourceId, string Topic, string Text);
    /// <summary>점수 비중(추정). 생명력 1 = 1점 기준.</summary>
    /// <param name="Slots">이 부위에서만 셈(비면 모든 부위)</param>
    /// <param name="Basis">근거: 가이드 인용 id 또는 "추정"</param>
    public sealed record Weight(string Key, string Label, double Points, string Basis, IReadOnlyList<string>? Slots = null);

    public static BuildProfile Load(string path) =>
        JsonSerializer.Deserialize<BuildProfile>(File.ReadAllBytes(path), Json.FileOptions) ?? throw PriceError.DataCorrupted();

    internal Weight? WeightOf(string key, GearSlot slot) => Weights.FirstOrDefault(w => w.Key == key
        && (w.Slots == null || w.Slots.Contains(slot.Id()) || (slot.IsRing() && w.Slots.Contains("ring"))
            || (slot == GearSlot.Weapon2 && w.Slots.Contains("weapon")) || (slot == GearSlot.Offhand2 && w.Slots.Contains("offhand"))));
}

/// <summary>템 → 비교 수치</summary>
public static class GearStats
{
    /// <summary>원소 저항 ref → (불, 냉, 번) 배수. 카오스는 따로.</summary>
    private static readonly Dictionary<string, (int Fire, int Cold, int Lightning)> Resist = new()
    {
        ["#% to Fire Resistance"] = (1, 0, 0), ["#% to Cold Resistance"] = (0, 1, 0), ["#% to Lightning Resistance"] = (0, 0, 1),
        ["#% to all Elemental Resistances"] = (1, 1, 1),
        ["#% to Fire and Cold Resistances"] = (1, 1, 0), ["#% to Fire and Lightning Resistances"] = (1, 0, 1),
        ["#% to Cold and Lightning Resistances"] = (0, 1, 1),
        ["#% to Fire and Chaos Resistances"] = (1, 0, 0), ["#% to Cold and Chaos Resistances"] = (0, 1, 0),
        ["#% to Lightning and Chaos Resistances"] = (0, 0, 1),
    };
    private static readonly HashSet<string> Chaos =
    [
        "#% to Chaos Resistance", "#% to Fire and Chaos Resistances", "#% to Cold and Chaos Resistances", "#% to Lightning and Chaos Resistances",
    ];
    /// <summary>ref → 비교 키</summary>
    private static readonly Dictionary<string, string> Keys = new()
    {
        ["# to maximum Life"] = "life", ["#% increased maximum Life"] = "lifePct", ["#% increased Movement Speed"] = "ms",
        ["# to Level of all Projectile Skills"] = "projLevel",
        ["Adds # to # Physical Damage to Attacks"] = "addedAttack", ["Adds # to # Physical Damage"] = "addedAttack",
        ["Adds # to # Fire Damage"] = "addedAttack", ["Adds # to # Cold Damage"] = "addedAttack", ["Adds # to # Lightning Damage"] = "addedAttack",
        ["# to Strength"] = "str", ["# to Strength and Dexterity"] = "str", ["# to Strength and Intelligence"] = "str",
        ["# to Dexterity"] = "dex", ["# to Dexterity and Intelligence"] = "dex",
        ["# to maximum Mana"] = "mana", ["#% increased Mana Regeneration Rate"] = "manaRegen", ["Gain # Mana per enemy killed"] = "manaOnKill",
        ["#% increased Attack Speed"] = "attackSpeed", ["# to Spirit"] = "spirit", ["#% increased Rarity of Items found"] = "rarity",
    };

    public static readonly string[] Elements = ["res.fire", "res.cold", "res.lightning"];

    /// <summary>템 하나의 비교 수치. 무기 지역 옵션(추가 피해·공속)은 DPS 에 이미 들어 있어 따로 세지 않는다.</summary>
    public static Dictionary<string, double> Of(ParsedItem item, GearSlot slot)
    {
        Dictionary<string, double> v = [];
        // 플라스크·호신부는 쓸 때만 효과가 있어 늘 받는 저항·점수에 세지 않는다
        if (slot.IsFlaskOrCharm()) return v;
        void Add(string key, double x) => v[key] = v.GetValueOrDefault(key) + x;
        void Positive(string key, double? x) { if (x > 0) Add(key, x.Value); }
        if (slot.IsWeapon()) Positive("dps", item.Weapon.Dps);
        Positive("armour", item.Armour.Armour);
        Positive("evasion", item.Armour.Evasion);
        Positive("es", item.Armour.EnergyShield);
        Positive("spirit", item.Armour.Spirit);
        foreach (var m in item.Mods)
        {
            if (m.IsOption || m.StatRef is not { } r || m.Value is not { } x) continue;
            if (slot.IsWeapon() && QueryBuilder.IsLocalWeaponMod(r)) continue;
            if (slot is GearSlot.Helmet or GearSlot.Body or GearSlot.Gloves or GearSlot.Boots or GearSlot.Offhand or GearSlot.Offhand2
                && QueryBuilder.IsLocalDefenceMod(r)) continue;
            bool isResist = Resist.TryGetValue(r, out var t);
            if (isResist) { Add("res.fire", x * t.Fire); Add("res.cold", x * t.Cold); Add("res.lightning", x * t.Lightning); }
            if (Chaos.Contains(r)) { Add("res.chaos", x); continue; }
            if (isResist) continue;
            if (r == "# to all Attributes") { Add("str", x); Add("dex", x); }
            else if (Keys.TryGetValue(r, out var k)) Add(k, x);
        }
        return v;
    }
}

public enum GearVerdict { Better, Similar, Worse }

public static class GearVerdicts
{
    public static string Label(this GearVerdict v) => v switch { GearVerdict.Better => "교체 추천", GearVerdict.Worse => "별로", _ => "비슷" };
}

/// <summary>비교 결과</summary>
/// <param name="Verdict">null 이면 비교할 내 장비가 없음(Missing 참고)</param>
/// <param name="Missing">같은 부위 기억이 없을 때 그 부위 이름</param>
public sealed record GearResult(GearVerdict? Verdict, GearSlot Slot, IReadOnlyList<GearResult.Row> Rows, IReadOnlyList<GearResult.Resist> Resists,
                                double Cap, double Score, string? Missing)
{
    /// <param name="Points">점수(생명력 1 = 1점, 추정 비중)</param>
    public sealed record Row(string Key, string Label, double Current, double Candidate, double Points)
    {
        public double Delta => Candidate - Current;
    }
    public sealed record Resist(string Label, double Before, double After);

    /// <summary>무기·보조 손: 1번·2번을 다 기억했으면 2번과 비교한 결과(무기 세트는 바꿔 들며 따로 쓰므로 둘 다 보인다)</summary>
    public IReadOnlyList<GearResult> Also { get; init; } = [];
    /// <summary>보일 결과들(이 결과 + Also)</summary>
    public IEnumerable<GearResult> All => Also.Prepend(this);

    /// <summary>비교한 칸을 "… 대신"으로 밝히는 부위(점수로 비교하는 칸이 여럿)인지</summary>
    private bool SaysInstead => Slot.IsRing() || Slot.SetSlots().Length > 0;
    public string Versus => SaysInstead ? $"{Slot.Label()} 대신" : Slot.Label();

    /// <summary>미리보기 한 줄</summary>
    public string Line
    {
        get
        {
            if (Missing != null) return $"내 장비: {Missing} 기억 전 — 장착한 템 위에서 '내 장비로 기억'";
            if (Verdict is not { } v) return "";
            var parts = Rows.Where(r => Math.Abs(r.Points) >= 1).OrderByDescending(r => Math.Abs(r.Points)).Take(3).Select(Short).ToList();
            var vs = SaysInstead ? $" ({Versus})" : "";
            return $"내 장비 대비{vs}: {v.Label()}" + (parts.Count == 0 ? "" : " — " + string.Join("·", parts));
        }
    }

    private static string Short(Row r)
    {
        double d = r.Delta;
        var num = Math.Abs(d) >= 10 || Text.IsWhole(d) ? $"{(long)Text.Round(d)}" : Text.Fixed(d, 1);
        var unit = r.Key.StartsWith("res.", StringComparison.Ordinal) || r.Key is "ms" or "lifePct" or "manaRegen" or "attackSpeed" or "rarity" ? "%" : "";
        return $"{r.Label} {(d > 0 ? "+" : "")}{num}{unit}";
    }
}

public static class GearCompare
{
    /// <summary>후보 템을 같은 부위 내 장비와 비교. 반지는 칸들 중 바꿨을 때 더 나은 쪽과 비교한다.
    /// 무기·보조 손은 기억한 칸(1번·2번)마다 비교한다: 1번 결과에 2번 결과를 Also 로 붙인다.</summary>
    /// <param name="resistOffset">장비 밖 저항(패시브·액트 감소 등, 불/냉/번). 모르면 0(장비 합계만).</param>
    /// <param name="threeRings">반지를 3개 끼는지. 아니면 반지 3 은 기억해 두었어도 끼지 않은 것으로 본다.</param>
    public static GearResult? Compare(ParsedItem candidate, IReadOnlyDictionary<GearSlot, ParsedItem> remembered, BuildProfile profile,
                                      IReadOnlyDictionary<string, double>? resistOffset = null, bool threeRings = false)
    {
        if (GearSlots.Of(candidate) is not { } slot || slot.IsFlaskOrCharm()) return null;
        var rings = GearSlots.Rings(threeRings);
        var gear = remembered.Where(p => !p.Key.IsRing() || rings.Contains(p.Key)).ToDictionary();
        bool bySet = slot.SetSlots().Length > 0;
        var targets = slot.IsRing() ? rings : bySet ? slot.SetSlots() : [slot];
        var have = targets.Where(gear.ContainsKey).ToList();
        if (have.Count == 0)
        {
            return new GearResult(null, slot, [], [], profile.ResistCap, 0, slot.Kind());
        }
        // 기억하지 않은 반지 칸이 있으면 빈 칸이 있는 셈이라 그 칸에 끼는 것으로 본다
        if (slot.IsRing() && have.Count < rings.Length) have = [rings.First(r => !gear.ContainsKey(r))];
        var results = have.Select(s => Evaluate(candidate, s, gear, profile, resistOffset ?? new Dictionary<string, double>())).ToList();
        return bySet ? results[0] with { Also = results[1..] } : results.MaxBy(r => r.Score);
    }

    private static GearResult Evaluate(ParsedItem candidate, GearSlot slot, IReadOnlyDictionary<GearSlot, ParsedItem> gear, BuildProfile profile,
                                       IReadOnlyDictionary<string, double> offset)
    {
        var cur = gear.TryGetValue(slot, out var worn) ? GearStats.Of(worn, slot) : [];
        var next = GearStats.Of(candidate, slot);
        // 저항: 기억한 장비 전체 합계(+장비 밖 보정)에서 이 칸만 바꿨을 때. 상한을 넘는 부분은 0점.
        // 무기 세트(무기·보조 손)는 한 번에 하나만 쓴다: 2번 세트 칸을 바꿀 때만 2번 세트, 그 밖에는 1번 세트 저항을 센다(추정: 평소 1번 세트).
        Dictionary<string, double> total = [];
        foreach (var (s, item) in gear.Where(p => p.Key.SetSlots().Length == 0 || p.Key.IsSecondSet() == slot.IsSecondSet()))
        {
            foreach (var (k, x) in GearStats.Of(item, s)) if (GearStats.Elements.Contains(k)) total[k] = total.GetValueOrDefault(k) + x;
        }
        double cap = profile.ResistCap, resPoints = 0, weight = profile.WeightOf("res", slot)?.Points ?? 0;
        List<GearResult.Resist> resists = [];
        List<GearResult.Row> rows = [];
        foreach (var e in GearStats.Elements)
        {
            var name = e switch { "res.fire" => "불 저항", "res.cold" => "냉기 저항", _ => "번개 저항" };
            double a = cur.GetValueOrDefault(e), b = next.GetValueOrDefault(e);
            double before = total.GetValueOrDefault(e) + offset.GetValueOrDefault(e), after = before - a + b;
            resists.Add(new(name, before, after));
            double gain = Math.Min(after, cap) - Math.Min(before, cap);
            resPoints += gain * weight;
            if (a != b) rows.Add(new(e, name, a, b, gain * weight));
        }
        // 그 밖: 수치 차이 × 비중. DPS 는 비율(로그)로 본다.
        double score = 0;
        foreach (var k in cur.Keys.Union(next.Keys).Where(k => !GearStats.Elements.Contains(k)).Order(StringComparer.Ordinal))
        {
            double a = cur.GetValueOrDefault(k), b = next.GetValueOrDefault(k);
            if (a == b || profile.WeightOf(k, slot) is not { } w) continue;
            double pts = k != "dps" ? (b - a) * w.Points
                : a > 0 && b > 0 ? Math.Log(b / a) * 100 * w.Points : (b > a ? 100 : -100) * w.Points;
            rows.Add(new(k, w.Label, a, b, pts));
            score += pts;
        }
        score += resPoints;
        var verdict = score >= profile.VerdictPoints ? GearVerdict.Better : score <= -profile.VerdictPoints ? GearVerdict.Worse : GearVerdict.Similar;
        return new GearResult(verdict, slot, [.. rows.OrderByDescending(r => Math.Abs(r.Points))], resists, cap, score, null);
    }
}

/// <summary>내 장비(부위별 템 텍스트만 로컬 저장, 파일 모양은 맥 앱과 같음)</summary>
public sealed class MyGear
{
    public sealed record Entry(string Text, DateTime SavedAt);
    private sealed record SavedFile(int Version, Dictionary<string, Entry> Slots);

    public string? FilePath { get; }
    /// <summary>플라스크·호신부 칸만 담는 파일(my-gear.json 옆의 my-gear-flasks.json).
    /// 따로 두는 까닭: 이 칸을 모르는 예전 앱은 my-gear.json 을 자기가 아는 칸만으로 다시 쓴다.
    /// 한 파일이면 예전 앱에서 장비를 하나만 기억해도 플라스크·호신부가 사라진다.</summary>
    public string? FlaskFilePath { get; }

    private readonly Lock _gate = new();
    private readonly Dictionary<GearSlot, Entry> _slots = [];
    /// <summary>이 앱이 모르는 칸(더 새로운 앱이 쓴 것). 다시 쓸 때 그대로 남긴다</summary>
    private readonly Dictionary<(string Path, string Slot), Entry> _unknown = [];
    /// <summary>있는데 다 읽지 못한 파일. 다음에 그 파일을 쓸 때 이름을 바꿔 남긴다(그 전에는 건드리지 않음)</summary>
    private readonly List<string> _unreadable = [];
    /// <summary>이번 실행에서 이름을 바꿔 남긴 파일</summary>
    private readonly List<string> _kept = [];
    /// <summary>쓰지 못한 파일(앱을 끄면 그 파일의 칸에 새로 기억한 것이 사라짐)</summary>
    private readonly List<string> _unsaved = [];
    /// <summary>마지막으로 읽거나 쓴 파일 내용. 지금 파일이 이것과 다르면 앱 밖에서 바뀐 것이다</summary>
    private readonly Dictionary<string, byte[]> _seen = [];

    public MyGear(string? filePath)
    {
        FilePath = filePath;
        if (filePath == null) return;
        FlaskFilePath = Path.Combine(Path.GetDirectoryName(filePath)!, Path.GetFileNameWithoutExtension(filePath) + "-flasks.json");
        Sync(patient: true);
    }

    public Dictionary<GearSlot, Entry> Entries { get { lock (_gate) { Sync(); return new(_slots); } } }

    /// <summary>장비 파일에 문제가 있으면 사용자에게 보일 말. 없으면 null</summary>
    public string? Problem
    {
        get
        {
            lock (_gate)
            {
                Sync();
                static string Names(List<string> paths) => paths.Select(Path.GetFileName).OfType<string>().Join(", ");
                List<string> lines = [];
                if (_unreadable.Count > 0) lines.Add($"장비 파일을 다 읽지 못함: {Names(_unreadable)} — 다음에 기억할 때 이름을 바꿔 남김");
                if (_kept.Count > 0) lines.Add($"읽지 못한 장비 파일을 남겨 둠: {Names(_kept)}");
                if (_unsaved.Count > 0) lines.Add($"장비 파일에 쓰지 못함: {Names(_unsaved)} — 앱을 끄면 새로 기억한 것이 사라짐");
                return lines.Count == 0 ? null : lines.Join("\n");
            }
        }
    }

    public bool HasUnsaved { get { lock (_gate) return _unsaved.Count > 0; } }

    /// <summary>위 문제의 파일들(위치 열기용)</summary>
    public List<string> ProblemFiles { get { lock (_gate) return [.. _unreadable, .. _kept]; } }

    /// <summary>기억: 반지는 빈 칸 → 없으면 오래된 칸을 바꾼다. 같은 텍스트면 그대로. 돌려주는 값은 저장한 칸.
    /// 무기·보조 손은 고른 칸(chosen: 1번·2번) → 안 골랐으면 같은 텍스트가 있는 칸(그대로) → 1번.
    /// 호신부는 고른 칸(1~3) → 안 골랐으면 같은 호신부가 있는 칸(그대로) → 빈 칸 → 오래된 칸.</summary>
    /// <param name="threeRings">반지를 3개 끼면 반지 3 까지 같은 규칙으로 쓴다. 아니면 1·2 만 쓴다.</param>
    public GearSlot? Remember(string text, ParsedItem item, GearSlot? chosen = null, DateTime? now = null, bool threeRings = false)
    {
        if (GearSlots.Of(item) is not { } slot) return null;
        lock (_gate)
        {
            Sync(patient: true); // 칸을 고르기 전에: 되살린 칸을 빈 칸으로 알고 덮어쓰지 않게
            GearSlot? Holding(Func<string, bool> same, params GearSlot[] of) =>
                of.Where(s => _slots.TryGetValue(s, out var e) && same(e.Text)).Select(s => (GearSlot?)s).FirstOrDefault();
            GearSlot EmptyOrOldest(params GearSlot[] of) => of.MinBy(s => _slots.TryGetValue(s, out var e) ? e.SavedAt : DateTime.MinValue);
            if (slot.IsRing())
            {
                var rings = GearSlots.Rings(threeRings);
                if (Holding(t => t == text, rings) is { } same) return same;
                slot = EmptyOrOldest(rings);
            }
            else if (slot.SetSlots() is { Length: > 0 } sets)
            {
                if (chosen is { } c && sets.Contains(c))
                {
                    // 한 템은 한 세트에만 낀다: 다른 세트 칸에 있던 같은 보조 손은 옮긴다
                    if (c.IsOffhand()) foreach (var s in sets.Where(s => s != c && _slots.GetValueOrDefault(s)?.Text == text)) _slots.Remove(s);
                    slot = c;
                }
                else if (Holding(t => t == text, sets) is { } same) return same;
            }
            else if (slot.IsCharm())
            {
                if (chosen is { } c && c.IsCharm()) slot = c;
                else if (Holding(t => IsSame(t, text), GearSlots.Charms) is { } same) return same;
                else slot = EmptyOrOldest(GearSlots.Charms);
            }
            _slots[slot] = new Entry(text, now ?? DateTime.UtcNow);
            Save(slot.IsFlaskOrCharm());
            return slot;
        }
    }

    /// <summary>같은 플라스크·호신부인지: 쓸 때마다 바뀌는 "현재 충전량" 줄을 빼고 본다</summary>
    private static bool IsSame(string a, string b)
    {
        static IEnumerable<string> Body(string t) => t.Split(ItemParser.NewLines).Select(Text.Trim).Where(l => l.Length > 0
            && !l.StartsWith(ClientStrings.Ko.FlaskCurrent, StringComparison.Ordinal) && !l.StartsWith(ClientStrings.En.FlaskCurrent, StringComparison.Ordinal));
        return Body(a).SequenceEqual(Body(b));
    }

    /// <summary>기억하기 전에 물어야 하는 칸들(무기 1·2번, 보조 손 1·2번, 호신부 1~3). 같은 템이 이미 한 칸에 있거나 칸이 하나뿐이면 빈 목록.
    /// 같은 보조 손이라도 1번에 있고 2번이 비었으면 묻는다: 보조 손이 한 칸이던 때 기억한 2번 세트 것이 1번에 있을 수 있어 옮길 수 있게.</summary>
    public IReadOnlyList<GearSlot> SlotChoices(string text, ParsedItem item)
    {
        if (NeedsWeaponChoice(text, item)) return [GearSlot.Weapon, GearSlot.Weapon2];
        if (GearSlots.Of(item)?.IsOffhand() == true)
        {
            var all = Entries;
            var (first, second) = (all.GetValueOrDefault(GearSlot.Offhand)?.Text, all.GetValueOrDefault(GearSlot.Offhand2)?.Text);
            return second == text || (first == text && second != null) ? [] : [GearSlot.Offhand, GearSlot.Offhand2];
        }
        return GearSlots.Of(item)?.IsCharm() == true && !Entries.Any(p => p.Key.IsCharm() && IsSame(p.Value.Text, text)) ? GearSlots.Charms : [];
    }

    /// <summary>무기를 기억하기 전에 1번·2번 칸을 물어야 하는지: 무기이고 같은 텍스트가 어느 칸에도 없을 때</summary>
    public bool NeedsWeaponChoice(string text, ParsedItem item) =>
        GearSlots.Of(item)?.IsWeapon() == true && !Entries.Any(p => p.Key.IsWeapon() && p.Value.Text == text);

    public void Clear()
    {
        lock (_gate)
        {
            _slots.Clear();
            _unknown.Clear();
            _unsaved.Clear();
            foreach (bool flasks in new[] { false, true })
            {
                // 읽지 못한 파일에는 사용자가 모르는 칸이 들어 있을 수 있어 지우지 않고 남긴다
                if ((flasks ? FlaskFilePath : FilePath) is not { } path || !SetAsideIfUnreadable(path)) continue;
                try { if (File.Exists(path)) File.Delete(path); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Save(flasks); }
            }
        }
    }

    /// <summary>기억한 텍스트를 다시 읽는다(읽지 못한 것은 뺌)</summary>
    public Dictionary<GearSlot, ParsedItem> Parsed(Func<string, ParsedItem> parse)
    {
        Dictionary<GearSlot, ParsedItem> items = [];
        foreach (var (s, e) in Entries)
        {
            try { items[s] = parse(e.Text); } catch (PriceError) { }
        }
        return items;
    }

    // 파일(아래는 모두 _gate 를 쥐고 부른다)

    /// <summary>두 파일을 보고, 마지막으로 읽거나 쓴 것과 다르면 읽어 합친다(처음 켤 때, 못 읽은 파일을 앱을 켜 둔 채 되살렸을 때).
    /// 같은 칸이면 나중에 기억한 것을 남긴다. 파일은 건드리지 않는다.</summary>
    private void Sync(bool patient = false)
    {
        _kept.RemoveAll(p => !File.Exists(p));
        foreach (var path in new[] { FilePath, FlaskFilePath }.OfType<string>())
        {
            var data = Read(path, patient);
            if (data != null && _seen.TryGetValue(path, out var before) && data.AsSpan().SequenceEqual(before)) continue;
            if (data == null) _seen.Remove(path); else _seen[path] = data;
            var (slots, whole) = Decode(data);
            if (whole || !File.Exists(path)) _unreadable.Remove(path);
            else if (!_unreadable.Contains(path)) _unreadable.Add(path);
            foreach (var (k, e) in slots)
            {
                if (GearSlots.Parse(k) is { } s && s.IsFlaskOrCharm() == (path == FlaskFilePath))
                {
                    if (IsNewer(e, _slots.GetValueOrDefault(s))) _slots[s] = e;
                }
                else if (IsNewer(e, _unknown.GetValueOrDefault((path, k)))) _unknown[(path, k)] = e;
            }
        }
    }

    /// <summary>파일에는 초까지만 적히므로 초로 견준다. 같으면 파일 쪽(손으로 고친 글)</summary>
    private static bool IsNewer(Entry file, Entry? mine) => mine == null || file.SavedAt.Ticks / TimeSpan.TicksPerSecond >= mine.SavedAt.Ticks / TimeSpan.TicksPerSecond;

    /// <param name="patient">있는데 못 읽으면 잠깐(0.1초) 다시 해 본다: 백신·백업 프로그램이 잠깐 쥐고 있는 멀쩡한 파일을 못 읽은 것으로 보지 않게</param>
    private static byte[]? Read(string path, bool patient)
    {
        for (int i = 0; ; i++)
        {
            if (SafeFile.Read(path) is { } data) return data;
            if (!patient || i == 5 || !File.Exists(path)) return null;
            Thread.Sleep(20);
        }
    }

    /// <summary>칸마다 따로 본다: 한 칸이 잘못돼도 나머지 칸은 읽는다.
    /// 템 글이 없는 칸만 못 읽은 것으로 친다. 날짜만 없으면 아주 오래된 것으로 본다(글이 있으면 잃을 까닭이 없다)</summary>
    /// <returns>읽은 칸들과, 모든 칸을 읽었는지(하나라도 못 읽었으면 다시 쓸 때 그 칸을 잃는다)</returns>
    private static (Dictionary<string, Entry> Slots, bool Whole) Decode(byte[]? data)
    {
        Dictionary<string, Entry> read = [];
        bool whole = false;
        try
        {
            if (data == null) return (read, false);
            // 메모장으로 고치면 BOM 이 붙거나 UTF-16 으로 저장될 수 있다. 깨진 글자는 그 자리에서 멈춘다
            System.Text.Encoding code = data is [0xFF, 0xFE, ..] ? new System.Text.UnicodeEncoding(false, true, true)
                : data is [0xFE, 0xFF, ..] ? new System.Text.UnicodeEncoding(true, true, true) : new System.Text.UTF8Encoding(true, true);
            int skip = data.AsSpan().StartsWith(code.Preamble) ? code.Preamble.Length : 0;
            using var doc = JsonDocument.Parse(code.GetString(data, skip, data.Length - skip));
            if (doc.RootElement.Obj("slots") is not { } slots) return (read, false);
            whole = true;
            foreach (var p in slots.EnumerateObject())
            {
                try
                {
                    if (p.Value.Str("text") is { } text) { read[p.Name] = new(text, Json.Date(p.Value.Str("savedAt")) ?? DateTime.UnixEpoch); continue; }
                }
                catch (InvalidOperationException) { } // 짝이 맞지 않는 글자(\ud800)
                whole = false;
            }
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException) { whole = false; }
        return (read, whole);
    }

    /// <summary>다 읽지 못하는 파일이면 덮어쓰기 전에 이름을 바꿔 남긴다: my-gear.json → my-gear.broken-2026-12-19-143005.json</summary>
    /// <returns>남기지 못하면 false(그때는 쓰지 않는다)</returns>
    private bool SetAsideIfUnreadable(string path)
    {
        if (!File.Exists(path) || Decode(Read(path, patient: true)).Whole) return true;
        var name = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".broken-"
            + DateTime.Now.ToString("yyyy-MM-dd-HHmmss", System.Globalization.CultureInfo.InvariantCulture));
        var kept = name + ".json";
        for (int n = 2; File.Exists(kept); n++) kept = $"{name}-{n}.json";
        try { File.Move(path, kept); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        _unreadable.Remove(path);
        _kept.Add(kept);
        return true;
    }

    /// <summary>바뀐 칸이 있는 파일만 다시 쓴다</summary>
    private void Save(bool flasks)
    {
        if ((flasks ? FlaskFilePath : FilePath) is not { } path) return;
        var slots = _unknown.Where(p => p.Key.Path == path).ToDictionary(p => p.Key.Slot, p => p.Value);
        foreach (var (s, e) in _slots) if (s.IsFlaskOrCharm() == flasks) slots[s.Id()] = e;
        var data = JsonSerializer.SerializeToUtf8Bytes(new SavedFile(1, slots), Json.FileOptions);
        _unsaved.Remove(path);
        if (SetAsideIfUnreadable(path) && SafeFile.Write(path, data)) _seen[path] = data;
        else _unsaved.Add(path);
    }
}
