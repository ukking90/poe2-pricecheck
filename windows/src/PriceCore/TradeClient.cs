using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PriceCore;

public sealed record League(string Id, string Text);

public sealed record SearchResult(string Id, IReadOnlyList<string> Result, int Total);

/// <summary>거래소 매물 한 건</summary>
/// <param name="Stock">화폐 일괄 거래(exchange)일 때: 이 가격에 살 수 있는 개수</param>
/// <param name="Detail">적정가 계산용 상세(장비 매물일 때만). 가격·매물은 메모리에서만 쓴다.</param>
public sealed record Listing(string Id, double Amount, string Currency, DateTime? Indexed, string Account, int? ItemLevel,
                             bool Corrupted, IReadOnlyList<string> Mods, int? Stock, ListingDetail? Detail = null);

/// <summary>매물 템의 옵션·수치(거래소 fetch 응답 item.extended·*Mods)</summary>
public sealed record ListingDetail(string BaseType, string Rarity, IReadOnlyList<ListingDetail.Mod> Mods, double? Pdps, double? Edps,
                                   double? Armour, double? Evasion, double? EnergyShield)
{
    /// <param name="Type">explicit, implicit, rune, desecrated, fractured, enchant, crafted</param>
    /// <param name="StatId">거래소 스탯 id(explicit.stat_…)</param>
    /// <param name="Value">줄의 숫자 평균(두 숫자면 평균). 굴림 범위가 음수면 음수</param>
    public sealed record Mod(string Type, string StatId, string Text, double? Value);
}

/// <summary>거래소 API(/api/trade2). 카카오 거래소와 해외 거래소가 같은 형식이다.</summary>
/// <param name="maxWait">이보다 오래 기다려야 하면 바로 실패(게임 흐름 방해 안 하게)</param>
public sealed partial class TradeClient(string host, RateLimiter limiter, Http http, Func<string?> cookie, double maxWait = 3)
{
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private string Api(string path) => $"https://{host}/api/trade2/{path}";

    public async Task<List<League>> Leagues()
    {
        var json = await Call("data", Api("data/leagues"));
        if (json.Get("result") is not { ValueKind: JsonValueKind.Array } list) throw PriceError.Api("리그 목록 형식이 다름");
        return [.. list.EnumerateArray().Where(d => d.Str("id") != null).Select(d => new League(d.Str("id")!, d.Str("text") ?? d.Str("id")!))];
    }

    public async Task<SearchResult> Search(string league, string body)
    {
        var json = await Call("search", Api($"search/{Uri.EscapeDataString(league)}"), body);
        if (json.Str("id") is not { } id) throw PriceError.Api("검색 결과 형식이 다름");
        return new SearchResult(id, [.. json.Arr("result").Select(r => r.GetString() ?? "")], json.Int("total") ?? 0);
    }

    public async Task<List<Listing>> Fetch(IEnumerable<string> ids, string queryId)
    {
        var batch = string.Join(",", ids.Take(10));
        if (batch.Length == 0) return [];
        var json = await Call("fetch", Api($"fetch/{batch}?query={queryId}"));
        return [.. json.Arr("result").Select(ListingOf).OfType<Listing>()];
    }

    /// <summary>화폐 일괄 거래 검색. want: 사려는 것(거래 태그), have: 내는 것</summary>
    public async Task<(SearchResult, List<Listing>)> Exchange(string league, string want, string have)
    {
        var body = JsonSerializer.Serialize(new
        {
            engine = "new",
            query = new { have = new[] { have }, status = new { option = "online" }, want = new[] { want } },
            sort = new { have = "asc" },
        }, Compact);
        var json = await Call("exchange", Api($"exchange/{Uri.EscapeDataString(league)}"), body);
        List<Listing> listings = [];
        if (json.Obj("result") is { } result)
        {
            foreach (var row in result.EnumerateObject())
            {
                if (row.Value.Obj("listing") is not { } listing) continue;
                var offer = listing.Arr("offers").FirstOrDefault();
                if (offer.Obj("exchange") is not { } ex || offer.Obj("item") is not { } it
                    || ex.Num("amount") is not { } pay || it.Num("amount") is not { } get || get <= 0) continue;
                listings.Add(new Listing(row.Name, pay / get, ex.Str("currency") ?? "", Json.Date(listing.Str("indexed")),
                                         listing.Obj("account")?.Str("name") ?? "", null, false, [], (int?)it.Num("stock")));
            }
        }
        return (new SearchResult(json.Str("id") ?? "", [.. listings.Select(l => l.Id)], json.Int("total") ?? listings.Count), listings);
    }

    /// <summary>거래소 웹에서 같은 검색 열기</summary>
    public string WebUrl(string league, string queryId, bool exchange = false) =>
        $"https://{host}/trade2/{(exchange ? "exchange" : "search")}/poe2/{Uri.EscapeDataString(league)}/{queryId}";

    private async Task<JsonElement> Call(string kind, string url, string? body = null)
    {
        double wait = limiter.Reserve(kind, maxWait);
        if (wait > 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(wait)).ConfigureAwait(false);
            limiter.ThrowIfBlocked(kind);
        }
        var r = await http.Send(url, body, cookie()).ConfigureAwait(false);
        limiter.Update(kind, r.Headers);
        if (r.Status == 429)
        {
            double retry = Text.Double(r.Headers.GetValueOrDefault("retry-after", "")) ?? 60;
            limiter.Penalize(kind, retry);
            throw PriceError.RateLimited((int)retry);
        }
        if (r.Json.Obj("error") is { } err) throw PriceError.Api(err.Str("message") ?? "알 수 없는 오류");
        if (r.Status is < 200 or >= 300) throw PriceError.Http(r.Status, r.Reason.ToLowerInvariant());
        return r.Json;
    }

    internal static Listing? ListingOf(JsonElement row)
    {
        if (row.Str("id") is not { } id || row.Obj("listing") is not { } listing) return null;
        var price = listing.Obj("price");
        var item = row.Obj("item") ?? default;
        List<string> mods = [];
        foreach (var key in new[] { "implicitMods", "explicitMods", "runeMods", "desecratedMods", "fracturedMods", "craftedMods" })
        {
            mods.AddRange(item.Arr(key).Select(m => m.ValueKind == JsonValueKind.String ? m.GetString() : m.Str("description"))
                .OfType<string>().Select(StripMarkup));
        }
        return new Listing(id, price?.Num("amount") ?? 0, price?.Str("currency") ?? "", Json.Date(listing.Str("indexed")),
                           listing.Obj("account")?.Str("name") ?? "", (int?)item.Num("ilvl"), item.Flag("corrupted"), mods,
                           (int?)item.Num("stackSize"), DetailOf(item));
    }

    private static readonly (string Key, string Type)[] ModKeys =
    [
        ("implicitMods", "implicit"), ("explicitMods", "explicit"), ("runeMods", "rune"), ("desecratedMods", "desecrated"),
        ("fracturedMods", "fractured"), ("enchantMods", "enchant"), ("craftedMods", "crafted"),
    ];

    /// <summary>옵션 줄마다 스탯 id·숫자를 읽는다. 옛 형식(글자만)이면 null</summary>
    private static ListingDetail? DetailOf(JsonElement item)
    {
        var ext = item.Obj("extended") ?? default;
        List<ListingDetail.Mod> mods = [];
        bool sawObject = false;
        foreach (var (key, type) in ModKeys)
        {
            foreach (var m in item.Arr(key).Where(m => m.ValueKind == JsonValueKind.Object))
            {
                sawObject = true;
                if (m.Str("description") is not { } desc || m.Str("hash") is not { } hash) continue;
                var text = StripMarkup(desc);
                var magnitudes = m.Arr("mods").FirstOrDefault().Arr("magnitudes").ToList();
                bool negative = magnitudes.Count > 0 && magnitudes.All(g => (Text.Double(g.Str("max") ?? "") ?? 0) < 0);
                double? value = AverageNumber(text);
                mods.Add(new(type, hash.StartsWith("stat.", StringComparison.Ordinal) ? hash[5..] : hash, text,
                             negative && value is { } v ? -Math.Abs(v) : value));
            }
        }
        return sawObject
            ? new ListingDetail(item.Str("baseType") ?? "", item.Str("rarity") ?? "", mods, ext.Num("pdps"), ext.Num("edps"),
                                ext.Num("ar"), ext.Num("ev"), ext.Num("es"))
            : null;
    }

    [GeneratedRegex(@"\d+(?:\.\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex Number();
    [GeneratedRegex(@"\[([^\]|]+)\|([^\]]+)\]", RegexOptions.CultureInvariant)]
    private static partial Regex NamedMarkup();
    [GeneratedRegex(@"\[([^\]]+)\]", RegexOptions.CultureInvariant)]
    private static partial Regex PlainMarkup();

    /// <summary>"냉기 피해 5~12 추가" → 8.5, "정확도 +151" → 151</summary>
    private static double? AverageNumber(string s)
    {
        var values = Number().Matches(s).Select(m => Text.Double(m.Value)).OfType<double>().ToList();
        return values.Count == 0 ? null : values.Aggregate(0.0, (a, b) => a + b) / values.Count;
    }

    /// <summary>"[Rune|Runes]" 같은 표시용 마크업을 글자만 남긴다</summary>
    private static string StripMarkup(string s) => PlainMarkup().Replace(NamedMarkup().Replace(s, "$2"), "$1");
}
