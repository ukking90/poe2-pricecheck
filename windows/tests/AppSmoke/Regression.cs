using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PoE2PriceCheck;
using Forms = System.Windows.Forms;

/// <summary>검증에서 나온 문제의 재현 시험. 앱을 통째로 띄우고 바깥(키보드·다른 프로그램)에서만 건드려, 고치기 전 코드에도 그대로 돌려 볼 수 있다.</summary>
internal static class Regression
{
    private static string Item(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".txt"));
    private static void Check(string what, bool ok, object? detail = null) => Smoke.Check(what, ok, detail);
    private static string Clip() { try { return Clipboard.GetText(); } catch (COMException) { return "(열 수 없음)"; } }
    private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;
    private static string Held() => string.Join("+", new[] { (0x11, "Ctrl"), (0x12, "Alt"), (0x10, "Shift") }.Where(k => Down(k.Item1)).Select(k => k.Item2)) is { Length: > 0 } s ? s : "없음";
    private static string Texts() => string.Join(" | ", Application.Current.Windows.OfType<FloatingWindow>().SelectMany(w => Walk(w)).OfType<TextBlock>().Select(t => t.Text));
    private static IEnumerable<DependencyObject> Walk(DependencyObject d) =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(d)).Select(i => VisualTreeHelper.GetChild(d, i)).SelectMany(c => Walk(c).Prepend(c));
    private static string GearFile => Path.Combine(AppSettings.Folder, "my-gear.json");

    private const int Ctrl = 0xA2, Shift = 0xA0, D = 'D', E = 'E';

    public static async Task Run()
    {
        using var ui = new Pause();
        new AppSettings { League = "Normal" }.Save();
        await HoldingShift();
        await LettingGoModifiersFirst();
        await LettingGoMidway();
        await LettingGoWhileBusy();
        await LateCopy(ui);
        await QuittingBeforeGivingBack();
        await ClipboardHeldByOthers(ui);
        await Attachments();
        await QuittingWhileClipboardIsStuck();
        await InUse();
        await Quitting.Run(Item("ko_magic_boots"));
        await SwitchingWindow(ui);
        CopyKeyAsHotKey();
    }

    /// <summary>1번: Ctrl+Shift 를 쥔 채 되풀이</summary>
    private static async Task HoldingShift()
    {
        File.Delete(GearFile);
        using var app = new TrayApp(new Http(new Stub()));
        using var game = new Game("Path of Exile 2") { Gives = Item("ko_magic_boots") };
        await Task.Delay(300);
        Person.Key(Ctrl, true);
        Person.Key(Shift, true);
        await Person.Tap(E);
        await Task.Delay(500);
        game.Gives = Item("en_ring_implicit_advanced");
        await Person.Tap(E);
        await Task.Delay(500);
        var gear = File.Exists(GearFile) ? File.ReadAllText(GearFile) : "";
        Check("[1] Ctrl+Shift 를 쥔 채 E 두 번: 두 번 다 기억", gear.Contains("\"boots\"") && gear.Contains("\"ring1\""), $"복사 {game.Copies}번");
        Check("[1] 게임에 E 가 들어가지 않음", !game.Keys.Any(k => k.EndsWith('E')), string.Join(" ", game.Keys));
        Check("[1] 쥐고 있는 Ctrl·Shift 가 그대로 눌린 상태", Held() == "Ctrl+Shift", Held());

        game.Clear();
        await Person.Hold(E, 1200);
        await Task.Delay(300);
        Check("[1] E 를 1.2초 누르기: 복사 한 번, 게임에 새는 키 없음", game.Copies == 1 && !game.Keys.Any(k => k.EndsWith('E')), $"복사 {game.Copies}번, 받은 키: {string.Join(" ", game.Keys)}");

        game.Clear();
        await Person.Tap(D);
        await Task.Delay(1200);
        Check("[1] 이어서 D: 상세보기가 열림", Application.Current.Windows.OfType<DetailWindow>().Any() && !game.Keys.Any(k => k.EndsWith('D')), string.Join(" ", game.Keys));
        Person.Key(Shift, false);
        Person.Key(Ctrl, false);
        await Task.Delay(100);
        Check("[1] 손을 떼면 눌린 채 남는 키 없음", Held() == "없음", Held());
        foreach (var w in Application.Current.Windows.OfType<DetailWindow>().ToList()) w.Close();

        // 오른쪽 Shift·Ctrl 로도
        game.Clear();
        game.Gives = Item("ko_magic_boots");
        Person.Key(0xA3, true);
        Person.Key(0xA1, true);
        await Person.Tap(E);
        await Task.Delay(400);
        await Person.Tap(E);
        await Task.Delay(400);
        Check("[1] 오른쪽 Ctrl·Shift 로도 같음", game.Copies == 2 && game.Keys.All(k => k == "Alt+Control+C") && Down(0xA1) && Down(0xA3) && !Down(Shift),
              $"복사 {game.Copies}번, 받은 키: {string.Join(" ", game.Keys)}, {Held()}");
        Person.Key(0xA1, false);
        Person.Key(0xA3, false);
        await Task.Delay(100);
        Check("[1] 오른쪽 키도 손을 떼면 눌린 채 남는 키 없음", Held() == "없음", Held());
    }

    /// <summary>F: E 를 누른 채 Ctrl·Shift 부터 떼도 그 뒤의 반복 E 가 게임에 들어가지 않는다</summary>
    private static async Task LettingGoModifiersFirst()
    {
        using var app = new TrayApp(new Http(new Stub()));
        using var game = new Game("Path of Exile 2") { Gives = Item("ko_magic_boots") };
        await Task.Delay(300);
        foreach (var (what, let) in new[] { ("둘 다", new[] { Shift, Ctrl }), ("Shift 만", [Shift]), ("Ctrl 만", [Ctrl]) })
        {
            game.Clear();
            Person.Key(Ctrl, true);
            Person.Key(Shift, true);
            Person.Key(E, true);
            await Task.Delay(500);
            foreach (int k in let) Person.Key(k, false);
            for (int i = 0; i < 15; i++) { Person.Key(E, true); await Task.Delay(33); }
            Person.Key(E, false);
            Person.Key(Shift, false);
            Person.Key(Ctrl, false);
            await Task.Delay(100);
            Check($"[F] E 를 누른 채 {what} 먼저 떼기: 게임에 새는 E 없음", game.Copies == 1 && !game.Keys.Any(k => k.EndsWith('E')), string.Join(" ", game.Keys));
        }
        game.Clear();
        await Person.Tap(E);
        await Task.Delay(100);
        Check("[F] 다 뗀 뒤 누른 E 는 게임에 들어감", game.Keys.SequenceEqual(["None+E"]), string.Join(" ", game.Keys));
    }

    /// <summary>1번: 복사하는 사이 아무 때나 손을 떼도 키 상태가 실제와 같게 끝난다</summary>
    private static async Task LettingGoMidway()
    {
        using var app = new TrayApp(new Http(new Stub()));
        using var game = new Game("Path of Exile 2") { Gives = Item("ko_magic_boots") };
        await Task.Delay(300);
        List<string> stuck = [], lost = [], leaked = [];
        int[] times = [.. Enumerable.Range(0, 40), .. Enumerable.Range(7, 14).Select(i => i * 6)]; // 0~39ms 는 1ms 씩, 그 뒤 120ms 까지 6ms 씩
        foreach (int after in times)
        {
            game.Clear();
            await Person.Then((Ctrl, true), (Shift, true), (E, true), (-after, false), (Shift, false), (Ctrl, false), (E, false)); // 모두 뗀다
            await Task.Delay(260);
            if (Held() != "없음") { stuck.Add($"{after}ms {Held()}"); foreach (int k in new[] { Ctrl, Shift, 0xA4 }) Person.Key(k, false); }
            if (game.Keys.Any(k => k.EndsWith('E'))) leaked.Add($"{after}ms");

            await Person.Then((Ctrl, true), (Shift, true), (E, true), (-after, false), (Shift, false), (E, false)); // Shift 만 뗀다
            await Task.Delay(260);
            if (Held() != "Ctrl") lost.Add($"{after}ms {Held()}");
            Person.Key(Ctrl, false);
            await Task.Delay(40);
        }
        Check("[1] 복사 중 아무 때나 손 떼기(0~120ms, 54번): 눌린 채 남는 키 없음", stuck.Count == 0, string.Join(", ", stuck));
        Check("[1] 복사 중 Shift 만 떼기(54번): Ctrl 만 남음", lost.Count == 0, string.Join(", ", lost));
        Check("[1] 손을 떼는 동안 게임에 새는 E 없음", leaked.Count == 0, string.Join(", ", leaked));
    }

    /// <summary>2번: 게임이 0.6초보다 늦게 복사할 때</summary>
    private static async Task LateCopy(Pause ui)
    {
        using var app = new TrayApp(new Http(new Stub()));
        using var game = new Game("Path of Exile 2") { Gives = Item("ko_magic_boots"), Delay = 800 };
        await Task.Delay(300);
        Clipboard.SetText("사용자가 복사해 둔 것");
        await Person.Combo(Ctrl, D);
        await Task.Delay(700);
        Check("[2] 게임이 늦으면 안내가 먼저 뜸", Texts().Contains("템을 못 읽었어요"), Texts());
        await Task.Delay(1300);
        Check("[2] 0.8초 늦은 복사 뒤에도 원래 클립보드", Clip() == "사용자가 복사해 둔 것" && game.Copies == 1, Clip().Split('\n')[0]);

        // 안내를 보고 바로 다시 누른 경우: 늦은 것 두 개가 잇달아 온다.
        // 앞 조회는 0.71초쯤에 끝난다. 그 전에 누른 키는 "한 번에 하나만"이라 무시되므로 넉넉히 뒤에 누른다
        await Person.Combo(Ctrl, D);
        await Task.Delay(900);
        await Person.Combo(Ctrl, D);
        await Task.Delay(3500);
        Check("[2] 늦은 복사 두 번이 겹쳐도 원래 클립보드", Clip() == "사용자가 복사해 둔 것" && game.Copies == 3, $"복사 {game.Copies}번, {Clip().Split('\n')[0]}");

        // 기다리는 사이 사용자가 새로 복사한 것은 건드리지 않는다
        await Person.Combo(Ctrl, D);
        await Task.Delay(1100);
        Clipboard.SetText("방금 새로 복사한 것");
        await Task.Delay(3200);
        Check("[2] 사용자가 새로 복사한 것은 그대로", Clip() == "방금 새로 복사한 것", Clip().Split('\n')[0]);
    }

    /// <summary>D: 게임의 늦은 복사를 기다리는 동안 앱을 끌 때(업데이트도 같은 길)</summary>
    private static async Task QuittingBeforeGivingBack()
    {
        foreach (var (what, quit, copy) in new[] { ("복사 전에", 200, 800), ("못 읽었다고 알린 뒤", 900, 1600), ("늦은 복사를 막 되돌린 뒤", 1500, 900) })
        {
            using var game = new Game("Path of Exile 2"); // 복사 키를 받기만 한다. 글자는 다른 스레드가 늦게 넣는다
            var app = new TrayApp(new Http(new Stub()));
            await Task.Delay(300);
            Clipboard.SetText("사용자가 복사해 둔 것");
            Others.CopyLater(Item("ko_magic_boots"), copy);
            await Person.Combo(Ctrl, D);
            await Task.Delay(quit);
            app.Dispose();
            await Task.Delay(2000);
            Check($"[D] {what} 앱을 꺼도 원래 클립보드", Clip() == "사용자가 복사해 둔 것" && game.Copies == 1, Clip().Split('\n')[0]);
        }
        using (var game = new Game("Path of Exile 2"))
        {
            var app = new TrayApp(new Http(new Stub()));
            await Task.Delay(300);
            await Person.Combo(Ctrl, D);
            await Task.Delay(200);
            var took = System.Diagnostics.Stopwatch.StartNew();
            app.Dispose();
            Check("[D] 게임이 끝내 복사하지 않으면 3초 남짓이면 꺼짐", took.ElapsedMilliseconds < 4500 && Clip() == "사용자가 복사해 둔 것", $"{took.ElapsedMilliseconds}ms");
            took.Restart();
            new TrayApp(new Http(new Stub())).Dispose();
            Check("[D] 맡아 둔 것이 없으면 기다리지 않음", took.ElapsedMilliseconds < 1500, $"{took.ElapsedMilliseconds}ms");
        }
    }

    /// <summary>C: 파일 목록은 보관되지만 내용은 나중에 만들어 주는 클립보드(메일 첨부). 안내가 시세나 상세 창에 밀려 사라지지 않아야 한다</summary>
    private static async Task Attachments()
    {
        const string lost = "되돌릴 수 없는 종류";
        using var app = new TrayApp(new Http(new Stub()));
        using var game = new Game("Path of Exile 2") { Gives = Item("ko_magic_boots") };
        await Task.Delay(300);
        async Task Press(bool detail)
        {
            Person.Key(Ctrl, true);
            if (detail) Person.Key(Shift, true);
            await Person.Tap(D);
            if (detail) Person.Key(Shift, false);
            Person.Key(Ctrl, false);
        }
        // 안내가 보인 시간(ms)과, 그동안 시세(또는 상세 창)도 함께 보였는지
        async Task<(double Seen, bool WithPrice)> Watch(bool detail, int ms)
        {
            double seen = 0, last = 0;
            bool with = false;
            for (var t = System.Diagnostics.Stopwatch.StartNew(); t.ElapsedMilliseconds < ms;)
            {
                await Task.Delay(20);
                var now = t.Elapsed.TotalMilliseconds;
                var said = Texts();
                if (said.Contains(lost))
                {
                    seen += now - last;
                    with |= detail ? Application.Current.Windows.OfType<DetailWindow>().Any() : said.Contains("클릭 = 상세보기");
                }
                last = now;
            }
            return (seen, with);
        }
        async Task Clean()
        {
            await Person.Tap(0x1B); // Esc
            foreach (var w in Application.Current.Windows.OfType<DetailWindow>().ToList()) w.Close();
            await Task.Delay(150);
        }

        foreach (bool detail in new[] { false, true })
        {
            List<string> bad = [];
            for (int i = 0; i < 8; i++)
            {
                Others.Attachment(files: 1);
                await Press(detail);
                var (seen, with) = await Watch(detail, 2200);
                if (seen < 1200 || !with) bad.Add($"{seen:F0}ms{(with ? "" : " 시세와 함께 안 보임")}");
                await Clean();
                if (Texts().Contains(lost)) bad.Add("Esc 로 안 닫힘");
            }
            Check($"[C] 첨부 내용을 되돌리지 못하면 {(detail ? "상세 창과" : "시세와")} 함께 알림(8번)", bad.Count == 0, string.Join(", ", bad));
        }

        // 마우스를 멀리 옮겨 시세가 닫혀도 안내는 정해진 시간 동안 남는다
        Others.Attachment(files: 1);
        await Press(detail: false);
        await Task.Delay(1500);
        GetCursorPos(out var mouse);
        // 배율이 크면 창도 커서, 창에서 가장 먼 화면 구석으로 옮긴다
        Native.GetWindowRect(new WindowInteropHelper(Application.Current.Windows.OfType<FloatingWindow>().First()).Handle, out var box);
        var (right, bottom) = (Forms.Screen.PrimaryScreen!.Bounds.Right - 5, Forms.Screen.PrimaryScreen.Bounds.Bottom - 5);
        SetCursorPos(box.Left + box.Right > right ? 5 : right, box.Top + box.Bottom > bottom ? 5 : bottom);
        await Task.Delay(300);
        var left = Texts();
        Check("[C] 시세가 먼저 닫히면 안내만 남음", left.Contains(lost) && !left.Contains("클릭 = 상세보기"), left);
        var (rest, _) = await Watch(false, 8500);
        Check("[C] 안내는 8초 남짓 뒤 저절로 닫힘", rest is > 4000 and < 7500 && !Texts().Contains(lost), $"1.8초 뒤부터 {rest:F0}ms");
        SetCursorPos(mouse.X, mouse.Y);

        Others.Attachment(files: 0); // 내용을 내주지 않는 다른 형식이 글자와 섞여 있는 것(엑셀 등)
        await Press(detail: false);
        var (none, _) = await Watch(false, 1500);
        Check("[C] 글자가 되돌아오면 알리지 않음", none == 0 && Clip() == "글자", Clip());
        await Clean();
    }

    /// <summary>0.2.1 의 2번: 다른 프로그램이 클립보드 내용을 몇 초씩 늦게 내주는 바로 그때 앱을 끈다</summary>
    private static async Task QuittingWhileClipboardIsStuck()
    {
        using var game = new Game("Path of Exile 2"); // 복사 키를 받기만 한다
        var app = new TrayApp(new Http(new Stub()));
        await Task.Delay(300);
        Clipboard.SetText("사용자가 복사해 둔 것");
        await Person.Combo(Ctrl, D);
        await Task.Delay(800);
        Others.SlowClipboard("늦게 내주는 글자", 9000);
        await Task.Delay(300); // 지켜보던 앱이 새 내용을 달라고 해 묶인다
        var took = System.Diagnostics.Stopwatch.StartNew();
        Exception? error = null;
        try { app.Dispose(); } catch (Exception e) { error = e; }
        Check("[끄기] 클립보드가 묶여 있어도 오류 없이 4초 안에 꺼짐", error == null && took.ElapsedMilliseconds is > 1000 and < 4000, $"{took.ElapsedMilliseconds}ms {error?.GetType().Name}");
        await Task.Delay(7500);
        Check("[끄기] 그 프로그램의 내용은 그대로", Clip() == "늦게 내주는 글자", Clip());
    }

    /// <summary>저절로 업데이트하느라 앱을 꺼도 되는 때인지: 하던 일이 끝날 때까지 기다린다</summary>
    private static async Task InUse()
    {
        using var app = new TrayApp(new Http(new Stub()));
        using var game = new Game("Path of Exile 2") { Gives = Item("ko_magic_boots") };
        await Task.Delay(300);
        Clipboard.SetText("사용자가 복사해 둔 것");
        Check("[저절로] 아무것도 안 할 때는 꺼도 됨", !app.InUse);

        // 누른 때부터 시세가 닫힐 때까지 한 번도 "꺼도 됨"이 아니다
        Stub.Delay = 1200;
        Person.Key(Ctrl, true);
        Person.Key(D, true);
        await Task.Delay(60);
        int gaps = 0;
        var seen = "";
        for (var t = System.Diagnostics.Stopwatch.StartNew(); t.ElapsedMilliseconds < 20000 && !seen.Contains("클릭 = 상세보기"); await Task.Delay(10))
        {
            if (t.ElapsedMilliseconds > 100) Person.Key(D, false);
            if (!app.InUse) gaps++;
            seen = Texts();
        }
        for (int i = 0; i < 50; i++) { if (!app.InUse) gaps++; await Task.Delay(10); } // 결과를 보는 동안
        Person.Key(Ctrl, false);
        Check("[저절로] 복사·조회하고 시세가 떠 있는 동안은 끄지 않음", gaps == 0 && seen.Contains("클릭 = 상세보기"), $"틈 {gaps}번, {seen.Split(" | ")[0]}");
        await Person.Tap(0x1B);
        await Task.Delay(300);
        Check("[저절로] 시세를 닫으면 꺼도 됨", !app.InUse && Clip() == "사용자가 복사해 둔 것", Clip().Split('\n')[0]);

        // 상세 창: 조회 중과, 결과를 읽을 시간
        Person.Key(Ctrl, true);
        Person.Key(Shift, true);
        await Person.Tap(D);
        Person.Key(Shift, false);
        Person.Key(Ctrl, false);
        gaps = 0;
        for (var t = System.Diagnostics.Stopwatch.StartNew(); t.ElapsedMilliseconds < 4500; await Task.Delay(10)) if (!app.InUse) gaps++;
        var window = Application.Current.Windows.OfType<DetailWindow>().FirstOrDefault();
        Check("[저절로] 상세 창은 조회 중에도, 결과가 막 나온 뒤에도 끄지 않음", gaps == 0 && window != null, $"틈 {gaps}번");
        window?.Close();
        await Task.Delay(100);
        Check("[저절로] 상세 창을 닫으면 꺼도 됨", !app.InUse);
        Stub.Delay = 0;

        // 게임이 늦게 복사하는 동안 맡아 둔 클립보드를 돌려줄 때까지
        game.Delay = 2500;
        await Person.Combo(Ctrl, D);
        await Task.Delay(800);
        await Person.Tap(0x1B); // 안내를 닫아도
        await Task.Delay(150);
        bool holding = app.InUse && Texts().Length == 0;
        await Task.Delay(2500);
        Check("[저절로] 늦은 복사를 되돌릴 때까지 끄지 않음", holding && !app.InUse && Clip() == "사용자가 복사해 둔 것", $"{holding} {app.InUse} {Clip().Split('\n')[0]}");
    }

    /// <summary>0.2.1 의 3번: 앱 화면 일이 쉬지 않고 밀려도, 복사하는 사이 뗀 키가 눌린 채 남지 않는다</summary>
    private static async Task LettingGoWhileBusy()
    {
        using var app = new TrayApp(new Http(new Stub()));
        using var game = new Game("Path of Exile 2") { Gives = Item("ko_magic_boots") };
        await Task.Delay(300);
        bool busy = false;
        void Work() { Thread.SpinWait(2000); if (busy) Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Normal, Work); }
        List<string> stuck = [];
        for (int i = 0; i < 40; i++)
        {
            busy = true;
            for (int k = 0; k < 4; k++) Work();
            await Person.Then((Ctrl, true), (Shift, true), (E, true), (-(10 + i * 2), false), (Shift, false), (Ctrl, false), (E, false));
            await Task.Delay(300);
            busy = false;
            if (Held() != "없음") { stuck.Add($"{10 + i * 2}ms {Held()}"); foreach (int k in new[] { Ctrl, Shift, 0xA4 }) Person.Key(k, false); }
            await Task.Delay(120);
        }
        Check("[1] 화면 일이 밀린 채 손 떼기(40번): 눌린 채 남는 키 없음", stuck.Count == 0, string.Join(", ", stuck));
    }

    /// <summary>2번: 다른 프로그램이 클립보드를 쥐고 있을 때</summary>
    private static async Task ClipboardHeldByOthers(Pause ui)
    {
        using var app = new TrayApp(new Http(new Stub()));
        using var game = new Game("Path of Exile 2") { Gives = Item("ko_magic_boots") };
        await Task.Delay(300);
        Clipboard.SetText("사용자가 복사해 둔 것");
        game.AfterCopy = () => Others.HoldClipboard(5000);
        ui.Reset();
        await Person.Combo(Ctrl, D);
        await Task.Delay(6500);
        Check("[2] 다른 프로그램이 5초 쥐어도 놓으면 되돌림", Clip() == "사용자가 복사해 둔 것", Clip().Split('\n')[0]);
        Check("[2] 그동안 앱 화면이 멈추지 않음(0.2초 안)", ui.Longest < 200, $"가장 긴 멈춤 {ui.Longest:F0}ms");

        game.AfterCopy = () => Others.HoldClipboard(10500);
        await Person.Combo(Ctrl, D);
        var said = "";
        for (int i = 0; i < 110 && !said.Contains("되돌리지"); i++) { await Task.Delay(100); said = Texts(); }
        Check("[2] 끝내 되돌리지 못하면 화면에 알림", said.Contains("되돌리지 못했어요"), said);
        game.AfterCopy = null;
        await Task.Delay(2500);

        // 이미 쥐고 있을 때 누르면 복사 키를 보내지 않는다(되돌릴 수 없으므로)
        Clipboard.SetText("사용자가 복사해 둔 것");
        game.Clear();
        Others.HoldClipboard(1500);
        await Person.Combo(Ctrl, D);
        await Task.Delay(2200);
        Check("[2] 맡을 수 없으면 복사 키를 보내지 않음", game.Copies == 0 && Clip() == "사용자가 복사해 둔 것", $"복사 {game.Copies}번");
    }

    /// <summary>3번: 단축키를 누른 뒤 다른 창으로 넘어갔을 때</summary>
    private static async Task SwitchingWindow(Pause ui)
    {
        using (var app = new TrayApp(new Http(new Stub())))
        using (var notepad = new Game("메모장"))
        using (var game = new Game("Path of Exile 2") { Gives = Item("ko_magic_boots") })
        {
            await Task.Delay(300);
            Others.SlowClipboard("늦게 내주는 글자", 800);
            ui.Reset();
            await Person.Combo(Ctrl, D);
            await Task.Delay(250);
            notepad.Front();
            await Task.Delay(2000);
            Check("[3] 맡는 사이 다른 창으로 넘어가면 복사 키를 보내지 않음", notepad.Copies == 0 && game.Copies == 0 && !notepad.Keys.Any(k => k.EndsWith('C')),
                  $"메모장이 받은 키: {string.Join(" ", notepad.Keys)}, 게임 복사 {game.Copies}번");
            Check("[2] 늦게 내주는 프로그램이 있어도 화면이 멈추지 않음", ui.Longest < 200, $"가장 긴 멈춤 {ui.Longest:F0}ms");
            Check("[3] 클립보드 그대로", Clip() == "늦게 내주는 글자", Clip());

            game.Front();
            await Task.Delay(200);
            await Person.Combo(Ctrl, D);
            await Task.Delay(1500);
            Check("[2] 그다음 게임에서는 정상", game.Copies == 1 && Clip() == "늦게 내주는 글자", $"복사 {game.Copies}번, {Clip().Split('\n')[0]}");
        }

        new AppSettings { League = "Normal", HotKeysOnlyInGame = false }.Save();
        using (var app = new TrayApp(new Http(new Stub())))
        using (var other = new Game("브라우저"))
        using (var first = new Game("문서"))
        {
            await Task.Delay(300);
            Others.SlowClipboard("늦게 내주는 글자", 800);
            await Person.Combo(Ctrl, D);
            await Task.Delay(250);
            other.Front();
            await Task.Delay(2000);
            Check("[3] 게임 조건을 꺼도 누른 창이 그대로일 때만 보냄", other.Copies == 0 && first.Copies == 0, $"다른 창 {other.Copies}번, 누른 창 {first.Copies}번");
            first.Front();
            await Task.Delay(200);
            await Person.Combo(Ctrl, D);
            await Task.Delay(1000);
            Check("[3] 누른 창이 그대로면 보냄", first.Copies == 1, $"{first.Copies}번");
        }
        new AppSettings { League = "Normal" }.Save();
        Others.Stop();
    }

    /// <summary>5번: 복사 키를 단축키로 저장해 둔 설정</summary>
    private static void CopyKeyAsHotKey()
    {
        new AppSettings { League = "Normal", PreviewHotKey = new HotKey('C', 3), RememberHotKey = new HotKey('C', 2) }.Save();
        var s = AppSettings.Load();
        Check("[5] 복사 키와 같은 단축키는 쓰지 않음", s.PreviewHotKey == HotKey.Preview && s.RememberHotKey == HotKey.Remember && s.DetailHotKey == HotKey.Detail, $"{s.PreviewHotKey}, {s.RememberHotKey}");
        new AppSettings { League = "Normal" }.Save();
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Native.POINT p);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
}

/// <summary>키보드를 누르는 사람(표식 없는 입력)</summary>
internal static class Person
{
    public static void Key(int vk, bool down) =>
        keybd_event((byte)vk, (byte)MapVirtualKeyW((uint)vk, 0), (down ? 0u : 2u) | (vk is 0xA1 or 0xA3 or 0xA5 ? 1u : 0u), 0); // 1 = 오른쪽 키

    public static async Task Tap(int vk) { Key(vk, true); await Task.Delay(70); Key(vk, false); }
    public static async Task Combo(int hold, int vk) { Key(hold, true); await Tap(vk); Key(hold, false); }

    /// <summary>길게 누르기: 0.4초 뒤부터 33ms 마다 되풀이되는 키보드의 반복까지 흉내</summary>
    public static async Task Hold(int vk, int ms)
    {
        Key(vk, true);
        await Task.Delay(400);
        for (int t = 400; t < ms; t += 33) { Key(vk, true); await Task.Delay(33); }
        Key(vk, false);
    }

    /// <summary>차례로 누르고 뗀다. 음수는 그만큼(ms) 기다리기. 앱과 겹치게 다른 스레드에서 정확한 때에 한다</summary>
    public static Task Then(params (int Vk, bool Down)[] steps) => Task.Run(() =>
    {
        foreach (var (vk, down) in steps)
        {
            if (vk > 0) { Key(vk, down); continue; }
            var t = System.Diagnostics.Stopwatch.StartNew();
            while (t.ElapsedMilliseconds < -vk) Thread.SpinWait(50);
        }
    });

    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, nuint extra);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint type);
}

/// <summary>가짜 게임(또는 다른 프로그램) 창. 받은 키를 적고, Ctrl+(Alt+)C 를 받으면 템 글자를 복사한다</summary>
internal sealed class Game : IDisposable
{
    private readonly Window _window;
    public List<string> Keys { get; } = [];
    public int Copies { get; private set; }
    public string? Gives;
    public int Delay;
    public Action? AfterCopy;
    /// <summary>앞에서 밀려난 횟수</summary>
    public int PushedBack { get; private set; }
    public bool InFront => _window.IsActive;

    public Game(string title)
    {
        _window = new Window { Title = title, Width = 300, Height = 200 };
        _window.PreviewKeyDown += async (_, e) =>
        {
            var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
            if (key is System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.LeftShift
                or System.Windows.Input.Key.RightShift) return;
            Keys.Add($"{System.Windows.Input.Keyboard.Modifiers.ToString().Replace(", ", "+")}+{key}");
            if (key != System.Windows.Input.Key.C) return;
            Copies++;
            if (Gives is not { } text) return;
            if (Delay > 0) await Task.Delay(Delay);
            Clipboard.SetText(text);
            AfterCopy?.Invoke();
        };
        _window.Deactivated += (_, _) => PushedBack++;
        _window.Show();
        Front();
    }

    public void Front() => _window.Activate();
    public void Clear() { Keys.Clear(); Copies = 0; }
    public void Dispose() => _window.Close();
}

/// <summary>클립보드를 쥐고 있거나 늦게 내주는 다른 프로그램(따로 도는 스레드)</summary>
internal static class Others
{
    private static Dispatcher? _thread;
    private static HwndSource? _window;
    private static string _text = "";
    private static int _delay;

    private static Dispatcher Start()
    {
        if (_thread != null) return _thread;
        var ready = new TaskCompletionSource<Dispatcher>();
        var t = new Thread(() =>
        {
            _window = new HwndSource(new HwndSourceParameters("다른 프로그램") { ParentWindow = -3, WindowStyle = 0 });
            _window.AddHook((IntPtr _, int msg, IntPtr w, IntPtr _, ref bool handled) =>
            {
                if (msg != 0x0305 || w != 13) return 0; // WM_RENDERFORMAT: 이제 내용을 내놓으라는 요청. 글자 말고는 내주지 않는다
                Thread.Sleep(_delay);
                SetClipboardData((uint)w, Marshal.StringToHGlobalUni(_text));
                handled = true;
                return 0;
            });
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return _thread = ready.Task.Result;
    }

    /// <summary>열기까지 마치고 돌아온다. 그 뒤 ms 동안 쥐고 있다</summary>
    public static void HoldClipboard(int ms)
    {
        var opened = new ManualResetEventSlim();
        Start().BeginInvoke(() =>
        {
            while (!OpenClipboard(_window!.Handle)) Thread.Sleep(1);
            opened.Set();
            Thread.Sleep(ms);
            CloseClipboard();
        });
        opened.Wait();
    }

    /// <summary>달라고 할 때마다가 아니라 처음 달라고 할 때 delay 만큼 걸려 내준다(엑셀 같은 프로그램)</summary>
    public static void SlowClipboard(string text, int delay) => Start().Invoke(() =>
    {
        (_text, _delay) = (text, delay);
        OpenClipboard(_window!.Handle);
        EmptyClipboard();
        SetClipboardData(13, 0);
        CloseClipboard();
    });

    /// <summary>ms 뒤에 글자를 넣는다. 앱 화면 스레드가 멈춰 있어도 된다</summary>
    public static void CopyLater(string text, int ms) => Start().BeginInvoke(() =>
    {
        Thread.Sleep(ms);
        while (!OpenClipboard(_window!.Handle)) Thread.Sleep(1);
        EmptyClipboard();
        SetClipboardData(13, Marshal.StringToHGlobalUni(text));
        CloseClipboard();
    });

    /// <summary>files 개의 첨부: 목록은 있고 내용은 달라고 해도 주지 않는다. 0 이면 글자와, 내주지 않는 다른 형식</summary>
    public static void Attachment(int files) => Start().Invoke(() =>
    {
        OpenClipboard(_window!.Handle);
        EmptyClipboard();
        if (files > 0)
        {
            var list = Marshal.AllocHGlobal(4 + 592 * files); // FILEGROUPDESCRIPTORW
            for (int i = 0; i < 4 + 592 * files; i++) Marshal.WriteByte(list, i, 0);
            Marshal.WriteInt32(list, files);
            SetClipboardData(RegisterClipboardFormatW("FileGroupDescriptorW"), list);
        }
        else SetClipboardData(13, Marshal.StringToHGlobalUni("글자"));
        SetClipboardData(RegisterClipboardFormatW(files > 0 ? "FileContents" : "Link Source"), 0);
        CloseClipboard();
    });

    public static void Stop() { _thread?.InvokeShutdown(); _thread = null; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr data);
}

/// <summary>앱 화면(UI 스레드)이 가장 오래 멈춘 시간을 잰다</summary>
internal sealed class Pause : IDisposable
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(10) };
    private readonly System.Diagnostics.Stopwatch _since = System.Diagnostics.Stopwatch.StartNew();
    public double Longest { get; private set; }

    public Pause()
    {
        _timer.Tick += (_, _) => { Longest = Math.Max(Longest, _since.Elapsed.TotalMilliseconds); _since.Restart(); };
        _timer.Start();
    }
    public void Reset() { Longest = 0; _since.Restart(); }
    public void Dispose() => _timer.Stop();
}
