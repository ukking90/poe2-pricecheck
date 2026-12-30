using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PoE2PriceCheck;

/// <summary>상세 창. 캐시를 쓰지 않고 열 때·다시 검색할 때마다 거래소에 새로 묻는다. 게임의 포커스는 뺏지 않는다(마우스로만 쓴다).</summary>
internal sealed class DetailWindow : FloatingWindow
{
    private const double W = 460, H = 760;
    private static readonly (string Id, string Label)[] Statuses = [("securable", "즉시 구매"), ("online", "접속 중"), ("any", "전체")];

    private readonly Pricer _pricer;
    private readonly AppSettings _settings;
    private ParsedItem _item;
    private PriceQuote? _quote;
    private SearchPlan? _plan;
    private string? _error;
    /// <summary>조회가 실패해도(차단 등) 보이는 내 장비 비교(로컬 계산)</summary>
    private GearResult? _localGear;
    private FlaskResult? _localFlask;
    private bool _loading, _dirty, _moved;
    /// <summary>결과가 나온 뒤 읽을 시간을 준 끝</summary>
    private DateTime _readUntil;
    /// <summary>조회 중이거나 결과가 나온 지 1분이 안 됐는지</summary>
    public bool InUse => _loading || DateTime.UtcNow < _readUntil;
    /// <summary>늦게 온 예전 조회 결과를 버리려고 조회마다 올린다</summary>
    private int _turn;

    public DetailWindow(Pricer pricer, AppSettings settings, ParsedItem item) : base(transparent: false)
    {
        (_pricer, _settings, _item) = (pricer, settings, item);
        Background = Ui.Panel;
        (Width, Height) = (W, H);
        MouseLeftButtonDown += Drag;
        Closed += (_, _) => _turn++;
    }

    public void Open(ParsedItem item, Native.POINT near)
    {
        (_item, _quote, _plan, _error, _localGear, _localFlask, _dirty, _moved) = (item, null, null, null, null, null, false, false);
        var (_, work, scale) = Screen(near);
        Height = Math.Min(H, work.Height / scale - 40);
        _ = Search(usePlan: false);
        ShowNear(near);
    }

    /// <summary>마우스 반대편에 띄워 템을 가리지 않게. 사용자가 옮긴 뒤에는 그대로 둔다</summary>
    protected override (int, int) Position(int w, int h, Native.RECT m, Native.RECT work, double scale)
    {
        if (_moved && Native.GetWindowRect(Handle, out var r)) return (r.Left, r.Top);
        int gap = (int)(40 * scale);
        return (Anchor.X > (work.Left + work.Right) / 2 ? work.Left + gap : work.Right - w - gap, work.Top + (work.Height - h) / 2);
    }

    /// <summary>빈 곳을 끌어 옮기기. DragMove 는 창을 앞으로 가져오려 하므로 직접 옮긴다</summary>
    private void Drag(object sender, MouseButtonEventArgs e)
    {
        if (!Native.GetCursorPos(out var from) || !Native.GetWindowRect(Handle, out var r) || !CaptureMouse()) return;
        MouseEventHandler move = (_, _) =>
        {
            if (!Native.GetCursorPos(out var p)) return;
            _moved = true;
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, r.Left + p.X - from.X, r.Top + p.Y - from.Y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        };
        void Done(object s, MouseEventArgs a) { MouseMove -= move; LostMouseCapture -= Done; MouseLeftButtonUp -= Up; }
        void Up(object s, MouseButtonEventArgs a) => ReleaseMouseCapture();
        MouseMove += move;
        LostMouseCapture += Done;
        MouseLeftButtonUp += Up;
    }

    // 동작

    private async Task Search(bool usePlan)
    {
        if (_loading && usePlan) return;
        int turn = ++_turn;
        (_loading, _error) = (true, null);
        Render();
        var (item, plan) = (_item, usePlan ? _plan : null);
        try
        {
            var q = await Task.Run(() => _pricer.Detail(item, plan));
            if (turn != _turn) return;
            (_quote, _plan, _dirty) = (q, q.Plan ?? _plan, false);
        }
        catch (Exception e)
        {
            if (turn != _turn) return;
            _error = e.Message;
            if (_quote == null) (_localGear, _localFlask) = (_pricer.GearResultFor(item), _pricer.FlaskResultFor(item));
        }
        _loading = false;
        _readUntil = DateTime.UtcNow.AddMinutes(1);
        Render();
    }

    /// <summary>simplified: 상태가 바뀔 때마다 내용 전체를 다시 만든다. 그래서 조건을 바꾸면 매물 목록 스크롤이 맨 위로 돌아간다.
    /// 불편하면 머리줄·조건·목록을 따로 두고 바뀐 부분만 갈아 끼우면 된다.</summary>
    private void Render() => Content = new Border { BorderBrush = Ui.Edge, BorderThickness = new(1), Padding = new(14, 12, 14, 12), Child = View() };

    private void Change(SearchPlan plan) { (_plan, _dirty) = (plan, true); Render(); }

    // 그리기

    internal UIElement View()
    {
        var gears = (_quote?.Gear ?? _localGear)?.All.ToList() ?? [];
        var top = Ui.Stack(9,
        [
            Header(), SaleView(), FairView(),
            // 무기·보조 손 1번·2번을 다 보일 때는 매물 목록이 눌리지 않게 줄을 줄이고 출처 줄은 마지막에 한 번만
            .. gears.Select((g, i) => GearView(g, gears.Count > 1 ? 3 : 6, i == gears.Count - 1)),
            (_quote?.Flask ?? _localFlask) is { } flask ? FlaskView(flask) : null,
            _plan == null ? null : FiltersView(_plan),
            new Border { Height = 1, Background = Ui.Edge },
        ]);
        var footer = Footer();
        var root = new DockPanel { LastChildFill = true };
        // 위쪽이 길면(낮은 화면·무기 두 칸·옵션이 많은 고유 플라스크) 스크롤되게 하고 매물 목록 자리를 남긴다
        var head = Ui.Scroll(top);
        head.MaxHeight = Math.Max(200, Height - 170);
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(head);
        root.Children.Add(footer);
        root.Children.Add(Listings());
        return root;
    }

    private UIElement Header()
    {
        var q = _quote;
        var texts = Ui.Stack(2,
            Ui.Label(_item.DisplayName, 14, bold: true),
            q == null ? null : Ui.Label(q.Headline, 19, q.Verdict == Verdict.Valuable ? Ui.Orange : Ui.Main, bold: true),
            q == null ? null : Ui.Label($"실시간 · {q.Source.Label()}{(q.Total is { } t ? $" {t}건" : "")} · {q.FetchedAt.ToLocalTime():HH:mm:ss}", 12, Ui.Sub),
            q?.Note is { } note ? Ui.Label(note, 12, Ui.Sub) : null,
            q?.CheckLine is { } check ? Ui.Label(check, 12, Ui.Orange, bold: true) : null,
            q == null && _loading ? Ui.Label("거래소에 실시간 조회 중…", 13, Ui.Sub) : null,
            _error == null ? null : Ui.Label(_error, 13, Ui.Red));
        var row = new DockPanel();
        var close = Ui.Button("×", Close);
        (close.VerticalAlignment, close.Background, close.Foreground, close.BorderThickness, close.FontSize, close.ToolTip) =
            (VerticalAlignment.Top, Brushes.Transparent, Ui.Sub, new(0), 18, "닫기");
        System.Windows.Automation.AutomationProperties.SetName(close, "닫기");
        DockPanel.SetDock(close, Dock.Right);
        row.Children.Add(close);
        if (q != null)
        {
            var badge = Ui.Badge(q.Verdict);
            (badge.Margin, badge.VerticalAlignment) = (new(0, 2, 10, 0), VerticalAlignment.Top);
            row.Children.Add(badge);
        }
        row.Children.Add(texts);
        return row;
    }

    /// <summary>판매가 추천: 빨리 팔리는 가격 / 적정가</summary>
    private UIElement? SaleView()
    {
        if (_quote is not { Sale: { } s } q) return null;
        var prices = $"빨리 팔림 {q.Format(s.Quick)} · 적정가 {q.Format(s.Fair)}";
        return Ui.Stack(1,
            // "확인 필요": 값이 과소평가일 수 있어 싸게 내놓지 않게 참고용으로만
            q.SaleIsReferenceOnly ? Ui.Label($"판매 추천(참고용 — 확인 필요라 싸게 내놓기 전에 위 까닭을 확인): {prices}", 13, Ui.Orange)
                : Ui.Label($"판매 추천: {prices}", 15, bold: true),
            Ui.Label(s.FromEstimate ? "빨리 = 비슷한 매물 싼 쪽 두 번째와 적정가 범위 아래쪽 중 낮은 값 · 적정가 = 배운 비중으로 보정한 값"
                : "빨리 = 비슷한 매물 싼 쪽 두 번째 · 적정가 = 싼 5개의 가운데(이 종류는 적정가 추정 전·꺼 둠)", 11, Ui.Faint));
    }

    private static UIElement PointRow(string tag, bool good, string text)
    {
        var t = Ui.Label(tag, 12, good ? Ui.Green : Ui.Red, bold: true);
        (t.Width, t.TextAlignment) = (52, TextAlignment.Right);
        return Ui.Row(8, t, Ui.Label(text, 13, wrap: false));
    }

    /// <summary>적정가 칸: 값·범위·믿음, 값을 만든 옵션 3개, 배운 근거</summary>
    private UIElement? FairView()
    {
        if (_quote is not { } q) return null;
        if (q.Fair.Estimate is not { } e) return Ui.FairLine(q) is { } line ? Ui.Label(line, 13, Ui.Sub) : null;
        var basis = $"매물 {e.Comps}개를 배운 비중으로 보정 · 표본 {e.SampleCount}개로 {e.FittedAt.ToLocalTime():M/d HH:mm} 배움"
            + (e.Improvement > 0 ? $" · 지금 방식보다 오차 {Percent(e.Improvement)}% 작음" : "");
        return Ui.Stack(2,
        [
            Ui.Label($"적정가 {q.Format(e.Divine)}  ({q.Format(e.Low)} ~ {q.Format(e.High)})", 16, Ui.Teal, bold: true),
            Ui.Label($"믿을 만함 {e.Confidence.Label()} — {e.ConfidenceWhy}", 12, Ui.Sub),
            e.Reasons.Count == 0 ? null : Ui.Label("값을 만든 옵션(보통 템과 비교)", 12, bold: true),
            .. e.Reasons.Select(r => PointRow($"{(Percent(r.Effect) >= 0 ? "+" : "")}{Percent(r.Effect)}%", r.Effect >= 0, r.Label)),
            Ui.Label(basis, 11, Ui.Faint),
        ]);
    }
    private static int Percent(double v) => (int)Text.Round(v * 100);

    /// <summary>내 장비와 비교(로컬): 항목별 지금 → 이 템, 저항 합계 변화</summary>
    private UIElement GearView(GearResult g, int limit, bool source)
    {
        if (g.Verdict is not { } v) return Ui.Label($"{g.Line} {_settings.RememberHotKey}", 13, Ui.Sub);
        static string Sign(double p) => $"{(p >= 0 ? "+" : "")}{(int)Text.Round(p)}점";
        var resists = string.Join(" · ", g.Resists.Select(r => $"{r.Label.Split(' ')[0]} {Text.Short(r.Before)}→{Text.Short(r.After)}"));
        return Ui.Stack(2,
        [
            Ui.Label($"내 장비 대비({g.Versus}): {v.Label()}  ({Sign(g.Score)})", 14, Ui.GearColor(v), bold: true),
            .. g.Rows.Take(limit).Select(r => PointRow(Sign(r.Points), r.Points >= 0, $"{r.Label}  {Text.Short(r.Current)} → {Text.Short(r.Candidate)}")),
            Ui.Label($"저항 합계: {resists} (상한 {Text.Short(g.Cap)}%, {(_settings.ResistOffset.Count == 0 ? "장비 합계만" : "캐릭터 창 값으로 보정")})", 12, Ui.Sub),
            source && _pricer.Profile is { } p
                ? Ui.Label($"기준: Maxroll {p.Label} 가이드 {p.Sources.Count}개({p.Checked} 확인) · 점수 비중은 추정", 11, Ui.Faint) : null,
        ]);
    }

    /// <summary>플라스크·호신부(로컬): 내 것과 다른 점, 이 템 옵션의 지금 값과 최고 값, 많이 쓴 종류. 점수와 판정은 없다.
    /// 내 것만 있는 옵션은 여기 말고는 볼 곳이 없으므로 줄 수를 막지 않는다</summary>
    private UIElement FlaskView(FlaskResult f) => Ui.Stack(2,
    [
        .. f.Lines.Select((line, i) => Ui.Label(f.Missing ? $"{line} {_settings.RememberHotKey}" : line, 13, f.Missing ? Ui.Sub : Ui.Main, bold: i == 0 && !f.Missing)),
        f.Options.Count == 0 ? null : Ui.Label("이 템의 옵션 — 지금 값과 최고 값", 12, Ui.Sub, bold: true),
        .. f.Options.Select(o => Ui.Label(o, 13)),
        f.Popular is { } p ? Ui.Popular(p) : null,
    ]);

    private UIElement FiltersView(SearchPlan plan)
    {
        var top = new DockPanel();
        var status = Ui.Row(10, Statuses.Select(s =>
        {
            var b = new RadioButton { Content = Ui.Label(s.Label), IsChecked = plan.Status == s.Id, Focusable = false, GroupName = "status" };
            b.Click += (_, _) => { if (plan.Status != s.Id) Change(plan with { Status = s.Id }); };
            return b;
        }));
        DockPanel.SetDock(status, Dock.Right);
        top.Children.Add(status);
        top.Children.Add(Ui.Label("검색 조건", 13, bold: true));

        var rows = plan.Filters.Count == 0 ? [Ui.Label("옵션 조건 없음(이름·바탕 템으로 검색)", 12, Ui.Sub)] : plan.Filters.Select(f =>
        {
            var text = f.Label + (f.Min is { } min ? $"   ≥ {Text.Short(SearchPlan.Round(min))}" : "") + (f.Max is { } max ? $"   ≤ {Text.Short(SearchPlan.Round(max))}" : "");
            var box = new CheckBox { Content = Ui.Label(text, 12, wrap: false), IsChecked = f.Enabled, Focusable = false };
            box.Click += (_, _) => Change(plan.Toggle(f.Id, box.IsChecked == true));
            return (UIElement)box;
        });
        var list = Ui.Scroll(Ui.Stack(3, rows));
        list.MaxHeight = 150;
        return Ui.Stack(4, top, list);
    }

    private UIElement Listings()
    {
        if (_quote is not { } q) return new Border();
        if (q.Listings.Count == 0)
        {
            var none = Ui.Label(_loading ? "" : "매물 없음 — 조건을 끄고 다시 검색해 보세요", 13, Ui.Sub);
            none.Margin = new(0, 8, 0, 0);
            return none;
        }
        var list = Ui.Scroll(Ui.Stack(4, q.Listings.Select(l =>
        {
            var row = new Grid { Background = Brushes.Transparent, ToolTip = l.Mods.Count == 0 ? null : string.Join("\n", l.Mods) };
            void Add(string text, double size, Brush? color, GridLength width, bool bold = false, bool right = false)
            {
                var t = Ui.Label(text, size, color, bold, wrap: false);
                t.VerticalAlignment = VerticalAlignment.Center;
                if (right) t.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(t, row.ColumnDefinitions.Count);
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
                row.Children.Add(t);
            }
            Add($"{Text.Short(l.Amount)} {Money.ShortName(l.Currency)}", 14, null, new(104), bold: true);
            Add(q.ListingDivine.TryGetValue(l.Id, out var d) ? $"≈ {q.Format(d)}" : "", 12, Ui.Sub, new(92));
            Add(string.Join("  ", new[] { l.Stock is { } n ? $"재고 {n}" : null, l.ItemLevel is { } lv ? $"iLv {lv}" : null }.OfType<string>()), 12, Ui.Sub, new(1, GridUnitType.Star));
            Add(l.Indexed is { } at ? Ago(at) : "", 12, Ui.Sub, GridLength.Auto, right: true);
            return row;
        })));
        list.Margin = new(0, 8, 0, 0);
        return list;
    }

    internal static string Ago(DateTime utc) => (DateTime.UtcNow - utc) switch
    {
        { TotalMinutes: < 1 } => "방금", { TotalHours: < 1 } t => $"{(int)t.TotalMinutes}분 전", { TotalDays: < 1 } t => $"{(int)t.TotalHours}시간 전",
        var t => $"{(int)t.TotalDays}일 전",
    };

    private UIElement Footer()
    {
        var row = new DockPanel { Margin = new(0, 10, 0, 0), LastChildFill = false };
        row.Children.Add(Ui.Button(_loading ? "조회 중…" : _dirty ? "바뀐 조건으로 다시 검색" : "다시 검색", () => _ = Search(usePlan: true), !_loading));
        if (_quote?.WebUrl is { } url)
        {
            var web = Ui.Button("거래소 웹에서 열기", () => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose());
            DockPanel.SetDock(web, Dock.Right);
            row.Children.Add(web);
        }
        return row;
    }

    /// <summary>화면 시험용: 조회 없이 결과를 넣어 그린다</summary>
    internal UIElement ViewFor(ParsedItem item, PriceQuote? q, string? error = null, GearResult? localGear = null, FlaskResult? localFlask = null)
    {
        (_item, _quote, _plan, _error, _localGear, _localFlask) = (item, q, q?.Plan, error, localGear, localFlask);
        return View();
    }
}
