using System.Text.Json;
using static PriceCore.Tests.Fixture;

namespace PriceCore.Tests;

public class CoreTests
{
    private static Dictionary<string, string> Ip(string limits, string state) => new()
    {
        ["x-rate-limit-rules"] = "Ip", ["x-rate-limit-ip"] = limits, ["x-rate-limit-ip-state"] = state,
    };
    private static int WaitSeconds(Action a) => Assert.Throws<PriceError>(a).Seconds;

    [Fact]
    public void RateLimiterFollowsHeaders()
    {
        var rl = new RateLimiter();
        var t0 = Epoch(1_000_000);
        rl.Update("search", Ip("2:10:60,15:60:300", "1:10:0,1:60:0"), t0);
        Assert.Equal(new RateLimiter.Rule(2, 10, 60), rl.CurrentRules("search")[0]);
        // 서버가 1회 셌으니 한 번 더는 바로
        Assert.Equal(0, rl.Reserve("search", 3, t0));
        // 세 번째는 10초(+여유 1초) 창이 지나야 → maxWait 3초면 바로 실패
        Assert.Equal(11, WaitSeconds(() => rl.Reserve("search", 3, t0)));
        // 기다릴 수 있으면 기다릴 시간을 돌려준다
        Assert.Equal(11, rl.Reserve("search", 20, t0), 0.01);
    }

    /// <summary>서버가 알려 준 긴 창(6시간) 횟수는 짧은 창(10초)을 막지 않아야 한다</summary>
    [Fact]
    public void RateLimiterLongWindowStateDoesNotBlockShortWindow()
    {
        var rl = new RateLimiter();
        var t0 = Epoch(2_000_000);
        rl.Update("search", Ip("5:10:60,15:60:300,30:300:1800,600:21600:3600", "1:10:0,3:60:0,10:300:0,80:21600:0"), t0);
        Assert.Equal(0, rl.Reserve("search", 3, t0));
        // 가장 빠듯한 창은 10초(서버 1 + 방금 1 = 5회 중 2회 → 3회 남음). 6시간 80회는 짧은 창에 섞이지 않는다
        Assert.Equal([new RateLimiter.Headroom("search", 3, 5, 10, null)], rl.Headrooms(t0));
    }

    [Fact]
    public void BackgroundUsesAtMostAThirdOfEachWindow()
    {
        var rl = new RateLimiter();
        var t0 = Epoch(3_000_000);
        const string rules = "5:10:60,15:60:300,30:300:1800";
        rl.Update("search", Ip(rules, "0:10:0,0:60:0,0:300:0"), t0);
        Assert.True(rl.AllowsBackground("search", at: t0));
        // 10초 창 5회의 1/3 = 1.67 → 이미 1회 쓰였으면 배경은 안 보냄
        rl.Reserve("search", 0, t0);
        Assert.False(rl.AllowsBackground("search", at: t0));
        // 10초 창이 지나면 다시 됨(60초 창 15회의 1/3 = 5회 중 1회)
        Assert.True(rl.AllowsBackground("search", at: t0.AddSeconds(12)));
        // 사용자·다른 도구가 60초 창에 5회를 썼으면(서버 상태) 배경은 멈춤
        var t1 = t0.AddSeconds(20);
        rl.Update("search", Ip(rules, "0:10:0,5:60:0,5:300:0"), t1);
        Assert.False(rl.AllowsBackground("search", at: t1));
    }

    [Fact]
    public void BlockedStateStopsBackgroundAndShowsCountdown()
    {
        var rl = new RateLimiter();
        var t0 = Epoch(4_000_000);
        var later = t0.AddSeconds(10);
        rl.Update("search", Ip("5:10:60,15:60:300", "1:10:0,16:60:300"), t0);
        Assert.Equal(290, rl.BlockedRemaining(later)!.Value, 0.01);
        // 검색이 막히면 매물 받기 배경 요청도 하지 않는다
        Assert.False(rl.AllowsBackground("fetch", at: later));
        Assert.Equal(290, rl.Headrooms(later)[0].BlockedFor!.Value, 0.01);
        // 사용자 조회는 기다리지 않고 남은 초를 바로 받는다(미리보기 카운트다운)
        Assert.Equal(290, WaitSeconds(() => rl.Reserve("search", 3, later)));
        Assert.Null(rl.BlockedRemaining(t0.AddSeconds(301)));
    }

    /// <summary>짧은 Retry-After 가 상태의 더 긴 차단을 덮지 않는다</summary>
    [Fact]
    public void PenaltyKeepsLongerBlock()
    {
        var rl = new RateLimiter();
        var t0 = Epoch(5_000_000);
        rl.Update("search", Ip("30:300:1800", "31:300:1800"), t0);
        rl.Penalize("search", 60, t0);
        Assert.Equal(1800, rl.BlockedRemaining(t0)!.Value, 0.01);
    }

    /// <summary>여러 창이 함께 막히면 가장 긴 차단</summary>
    [Fact]
    public void SeveralBlockedWindowsUseLongest()
    {
        var rl = new RateLimiter();
        var t0 = Epoch(5_100_000);
        rl.Update("search", Ip("5:10:60,15:60:300", "6:10:1800,16:60:300"), t0);
        Assert.Equal(1800, rl.BlockedRemaining(t0)!.Value, 0.01);
    }

    /// <summary>Account·Ip 두 묶음이면 한 묶음의 긴 창 횟수가 다른 묶음의 짧은 창에 섞이지 않는다</summary>
    [Fact]
    public void TwoRuleGroupsDoNotMixWindows()
    {
        var rl = new RateLimiter();
        var t0 = Epoch(5_200_000);
        rl.Update("search", new Dictionary<string, string>
        {
            ["x-rate-limit-rules"] = "Account,Ip",
            ["x-rate-limit-account"] = "3:5:60,40:300:600", ["x-rate-limit-account-state"] = "1:5:0,20:300:0",
            ["x-rate-limit-ip"] = "5:10:60,15:60:300", ["x-rate-limit-ip-state"] = "1:10:0,1:60:0",
        }, t0);
        Assert.Equal(0, rl.Reserve("search", 3, t0));
    }

    /// <summary>메뉴 여유는 남은 횟수가 가장 적은 창(지금 바로 보낼 수 있는 횟수)</summary>
    [Fact]
    public void HeadroomShowsFewestLeft()
    {
        var rl = new RateLimiter();
        var t0 = Epoch(5_300_000);
        rl.Update("search", Ip("5:10:60,15:60:300,30:300:1800,600:21600:3600", "2:10:0,4:60:0,25:300:0,550:21600:0"), t0);
        var h = rl.Headrooms(t0)[0];
        Assert.Equal((3, 10.0), (h.Left, h.Period));
    }

    [Fact]
    public void CacheEntryTTL()
    {
        var c = new TtlCache<string, int>(300, 4);
        var t = DateTime.UtcNow;
        c.Set("cheap", 1, 3600, t);
        c.Set("normal", 2, now: t);
        Assert.True(c.TryGet("cheap", out var v, t.AddSeconds(3000)));
        Assert.Equal(1, v);
        Assert.False(c.TryGet("normal", out _, t.AddSeconds(301)));
    }

    [Fact]
    public void RateLimiterPenalty()
    {
        var rl = new RateLimiter();
        var now = DateTime.UtcNow;
        rl.Update("fetch", Ip("5:10:60", "6:10:60"), now);
        Assert.Equal(60, WaitSeconds(() => rl.Reserve("fetch", 100, now)));
    }

    [Fact]
    public void CacheExpiresAfterTTL()
    {
        var c = new TtlCache<string, int>(300, 2);
        var t = DateTime.UtcNow;
        c.Set("a", 1, now: t);
        Assert.True(c.TryGet("a", out _, t.AddSeconds(299)));
        Assert.False(c.TryGet("a", out _, t.AddSeconds(301)));
        c.Set("a", 1, now: t);
        c.Set("b", 2, now: t.AddSeconds(1));
        c.Set("c", 3, now: t.AddSeconds(2));
        Assert.Equal(2, c.Count);
        Assert.False(c.TryGet("a", out _, t.AddSeconds(3)), "가장 오래된 것부터 버림");
    }

    [Fact]
    public void Verdict()
    {
        var r = new VerdictRule(2, 1);
        Assert.Equal(PriceCore.Verdict.Valuable, r.Judge(1.2, 150));
        Assert.Equal(PriceCore.Verdict.Sell, r.Judge(0.1, 150));     // 15 엑잘
        Assert.Equal(PriceCore.Verdict.Trash, r.Judge(0.005, 150));  // 0.75 엑잘
        Assert.Equal(PriceCore.Verdict.Unknown, r.Judge(null, 150));
    }

    [Fact]
    public void MoneyFormat()
    {
        Assert.Equal("1.4 디바인", Money.Format(1.43, 150));
        Assert.Equal("30 엑잘", Money.Format(0.2, 150));
        Assert.Equal("1.5 엑잘", Money.Format(0.01, 150));
    }

    [Fact]
    public void RelaxDropsWeakestFilter()
    {
        var plan = new SearchPlan(null, "x", null, "securable", null, null, null,
        [
            new SearchFilter("a", "a", true, 9) { Min = 1, Enabled = true }, new SearchFilter("b", "b", true, 5) { Min = 1, Enabled = true },
        ]);
        var r = plan.Relaxed();
        Assert.Equal(["a"], r!.Filters.Where(f => f.Enabled).Select(f => f.Id));
        Assert.Null(r.Relaxed());
    }

    [Fact]
    public void NinjaNameMap()
    {
        using var json = JsonDocument.Parse("""
            {"items":[{"id":"exalted","name":"Exalted Orb"},{"id":"divine","name":"Divine Orb"}],"lines":[{"id":"exalted","primaryValue":0.0066}]}
            """);
        var m = NinjaClient.NameMap(json.RootElement);
        Assert.Equal(0.0066, m["Exalted Orb"]);
        Assert.Equal(1, m["Divine Orb"]);
    }
}
