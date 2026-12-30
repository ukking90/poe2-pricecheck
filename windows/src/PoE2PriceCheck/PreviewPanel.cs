using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace PoE2PriceCheck;

/// <summary>마우스 옆 작은 미리보기(판정 배지 + 가격). 게임 포커스를 뺏지 않는다.
/// 몇 초 뒤 / 마우스가 멀어지면 / Esc 로 사라지고, 누르면 상세보기가 열린다. 보일 때만 창을 만들고 닫으면 놓는다.
/// 놓치면 안 되는 안내(Notice)는 다른 내용 아래에 붙고, 그 내용이 먼저 닫히면 혼자 남는다.</summary>
internal sealed class PreviewPanel
{
    private PreviewWindow? _window;
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private Native.POINT _anchor;
    /// <summary>지금 내용을 띄울 때의 마우스 자리. 조회를 기다리는 동안 마우스를 옮겼어도 결과가 뜨자마자 닫히지 않게 여기서부터 잰다</summary>
    private Native.POINT _mouseWhenShown;
    private DateTime? _hideAt;
    /// <summary>대기 카운트다운(보이는 동안만)</summary>
    private (DateTime Until, TextBlock Label)? _countdown;
    /// <summary>안내가 사라질 때(없으면 null)</summary>
    private DateTime? _noticeUntil;
    /// <summary>안내만 남아 있다</summary>
    private bool _noticeOnly;

    public event Action<ParsedItem>? Clicked;
    public bool IsOpen => _window != null;

    public PreviewPanel() => _watch.Tick += (_, _) => Watch();

    public static Native.POINT Mouse => Native.GetCursorPos(out var p) ? p : default;

    // 보이기

    public void Loading(string name, Native.POINT at) => Show(Ui.Stack(2, Ui.Label(name, 13), Ui.Label("시세 조회 중…", 12, Ui.Sub)), at, null);

    /// <summary>둘째 줄부터는 도움말이라 작게</summary>
    /// <param name="flask">거래소가 모르는 새 호신부(정화의 호신부 등)도 내 것과 다른 점은 보인다</param>
    public void Message(string text, double seconds, Native.POINT? at = null, FlaskResult? flask = null) =>
        Show(Ui.Stack(2, [.. text.Split('\n').Select((line, i) => i == 0 ? Ui.Label(line, 13) : Ui.Label(line, 12, Ui.Sub)), .. FlaskLines(flask)]), at, seconds);

    /// <summary>시세가 뜨고 닫히는 것과 관계없이 seconds 동안 보이는 안내. Esc 로 닫는다. 혼자 남았을 때는 누르면 닫힌다</summary>
    public void Notice(string text, double seconds = 8)
    {
        if (_window == null) Show(null, Mouse, null);
        _noticeUntil = DateTime.UtcNow.AddSeconds(seconds);
        _window!.SetNotice(Ui.Stack(2, text.Split('\n').Select((line, i) => Ui.Label(line, 12, i == 0 ? Ui.Orange : Ui.Sub))));
    }

    /// <summary>거래소 한도 때문에 기다려야 함: 남은 초를 줄여 보인다. 내 장비 비교는 로컬이라 같이 보인다.</summary>
    public void Waiting(DateTime until, GearResult? gear, FlaskResult? flask, double seconds, Native.POINT? at = null)
    {
        var head = Ui.Label(WaitText(until), 14, Ui.Orange, bold: true);
        Show(Ui.Stack(2, [head, Ui.Label("요청 한도를 넘지 않게 기다리는 중", 12, Ui.Sub),
                          Ui.Label("화폐·고유템과 최근에 본 템(캐시)은 지금도 보여요", 11, Ui.Faint), .. GearLines(gear), .. FlaskLines(flask)]), at, seconds);
        _countdown = (until, head);
    }

    /// <summary>고르기(무기·보조 손 1번·2번, 호신부 1~3 칸): 버튼을 누르면 그 동작을 한다</summary>
    public void Choice(string title, string note, IEnumerable<(string Label, Action Run)> options, double seconds, Native.POINT? at = null) =>
        Show(Ui.Stack(3, Ui.Label(title, 13), Ui.Label(note, 12, Ui.Sub),
                      Ui.Row(8, options.Select(o => Ui.Button(o.Label, o.Run))), Ui.Label("Esc 또는 마우스를 멀리 = 기억 안 함", 11, Ui.Faint)), at, seconds);

    public void Result(ParsedItem item, PriceQuote q, double seconds, Native.POINT? at = null) =>
        Show(ResultView(item, q), at, seconds, () => Clicked?.Invoke(item));

    internal static UIElement ResultView(ParsedItem item, PriceQuote q)
    {
        var sub = item.DisplayName + (q.Total is { } n && q.Source != QuoteSource.Ninja ? $" · 매물 {n}" : "") + (q.CacheLabel() is { } c ? $" · {c}" : "");
        bool ready = q.Fair.Estimate != null;
        var texts = Ui.Stack(2,
        [
            Ui.Label(q.Headline, 16, q.Verdict == Verdict.Valuable ? Ui.Orange : Ui.Main, bold: true),
            Ui.Label(sub, 12, Ui.Sub),
            // 과소평가 방지: 싸게 나왔지만 비쌀 수 있는 까닭(상세는 실시간)
            q.CheckLine is { } check ? Ui.Label($"{check} — 클릭해 실시간 확인", 12, Ui.Orange, bold: true) : null,
            // 판매가 추천. "확인 필요"면 싸게 내놓지 않게 숨김(상세에서 참고용)
            q.PreviewSale is { } s ? Ui.Label($"판매: 빨리 {q.Format(s.Quick)} · 적정 {q.Format(s.Fair)}", 13, bold: true) : null,
            Ui.FairLine(q) is { } fair ? Ui.Label(fair, 12, ready ? Ui.Main : Ui.Sub, bold: ready) : null,
            .. GearLines(q.Gear), .. FlaskLines(q.Flask),
            q.Note is { } note ? Ui.Label(note, 11, Ui.Faint) : null,
            Ui.Label("클릭 = 상세보기", 11, Ui.Faint),
        ]);
        var row = new DockPanel();
        var badge = Ui.Badge(q.Verdict);
        badge.Margin = new(0, 0, 10, 0);
        DockPanel.SetDock(badge, Dock.Left);
        row.Children.Add(badge);
        row.Children.Add(texts);
        return row;
    }

    private static IEnumerable<UIElement> GearLines(GearResult? gear) =>
        (gear?.All ?? []).Where(g => g.Line.Length > 0).Select(g => Ui.Label(g.Line, 12, Ui.GearColor(g.Verdict), bold: g.Verdict != null));

    /// <summary>플라스크·호신부: 내 것과 다른 점. 낫다·별로를 정하지 않으므로 초록·빨강을 쓰지 않는다. 다 보려면 상세보기</summary>
    private static IEnumerable<UIElement> FlaskLines(FlaskResult? flask) =>
        (flask?.Lines ?? []).Select((line, i) => Ui.Short(line, 2, 12, flask!.Missing ? Ui.Sub : Ui.Main, bold: i == 0 && !flask.Missing));

    internal static string WaitText(DateTime until)
    {
        int s = (int)Math.Ceiling((until - DateTime.UtcNow).TotalSeconds);
        return s > 0 ? $"거래소 대기 {s}초" : "이제 다시 조회할 수 있어요";
    }

    // 창

    /// <param name="content">null 이면 안내만</param>
    private void Show(UIElement? content, Native.POINT? at, double? seconds, Action? click = null)
    {
        _noticeOnly = content == null;
        _anchor = at ?? _anchor;
        _mouseWhenShown = Mouse;
        _countdown = null;
        _hideAt = seconds is { } s ? DateTime.UtcNow.AddSeconds(s) : null;
        _window ??= new PreviewWindow();
        _window.Set(content, content == null ? Close : click == null ? null : () => { Hide(); click(); });
        _window.Open(_anchor);
        // 앞서 누른 Esc 를 지운다(낮은 비트 = 지난번 물은 뒤 눌렸는지)
        Native.GetAsyncKeyState(Native.VK_ESCAPE);
        _watch.Start();
    }

    /// <summary>지금 내용을 닫는다. 아직 보여야 할 안내가 있으면 그것만 남긴다</summary>
    public void Hide()
    {
        if (_window != null && DateTime.UtcNow < _noticeUntil) Show(null, null, null);
        else Close();
    }

    /// <summary>안내까지 모두 닫는다</summary>
    public void Close()
    {
        _watch.Stop();
        (_countdown, _noticeUntil) = (null, null);
        _window?.Close();
        _window = null;
    }

    /// <summary>보이는 동안만 0.05초마다 본다: 시간, Esc, 마우스 거리. Esc 는 가로채지 않으므로 게임에도 그대로 간다.</summary>
    private void Watch()
    {
        if (_window == null) return;
        if (_countdown is { } c) c.Label.Text = WaitText(c.Until);
        if (DateTime.UtcNow >= _noticeUntil) { _noticeUntil = null; _window.SetNotice(null); }
        if (Native.GetAsyncKeyState(Native.VK_ESCAPE) != 0 || (_noticeOnly && _noticeUntil == null)) Close();
        else if (!_noticeOnly && (DateTime.UtcNow >= _hideAt || _window.IsMouseFarFrom(_mouseWhenShown))) Hide();
    }

    internal static Border Frame(UIElement content) => new()
    {
        Background = Ui.Back, BorderBrush = Ui.Edge, BorderThickness = new(1), CornerRadius = new(10), Padding = new(11, 8, 13, 10), MaxWidth = 460, Child = content,
    };

    private sealed class PreviewWindow : FloatingWindow
    {
        private Action? _click;
        private readonly Border _body = new(), _notice = new();

        public PreviewWindow() : base(transparent: true)
        {
            Background = Brushes.Transparent;
            SizeToContent = SizeToContent.WidthAndHeight;
            Content = Frame(Ui.Stack(0, _body, _notice));
            // 누르는 것까지 이 창이 받고 뗄 때 연다: 누르자마자 사라지면 떼는 입력이 게임으로 간다
            MouseLeftButtonUp += (_, _) => _click?.Invoke();
        }

        public void Set(UIElement? content, Action? click)
        {
            _body.Child = content;
            Gap();
            _click = click;
            Cursor = click == null ? null : System.Windows.Input.Cursors.Hand;
        }

        public void SetNotice(UIElement? notice)
        {
            _notice.Child = notice;
            Gap();
            // 떠 있는 창이 커지면 화면 밖으로 나갈 수 있다. 크기를 먼저 맞추고 자리를 다시 잡는다
            if (IsVisible) { UpdateLayout(); Place(); }
        }
        private void Gap() => _notice.Margin = new(0, _body.Child != null && _notice.Child != null ? 8 : 0, 0, 0);

        public void Open(Native.POINT anchor)
        {
            if (IsVisible) { Anchor = anchor; UpdateLayout(); Place(); }
            else ShowNear(anchor);
        }

        /// <summary>마우스 오른쪽 아래. 화면 밖으로 나가면 왼쪽·위로</summary>
        protected override (int, int) Position(int w, int h, Native.RECT m, Native.RECT work, double scale)
        {
            int dx = (int)(14 * scale), dy = (int)(10 * scale), edge = (int)(4 * scale);
            int x = Anchor.X + dx + w > m.Right - edge ? Anchor.X - dx - w : Anchor.X + dx;
            int y = Anchor.Y + dy + h > m.Bottom - edge ? Anchor.Y - dy - h : Anchor.Y + dy;
            return (Math.Max(m.Left + edge, x), Math.Max(m.Top + edge, y));
        }

        /// <summary>start 에서 150(배율 적용) 넘게 멀어졌는지. 창 위에 있으면 아니다</summary>
        public bool IsMouseFarFrom(Native.POINT start)
        {
            if (!Native.GetCursorPos(out var p) || !Native.GetWindowRect(Handle, out var r)) return false;
            double scale = Screen(start).Scale, near = 12 * scale;
            if (p.X >= r.Left - near && p.X <= r.Right + near && p.Y >= r.Top - near && p.Y <= r.Bottom + near) return false;
            return Math.Sqrt(Math.Pow(p.X - start.X, 2) + Math.Pow(p.Y - start.Y, 2)) > 150 * scale;
        }
    }
}
