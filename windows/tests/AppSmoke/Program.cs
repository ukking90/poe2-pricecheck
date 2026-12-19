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
        // 업데이트 시험용: 그 제목의 창을 앞에 띄워 두기만 한다(--window <제목> <초>)
        if (args is ["--window", var title, var seconds])
        {
            var fake = new Application();
            var w = new Window { Title = title, Width = 300, Height = 200 };
            w.ContentRendered += async (_, _) => { w.Activate(); await Task.Delay(int.Parse(seconds) * 1000); w.Close(); };
            return fake.Run(w);
        }
        Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false).Run(); // 앱의 Main 처럼. 없으면 Updater 를 만들 수 없다
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        Directory.CreateDirectory(_out = Path.GetFullPath(args[0]));
        AppSettings.Folder = Path.Combine(Path.GetTempPath(), "poe2-smoke-" + Guid.NewGuid().ToString("N"));
        bool onlyRegression = args.Contains("--regression");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                if (!onlyRegression)
                {
                    Settings();
                    Cookie();
                    Keys();
                    Clipboard();
                    await Views();
                    await EndToEnd();
                }
                await Regression.Run();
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
        async Task Detail(string name, ParsedItem item, PriceQuote? q, string? error = null, GearResult? gear = null)
        {
            var w = new DetailWindow(p, settings, item);
            Save(name, new Border { Width = 460, Height = 760, Background = Ui.Panel, Padding = new(14, 12, 14, 12), Child = w.ViewFor(item, q, error, gear) });
            w.Close();
            await Task.Yield();
        }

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
        panel.Waiting(DateTime.UtcNow.AddSeconds(77), p.GearResultFor(boots), 30, Corner());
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
        panel.Notice("복사해 둔 것은 되돌릴 수 없는 종류였어요(메일 첨부 등)\n필요하면 다시 복사해 주세요", 1);
        panel.Result(boots, await p.Preview(boots), 30, Corner());
        await Task.Delay(200);
        Native.GetWindowRect(hwnd, out r);
        Check("안내가 붙은 시세도 화면 안에 뜸", r.Right < Corner().X + 5 && r.Bottom < Corner().Y + 5 && r.Left >= 0, $"{r.Left},{r.Top} ~ {r.Right},{r.Bottom}");
        Grab("preview-11-notice");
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

        void Grab(string name)
        {
            var w = Application.Current.Windows.OfType<FloatingWindow>().First();
            var content = (UIElement)w.Content;
            w.Content = null;
            Save(name, content);
            w.Content = content;
        }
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
