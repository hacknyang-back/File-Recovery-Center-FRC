namespace HackNyang.Frc.App;
/// <summary>복구냥 그림. docs/readme/bokgunyang.svg와 같은 그림을 벡터로 그린다.</summary>
public static class Mascot
{
    public static DrawingImage Image { get; } = Make();

    static DrawingImage Make()
    {
        var g = new DrawingGroup();
        Brush B(string c)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c));
            b.Freeze();
            return b;
        }

        Pen P(string c, double w) => new(B(c), w)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        void F(string d, string c) => g.Children.Add(new GeometryDrawing(B(c), null, Geometry.Parse(d)));
        void S(string d, string c, double w) => g.Children.Add(new GeometryDrawing(null, P(c, w), Geometry.Parse(d)));
        void E(double x, double y, double rx, double ry, Brush? b, Pen? p = null) => g.Children.Add(new GeometryDrawing(b, p, new EllipseGeometry(new Point(x, y), rx, ry)));
        F("M38,84 L30,28 l44,26 q26,-8 52,0 l44,-26 l-8,56 q10,18 6,40 q-10,46 -68,46 t-68,-46 q-4,-22 6,-40 z", "#1f9e8f");
        F("M42,68 L40,44 l20,13 z M158,68 l2,-24 l-20,13 z", "#ffd9a8");
        E(100, 128, 46, 32, B("#fff6ea"));
        E(74, 102, 9, 9, B("#14333a"));
        E(77, 99, 3, 3, Brushes.White);
        F("M94,117 h12 l-6,7 z", "#e8736a");
        S("M100,124 q-7,9 -15,3 M100,124 q7,9 15,3", "#14333a", 3);
        S("M60,122 L26,116 M60,132 L28,138 M140,122 l34,-6 M140,132 l32,6", "#14333a", 2.5);
        E(128, 100, 24, 24, B("#D9DFF4FF"), P("#14333a", 7));
        E(128, 102, 10, 10, B("#14333a"));
        E(132, 98, 3.5, 3.5, Brushes.White);
        S("m146,117 l24,28", "#e8a13a", 12);
        var i = new DrawingImage(g);
        i.Freeze();
        return i;
    }
}
