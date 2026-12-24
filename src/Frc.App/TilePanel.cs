using System.Collections.Specialized;
using System.Windows.Controls.Primitives;

namespace HackNyang.Frc.App;
/// <summary>보이는 칸만 만드는 격자. WPF에는 이런 패널이 없어 직접 만들었다. 칸의 크기는 모두 같다.</summary>
public sealed class TilePanel : VirtualizingPanel, IScrollInfo
{
    public static readonly Size Tile = new(184, 208);
    double _y;
    Size _view, _all;
    int _cols = 1;
    int Total => ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;

    protected override Size MeasureOverride(Size avail)
    {
        double w = double.IsInfinity(avail.Width) ? 800 : avail.Width, h = double.IsInfinity(avail.Height) ? 600 : avail.Height;
        _cols = Math.Max(1, (int)(w / Tile.Width));
        int total = Total, rows = (total + _cols - 1) / _cols;
        var view = new Size(w, h);
        var all = new Size(w, rows * Tile.Height);
        double y = Math.Clamp(_y, 0, Math.Max(0, all.Height - h));
        if (view != _view || all != _all || y != _y)
        {
            _view = view;
            _all = all;
            _y = y;
            ScrollOwner?.InvalidateScrollInfo();
        }

        var kids = InternalChildren;
        var gen = ItemContainerGenerator;
        int first = Math.Max(0, (int)(_y / Tile.Height) - 1) * _cols, last = Math.Min(total - 1, ((int)((_y + h) / Tile.Height) + 2) * _cols - 1);
        for (int i = kids.Count - 1; i >= 0; i--)
        {
            var pos = new GeneratorPosition(i, 0);
            int item = gen.IndexFromGeneratorPosition(pos);
            if (item >= first && item <= last || kids[i].IsKeyboardFocusWithin)
                continue;
            gen.Remove(pos, 1);
            RemoveInternalChildRange(i, 1);
        }

        if (total > 0 && last >= first)
        {
            var start = gen.GeneratorPositionFromIndex(first);
            int at = start.Offset == 0 ? start.Index : start.Index + 1;
            using (gen.StartAt(start, GeneratorDirection.Forward, true))
                for (int i = first; i <= last; i++, at++)
                {
                    if (gen.GenerateNext(out bool fresh) is not UIElement c)
                        break;
                    if (fresh)
                    {
                        if (at >= kids.Count)
                            AddInternalChild(c);
                        else
                            InsertInternalChild(at, c);
                        gen.PrepareItemContainer(c);
                    }

                    c.Measure(Tile);
                }
        }

        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size s)
    {
        var gen = ItemContainerGenerator;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            int item = gen.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (item >= 0)
                InternalChildren[i].Arrange(new Rect(new Point(item % _cols * Tile.Width, item / _cols * Tile.Height - _y), Tile));
        }

        return s;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs e)
    {
        if (e.Action is NotifyCollectionChangedAction.Reset)
        {
            if (InternalChildren.Count > 0)
                RemoveInternalChildRange(0, InternalChildren.Count);
            _y = Math.Min(_y, 0);
        }
        else if (e.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace)
            RemoveInternalChildRange(e.Position.Index, e.ItemUICount);
        InvalidateMeasure();
    }

    protected override void BringIndexIntoView(int i)
    {
        double top = i / _cols * Tile.Height;
        if (top < _y)
            SetVerticalOffset(top);
        else if (top + Tile.Height > _y + _view.Height)
            SetVerticalOffset(top + Tile.Height - _view.Height);
        UpdateLayout();
    }

    public int Columns => _cols;
    public int Page => Math.Max(1, (int)(_view.Height / Tile.Height)) * _cols;

    public void Show(int i) => BringIndexIntoView(i);
    public bool CanVerticallyScroll { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public double ExtentWidth => _all.Width;
    public double ExtentHeight => _all.Height;
    public double ViewportWidth => _view.Width;
    public double ViewportHeight => _view.Height;
    public double HorizontalOffset => 0;
    public double VerticalOffset => _y;
    public ScrollViewer? ScrollOwner { get; set; }

    public void SetVerticalOffset(double y)
    {
        y = Math.Clamp(double.IsNaN(y) ? 0 : y, 0, Math.Max(0, _all.Height - _view.Height));
        if (y == _y)
            return;
        _y = y;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }

    public void SetHorizontalOffset(double x)
    {
    }

    public void LineUp() => SetVerticalOffset(_y - 48);
    public void LineDown() => SetVerticalOffset(_y + 48);
    public void PageUp() => SetVerticalOffset(_y - _view.Height);
    public void PageDown() => SetVerticalOffset(_y + _view.Height);
    public void MouseWheelUp() => SetVerticalOffset(_y - 144);
    public void MouseWheelDown() => SetVerticalOffset(_y + 144);
    public void LineLeft()
    {
    }

    public void LineRight()
    {
    }

    public void PageLeft()
    {
    }

    public void PageRight()
    {
    }

    public void MouseWheelLeft()
    {
    }

    public void MouseWheelRight()
    {
    }

    public Rect MakeVisible(Visual v, Rect r)
    {
        for (int i = 0; i < InternalChildren.Count; i++)
            if (InternalChildren[i] == v || InternalChildren[i].IsAncestorOf(v))
            {
                int item = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
                double top = item / _cols * Tile.Height;
                if (top < _y)
                    SetVerticalOffset(top);
                else if (top + Tile.Height > _y + _view.Height)
                    SetVerticalOffset(top + Tile.Height - _view.Height);
                break;
            }

        return r;
    }
}
