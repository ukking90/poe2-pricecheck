using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using PoE2PriceCheck;
using Forms = System.Windows.Forms;

/// <summary>앱이 꺼지는 순간의 단축키. 떼는 일은 화면 일이 더 돌아야 하는데 앱이 끝나면 돌지 않으므로, 프로세스가 정말로 끝나야 문제가 드러난다.
/// 그래서 앱을 따로 띄우고(--quit) 그쪽에서 정해진 때에 정해진 길로 끈다. 고치기 전 코드에도 그대로 돌려 볼 수 있게 안쪽 이름은 찾아서 쓴다.</summary>
internal static class Quitting
{
    private const string Down = "누르는 동안", Queued = "쌓인 동안";
    private static EventWaitHandle Signal(string folder, string name) => new(false, EventResetMode.AutoReset, $"poe2-quit-{name}-{Path.GetFileName(folder)}");

    // 꺼지는 쪽

    public static int Host(string way, string when, string folder)
    {
        Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        AppSettings.Folder = folder;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        TrayApp? tray = null;
        app.Startup += async (_, _) =>
        {
            tray = new TrayApp(new Http(new Stub()));
            await Task.Delay(300);
            new Thread(() =>
            {
                Signal(folder, "ready").Set();
                if (when == Down)
                {
                    while (!Native.IsDown('C')) Thread.SpinWait(20);
                    app.Dispatcher.BeginInvoke(DispatcherPriority.Send, () => Leave(tray, way));
                }
                else
                {
                    Signal(folder, "go").WaitOne();
                    // Update.exe 를 켜는 동안처럼 화면이 멈춘 사이에 단축키가 쌓이고, 밀린 화면 일 때문에 꺼지기까지 조금 걸린다
                    app.Dispatcher.BeginInvoke(DispatcherPriority.Send, () =>
                    {
                        Signal(folder, "blocked").Set();
                        Thread.Sleep(150);
                        for (int i = 0; i < 5; i++) app.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => Thread.Sleep(10));
                        Leave(tray, way);
                    });
                }
            }) { IsBackground = true }.Start();
        };
        app.Exit += (_, _) => tray?.Dispose(); // Program 과 같다
        return app.Run();
    }

    private static void Leave(TrayApp tray, string way)
    {
        object? Call(string name, params object[] args) => typeof(TrayApp).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(tray, args);
        if (way == "로그오프") Application.Current.Shutdown(); // 윈도우가 끝낼 때 WPF 가 하는 일
        else if (way == "모두 지우기") Call("Forget");
        else
        {
            var menu = new Forms.ContextMenuStrip();
            Call("FillMenu", menu.Items);
            menu.Items.Cast<Forms.ToolStripItem>().First(i => i.Text == way).PerformClick();
        }
    }

    // 보는 쪽

    private static async Task<(Process App, string Folder)> Start(string way, string when)
    {
        var folder = Path.Combine(Path.GetTempPath(), "poe2-quit-" + Guid.NewGuid().ToString("N"));
        var before = AppSettings.Folder;
        AppSettings.Folder = folder;
        new AppSettings { League = "Normal" }.Save();
        AppSettings.Folder = before;
        var ready = Signal(folder, "ready");
        var app = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { ArgumentList = { "--quit", way, when, folder } })!;
        await Task.Run(() => ready.WaitOne(20000));
        return (app, folder);
    }

    private static async Task<bool> Ended(Process app, string folder)
    {
        bool ended = await Task.Run(() => app.WaitForExit(10000));
        if (!ended) app.Kill();
        app.Dispose();
        try { Directory.Delete(folder, true); } catch (IOException) { }
        await Task.Delay(50);
        return ended;
    }

    internal static string Held() => string.Join("+", new[] { (0x11, "Ctrl"), (0x12, "Alt"), (0x10, "Shift"), ('C', "C") }.Where(k => Native.IsDown(k.Item1)).Select(k => k.Item2)) is { Length: > 0 } s ? s : "없음";
    internal static void LetGo() { foreach (int k in new[] { 0xA2, 0xA3, 0xA0, 0xA1, 0xA4, 0xA5, 'C' }) if (Native.IsDown(k)) Person.Key(k, false); }

    public static async Task Run(string item)
    {
        using var game = new Game("Path of Exile 2") { Gives = item };
        await Task.Delay(200);
        foreach (var way in new[] { "종료", "모두 지우기", "로그오프" })
        {
            List<string> bad = [];
            for (int i = 0; i < 5; i++)
            {
                var (app, folder) = await Start(way, Down);
                game.Clear();
                Person.Key(0xA2, true);
                Person.Key(0xA0, true);
                await Person.Tap('E');
                bool ended = await Ended(app, folder);
                // 사용자는 아직 Ctrl+Shift 를 쥐고 있다
                if (!ended || game.Copies != 1 || Held() != "Ctrl+Shift") bad.Add($"{(ended ? "" : "안 꺼짐 ")}복사 {game.Copies}번 {Held()}");
                Person.Key(0xA0, false);
                Person.Key(0xA2, false);
                await Task.Delay(50);
                if (Held() != "없음") bad.Add($"손 뗀 뒤 {Held()}");
                LetGo();
            }
            Smoke.Check($"[끄기] 복사 키를 누른 바로 그때 {way}(5번): 쥔 키만 남음", bad.Count == 0, string.Join(", ", bad));
        }
        List<string> late = [];
        for (int i = 0; i < 12; i++)
        {
            var (app, folder) = await Start("종료", Queued);
            game.Clear();
            var blocked = Signal(folder, "blocked");
            Signal(folder, "go").Set();
            await Task.Run(() => blocked.WaitOne(5000));
            await Task.Delay(i * 8); // 멈춘 150ms 안의 여러 때
            Person.Key(0xA2, true);
            Person.Key('D', true);
            await Task.Delay(40);
            Person.Key('D', false);
            Person.Key(0xA2, false);
            bool ended = await Ended(app, folder);
            if (!ended || game.Copies != 0 || Held() != "없음") late.Add($"{i * 8}ms {(ended ? "" : "안 꺼짐 ")}복사 {game.Copies}번 {Held()}");
            LetGo();
        }
        Smoke.Check("[끄기] 화면이 멈춘 사이 쌓인 단축키(12번): 복사 키를 보내지 않고 남는 키 없음", late.Count == 0, string.Join(", ", late));
    }
}
