using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Rongta.Editor;

/// <summary>Полотно этикетки. Пока часть тащат, неподвижное лежит готовой картинкой, перерисовывается только сдвиг.
/// Сравните счётчик <see cref="Renders"/>: сто движений мышью дают две отрисовки слоя, а не сто.</summary>
public sealed class LabelCanvas : Control
{
    private const double Handle = 12, SnapDistance = 4;
    private LabelDocument? _doc;
    private WriteableBitmap? _still, _moving;
    private Drag? _drag;
    private double? _guideX, _guideY;

    private sealed class Drag
    {
        public required LabelItem Item;
        public required Point Start;
        public required bool Size;
        public required int X, Y, W, H;
        public required Rect Area;
        public required IReadOnlyList<LabelItem> Riders;
        public required IReadOnlyList<Rect> Others;
        public bool Moved;
        public Point Offset;
    }

    static LabelCanvas() => FocusableProperty.OverrideDefaultValue<LabelCanvas>(true);

    /// <summary>Сколько раз слой рисовали заново.</summary>
    public int Renders { get; private set; }
    public event Action? SelectionChanged;

    public LabelDocument? Document
    {
        get => _doc;
        set
        {
            if (_doc is not null)
                _doc.Changed -= Rebuild;
            _doc = value;
            if (_doc is not null)
                _doc.Changed += Rebuild;
            Rebuild();
        }
    }

    public void Rebuild()
    {
        _drag = null;
        _guideX = _guideY = null;
        SetLayers(_doc?.Project.Items ?? (IReadOnlyList<LabelItem>)Array.Empty<LabelItem>(), null);
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void SetLayers(IReadOnlyList<LabelItem> still, IReadOnlyList<LabelItem>? moving)
    {
        _still?.Dispose();
        _moving?.Dispose();
        _still = _moving = null;
        if (_doc is null)
            return;
        _still = LabelPainter.Layer(_doc, still);
        if (moving is not null)
            _moving = LabelPainter.Layer(_doc, moving);
        Renders++;
    }

    private double Zoom => _doc is null ? 1 : Math.Max(.1, Math.Min(Bounds.Width / _doc.Project.W, Bounds.Height / _doc.Project.H));

    protected override Size MeasureOverride(Size room)
    {
        if (_doc is null)
            return default;
        var k = Math.Min(2.4, Math.Min(room.Width / _doc.Project.W, room.Height / _doc.Project.H));
        return new Size(_doc.Project.W * k, _doc.Project.H * k);
    }

    public override void Render(DrawingContext c)
    {
        if (_doc is null || _still is null)
            return;
        var z = Zoom;
        var paper = new Rect(0, 0, _doc.Project.W * z, _doc.Project.H * z);
        c.DrawRectangle(Brushes.White, null, paper, 4, 4);
        using (c.PushClip(paper))
        using (c.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.MediumQuality }))
        {
            c.DrawImage(_still, paper);
            if (_moving is not null && _drag is not null)
                c.DrawImage(_moving, paper.Translate(new Vector(_drag.Offset.X * z, _drag.Offset.Y * z)));
            var guide = new Pen(new SolidColorBrush(Color.Parse("#D6336C")));
            if (_guideX is { } gx)
                c.DrawLine(guide, new Point(gx * z, 0), new Point(gx * z, paper.Height));
            if (_guideY is { } gy)
                c.DrawLine(guide, new Point(0, gy * z), new Point(paper.Width, gy * z));
        }
        if (_doc.Selected is not { } s || s.Fixed)
            return;
        var a = _doc.Area(s);
        if (_drag is { Size: false } d)
            a = d.Area.Translate(d.Offset);
        var blue = new SolidColorBrush(Color.Parse("#007ACC"));
        var r = new Rect(a.X * z, a.Y * z, a.Width * z, a.Height * z).Inflate(3);
        c.DrawRectangle(null, new Pen(blue, 2), r, 4, 4);
        if (CanStretch(s))
            c.DrawEllipse(blue, new Pen(Brushes.White, 2), r.BottomRight, Handle / 2, Handle / 2);
    }

    private static bool CanStretch(LabelItem i) => i.Kind is LabelKind.Line or LabelKind.Box or LabelKind.Image;

    private LabelItem? Hit(Point p)
    {
        if (_doc is null)
            return null;
        // Мелкое поверх крупного: иначе рамка перекроет сумму внутри неё.
        return _doc.Project.Items.Where(i => !i.Fixed && _doc.Area(i).Inflate(i.Kind == LabelKind.Line ? 6 : 2).Contains(p))
            .OrderBy(i => _doc.Area(i).Width * _doc.Area(i).Height).FirstOrDefault();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_doc is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        Focus();
        var z = Zoom;
        var p = e.GetPosition(this) / z;
        var size = false;
        var item = Hit(p);
        if (_doc.Selected is { } s && CanStretch(s) && Point.Distance(_doc.Area(s).BottomRight * z, e.GetPosition(this)) < Handle + 6)
            (item, size) = (s, true);
        _doc.Selected = item;
        SelectionChanged?.Invoke();
        InvalidateVisual();
        if (item is null)
            return;
        var riders = _doc.Riders(item);
        _drag = new Drag
        {
            Item = item, Start = p, Size = size, X = item.X, Y = item.Y, W = item.W, H = item.H, Area = _doc.Area(item), Riders = riders,
            Others = _doc.Project.Items.Where(i => i != item && !i.Fixed && !riders.Contains(i)).Select(_doc.Area).ToList(),
        };
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_doc is null || _drag is not { } d)
            return;
        var move = e.GetPosition(this) / Zoom - d.Start;
        if (!d.Moved)
        {
            if (Math.Abs(move.X) + Math.Abs(move.Y) < 3)
                return;
            d.Moved = true;
            if (!d.Size)
            {
                var moving = d.Riders.Append(d.Item).ToList();
                SetLayers(_doc.Project.Items.Except(moving).ToList(), moving);
            }
        }
        if (d.Size)
        {
            Stretch(d, move);
            SetLayers(_doc.Project.Items, null);
        }
        else
            d.Offset = Snap(d, move, e.KeyModifiers.HasFlag(KeyModifiers.Alt));
        InvalidateVisual();
    }

    private void Stretch(Drag d, Point move)
    {
        var i = d.Item;
        int maxW = _doc!.Project.W - i.X, maxH = _doc.Project.H - i.Y;
        if (i.Kind == LabelKind.Image)
        {
            i.W = (int)Math.Clamp(d.W + move.X, 16, maxW);
            i.H = Math.Clamp(i.W * d.H / Math.Max(1, d.W), 8, maxH);
            return;
        }
        var line = i.Kind == LabelKind.Line;
        var flat = d.W >= d.H;
        if (!line || flat)
            i.W = (int)Math.Clamp(d.W + move.X, line ? 2 : 30, maxW);
        if (!line || !flat)
            i.H = (int)Math.Clamp(d.H + move.Y, line ? 2 : 24, maxH);
    }

    private Point Snap(Drag d, Point move, bool free)
    {
        var p = _doc!.Project;
        var fixedX = d.Item.Kind == LabelKind.Field && d.Item.Field == Scales.RongtaField.Name;
        var x = fixedX ? 0 : Math.Clamp(move.X, -d.Area.X, Math.Max(-d.Area.X, p.W - d.Area.Right));
        var y = Math.Clamp(move.Y, -d.Area.Y, Math.Max(-d.Area.Y, p.H - d.Area.Bottom));
        _guideX = _guideY = null;
        if (!free)
        {
            if (!fixedX && Nearest(d.Area.X + x, d.Area.Width, d.Others.SelectMany(r => new[] { r.X, r.Right }).Append(p.W / 2.0).Append(24).Append(p.W - 22)) is { } sx)
                (x, _guideX) = (x + sx.Shift, sx.At);
            if (Nearest(d.Area.Y + y, d.Area.Height, d.Others.SelectMany(r => new[] { r.Y, r.Bottom }).Append(p.H / 2.0).Append(10).Append(p.H - 10)) is { } sy)
                (y, _guideY) = (y + sy.Shift, sy.At);
        }
        return new Point(Math.Round(x), Math.Round(y));
    }

    private static (double Shift, double At)? Nearest(double at, double length, IEnumerable<double> lines)
    {
        (double Shift, double At)? best = null;
        foreach (var l in lines)
            foreach (var o in new[] { 0, length / 2, length })
                if (l - o - at is var s && Math.Abs(s) < SnapDistance && (best is null || Math.Abs(s) < Math.Abs(best.Value.Shift)))
                    best = (s, l);
        return best;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        Drop(e.Pointer);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        Drop(null);
    }

    private void Drop(IPointer? pointer)
    {
        if (_doc is null || _drag is not { } d)
            return;
        _drag = null;
        pointer?.Capture(null);
        if (!d.Moved)
            return;
        if (!d.Size)
            _doc.Move(d.Item, (int)d.Offset.X, (int)d.Offset.Y, d.Riders);
        _doc.Commit();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_doc is null)
            return;
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 1 : 4;
        var (dx, dy) = e.Key switch { Key.Left => (-step, 0), Key.Right => (step, 0), Key.Up => (0, -step), Key.Down => (0, step), _ => (0, 0) };
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.Z)
            _doc.Undo();
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.Y)
            _doc.Redo();
        else if (_doc.Selected is { } i && (dx, dy) != (0, 0))
        {
            _doc.Move(i, dx, dy);
            _doc.Commit();
        }
        else if (_doc.Selected is { } gone && e.Key == Key.Delete)
            _doc.Remove(gone);
        else
            return;
        e.Handled = true;
    }
}
