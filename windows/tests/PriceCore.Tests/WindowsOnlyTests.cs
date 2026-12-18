using System.Net;
using System.Text;

namespace PriceCore.Tests;

/// <summary>맥 시험에는 없는 것: C# 로 옮기며 새로 생긴 조각</summary>
public class WindowsOnlyTests
{
    /// <summary>printf("%.1f") 와 같은 반올림. 딱 절반은 짝수 쪽, 2.45 처럼 이진수로 조금 큰·작은 값은 실제 값대로</summary>
    [Theory]
    [InlineData(2.25, 1, "2.2")]
    [InlineData(2.35, 1, "2.4")]
    [InlineData(2.45, 1, "2.5")]
    [InlineData(0.125, 2, "0.12")]
    [InlineData(0.375, 2, "0.38")]
    [InlineData(0.15, 1, "0.1")]
    [InlineData(-0.04, 1, "-0.0")]
    [InlineData(1234.5, 0, "1234")]
    [InlineData(0.004999, 2, "0.00")]
    public void FixedMatchesPrintf(double v, int digits, string want) => Assert.Equal(want, Text.Fixed(v, digits));

    private sealed class Redirect(string to) : HttpMessageHandler
    {
        public readonly List<(string Url, bool Cookie)> Seen = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c)
        {
            Seen.Add((r.RequestUri!.ToString(), r.Headers.Contains("Cookie")));
            var resp = new HttpResponseMessage(Seen.Count == 1 ? HttpStatusCode.Found : HttpStatusCode.OK) { Content = new StringContent("{\"a\":1}") };
            if (Seen.Count == 1) resp.Headers.Location = new Uri(to, UriKind.RelativeOrAbsolute);
            return Task.FromResult(resp);
        }
    }

    /// <summary>로그인 쿠키는 처음 부른 주소에만 보낸다</summary>
    [Fact]
    public async Task CookieIsNotSentToAnotherHost()
    {
        var other = new Redirect("https://elsewhere.example/x");
        Assert.Equal(1, (await new Http(other).Send("https://poe.kakaogames.com/a", cookie: "secret")).Json.Num("a"));
        Assert.Equal([("https://poe.kakaogames.com/a", true), ("https://elsewhere.example/x", false)], other.Seen);

        var same = new Redirect("/b");
        await new Http(same).Send("https://poe.kakaogames.com/a", cookie: "secret");
        Assert.Equal(("https://poe.kakaogames.com/b", true), same.Seen[^1]);

        var plain = new Redirect("http://poe.kakaogames.com/a");
        await Assert.ThrowsAsync<PriceError>(() => new Http(plain).Send("https://poe.kakaogames.com/a", cookie: "secret"));
        Assert.Single(plain.Seen);
    }

    /// <summary>다른 쪽이 읽고 있어도 바꿔 끼우기가 되고, 임시 파일이 남지 않는다</summary>
    [Fact]
    public void SafeFileReplacesWhole()
    {
        var path = Path.Combine(Fixture.TempDir(), "x.json");
        Assert.Null(SafeFile.Read(path));
        Assert.True(SafeFile.Write(path, [1, 2, 3]));
        Assert.True(SafeFile.Write(path, [4]));
        Assert.Equal([4], SafeFile.Read(path)!);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    // 호출 제한: 맥 앱보다 엄격하게 한 것

    /// <summary>검색은 저장된 응답, 정한 때부터는 429</summary>
    private sealed class Trade : HttpMessageHandler
    {
        public int Sent;
        public Func<int, bool> Limited = _ => false;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c)
        {
            bool limited = Limited(Interlocked.Increment(ref Sent));
            var resp = new HttpResponseMessage(limited ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"q","result":[],"total":3}""", Encoding.UTF8, "application/json"),
            };
            if (limited) resp.Headers.Add("Retry-After", "300");
            resp.Headers.Add("X-Rate-Limit-Rules", "Ip");
            resp.Headers.Add("X-Rate-Limit-Ip", "1:1:60");
            resp.Headers.Add("X-Rate-Limit-Ip-State", "1:1:0");
            return Task.FromResult(resp);
        }
    }

    /// <summary>자리를 잡고 기다리던 요청은 그사이 429 를 받으면 보내지 않는다(맥 앱에는 아직 있는 문제)</summary>
    [Fact]
    public async Task WaitingRequestIsDroppedWhenBlockedMeanwhile()
    {
        var trade = new Trade();
        var limiter = new RateLimiter();
        var client = new TradeClient("poe.kakaogames.com", limiter, new Http(trade), () => null, maxWait: 10);
        await client.Search("L", "{}");
        var waiting = client.Search("L", "{}"); // 1초에 한 번이라 기다린다
        Assert.False(waiting.IsCompleted);
        limiter.Penalize("search", 300);
        Assert.Equal(PriceError.Kinds.RateLimited, (await Assert.ThrowsAsync<PriceError>(() => waiting)).Kind);
        Assert.Equal(1, trade.Sent);
    }

    /// <summary>차단은 앱을 다시 켜도 기억한다. 켤 때마다 요청이 하나씩 더 나가지 않는다</summary>
    [Fact]
    public async Task BlockIsRememberedAcrossRestart()
    {
        var file = Path.Combine(Fixture.TempDir(), "trade-wait.json");
        var trade = new Trade { Limited = _ => true };
        for (int start = 0; start < 5; start++)
        {
            var p = new Pricer(Fixture.DataDir, new PricerConfig(), http: new Http(trade), limitFile: file);
            await Assert.ThrowsAsync<PriceError>(() => p.Leagues());
            Assert.InRange(p.Limiter.BlockedRemaining()!.Value, 290, 300);
        }
        Assert.Equal(1, trade.Sent);
        Assert.DoesNotContain("http", File.ReadAllText(file)); // 종류와 시각뿐
    }

    /// <summary>지난 차단·깨진 파일은 막지 않고, 시계가 바뀌어 한참 뒤로 보이는 차단은 두 시간까지만</summary>
    [Fact]
    public void RememberedBlockIsSane()
    {
        var file = Path.Combine(Fixture.TempDir(), "trade-wait.json");
        double? Load(string text) { File.WriteAllText(file, text); return new RateLimiter(file).BlockedRemaining(); }
        static string At(DateTime t) => t.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Null(Load($"{{\"search\":\"{At(DateTime.UtcNow.AddMinutes(-1))}\"}}"));
        Assert.Null(Load("{깨짐"));
        Assert.InRange(Load($"{{\"search\":\"{At(DateTime.UtcNow.AddMinutes(10))}\"}}")!.Value, 595, 600);
        Assert.InRange(Load($"{{\"search\":\"{At(DateTime.UtcNow.AddDays(900))}\"}}")!.Value, 7190, 7200);
    }

    // Swift 와 같지만 어느 시험도 잡지 못하던 값(독립 검증 9번)

    /// <summary>싼 템(기준 이하)은 설정 시간, 그 밖은 5분 동안 미리보기 캐시에 둔다</summary>
    [Fact]
    public async Task CheapItemsStayLongerInPreviewCache()
    {
        static PriceQuote Worth(double exalted) => new() { Source = QuoteSource.Trade, Divine = exalted / 100, ExaltedPerDivine = 100 };
        var cfg = new PricerConfig { League = "L", CheapExalted = 1, CheapCacheMinutes = 60 };
        var p = Fixture.Offline(cfg);
        Assert.Equal(3600, p.CacheSeconds(Worth(1), cfg));
        Assert.Equal(300, p.CacheSeconds(Worth(1.01), cfg));
        Assert.Equal(1200, p.CacheSeconds(Worth(1), cfg with { CheapCacheMinutes = 20 }));
        Assert.Equal(300, p.CacheSeconds(Worth(1), cfg with { CheapCacheMinutes = 1 })); // 5분보다 짧아지지는 않는다
        Assert.Equal(300, p.CacheSeconds(new PriceQuote { Source = QuoteSource.Trade, ExaltedPerDivine = 100 }, cfg)); // 값을 모르면 5분

        // 조회한 결과가 정말 그 시간 동안 캐시에 있는지
        var item = Fixture.Parse("ko_currency_divine");
        foreach (var (price, kept) in new[] { (0.002, true), (0.5, false) })
        {
            var one = new Pricer(Fixture.DataDir, cfg, http: new Http(new Ninja(price)));
            await one.Preview(item);
            Assert.Equal(kept, one.PreviewCache.TryGet(Pricer.PreviewKey(item, cfg), out _, DateTime.UtcNow.AddSeconds(3000)));
        }
    }

    /// <summary>poe.ninja 화폐 시세 하나(디바인 오브의 값을 price 로)</summary>
    private sealed class Ninja(double price) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"core":{"rates":{"exalted":100,"chaos":10}},"items":[{"id":"x","name":"Divine Orb"}],"lines":[{"id":"x","primaryValue":PRICE}]}"""
                    .Replace("PRICE", price.ToString(System.Globalization.CultureInfo.InvariantCulture))),
            });
    }

    /// <summary>배경 학습은 사용자 조회 중에는 쉬고, 끝난 뒤 15초 더 쉰다. 배경 요청끼리는 검색 20초·매물 받기 4초 간격</summary>
    [Fact]
    public async Task LearnerYieldsToUser()
    {
        var p = Fixture.Offline();
        Assert.Equal(0, p.Fair.PoliteWait("search", DateTime.UtcNow));
        p.Fair.UserBegan();
        Assert.Equal(5, p.Fair.PoliteWait("search", DateTime.UtcNow));
        p.Fair.UserEnded();
        var ended = DateTime.UtcNow;
        Assert.Equal(15, p.Fair.PoliteWait("search", ended), 0.5);
        Assert.Equal(1, p.Fair.PoliteWait("fetch", ended.AddSeconds(14)), 0.5);
        Assert.Equal(0, p.Fair.PoliteWait("search", ended.AddSeconds(15.1)));

        var q = Fixture.Offline();
        await q.Fair.WaitTurn("search");
        await q.Fair.WaitTurn("fetch");
        var sent = DateTime.UtcNow;
        Assert.Equal(20, q.Fair.PoliteWait("search", sent), 0.5);
        Assert.Equal(4, q.Fair.PoliteWait("fetch", sent), 0.5);
        Assert.Equal(0, q.Fair.PoliteWait("fetch", sent.AddSeconds(4.1)));
    }

    /// <summary>실제로 기다리는지: 조회 직후에는 배경 요청 차례가 오지 않는다</summary>
    [Fact]
    public async Task LearnerTurnDoesNotComeRightAfterUser()
    {
        var p = Fixture.Offline();
        p.Fair.UserBegan();
        p.Fair.UserEnded();
        using var stop = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => p.Fair.WaitTurn("search", stop.Token));
    }
}
