using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.App;
/// <summary>화면 조각을 만드는 짧은 함수들. 색은 이름으로만 부르므로 밝은 화면과 어두운 화면이 함께 바뀐다.</summary>
public static class Ui
{
    public static T Ink<T>(this T e, string brush)
        where T : FrameworkElement
    {
        e.SetResourceReference(e is TextBlock ? TextBlock.ForegroundProperty : e is System.Windows.Shapes.Shape ? System.Windows.Shapes.Shape.FillProperty : Control.ForegroundProperty, brush);
        return e;
    }

    public static T Fill<T>(this T e, string brush)
        where T : FrameworkElement
    {
        e.SetResourceReference(e is Border ? Border.BackgroundProperty : e is Panel ? Panel.BackgroundProperty : Control.BackgroundProperty, brush);
        return e;
    }

    public static T At<T>(this T e, double l = 0, double t = 0, double r = 0, double b = 0)
        where T : FrameworkElement
    {
        e.Margin = new Thickness(l, t, r, b);
        return e;
    }

    public static T Named<T>(this T e, string name, string? help = null)
        where T : FrameworkElement
    {
        AutomationProperties.SetName(e, name);
        if (help is not null)
            AutomationProperties.SetHelpText(e, help);
        return e;
    }

    public static T Id<T>(this T e, string id)
        where T : FrameworkElement
    {
        AutomationProperties.SetAutomationId(e, id);
        return e;
    }

    public static T Cell<T>(this T e, int row, int col = 0, int span = 1)
        where T : UIElement
    {
        System.Windows.Controls.Grid.SetRow(e, row);
        System.Windows.Controls.Grid.SetColumn(e, col);
        if (span > 1)
            System.Windows.Controls.Grid.SetColumnSpan(e, span);
        return e;
    }

    public static T Docked<T>(this T e, Dock d)
        where T : UIElement
    {
        DockPanel.SetDock(e, d);
        return e;
    }

    public static T Shown<T>(this T e, bool on)
        where T : UIElement
    {
        e.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        return e;
    }

    public static TextBlock Say(string text, double size = 14, string ink = "Text", bool bold = false) => new TextBlock
    {
        Text = text,
        FontSize = size,
        TextWrapping = TextWrapping.Wrap,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        LineHeight = double.NaN
    }.Ink(ink);
    public static TextBlock Title(string text)
    {
        var t = Say(text, 24, bold: true);
        AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level1);
        return t;
    }

    public static TextBlock Head(string text)
    {
        var t = Say(text, 16, bold: true);
        AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level2);
        return t;
    }

    public static Button Press(object content, Action click, string style = "Btn", string? name = null)
    {
        var b = new Button
        {
            Content = content,
            FontSize = 14
        };
        b.SetResourceReference(FrameworkElement.StyleProperty, style);
        b.Click += (_, _) => click();
        AutomationProperties.SetName(b, name ?? content as string ?? "");
        return b;
    }

    public static StackPanel Col(params UIElement?[] kids)
    {
        var p = new StackPanel();
        foreach (var k in kids)
            if (k is not null)
                p.Children.Add(k);
        return p;
    }

    public static StackPanel Row(params UIElement?[] kids)
    {
        var p = Col(kids);
        p.Orientation = Orientation.Horizontal;
        return p;
    }

    public static WrapPanel Wrap(params UIElement?[] kids)
    {
        var p = new WrapPanel();
        foreach (var k in kids)
            if (k is not null)
                p.Children.Add(k);
        return p;
    }

    public static Border Card(UIElement child, double pad = 16)
    {
        var b = new Border
        {
            Child = child,
            Padding = new Thickness(pad),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1)
        }.Fill("Panel");
        b.SetResourceReference(Border.BorderBrushProperty, "Line");
        return b;
    }

    /// <summary>알림 띠. 왼쪽 줄 색으로 종류를 나누되 글만 읽어도 뜻이 통하게 쓴다.</summary>
    public static Border Note(UIElement child, string edge = "Accent")
    {
        var b = new Border
        {
            Child = child,
            Padding = new Thickness(14, 10, 14, 10),
            BorderThickness = new Thickness(4, 0, 0, 0)
        }.Fill("Soft");
        b.SetResourceReference(Border.BorderBrushProperty, edge);
        return b;
    }

    public static Border Note(string text, string edge = "Accent") => Note(Say(text), edge);
    public static Grid Grid(string rows, string cols, params UIElement[] kids)
    {
        var g = new Grid();
        GridLength L(string s) => s == "a" ? GridLength.Auto : s.EndsWith('*') ? new GridLength(s.Length == 1 ? 1 : double.Parse(s[..^1], System.Globalization.CultureInfo.InvariantCulture), GridUnitType.Star) : new GridLength(double.Parse(s, System.Globalization.CultureInfo.InvariantCulture));
        foreach (string r in rows.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            g.RowDefinitions.Add(new RowDefinition { Height = L(r) });
        foreach (string c in cols.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = L(c) });
        foreach (var k in kids)
            g.Children.Add(k);
        return g;
    }

    public static ScrollViewer Scroll(UIElement child) => new()
    {
        Content = child,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Focusable = false
    };
    public static RadioButton Choice(UIElement content, string group, bool on, Action<bool> changed, string name)
    {
        var r = new RadioButton
        {
            Content = content,
            GroupName = group,
            IsChecked = on
        };
        r.SetResourceReference(FrameworkElement.StyleProperty, "CardRadio");
        r.Checked += (_, _) => changed(true);
        return r.Named(name);
    }

    public static CheckBox Tick(string text, bool on, Action<bool> changed)
    {
        var c = new CheckBox
        {
            Content = Say(text),
            IsChecked = on,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new(8, 0, 0, 0)
        }.Named(text);
        c.Checked += (_, _) => changed(true);
        c.Unchecked += (_, _) => changed(false);
        return c;
    }

    public static ToggleButton Chip(object content, bool on, Action<bool> changed, string name)
    {
        var c = new ToggleButton
        {
            Content = content,
            IsChecked = on
        }.Named(name);
        c.SetResourceReference(FrameworkElement.StyleProperty, "Chip");
        c.Checked += (_, _) => changed(true);
        c.Unchecked += (_, _) => changed(false);
        return c;
    }

    // ── 상태 표시: 색, 모양, 글자를 함께 쓴다 ──
    static readonly Geometry Circle = Frozen(new EllipseGeometry(new Point(6, 6), 5, 5)), Ring = Frozen(new CombinedGeometry(GeometryCombineMode.Exclude, new EllipseGeometry(new Point(6, 6), 5.5, 5.5), new EllipseGeometry(new Point(6, 6), 3.6, 3.6))), Triangle = Frozen(Geometry.Parse("M6,0.5 L12,11.5 L0,11.5 Z"));
    static Geometry Frozen(Geometry g)
    {
        g.Freeze();
        return g;
    }

    public static Geometry Shape(Shown s) => s switch
    {
        Store.Shown.Passed => Circle,
        Store.Shown.Suspect => Triangle,
        _ => Ring
    };
    public static string Color(Shown s) => s switch
    {
        Store.Shown.Passed => "Pass",
        Store.Shown.Suspect => "Suspect",
        _ => "Unknown"
    };
    public static System.Windows.Shapes.Path Mark(Shown s, double size = 12) => new System.Windows.Shapes.Path
    {
        Data = Shape(s),
        Width = size,
        Height = size,
        Stretch = Stretch.Uniform,
        VerticalAlignment = VerticalAlignment.Center
    }.Ink(Color(s));
    public static StackPanel Badge(Shown s, string? text = null, double size = 14)
    {
        var p = Row(Mark(s, size - 2).At(r: 6), Say(text ?? Candidate.Label(s), size, Color(s), true));
        p.Named(text ?? Candidate.Label(s));
        p.ToolTip = s switch
        {
            Store.Shown.Passed => "전체를 검사해 문제를 찾지 못함",
            Store.Shown.Suspect => "일부 또는 전체가 깨졌을 가능성이 있음",
            _ => "전체를 검사하지 않았거나 검사할 수 없는 형식"
        };
        return p;
    }

    public static ImageSource? Image(Media.Picture? p)
    {
        if (p is null)
            return null;
        var b = System.Windows.Media.Imaging.BitmapSource.Create(p.Width, p.Height, 96, 96, PixelFormats.Bgr24, null, p.Bgr, p.Width * 3);
        b.Freeze();
        return b;
    }

    /// <summary>화면 낭독기에 한 번만 알린다. 진행률처럼 자주 바뀌는 값에는 쓰지 않는다.</summary>
    public static void Announce(UIElement from, string text)
    {
        System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(from)?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent, text, "frc");
    }
}
