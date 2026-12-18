using System.Text.Json;

namespace PriceCore;

/// <summary>거래소 레이트리밋. 서버가 주는 헤더를 그대로 따른다(맥 앱 RateLimiter.swift 와 같은 규칙).
///   X-Rate-Limit-Rules: Ip            (또는 "Account,Ip")
///   X-Rate-Limit-Ip: 5:10:60,15:60:300,30:300:1800   (최대 횟수:기간초:위반 시 차단초)
///   X-Rate-Limit-Ip-State: 1:10:0,1:60:0,1:300:0    (현재 횟수:기간초:남은 차단초)
/// 대기열을 길게 만들지 않고 기다릴 시간이 길면 바로 "몇 초 뒤 다시"를 알려 준다(게임 중 멈춤 방지).
/// 맥 앱보다 엄격한 점 둘: 기다리던 요청도 보내기 직전에 차단을 다시 보고(ThrowIfBlocked), 차단이 풀리는 때를 파일에 적어
/// 앱을 다시 켜도 지킨다.</summary>
public sealed class RateLimiter
{
    public readonly record struct Rule(int Max, double Period, double Penalty);

    /// <summary>메뉴 표시용: 종류별로 남은 횟수가 가장 적은 창</summary>
    /// <param name="BlockedFor">차단 중이면 남은 초</param>
    public readonly record struct Headroom(string Kind, int Left, int Max, double Period, double? BlockedFor);

    private readonly Lock _gate = new();
    /// <summary>종류(search/fetch/exchange/data)별 규칙과 보낸 시각 기록</summary>
    private readonly Dictionary<string, List<Rule>> _rules = [];
    private readonly Dictionary<string, List<DateTime>> _history = [];
    private readonly Dictionary<string, DateTime> _blockedUntil = [];
    /// <summary>서버 시계·지연 차이를 덮는 여유(초)</summary>
    private const double Slack = 1;

    private readonly string? _file;
    /// <summary>알려진 가장 긴 벌칙은 1시간이다. 컴퓨터 시계가 뒤로 바뀌어 파일의 때가 한참 뒤로 보여도 이보다 오래 막지 않는다</summary>
    private const double LongestRememberedSeconds = 2 * 3600;

    /// <param name="file">차단이 풀리는 때(종류와 시각뿐)를 적어 두는 파일. 없으면 기억하지 않는다</param>
    public RateLimiter(string? file = null)
    {
        _file = file;
        if (file == null || SafeFile.Read(file) is not { } data) return;
        var now = DateTime.UtcNow;
        try
        {
            foreach (var (kind, until) in JsonSerializer.Deserialize<Dictionary<string, DateTime>>(data, Json.FileOptions) ?? [])
                if (until > now) _blockedUntil[kind] = until < now.AddSeconds(LongestRememberedSeconds) ? until : now.AddSeconds(LongestRememberedSeconds);
        }
        catch (JsonException) { } // 깨진 파일이면 기억이 없는 것으로 본다
    }

    /// <summary>마지막으로 서버 한도 헤더를 받은 때</summary>
    public DateTime? HeardAt { get; private set; }

    /// <summary>헤더를 받기 전 첫 요청용 보수적 기본값(카카오 거래소 검색 헤더 실측값 중 가장 엄한 것들)</summary>
    private static readonly List<Rule> Defaults = [new(5, 10, 60), new(15, 60, 300), new(30, 300, 1800)];

    private List<Rule> RulesOf(string kind) => _rules.GetValueOrDefault(kind, Defaults);
    private List<DateTime> HistoryOf(string kind) => _history.TryGetValue(kind, out var h) ? h : _history[kind] = [];
    private static double Since(DateTime t, DateTime now) => (now - t).TotalSeconds;

    /// <summary>보내도 되면 기다릴 시간(초)을 돌려주고 자리를 잡는다. maxWait 보다 오래 기다려야 하면 던진다.</summary>
    public double Reserve(string kind, double maxWait, DateTime? at = null)
    {
        var now = at ?? DateTime.UtcNow;
        lock (_gate)
        {
            ThrowIfBlocked(kind, now);
            var rules = RulesOf(kind);
            double longest = rules.Count == 0 ? 0 : rules.Max(r => r.Period);
            var past = HistoryOf(kind).Where(t => Since(t, now) < longest + Slack).ToList();
            double wait = 0;
            foreach (var rule in rules)
            {
                double window = rule.Period + Slack;
                var inWindow = past.Where(t => Since(t, now) < window).Order().ToList();
                // 가장 오래된 기록이 창 밖으로 나갈 때까지
                if (inWindow.Count >= rule.Max && rule.Max > 0) wait = Math.Max(wait, window - Since(inWindow[^rule.Max], now));
            }
            if (wait > maxWait) throw PriceError.RateLimited((int)Math.Ceiling(wait));
            past.Add(now.AddSeconds(wait));
            _history[kind] = past;
            return wait;
        }
    }

    /// <summary>이 종류가 차단 중이면 던진다. 자리를 잡고 기다리던 요청도 보내기 바로 앞에서 부른다: 그사이 429 를 받았을 수 있다</summary>
    public void ThrowIfBlocked(string kind, DateTime? at = null)
    {
        var now = at ?? DateTime.UtcNow;
        lock (_gate)
        {
            if (_blockedUntil.TryGetValue(kind, out var until) && until > now)
                throw PriceError.RateLimited((int)Math.Ceiling((until - now).TotalSeconds));
        }
    }

    /// <summary>응답 헤더(열쇠는 소문자)로 규칙·상태를 맞춘다.</summary>
    public void Update(string kind, IReadOnlyDictionary<string, string> headers, DateTime? at = null)
    {
        var now = at ?? DateTime.UtcNow;
        if (!headers.TryGetValue("x-rate-limit-rules", out var names)) return;
        List<Rule> rules = [];
        List<(int Count, double Period, double Restricted)> states = [];
        foreach (var name in names.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(n => Text.Trim(n).ToLowerInvariant()))
        {
            if (!headers.TryGetValue($"x-rate-limit-{name}", out var limit)) continue;
            rules.AddRange(Parse(limit).Select(p => new Rule(p.Item1, p.Item2, p.Item3)));
            if (headers.TryGetValue($"x-rate-limit-{name}-state", out var state)) states.AddRange(Parse(state));
        }
        lock (_gate)
        {
            // 묶음(Account, Ip)과 상관없이 모든 창을 기간순으로 본다: 한 묶음의 긴 창 횟수가 다른 묶음의 짧은 창에 섞이지 않게
            double? shorter = null;
            foreach (var s in states.OrderBy(s => s.Period))
            {
                // 여러 창이 함께 막혔으면(또는 이미 더 긴 차단이 있으면) 가장 긴 것
                if (s.Restricted > 0) Block(kind, now.AddSeconds(s.Restricted));
                // 서버가 센 횟수가 우리 기록보다 많으면(다른 도구·브라우저 사용 등) 맞춰 준다.
                // 모자란 만큼은 바로 짧은 창 밖(짧은 창 길이 + 여유 전)에 둔다: 6시간 창 횟수가 10초 창을 막지 않게.
                var history = HistoryOf(kind);
                int ours = history.Count(t => Since(t, now) < s.Period + Slack);
                if (s.Count > ours)
                {
                    var when = shorter is { } sh ? now.AddSeconds(-(sh + Slack)) : now;
                    history.AddRange(Enumerable.Repeat(when, s.Count - ours));
                }
                if (shorter == null || s.Period > shorter) shorter = s.Period;
            }
            if (rules.Count > 0) _rules[kind] = rules;
            HeardAt = now;
        }
    }

    /// <summary>429 를 받았을 때</summary>
    public void Penalize(string kind, double retryAfter, DateTime? at = null)
    {
        lock (_gate) Block(kind, (at ?? DateTime.UtcNow).AddSeconds(Math.Max(retryAfter, 10)));
    }

    /// <summary>차단은 늘 더 긴 쪽으로만 합친다(짧은 Retry-After 가 상태의 긴 차단을 덮지 않게)</summary>
    private void Block(string kind, DateTime until)
    {
        if (_blockedUntil.TryGetValue(kind, out var b) && until <= b) return;
        _blockedUntil[kind] = until;
        if (_file != null) SafeFile.Write(_file, JsonSerializer.SerializeToUtf8Bytes(_blockedUntil, Json.FileOptions));
    }

    public List<Rule> CurrentRules(string kind) { lock (_gate) return [.. RulesOf(kind)]; }

    /// <summary>배경 요청 하나를 보내도 모든 창에서 한도의 share(기본 1/3) 이하만 쓰는지.
    /// 사용자·다른 도구가 쓴 횟수(서버 상태로 맞춘 것)까지 센다. 남은 2/3 는 늘 사용자 조회 몫. 어느 종류든 차단 중이면 false.</summary>
    public bool AllowsBackground(string kind, double share = 1.0 / 3, DateTime? at = null)
    {
        var now = at ?? DateTime.UtcNow;
        lock (_gate)
        {
            if (Blocked(now) != null) return false;
            var past = HistoryOf(kind);
            return RulesOf(kind).All(r => past.Count(t => Since(t, now) < r.Period + Slack) + 1 <= r.Max * share + 1e-9);
        }
    }

    /// <summary>어느 종류든 차단(서버 상태의 남은 차단초 또는 429) 중이면 가장 긴 남은 초</summary>
    public double? BlockedRemaining(DateTime? at = null) { lock (_gate) return Blocked(at ?? DateTime.UtcNow); }

    private double? Blocked(DateTime now) =>
        _blockedUntil.Values.Select(u => (double?)(u - now).TotalSeconds).Where(s => s > 0).DefaultIfEmpty(null).Max();

    /// <summary>종류별로 남은 횟수가 가장 적은 창(같으면 짧은 창) = 지금 바로 보낼 수 있는 횟수. 서버 규칙을 받은 종류만.</summary>
    public List<Headroom> Headrooms(DateTime? at = null)
    {
        var now = at ?? DateTime.UtcNow;
        lock (_gate)
        {
            return [.. _rules.OrderBy(p => p.Key, StringComparer.Ordinal).Where(p => p.Value.Count > 0).Select(p =>
            {
                var past = HistoryOf(p.Key);
                double? blocked = _blockedUntil.TryGetValue(p.Key, out var until) && until > now ? (until - now).TotalSeconds : null;
                return p.Value
                    .Select(r => new Headroom(p.Key, Math.Max(0, r.Max - past.Count(t => Since(t, now) < r.Period + Slack)), r.Max, r.Period, blocked))
                    .OrderBy(h => h.Left).ThenBy(h => h.Period).First();
            })];
        }
    }

    private static IEnumerable<(int, double, double)> Parse(string s)
    {
        foreach (var part in s.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = part.Split(':', StringSplitOptions.RemoveEmptyEntries).Select(Text.Trim).ToList();
            if (f.Count >= 3 && Text.Int(f[0]) is { } a && Text.Double(f[1]) is { } b && Text.Double(f[2]) is { } c) yield return (a, b, c);
        }
    }
}
