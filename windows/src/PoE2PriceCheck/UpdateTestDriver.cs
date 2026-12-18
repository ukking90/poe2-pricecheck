#if UPDATE_TEST
using System.Windows.Threading;

namespace PoE2PriceCheck;

/// <summary>업데이트 시험(tests/update)이 설치된 앱을 바깥에서 조종하는 통로. -p:UpdateTest=true 로 만든 빌드에만 들어간다.
/// %TEMP%\poe2-update-test\cmd.txt 에 적힌 "check"·"update" 를 사용자가 누른 것처럼 하고, 상태가 바뀔 때마다 log.txt 에 적는다.</summary>
internal static class UpdateTestDriver
{
    public static void Attach(Updater updater, Action updateNow)
    {
        var dir = Path.Combine(Path.GetTempPath(), "poe2-update-test");
        Directory.CreateDirectory(dir);
        void Log(string text) => File.AppendAllText(Path.Combine(dir, "log.txt"), $"[{updater.CurrentVersion}] {text}\n");
        Log($"켜짐 {updater.State.Phase} {updater.State.Problem}");
        updater.Changed += () => Log($"{updater.State.Phase} {updater.State.Version} {updater.State.Percent}% {updater.State.Problem}");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            var file = Path.Combine(dir, "cmd.txt");
            if (!File.Exists(file)) return;
            var cmd = File.ReadAllText(file).Trim();
            File.Delete(file);
            Log("명령 " + cmd);
            if (cmd == "check") _ = updater.Check(); else if (cmd == "update") updateNow();
        };
        timer.Start();
    }
}
#endif
