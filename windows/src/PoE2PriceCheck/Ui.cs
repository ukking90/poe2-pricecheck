using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;

namespace PoE2PriceCheck;

/// <summary>미리보기·상세에서 같이 쓰는 색과 조각</summary>
internal static class Ui
{
    private static SolidColorBrush Brush(uint argb)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        b.Freeze();
        return b;
    }
    public static readonly Brush Back = Brush(0xF51E1E22), Panel = Brush(0xFF1E1E22), Edge = Brush(0xFF46464E);
    public static readonly Brush Main = Brush(0xFFF2F2F4), Sub = Brush(0xFFB4B4BC), Faint = Brush(0xFF8E8E98);
    public static readonly Brush Orange = Brush(0xFFFF9F0A), Green = Brush(0xFF32D74B), Red = Brush(0xFFFF6961), Teal = Brush(0xFF6AD1E3);
    private static readonly Brush BadGray = Brush(0xFF7C7C84), BadGreen = Brush(0xFF248A3D), BadRed = Brush(0xFFD70015), BadBlue = Brush(0xFF0A6CD6),
        BadOrange = Brush(0xFFC25E00);
    public static readonly FontFamily Font = new("Segoe UI, Malgun Gothic");

    public static Brush BadgeColor(Verdict v) => v switch
    {
        Verdict.Trash => BadGray, Verdict.Sell => BadGreen, Verdict.Valuable => BadRed, Verdict.Check => BadOrange, _ => BadBlue,
    };
    public static Brush GearColor(GearVerdict? v) => v switch { GearVerdict.Better => Green, GearVerdict.Worse => Red, _ => Sub };

    public static TextBlock Label(string text, double size = 12, Brush? color = null, bool bold = false, bool wrap = true) => new()
    {
        Text = text, FontSize = size, Foreground = color ?? Main, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
    };

    /// <summary>lines 줄까지만 보이고, 넘치면 끝에 "…"가 붙는 글(미리보기가 커지지 않게). 줄 높이를 정해 두어야 몇 줄인지 셀 수 있다</summary>
    public static TextBlock Short(string text, int lines, double size = 12, Brush? color = null, bool bold = false)
    {
        var t = Label(text, size, color, bold);
        (t.TextTrimming, t.LineStackingStrategy, t.LineHeight) = (TextTrimming.CharacterEllipsis, LineStackingStrategy.BlockLineHeight, Math.Ceiling(size * 1.4));
        t.MaxHeight = lines * t.LineHeight;
        return t;
    }

    /// <summary>상위권이 많이 쓴 종류와 내게 없는 종류(상세와 내 장비 창이 같이 쓴다)</summary>
    public static UIElement Popular(FlaskPopular p, bool source = true) =>
        Stack(1, Label(p.Title, 12, Sub, bold: true), Label(p.Kinds, 13), Label(p.Missing, 13, bold: true), source ? Label(p.Source, 11, Faint) : null);

    public static Border Badge(Verdict v) => new()
    {
        Background = BadgeColor(v), CornerRadius = new(6), Padding = new(9, 4, 9, 5), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = v.Label(), FontSize = v == Verdict.Valuable ? 16 : 14, FontWeight = FontWeights.Bold, Foreground = Brushes.White },
    };

    public static StackPanel Stack(double gap, params IEnumerable<UIElement?> children) => Fill(new StackPanel(), gap, children, vertical: true);
    public static StackPanel Row(double gap, params IEnumerable<UIElement?> children) =>
        Fill(new StackPanel { Orientation = Orientation.Horizontal }, gap, children, vertical: false);

    private static StackPanel Fill(StackPanel p, double gap, IEnumerable<UIElement?> children, bool vertical)
    {
        foreach (var c in children.OfType<FrameworkElement>())
        {
            if (p.Children.Count > 0) c.Margin = vertical ? new(c.Margin.Left, gap, c.Margin.Right, c.Margin.Bottom) : new(gap, c.Margin.Top, c.Margin.Right, c.Margin.Bottom);
            p.Children.Add(c);
        }
        return p;
    }

    /// <summary>게임 포커스를 뺏지 않게 키보드 포커스를 받지 않는 버튼</summary>
    public static Button Button(string text, Action click, bool enabled = true)
    {
        var b = new Button { Content = text, Padding = new(10, 4, 10, 5), Focusable = false, IsEnabled = enabled };
        b.Click += (_, _) => click();
        return b;
    }

    public static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false,
    };

    /// <summary>받침이 있으면 "은", 없으면 "는"(석궁은, 장화는)</summary>
    private static string Topic(string word) => word.Length > 0 && word[^1] is >= '가' and <= '힣' ? ((word[^1] - '가') % 28 == 0 ? "는" : "은") : "은(는)";

    /// <summary>미리보기 가격 줄 아래 적정가 한 줄(상세에서는 꺼져 있는 까닭 줄로도 쓴다)</summary>
    public static string? FairLine(PriceQuote q)
    {
        var f = q.Fair;
        if (f.Estimate is not { } e)
        {
            return f.Kind switch
            {
                FairStatus.Kinds.NotLearned => $"적정가: {f.Label} 학습 전 — 위 값은 비슷한 매물 기준",
                FairStatus.Kinds.Disabled => $"적정가: {f.Label}{Topic(f.Label)} 아직 정확도가 낮아 꺼 둠",
                FairStatus.Kinds.Unverified => $"적정가: {f.Label}{Topic(f.Label)} 실시간 검증 전이라 꺼 둠 — 위 값은 비슷한 매물 기준",
                FairStatus.Kinds.NoComps => "적정가: 비교할 매물 없음",
                _ => null,
            };
        }
        var up = e.Reasons.Where(r => r.Effect > 0).Take(2).Select(r => r.Short).ToList();
        return q.FairPreviewLine(e) + (up.Count > 0 ? $" — {string.Join("·", up)} 덕분"
            : e.Reasons.Count > 0 ? $" — {e.Reasons[0].Short}{(e.Reasons[0].Missing ? " 없음" : " 낮음")}" : "");
    }
}

/// <summary>게임 위에 뜨지만 게임의 포커스를 뺏지 않는 창(미리보기·상세). 자리는 모니터별 배율을 맞추려고 실제 픽셀로 잡는다.</summary>
internal abstract class FloatingWindow : Window
{
    protected Native.POINT Anchor;
    protected IntPtr Handle { get; private set; }

    protected FloatingWindow(bool transparent)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        FontFamily = Ui.Font;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        SizeChanged += (_, _) => Place();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Handle = new WindowInteropHelper(this).Handle;
        var style = Native.GetWindowLongPtr(Handle, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(Handle, Native.GWL_EXSTYLE, style | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
        HwndSource.FromHwnd(Handle).AddHook((IntPtr _, int msg, IntPtr _, IntPtr _, ref bool handled) =>
        {
            if (msg != Native.WM_MOUSEACTIVATE) return IntPtr.Zero;
            handled = true;
            return Native.MA_NOACTIVATE;
        });
    }

    /// <summary>anchor(화면 픽셀)가 있는 모니터에 띄운다</summary>
    protected void ShowNear(Native.POINT anchor)
    {
        Anchor = anchor;
        new WindowInteropHelper(this).EnsureHandle();
        // 먼저 그 모니터로 옮겨 두면 창이 그 모니터의 배율로 그려진다
        var (_, work, _) = Screen(anchor);
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, work.Left, work.Top, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        Show();
        Place();
    }

    protected void Place()
    {
        if (Handle == IntPtr.Zero || !Native.GetWindowRect(Handle, out var r)) return;
        var (monitor, work, scale) = Screen(Anchor);
        var (x, y) = Position(r.Width, r.Height, monitor, work, scale);
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    /// <summary>창을 놓을 왼쪽 위 자리(화면 픽셀)</summary>
    protected abstract (int X, int Y) Position(int width, int height, Native.RECT monitor, Native.RECT work, double scale);

    protected static (Native.RECT Monitor, Native.RECT Work, double Scale) Screen(Native.POINT p)
    {
        const uint nearest = 2;
        var monitor = Native.MonitorFromPoint(p, nearest);
        var info = new Native.MONITORINFO { Size = Marshal.SizeOf<Native.MONITORINFO>() };
        Native.GetMonitorInfo(monitor, ref info);
        return (info.Monitor, info.Work, Native.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1);
    }
}
