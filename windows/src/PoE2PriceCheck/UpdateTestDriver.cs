#if UPDATE_TEST
using System.Windows.Threading;

namespace PoE2PriceCheck;

/// <summary>업데이트 시험(tests/update)이 설치된 앱을 바깥에서 조종하는 통로. -p:UpdateTest=true 로 만든 빌드에만 들어간다.
/// %TEMP%\poe2-update-test\cmd.txt 에 적힌 "check"·"update" 를 사용자가 누른 것처럼 하고("off" 는 설정에서 끄기, "startup" 은 윈도우 켤 때 저절로 시작 켜기), 상태나 떠 있는 창이 바뀔 때마다 log.txt 에 적는다.
/// 화면이 0.7초 넘게 멈췄던 것도 적는다.</summary>
internal static class UpdateTestDriver
{
    public static void Attach(Updater updater, Action updateNow, Action off)
    {
        var dir = Path.Combine(Path.GetTempPath(), "poe2-update-test");
        Directory.CreateDirectory(dir);
        void Log(string text) => File.AppendAllText(Path.Combine(dir, "log.txt"), $"[{updater.CurrentVersion}] {text}\n");
        Log($"켜짐 {updater.State.Phase} {updater.State.Problem}");
        updater.Changed += () => Log($"{updater.State.Phase} {updater.State.Version} {updater.State.Percent}% {updater.State.Problem}");
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(200) };
        var since = System.Diagnostics.Stopwatch.StartNew();
        string windows = "";
        timer.Tick += (_, _) =>
        {
            if (since.ElapsedMilliseconds > 900) Log($"화면 멈춤 {since.ElapsedMilliseconds - 200}ms");
            since.Restart();
            var now = string.Join(", ", System.Windows.Application.Current.Windows.OfType<System.Windows.Window>().Where(w => w.IsVisible).Select(w => w.Title.Length > 0 ? w.Title : w.GetType().Name));
            if (now != windows) Log($"창 [{windows = now}]");
            var file = Path.Combine(dir, "cmd.txt");
            if (!File.Exists(file)) return;
            var cmd = File.ReadAllText(file).Trim();
            File.Delete(file);
            Log("명령 " + cmd);
            if (cmd == "check") _ = updater.Check(); else if (cmd == "update") updateNow(); else if (cmd == "off") off(); else if (cmd == "startup") Log($"시작 등록 {StartAtLogin.Set(true)} {StartAtLogin.Now}");
        };
        timer.Start();
    }
}
#endif
