using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PoE2PriceCheck;

/// <summary>내 장비 창: 칸마다 기억한 템, 플라스크·호신부는 옵션의 지금 값과 최고 값·많이 쓴 종류.
/// 내용은 PriceCore 의 GearSheet 가 만들고 여기서는 그리기만 한다. 거래소를 부르지 않는다. 열 때 만들고 닫으면 놓는다.</summary>
internal sealed class GearWindow : Window
{
    private readonly Pricer _pricer;
    private readonly AppSettings _settings;
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    public GearWindow(Pricer pricer, AppSettings settings)
    {
        (_pricer, _settings) = (pricer, settings);
        Title = "내 장비";
        FontFamily = Ui.Font;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Background = Ui.Panel;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        (Width, Height) = (520, Math.Min(720, SystemParameters.WorkArea.Height));
        Content = _scroll;
        Loaded += (_, _) => _scroll.Focus(); // 키보드로도 내려 볼 수 있게
        Refresh();
    }

    /// <summary>기억이 바뀌면 다시 그린다. 보던 자리는 그대로</summary>
    public void Refresh() => _scroll.Content = View(_pricer.GearSheet(), _settings.RememberHotKey.ToString());

    internal static UIElement View(GearSheet sheet, string hotKey)
    {
        List<UIElement?> parts = [Ui.Label($"장착한 템 위에서 {hotKey} 를 누르면 그 칸에 기억합니다.", 12, Ui.Sub)];
        if (sheet.Problem is { } p) parts.Add(Gap(6, Ui.Label(p, 13, Ui.Orange, bold: true)));
        foreach (var (i, g) in sheet.Groups.Index())
        {
            if (g.Title.Length > 0) parts.Add(Gap(12, Ui.Label(g.Title, 14, bold: true)));
            parts.AddRange(g.Rows.Select((r, n) => n == 0 && g.Title.Length == 0 ? Gap(8, Row(r)) : Row(r)));
            // 출처는 마지막에 한 번만
            if (g.Popular is { } popular) parts.Add(Gap(6, Ui.Popular(popular, source: i == sheet.Groups.Count - 1)));
        }
        if (sheet.Source is { } s) parts.Add(Gap(6, Ui.Label(s, 11, Ui.Faint)));
        return new Border { Padding = new(18, 14, 18, 16), Child = Ui.Stack(4, parts) };
    }

    private static UIElement Row(GearSheet.Row r)
    {
        var slot = Ui.Label(r.Label, 13, Ui.Sub);
        slot.Width = 112;
        DockPanel.SetDock(slot, Dock.Left);
        var row = new DockPanel();
        row.Children.Add(slot);
        row.Children.Add(Ui.Stack(2, [Ui.Label(r.Name ?? "기억 전", 13, r.Name == null ? Ui.Faint : Ui.Main, bold: r.Name != null), .. r.Lines.Select(l => Ui.Label(l, 12, Ui.Sub))]));
        return row;
    }

    /// <summary>위 조각과 더 띄운다(Ui.Stack 이 위 여백을 정하므로 한 겹 싼다)</summary>
    private static UIElement Gap(double top, UIElement e) => new Border { Padding = new(0, top, 0, 0), Child = e };
}
