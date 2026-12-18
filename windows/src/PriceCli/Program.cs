using PriceCore;

// 사용: pricecheck-cli <템 텍스트 파일> [리그] [--detail]
//       pricecheck-cli --fair weapon.crossbow,armour.boots [--eval 20] [--save] [--fast]
//   적정가 비중 학습을 앱과 같은 방식으로 실제로 돌려 시간·요청 수·오차를 잰다.
//   --eval N: 표본의 1/5 을 떼어 두고, 그중 N개로 지금 방식 vs 적정가를 실시간 매물로 비교(템마다 검색·매물 받기 1번씩)
//   --save: 결과를 앱 설정 폴더(%APPDATA%\PoE2PriceCheck)에 저장. 검증을 통과한 종류만 앱에서 적정가가 켜진다(7일)
//   --fast: 사용자 양보·간격 없이(레이트리밋, 한도 창 1/3 규칙, 차단 시 멈춤은 지킴)
// 실제 거래소·poe.ninja 에 조회한다(레이트리밋 지킴). 로그인 쿠키는 쓰지 않는다.
Console.OutputEncoding = System.Text.Encoding.UTF8;
var dataDir = Path.Combine(AppContext.BaseDirectory, "data");
// 앱과 같은 파일에 거래소 차단이 풀리는 때를 적는다: 앱이 차단된 동안 이 도구가 더 부르지 않게
var limitFile = Path.Combine(UserFolder.Path, "trade-wait.json");
try
{
    if (args is ["--fair", var names, ..]) { await Fair(names.Split(',', StringSplitOptions.RemoveEmptyEntries)); return 0; }
    if (args.Length == 0 || !File.Exists(args[0]))
    {
        Console.WriteLine("사용: pricecheck-cli <템 텍스트 파일> [리그] [--detail]\n      pricecheck-cli --fair <종류,…> [--eval N] [--save] [--fast]");
        return 2;
    }
    await Price(File.ReadAllText(args[0]));
    return 0;
}
catch (Exception e) when (e is PriceError or FairLearner.PausedException)
{
    Console.WriteLine($"오류: {e.Message}");
    return 1;
}

async Task Price(string text)
{
    var pricer = new Pricer(dataDir, new PricerConfig(), limitFile: limitFile);
    var item = pricer.Parse(text);
    var league = args.Length >= 2 && !args[1].StartsWith("--") ? args[1] : Pricer.DefaultLeague(await pricer.Leagues(item.Lang))?.Id ?? "Standard";
    pricer.Config = pricer.Config with { League = league };
    Console.WriteLine($"리그: {league} | 템: {item.DisplayName} | 희귀도: {item.Rarity} | 옵션 {item.Mods.Count}개");
    foreach (var m in item.Mods) Console.WriteLine($"  - {m.Type.Id()} {m.Text} → {m.TradeId ?? "(id 없음)"} {m.Value}");
    if (item.UnknownLines.Count > 0) Console.WriteLine($"  못 읽은 줄: {string.Join(" / ", item.UnknownLines)}");
    var q = args.Contains("--detail") ? await pricer.Detail(item) : await pricer.Preview(item);
    Console.WriteLine($"판정: {q.Verdict.Label()} | {q.Headline} | {q.Source.Label()}");
    foreach (var f in q.Plan?.Filters ?? []) Console.WriteLine($"  [{(f.Enabled ? "x" : " ")}] {f.Label}  w{f.Weight}");
    foreach (var l in q.Listings.Take(5)) Console.WriteLine($"  매물: {l.Amount} {Money.ShortName(l.Currency)}");
    if (q.CheckLine != null) Console.WriteLine(q.CheckLine);
    if (q.Note != null) Console.WriteLine($"메모: {q.Note}");
    if (q.WebUrl != null) Console.WriteLine($"웹: {q.WebUrl}");
}

async Task Fair(string[] categories)
{
    int at = Array.IndexOf(args, "--eval");
    int evalCount = at >= 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out var n) ? n : 0;
    bool save = args.Contains("--save");
    var pricer = new Pricer(dataDir, new PricerConfig(), fairFile: save ? Path.Combine(UserFolder.Path, "fair-weights.json") : null, limitFile: limitFile);
    var league = Pricer.DefaultLeague(await pricer.Leagues())?.Id ?? "Standard";
    pricer.Config = pricer.Config with { League = league };
    pricer.Fair.Polite = !args.Contains("--fast");
    Console.WriteLine($"리그: {league}");
    static string Times(double logError) => $"×{Text.Fixed(Math.Exp(logError), 2)}";
    static double Median(List<double> v) => v.Count == 0 ? double.NaN : v.Order().ElementAt(v.Count / 2);

    foreach (var name in categories)
    {
        if (FairClass.OfTrade(name) is not { } cls) { Console.WriteLine($"모르는 종류: {name}"); continue; }
        if (evalCount == 0)
        {
            var r = await pricer.Fair.Learn(cls, league);
            var run = pricer.Fair.LastRun;
            Console.WriteLine($"[{cls.Label}] {run?.Seconds:F0}초, 요청 {run?.Requests}회, 표본 {r.Samples}개, 특징 {r.Features}개");
            if (r.Model is not { } learned) { Console.WriteLine($"  학습 안 됨: {r.Reason}"); continue; }
            Console.WriteLine($"  표본 안 검증 {learned.Evaluated}개: 새 방식 {Times(learned.CvError)} / 지금 방식 {Times(learned.BaselineError)}");
            foreach (var f in learned.Features.OrderByDescending(f => Math.Abs(f.Weight)).Take(6)) Console.WriteLine($"    {f.Weight:+0.00;-0.00}  {f.Key}");
            continue;
        }
        var samples = await pricer.Fair.Collect(cls, league);
        var hold = samples.Where((_, i) => i % 5 == 0).ToList();
        var train = samples.Where((_, i) => i % 5 != 0).ToList();
        var report = FairTrainer.Fit(train, cls, league, null, pricer.Fair.LastExaltedPerDivine);
        Console.WriteLine($"[{cls.Label}] 표본 {samples.Count}개 → 학습 {train.Count}개 / 떼어 둠 {hold.Count}개");
        if (report.Model is not { } m) { Console.WriteLine($"  학습 안 됨: {report.Reason}"); continue; }
        foreach (var b in m.Trash ?? [])
            Console.WriteLine($"  빠른 버림 경계 {b.Exalted}엑잘: 경계 아래 표본 {b.Count}개, 그중 기준 이하 {b.Precision * 100:F0}%(Wilson 하한 {b.Lower * 100:F0}%)");
        List<double> fairErrors = [], baseErrors = [];
        int wins = 0;
        foreach (var h in hold.Take(evalCount))
        {
            // 앱 배경 학습과 같은 규칙(한도 창 1/3 이하, 차단이면 멈춤)으로 천천히: 같은 IP 를 쓰는 사용자 조회 몫을 남긴다
            var c = await pricer.CompareLive(h.Item, h.Id, m, cls, k => pricer.Fair.WaitTurn(k));
            if (c.Baseline is not { } b || c.Fair is not { } f) { Console.WriteLine("  - 비교 매물 없음"); continue; }
            double eb = Math.Abs(Math.Log(b / h.Price)), ef = Math.Abs(Math.Log(f.Divine / h.Price));
            baseErrors.Add(eb);
            fairErrors.Add(ef);
            if (ef < eb) wins++;
            Console.WriteLine($"  - 실제 {h.Price:F3}디바인 | 지금 {b:F3}({Times(eb)}) | 적정가 {f.Divine:F3}({Times(ef)}) 믿음 {f.Confidence.Label()}");
        }
        if (fairErrors.Count == 0) { Console.WriteLine("  ▶ 비교할 수 있는 템이 없어 검증하지 못함"); continue; }
        double fairError = Median(fairErrors), baseError = Median(baseErrors);
        Console.WriteLine($"  ▶ 실시간 비교 {fairErrors.Count}개: 지금 방식 오차 {Times(baseError)}, 적정가 오차 {Times(fairError)}, 적정가가 더 가까운 경우 {wins}/{fairErrors.Count}");
        if (!save) continue;
        // 실시간 비교한 바로 그 비중을 검증 결과와 함께 검증 파일에 둔다. 앱 비중 파일에는 쓰지 않는다(실행 중인 앱과 서로 덮어쓰지 않게).
        var check = new FairModel.LiveCheck(fairError, baseError, fairErrors.Count, DateTime.UtcNow);
        var verified = m with { CvError = fairError, BaselineError = baseError, Evaluated = fairErrors.Count, Enabled = fairError < baseError };
        bool on = (verified with { Live = check }).Usable;
        Console.WriteLine(pricer.Fair.RecordLive(cls.TradeCategory, league, check, verified)
            ? $"  저장: {(on ? "켬(실시간 비교에서 더 정확)" : "끔(실시간 비교에서 낫지 않거나 비교가 10개 미만)")}"
            : "  저장 실패: 검증 파일을 쓰지 못함(잠금을 못 잡았거나 쓰기 오류) — 앱에는 반영 안 됨");
    }
}
