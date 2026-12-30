using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using PoE2PriceCheck;

/// <summary>"윈도우 켤 때 저절로 시작": 앱을 통째로 띄우고 설정 창의 체크 상자를 누른다. 진짜 시작 목록 대신 시험용 레지스트리 자리를 쓴다.
/// 정말로 윈도우가 켜질 때 도는지, 업데이트·제거 뒤에 어떻게 되는지는 tests/update/run.sh 가 본다.</summary>
internal static class Startup
{
    private const string Root = @"Software\PoE2PriceCheck-smoke", Run = Root + @"\Run", Approved = Root + @"\Explorer\StartupApproved\Run", Name = "PoE2PriceCheck";
    private static void Check(string what, bool ok, object? detail = null) => Smoke.Check($"[시작] {what}", ok, detail);
    private static object? Read(string key) { using var k = Registry.CurrentUser.OpenSubKey(key); return k?.GetValue(Name); }
    private static void Write(string key, object value) { using var k = Registry.CurrentUser.CreateSubKey(key); k.SetValue(Name, value); }
    /// <summary>작업 관리자가 적는 모양: 첫 바이트와 끈 시각(12바이트)</summary>
    private static void TaskManager(byte first) => Write(Approved, new byte[] { first, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 });
    private static IEnumerable<DependencyObject> Walk(DependencyObject d) =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(d)).Select(i => VisualTreeHelper.GetChild(d, i)).SelectMany(c => Walk(c).Prepend(c));
    internal static SettingsWindow? Window => Application.Current.Windows.OfType<SettingsWindow>().FirstOrDefault();
    private static T Part<T>(string text) where T : ContentControl => Walk(Window!).OfType<T>().First(b => b.Content is string s && s.StartsWith(text));
    private static CheckBox Box => Part<CheckBox>("윈도우 켤 때 저절로 시작");
    internal static bool Says(string text) => Walk(Window!).OfType<TextBlock>().Any(t => t.IsVisible && t.Text.Contains(text));
    /// <summary>마우스로 누른 것과 같은 길(체크가 바뀌고 Click 이 난다)</summary>
    internal static async Task Click(ButtonBase b) { typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(b, null); await Task.Delay(100); }

    public static async Task RunAll(Action<string, UIElement> shot)
    {
        var before = StartAtLogin.Root;
        StartAtLogin.Root = Root;
        Registry.CurrentUser.DeleteSubKeyTree(Root, throwOnMissingSubKey: false);
        try { await Switching(shot); await Quiet(); await ThreeRings(); }
        finally { StartAtLogin.Root = before; Registry.CurrentUser.DeleteSubKeyTree(Root, throwOnMissingSubKey: false); }
    }

    private static async Task Switching(Action<string, UIElement> shot)
    {
        var command = $"\"{Environment.ProcessPath}\" --startup";
        new AppSettings { League = "Normal" }.Save();
        using var app = new TrayApp(new Http(new Stub()));
        app.OpenSettings();
        await Task.Delay(500);
        Check("기본은 꺼짐, 아무것도 적지 않음", Box.IsChecked == false && Read(Run) == null && StartAtLogin.Now == StartAtLogin.Status.Off);
        await Click(Box);
        Check("켜면 지금 사용자의 시작 목록에 이 앱을 적음", Box.IsChecked == true && Read(Run) as string == command, Read(Run));

        // 작업 관리자에서 끄고 설정 창으로 돌아옴
        var other = new Window { Title = "작업 관리자", Width = 200, Height = 100 };
        async Task Away(Action change) { if (!other.IsVisible) other.Show(); other.Activate(); await Task.Delay(200); change(); Window!.Activate(); await Task.Delay(200); }
        await Away(() => TaskManager(3));
        Check("작업 관리자에서 끄고 돌아오면 체크가 풀리고 까닭이 보임", Box.IsChecked == false && Says("작업 관리자의 시작 앱에서 꺼 두었어요") && Read(Run) != null);
        var content = (UIElement)Window!.Content;
        Window.Content = null;
        shot("settings-startup-off-in-windows", content);
        Window.Content = content;
        await Task.Delay(200);
        await Away(() => TaskManager(2));
        Check("작업 관리자에서 켜고 돌아오면 다시 체크됨", Box.IsChecked == true && !Says("작업 관리자"));
        foreach (var (first, on) in new[] { (7, false), (6, true), (1, false), (0, true) })
        {
            TaskManager((byte)first);
            Check($"작업 관리자의 표시 {first:X2} = {(on ? "켬" : "끔")}", StartAtLogin.Now == (on ? StartAtLogin.Status.On : StartAtLogin.Status.TurnedOffInWindows));
        }
        await Away(() => TaskManager(3));
        await Click(Box);
        Check("작업 관리자에서 꺼 둔 것을 여기서 체크하면 정말 켜짐", Box.IsChecked == true && Read(Approved) == null && Read(Run) as string == command && !Says("작업 관리자"));
        await Click(Box);
        Check("끄면 등록을 지움", Box.IsChecked == false && Read(Run) == null && Read(Approved) == null);

        // 다른 자리에 있는 같은 앱이 적어 둔 것
        const string elsewhere = @"""D:\다른 폴더\current\PoE2PriceCheck.exe"" --startup";
        Write(Run, elsewhere);
        TaskManager(2);
        Check("다른 자리의 앱이 등록한 것은 꺼짐으로 보이고, 끄기·제거로 지우지 않음", StartAtLogin.Now == StartAtLogin.Status.Off && StartAtLogin.Set(false) && Read(Run) as string == elsewhere && Read(Approved) != null);
        Check("켜면 지금 앱으로 바꿔 적음", StartAtLogin.Set(true) && Read(Run) as string == command);
        other.Close();

        // "모두 지우고 끄기"가 부르는 길
        typeof(TrayApp).GetField("_forget", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(app, true);
        Window.Close();
        app.Dispose();
        Check("모두 지우고 끄면 등록도 지워짐", Read(Run) == null && !File.Exists(Path.Combine(AppSettings.Folder, "settings.json")));
    }

    /// <summary>윈도우가 저절로 켠 것이면 설정 파일이 없어도(처음 켠 것으로 보여도) 창을 띄우지 않는다</summary>
    private static async Task Quiet()
    {
        foreach (bool quiet in new[] { true, false })
        {
            AppSettings.DeleteAll();
            using var app = new TrayApp(new Http(new Stub()), quiet: quiet);
            await Task.Delay(700);
            var shown = Application.Current.Windows.OfType<Window>().Where(w => w.IsVisible).Select(w => w.Title).ToList();
            Check(quiet ? "저절로 켜진 것이면 처음이라도 창 없이 트레이에만" : "사용자가 켠 것이면 처음에 설정 창이 열림", quiet ? shown.Count == 0 : Window != null, string.Join(", ", shown));
            Window?.Close();
        }
    }

    /// <summary>설정의 "반지 3개": 적용을 누르면 저장되고, 열려 있는 내 장비 창도 바뀐다</summary>
    private static async Task ThreeRings()
    {
        new AppSettings { League = "Normal" }.Save();
        using var app = new TrayApp(new Http(new Stub()));
        app.OpenSettings();
        typeof(TrayApp).GetMethod("OpenGear", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(app, null);
        await Task.Delay(500);
        bool Hint() => Walk(Application.Current.Windows.OfType<GearWindow>().First()).OfType<TextBlock>().Any(t => t.Text.Contains("설정에서 '반지 3개'를 켜세요"));
        bool before = Hint();
        await Click(Part<CheckBox>("3개 낌"));
        await Click(Part<Button>("적용"));
        await Task.Delay(200);
        Smoke.Check("[반지 3] 설정에서 켜면 저장되고 내 장비 창의 안내가 사라짐", before && !Hint() && AppSettings.Load().ThreeRings);
        Application.Current.Windows.OfType<GearWindow>().First().Close();
        Window!.Close();
    }
}
