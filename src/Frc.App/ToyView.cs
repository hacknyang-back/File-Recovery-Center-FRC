using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using HackNyang.Frc.Learn;

namespace HackNyang.Frc.App;
/// <summary>장난감 디스크를 그린다. 파일은 색과 글자(A, B, C)로 함께 나눈다. 상태에 쓰는 초록, 주황, 회색은 쓰지 않는다.</summary>
public sealed class ToyView : UserControl
{
    static readonly string[] Colors = ["#3B6FB6", "#8A4FB0", "#B23A72", "#1C7F8C", "#6A5ACD", "#A0522D", "#2F5D8C", "#7B3F61"];
    public static string Letter(int file) => file <= 26 ? ((char)('A' + file - 1)).ToString() : file.ToString();
    static Brush Ink(int file)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Colors[(file - 1) % Colors.Length]));
        b.Freeze();
        return b;
    }

    public DiskToy Toy { get; private set; }

    readonly UniformGrid _cells = new()
    {
        Columns = 12
    };
    readonly StackPanel _names = new(), _found = new();
    readonly bool _ssd;
    public ToyView(bool ssd = false)
    {
        _ssd = ssd;
        Toy = new DiskToy
        {
            Ssd = ssd
        };
        var legend = Ui.Wrap(Key("쓰는 중", true, 1).At(r: 16), Key("빈칸이라고 적혀 있지만 내용은 남음", false, 1).At(r: 16), Key("비어 있음", false, 0));
        Content = Ui.Card(Ui.Grid("a a a", "* 24 220", Ui.Say(ssd ? "저장장치의 칸 (SSD)" : "저장장치의 칸", 14, bold: true).At(b: 6), Ui.Say("이름 기록", 14, bold: true).At(b: 6).Cell(0, 2), _cells.Cell(1), _names.Cell(1, 2), Ui.Col(legend.At(t: 8), _found.At(t: 10)).Cell(2, 0, 3)));
        Paint();
    }

    public void Reset()
    {
        Toy = new DiskToy
        {
            Ssd = _ssd
        };
        _found.Children.Clear();
        Paint();
    }

    static StackPanel Key(string t, bool used, int file) => Ui.Row(Cell(file, 0, used, 18).At(r: 6), Ui.Say(t, 13, "Sub").Middle());
    static Grid Cell(int file, int part, bool used, double h)
    {
        var g = new Grid
        {
            Height = h,
            Width = h > 20 ? double.NaN : h,
            Margin = new Thickness(1.5)
        };
        var r = new Rectangle
        {
            RadiusX = 3,
            RadiusY = 3,
            StrokeThickness = 1.5
        };
        if (file == 0)
        {
            r.SetResourceReference(Rectangle.StrokeProperty, "Line");
            r.Fill = Brushes.Transparent;
        }
        else
        {
            r.Stroke = Ink(file);
            r.Fill = used ? Ink(file) : Brushes.Transparent;
            if (!used)
                r.StrokeDashArray = [3, 2];
        }

        g.Children.Add(r);
        if (file > 0 && h > 20)
        {
            var t = Ui.Say($"{Letter(file)}{part + 1}", 12, bold: true).Center();
            if (used)
                t.Foreground = Brushes.White;
            g.Children.Add(t);
        }

        return g;
    }

    public void Paint()
    {
        _cells.Children.Clear();
        int used = 0, left = 0;
        for (int i = 0; i < DiskToy.Cells; i++)
        {
            var c = Toy.Content[i];
            bool u = Toy.Used(i);
            if (u)
                used++;
            else if (!c.Empty)
                left++;
            _cells.Children.Add(Cell(c.File, c.Part, u, 32));
        }

        _cells.Named($"칸 {DiskToy.Cells}개. 쓰는 중 {used}개, 지웠지만 내용이 남은 칸 {left}개, 빈칸 {DiskToy.Cells - used - left}개");
        _names.Children.Clear();
        if (Toy.Names.Count == 0)
            _names.Children.Add(Ui.Say("비어 있음", 13, "Sub"));
        foreach (var n in Toy.Names)
        {
            var t = Ui.Say($"{Letter(n.File)}  {n.Name}, {n.Where.Count}칸{(n.Deleted ? " (지움)" : "")}", 14, n.Deleted ? "Sub" : "Text");
            if (n.Deleted)
                t.TextDecorations = TextDecorations.Strikethrough;
            _names.Children.Add(t.At(b: 3));
        }
    }

    public void Show(string head, IReadOnlyList<DiskToy.Found> list)
    {
        _found.Children.Clear();
        _found.Children.Add(Ui.Say(head, 14, bold: true).At(b: 4));
        if (list.Count == 0)
            _found.Children.Add(Ui.Say("찾은 것이 없습니다.", 14, "Sub"));
        foreach (var f in list)
            _found.Children.Add(Ui.Say($"{f.Name} ({Letter(f.File)}): {f.Verdict}", 14, f.Same ? "Accent" : "Suspect").At(b: 2));
        Ui.Announce(this, head + " " + string.Join(", ", list.Select(f => f.Name + " " + f.Verdict)));
    }

    public void ClearFound() => _found.Children.Clear();
}
