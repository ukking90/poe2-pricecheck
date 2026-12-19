using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

/// <summary>.NET 이 앱보다 먼저 불러 주는 조각(DOTNET_STARTUP_HOOKS). %TEMP%\poe2-press\cmd.txt 에 적힌 글의 단추를 설정 창에서 누르고,
/// 업데이트 칸의 글이 바뀔 때마다 log.txt 에 적는다.</summary>
internal static class StartupHook
{
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "poe2-press");

    public static void Initialize() => new Thread(Watch) { IsBackground = true }.Start();

    private static void Watch()
    {
        Directory.CreateDirectory(Folder);
        while (Application.Current == null) Thread.Sleep(100);
        Application.Current.Dispatcher.Invoke(Start);
    }

    private static void Start()
    {
        var version = Application.ResourceAssembly.GetName().Version!.ToString(3);
        void Log(string s) => File.AppendAllText(Path.Combine(Folder, "log.txt"), $"[{version}] {s}\n");
        Log("켜짐");
        string last = "", cmd = Path.Combine(Folder, "cmd.txt");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            var parts = Application.Current.Windows.OfType<Window>().Where(w => w.Title == "PoE2 시세 확인 설정").SelectMany(Walk).ToList();
            var now = string.Join(" / ", parts.OfType<TextBlock>().Select(t => t.Text).Where(t => t.Contains("버전") || t.Contains("업데이트") || t.Contains("확인하지")));
            if (now != last) Log(last = now);
            if (!File.Exists(cmd)) return;
            var text = File.ReadAllText(cmd).Trim();
            File.Delete(cmd);
            var button = parts.OfType<Button>().FirstOrDefault(b => b.IsVisible && b.IsEnabled && b.Content is string s && s.StartsWith(text));
            Log(button == null ? $"누를 수 없음: {text}" : $"누름: {button.Content}");
            button?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        };
        timer.Start();
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject d) =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(d)).Select(i => VisualTreeHelper.GetChild(d, i)).SelectMany(c => Walk(c).Prepend(c));
}
