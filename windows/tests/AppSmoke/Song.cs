using System.Windows;
using System.Windows.Controls;
using PoE2PriceCheck;
using static Startup;

/// <summary>설정의 "디바인 노래": 앱을 통째로 띄우고 단추를 누른다. 문서·다운로드 폴더는 임시 폴더, 노래는 직접 만든 소리 없는 mp3 를 쓴다</summary>
internal static class Song
{
    private const string Name = DivineSong.FileName, Rule = "# 한국어\r\nShow\r\n\tPlayAlertSound 6 300\r\n";
    private static void Check(string what, bool ok, object? detail = null) => Smoke.Check($"[노래] {what}", ok, detail);
    private static SettingsWindow? Window => Startup.Window;
    private static DivineSongPane Pane => Window!.Song;
    private static CheckBox[] Boxes => [.. ((StackPanel)Pane.Filters.Content).Children.OfType<CheckBox>()];
    private static string Label(CheckBox b) => ((TextBlock)b.Content).Text;

    /// <summary>MPEG1 Layer3 128kbps 44.1kHz, 한 토막 0.026초</summary>
    private static byte[] Silence(double seconds, byte seed)
    {
        var data = new byte[417 * (int)Math.Ceiling(seconds / 0.0261)];
        for (int i = 0; i < data.Length; i += 417) new byte[] { 0xFF, 0xFB, 0x90, 0x00 }.CopyTo(data, i);
        data[^1] = seed;
        return data;
    }

    public static async Task RunAll(Action<string, UIElement> shot)
    {
        Check("윈도우가 문서·다운로드 폴더를 알려 줌", Directory.Exists(DivineSongPane.Documents()) && Directory.Exists(DivineSongPane.Downloads()), $"{DivineSongPane.Documents()} · {DivineSongPane.Downloads()}");
        var temp = Directory.CreateTempSubdirectory("poe2-song-").FullName;
        string docs = Path.Combine(temp, "문서"), down = Path.Combine(temp, "받은 것"), game = Path.Combine(docs, "My Games", "Path of Exile 2"), dest = Path.Combine(game, Name);
        foreach (var d in new[] { docs, down }) Directory.CreateDirectory(d);
        var (documents, downloads) = (DivineSongPane.Documents, DivineSongPane.Downloads);
        (DivineSongPane.Documents, DivineSongPane.Downloads) = (() => docs, () => down);
        try
        {
            // 자료 폴더에 노래만 먼저 넣고 앱을 처음 켠다
            AppSettings.DeleteAll();
            Directory.CreateDirectory(AppSettings.Folder);
            var mine = Path.Combine(AppSettings.Folder, Name);
            File.WriteAllBytes(mine, Silence(1, 1));
            using (new TrayApp(new Http(new Stub())))
            {
                await Task.Delay(700);
                Check("자료 폴더에 노래만 있어도 처음 켠 것으로 알고, 노래는 그대로 잡힘", Window != null && Pane.SongName.Text == Name && (string)Pane.SongName.ToolTip == mine && File.ReadAllBytes(mine).SequenceEqual(Silence(1, 1)));
                Window!.Close();
            }
            AppSettings.DeleteAll();
            Check("설정을 모두 지워도 노래는 남음", File.Exists(mine) && !File.Exists(Path.Combine(AppSettings.Folder, "settings.json")));
            File.Delete(mine);
            new AppSettings { League = "Normal" }.Save();
            using var app = new TrayApp(new Http(new Stub()));
            await Buttons(app, shot, docs, down, game, dest, mine);
            Window?.Close();
        }
        finally
        {
            (DivineSongPane.Documents, DivineSongPane.Downloads) = (documents, downloads);
            Directory.Delete(temp, true);
        }
    }

    private static async Task Buttons(TrayApp app, Action<string, UIElement> shot, string docs, string down, string game, string dest, string mine)
    {
        async Task Open() { app.OpenSettings(); await Task.Delay(500); }
        async Task Back() { await Pane.Refresh(); await Task.Delay(50); }
        await Open();
        Check("노래도 게임 폴더도 없으면 골라 달라고 하고 누를 수 없음", Says("노래 파일(mp3)을 골라 주세요") && Says("게임 폴더를 못 찾았어요. 골라 주세요") && Pane.State.Text == "안 됨"
            && !Pane.Set.IsEnabled && !Pane.Unset.IsEnabled && !Pane.Play.IsEnabled && Boxes.Length == 0);

        File.WriteAllBytes(Path.Combine(down, Name), Silence(1, 2));
        Directory.CreateDirectory(game);
        string a = Path.Combine(game, "my_filter.filter"), b = Path.Combine(game, "다른 것.filter"), c = Path.Combine(game, "소리 없음.filter");
        File.WriteAllText(a, Rule);
        File.WriteAllText(b, Rule);
        File.WriteAllText(c, "Show\r\n");
        var other = new Window { Title = "탐색기", Width = 200, Height = 100 };
        other.Show();
        other.Activate();
        await Task.Delay(200);
        Window!.Activate();
        await Task.Delay(400);
        other.Close();
        Check("창으로 돌아오면 다시 읽음: 다운로드 폴더의 노래, 문서 폴더의 게임 폴더", (string)Pane.SongName.ToolTip == Path.Combine(down, Name) && Pane.FolderName.Text == game && Pane.Set.IsEnabled);
        Check("필터는 모두 체크가 꺼진 채 보이고 이름의 _ 도 보임", Boxes.Length == 3 && Boxes.All(x => x.IsChecked == false) && Boxes.Any(x => Label(x) == "my_filter.filter"), string.Join(", ", Boxes.Select(Label)));
        File.WriteAllBytes(mine, Silence(1, 3));
        await Back();
        Check("앱 자료 폴더의 노래가 다운로드보다 먼저", (string)Pane.SongName.ToolTip == mine);

        // 고르기
        var picked = Path.Combine(down, "내 노래 #1 100%.mp3");
        File.WriteAllBytes(picked, Silence(3, 4));
        Pane.AskSong = _ => Path.Combine(down, "그림.png");
        await Click(Pane.Pick);
        Check("mp3 가 아니면 받지 않음", Says("노래 파일(mp3)을 골라 주세요") && AppSettings.Load().DivineSong == "");
        Pane.AskSong = _ => picked;
        await Click(Pane.Pick);
        await Task.Delay(200);
        Check("고른 노래를 기억함", Pane.SongName.Text == Path.GetFileName(picked) && AppSettings.Load().DivineSong == picked);
        Pane.AskFolder = _ => down;
        await Click(Pane.PickFolder);
        Check("게임 폴더가 아니면 받지 않음", Says(@"「받은 것」 안에서 게임 폴더(My Games\Path of Exile 2)를 못 찾았어요.") && AppSettings.Load().DivineFolder == "");
        Pane.AskFolder = _ => docs;
        await Click(Pane.PickFolder);
        await Task.Delay(200);
        Check("문서 폴더를 골라도 그 안의 게임 폴더로 기억함", AppSettings.Load().DivineFolder == game);

        // 들어 보기: 진짜 소리가 나는지는 여기서 볼 수 없다. 트는 동안 단추가 바뀌고, 멈추면 파일을 놓는지만 본다
        await Click(Pane.Play);
        bool playing = (string)Pane.Play.Content == "멈추기", failed = Says("틀 수 없어요") || Says("들어 볼 수 없어요");
        if (playing) await Click(Pane.Play);
        Check("들어 보기를 누르면 멈추기로 바뀌고, 또 누르면 멈춤(틀 수 없으면 까닭이 보임)", (playing || failed) && (string)Pane.Play.Content == "들어 보기", failed ? "틀 수 없음" : "재생");
        await Click(Pane.Play);
        for (int i = 0; i < 80 && (string)Pane.Play.Content != "들어 보기"; i++) await Task.Delay(100);
        Check("끝까지 나오면 저절로 돌아옴(3초짜리)", (string)Pane.Play.Content == "들어 보기", Says("틀 수 없어요") ? "틀 수 없음" : null);

        // 세팅하기
        File.WriteAllBytes(dest, Silence(1, 9));
        await Back();
        Check("다른 노래가 들어 있으면 알림", Pane.State.Text == "다른 노래가 들어 있어요");
        Boxes.First(x => Label(x) == "my_filter.filter").IsChecked = true;
        Boxes.First(x => Label(x) == "소리 없음.filter").IsChecked = true;
        await Click(Pane.Set);
        await Task.Delay(500);
        Check("세팅하면 복사되고 상태가 바뀜", Pane.State.Text == "세팅됨" && File.ReadAllBytes(dest).SequenceEqual(Silence(3, 4)));
        Check("전에 있던 노래를 백업하고 이름을 알림", Directory.GetFiles(game, "divine-power.before-*.mp3") is [var kept] && File.ReadAllBytes(kept).SequenceEqual(Silence(1, 9)) && Says(Path.GetFileName(kept)));
        Check("체크한 필터에만 줄이 들어가고 결과와 적용 방법을 알림", File.ReadAllText(a) == Rule + $"\t{FilterText.SoundLine}\r\n\t{FilterText.Mark}\r\n" && File.ReadAllText(b) == Rule
            && Says("my_filter.filter: 1곳에 넣었어요") && Says("소리 없음.filter: 소리 6 규칙이 없어 고치지 않았어요") && Says("게임을 다시 켜거나 옵션에서 필터를 다시 고르면 적용돼요"));
        Check("넣은 필터에 표시하고 체크는 그대로", Boxes.Single(x => x.IsChecked == true && Label(x) == "my_filter.filter (넣음)") != null && Boxes.Count(x => x.IsChecked == true) == 2);
        var content = (UIElement)Window!.Content;
        Window.Content = null;
        shot("settings-song", content);
        Window.Content = content;
        await Task.Delay(100);

        // 창을 닫고 앱을 다시 켠 것처럼: 기억한 것만으로 뺀다
        Window.Close();
        app.Dispose();
        using var again = new TrayApp(new Http(new Stub()));
        again.OpenSettings();
        await Task.Delay(500);
        Check("다시 켜도 세팅됨으로 보이고 필터 체크는 꺼져 있음", Pane.State.Text == "세팅됨" && Boxes.All(x => x.IsChecked == false));
        File.Delete(picked);
        await Back();
        Check("고른 노래가 없어지면 기본 노래로 바꾸지 않고 알림", Says("고른 노래 파일이 없어요: 내 노래 #1 100%.mp3") && !Pane.Set.IsEnabled && Pane.Unset.IsEnabled);
        await Click(Pane.Unset);
        await Task.Delay(500);
        Check("빼면 전에 있던 노래로 되돌리고, 체크하지 않은 필터에서도 앱이 넣은 줄만 뺌", File.ReadAllBytes(dest).SequenceEqual(Silence(1, 9)) && File.ReadAllText(a) == Rule && Says("노래를 빼고, 전에 있던 노래로 되돌렸어요.")
            && Says("my_filter.filter: 1곳에서 뺐어요") && AppSettings.Load().DivineCopied.Count == 0);
        Check("뺀 노래는 지우지 않고 이름을 바꿔 남기고 알림", Directory.GetFiles(game, "divine-power.removed-*.mp3") is [var gone] && File.ReadAllBytes(gone).SequenceEqual(Silence(3, 4)) && Says(Path.GetFileName(gone)));
        content = (UIElement)Window!.Content;
        Window.Content = null;
        shot("settings-song-unset", content);
        Window.Content = content;
        await Task.Delay(100);
        await Click(Pane.Unset);
        await Task.Delay(300);
        Check("또 빼도 사용자의 노래는 그대로", File.Exists(dest) && Says("게임 폴더의 노래는 앱이 넣은 그대로가 아니라서 두었어요."));
        Directory.Move(game, game + " 옮김");
        await Back();
        Check("직접 고른 폴더가 없어지면 알림", Says("고른 게임 폴더가 없어요. 다시 골라 주세요") && !Pane.Unset.IsEnabled);
        Window!.Close();
        File.Delete(mine);
    }
}
