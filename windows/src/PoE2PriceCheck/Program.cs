using System.Windows;
using Velopack;

namespace PoE2PriceCheck;

internal static class Program
{
    private const string InstanceName = @"Local\PoE2PriceCheck.Show";
    private static EventWaitHandle? _instance;
    private static RegisteredWaitHandle? _wait;
    private static TrayApp? _app;

    [STAThread]
    private static int Main(string[] args)
    {
        bool updated = false;
        // 설치·업데이트·제거 때 Velopack 이 이 앱을 잠깐 부르는 일을 먼저 처리한다(그때는 여기서 끝난다).
        // 받아 둔 새 버전을 Velopack 이 여기서 바로 적용하게 두지 않는다: 켤 때 저절로 하는 일은 Updater 가 해시를 보고, 실패하면 되풀이하지 않게 한다
        VelopackApp.Build().SetAutoApplyOnStartup(false)
            .OnBeforeUninstallFastCallback(_ => { CookieStore.Delete(); StartAtLogin.Set(false); }) // 제거하면 로그인 값과 시작 앱 등록은 남기지 않는다
            .OnRestarted(_ => updated = true)
            .Run();
        // 설치 폴더를 작업 폴더로 쥐고 있으면(이 앱이 연 브라우저도 물려받는다) 업데이트가 폴더를 바꿔 끼우지 못한다
        Environment.CurrentDirectory = Environment.SystemDirectory;
        bool quiet = args.Contains(StartAtLogin.Argument); // 윈도우가 켜지면서 저절로 켠 것
        if (!TakeSingleInstance(show: !quiet)) return 0; // 이미 떠 있으면 그쪽 설정 창을 열고 끝낸다(저절로 켠 것이면 열지 않고)
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // 화면 쪽에서 놓친 오류로 앱이 꺼지지 않게: 까닭을 보여 주고 계속 떠 있는다
        app.DispatcherUnhandledException += (_, e) =>
        {
            MessageBox.Show($"예상하지 못한 오류가 났어요. 앱은 계속 켜져 있습니다.\n\n{e.Exception.Message}", "PoE2 시세 확인", MessageBoxButton.OK, MessageBoxImage.Warning);
            e.Handled = true;
        };
        app.Startup += (_, _) => _app = new TrayApp(updated: updated, quiet: quiet);
        app.Exit += (_, _) => { _app?.Dispose(); ReleaseSingleInstance(); };
        return app.Run();
    }

    /// <summary>처음 뜬 것이면 true. 이미 떠 있으면 그쪽에 알리고 false</summary>
    /// <param name="show">이미 떠 있는 쪽의 설정 창을 열지</param>
    public static bool TakeSingleInstance(bool show = true)
    {
        try
        {
            _instance = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName, out bool first);
            if (!first) { if (show) _instance.Set(); _instance.Dispose(); _instance = null; return false; }
        }
        catch (UnauthorizedAccessException) { return false; } // 관리자 권한으로 떠 있는 것이 있다
        _wait = ThreadPool.RegisterWaitForSingleObject(_instance, (_, _) => Application.Current?.Dispatcher.BeginInvoke(() => _app?.OpenSettings()), null, -1, false);
        return true;
    }

    public static void ReleaseSingleInstance()
    {
        _wait?.Unregister(null);
        _instance?.Dispose();
        (_wait, _instance) = (null, null);
    }
}
