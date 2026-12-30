using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using PriceCore;

namespace PoE2PriceCheck;

/// <summary>설정의 "디바인 노래" 칸. 규칙은 PriceCore/DivineSong.cs 에 있고 여기는 화면과 고른 자리 기억만 맡는다.
/// 게임 폴더·노래를 읽고 쓰는 일은 늘 배경에서 한다: OneDrive 에만 있는 파일은 읽을 때 내려받느라 멎을 수 있다.</summary>
internal sealed class DivineSongPane
{
    /// <summary>윈도우의 문서·다운로드 폴더와 파일 고르는 창. 시험에서는 바꿔 쓴다</summary>
    public static Func<string?> Documents = () => Native.KnownFolder(Native.FOLDERID_Documents), Downloads = () => Native.KnownFolder(Native.FOLDERID_Downloads);
    public Func<string?, string?> AskSong, AskFolder;

    private readonly AppSettings _s;
    private readonly Action<string> _say;
    private readonly Brush _quiet, _warn;
    private MediaPlayer? _player;
    private DivineSong.Song _song;
    private string? _folder;
    private bool _busy;
    private int _asked;

    // 화면 조각. 설정 창이 줄에 끼워 넣는다
    public readonly TextBlock State = Text(300), SongName = Text(190), FolderName = Text(300);
    public readonly Button Pick, Play, Set, Unset, PickFolder;
    public readonly ScrollViewer Filters = new() { MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly StackPanel _filters = new();

    /// <param name="say">창 아래에 결과를 보인다</param>
    /// <param name="button">설정 창과 같은 모양의 단추를 만든다</param>
    public DivineSongPane(AppSettings settings, Window owner, Action<string> say, Func<string, Action, Button> button, Brush quiet, Brush warn)
    {
        (_s, _say, _quiet, _warn) = (settings, say, quiet, warn);
        (Pick, Play) = (button("노래 고르기…", PickSong), button("들어 보기", TogglePlay));
        (Set, Unset, PickFolder) = (button("세팅하기", RunSet), button("빼기", RunUnset), button("폴더 고르기…", PickGameFolder));
        Filters.Content = _filters;
        AskSong = at =>
        {
            var d = new OpenFileDialog { Title = "디바인 노래로 쓸 mp3 고르기", Filter = "노래 파일(*.mp3)|*.mp3", InitialDirectory = at ?? "" };
            return Open(d) ? d.FileName : null;
        };
        AskFolder = at =>
        {
            var d = new OpenFolderDialog { Title = @"게임의 「문서\My Games\Path of Exile 2」 폴더 고르기", InitialDirectory = at ?? "" };
            return Open(d) ? d.FolderName : null;
        };
        // 고르는 창이 작업 폴더를 옮겨 놓으면 그 폴더(USB 등)를 앱이 계속 쥐게 된다
        bool Open(CommonDialog d)
        {
            var at = Environment.CurrentDirectory;
            try { return d.ShowDialog(owner) == true; }
            finally { Environment.CurrentDirectory = at; }
        }
        Show(default, null, default, []);
    }

    private static TextBlock Text(double width) => new() { MaxWidth = width, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>게임 폴더와 노래를 다시 읽어 보인다. 체크해 둔 필터는 그대로 둔다</summary>
    public async Task Refresh()
    {
        if (_busy) return;
        int asked = ++_asked;
        var (picked, near, app) = (_s.DivineSong, _s.DivineFolder, AppSettings.Folder);
        var now = await Task.Run(() =>
        {
            var song = DivineSong.Find(picked, app, Downloads());
            // 직접 고른 폴더가 없어졌으면 다른 곳에 넣지 않게 찾지 않고 알린다
            var folder = DivineSong.GameFolder(near.Length > 0 ? near : Documents());
            return (song, folder, state: folder == null ? default : DivineSong.Installed(folder, song.Usable), filters: folder == null ? [] : DivineSong.Filters(folder));
        });
        if (!_busy && asked == _asked) Show(now.song, now.folder, now.state, now.filters);
    }

    private void Show(DivineSong.Song song, string? folder, DivineSong.State state, IReadOnlyList<DivineSong.Filter> filters)
    {
        (_song, _folder) = (song, folder);
        SongName.Text = song.Path == null ? "노래 파일(mp3)을 골라 주세요" : (song.Missing ? "고른 노래 파일이 없어요: " : "") + Path.GetFileName(song.Path);
        SongName.ToolTip = song.Path;
        SongName.Foreground = song.Usable == null ? _warn : SystemColors.ControlTextBrush;
        FolderName.Text = folder ?? (_s.DivineFolder.Length == 0 ? "게임 폴더를 못 찾았어요. 골라 주세요" : "고른 게임 폴더가 없어요. 다시 골라 주세요");
        FolderName.ToolTip = folder;
        FolderName.Foreground = folder == null ? _warn : SystemColors.ControlTextBrush;
        State.Text = state switch
        {
            DivineSong.State.Same => "세팅됨",
            DivineSong.State.Different => song.Usable == null ? "게임 폴더에 노래가 이미 들어 있어요" : "다른 노래가 들어 있어요",
            _ => "안 됨",
        };
        State.FontWeight = FontWeights.SemiBold;
        var on = Checked;
        _filters.Children.Clear();
        foreach (var f in filters)
        {
            // 글자를 그대로 넣으면 파일 이름의 _ 가 단축키 표시로 먹힌다
            var name = new TextBlock { Text = Path.GetFileName(f.Path) + (f.Ours > 0 ? " (넣음)" : "") };
            _filters.Children.Add(new CheckBox { Content = name, Tag = f.Path, IsChecked = on.Contains(f.Path), Margin = new(0, 1, 0, 1) });
        }
        if (filters.Count == 0) _filters.Children.Add(new TextBlock { Text = folder == null ? "" : "이 폴더에 필터 파일(.filter)이 없어요", FontSize = 12, Foreground = _quiet });
        Enable();
    }

    private List<string> Checked => [.. _filters.Children.OfType<CheckBox>().Where(b => b.IsChecked == true).Select(b => (string)b.Tag)];

    private void Enable()
    {
        Play.IsEnabled = _song.Usable != null;
        Set.IsEnabled = !_busy && _song.Usable != null && _folder != null;
        Unset.IsEnabled = !_busy && _folder != null;
    }

    // 고르기

    private void PickSong()
    {
        if (AskSong(Path.GetDirectoryName(_song.Usable) ?? Downloads()) is not { } picked) return;
        Stop();
        if (!Path.GetExtension(picked).Equals(".mp3", StringComparison.OrdinalIgnoreCase)) { _say("노래 파일(mp3)을 골라 주세요"); return; }
        Keep(() => _s.DivineSong = picked);
    }

    private void PickGameFolder()
    {
        if (AskFolder(_folder ?? Documents()) is not { } picked) return;
        if (DivineSong.GameFolder(picked) is not { } folder) { _say($@"「{Path.GetFileName(picked)}」 안에서 게임 폴더(My Games\Path of Exile 2)를 못 찾았어요."); return; }
        Keep(() => _s.DivineFolder = folder);
    }

    private void Keep(Action change)
    {
        change();
        _say(_s.Save() ? "" : "설정 파일을 쓰지 못함 — 이번 실행 동안만 적용됩니다");
        _ = Refresh();
    }

    // 들어 보기

    private void TogglePlay()
    {
        if (_player != null) { Stop(); return; }
        if (_song.Usable is not { } song) return;
        _say("");
        try
        {
            _player = new MediaPlayer();
            _player.MediaEnded += (_, _) => Stop();
            _player.MediaFailed += (_, _) => { Stop(); _say("이 노래 파일을 틀 수 없어요."); };
            _player.Open(new Uri(song));
            _player.Play();
            Play.Content = "멈추기";
        }
        catch (Exception e) when (e is InvalidWmpVersionException or UriFormatException) { Stop(); _say("이 컴퓨터에서는 들어 볼 수 없어요."); } // 미디어 기능이 없는 윈도우(N)
    }

    public void Stop()
    {
        _player?.Close(); // 파일을 놓아야 지우거나 바꿀 수 있다
        _player = null;
        Play.Content = "들어 보기";
    }

    // 세팅하기 · 빼기

    private void RunSet()
    {
        if (_song.Usable is not { } song) return;
        var filters = Checked;
        _ = Run((folder, copied) => DivineSong.Set(song, folder, filters, copied));
    }

    private void RunUnset() => _ = Run((folder, copied) => DivineSong.Unset(folder, copied));

    private async Task Run(Func<string, DivineSong.Copied?, (DivineSong.Copied? Copied, IReadOnlyList<string> Report)> work)
    {
        if (_busy || _folder is not { } folder) return;
        _busy = true;
        Enable();
        var before = _s.DivineCopied.GetValueOrDefault(folder);
        try
        {
            var (copied, report) = await Task.Run(() => work(folder, before));
            if (copied == null) _s.DivineCopied.Remove(folder); else _s.DivineCopied[folder] = copied;
            _say(string.Join('\n', copied == before || _s.Save() ? report : [.. report, "설정 파일을 쓰지 못해, 앱을 껐다 켜면 [빼기]가 이 노래를 알아보지 못해요."]));
        }
        catch (DivineSong.Failure e) { _say($"하지 못했어요: {e.Message}"); }
        finally { _busy = false; }
        await Refresh();
    }
}
