using System.Net;
using System.Text;
using System.Text.Json;

/// <summary>저장해 둔 응답만 주는 거래소·poe.ninja</summary>
internal sealed class Stub : HttpMessageHandler
{
    private static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private static readonly JsonElement Saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(Dir, "responses.json"))).RootElement;

    /// <summary>답을 늦추는 시간(ms)</summary>
    public static int Delay;
    /// <summary>마지막 검색 본문</summary>
    public static string LastSearch { get; private set; } = "";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c)
    {
        if (Delay > 0) await Task.Delay(Delay, c);
        var path = Uri.UnescapeDataString(r.RequestUri!.AbsolutePath);
        var body = r.Content == null ? "" : await r.Content.ReadAsStringAsync(c);
        if (path.Contains("/search/")) LastSearch = body;
        string set = body.Contains("석궁") || path.Contains("crossbow") ? "crossbow" : "boots";
        string json;
        if (r.RequestUri.Host == "poe.ninja")
            json = Saved.GetProperty("ninja").TryGetProperty(r.RequestUri.Query.Split("type=")[^1], out var n) ? n.GetRawText() : """{"lines":[],"items":[]}""";
        else if (path.EndsWith("leagues")) json = Saved.GetProperty("leagues").GetRawText();
        else if (path.Contains("/exchange/")) json = Saved.GetProperty("exchange").GetRawText();
        else
        {
            var saved = File.ReadAllText(Path.Combine(Dir, $"kakao_fetch_{set}.json"));
            json = path.Contains("/fetch/") ? saved
                : JsonSerializer.Serialize(new { id = "STUB", total = 41, result = new[] { $"{set}-1", $"{set}-2", $"{set}-3" } });
        }
        var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        resp.Headers.Add("X-Rate-Limit-Rules", "Ip");
        resp.Headers.Add("X-Rate-Limit-Ip", "5:10:60,15:60:300,30:300:1800");
        resp.Headers.Add("X-Rate-Limit-Ip-State", "1:10:0,1:60:0,1:300:0");
        return resp;
    }
}
