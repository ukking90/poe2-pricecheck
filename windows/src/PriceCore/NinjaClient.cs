using System.Text.Json;

namespace PriceCore;

/// <summary>poe.ninja PoE2 시세(시간 단위로 모은 값). 화폐·고유템 "즉시 시세"에 쓴다.
/// 필요한 분류 하나만 받고, 받은 값은 메모리에만 5분 둔다.</summary>
public sealed class NinjaClient(Http http, double ttl = 300)
{
    private static readonly string[] ExchangeTypes =
    [
        "Currency", "Fragments", "Abyss", "UncutGems", "LineageSupportGems", "Essences", "Ultimatum", "Idols", "Runes", "Ritual",
        "Expedition", "Delirium", "Breach", "Verisium",
    ];
    private static readonly string[] UniqueTypes =
    [
        "UniqueWeapons", "UniqueArmours", "UniqueAccessories", "UniqueFlasks", "UniqueCharms", "UniqueJewels", "UniqueTablets",
        "UniqueSanctumRelics",
    ];

    /// <param name="ExaltedPerDivine">1 디바인 = ExaltedPerDivine 엑잘</param>
    /// <param name="DivineValueById">거래소 화폐 id(exalted, chaos, alch…) → 디바인 값</param>
    public sealed record Rates(double ExaltedPerDivine, double ChaosPerDivine, IReadOnlyDictionary<string, double> DivineValueById);

    internal sealed record UniqueLine(string BaseType, bool Corrupted, double Value, int Listings);

    private readonly TtlCache<string, Dictionary<string, double>> _exchange = new(ttl, 16);
    private readonly TtlCache<string, Dictionary<string, List<UniqueLine>>> _unique = new(ttl, 4);
    private readonly TtlCache<string, Rates> _rates = new(ttl, 2);

    private async Task<JsonElement> Get(string path, string league, string type)
    {
        var r = await http.Send($"https://poe.ninja/poe2/api/economy/{path}/overview?league={Uri.EscapeDataString(league)}&type={type}")
            .ConfigureAwait(false);
        return r.Status == 200 ? r.Json : throw PriceError.Http(r.Status, "poe.ninja");
    }
    private Task<JsonElement> GetExchange(string type, string league) => Get("exchange/current", league, type);

    // 화폐 비율

    public async Task<Rates> GetRates(string league)
    {
        if (_rates.TryGet(league, out var cached)) return cached;
        var json = await GetExchange("Currency", league);
        var core = json.Obj("core")?.Obj("rates");
        double ex = core?.Num("exalted") ?? 0, chaos = core?.Num("chaos") ?? 0;
        Dictionary<string, double> byId = new() { ["divine"] = 1 };
        foreach (var line in json.Arr("lines")) if (line.Str("id") is { } id && line.Num("primaryValue") is { } v) byId[id] = v;
        if (ex > 0) byId["exalted"] = 1 / ex;
        if (chaos > 0) byId["chaos"] = 1 / chaos;
        var r = new Rates(ex, chaos, byId);
        _rates.Set(league, r);
        _exchange.Set($"{league}|Currency", NameMap(json));
        return r;
    }

    // 화폐류 단가(디바인)

    /// <param name="itemRef">영어 이름</param>
    /// <param name="category">아이템 사전 분류(가장 그럴듯한 분류부터 받는다)</param>
    public async Task<double?> ExchangePrice(string itemRef, string? category, bool isGem, string league)
    {
        string[] first = category switch
        {
            "Omen" => ["Ritual"],
            "SoulCore" => ["Runes", "Ultimatum", "Idols"],
            "UncutSkillGem" => ["UncutGems"],
            "MapFragment" or "PinnacleKey" or "VaultKey" or "Breachstone" => ["Fragments"],
            "Currency" => ["Currency", "Essences", "Breach", "Delirium", "Expedition", "Verisium", "Abyss"],
            _ => isGem ? ["LineageSupportGems"] : ["Currency"],
        };
        // 그럴듯한 분류부터 하나씩, 없으면 나머지는 한꺼번에 받아 본다(미리보기를 빠르게)
        foreach (var type in first) if ((await ExchangeMap(type, league)).TryGetValue(itemRef, out var v)) return v;
        var rest = await Task.WhenAll(ExchangeTypes.Except(first).Select(async t =>
        {
            try { return (await ExchangeMap(t, league)).TryGetValue(itemRef, out var v) ? (double?)v : null; }
            catch (PriceError) { return null; }
        }));
        return rest.FirstOrDefault(v => v != null);
    }

    private async Task<Dictionary<string, double>> ExchangeMap(string type, string league)
    {
        var key = $"{league}|{type}";
        if (_exchange.TryGet(key, out var cached)) return cached;
        var map = NameMap(await GetExchange(type, league));
        _exchange.Set(key, map);
        return map;
    }

    internal static Dictionary<string, double> NameMap(JsonElement json)
    {
        Dictionary<string, string> nameById = [];
        foreach (var it in json.Arr("items")) if (it.Str("id") is { } id && it.Str("name") is { } name) nameById[id] = name;
        Dictionary<string, double> map = [];
        foreach (var line in json.Arr("lines"))
        {
            if (line.Str("id") is { } id && line.Num("primaryValue") is { } v && nameById.TryGetValue(id, out var name)) map[name] = v;
        }
        if (nameById.ContainsKey("divine")) map.TryAdd("Divine Orb", 1);
        return map;
    }

    // 고유템(디바인)

    /// <param name="Ambiguous">같은 이름 중 값이 갈리는 변형이 있었는지</param>
    public sealed record UniquePrice(double Value, int Listings, bool Ambiguous);

    public async Task<UniquePrice?> GetUniquePrice(string itemRef, string? baseRef, string? category, bool corrupted, string league)
    {
        var guess = UniqueType(category);
        foreach (var type in (guess == null ? [] : new[] { guess }).Concat(UniqueTypes.Where(t => t != guess)))
        {
            var lines = Matching(await UniqueMap(type, league), itemRef, baseRef, corrupted);
            if (lines.Count == 0) continue;
            // 매물이 많은 줄을 대표로
            var best = lines.MaxBy(l => l.Listings)!;
            return new UniquePrice(best.Value, best.Listings, lines.Max(l => l.Value) / Math.Max(lines.Min(l => l.Value), 0.0001) > 2);
        }
        return null;
    }

    /// <summary>같은 이름 중 베이스·타락 여부가 맞는 줄(맞는 줄이 없으면 그 조건은 보지 않음)</summary>
    private static List<UniqueLine> Matching(Dictionary<string, List<UniqueLine>> map, string itemRef, string? baseRef, bool corrupted)
    {
        if (!map.TryGetValue(itemRef, out var lines)) return [];
        if (baseRef != null && lines.Where(l => l.BaseType == baseRef).ToList() is { Count: > 0 } sameBase) lines = sameBase;
        if (lines.Where(l => l.Corrupted == corrupted).ToList() is { Count: > 0 } sameCorrupt) lines = sameCorrupt;
        return lines;
    }

    /// <summary>미감정 고유의 후보(refs) 중 poe.ninja 값이 가장 높은 것. 변형이 여럿이면 가장 높은 줄(과소평가 방지).
    /// 가볍게: 베이스 분류에 맞는 고유 목록 하나만 본다(받은 목록은 5분 메모리 캐시).</summary>
    /// <param name="cachedOnly">메모리에 받아 둔 목록만 본다(요청 없음, 없으면 null)</param>
    public async Task<(string Ref, double Value)?> TopUnique(IEnumerable<string> refs, string? baseRef, string? category, bool corrupted,
                                                             string league, bool cachedOnly = false)
    {
        if (UniqueType(category) is not { } type) return null;
        if (_unique.TryGet($"{league}|{type}", out var map)) return Top(map, refs, baseRef, corrupted);
        return cachedOnly ? null : Top(await UniqueMap(type, league), refs, baseRef, corrupted);
    }

    internal static (string Ref, double Value)? Top(Dictionary<string, List<UniqueLine>> map, IEnumerable<string> refs, string? baseRef, bool corrupted)
    {
        (string Ref, double Value)? best = null;
        foreach (var r in refs)
        {
            var lines = Matching(map, r, baseRef, corrupted);
            if (lines.Count > 0 && lines.Max(l => l.Value) is var v && v > (best?.Value ?? -1)) best = (r, v);
        }
        return best;
    }

    private async Task<Dictionary<string, List<UniqueLine>>> UniqueMap(string type, string league)
    {
        var key = $"{league}|{type}";
        if (_unique.TryGet(key, out var cached)) return cached;
        var json = await Get("stash/current/item", league, type);
        Dictionary<string, List<UniqueLine>> map = [];
        foreach (var line in json.Arr("lines"))
        {
            if (line.Str("name") is not { } name || line.Num("primaryValue") is not { } v) continue;
            if (!map.TryGetValue(name, out var list)) map[name] = list = [];
            list.Add(new UniqueLine(line.Str("baseType") ?? "", line.Flag("corrupted"), v, line.Int("listingCount") ?? 0));
        }
        _unique.Set(key, map);
        return map;
    }

    private static string? UniqueType(string? category) => category switch
    {
        "Bow" or "Crossbow" or "Dagger" or "Flail" or "One Hand Axe" or "One Hand Mace" or "One Hand Sword" or "Two Hand Axe"
            or "Two Hand Mace" or "Two Hand Sword" or "Warstaff" or "Spear" or "Staff" or "Wand" or "Sceptre" or "Talisman"
            or "TrapTool" => "UniqueWeapons",
        "Body Armour" or "Boots" or "Gloves" or "Helmet" or "Shield" or "Buckler" or "Focus" or "Quiver" or "Targe" => "UniqueArmours",
        "Amulet" or "Ring" or "Belt" => "UniqueAccessories",
        "Flask" => "UniqueFlasks",
        "Charm" => "UniqueCharms",
        "Jewel" => "UniqueJewels",
        "Relic" => "UniqueSanctumRelics",
        "TowerAugment" => "UniqueTablets",
        _ => null,
    };
}
