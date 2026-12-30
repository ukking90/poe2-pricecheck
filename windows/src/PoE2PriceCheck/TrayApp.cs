using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using Forms = System.Windows.Forms;

namespace PoE2PriceCheck;

/// <summary>트레이 아이콘과 전체 흐름(맥 앱 AppDelegate 와 같은 일)</summary>
internal sealed class TrayApp : IDisposable
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly Pricer _pricer;
    private readonly HotKeyCenter _keys = new();
    private readonly ItemCopier _copier;
    private readonly PreviewPanel _preview = new();
    private readonly Forms.NotifyIcon _tray;
    private readonly System.Drawing.Icon _icon, _iconWithDot;
    private readonly Updater _updater;
    private DetailWindow? _detail;
    private SettingsWindow? _settingsWindow;
    private GearWindow? _gearWindow;
    private bool _busy, _forget;
    /// <summary>업데이트를 마치고 처음 켜졌으면 그 말. 트레이 아이콘의 설명과, 처음 여는 설정 창에 보인다</summary>
    private string? _news;

    /// <param name="http">시험용: 저장해 둔 응답을 주는 통신</param>
    /// <param name="updated">업데이트를 하고(실패했을 때도) 막 다시 켜졌는지</param>
    /// <param name="quiet">윈도우가 켜지면서 저절로 켠 것이라 창을 띄우지 않을지</param>
    public TrayApp(Http? http = null, bool updated = false, bool quiet = false)
    {
        _pricer = new Pricer(Path.Combine(AppContext.BaseDirectory, "data"), _settings.PricerConfig,
                             () => CookieStore.Exists ? CookieStore.Read() : null, // 사용자가 넣은 경우에만 읽는다
                             Path.Combine(AppSettings.Folder, "fair-weights.json"), Path.Combine(AppSettings.Folder, "my-gear.json"), http,
                             Path.Combine(AppSettings.Folder, "trade-wait.json"));
        _copier = new ItemCopier(_keys);
        _copier.Clipboard.Lost += why => _preview.Notice(why);
        _preview.Clicked += item => OpenDetail(item, PreviewPanel.Mouse);
        RegisterKeys();
        StartLearning();

        using (var file = Application.GetResourceStream(new Uri("pack://application:,,,/PoE2PriceCheck;component/app.ico")).Stream)
            _icon = new System.Drawing.Icon(file, Forms.SystemInformation.SmallIconSize);
        _iconWithDot = WithDot(_icon);
        _tray = new Forms.NotifyIcon { Icon = _icon, Text = "PoE2 시세 확인", Visible = true, ContextMenuStrip = new Forms.ContextMenuStrip { ShowImageMargin = false } };
        _tray.ContextMenuStrip.Opening += (_, e) => { FillMenu(_tray.ContextMenuStrip.Items); e.Cancel = false; };
        _tray.DoubleClick += (_, _) => OpenSettings();
        _updater = new Updater();
        _updater.Changed += ShowUpdate;
        // 저절로 한 업데이트는 창을 띄우지 않고 조용히 알린다(0.3.0 까지는 기록을 남기지 않았다)
        if (_updater.LastSucceeded || (updated && _updater.Last == null)) _news = $"{_updater.CurrentVersion} 로 업데이트했어요";
        ShowUpdate();
#if UPDATE_TEST
        UpdateTestDriver.Attach(_updater, UpdateNow, () => _settings.CheckForUpdates = false);
#endif
        _updater.Start(() => _settings.CheckForUpdates, () => InUse, Quit);
        // 업데이트를 누르고 기다리던 사용자에게만 끝난 것(실패했으면 까닭)을 보인다. 그사이 게임으로 갔으면 방해하지 않는다
        if (updated && _updater.Last?.Automatic != true && !GameWindow.IsActive) OpenSettings();
        if (_settings.IsFirstRun)
        {
            _settings.Save();
            if (quiet) return;
            OpenSettings();
            _tray.ShowBalloonTip(8000, "PoE2 시세 확인", $"작업 표시줄 오른쪽(트레이)에 떠 있어요. 게임에서 템 위에 마우스를 올리고 {_settings.PreviewHotKey} 를 누르세요.",
                                 Forms.ToolTipIcon.Info);
        }
    }

    /// <summary>앱을 끄는 길은 모두 여기를 지난다. 정말 꺼질 때까지의 짧은 사이에 들어온 단축키로 일을 시작하지 않게 한다</summary>
    private void Quit()
    {
        _keys.Stop();
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        // 로그오프처럼 Quit 을 거치지 않고 꺼질 때도 지난다. 누르고 있던 복사 키를 꼭 뗀다
        _keys.Stop();
        _copier.FinishKeys();
        _updater.Dispose();
        _keys.Dispose();
        _preview.Close();
        _tray.Dispose();
        _copier.Dispose(); // 맡아 둔 클립보드를 돌려주느라 3초까지 걸릴 수 있어 화면에서 사라진 뒤에 한다
        // 조회 횟수(종류 순서용)를 비중 파일에 남기고 학습을 멈춘다. 최대 1초만 기다림
        Task.Run(_pricer.Fair.Stop).Wait(1000);
        if (!_forget) return;
        StartAtLogin.Set(false);
        AppSettings.DeleteAll();
    }

    // 설정

    /// <summary>적정가 비중은 앱이 켜져 있는 동안 미리 천천히 배운다(조회할 때 배우지 않음).
    /// 리그를 아직 모르면 리그가 정해진 뒤 시작한다: 엉뚱한 리그를 배우거나 비중을 버리지 않게. 이미 돌고 있으면 아무것도 안 함</summary>
    private void StartLearning() { if (_settings.League.Length > 0) _pricer.Fair.Start(TimeSpan.FromSeconds(30)); }

    private void RegisterKeys() => _keys.Set([(_settings.PreviewHotKey, RunPreview), (_settings.DetailHotKey, RunDetail), (_settings.RememberHotKey, RunRemember)],
                                             _settings.HotKeysOnlyInGame);

    private string? KeyProblem => _keys.Failed.Count == 0 ? null : $"단축키 등록 실패: {string.Join(", ", _keys.Failed)} (다른 프로그램이 사용 중)";

    private void SettingsChanged()
    {
        _pricer.Config = _settings.PricerConfig;
        RegisterKeys();
        StartLearning();
        _gearWindow?.Refresh(); // 반지 3 칸을 쓰는지가 바뀔 수 있음
        _settingsWindow?.ShowHotKeyProblem(KeyProblem);
    }

    public void OpenSettings()
    {
        if (_settingsWindow == null)
        {
            _settingsWindow = new SettingsWindow(_settings, _pricer, _updater, SettingsChanged, _keys.Suspend, UpdateNow, Forget);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
            _settingsWindow.ShowHotKeyProblem(KeyProblem ?? _news);
            _news = null;
        }
        if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Activate();
    }

    private void OpenGear()
    {
        if (_gearWindow == null)
        {
            _gearWindow = new GearWindow(_pricer, _settings);
            _gearWindow.Closed += (_, _) => _gearWindow = null;
            _gearWindow.Show();
        }
        else _gearWindow.Refresh();
        if (_gearWindow.WindowState == WindowState.Minimized) _gearWindow.WindowState = WindowState.Normal;
        _gearWindow.Activate();
    }

    /// <summary>설정·내 장비·로그인 값을 모두 지우고 끈다(앱을 제거하기 전에)</summary>
    private void Forget()
    {
        _forget = true;
        Quit();
    }

    // 업데이트

    private void UpdateNow() => _ = _updater.UpdateNow(Quit);

    /// <summary>지금 끄면 하던 일이 끊기는지: 복사와 조회, 맡아 둔 클립보드, 보고 있는 시세·안내·상세 창, 누르고 있는 단축키, 명령줄 검증(업데이트가 함께 끈다)</summary>
    internal bool InUse => _busy || _keys.Holding || _copier.Clipboard.Holding || _preview.IsOpen || _detail?.InUse == true
        || Process.GetProcessesByName("pricecheck-cli").Length > 0;

    /// <summary>새 버전이 있으면 트레이 아이콘에 빨간 점과 설명을 단다. 알림 창은 게임을 방해하므로 띄우지 않는다</summary>
    private void ShowUpdate()
    {
        bool has = _updater.State.HasUpdate;
        _tray.Icon = has ? _iconWithDot : _icon;
        _tray.Text = has ? "PoE2 시세 확인 — 새 버전이 있어요" : _news != null ? $"PoE2 시세 확인 — {_news}" : "PoE2 시세 확인";
    }

    private static System.Drawing.Icon WithDot(System.Drawing.Icon icon)
    {
        using var picture = icon.ToBitmap();
        int n = picture.Width, d = Math.Max(6, n * 7 / 16);
        using (var g = System.Drawing.Graphics.FromImage(picture))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.FillEllipse(System.Drawing.Brushes.White, n - d - 1, n - d - 1, d, d);
            g.FillEllipse(System.Drawing.Brushes.Red, n - d, n - d, d - 2, d - 2);
        }
        return System.Drawing.Icon.FromHandle(picture.GetHicon()); // 앱이 떠 있는 동안 하나만 만들어 쓴다
    }

    // 메뉴(열 때마다 새로 만듦: 평소엔 아무것도 갱신하지 않음)

    private void FillMenu(Forms.ToolStripItemCollection menu)
    {
        menu.Clear();
        void Info(string text) => menu.Add(new Forms.ToolStripMenuItem(text) { Enabled = false });
        void Item(string text, Action run) => menu.Add(new Forms.ToolStripMenuItem(text, null, (_, _) => run()));
        void Line() => menu.Add(new Forms.ToolStripSeparator());

        switch (_updater.State)
        {
            case { Phase: Updater.Phase.Available } u: Item($"새 버전 {u.Version} 이 있어요 — 누르면 업데이트(앱이 잠깐 꺼졌다 켜짐)", UpdateNow); Line(); break;
            case { Phase: Updater.Phase.Downloading } u: Info($"새 버전 {u.Version} 받는 중 {u.Percent}%"); Line(); break;
            case { Phase: Updater.Phase.Ready } u: Item($"새 버전 {u.Version} 준비됨 — 누르면 적용하고 다시 켭니다", UpdateNow); Line(); break;
        }
        Info($"PoE2 시세 확인 {_updater.CurrentVersion}");
        Info($"미리보기 {_settings.PreviewHotKey} · 상세보기 {_settings.DetailHotKey} · 내 장비로 기억 {_settings.RememberHotKey}");
        Info($"리그: {(_settings.League.Length == 0 ? "(첫 조회 때 자동 선택)" : _settings.League)}");
        if (KeyProblem is { } p) Info(p);
        var f = _pricer.Fair.State;
        Info($"적정가 학습: {f.Learned}/{f.Total} 종류{(f.Current != null ? $" · 지금 {f.Current}" : f.Last != null ? $" · 최근 {f.Last}" : "")}");
        Info(HeadroomLine(_pricer.Limiter.Headrooms()));
        Line();
        Item("클립보드의 템 시세 보기", () => WithClipboard(ShowPreview));
        var gear = _pricer.MyGear.Entries;
        Line();
        Info(gear.Count == 0 ? $"내 장비: 아직 없음 — 장착한 템 위에서 {_settings.RememberHotKey}"
            : $"내 장비: {gear.Count}부위 기억됨 ({string.Join("·", Enum.GetValues<GearSlot>().Where(gear.ContainsKey).Select(s => s.Label()))})");
        foreach (var line in _pricer.MyGear.Problem?.Split('\n') ?? []) Item($"⚠ {line}", () => Reveal([.. _pricer.MyGear.ProblemFiles, .. GearFiles]));
        Item("내 장비 보기…", OpenGear);
        Item("클립보드의 템을 내 장비로 기억", () => WithClipboard((text, mouse) => { Remember(text, mouse); return Task.CompletedTask; }));
        if (gear.Count > 0)
        {
            Item("내 장비 파일 위치 열기", () => Reveal(GearFiles));
            Item("내 장비 기억 지우기", () => { _pricer.MyGear.Clear(); _gearWindow?.Refresh(); });
        }
        Line();
        Item("설정…", OpenSettings);
        Item("캐시 비우기(시세 메모리 캐시: 5분, 싼 템은 설정 시간)", () =>
        {
            _pricer.Config = _settings.PricerConfig; // 설정을 다시 넣으면 미리보기 캐시가 비워진다
            _pricer.Store.ReleaseNow();
        });
        if (!Environment.IsPrivilegedProcess) Item("관리자 권한으로 다시 시작(게임이 관리자 권한일 때)", RestartElevated);
        Line();
        Item("종료", Quit);
    }

    private IEnumerable<string> GearFiles => new[] { _pricer.MyGear.FilePath, _pricer.MyGear.FlaskFilePath }.OfType<string>();

    /// <summary>탐색기에서 폴더를 열고, 있는 것 가운데 첫 파일을 고른 채로 보인다(탐색기는 하나만 고를 수 있다. 장비 파일은 모두 같은 폴더에 있다)</summary>
    private static void Reveal(IEnumerable<string> files)
    {
        if (files.FirstOrDefault(File.Exists) is { } f) Process.Start("explorer.exe", $"/select,\"{f}\"")?.Dispose();
    }

    /// <summary>앱이 받은 거래소 한도 상태로 남은 조회 여유. 종류마다 가장 빠듯한 창.</summary>
    internal static string HeadroomLine(IReadOnlyList<RateLimiter.Headroom> all)
    {
        if (all.Count == 0) return "남은 조회 여유: 아직 거래소 조회 전";
        if (all.Max(h => h.BlockedFor) is { } b) return $"⛔ 거래소 대기 {(int)Math.Ceiling(b)}초 (한도 초과로 차단됨)";
        return "남은 조회 여유: " + string.Join(" · ", all.Select(h =>
            $"{h.Kind switch { "search" => "검색", "fetch" => "매물 받기", "exchange" => "교환", var k => k }} {h.Left}/{h.Max}회({(int)h.Period}초)"));
    }

    /// <summary>게임 밖(거래소 웹·커뮤니티)에서 직접 복사한 템 텍스트로</summary>
    private void WithClipboard(Func<string, Native.POINT, Task> use) => Run(async mouse =>
    {
        if ((await _copier.Clipboard.ReadText()).Text is { } text) await use(text, mouse);
        else _preview.Message("클립보드에 글자가 없어요", 2.5, mouse);
    });

    /// <summary>게임이 관리자 권한으로 떠 있으면 윈도우가 이 앱의 복사 키를 막는다. 사용자가 고르면 같은 권한으로 다시 켠다</summary>
    private void RestartElevated()
    {
        Program.ReleaseSingleInstance();
        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" })?.Dispose(); }
        catch (Win32Exception) { Program.TakeSingleInstance(); return; } // 사용자가 허락하지 않음
        Quit();
    }

    // 단축키 동작

    /// <summary>한 번에 하나만. 무엇이 잘못돼도 앱은 계속 떠 있고 까닭을 보인다</summary>
    private async void Run(Func<Native.POINT, Task> body)
    {
        if (_busy) return;
        _busy = true;
        var mouse = PreviewPanel.Mouse;
        try { await body(mouse); }
        catch (Exception e) { ShowError(e, mouse); }
        finally { _busy = false; }
    }

    /// <summary>게임에서 템 텍스트를 복사해 온다. 못 하면 까닭을 보이고 null</summary>
    private async Task<string?> CopyFromGame(HotKeyPress press, Native.POINT mouse, bool equipped = false)
    {
        bool advanced = _settings.CopyMode == CopySetting.Advanced;
        try { return await _copier.Copy(press, advanced); }
        catch (ItemCopier.CopyException e)
        {
            var (text, seconds) = e.Reason switch
            {
                ItemCopier.Failure.GameIsElevated => ("게임이 관리자 권한으로 떠 있어 복사 키를 보낼 수 없어요\n트레이 아이콘 > 관리자 권한으로 다시 시작", 6.0),
                ItemCopier.Failure.ClipboardBusy => ("다른 프로그램이 클립보드를 쓰는 중이라 복사하지 않았어요\n잠시 뒤 다시 눌러 주세요", 3),
                ItemCopier.Failure.WindowChanged => ("", 0), // 이미 다른 창으로 넘어간 사용자를 방해하지 않는다
                _ => (CopySetting.NothingCopiedMessage(_settings.CopyMode, equipped), advanced ? 4 : 2.5),
            };
            if (text.Length > 0) _preview.Message(text, seconds, mouse);
            return null;
        }
    }

    private void RunPreview(HotKeyPress press) => Run(async mouse => { if (await CopyFromGame(press, mouse) is { } text) await ShowPreview(text, mouse); });

    private void RunDetail(HotKeyPress press) => Run(async mouse =>
    {
        if (await CopyFromGame(press, mouse) is not { } text) return;
        await EnsureLeague();
        var item = await Task.Run(() => _pricer.Parse(text));
        _preview.Hide();
        OpenDetail(item, mouse);
    });

    /// <summary>장착한 템 위에서: 복사 한 번으로 텍스트를 받아 내 장비로 기억</summary>
    private void RunRemember(HotKeyPress press) => Run(async mouse => { if (await CopyFromGame(press, mouse, equipped: true) is { } text) Remember(text, mouse); });

    private async Task ShowPreview(string text, Native.POINT mouse)
    {
        ParsedItem? item = null;
        try
        {
            await EnsureLeague();
            item = await Task.Run(() => _pricer.Parse(text));
            _preview.Loading(item.DisplayName, mouse);
            var q = await Task.Run(() => _pricer.Preview(item));
            _preview.Result(item, q, _settings.PreviewSeconds);
        }
        catch (Exception e) { ShowError(e, mouse, item); }
    }

    private async Task EnsureLeague()
    {
        if (_settings.League.Length > 0 || Pricer.DefaultLeague(await _pricer.Leagues()) is not { } d) return;
        _settings.League = d.Id;
        _settings.Save();
        SettingsChanged();
    }

    /// <summary>오류 표시. 거래소 한도 대기면 남은 초를 줄여 보이고, 템을 알면 내 장비 비교(로컬)도 함께 보인다.</summary>
    private void ShowError(Exception e, Native.POINT mouse, ParsedItem? item = null)
    {
        if (_pricer.Waiting(e, item) is { } w) _preview.Waiting(w.Until, w.Gear, w.Flask, Math.Max(_settings.PreviewSeconds, 4), mouse);
        else if (item != null && _pricer.FlaskResultFor(item) is { Lines.Count: > 0 } f) _preview.Message(e.Message, _settings.PreviewSeconds, mouse, f);
        else _preview.Message(e.Message, 3, mouse);
    }

    private void OpenDetail(ParsedItem item, Native.POINT mouse)
    {
        if (_detail == null)
        {
            _detail = new DetailWindow(_pricer, _settings, item);
            _detail.Closed += (_, _) => _detail = null;
        }
        _detail.Open(item, mouse);
    }

    // 내 장비

    /// <summary>내 장비로 기억(텍스트만 로컬 파일에). 거래소 호출 없음.
    /// 무기·보조 손·호신부는 같은 템이 이미 한 칸에 있으면 그 칸, 아니면 어느 칸에 둘지 묻는다(slot: 고른 칸).</summary>
    private void Remember(string text, Native.POINT mouse, GearSlot? slot = null)
    {
        try
        {
            if (slot == null && _pricer.GearSlotChoices(text) is { } ask) { AskSlot(text, ask.Item, ask.Slots, mouse); return; }
            var before = _pricer.MyGear.Problem;
            var kept = _pricer.RememberGear(text, slot);
            _preview.Message(kept is { } r ? $"내 장비로 기억: {r.Slot.Label()} — {r.Item.DisplayName}" : "장비가 아니라 기억하지 않았어요", 2.5, mouse);
            _gearWindow?.Refresh();
            // 읽지 못한 파일을 이번에 남겼거나 쓰지 못했으면 바로 알린다(남겼다는 말은 한 번만). 다음 장비로 마우스를 옮겨도 남게 안내로
            if (kept != null && _pricer.MyGear.Problem is { } problem && (problem != before || _pricer.MyGear.HasUnsaved)) _preview.Notice(problem);
        }
        catch (PriceError e) { ShowError(e, mouse); }
    }

    /// <summary>무기·보조 손·호신부 칸 고르기(클릭). Esc·마우스를 멀리·시간이 지나면 기억하지 않는다.</summary>
    private void AskSlot(string text, ParsedItem item, IReadOnlyList<GearSlot> slots, Native.POINT mouse)
    {
        var gear = _pricer.MyGear.Parsed(_pricer.Parse);
        string Held(GearSlot s) => !gear.TryGetValue(s, out var h) ? "비어 있음" : s.IsCharm() ? _pricer.FlaskGuide.KindName(h) : h.Name;
        _preview.Choice($"어느 {slots[0].Kind()} 칸에 기억할까요? — {item.DisplayName}",
                        "지금: " + string.Join(" · ", slots.Select(s => $"{s.Label()} {Held(s)}")),
                        slots.Select(s => (s.Label(), (Action)(() => Remember(text, mouse, s)))), 10, mouse);
    }
}
