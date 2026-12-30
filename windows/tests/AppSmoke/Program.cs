using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PoE2PriceCheck;

// 사용: AppSmoke <그림을 둘 폴더>
// 실제 거래소·poe.ninja 는 부르지 않는다(저장해 둔 응답). 설정 폴더도 임시 폴더를 쓴다.
internal static class Smoke
{
    private static int _failed;
    private static string _out = "";
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private static string Item(string name) => File.ReadAllText(Path.Combine(Fixtures, name + ".txt"));

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        // 업데이트 시험용 가짜 게임: 그 제목의 창을 앞에 띄워 두고, 처음 몇 초 동안은 1.5초마다 Ctrl+D 를 누른다(--window <제목> <초> [<누르는 초> [random]]).
        // random 이면 0.06~4.2초의 무작위 사이로 단축키 셋을 섞어 누르면서, 누르지 않을 때 눌린 채 남은 키가 있는지 본다.
        // 다 누르면 log.txt 에, 끝나면 window.txt 에 적는다
        if (args is ["--window", var title, var seconds, ..])
        {
            var fake = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            fake.Startup += async (_, _) =>
            {
                var dir = Path.Combine(Path.GetTempPath(), "poe2-update-test");
                using var game = new Game(title) { Gives = Item("ko_magic_boots") };
                var t = System.Diagnostics.Stopwatch.StartNew();
                await Task.Delay(500);
                System.Windows.Clipboard.SetText("사용자가 복사해 둔 것");
                int pushed = game.PushedBack;
                if (args.Length > 3)
                {
                    int stuck = 0;
                    bool random = args.Length > 4;
                    while (t.ElapsedMilliseconds < int.Parse(args[3]) * 1000)
                    {
                        bool shift = random && Random.Shared.Next(2) == 0;
                        if (shift) Person.Key(0xA0, true);
                        await Person.Combo(0xA2, shift && Random.Shared.Next(2) == 0 ? 'E' : 'D');
                        if (shift) Person.Key(0xA0, false);
                        await Task.Delay(random ? Random.Shared.Next(60, 4200) : 1400);
                        // 복사 키를 보내는 중이면 잠깐 눌려 있는 것이 맞다. 0.3초를 이어 눌려 있으면 남은 것이다
                        for (int i = 0; i < 15 && Quitting.Held() != "없음"; i++) { if (i == 14) { stuck++; Quitting.LetGo(); } else await Task.Delay(20); }
                    }
                    File.AppendAllText(Path.Combine(dir, "log.txt"), $"[게임] 누르기 끝, 복사 {game.Copies}번, 눌린 채 남음 {stuck}번\n");
                }
                while (t.ElapsedMilliseconds < int.Parse(seconds) * 1000) await Task.Delay(100);
                File.WriteAllText(Path.Combine(dir, "window.txt"), $"밀려남 {game.PushedBack - pushed}번, 앞에 있음 {game.InFront}, 클립보드 {System.Windows.Clipboard.GetText().Split('\n')[0]}");
                fake.Shutdown();
            };
            return fake.Run();
        }
        if (args is ["--quit", var way, var when, var folder]) return Quitting.Host(way, when, folder);
        Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false).Run(); // 앱의 Main 처럼. 없으면 Updater 를 만들 수 없다
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        Directory.CreateDirectory(_out = Path.GetFullPath(args[0]));
        AppSettings.Folder = Path.Combine(Path.GetTempPath(), "poe2-smoke-" + Guid.NewGuid().ToString("N"));
        bool onlyRegression = args.Contains("--regression") || args.Contains("--quitting"), onlySong = args.Contains("--song");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                if (onlySong) await Song.RunAll((name, view) => Save(name, view, 660, back: Brushes.White));
                else if (!onlyRegression)
                {
                    Settings();
                    Cookie();
                    Keys();
                    Clipboard();
                    await Views();
                    await Flasks();
                    GearFiles();
                    await Startup.RunAll((name, view) => Save(name, view, 660, back: Brushes.White));
                    await Song.RunAll((name, view) => Save(name, view, 660, back: Brushes.White));
                    await EndToEnd();
                }
                if (args.Contains("--quitting")) await Quitting.Run(Item("ko_magic_boots"));
                else if (!onlySong) await Regression.Run();
            }
            catch (Exception e) { Check("예외 없음", false, e.ToString()); }
            finally { try { Directory.Delete(AppSettings.Folder, true); } catch (IOException) { } }
            Console.WriteLine(_failed == 0 ? "모두 통과" : $"실패 {_failed}건");
            app.Shutdown(_failed == 0 ? 0 : 1);
        };
        return app.Run();
    }

    internal static void Check(string what, bool ok, object? detail = null)
    {
        if (!ok) _failed++;
        Console.WriteLine($"[{(ok ? "통과" : "실패")}] {what}{(detail == null ? "" : $" — {detail}")}");
    }

    private static void Settings()
    {
        var s = AppSettings.Load();
        Check("처음 실행 알아보기", s.IsFirstRun);
        s.League = "Conquerors of Wraeclast";
        s.PreviewHotKey = new HotKey(0x70, Native.MOD_ALT);
        s.ResistShown = [75, 60, -10];
        Check("설정 저장", s.Save());
        var again = AppSettings.Load();
        Check("설정 다시 읽기", !again.IsFirstRun && again.League == s.League && again.PreviewHotKey == s.PreviewHotKey && again.ResistShown![2] == -10 && again.CopyMode == "Ctrl+Alt+C",
              $"{again.PreviewHotKey} {again.League}");
        Check("단축키 이름", $"{HotKey.Preview} / {HotKey.Detail} / {HotKey.Remember}" == "Ctrl+D / Ctrl+Shift+D / Ctrl+Shift+E", $"{HotKey.Preview} / {HotKey.Detail} / {HotKey.Remember}");
        Check("수정키 없는 단축키 거절", HotKey.From(System.Windows.Input.Key.D, System.Windows.Input.ModifierKeys.None) == null);
        new AppSettings { League = "Normal" }.Save();
    }

    private static void Cookie()
    {
        const string secret = "0123456789abcdef0123456789abcdef";
        Check("쿠키 저장(DPAPI)", CookieStore.Save(secret) && CookieStore.Exists);
        var raw = File.ReadAllBytes(Path.Combine(AppSettings.Folder, "poesessid.dat"));
        Check("쿠키 파일에 원래 값이 보이지 않음", !Encoding.Latin1.GetString(raw).Contains(secret));
        Check("쿠키 다시 읽기", CookieStore.Read() == secret);
        CookieStore.Delete();
        Check("쿠키 지우기", !CookieStore.Exists && CookieStore.Read() == null);
    }

    /// <summary>복사 키 순서: 쥐고 있는 키는 다시 누르지 않고, 우리가 누른 것만 뗀다</summary>
    private static void Keys()
    {
        static string Plan(bool advanced, params int[] held)
        {
            var (press, release) = CopyKeys.Plan(advanced, held.Contains);
            static string Name(int vk) => vk switch { Native.VK_LCONTROL => "Ctrl", Native.VK_LMENU or Native.VK_RMENU => "Alt", Native.VK_LSHIFT or Native.VK_RSHIFT => "Shift", _ => "C" };
            return string.Join(" ", press.Concat(release).Select(k => Name(k.Vk) + (k.Down ? "↓" : "↑")));
        }
        void Is(string what, string got, string want) => Check($"복사 키 순서: {what}", got == want, got);
        Is("Ctrl+D 로 부름", Plan(true, Native.VK_CONTROL, Native.VK_LCONTROL), "Alt↓ C↓ C↑ Alt↑");
        Is("Ctrl+Shift+D 로 부름", Plan(true, Native.VK_CONTROL, Native.VK_LSHIFT), "Shift↑ Alt↓ C↓ C↑ Alt↑");
        Is("아무것도 안 쥠", Plan(true), "Ctrl↓ Alt↓ C↓ C↑ Alt↑ Ctrl↑");
        Is("일반 복사", Plan(false, Native.VK_CONTROL), "C↓ C↑");
        Is("일반 복사인데 Alt 쥠", Plan(false, Native.VK_CONTROL, Native.VK_LMENU, Native.VK_MENU), "Alt↑ C↓ C↑");
    }

    private static void Clipboard()
    {
        using var owner = new HwndSource(new HwndSourceParameters("clip") { ParentWindow = Native.HWND_MESSAGE, WindowStyle = 0 });
        var data = new DataObject();
        data.SetText("원래 글자\r\n둘째 줄");
        data.SetData(DataFormats.Html, "<b>원래</b>");
        data.SetData("PoE2SmokeFormat", new MemoryStream([1, 2, 3, 250]));
        System.Windows.Clipboard.SetDataObject(data, true);
        var saved = ClipboardSnapshot.Take(owner.Handle);
        Check("클립보드 보관", saved != null);
        System.Windows.Clipboard.SetText("게임이 복사한 템");
        Check("클립보드 글자 읽기", ClipboardSnapshot.ReadText(owner.Handle) == (true, "게임이 복사한 템"));
        Check("클립보드 되돌리기", saved!.Restore(owner.Handle));
        Check("되돌린 글자", System.Windows.Clipboard.GetText() == "원래 글자\r\n둘째 줄", System.Windows.Clipboard.GetText());
        Check("되돌린 HTML", System.Windows.Clipboard.GetData(DataFormats.Html) is string h && h.Contains("<b>원래</b>"));
        Check("되돌린 고유 형식", System.Windows.Clipboard.GetData("PoE2SmokeFormat") is MemoryStream m && m.ToArray() is [1, 2, 3, 250, ..]);
        var paper = CreateEnhMetaFileW(0, null, 0, null);
        LineTo(paper, 50, 50);
        Native.OpenClipboard(owner.Handle);
        Native.EmptyClipboard();
        Native.SetClipboardData(Native.CF_ENHMETAFILE, CloseEnhMetaFile(paper));
        Native.CloseClipboard();
        var picture = ClipboardSnapshot.Take(owner.Handle)!;
        System.Windows.Clipboard.SetText("게임이 복사한 템");
        bool restored = !picture.Unkept && picture.Restore(owner.Handle);
        Native.OpenClipboard(owner.Handle);
        var back = Native.GetClipboardData(Native.CF_ENHMETAFILE);
        Check("벡터 그림(EMF)만 있어도 되돌림", restored && back != 0 && Native.GetEnhMetaFileBits(back, 0, null) > 100);
        Native.CloseClipboard();
        System.Windows.Clipboard.Clear();
        ClipboardSnapshot.Take(owner.Handle)!.Restore(owner.Handle);
        Check("빈 클립보드는 빈 채로", ClipboardSnapshot.ReadText(owner.Handle) == (true, null));
    }

    // 화면

    private static void Save(string name, UIElement view, double width = double.PositiveInfinity, double scale = 1.5, Brush? back = null)
    {
        var host = new Border { Background = back ?? new SolidColorBrush(Color.FromRgb(0x5A, 0x55, 0x48)), Padding = new(10), Child = view };
        System.Windows.Documents.TextElement.SetFontFamily(host, Ui.Font);
        host.Measure(new Size(width, double.PositiveInfinity));
        host.Arrange(new Rect(host.DesiredSize));
        host.UpdateLayout();
        var image = new RenderTargetBitmap((int)Math.Ceiling(host.ActualWidth * scale), (int)Math.Ceiling(host.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        image.Render(host);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using (var f = File.Create(Path.Combine(_out, name + ".png"))) png.Save(f);
        host.Child = null;
        Check($"그리기 {name}", host.ActualWidth > 100, $"{host.ActualWidth:F0}×{host.ActualHeight:F0}");
    }

    private static async Task Views()
    {
        var http = new Http(new Stub());
        var cfg = new PricerConfig { League = "Normal" };
        var dir = Path.Combine(AppSettings.Folder, "views");
        var p = new Pricer(Path.Combine(AppContext.BaseDirectory, "data"), cfg, null, Path.Combine(dir, "fair-weights.json"), Path.Combine(dir, "my-gear.json"), http);
        var settings = new AppSettings { League = "Normal" };
        ParsedItem boots = p.Parse(Item("ko_rare_boots_advanced")), bow = p.Parse(Item("ko_rare_crossbow"));
        void Preview(string name, ParsedItem item, PriceQuote q) => Save(name, PreviewPanel.Frame(PreviewPanel.ResultView(item, q)));
        Task Detail(string name, ParsedItem item, PriceQuote? q, string? error = null, GearResult? gear = null) => DetailShot(p, settings, name, item, q, error, gear);

        Preview("preview-01-rare", boots, await p.Preview(boots));
        await Detail("detail-01-rare", boots, await p.Detail(boots));

        // 내 장비를 기억하고 실시간 검증을 통과한 비중이 있을 때
        p.RememberGear(Item("ko_magic_boots"));
        p.RememberGear(Item("ko_rare_crossbow"), GearSlot.Weapon);
        p.RememberGear(Item("en_crossbow_simple"), GearSlot.Weapon2);
        var model = new FairModel("armour.boots", "Normal", DateTime.UtcNow, 100,
            [new("# to maximum Life", 100, 1.1, 0.3), new("#% increased Movement Speed", 30, 1.4, 0.4), new("prop:ev", 300, 0.6, 0.5)], [], [], 0, 0, 0.8, 1, 30, true);
        p.Fair.RecordLive("armour.boots", "Normal", new(0.8, 1, 20, DateTime.UtcNow), model);
        p.Config = cfg; // 미리보기 캐시 비우기
        Preview("preview-02-fair-gear", boots, await p.Preview(boots));
        await Detail("detail-02-fair-gear", boots, await p.Detail(boots));
        Preview("preview-03-weapon-two-slots", bow, await p.Preview(bow));
        await Detail("detail-03-weapon-two-slots", bow, await p.Detail(bow));

        // 보조 손 두 칸
        p.RememberGear(Item("ko_unique_focus"), GearSlot.Offhand);
        p.RememberGear(Item("en_unique_focus_advanced"), GearSlot.Offhand2);
        var focus = p.Parse(Item("ko_unique_focus"));
        Preview("preview-12-offhand-two-slots", focus, new PriceQuote { Source = QuoteSource.Ninja, Divine = 0.5, ExaltedPerDivine = 264, Verdict = Verdict.Sell, Gear = p.GearResultFor(focus) });

        // 판정별
        var cheap = new PriceQuote { Source = QuoteSource.Trade, Divine = 0.004, MinDivine = 0.003, ExaltedPerDivine = 264, Verdict = Verdict.Trash, Total = 2 };
        UnderpriceGuard.Apply(cheap, boots, new VerdictRule());
        Preview("preview-04-check", boots, cheap);
        await Detail("detail-04-check", boots, cheap with { Sale = new(0.003, 0.004, false) });
        Preview("preview-05-valuable", boots, new PriceQuote { Source = QuoteSource.Trade, Divine = 3.4, MinDivine = 2, ExaltedPerDivine = 264, Verdict = Verdict.Valuable, Total = 41, Sale = new(2.5, 3.4, false) });
        Preview("preview-06-trash-cached", bow, new PriceQuote { Source = QuoteSource.Ninja, Divine = 0.002, ExaltedPerDivine = 264, Verdict = Verdict.Trash, FromCache = true, FetchedAt = DateTime.UtcNow.AddMinutes(-42) });
        var currency = p.Parse(Item("ko_currency_divine"));
        Preview("preview-07-currency", currency, await p.Preview(currency));
        await Detail("detail-05-exchange", currency, await p.Detail(currency));
        await Detail("detail-06-error", boots, null, PriceError.RateLimited(120).Message, p.GearResultFor(boots));

        // 실제 창: 포커스를 뺏지 않는 창인지, 화면 안에 뜨는지, 시간이 지나면 닫히는지
        var before = Native.GetForegroundWindow();
        var panel = new PreviewPanel();
        SetCursorPos(Corner().X, Corner().Y); // 마우스가 멀면 바로 닫히므로
        panel.Waiting(DateTime.UtcNow.AddSeconds(77), p.GearResultFor(boots), null, 30, Corner());
        await Task.Delay(300);
        var window = Application.Current.Windows.OfType<FloatingWindow>().First();
        var hwnd = new WindowInteropHelper(window).Handle;
        Native.GetWindowRect(hwnd, out var r);
        Check("창 크기가 내용과 같음", Math.Abs(r.Width - window.ActualWidth * Dpi(window)) <= 2 && r.Width > 100, $"창 {r.Width}×{r.Height}, 내용 {window.ActualWidth:F0}×{window.ActualHeight:F0}");
        Check("화면 오른쪽 아래 구석에서도 화면 안에 뜸", r.Right < Corner().X + 5 && r.Bottom < Corner().Y + 5 && r.Left >= 0, $"{r.Left},{r.Top} ~ {r.Right},{r.Bottom}");
        Grab("preview-08-waiting");
        panel.Choice("어느 무기 칸에 기억할까요? — 재앙 쇠뇌 (포격 석궁)", "지금: 1번 무기 비어 있음 · 2번 무기 비어 있음", [("1번 무기", () => { }), ("2번 무기", () => { })], 30);
        await Task.Delay(200);
        Grab("preview-09-choice");
        panel.Choice("어느 보조 손 칸에 기억할까요? — 재앙 집중구 (룬 집중구)", "지금: 1번 보조 손 비어 있음 · 2번 보조 손 비어 있음", [("1번 보조 손", () => { }), ("2번 보조 손", () => { })], 30);
        await Task.Delay(200);
        Grab("preview-13-offhand-choice");
        panel.Notice("복사해 둔 것은 되돌릴 수 없는 종류였어요(메일 첨부 등)\n필요하면 다시 복사해 주세요", 1);
        panel.Result(boots, await p.Preview(boots), 30, Corner());
        await Task.Delay(200);
        Native.GetWindowRect(hwnd, out r);
        Check("안내가 붙은 시세도 화면 안에 뜸", r.Right < Corner().X + 5 && r.Bottom < Corner().Y + 5 && r.Left >= 0, $"{r.Left},{r.Top} ~ {r.Right},{r.Bottom}");
        Grab("preview-11-notice");
        // 작은 창이 이미 떠 있는데 긴 안내가 붙을 때(장비를 기억하다 깨진 장비 파일을 찾은 때 등): 커져도 바로 화면 안에 있다
        panel.Close();
        panel.Message("내 장비로 기억: 장화 — 폭풍 걸음", 30, Corner());
        await Task.Delay(200);
        panel.Notice("읽지 못한 장비 파일을 남겨 둠: my-gear.broken-2026-12-19-143005.json, my-gear-flasks.broken-2026-12-19-143005.json\n장비 파일에 쓰지 못함: my-gear.json — 앱을 끄면 새로 기억한 것이 사라짐", 30);
        await Task.Delay(200);
        Native.GetWindowRect(new WindowInteropHelper(Application.Current.Windows.OfType<FloatingWindow>().First()).Handle, out r);
        Check("화면 구석의 작은 창에 긴 안내가 붙어도 화면 안", r.Right < Corner().X + 5 && r.Bottom < Corner().Y + 5 && r.Left >= 0 && r.Top >= 0, $"{r.Left},{r.Top} ~ {r.Right},{r.Bottom} / 구석 {Corner().X},{Corner().Y}");
        panel.Close();
        panel.Message("다음 시험", 30, Corner());
        await Task.Delay(200);
        hwnd = new WindowInteropHelper(Application.Current.Windows.OfType<FloatingWindow>().First()).Handle;
        panel.Message(CopySetting.NothingCopiedMessage("Ctrl+Alt+C"), 1);
        await Task.Delay(200);
        Grab("preview-10-message");
        long style = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
        Check("미리보기 창은 포커스를 받지 않는 종류", (style & Native.WS_EX_NOACTIVATE) != 0 && (style & Native.WS_EX_TOOLWINDOW) != 0 && (style & 8) != 0, $"0x{style:X}");
        Check("누르면 활성화하지 않는다고 답함", SendMessage(hwnd, Native.WM_MOUSEACTIVATE, 0, 0) == Native.MA_NOACTIVATE);
        Check("앞 창이 그대로", Native.GetForegroundWindow() == before);
        await Task.Delay(1300);
        Check("시간이 지나면 닫힘", !Application.Current.Windows.OfType<FloatingWindow>().Any());
        panel.Message("마우스 거리", 30, Corner());
        await Task.Delay(200);
        bool near = Application.Current.Windows.OfType<FloatingWindow>().Any();
        SetCursorPos(50, 50);
        await Task.Delay(200);
        Check("마우스가 멀어지면 닫힘", near && !Application.Current.Windows.OfType<FloatingWindow>().Any());
        panel.Message("기다리는 동안 마우스를 이미 옮긴 경우", 30, Corner());
        await Task.Delay(300);
        Check("마우스가 이미 멀리 있어도 새 내용은 보임", Application.Current.Windows.OfType<FloatingWindow>().Any());
        SetCursorPos(400, 400);
        await Task.Delay(200);
        Check("거기서 다시 멀어지면 닫힘", !Application.Current.Windows.OfType<FloatingWindow>().Any());

        var updater = new Updater();
        Check("설치하지 않고 켠 앱은 새 버전을 묻지 않음", updater.State is { Phase: Updater.Phase.Off, Problem: not null }, updater.State.Problem);
        var s = new SettingsWindow(settings, p, updater, () => { }, _ => { }, () => { }, () => { });
        s.Show();
        await Task.Delay(500);
        Check("설정 창 열림", s.ActualHeight > 300, $"{s.ActualWidth:F0}×{s.ActualHeight:F0}");
        var content = (UIElement)s.Content;
        s.Content = null;
        Save("settings", content, 660, back: Brushes.White);
        s.Close();

    }

    /// <summary>떠 있는 창의 내용을 그림으로</summary>
    private static void Grab(string name)
    {
        var w = Application.Current.Windows.OfType<FloatingWindow>().First();
        var content = (UIElement)w.Content;
        w.Content = null;
        Save(name, content);
        w.Content = content;
    }

    private static async Task DetailShot(Pricer p, AppSettings settings, string name, ParsedItem item, PriceQuote? q, string? error = null, GearResult? gear = null, FlaskResult? flask = null)
    {
        var w = new DetailWindow(p, settings, item);
        Save(name, new Border { Width = 460, Height = 760, Background = Ui.Panel, Padding = new(14, 12, 14, 12), Child = w.ViewFor(item, q, error, gear, flask) });
        w.Close();
        await Task.Yield();
    }

    // 플라스크·호신부

    private static IEnumerable<DependencyObject> Inside(DependencyObject d) =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(d)).Select(i => VisualTreeHelper.GetChild(d, i)).SelectMany(c => Inside(c).Prepend(c));

    /// <summary>미리보기를 그 폭으로 펼쳐, 두 줄을 넘쳐 "…"로 끝나는 글들</summary>
    private static List<string> Cut(ParsedItem item, PriceQuote q)
    {
        var view = PreviewPanel.Frame(PreviewPanel.ResultView(item, q));
        System.Windows.Documents.TextElement.SetFontFamily(view, Ui.Font);
        view.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        view.Arrange(new Rect(view.DesiredSize));
        List<string> cut = [];
        foreach (var t in Inside(view).OfType<TextBlock>().Where(t => !double.IsInfinity(t.MaxHeight)))
        {
            var all = Ui.Short(t.Text, 99, t.FontSize, bold: t.FontWeight == FontWeights.SemiBold);
            all.FontFamily = Ui.Font;
            all.Measure(new Size(t.ActualWidth, double.PositiveInfinity));
            if (all.DesiredSize.Height > t.MaxHeight + 1) cut.Add(t.Text);
        }
        return cut;
    }

    private static async Task Flasks()
    {
        var settings = new AppSettings { League = "Normal" };
        Pricer New(string name) => new(Path.Combine(AppContext.BaseDirectory, "data"), new PricerConfig { League = "Normal" }, null, null, Path.Combine(AppSettings.Folder, name, "my-gear.json"), new Http(new Stub()));
        var p = New("flasks");
        PriceQuote Priced(ParsedItem i, Pricer? with = null) => new()
        {
            Source = QuoteSource.Trade, Divine = 0.1, ExaltedPerDivine = 200, Verdict = Verdict.Sell, Total = 3, Gear = (with ?? p).GearResultFor(i), Flask = (with ?? p).FlaskResultFor(i),
            Plan = QueryBuilder.Plan(i), Listings = [.. Enumerable.Range(1, 8).Select(n => new Listing($"l{n}", n * 5, "exalted", DateTime.UtcNow.AddHours(-n), "s", 80, false, [], null))],
        };
        void Preview(string name, ParsedItem i) => Save(name, PreviewPanel.Frame(PreviewPanel.ResultView(i, Priced(i))));
        ParsedItem life = p.Parse(Item("ko_life_flask_magic_advanced")), unique = p.Parse(Item("ko_life_flask_unique_advanced")), thaw = p.Parse(Item("ko_charm_magic_advanced")),
            fresh = p.Parse(Item("ko_charm_new_base"));

        // 내 장비를 다른 것만 기억했을 때
        p.RememberGear(Item("ko_magic_boots"));
        Preview("flask-01-missing", life);
        p.RememberGear(Item("ko_life_flask_magic"));
        p.RememberGear(Item("ko_charm_unique"), GearSlot.Charm1);
        p.RememberGear(Item("en_charm_normal"), GearSlot.Charm2);
        Preview("flask-02-life", life);
        Preview("flask-03-charm-same", thaw);
        Preview("flask-04-charm-other", fresh);
        await DetailShot(p, settings, "flask-05-detail-life", life, Priced(life));
        await DetailShot(p, settings, "flask-06-detail-charm", thaw, Priced(thaw));
        await DetailShot(p, settings, "flask-07-detail-error", fresh, null, PriceError.UnknownItem(fresh.Name).Message, null, p.FlaskResultFor(fresh));
        // 문구가 짐작과 달라 못 읽은 줄
        var odd = p.Parse(Item("ko_life_flask_magic").Replace("5초 동안 355 (augmented) 생명력 회복", "5초 동안 생명력 355 회복"));
        Check("[플라스크] 못 읽은 줄이 있으면 차이 없음이라 하지 않음", p.FlaskResultFor(odd)!.Lines.Any(l => l.StartsWith("읽지 못함: 이 템의 회복 줄")), string.Join(" / ", p.FlaskResultFor(odd)!.Lines));
        Preview("flask-08-unread", odd);

        // 옵션이 많은 고유: 미리보기는 두 줄까지와 "…", 상세는 모두 보이고 매물 자리가 남는다
        Preview("flask-09-long-unique", unique);
        var cut = Cut(unique, Priced(unique));
        Check("[플라스크] 긴 줄도 이 템만·내 것만이 자기 줄에서 시작", Priced(unique).Flask!.Lines.Any(l => l.StartsWith("내 것만")), $"미리보기에서 넘친 줄 {cut.Count}");
        var window = new DetailWindow(p, settings, unique);
        var view = new Border { Width = 460, Height = 760, Padding = new(14, 12, 14, 12), Child = window.ViewFor(unique, Priced(unique)) };
        System.Windows.Documents.TextElement.SetFontFamily(view, Ui.Font);
        view.Measure(new Size(460, 760));
        view.Arrange(new Rect(0, 0, 460, 760));
        view.UpdateLayout();
        var lists = Inside(view).OfType<ScrollViewer>().ToList();
        Check("[플라스크] 상세: 비교 줄은 줄 수를 막지 않고, 매물 목록이 90 넘게 남음",
              Inside(view).OfType<TextBlock>().Where(t => t.Text.StartsWith("내 ") || t.Text.StartsWith("이 템")).All(t => double.IsInfinity(t.MaxHeight)) && lists[^1].ActualHeight >= 90,
              $"위쪽 {lists[0].ActualHeight:F0}(내용 {lists[0].ExtentHeight:F0}), 목록 {lists[^1].ActualHeight:F0}");
        view.Child = null;
        await DetailShot(p, settings, "flask-10-detail-long-unique", unique, Priced(unique));
        window.Close();

        // 마법 옵션의 모든 짝이 미리보기 두 줄 안에 다 들어가는지
        foreach (var (key, head, slot) in new[] { ("lifeFlask", "생명력 플라스크\n아이템 희귀도: 마법\n극한의 생명력 플라스크\n--------\n3초 동안 920 생명력 회복", GearSlot.LifeFlask),
                                                  ("manaFlask", "마나 플라스크\n아이템 희귀도: 마법\n극한의 마나 플라스크\n--------\n3초 동안 310 마나 회복", GearSlot.ManaFlask),
                                                  ("charm", "호신부\n아이템 희귀도: 마법\n해동 호신부\n--------\n3초 지속", GearSlot.Charm1) })
        {
            var options = p.FlaskGuide.Table!.Options[key];
            var texts = KoreanStats();
            string Line(FlaskGuide.Stat s)
            {
                double v = s.Best?[1] ?? 0;
                var t = texts[s.Ref].FirstOrDefault(x => x.Contains("감소") == v < 0) ?? texts[s.Ref][0];
                return t.Replace("#", FlaskText.Num(v));
            }
            var magic = (from a in options where a.Gen == "prefix" from b in options where b.Gen == "suffix"
                         select p.Parse($"아이템 종류: {head}\n사용 시 충전 75 중 10 소모\n--------\n아이템 레벨: 84\n--------\n{string.Join("\n", a.Stats.Concat(b.Stats).Select(Line))}")).ToList();
            int pairs = 0;
            List<string> bad = [];
            foreach (var mine in magic)
                foreach (var other in magic.Where(o => o != mine))
                {
                    pairs++;
                    var q = Priced(other) with { Flask = FlaskCompare.Compare(other, new Dictionary<GearSlot, ParsedItem> { [slot] = mine }, p.FlaskGuide) };
                    bad.AddRange(Cut(other, q));
                }
            Check($"[플라스크] {key} 마법 옵션의 모든 짝이 미리보기에서 잘리지 않음", magic.Count > 10 && bad.Count == 0, $"{pairs}짝 가운데 {bad.Count}줄 잘림 {bad.FirstOrDefault()}");
        }

        // 작은 창들
        var panel = new PreviewPanel();
        SetCursorPos(Corner().X, Corner().Y);
        panel.Waiting(DateTime.UtcNow.AddSeconds(77), null, p.FlaskResultFor(life), 30, Corner());
        await Task.Delay(200);
        Grab("flask-11-waiting");
        panel.Message(PriceError.UnknownItem(fresh.Name).Message, 30, Corner(), p.FlaskResultFor(fresh));
        await Task.Delay(200);
        Grab("flask-12-unknown-base");
        panel.Close();

        // 내 장비 창
        p.RememberGear(Item("ko_mana_flask_normal"));
        var gear = new GearWindow(p, settings);
        gear.Show();
        await Task.Delay(400);
        Check("[플라스크] 내 장비 창: 모든 칸과 많이 쓴 종류", Said(gear) is var said && Enum.GetValues<GearSlot>().All(s => said.Contains(s.Label())) && said.Contains("해동 199 ✓") && said.Contains("내게 없는 종류"), $"{gear.ActualWidth:F0}×{gear.ActualHeight:F0}");
        p.RememberGear(Item("ko_rare_boots_advanced"));
        gear.Refresh();
        await Task.Delay(100);
        Check("[플라스크] 기억이 바뀌면 창도 바뀜", Said(gear).Contains("폭풍 걸음"));
        var scroll = (ScrollViewer)gear.Content;
        var sheet = (UIElement)scroll.Content;
        scroll.Content = null;
        Save("gear-window", sheet, 504, back: Ui.Panel);
        Save("gear-window-problem", GearWindow.View(p.GearSheet() with { Groups = [], Problem = "장비 파일을 다 읽지 못함: my-gear.json — 다음에 기억할 때 이름을 바꿔 남김" }, "Ctrl+Shift+E"), 504, back: Ui.Panel);
        gear.Close();

        Dictionary<string, List<string>> KoreanStats()
        {
            Dictionary<string, List<string>> found = [];
            var stat = "";
            foreach (var f in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "data", "ko.tsv")).Select(l => l.Split('\t')))
            {
                if (f[0] == "S") stat = f[1];
                if (f[0] == "M") (found.TryGetValue(stat, out var l) ? l : found[stat] = []).Add(f[1].Replace("\\n", "\n"));
            }
            return found;
        }
        static string Said(Window w) => string.Join(" | ", Inside(w).OfType<TextBlock>().Select(t => t.Text));
    }

    /// <summary>장비 파일: 윈도우에서만 나는 일(다른 프로그램이 파일을 쥠)과, 켜 둔 채 되살리기</summary>
    private static void GearFiles()
    {
        var dir = Path.Combine(AppSettings.Folder, "files");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "my-gear.json");
        const string good = """{"version":1,"slots":{"belt":{"savedAt":"2026-12-16T14:48:21Z","text":"belt-text"},"boots":{"savedAt":"2026-12-16T14:48:21Z","text":"boots-text"}}}""";
        var boots = Item("ko_magic_boots");
        Pricer New() => new(Path.Combine(AppContext.BaseDirectory, "data"), new PricerConfig(), gearFile: file, http: new Http(new Stub()));
        File.WriteAllText(file, good);
        Pricer p;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            p = New();
            Check("[장비 파일] 다른 프로그램이 쥔 채 켜면 못 읽었다고 알림", p.MyGear.Entries.Count == 0 && p.MyGear.Problem?.StartsWith("장비 파일을 다 읽지 못함: my-gear.json") == true, p.MyGear.Problem);
            p.RememberGear(boots);
            Check("[장비 파일] 쥐고 있는 동안에는 쓰지 못했다고 알림", p.MyGear.HasUnsaved, p.MyGear.Problem);
        }
        Check("[장비 파일] 쥐고 있던 파일은 그대로", File.ReadAllText(file) == good);
        p.RememberGear(boots);
        Check("[장비 파일] 놓으면 저절로 다시 읽고, 기억해도 남은 칸이 있음", p.MyGear.Problem == null && New().MyGear.Entries is { Count: 2 } e && e[GearSlot.Belt].Text == "belt-text" && e[GearSlot.Boots].Text == boots
              && Directory.GetFiles(dir).Length == 1, string.Join(", ", Directory.GetFiles(dir).Select(Path.GetFileName)));

        File.WriteAllText(file, "깨짐");
        p = New();
        File.WriteAllText(file, good); // 켜 둔 채 되살림
        p.RememberGear(Item("en_ring_implicit_advanced"));
        Check("[장비 파일] 켜 둔 채 되살린 파일을 덮어쓰지 않음", New().MyGear.Entries.Count == 3 && File.ReadAllText(file).Contains("boots-text"));

        File.WriteAllText(file, "또 깨짐");
        p = New();
        p.RememberGear(boots);
        var kept = Directory.GetFiles(dir, "my-gear.broken-*.json");
        Check("[장비 파일] 깨진 채 기억하면 원본을 이름 바꿔 남김", kept.Length == 1 && File.ReadAllText(kept[0]) == "또 깨짐", string.Join(", ", kept.Select(Path.GetFileName)));

        // "모두 지우고 끄기"는 남겨 둔 장비 파일까지 지운다. 다른 파일은 그대로
        var before = AppSettings.Folder;
        AppSettings.Folder = dir;
        p.RememberGear(Item("ko_life_flask_magic"));
        File.WriteAllText(Path.Combine(dir, "my-notes.txt"), "x");
        AppSettings.DeleteAll();
        AppSettings.Folder = before;
        Check("[장비 파일] 모두 지우기: 장비 파일 셋 다", Directory.GetFiles(dir).Select(Path.GetFileName).SequenceEqual(["my-notes.txt"]), string.Join(", ", Directory.GetFiles(dir).Select(Path.GetFileName)));
    }

    /// <summary>첫 모니터의 오른쪽 아래 구석(실제 픽셀)</summary>
    private static Native.POINT Corner()
    {
        var info = new Native.MONITORINFO { Size = Marshal.SizeOf<Native.MONITORINFO>() };
        Native.GetMonitorInfo(Native.MonitorFromPoint(default, 1), ref info);
        return new() { X = info.Monitor.Right - 5, Y = info.Monitor.Bottom - 5 };
    }
    private static double Dpi(Visual v) => VisualTreeHelper.GetDpi(v).DpiScaleX;
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateEnhMetaFileW(IntPtr dc, string? file, IntPtr rect, string? description);
    [DllImport("gdi32.dll")] private static extern IntPtr CloseEnhMetaFile(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool LineTo(IntPtr dc, int x, int y);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int x, int y, uint data, nint extra);

    // 처음부터 끝까지: 가짜 게임 창에서 단축키 → 복사 → 조회 → 미리보기

    private static async Task EndToEnd()
    {
        using var app = new TrayApp(new Http(new Stub()));
        System.Windows.Clipboard.SetText("사용자가 복사해 둔 글자");
        int copies = 0, others = 0;
        bool advanced = false;
        var gives = "ko_rare_boots_advanced";
        Window Fake(string title)
        {
            var w = new Window { Title = title, Width = 400, Height = 300 };
            w.PreviewKeyDown += (_, e) =>
            {
                var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
                if (key == System.Windows.Input.Key.C)
                {
                    copies++;
                    advanced = System.Windows.Input.Keyboard.Modifiers == (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Alt);
                    System.Windows.Clipboard.SetText(Item(gives));
                }
                else if (key is not (System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.LeftShift)) others++;
            };
            w.Show();
            w.Activate();
            return w;
        }
        static string Texts() => string.Join(" | ", Application.Current.Windows.OfType<FloatingWindow>().SelectMany(w => Walk(w)).OfType<TextBlock>().Select(t => t.Text));
        static IEnumerable<DependencyObject> Walk(DependencyObject d) =>
            Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(d)).Select(i => VisualTreeHelper.GetChild(d, i)).SelectMany(c => Walk(c).Prepend(c));
        static async Task Press(params int[] keys)
        {
            Send([.. keys.Select(k => (k, true))]);
            await Task.Delay(1500);
            Send([.. Enumerable.Reverse(keys).Select(k => (k, false))]);
            await Task.Delay(200);
        }
        static void Send((int Vk, bool Down)[] keys) { foreach (var k in keys) Person.Key(k.Vk, k.Down); }

        var notepad = Fake("메모장");
        await Task.Delay(300);
        Check("시험용 창이 앞으로 옴", Native.GetForegroundWindow() == new WindowInteropHelper(notepad).Handle);
        await Press(Native.VK_LCONTROL, 'D');
        Check("다른 프로그램에서는 단축키가 동작하지 않고 그 프로그램이 Ctrl+D 를 받음", copies == 0 && others > 0 && Texts() == "", $"복사 {copies}, 그 프로그램이 받은 키 {others}");

        others = 0;
        var game = Fake("Path of Exile 2");
        await Task.Delay(300);
        Check("게임 창 알아보기(제목)", GameWindow.IsActive);
        await Press(Native.VK_LCONTROL, 'D');
        Check("Ctrl+D 한 번에 복사 키 한 번", copies == 1, copies);
        Check("고급 복사(Ctrl+Alt+C)로 들어감", advanced);
        Check("게임은 D 키를 받지 않음", others == 0, others);
        var shown = Texts();
        Check("미리보기가 뜸", shown.Contains("폭풍 걸음") && shown.Contains("클릭 = 상세보기"), shown);
        Check("게임이 앞 창 그대로", Native.GetForegroundWindow() == new WindowInteropHelper(game).Handle);
        Check("클립보드를 되돌림", System.Windows.Clipboard.GetText() == "사용자가 복사해 둔 글자", System.Windows.Clipboard.GetText());

        // 마우스로 미리보기를 누르면 상세가 열리고, 게임은 앞 창 그대로여야 한다
        async Task Click(FrameworkElement e, double dx = 0, double dy = 0)
        {
            var p = e.PointToScreen(new Point(e.ActualWidth / 2, e.ActualHeight / 2));
            SetCursorPos((int)p.X, (int)p.Y);
            await Task.Delay(120);
            mouse_event(2, 0, 0, 0, 0);
            await Task.Delay(80);
            if (dx != 0 || dy != 0) { SetCursorPos((int)(p.X + dx), (int)(p.Y + dy)); await Task.Delay(120); }
            mouse_event(4, 0, 0, 0, 0);
            await Task.Delay(300);
        }
        bool GameInFront() => Native.GetForegroundWindow() == new WindowInteropHelper(game).Handle;
        T? Find<T>(string text) where T : FrameworkElement => Application.Current.Windows.OfType<FloatingWindow>().SelectMany(w => Walk(w)).OfType<T>()
            .FirstOrDefault(e => e is TextBlock t ? t.Text.Contains(text) : Walk(e).OfType<TextBlock>().Any(t => t.Text.Contains(text)));
        await Click(Find<TextBlock>("클릭 = 상세보기")!);
        await Task.Delay(700);
        Check("미리보기를 누르면 상세가 열림", Texts().Contains("검색 조건") && !Texts().Contains("클릭 = 상세보기"));
        Check("눌러도 게임이 앞 창 그대로", GameInFront());
        await Click(Find<CheckBox>("회피 210")!);
        Check("조건 체크를 끄면 단추 글자가 바뀜", Texts().Contains("바뀐 조건으로 다시 검색") && Find<CheckBox>("회피 210")!.IsChecked == false && GameInFront());
        await Click(Find<RadioButton>("접속 중")!);
        Check("매물 범위 바꾸기", Find<RadioButton>("접속 중")!.IsChecked == true && GameInFront());
        await Click(Find<Button>("바뀐 조건으로 다시 검색")!);
        await Task.Delay(700);
        Check("바뀐 조건으로 다시 검색", Texts().Contains("다시 검색") && !Texts().Contains("바뀐 조건으로") && Stub.LastSearch.Contains("\"online\"") && !Stub.LastSearch.Contains("\"ev\""), Stub.LastSearch);
        var detail = Application.Current.Windows.OfType<DetailWindow>().Single();
        Native.GetWindowRect(new WindowInteropHelper(detail).Handle, out var from);
        await Click(Find<TextBlock>("폭풍 걸음")!, -60, 35);
        Native.GetWindowRect(new WindowInteropHelper(detail).Handle, out var to);
        Check("끌어서 옮기기", (to.Left - from.Left, to.Top - from.Top) == (-60, 35) && GameInFront(), $"{to.Left - from.Left},{to.Top - from.Top}");
        Check("상세 창 크기(배율 적용)", Math.Abs(to.Width - 460 * Dpi(detail)) <= 2, $"{to.Width}×{to.Height}, 배율 {Dpi(detail)}");
        await Click(Find<Button>("×")!);
        Check("× 로 닫힘", Texts() == "" && GameInFront());

        // 캐시에서 다시 띄워 Esc 로 닫기
        SetCursorPos(100, 100);
        copies = others = 0;
        await Press(Native.VK_LCONTROL, 'D');
        Check("같은 템은 캐시에서", Texts().Contains("캐시(1분 안)"), Texts());
        Send([(Native.VK_ESCAPE, true)]);
        await Task.Delay(150);
        Send([(Native.VK_ESCAPE, false)]);
        await Task.Delay(200);
        Check("Esc 로 닫히고 게임도 Esc 를 받음", Texts() == "" && others == 1, others);

        copies = 0;
        await Press(Native.VK_LCONTROL, Native.VK_LSHIFT, 'D');
        shown = Texts();
        Check("Ctrl+Shift+D: 복사 한 번, 상세 창", copies == 1 && advanced && shown.Contains("검색 조건") && shown.Contains("실시간"), $"복사 {copies}, 고급 {advanced}");
        Check("상세 창이 떠도 게임이 앞 창 그대로", Native.GetForegroundWindow() == new WindowInteropHelper(game).Handle);
        foreach (var w in Application.Current.Windows.OfType<DetailWindow>().ToList()) w.Close();

        copies = 0;
        await Press(Native.VK_LCONTROL, Native.VK_LSHIFT, 'E');
        Check("Ctrl+Shift+E: 내 장비로 기억", copies == 1 && Texts().Contains("내 장비로 기억: 장화") && File.Exists(Path.Combine(AppSettings.Folder, "my-gear.json")), Texts());

        // 무기는 1번·2번 칸을 물어본다
        gives = "ko_rare_crossbow";
        await Press(Native.VK_LCONTROL, Native.VK_LSHIFT, 'E');
        Check("무기 칸 묻기", Texts().Contains("어느 무기 칸에 기억할까요?"), Texts());
        await Click(Find<Button>("2번 무기")!);
        Check("2번 무기 칸에 기억", Texts().Contains("내 장비로 기억: 2번 무기 — 재앙 쇠뇌") && GameInFront(), Texts());

        // 호신부는 세 칸 중 어디인지, 같은 호신부면 묻지 않는다
        gives = "ko_charm_unique";
        await Press(Native.VK_LCONTROL, Native.VK_LSHIFT, 'E');
        Check("호신부 칸 묻기", Texts().Contains("어느 호신부 칸에 기억할까요?") && Texts().Contains("호신부 3 비어 있음"), Texts());
        Grab("flask-13-choice");
        await Task.Delay(100); // 창에 내용을 돌려놓은 것이 다시 펼쳐질 때까지
        await Click(Find<Button>("호신부 3")!);
        Check("호신부 3 칸에 기억", Texts().Contains("내 장비로 기억: 호신부 3 — 태동하는 희망") && GameInFront(), Texts());
        await Press(Native.VK_LCONTROL, Native.VK_LSHIFT, 'E');
        Check("같은 호신부는 묻지 않고 그 칸", Texts().Contains("내 장비로 기억: 호신부 3"), Texts());
        gives = "ko_life_flask_magic";
        await Press(Native.VK_LCONTROL, Native.VK_LSHIFT, 'E');
        Check("플라스크는 묻지 않음", Texts().Contains("내 장비로 기억: 생명력 플라스크") && File.ReadAllText(Path.Combine(AppSettings.Folder, "my-gear-flasks.json")).Contains("lifeFlask"), Texts());
        gives = "ko_life_flask_magic_advanced";
        await Press(Native.VK_LCONTROL, 'D');
        Check("플라스크 미리보기에 다른 점", Texts().Contains("내 장비 대비: 회복량 355(5초)→1104(3초)") && Texts().Contains("내 것만 있는 옵션"), Texts());
        await Press(Native.VK_LCONTROL, Native.VK_LSHIFT, 'D');
        Check("플라스크 상세에 최고 값과 많이 쓴 종류", Texts().Contains("최고 1등급은 -30~-32%") && Texts().Contains("상위권이 많이 쓴 생명력 플라스크"), Texts());
        foreach (var w in Application.Current.Windows.OfType<DetailWindow>().ToList()) w.Close();
        // 장비 파일이 깨진 채 기억하면 남겨 둔 파일 이름을 알린다
        File.WriteAllText(Path.Combine(AppSettings.Folder, "my-gear.json"), "깨짐");
        gives = "ko_magic_boots";
        await Press(Native.VK_LCONTROL, Native.VK_LSHIFT, 'E');
        Check("깨진 장비 파일을 남기고 알림", Texts().Contains("내 장비로 기억: 장화") && Texts().Contains("읽지 못한 장비 파일을 남겨 둠: my-gear.broken-"), Texts());
        Grab("flask-14-kept-file");
        Send([(Native.VK_ESCAPE, true), (Native.VK_ESCAPE, false)]);
        await Task.Delay(200);

        // 게임이 복사에 답하지 않을 때
        System.Windows.Clipboard.SetText("그대로 있어야 함");
        game.Close();
        var deaf = new Window { Title = "Path of Exile 2", Width = 300, Height = 200 };
        deaf.Show();
        deaf.Activate();
        await Task.Delay(300);
        await Press(Native.VK_LCONTROL, 'D');
        Check("복사가 안 되면 안내", Texts().Contains("템을 못 읽었어요"), Texts());
        Check("복사가 안 돼도 클립보드 그대로", System.Windows.Clipboard.GetText() == "그대로 있어야 함");
        Check("눌린 채 남은 키 없음", !Native.IsDown(Native.VK_CONTROL) && !Native.IsDown(Native.VK_MENU) && !Native.IsDown(Native.VK_SHIFT));
        deaf.Close();
        notepad.Close();
    }
}
