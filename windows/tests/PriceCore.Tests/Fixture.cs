using System.Text.Json;

namespace PriceCore.Tests;

internal static class Fixture
{
    public static readonly string DataDir = Path.Combine(AppContext.BaseDirectory, "data");
    public static readonly GameData Ko = GameData.Load(Path.Combine(DataDir, "ko.tsv"));
    public static readonly GameData En = GameData.Load(Path.Combine(DataDir, "en.tsv"));
    public static readonly BuildProfile Profile = BuildProfile.Load(Path.Combine(DataDir, "build-crossbow-tactician.json"));

    public static string Text(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".txt"));

    public static ParsedItem Parse(string name)
    {
        var text = Text(name);
        return new ItemParser(ClientStrings.Detect(text) == Lang.Ko ? Ko : En).Parse(text);
    }

    public static List<Listing> Listings(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".json")));
        return [.. doc.RootElement.GetProperty("result").EnumerateArray().Select(TradeClient.ListingOf).OfType<Listing>()];
    }

    public static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "poe2-pricecheck-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>네트워크를 부르면 실패하는 Pricer(시험은 저장된 자료로만)</summary>
    public static Pricer Offline(PricerConfig? config = null, string? fairFile = null, string? gearFile = null) =>
        new(DataDir, config ?? new PricerConfig(), null, fairFile, gearFile, new Http(new NoNetwork()));

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c) =>
            throw new HttpRequestException("시험에서는 네트워크를 쓰지 않음");
    }

    public static DateTime Epoch(double seconds) => DateTime.UnixEpoch.AddSeconds(seconds);

    public static ItemInfo Base(string name, string category) => new(name, name, ItemInfo.Space.Item, category, null, null);

    public static ParsedItem Item(string category, string name, IEnumerable<ParsedMod>? mods = null, Rarity rarity = Rarity.Rare, bool advanced = false) =>
        new()
        {
            Lang = Lang.En, ItemClass = category, Rarity = rarity, Name = name, BaseType = name, BaseInfo = Base(name, category),
            Mods = [.. mods ?? []], IsAdvancedCopy = advanced,
        };

    public static ParsedMod Mod(string statRef, double value, int? tier = null, ModType type = ModType.Explicit, string? tradeId = null) =>
        new(statRef.Replace("#", $"{(int)value}"), type, statRef, tradeId, value, null, null, tier, 1, false);
}

/// <summary>시험용 고정 난수(맥 앱 시험과 같은 식)</summary>
internal sealed class SplitMix(ulong state)
{
    public double Next()
    {
        state += 0x9E37_79B9_7F4A_7C15;
        ulong z = state;
        z = (z ^ (z >> 30)) * 0xBF58_476D_1CE4_E5B9;
        z = (z ^ (z >> 27)) * 0x94D0_49BB_1331_11EB;
        return ((z ^ (z >> 31)) >> 11) / (double)(1UL << 53);
    }
}
