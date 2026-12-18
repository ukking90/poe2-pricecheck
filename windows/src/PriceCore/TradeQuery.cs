using System.Text.Encodings.Web;
using System.Text.Json;

namespace PriceCore;

/// <summary>거래소 검색에 넣는 조건 하나(상세보기에서 켜고 끌 수 있음)</summary>
/// <param name="IsStat">true: 스탯 id(explicit.stat_…, pseudo.…), false: 템 속성 필터 경로 "equipment_filters.pdps"</param>
public sealed record SearchFilter(string Id, string Label, bool IsStat, int Weight)
{
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Option { get; init; }
    public bool Enabled { get; init; }
}

/// <summary>거래소 검색 계획. 같은 계획이면 같은 요청(캐시 키).</summary>
public sealed record SearchPlan(string? Name, string? Type, string? Rarity, string Status, bool? Corrupted, int? GemLevelMin,
                                int? WaystoneTierMin, IReadOnlyList<SearchFilter> Filters)
{
    public bool Equals(SearchPlan? o) =>
        o != null && (Name, Type, Rarity, Status, Corrupted, GemLevelMin, WaystoneTierMin)
            == (o.Name, o.Type, o.Rarity, o.Status, o.Corrupted, o.GemLevelMin, o.WaystoneTierMin) && Filters.SequenceEqual(o.Filters);
    public override int GetHashCode() => HashCode.Combine(Name, Type, Rarity, Status, Filters.Count);

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>거래소에 보낼 본문(열쇠 이름순). 캐시 키로도 쓴다.</summary>
    public string Body()
    {
        List<object> stats = [];
        SortedDictionary<string, SortedDictionary<string, object>> groups = new(StringComparer.Ordinal);
        void Put(string group, string key, object value)
        {
            if (!groups.TryGetValue(group, out var g)) groups[group] = g = new(StringComparer.Ordinal);
            g[key] = value;
        }
        foreach (var f in Filters.Where(f => f.Enabled))
        {
            SortedDictionary<string, object> v = new(StringComparer.Ordinal);
            if (f.Min is { } min) v["min"] = Round(min);
            if (f.Max is { } max) v["max"] = Round(max);
            if (f.Option is { } o) v["option"] = (int)o;
            if (f.IsStat)
            {
                SortedDictionary<string, object> row = new(StringComparer.Ordinal) { ["disabled"] = false, ["id"] = f.Id };
                if (v.Count > 0) row["value"] = v;
                stats.Add(row);
            }
            else
            {
                var parts = f.Id.Split('.');
                Put(parts[0], parts[1], v);
            }
        }
        if (Rarity != null) Put("type_filters", "rarity", new { option = Rarity });
        if (Corrupted is { } c) Put("misc_filters", "corrupted", new { option = c ? "true" : "false" });
        if (GemLevelMin is { } g2) Put("misc_filters", "gem_level", new { min = g2 });
        if (WaystoneTierMin is { } t) Put("map_filters", "map_tier", new { min = t });

        SortedDictionary<string, object> query = new(StringComparer.Ordinal)
        {
            ["status"] = new { option = Status },
            ["stats"] = new object[] { new { filters = stats, type = "and" } },
        };
        if (Name != null) query["name"] = Name;
        if (Type != null) query["type"] = Type;
        if (groups.Count > 0) query["filters"] = groups.ToDictionary(p => p.Key, p => new { filters = p.Value });
        return JsonSerializer.Serialize(new { query, sort = new { price = "asc" } }, Compact);
    }

    /// <summary>매물이 없을 때: 가장 덜 중요한 조건 하나를 끈 계획</summary>
    public SearchPlan? Relaxed()
    {
        var on = Filters.Where(f => f.Enabled).ToList();
        return on.Count > 1 ? Toggle(on.MinBy(f => f.Weight)!.Id, false) : null;
    }

    public SearchPlan Toggle(string id, bool enabled)
    {
        int at = Filters.ToList().FindIndex(f => f.Id == id);
        return at < 0 ? this : this with { Filters = [.. Filters.Select((f, i) => i == at ? f with { Enabled = enabled } : f)] };
    }

    public static double Round(double v) => Math.Abs(v) >= 10 ? Math.Floor(v) : Math.Floor(v * 10) / 10;
}

/// <summary>템 → 검색 계획. 희귀템은 "핵심 옵션"을 골라 자동으로 켠다.</summary>
public static class QueryBuilder
{
    private static readonly HashSet<string> WeaponCategories =
    [
        "Bow", "Crossbow", "Dagger", "Flail", "One Hand Axe", "One Hand Mace", "One Hand Sword", "Two Hand Axe", "Two Hand Mace",
        "Two Hand Sword", "Warstaff", "Spear", "Staff", "Wand", "Sceptre", "Talisman", "TrapTool",
    ];
    private static readonly HashSet<string> ArmourCategories = ["Body Armour", "Boots", "Gloves", "Helmet", "Shield", "Buckler", "Focus", "Targe"];
    public const string TotalResist = "pseudo.pseudo_total_elemental_resistance";

    /// <summary>검색 범위: 내 템 값의 몇 % 이상인 매물과 비교할지</summary>
    private const double RollRatio = 0.85;

    public static SearchPlan Plan(ParsedItem item, string status = "securable")
    {
        var plan = new SearchPlan(null, item.BaseType ?? item.Name, null, status, null, null, item.WaystoneTier, []);
        return item.Rarity switch
        {
            Rarity.Unique => plan with
            {
                Name = item.IsUnidentified ? null : item.Name, Rarity = "unique", Corrupted = item.IsCorrupted,
                Filters = [.. item.Mods.Select(m => FilterOf(m, Weight(m.StatRef))).OfType<SearchFilter>()],
            },
            Rarity.Rare => plan with { Rarity = "nonunique", Filters = KeyFilters(item, 4) },
            Rarity.Magic => plan with { Rarity = "nonunique", Filters = KeyFilters(item, 2) },
            Rarity.Normal => plan with { Rarity = "normal" },
            // 미가공 젬(희귀도가 화폐로 오는 경우)도 레벨 조건을 붙인다
            _ => plan with { Type = item.Name, GemLevelMin = item.GemLevel },
        };
    }

    private static List<SearchFilter> KeyFilters(ParsedItem item, int maxEnabled)
    {
        var category = item.BaseInfo?.Category ?? "";
        List<SearchFilter> found = [];
        HashSet<string> skip = [];

        // 무기: 피해 관련 옵션 대신 DPS 하나로
        if (WeaponCategories.Contains(category) && item.Weapon.Dps is { } dps)
        {
            double p = item.Weapon.Pdps ?? 0, e = item.Weapon.Edps ?? 0;
            var (path, label, v) = p >= e * 2 ? ("equipment_filters.pdps", "물리 DPS", p)
                : e >= p * 2 ? ("equipment_filters.edps", "원소 DPS", e) : ("equipment_filters.dps", "DPS", dps);
            found.Add(new SearchFilter(path, $"{label} {(long)v}", false, 9) { Min = v * RollRatio });
            foreach (var m in item.Mods.Where(m => IsLocalWeaponMod(m.StatRef))) skip.Add(m.StatRef!);
        }
        // 방어구: 방어 옵션 대신 최종 방어도·회피·보호막 수치로
        if (ArmourCategories.Contains(category))
        {
            bool hasMods = item.Mods.Any(m => IsLocalDefenceMod(m.StatRef) && m.Type == ModType.Explicit);
            foreach (var (path, label, value) in new[]
            {
                ("equipment_filters.ar", "방어도", item.Armour.Armour), ("equipment_filters.ev", "회피", item.Armour.Evasion),
                ("equipment_filters.es", "에너지 보호막", item.Armour.EnergyShield),
            })
            {
                if (value is { } v && v > 0)
                    found.Add(new SearchFilter(path, $"{label} {v}", false, hasMods ? 7 : 3) { Min = v * RollRatio });
            }
            foreach (var m in item.Mods.Where(m => IsLocalDefenceMod(m.StatRef))) skip.Add(m.StatRef!);
        }

        // 원소 저항은 합계(pseudo) 하나로
        double res = 0;
        foreach (var m in item.Mods)
        {
            if (m.StatRef is not { } r || m.Value is not { } v) continue;
            if (r is "#% to Fire Resistance" or "#% to Cold Resistance" or "#% to Lightning Resistance") { res += v; skip.Add(r); }
            else if (r == "#% to all Elemental Resistances") { res += v * 3; skip.Add(r); }
        }
        if (res > 0)
            found.Add(new SearchFilter(TotalResist, $"원소 저항 합계 +{(long)res}%", true, res >= 60 ? 7 : 5) { Min = res * RollRatio });

        foreach (var m in item.Mods.Where(m => !skip.Contains(m.StatRef ?? "")))
        {
            if (FilterOf(m, Weight(m.StatRef)) is { } f && found.All(x => x.Id != f.Id)) found.Add(f);
        }

        // 무게가 큰 것부터 maxEnabled 개 켬(5 이상만, 없으면 3 이상 2개까지)
        var ranked = found.OrderByDescending(f => f.Weight).ThenByDescending(f => Goodness(f, item)).ToList();
        int strong = ranked.Count(f => f.Weight >= 5);
        int on = strong > 0 ? Math.Min(strong, maxEnabled) : Math.Min(ranked.Count(f => f.Weight >= 3), Math.Min(2, maxEnabled));
        return [.. ranked.Select((f, i) => i < on ? f with { Enabled = true } : f)];
    }

    private static SearchFilter? FilterOf(ParsedMod m, int weight)
    {
        if (m.TradeId is not { } id) return null;
        var f = new SearchFilter(id, m.Text, true, weight);
        if (m.IsOption) return f with { Option = m.Value };
        if (m.Value is not { } v) return f;
        // 스킬 레벨 +2 처럼 작은 정수는 깎지 않고 그대로(1.7 같은 어색한 하한 방지)
        bool exact = Math.Abs(v) < 10 && Text.IsWhole(v);
        return m.Better > 0 ? f with { Min = exact ? v : v * RollRatio } : m.Better < 0 ? f with { Max = exact ? v : v / RollRatio } : f;
    }

    /// <summary>고급 복사로 범위를 알면 최대치에 가까울수록 높게</summary>
    private static double Goodness(SearchFilter f, ParsedItem item) =>
        f.IsStat && item.Mods.FirstOrDefault(m => m.TradeId == f.Id) is { Value: { } v, RollMin: { } lo, RollMax: { } hi } && hi > lo
            ? (v - lo) / (hi - lo) : 0.5;

    private static readonly (string Needle, int Weight)[] Rules =
    [
        ("to level of all", 10), ("movement speed", 9), ("to maximum life", 8), ("to spirit", 8),
        ("damage as extra", 7), ("critical damage bonus", 7), ("attack speed", 7), ("cast speed", 7),
        ("spell damage", 7), ("projectile damage", 7), ("to maximum energy shield", 7), ("critical hit chance", 6),
        ("rarity of items", 6), ("chaos resistance", 6), ("resistance", 6), ("increased energy shield", 6),
        ("increased armour", 5), ("increased evasion", 5), ("to armour", 5), ("to evasion", 5),
        ("elemental damage", 5), ("physical damage", 5), ("fire damage", 5), ("cold damage", 5), ("lightning damage", 5),
        ("all attributes", 5), ("maximum mana", 4), ("leech", 3), ("strength", 3), ("dexterity", 3), ("intelligence", 3),
        ("accuracy", 2), ("regeneration", 2), ("on kill", 2), ("light radius", 0), ("stun", 1),
        ("attribute requirements", 0), ("thorns", 1),
    ];

    /// <summary>옵션별 중요도(0~10). 영어 ref 기준이라 언어와 무관.
    /// simplified: 맥 앱과 같은 손으로 정한 규칙이다. 빌드별 가치를 반영하려면 빌드 통계로 가중치를 배우는 방향이 낫다.</summary>
    public static int Weight(string? statRef)
    {
        if (statRef == null) return 0;
        var r = statRef.ToLowerInvariant();
        foreach (var (needle, w) in Rules) if (r.Contains(needle, StringComparison.Ordinal)) return w;
        return 3;
    }

    public static bool IsLocalWeaponMod(string? r) =>
        r != null && (r.StartsWith("Adds # to # ", StringComparison.Ordinal) || r is "#% increased Physical Damage" or "#% increased Attack Speed");

    public static bool IsLocalDefenceMod(string? r) => r is "#% increased Armour" or "#% increased Evasion Rating"
        or "#% increased Energy Shield" or "# to Armour" or "# to Evasion Rating" or "# to maximum Energy Shield"
        or "#% increased Armour and Evasion" or "#% increased Armour and Energy Shield"
        or "#% increased Evasion and Energy Shield" or "#% increased Armour, Evasion and Energy Shield";
}
