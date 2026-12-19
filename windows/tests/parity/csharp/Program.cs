using System.Text.Json;
using PriceCore;
using Dict = System.Collections.Generic.Dictionary<string, object?>;

// 사용: ParityDump <cases.json> <Resources/data> <out 폴더> <스텁 포트>
var cases = JsonDocument.Parse(File.ReadAllText(args[0])).RootElement;
string dataDir = args[1], outDir = args[2];
var http = new Http(new Forward(int.Parse(args[3])));

Dictionary<string, Dict> output = [];
void Put(string group, string id, object v)
{
    if (!output.TryGetValue(group, out var g)) output[group] = g = [];
    g[id] = v;
}
Pricer New(PricerConfig c, string? fair = null, string? gear = null) => new(dataDir, c, null, fair, gear, http);

// 결과를 공통 모양으로(빈 값은 저장할 때 빠진다)

Dict? Info(ItemInfo? i) => i == null ? null : new() { ["name"] = i.Name, ["ref"] = i.Ref, ["ns"] = $"{(char)i.Ns}", ["cat"] = i.Category, ["tag"] = i.TradeTag, ["base"] = i.UniqueBase };

Dict Item(ParsedItem i) => new()
{
    ["lang"] = i.Lang.Code(), ["cls"] = i.ItemClass, ["rarity"] = i.Rarity.ToString().ToLowerInvariant(), ["name"] = i.Name, ["base"] = i.BaseType,
    ["info"] = Info(i.Info), ["baseInfo"] = Info(i.BaseInfo), ["ilvl"] = i.ItemLevel, ["req"] = i.RequiredLevel, ["stack"] = i.StackSize, ["q"] = i.Quality,
    ["gem"] = i.GemLevel, ["tier"] = i.WaystoneTier, ["corrupted"] = i.IsCorrupted, ["unid"] = i.IsUnidentified, ["mirrored"] = i.IsMirrored,
    ["pdps"] = i.Weapon.Pdps, ["edps"] = i.Weapon.Edps, ["dps"] = i.Weapon.Dps, ["crit"] = i.Weapon.CritChance, ["ar"] = i.Armour.Armour,
    ["ev"] = i.Armour.Evasion, ["es"] = i.Armour.EnergyShield, ["spirit"] = i.Armour.Spirit, ["advanced"] = i.IsAdvancedCopy, ["display"] = i.DisplayName,
    ["unknown"] = i.UnknownLines, ["candidates"] = i.UniqueCandidates.Select(c => c.Ref), ["gearSlot"] = GearSlots.Of(i)?.Id(),
    ["flask"] = i.Flask is { } f ? new Dict
    {
        ["life"] = f.Life, ["mana"] = f.Mana, ["s"] = f.Seconds, ["every"] = f.Repeats, ["used"] = f.ChargesUsed, ["max"] = f.ChargesMax, ["effects"] = f.Effects,
        ["unread"] = f.UnreadOptions, ["missing"] = f.MissingLines(i),
    } : null,
    ["mods"] = i.Mods.Select(m => new Dict
    {
        ["text"] = m.Text, ["type"] = m.Type.Id(), ["ref"] = m.StatRef, ["id"] = m.TradeId, ["v"] = m.Value, ["lo"] = m.RollMin, ["hi"] = m.RollMax,
        ["tier"] = m.Tier, ["better"] = m.Better, ["option"] = m.IsOption,
    }),
};

Dict Plan(SearchPlan p) => new()
{
    ["body"] = JsonDocument.Parse(p.Body()).RootElement,
    ["filters"] = p.Filters.Select(f => new Dict { ["id"] = f.Id, ["label"] = f.Label, ["min"] = f.Min, ["max"] = f.Max, ["option"] = f.Option, ["on"] = f.Enabled, ["w"] = f.Weight }),
};

Dict Gear(GearResult g) => new()
{
    ["verdict"] = g.Verdict?.Label(), ["slot"] = g.Slot.Id(), ["score"] = g.Score, ["missing"] = g.Missing, ["line"] = g.Line, ["cap"] = g.Cap,
    ["rows"] = g.Rows.Select(r => new Dict { ["key"] = r.Key, ["label"] = r.Label, ["a"] = r.Current, ["b"] = r.Candidate, ["p"] = r.Points }),
    ["resists"] = g.Resists.Select(r => new Dict { ["label"] = r.Label, ["before"] = r.Before, ["after"] = r.After }), ["also"] = g.Also.Select(Gear),
};

Dict? Popular(FlaskPopular? p) => p == null ? null : new() { ["title"] = p.Title, ["kinds"] = p.Kinds, ["missing"] = p.Missing, ["source"] = p.Source };
Dict Flask(FlaskResult f) => new() { ["slot"] = f.Slot.Id(), ["lines"] = f.Lines, ["missing"] = f.Missing, ["options"] = f.Options, ["popular"] = Popular(f.Popular) };
Dict Sheet(GearSheet s) => new()
{
    ["source"] = s.Source, ["problem"] = s.Problem,
    ["groups"] = s.Groups.Select(g => new Dict
    {
        ["title"] = g.Title, ["popular"] = Popular(g.Popular), ["rows"] = g.Rows.Select(r => new Dict { ["label"] = r.Label, ["name"] = r.Name, ["lines"] = r.Lines }),
    }),
};

Dict? Fair(FairStatus f, PriceQuote q) => f.Estimate is { } e
    ? new()
    {
        ["kind"] = "Ready", ["label"] = "", ["divine"] = e.Divine, ["low"] = e.Low, ["high"] = e.High, ["conf"] = e.Confidence.Label(), ["why"] = e.ConfidenceWhy,
        ["comps"] = e.Comps, ["samples"] = e.SampleCount, ["better"] = e.Improvement, ["line"] = q.FairPreviewLine(e),
        ["reasons"] = e.Reasons.Select(r => new Dict { ["label"] = r.Label, ["short"] = r.Short, ["effect"] = r.Effect, ["missing"] = r.Missing }),
    }
    : f.Kind == FairStatus.Kinds.NotApplicable ? null : new() { ["kind"] = f.Kind.ToString(), ["label"] = f.Label };

Dict Quote(PriceQuote q) => new()
{
    ["source"] = q.Source.Label(), ["divine"] = q.Divine, ["min"] = q.MinDivine, ["stack"] = q.StackDivine, ["ex"] = q.ExaltedPerDivine, ["verdict"] = q.Verdict.Label(),
    ["judged"] = q.Judged?.Label(), ["total"] = q.Total, ["query"] = q.QueryId, ["web"] = q.WebUrl == null ? null : Uri.UnescapeDataString(q.WebUrl),
    ["listings"] = q.Listings.Select(l => new Dict
    {
        ["id"] = l.Id, ["amount"] = l.Amount, ["cur"] = l.Currency, ["ilvl"] = l.ItemLevel, ["stock"] = l.Stock, ["mods"] = l.Mods,
        ["at"] = l.Indexed is { } t ? (t - DateTime.UnixEpoch).TotalSeconds : null, ["divine"] = q.ListingDivine.TryGetValue(l.Id, out var d) ? d : null,
    }),
    ["plan"] = q.Plan == null ? null : Plan(q.Plan), ["note"] = q.Note, ["cached"] = q.FromCache, ["fair"] = Fair(q.Fair, q),
    ["sale"] = q.Sale is { } s ? new Dict { ["quick"] = s.Quick, ["fair"] = s.Fair, ["est"] = s.FromEstimate } : null, ["learnedBelow"] = q.LearnedBelowExalted,
    ["gear"] = q.Gear == null ? null : Gear(q.Gear), ["flask"] = q.Flask == null ? null : Flask(q.Flask), ["check"] = q.CheckReasons, ["checkLine"] = q.CheckLine, ["relaxed"] = q.Relaxed, ["doubts"] = q.PriceDoubts,
    ["top"] = q.Top is { } top ? new Dict { ["name"] = top.Name, ["divine"] = top.Divine } : null, ["headline"] = q.Headline, ["previewSale"] = q.PreviewSale != null,
};

Dict Model(FairModel m) => new()
{
    ["cat"] = m.TradeCategory, ["n"] = m.SampleCount, ["highKeys"] = m.HighKeys, ["highW"] = m.HighWeight, ["highMean"] = m.HighMean, ["cv"] = m.CvError,
    ["base"] = m.BaselineError, ["evaluated"] = m.Evaluated, ["enabled"] = m.Enabled,
    ["features"] = m.Features.Select(f => new Dict { ["key"] = f.Key, ["scale"] = f.Scale, ["w"] = f.Weight, ["mean"] = f.Mean }),
    ["pairs"] = m.Pairs.Select(p => new Dict { ["a"] = p.A, ["b"] = p.B, ["w"] = p.Weight, ["mean"] = p.Mean }),
    ["trash"] = m.Trash?.Select(b => new Dict { ["ex"] = b.Exalted, ["score"] = b.Score, ["p"] = b.Precision, ["n"] = b.Count, ["lower"] = b.Lower }),
};

Dict Error(Exception e) => new() { ["error"] = e.Message };

// 실행

var items = cases.GetProperty("items").EnumerateArray().Select(i => (Id: i.GetProperty("id").GetString()!, Text: i.GetProperty("text").GetString()!)).ToList();
var texts = items.ToDictionary(i => i.Id, i => i.Text);
var plain = New(new PricerConfig());
foreach (var (id, text) in items)
{
    try
    {
        var p = plain.Parse(text);
        Put("1 템 읽기", id, Item(p));
        Put("2 검색 조건·요청 본문", id, Plan(QueryBuilder.Plan(p)));
    }
    catch (PriceError e) { Put("1 템 읽기", id, Error(e)); }
}

// 내 장비: 차례로 기억한 뒤 모든 템과 비교
var gearFile = Path.Combine(outDir, "my-gear.json");
var withGear = New(new PricerConfig { ResistOffset = new Dictionary<string, double> { ["res.fire"] = -20, ["res.cold"] = 13.5 } }, gear: gearFile);
foreach (var (n, x) in cases.GetProperty("gear").EnumerateArray().Index())
{
    var slot = GearSlots.Parse(x.GetProperty("slot").GetString());
    var text = x.GetProperty("text").GetString()!;
    bool ask = withGear.GearNeedsWeaponChoice(text) != null;
    Put("3 내 장비 기억·비교", $"remember-{n}", new Dict { ["slot"] = withGear.RememberGear(text, slot)?.Slot.Id() ?? "-", ["ask"] = ask });
}
Put("3 내 장비 기억·비교", "totals", withGear.GearResistTotals());
foreach (var (id, text) in items.Where(i => !i.Id.StartsWith("stress")))
    if (withGear.GearResultFor(withGear.Parse(text)) is { } r) Put("3 내 장비 기억·비교", id, Gear(r));


// 플라스크·호신부: 묶음마다 새 폴더에 차례로 기억한 뒤 모든 플라스크·호신부와 비교
var flaskItems = items.Where(i => !i.Id.StartsWith("stress")).Select(i => (i.Id, Item: plain.Parse(i.Text))).Where(i => GearSlots.Of(i.Item)?.IsFlaskOrCharm() == true).ToList();
foreach (var (n, set) in cases.GetProperty("worn").EnumerateArray().Index())
{
    var p = New(new PricerConfig(), gear: Path.Combine(outDir, "worn", $"{n}", "my-gear.json"));
    foreach (var (k, x) in set.EnumerateArray().Index())
    {
        var text = x.GetProperty("text").GetString()!;
        var ask = p.GearSlotChoices(text)?.Slots.Select(s => s.Id()) ?? [];
        Put("3b 플라스크·호신부 기억·비교", $"{n}|remember-{k}", new Dict { ["ask"] = ask, ["slot"] = p.RememberGear(text, GearSlots.Parse(x.GetProperty("slot").GetString()))?.Slot.Id() ?? "-" });
    }
    Put("3b 플라스크·호신부 기억·비교", $"{n}|sheet", Sheet(p.GearSheet()));
    foreach (var (id, item) in flaskItems) Put("3b 플라스크·호신부 기억·비교", $"{n}|{id}", Flask(p.FlaskResultFor(item)!));
}

// 요청 한도
var rl = new RateLimiter();
foreach (var (n, o) in cases.GetProperty("limiter").EnumerateArray().Index())
{
    var t = DateTime.UnixEpoch.AddSeconds(o.GetProperty("t").GetDouble());
    var kind = o.GetProperty("kind").GetString()!;
    Dict r = [];
    switch (o.GetProperty("op").GetString())
    {
        case "reserve":
            try { r["wait"] = rl.Reserve(kind, o.GetProperty("max").GetDouble(), t); } catch (PriceError e) { r["refused"] = e.Seconds; }
            break;
        case "update": rl.Update(kind, o.GetProperty("headers").Deserialize<Dictionary<string, string>>()!, t); break;
        default: rl.Penalize(kind, o.GetProperty("retry").GetDouble(), t); break;
    }
    r["background"] = rl.AllowsBackground(kind, at: t);
    r["blocked"] = rl.BlockedRemaining(t);
    r["headroom"] = rl.Headrooms(t).Select(h => new Dict { ["kind"] = h.Kind, ["left"] = h.Left, ["max"] = h.Max, ["period"] = h.Period, ["blocked"] = h.BlockedFor });
    Put("4 요청 한도(RateLimiter)", $"{n}", r);
}

foreach (var (n, m) in cases.GetProperty("money").EnumerateArray().Index())
    Put("5 값 표시·판정", $"{n}", new Dict { ["text"] = Money.Format(m[0].GetDouble(), m[1].GetDouble()), ["verdict"] = new VerdictRule().Judge(m[0].GetDouble(), m[1].GetDouble()).Label() });

// 학습: 스텁 거래소에서 표본을 모아 실제 경로로 배운다
string[] classes = ["armour.boots", "weapon.crossbow", "accessory.ring"];
var learner = New(new PricerConfig { League = "Normal.learn" }, Path.Combine(outDir, "fair-weights.json"));
learner.Fair.Polite = false;
foreach (var cat in classes)
{
    var r = await learner.Fair.Learn(FairClass.OfTrade(cat)!, "Normal.learn");
    Put("6 적정가 학습", cat, new Dict { ["samples"] = r.Samples, ["features"] = r.Features, ["pure"] = r.PureError, ["reason"] = r.Reason, ["model"] = r.Model == null ? null : Model(r.Model) });
}

// 조회: 상황마다 미리보기(두 번: 두 번째는 캐시)·상세
foreach (var scenario in cases.GetProperty("scenarios").EnumerateArray().Select(s => s.GetString()!))
{
    foreach (var (n, id) in cases.GetProperty("priced").EnumerateArray().Select(p => p.GetString()!).Index())
    {
        var league = $"{scenario}.{n}";
        var p = New(new PricerConfig { League = league }, Path.Combine(outDir, "live", league, "fair-weights.json"), gearFile);
        // 절반은 실시간 검증을 통과한 비중을 준다(적정가가 켜진 경우)
        if (n % 2 == 0 && scenario is "Normal" or "Empty" && n % 2 == 0)
        {
            foreach (var cat in classes)
            {
                if (learner.Fair.Model(cat, "Normal.learn") is not { } m) continue;
                p.Fair.RecordLive(cat, league, new(0.8, 1, n % 4 == 0 ? 20 : 5, DateTime.UtcNow), m with { League = league, Trash = [new(1, 0.3, 1, 60, 0.96)] });
            }
        }
        var item = p.Parse(texts[id]);
        foreach (var mode in new[] { "preview", "again", "detail" })
        {
            Dict v;
            try { v = Quote(mode == "detail" ? await p.Detail(item) : await p.Preview(item)); } catch (PriceError e) { v = Error(e); }
            Put($"7 시세 조회({scenario})", $"{id}|{mode}", v);
        }
    }
}
File.WriteAllBytes(Path.Combine(outDir, "out.json"), JsonSerializer.SerializeToUtf8Bytes(output));

/// <summary>모든 요청을 로컬 스텁으로 돌린다</summary>
sealed class Forward(int port) : DelegatingHandler(new SocketsHttpHandler())
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c)
    {
        r.Headers.TryAddWithoutValidation("X-Orig-Host", r.RequestUri!.Host);
        r.RequestUri = new UriBuilder(r.RequestUri) { Scheme = "http", Host = "127.0.0.1", Port = port }.Uri;
        r.Version = new Version(1, 1);
        return base.SendAsync(r, c);
    }
}
