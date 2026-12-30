using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PoE2PriceCheck;

/// <summary>설정 창. 열 때 만들고 닫으면 놓는다.</summary>
internal sealed class SettingsWindow : Window
{
    private static readonly (string Id, string Label)[] Statuses = [("securable", "즉시 구매 가능만"), ("online", "접속 중 판매자"), ("any", "전체")];
    private static readonly Brush Quiet = new SolidColorBrush(Color.FromRgb(0x60, 0x60, 0x66)), Warn = new SolidColorBrush(Color.FromRgb(0xB4, 0x50, 0x00)),
        Good = new SolidColorBrush(Color.FromRgb(0x0B, 0x6E, 0x2E));

    private readonly AppSettings _s;
    private readonly Pricer _pricer;
    private readonly Action _changed;
    private readonly Action<bool> _suspendHotKeys;
    private readonly Updater _updater;
    private readonly CheckBox _checkUpdates, _startAtLogin;
    private readonly TextBlock _startState = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 230, Foreground = Warn };
    private readonly TextBlock _updateState = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 250 };
    private readonly Button _checkNow, _updateNow;
    private readonly Grid _grid = new();
    private readonly TextBlock _message = new() { Foreground = Warn, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

    private readonly TextBlock[] _keyLabels = new TextBlock[3];
    /// <summary>새 단축키를 기다리는 칸(0 미리보기, 1 상세, 2 내 장비로 기억)</summary>
    private int? _recording;
    private readonly CheckBox _onlyInGame, _threeRings;
    private readonly ComboBox _copy, _league, _status;
    private readonly TextBox _host, _trash, _valuable, _seconds, _cheap, _cheapMinutes;
    private readonly TextBox[] _resist;
    private readonly PasswordBox _cookie = new() { Width = 190, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _cookieState = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _cookieSave, _cookieDelete;
    internal readonly DivineSongPane Song;

    /// <param name="changed">설정이 바뀌어 저장한 뒤 부른다</param>
    /// <param name="forget">이 앱이 남긴 것을 모두 지우고 끈다</param>
    public SettingsWindow(AppSettings settings, Pricer pricer, Updater updater, Action changed, Action<bool> suspendHotKeys, Action updateNow, Action forget)
    {
        (_s, _pricer, _updater, _changed, _suspendHotKeys) = (settings, pricer, updater, changed, suspendHotKeys);
        Title = "PoE2 시세 확인 설정";
        FontFamily = Ui.Font;
        FontSize = 13;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        // 낮은 화면이나 높은 배율에서는 스크롤로
        MaxHeight = SystemParameters.WorkArea.Height;
        Background = SystemColors.ControlLightLightBrush;

        _onlyInGame = new CheckBox { Content = "게임 창이 앞에 있을 때만 단축키 쓰기(권장)", IsChecked = _s.HotKeysOnlyInGame };
        _copy = Choices(["Ctrl+Alt+C (고급, 권장: 옵션 티어·범위 포함)", "Ctrl+C (일반: 옵션 티어 모름)"], _s.CopyMode == CopySetting.Advanced ? 0 : 1);
        _league = Choices([], 0);
        _status = Choices(Statuses.Select(x => x.Label), Math.Max(0, Array.FindIndex(Statuses, x => x.Id == _s.Status)));
        _host = new TextBox { Text = _s.TradeHost, Width = 300 };
        (_trash, _valuable, _seconds) = (Number(_s.TrashBelowExalted), Number(_s.ValuableFromDivine), Number(_s.PreviewSeconds));
        (_cheap, _cheapMinutes) = (Number(_s.CheapExalted), Number(_s.CheapCacheMinutes));
        _resist = [.. Enumerable.Range(0, 3).Select(i => Number(_s.ResistShown is { Length: 3 } r ? r[i] : null))];
        _threeRings = new CheckBox { Content = "3개 낌(리추얼리스트 「펼쳐진 손가락」)", IsChecked = _s.ThreeRings };
        _cookieSave = Button("저장", SaveCookie);
        _cookieDelete = Button("지우기", DeleteCookie);
        _cookie.PasswordChanged += (_, _) => RefreshCookie();
        _checkUpdates = new CheckBox { Content = "켤 때 새 버전이 있으면 저절로 업데이트하기(켜 둔 동안에는 하루 한 번 확인만)", IsChecked = _s.CheckForUpdates };
        _checkUpdates.Click += (_, _) => { _s.CheckForUpdates = _checkUpdates.IsChecked == true; Commit(); };
        _startAtLogin = new CheckBox { Content = "윈도우 켤 때 저절로 시작", VerticalAlignment = VerticalAlignment.Center };
        _startAtLogin.Click += (_, _) => SetStart(_startAtLogin.IsChecked == true);
        _checkNow = Button("지금 확인", () => _ = _updater.Check());
        _updateNow = Button("업데이트", updateNow);
        Song = new DivineSongPane(_s, this, Say, Button, Quiet, Warn);

        Build(forget);
        FillLeagues([]);
        RefreshKeys();
        RefreshCookie();
        PreviewKeyDown += Record;
        Deactivated += (_, _) => StopRecording();
        _updater.Changed += RefreshUpdate;
        RefreshUpdate();
        RefreshStart();
        _ = Song.Refresh();
        Activated += (_, _) => { RefreshStart(); _ = Song.Refresh(); }; // 작업 관리자나 게임 폴더에서 바꾸고 돌아왔을 수 있다
        Closed += (_, _) => { StopRecording(); Song.Stop(); _updater.Changed -= RefreshUpdate; };
        Loaded += (_, _) => _ = LoadLeagues();
    }

    // 화면

    private void Build(Action forget)
    {
        _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new(430) });

        Section("시작");
        Line("", _startAtLogin, _startState);
        Section("업데이트");
        Line($"지금 버전 {_updater.CurrentVersion}", _updateState, _updateNow, _checkNow);
        Line("", _checkUpdates);
        Section("단축키");
        foreach (var (i, name) in new[] { "미리보기", "상세보기", "내 장비로 기억" }.Index())
        {
            _keyLabels[i] = new TextBlock { Width = 230, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
            Line(name, _keyLabels[i], Button("바꾸기", () => StartRecording(i)));
        }
        Line("", _onlyInGame);
        Note("게임을 켰는데도 단축키가 안 먹을 때만 잠깐 꺼서 확인하고 다시 켜 주세요. 꺼 두면 브라우저나 문서에서 단축키를 눌러도 이 앱이 받아서, "
            + "그 프로그램에 복사 키(Ctrl+Alt+C)를 보냅니다.");
        Line("템 복사 키", _copy);
        Note("고급 복사를 권장합니다. 옵션 티어를 알아야 비싼 템을 \"버려\"로 잘못 보지 않습니다. 일반 복사로 받은 희귀템은 \"버려\" 대신 "
            + "\"확인 필요(티어 모름)\"로 보입니다. 게임에서 복사가 안 되면 Ctrl+C 로 바꾸세요.");
        Section("거래소");
        Line("리그", _league, Button("불러오기", () => _ = LoadLeagues()));
        Line("매물 범위", _status);
        Line("거래소 주소", _host);
        Note("비우면 자동(한국어 템 → poe.kakaogames.com, 영어 템 → www.pathofexile.com)");
        Section("판정 기준");
        Line("이 값 미만이면 \"버려\"", _trash, Small("엑잘"));
        Line("이 값 이상이면 \"비쌈!\"", _valuable, Small("디바인"));
        Line("미리보기 표시 시간", _seconds, Small("초"));
        Line("싼 템 기준", _cheap, Small("엑잘 이하: 학습 판단이면 조회 없이 \"버려\""));
        Line("싼 템 미리보기 캐시", _cheapMinutes, Small("분(그 밖은 5분, 메모리에만)"));
        Section("내 장비 비교");
        Line("반지 3개", _threeRings);
        Line("캐릭터 창 저항(%)", Small("불"), _resist[0], Small("냉기"), _resist[1], Small("번개"), _resist[2]);
        Note("캐릭터 창의 원소 저항을 넣으면 패시브·액트 감소까지 맞춰 비교합니다. 비우면 기억한 장비 합계만 씁니다. 넣은 뒤 장비를 바꿨다면 다시 넣어 주세요.");
        Section("디바인 노래");
        Line("상태", Song.State);
        Line("노래", Song.SongName, Song.Pick, Song.Play);
        Line("게임 폴더", Song.FolderName, Song.PickFolder);
        Line("내 컴퓨터 필터", Song.Filters);
        Line("", Song.Set, Song.Unset);
        Note("디바인 오브처럼 가장 좋은 템의 소리(소리 6)를 내 mp3 로 바꿉니다. 노래 줄은 체크한 필터에만 넣고, 고치기 전에 백업합니다. "
            + "온라인 필터는 앱이 고칠 수 없어요. 필터에 divine-power.mp3 를 쓰는 줄이 있어야 노래가 나요.");
        Section("로그인 쿠키(선택)");
        Line("POESESSID", _cookie, _cookieSave, _cookieDelete, _cookieState);
        Note("거래소가 로그인을 요구할 때만 넣으세요. 값은 이 윈도우 계정만 풀 수 있게 암호화해 두고(DPAPI) 화면·로그에 다시 보이지 않습니다.");
        Section("앱을 지우기 전에");
        Line("", Button("설정·내 장비·로그인 값 모두 지우고 끄기", () =>
        {
            if (MessageBox.Show(this, "설정, 기억한 내 장비, 배운 옵션 비중, 로그인 값, 시작 앱 등록을 모두 지우고 앱을 끕니다. 되돌릴 수 없어요.", Title,
                                MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK) forget();
        }));
        Note("제거만 하면 설정과 내 장비는 남습니다(다시 깔면 그대로). 로그인 값과 시작 앱 등록은 제거할 때 함께 지웁니다. "
            + "게임 폴더에 넣은 디바인 노래는 어느 쪽으로도 지워지지 않으니, 먼저 [빼기]를 눌러 주세요.");

        var apply = Button("적용", Apply);
        (apply.IsDefault, apply.MinWidth, apply.VerticalAlignment, _message.Margin) = (true, 90, VerticalAlignment.Bottom, new(0, 0, 12, 0)); // 결과가 여러 줄일 수 있다
        var bottom = new DockPanel { Margin = new(20, 10, 20, 14) };
        DockPanel.SetDock(apply, Dock.Right);
        bottom.Children.Add(apply);
        bottom.Children.Add(_message);
        DockPanel.SetDock(bottom, Dock.Bottom);
        _grid.Margin = new(20, 4, 20, 4);
        var root = new DockPanel();
        root.Children.Add(bottom);
        root.Children.Add(new ScrollViewer { Content = _grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
    }

    private void Put(UIElement e, int column, int span = 1)
    {
        Grid.SetRow(e, _grid.RowDefinitions.Count - 1);
        Grid.SetColumn(e, column);
        Grid.SetColumnSpan(e, span);
        _grid.Children.Add(e);
    }
    private void NewRow() => _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

    private void Section(string title)
    {
        NewRow();
        Put(new TextBlock { Text = title, FontWeight = FontWeights.Bold, FontSize = 14, Margin = new(0, 12, 0, 2) }, 0, 2);
    }

    private void Line(string name, params UIElement[] controls)
    {
        NewRow();
        Put(new TextBlock { Text = name, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 3, 12, 3) }, 0);
        var row = Ui.Row(8, controls);
        row.Margin = new(0, 3, 0, 3);
        Put(row, 1);
    }

    private void Note(string text)
    {
        NewRow();
        Put(new TextBlock { Text = text, FontSize = 12, Foreground = Quiet, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 4) }, 1);
    }

    private static TextBlock Small(string text) => new() { Text = text, FontSize = 12, Foreground = Quiet, VerticalAlignment = VerticalAlignment.Center };
    private static TextBox Number(double? v) => new() { Text = v?.ToString(CultureInfo.InvariantCulture) ?? "", Width = 56, TextAlignment = TextAlignment.Right };
    private static Button Button(string text, Action click)
    {
        var b = new Button { Content = text, Padding = new(10, 2, 10, 3) };
        b.Click += (_, _) => click();
        return b;
    }
    private static ComboBox Choices(IEnumerable<string> items, int selected) => new() { ItemsSource = items.ToList(), SelectedIndex = selected, Width = 300 };

    private void Say(string text) => _message.Text = text;

    private void Commit()
    {
        if (!_s.Save()) Say("설정 파일을 쓰지 못함 — 이번 실행 동안만 적용됩니다");
        _changed();
    }

    // 윈도우 켤 때 저절로 시작(설정 파일이 아니라 윈도우에 적힌 것을 그대로 보인다)

    private void RefreshStart()
    {
        var now = StartAtLogin.Now;
        _startAtLogin.IsChecked = now == StartAtLogin.Status.On;
        _startState.Text = now == StartAtLogin.Status.TurnedOffInWindows ? "작업 관리자의 시작 앱에서 꺼 두었어요. 체크하면 다시 켭니다" : "";
    }

    private void SetStart(bool on)
    {
        Say(StartAtLogin.Set(on) ? "" : on ? "윈도우의 시작 앱에 등록하지 못했어요" : "윈도우의 시작 앱에서 지우지 못했어요");
        RefreshStart();
    }

    // 업데이트

    private void RefreshUpdate()
    {
        var u = _updater.State;
        _updateState.Text = u.Phase switch
        {
            Updater.Phase.Off => u.Problem!,
            Updater.Phase.Checking => "확인하는 중…",
            Updater.Phase.Downloading => $"새 버전 {u.Version} 받는 중 {u.Percent}%",
            Updater.Phase.Ready => $"새 버전 {u.Version} 을 받아 뒀어요",
            _ when u.Problem != null => u.Problem,
            Updater.Phase.Available => $"새 버전 {u.Version} 이 있어요",
            _ => u.Checked is { } at ? $"최신 버전이에요({at.ToLocalTime():M/d HH:mm} 확인)" : "아직 확인하지 않았어요",
        };
        _updateState.Foreground = u.Problem != null ? Warn : u.HasUpdate ? Good : Quiet;
        _updateNow.Content = u.Phase == Updater.Phase.Ready ? "적용하고 다시 켜기" : "업데이트(잠깐 꺼졌다 켜짐)";
        _updateNow.Visibility = u.Phase is Updater.Phase.Available or Updater.Phase.Ready ? Visibility.Visible : Visibility.Collapsed;
        _checkNow.Visibility = u.Phase is Updater.Phase.Idle or Updater.Phase.Checking ? Visibility.Visible : Visibility.Collapsed;
        _checkNow.IsEnabled = u.Phase == Updater.Phase.Idle;
    }

    // 단축키 녹화

    private HotKey KeyOf(int i) => i switch { 0 => _s.PreviewHotKey, 1 => _s.DetailHotKey, _ => _s.RememberHotKey };

    private void RefreshKeys()
    {
        for (int i = 0; i < 3; i++)
        {
            _keyLabels[i].Text = _recording == i ? "새 단축키를 누르세요(Esc 취소)" : KeyOf(i).ToString();
            _keyLabels[i].Foreground = _recording == i ? Warn : SystemColors.ControlTextBrush;
        }
    }

    private void StartRecording(int which)
    {
        _recording = which;
        _suspendHotKeys(true); // 지금 단축키가 눌린 것을 먼저 받아 가지 않게
        RefreshKeys();
    }

    private void StopRecording()
    {
        if (_recording == null) return;
        _recording = null;
        _suspendHotKeys(false);
        RefreshKeys();
    }

    private void Record(object sender, KeyEventArgs e)
    {
        if (_recording is not { } which) return;
        e.Handled = true;
        // Alt 조합은 SystemKey, 한글 입력 중이면 ImeProcessedKey 에 진짜 키가 있다
        var key = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, var k => k };
        if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None) { StopRecording(); return; }
        if (HotKey.From(key, Keyboard.Modifiers) is not { } picked)
        {
            if (Keyboard.Modifiers == ModifierKeys.None) Say("Ctrl·Alt·Shift·Win 중 하나를 함께 눌러 주세요");
            return;
        }
        if (picked.UsesCopyKey) { Say("C 키는 템을 복사할 때 쓰는 키라 단축키로 쓸 수 없어요"); return; }
        if (Enumerable.Range(0, 3).Any(i => i != which && KeyOf(i) == picked)) { Say($"{picked} 는 이미 다른 동작에 쓰고 있어요"); return; }
        if (which == 0) _s.PreviewHotKey = picked; else if (which == 1) _s.DetailHotKey = picked; else _s.RememberHotKey = picked;
        Say("");
        StopRecording();
        Commit();
    }

    /// <summary>등록하지 못한 단축키가 있으면 알려 준다</summary>
    public void ShowHotKeyProblem(string? problem) { if (problem != null) Say(problem); }

    // 리그

    private async Task LoadLeagues()
    {
        try
        {
            var leagues = await _pricer.Leagues();
            if (!IsLoaded) return;
            if (_s.League.Length == 0 && Pricer.DefaultLeague(leagues) is { } d) { _s.League = d.Id; Commit(); }
            FillLeagues(leagues);
        }
        catch (Exception e) { Say($"리그 목록을 못 받음: {e.Message}"); }
    }

    private void FillLeagues(IReadOnlyList<League> leagues)
    {
        var rows = leagues.Select(l => new League(l.Id, l.Text == l.Id ? l.Id : $"{l.Text} ({l.Id})")).ToList();
        if (rows.All(l => l.Id != _s.League)) rows.Insert(0, new League(_s.League, _s.League.Length == 0 ? "(불러오기 필요)" : _s.League));
        (_league.DisplayMemberPath, _league.ItemsSource) = (nameof(League.Text), rows);
        _league.SelectedItem = rows.First(l => l.Id == _s.League);
    }

    // 쿠키

    private void RefreshCookie()
    {
        _cookieSave.IsEnabled = _cookie.Password.Length > 0;
        _cookieDelete.IsEnabled = CookieStore.Exists;
        _cookieState.Text = CookieStore.Exists ? "저장됨" : "없음";
    }

    private void SaveCookie()
    {
        var v = _cookie.Password.Trim();
        // 쿠키 값에 올 수 없는 글자(줄바꿈·세미콜론 등)가 섞이면 요청 머리글이 깨진다
        bool valid = v.Length > 0 && v.All(c => c is > ' ' and < (char)127 and not (';' or ',' or '"'));
        Say(!valid ? "POESESSID 값이 올바르지 않아요" : CookieStore.Save(v) ? "암호화해서 저장함" : "저장 실패");
        _cookie.Clear();
        RefreshCookie();
    }

    private void DeleteCookie()
    {
        CookieStore.Delete();
        Say("지움");
        RefreshCookie();
    }

    // 적용

    private void Apply()
    {
        List<string> bad = [];
        void Take(TextBox box, double min, bool allowMin, string name, Action<double> set)
        {
            if (Text.Double(box.Text.Trim()) is { } v && (v > min || (allowMin && v == min))) set(v); else bad.Add(name);
        }
        _s.HotKeysOnlyInGame = _onlyInGame.IsChecked == true;
        _s.ThreeRings = _threeRings.IsChecked == true;
        _s.CopyMode = _copy.SelectedIndex == 1 ? CopySetting.Simple : CopySetting.Advanced;
        if (_league.SelectedItem is League l) _s.League = l.Id;
        _s.Status = Statuses[Math.Max(0, _status.SelectedIndex)].Id;
        // 주소를 통째로 붙여 넣어도 호스트 이름만 쓴다
        var host = _host.Text.Trim();
        if (Uri.TryCreate(host.Contains("://") ? host : $"https://{host}", UriKind.Absolute, out var u) && u.Host.Contains('.')) _host.Text = _s.TradeHost = u.Host;
        else if (host.Length == 0) _s.TradeHost = ""; else bad.Add("거래소 주소");
        Take(_trash, 0, true, "버려 기준", v => _s.TrashBelowExalted = v);
        Take(_valuable, 0, false, "비쌈 기준", v => _s.ValuableFromDivine = v);
        Take(_seconds, 1, true, "표시 시간(1초 이상)", v => _s.PreviewSeconds = v);
        Take(_cheap, 0, true, "싼 템 기준", v => _s.CheapExalted = v);
        Take(_cheapMinutes, 5, true, "싼 템 캐시(5분 이상)", v => _s.CheapCacheMinutes = v);

        var shown = _resist.Select(r => Text.Double(r.Text.Trim())).ToList();
        if (_resist.All(r => r.Text.Trim().Length == 0)) (_s.ResistShown, _s.ResistOffset) = (null, []);
        else if (shown.All(v => v != null))
        {
            _pricer.Config = _s.PricerConfig; // 방금 고른 반지 수로 합계를 낸다
            // 장비 밖 저항 = 캐릭터 창 값 - 지금 기억한 장비 합계
            var gear = _pricer.GearResistTotals();
            _s.ResistShown = [.. shown.OfType<double>()];
            _s.ResistOffset = GearStats.Elements.Select((k, i) => (k, v: _s.ResistShown[i] - gear.GetValueOrDefault(k))).ToDictionary(p => p.k, p => p.v);
        }
        else bad.Add("캐릭터 창 저항(세 칸 모두 숫자)");
        Say(bad.Count == 0 ? "적용함" : $"숫자를 확인하세요: {string.Join(", ", bad)}");
        Commit();
    }
}
