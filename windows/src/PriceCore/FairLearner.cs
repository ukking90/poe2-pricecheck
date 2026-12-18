using System.Text.Json;

namespace PriceCore;

/// <summary>적정가 비중을 앱이 켜져 있는 동안 미리, 천천히 배운다(맥 앱 FairLearner.swift 와 같은 규칙).
/// - 순서: 빌드 관련 종류(석궁) → 많이 조회한 종류 → 주요 방어구·장신구 → 나머지 무기·방패류
/// - 한 종류 = 가격대 5개 검색 + 매물 받기 10번(약 100개), 요청 15회
/// - 사용자 조회 중이거나 끝난 지 15초 안이면 쉬고, 요청을 보내도 모든 한도 창에서 1/3 이하만 쓸 때만 보낸다
///   (검색은 20초, 매물 받기는 4초 간격 이상). 남은 2/3 는 늘 사용자 조회 몫이다.
/// - 거래소 차단(429·남은 차단초)이 보이면 하던 종류를 바로 그만두고, 차단이 풀린 뒤 10분 더 쉰다.
/// - 배운 비중은 3일 지나면 다시 배우고(오래된 것부터), 7일 지나면 버린다. 디스크에는 비중만.</summary>
public sealed class FairLearner(string? filePath)
{
    /// <summary>메뉴에서 읽는 진행 상황</summary>
    public sealed record Progress(int Learned, int Total, string? Current, string? Last);
    public sealed record Run(string TradeCategory, double Seconds, int Requests, int Samples);

    private static readonly TimeSpan RefreshAfter = TimeSpan.FromDays(3);
    /// <summary>사용자 결정(2026-12-15): 배운 비중은 7일만 보관</summary>
    private static readonly TimeSpan ExpireAfter = TimeSpan.FromDays(7);
    /// <summary>빌드 관련(석궁 전술가) — 조회 횟수보다 먼저</summary>
    internal static readonly string[] BuildPriority = ["weapon.crossbow"];
    /// <summary>그다음 기본 순서</summary>
    private static readonly string[] DefaultOrder =
    [
        "armour.boots", "armour.gloves", "armour.helmet", "armour.chest", "accessory.ring", "accessory.amulet", "accessory.belt",
        "weapon.bow", "weapon.warstaff", "weapon.spear", "weapon.sceptre", "weapon.wand", "weapon.staff", "weapon.onemace",
        "weapon.twomace", "weapon.talisman", "armour.shield", "armour.buckler", "armour.focus", "armour.quiver",
    ];
    /// <summary>가격대(엑잘 환산). 구간마다 최신 매물을 받아 값이 구간 안에 고루 퍼지게 한다.</summary>
    private static readonly (int? Lo, int? Hi)[] Bands = [(null, 5), (5, 20), (20, 80), (80, 400), (400, null)];
    private const int PerBand = 20;
    /// <summary>차단이 풀린 뒤 더 쉬는 시간(초)</summary>
    private const double BlockCooldown = 600;

    /// <summary>거래소 차단이 보여 학습을 멈춤(남은 차단초)</summary>
    public sealed class PausedException(int seconds) : Exception($"거래소 대기 {seconds}초 — 학습 멈춤")
    {
        public int Seconds { get; } = seconds;
    }

    private readonly Lock _gate = new();
    private Pricer? _pricer;
    private Dictionary<string, FairModel> _models = [];
    private Dictionary<string, int> _lookups = [];
    private readonly Dictionary<string, DateTime> _failedUntil = [];
    private readonly Dictionary<string, DateTime> _lastBackground = [];
    /// <summary>차단 뒤 학습 전체를 쉬는 때</summary>
    private DateTime _pausedUntil = DateTime.MinValue;
    private DateTime _lastUser = DateTime.MinValue;
    private int _userBusy, _requests;
    private bool _loaded;
    private CancellationTokenSource? _loop;
    private Progress _progress = new(0, FairClass.All.Count, null, null);

    public Progress State { get { lock (_gate) return _progress; } }
    /// <summary>마지막 학습 기록(측정용)</summary>
    public Run? LastRun { get; private set; }
    /// <summary>마지막 표본을 모을 때의 디바인 환산(빠른 버림 경계용, 메모리에서만)</summary>
    public double? LastExaltedPerDivine { get; private set; }
    /// <summary>false 면 사용자 양보·간격을 건너뜀(측정용 CLI). 레이트리밋은 항상 지킨다.</summary>
    public bool Polite { get; set; } = true;

    public void Attach(Pricer p) => _pricer = p;

    // 바깥에서

    public void Start(TimeSpan delay)
    {
        lock (_gate)
        {
            if (_loop != null) return;
            LoadIfNeeded();
            _loop = new CancellationTokenSource();
            var stop = _loop.Token;
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(delay, stop); await RunLoop(stop); }
                catch (OperationCanceledException) { }
            });
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _loop?.Cancel();
            _loop = null;
            if (_loaded) Save();
        }
    }

    public FairModel? Model(string tradeCategory, string league, DateTime? at = null)
    {
        var now = at ?? DateTime.UtcNow;
        lock (_gate)
        {
            LoadIfNeeded();
            DropOtherLeagues(league);
            // 실시간 검증한 바로 그 비중이 검증 파일에 있으면 그것을 쓴다(검증 파일은 CLI 가 쓰고, 앱은 읽고 다른 리그 항목만 지움).
            // 검증 결과를 다른 비중(앱이 메모리에 든 예전 것, 다시 배운 것)에 붙이지 않는다.
            if (LiveChecks(now).TryGetValue(tradeCategory, out var e) && e.League == league && e.Model?.League == league)
                return e.Model with { Live = e.Check };
            // 비중 파일 안의 검증은 쓰지 않는다: 검증은 검증 파일의 비중과 함께일 때만 인정한다.
            return _models.TryGetValue(tradeCategory, out var m) && m.League == league && now - m.FittedAt < ExpireAfter
                ? m with { Live = null } : null;
        }
    }

    // 실시간 검증 파일(fair-live.json): CLI 가 쓰고 앱은 읽는다(리그가 바뀌면 다른 리그 항목만 지움).
    // 오차 비율과 검증한 비중뿐, 가격 아님. 7일 지나면 안 씀.

    /// <param name="Model">검증한 바로 그 비중. 없으면 어느 비중을 검증했는지 몰라 쓰지 않는다.</param>
    public sealed record LiveEntry(string League, FairModel.LiveCheck Check, FairModel? Model = null);

    private (DateTime? Changed, Dictionary<string, LiveEntry> Entries) _live = (null, []);
    public string? LiveFilePath { get; } = filePath == null ? null : Path.Combine(Path.GetDirectoryName(filePath)!, "fair-live.json");

    internal Dictionary<string, LiveEntry> LiveChecks(DateTime? at = null)
    {
        var now = at ?? DateTime.UtcNow;
        lock (_gate)
        {
            if (LiveFilePath == null) return [];
            DateTime? changed = File.Exists(LiveFilePath) ? File.GetLastWriteTimeUtc(LiveFilePath) : null;
            if (changed != _live.Changed) _live = (changed, ReadLive(LiveFilePath));
            return _live.Entries.Where(p => now - p.Value.Check.CheckedAt < ExpireAfter).ToDictionary();
        }
    }

    internal static Dictionary<string, LiveEntry> ReadLive(string path) => Decode<Dictionary<string, LiveEntry>>(SafeFile.Read(path)) ?? [];

    private static T? Decode<T>(byte[]? data) where T : class
    {
        try { return data == null ? null : JsonSerializer.Deserialize<T>(data, Json.FileOptions); }
        catch (JsonException) { return null; }
    }

    /// <summary>CLI 검증 결과와 검증한 비중을 기록한다(같은 종류는 덮어씀). 기록하지 못했으면 false(잠금을 못 잡음·쓰기 실패).</summary>
    public bool RecordLive(string tradeCategory, string league, FairModel.LiveCheck check, FairModel model)
    {
        bool ok = false;
        lock (_gate)
        {
            WithLiveLock(path =>
            {
                var all = ReadLive(path);
                all[tradeCategory] = new LiveEntry(league, check, model with { Live = null });
                ok = WriteLive(path, all);
            });
        }
        return ok;
    }

    /// <summary>fair-live.json 을 읽고-고치고-쓰는 동안 다른 프로세스(앱·CLI)가 끼어들지 못하게 같은 폴더의 빈 파일 fair-live.lock 을
    /// 혼자 쓰기로 연다. 읽기만 할 때는 잠그지 않는다(쓰기는 바꿔 끼우기라 반쯤 쓴 파일을 읽지 않음).
    /// 기다림에 끝이 있다(20ms × 10번): 다른 쪽이 잠금을 쥔 채 멈춰도 앱 조회가 멈추지 않게. 못 잡으면 쓰지 않는다.</summary>
    private void WithLiveLock(Action<string> body)
    {
        if (LiveFilePath == null) return;
        for (int i = 0; i < 10; i++)
        {
            if (i > 0) Thread.Sleep(20);
            FileStream held;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LiveFilePath)!);
                held = new FileStream(Path.ChangeExtension(LiveFilePath, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            using (held) body(LiveFilePath);
            return;
        }
    }

    /// <summary>잠근 상태에서만 부른다(WithLiveLock 안).</summary>
    private bool WriteLive(string path, Dictionary<string, LiveEntry> all)
    {
        _live = (null, []);
        return Encode(all) is { } data && SafeFile.Write(path, data);
    }

    private static byte[]? Encode<T>(T value)
    {
        try { return JsonSerializer.SerializeToUtf8Bytes(value, Json.FileOptions); }
        catch (ArgumentException) { return null; } // 무한대 같은 값은 JSON 으로 못 쓴다
    }

    public void NoteLookup(string tradeCategory) { lock (_gate) _lookups[tradeCategory] = _lookups.GetValueOrDefault(tradeCategory) + 1; }
    public void UserBegan() { lock (_gate) _userBusy++; }
    public void UserEnded() { lock (_gate) { _userBusy = Math.Max(0, _userBusy - 1); _lastUser = DateTime.UtcNow; } }

    /// <summary>한 종류를 지금 배운다(CLI 측정용). 앱에서는 RunLoop 가 순서대로 부른다.</summary>
    public async Task<FairTrainer.Report> Learn(FairClass cls, string league, CancellationToken stop = default)
    {
        var t0 = DateTime.UtcNow;
        lock (_gate) { LoadIfNeeded(); _requests = 0; UpdateProgress(p => p with { Current = cls.Label }); }
        try
        {
            var samples = await Collect(cls, league, stop);
            var report = FairTrainer.Fit(samples, cls, league, null, LastExaltedPerDivine);
            lock (_gate)
            {
                LastRun = new Run(cls.TradeCategory, (DateTime.UtcNow - t0).TotalSeconds, _requests, samples.Count);
                // 다시 배운 비중에는 예전 검증을 붙이지 않는다(검증한 비중은 검증 파일에 따로 있고 7일 동안 그쪽을 쓴다)
                if (report.Model != null) { _models[cls.TradeCategory] = report.Model; Save(); }
                var current = report.Model == null ? null : Model(cls.TradeCategory, league);
                var result = current == null ? report.Reason ?? "실패"
                    : current.Live == null ? "배움(실시간 검증 전이라 적정가는 꺼 둠)"
                    : current.Usable ? "배움 · 적정가 켬" : "배움 · 적정가 꺼 둠(지금 방식보다 낫지 않음)";
                UpdateProgress(p => p with { Last = $"{cls.Label}: {result}" });
            }
            return report;
        }
        finally { lock (_gate) UpdateProgress(p => p with { Current = null }); }
    }

    /// <summary>밖에서 배운 모델을 넣는다(시험용)</summary>
    internal void Adopt(FairModel m) { lock (_gate) { LoadIfNeeded(); _models[m.TradeCategory] = m; Save(); } }

    // 순서

    private async Task RunLoop(CancellationToken stop)
    {
        while (_pricer is { } pricer)
        {
            stop.ThrowIfCancellationRequested();
            var league = pricer.Config.League;
            var now = DateTime.UtcNow;
            FairClass? cls;
            TimeSpan paused;
            lock (_gate)
            {
                DropOtherLeagues(league);
                paused = _pausedUntil - now;
                cls = NextClass(league, now);
            }
            if (paused > TimeSpan.Zero) { await Task.Delay(paused, stop); continue; }
            if (cls == null) { await Task.Delay(IdleTime(league, now), stop); continue; }
            try
            {
                var r = await Learn(cls, league, stop);
                if (r.Model == null) lock (_gate) _failedUntil[cls.TradeCategory] = DateTime.UtcNow.AddHours(6);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) when (BlockSeconds(e) is { } s)
            {
                // 차단(또는 한도에 닿아 기다려야 함): 종류 탓이 아니므로 그 종류는 벌하지 않고 전체를 쉰다
                lock (_gate)
                {
                    _pausedUntil = DateTime.UtcNow.AddSeconds(s + BlockCooldown);
                    UpdateProgress(p => p with { Last = $"거래소 대기 {(int)s}초 — 학습 멈춤, 약 {(int)((s + BlockCooldown) / 60)}분 뒤 다시" });
                }
            }
            catch (Exception e) // 무엇이든 이 종류만 한 시간 뒤로 미루고 다음으로 간다(배경 작업이 앱을 끄지 않게)
            {
                lock (_gate)
                {
                    _failedUntil[cls.TradeCategory] = DateTime.UtcNow.AddHours(1);
                    UpdateProgress(p => p with { Last = $"{cls.Label}: {e.Message}" });
                }
            }
        }
    }

    /// <summary>모두 최신이면 가장 먼저 낡는 때까지(1분~6시간) 잔다 — 할 일 없을 때 CPU 0</summary>
    private TimeSpan IdleTime(string league, DateTime now)
    {
        lock (_gate)
        {
            var next = _models.Values.Where(m => m.League == league).Select(m => m.FittedAt + RefreshAfter - now)
                .Concat(_failedUntil.Values.Select(f => f - now)).Where(t => t > TimeSpan.Zero).DefaultIfEmpty(TimeSpan.FromHours(6)).Min();
            return TimeSpan.FromSeconds(Math.Clamp(next.TotalSeconds, 60, 6 * 3600));
        }
    }

    /// <summary>리그가 바뀌면 다른 리그 비중·경계는 바로 버린다</summary>
    private void DropOtherLeagues(string league)
    {
        // 캐시로 있는지만 보고, 지울 때는 잠근 뒤 파일을 다시 읽어 그 사이 CLI 가 쓴 기록을 덮지 않는다
        if (LiveChecks().Values.Any(e => e.League != league))
        {
            WithLiveLock(path =>
            {
                var all = ReadLive(path);
                var keep = all.Where(p => p.Value.League == league).ToDictionary();
                if (keep.Count != all.Count) WriteLive(path, keep);
            });
        }
        if (_models.Values.All(m => m.League == league)) return;
        _models = _models.Where(p => p.Value.League == league).ToDictionary();
        Save();
    }

    internal static double? BlockSeconds(Exception e) => e switch
    {
        PausedException p => p.Seconds,
        PriceError { Kind: PriceError.Kinds.RateLimited } r => r.Seconds,
        _ => null,
    };

    private FairClass? NextClass(string league, DateTime now) =>
        PriorityOrder().Where(cat => !(_failedUntil.TryGetValue(cat, out var f) && f > now)
                                     && !(_models.TryGetValue(cat, out var m) && m.League == league && now - m.FittedAt < RefreshAfter))
            .Select(FairClass.OfTrade).FirstOrDefault();

    /// <summary>빌드 관련 → 많이 조회한 순 → 기본 순서</summary>
    internal List<string> PriorityOrder()
    {
        lock (_gate)
        {
            return [.. BuildPriority
                .Concat(_lookups.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key))
                .Concat(DefaultOrder).Concat(FairClass.All.Select(c => c.TradeCategory)).Distinct()];
        }
    }

    // 표본 모으기

    /// <summary>표본만 모은다</summary>
    public async Task<List<FairTrainer.Sample>> Collect(FairClass cls, string league, CancellationToken stop = default)
    {
        var pricer = _pricer ?? throw new OperationCanceledException();
        var status = pricer.Config.Status;
        // 자리가 없으면 기다리며 앞자리를 잡지 않고 바로 실패(사용자 조회 자리를 막지 않게)
        var client = pricer.Client(Lang.Ko, 1);
        var data = pricer.Store.Data(Lang.Ko);
        var rates = await pricer.Ninja.GetRates(league);
        LastExaltedPerDivine = rates.ExaltedPerDivine > 0 ? rates.ExaltedPerDivine : null;
        List<FairTrainer.Sample> samples = [];
        HashSet<string> seen = [];
        foreach (var (lo, hi) in Bands)
        {
            await WaitTurn("search", stop);
            Dictionary<string, int> price = [];
            if (lo is { } a) price["min"] = a;
            if (hi is { } b) price["max"] = b;
            var body = JsonSerializer.Serialize(new
            {
                query = new
                {
                    filters = new
                    {
                        misc_filters = new { filters = new { corrupted = new { option = "false" }, identified = new { option = "true" } } },
                        trade_filters = new { filters = new { price } },
                        type_filters = new { filters = new { category = new { option = cls.TradeCategory }, rarity = new { option = "rare" } } },
                    },
                    stats = new[] { new { filters = Array.Empty<object>(), type = "and" } },
                    status = new { option = status },
                },
                // 최신순: 싼 순이면 한 구간 매물이 모두 구간 아래 끝 값(예: 20엑잘)에 몰려 값을 배울 수 없다(실측)
                sort = new { indexed = "desc" },
            });
            lock (_gate) _requests++;
            var result = await client.Search(league, body);
            // 받은 목록(최신 순 최대 100개)에서 고르게 PerBand 개
            int step = Math.Max(1, result.Result.Count / PerBand);
            foreach (var chunk in result.Result.Where((_, i) => i % step == 0).Take(PerBand).Chunk(10))
            {
                await WaitTurn("fetch", stop);
                lock (_gate) _requests++;
                foreach (var l in await client.Fetch(chunk, result.Id))
                {
                    if (!seen.Add(l.Id) || !rates.DivineValueById.TryGetValue(l.Currency, out var unit) || l.Amount <= 0
                        || FairFeatures.ItemOf(l, data, cls) is not { } item) continue;
                    samples.Add(new FairTrainer.Sample(l.Id, item, FairFeatures.Bag(item, cls), unit * l.Amount));
                }
            }
        }
        return samples;
    }

    /// <summary>배경 요청 차례: 차단이 보이면 바로 그만두고(PausedException), 사용자가 조회 중이거나 막 끝났으면,
    /// 또는 보내면 어느 한도 창이든 1/3 을 넘으면 기다린다. 차단 확인과 1/3 규칙은 Polite=false(CLI)여도 지킨다.</summary>
    public async Task WaitTurn(string kind, CancellationToken stop = default)
    {
        var limiter = (_pricer ?? throw new OperationCanceledException()).Limiter;
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            var now = DateTime.UtcNow;
            if (limiter.BlockedRemaining(now) is { } b) throw new PausedException((int)Math.Ceiling(b));
            double wait = Polite ? PoliteWait(kind, now) : 0;
            if (wait <= 0)
            {
                if (limiter.AllowsBackground(kind, at: now)) { lock (_gate) _lastBackground[kind] = now; return; }
                wait = 5;
            }
            await Task.Delay(TimeSpan.FromSeconds(wait), stop);
        }
    }

    /// <summary>사용자에게 양보하느라 기다릴 초: 조회 중이면 5, 조회가 끝난 뒤 15초, 배경 요청끼리 검색 20초·매물 받기 4초</summary>
    internal double PoliteWait(string kind, DateTime now)
    {
        lock (_gate)
        {
            double wait = Math.Max(_userBusy > 0 ? 5 : 0, 15 - (now - _lastUser).TotalSeconds);
            if (_lastBackground.TryGetValue(kind, out var last)) wait = Math.Max(wait, (kind == "search" ? 20 : 4) - (now - last).TotalSeconds);
            return Math.Max(wait, 0);
        }
    }

    // 저장(비중만)

    private sealed record SavedFile(int Version, List<FairModel> Models, Dictionary<string, int> Lookups);

    private void LoadIfNeeded()
    {
        if (_loaded) return;
        _loaded = true;
        if (filePath == null || Decode<SavedFile>(SafeFile.Read(filePath)) is not { } f) return;
        var now = DateTime.UtcNow;
        foreach (var m in f.Models.Where(m => now - m.FittedAt < ExpireAfter)) _models[m.TradeCategory] = m;
        _lookups = f.Lookups;
        UpdateProgress(p => p);
    }

    private void Save()
    {
        if (filePath == null) return;
        var now = DateTime.UtcNow;
        _models = _models.Where(p => now - p.Value.FittedAt < ExpireAfter).ToDictionary();
        if (Encode(new SavedFile(1, [.. _models.Values.OrderBy(m => m.TradeCategory, StringComparer.Ordinal)], _lookups)) is { } data)
            SafeFile.Write(filePath, data);
        UpdateProgress(p => p);
    }

    private void UpdateProgress(Func<Progress, Progress> change) =>
        _progress = change(_progress) with { Learned = _models.Values.Count(m => m.League == _pricer?.Config.League) };
}
