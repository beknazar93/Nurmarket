using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Controls;

/// <summary>2026-12-20 (ТЗ «Мясной отдел», М5): своя двухмерная схема туши — силуэт животного, разделённый на три зоны («мякоть», «на кости», «кости, жир, потери»); ширина зоны по силуэту
/// пропорциональна её доле по весу частей с сервера (<see cref="MeatSchemeBuilder"/>), у совсем малой зоны — не меньше 8 % длины, чтобы она была видна. <see cref="Explode"/> 0…1 раздвигает зоны:
/// 0 — целая туша, 1 — части разнесены (средняя приподнимается). Рисунок — по точкам контура (без картинок и чужих роликов); цвета — кисти темы, обводка и фон — тоже.
/// Нет частей — ничего не рисуется (окно пишет «части ещё не внесены»).</summary>
public sealed class CarcassSchemeControl : Control
{
    public static readonly StyledProperty<MeatScheme?> SchemeProperty = AvaloniaProperty.Register<CarcassSchemeControl, MeatScheme?>(nameof(Scheme));

    /// <summary>0 — целая туша, 1 — зоны разнесены.</summary>
    public static readonly StyledProperty<double> ExplodeProperty = AvaloniaProperty.Register<CarcassSchemeControl, double>(nameof(Explode));

    // Рисунок в своих единицах 300×150; на экран масштабируется равномерно.
    internal const double DesignW = 300;
    internal const double DesignH = 150;
    private const double BodyLeft = 40;
    private const double BodyWidth = 220;
    private const double MaxShift = 34;
    private const double MaxLift = 12;
    private const int EdgeSamples = 36;

    static CarcassSchemeControl()
    {
        AffectsRender<CarcassSchemeControl>(SchemeProperty, ExplodeProperty);
        AffectsMeasure<CarcassSchemeControl>(SchemeProperty);
    }

    public CarcassSchemeControl()
    {
        // Смена темы — кисти другие, рисунок перерисовать.
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public MeatScheme? Scheme
    {
        get => GetValue(SchemeProperty);
        set => SetValue(SchemeProperty, value);
    }

    public double Explode
    {
        get => GetValue(ExplodeProperty);
        set => SetValue(ExplodeProperty, Math.Clamp(value, 0, 1));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Scheme is not { HasParts: true })
            return default;
        var width = double.IsInfinity(availableSize.Width) ? 360 : availableSize.Width;
        var height = Math.Clamp(width * DesignH / DesignW, 100, 300);
        return new Size(width, height);
    }

    // ----- контур силуэта: верх спины и низ с четырьмя ногами (единицы рисунка) -----

    private static double Bump(double u, double centre, double halfWidth) => Math.Exp(-Math.Pow(Math.Abs(u - centre) / halfWidth, 4));

    /// <summary>Линия спины (y сверху вниз): ниже на концах, выше посередине.</summary>
    internal static double TopY(double u) => 40 - 22 * Math.Pow(Math.Sin(Math.PI * Math.Clamp(u, 0, 1)), 0.8);

    /// <summary>Линия низа: живот и четыре ноги (две спереди, две сзади).</summary>
    internal static double BottomY(double u)
    {
        var belly = 88 + 12 * Math.Pow(Math.Sin(Math.PI * Math.Clamp(u, 0, 1)), 0.8);
        var legs = 40 * Bump(u, 0.12, 0.055) + 34 * Bump(u, 0.27, 0.045) + 34 * Bump(u, 0.74, 0.045) + 40 * Bump(u, 0.88, 0.055);
        return belly + legs;
    }

    /// <summary>Контур одного куска от <paramref name="ua"/> до <paramref name="ub"/> (доли длины 0…1). Граница с соседом — плавная волна, одинаковая у обоих соседей, поэтому целая туша без щелей;
    /// на внешних концах (<paramref name="first"/> / <paramref name="last"/>) граница прямая.</summary>
    internal static StreamGeometry BuildPiece(double ua, double ub, bool first, bool last)
    {
        var geometry = new StreamGeometry();
        using var ctx = geometry.Open();
        double X(double u) => BodyLeft + BodyWidth * u;
        const double wave = 0.035;

        double BoundaryX(double u, double s, bool outer) => X(u) + (outer ? 0 : BodyWidth * wave * Math.Sin(2 * Math.PI * s));

        ctx.BeginFigure(new Point(BoundaryX(ua, 0, first), TopY(ua)), true);
        for (var i = 1; i <= EdgeSamples; i++)
        {
            var u = ua + (ub - ua) * i / EdgeSamples;
            ctx.LineTo(new Point(X(u), TopY(u)));
        }
        // правая граница сверху вниз
        for (var i = 1; i <= EdgeSamples; i++)
        {
            var s = i / (double)EdgeSamples;
            var y = TopY(ub) + (BottomY(ub) - TopY(ub)) * s;
            ctx.LineTo(new Point(BoundaryX(ub, s, last), y));
        }
        // низ справа налево
        for (var i = 1; i <= EdgeSamples; i++)
        {
            var u = ub - (ub - ua) * i / EdgeSamples;
            ctx.LineTo(new Point(X(u), BottomY(u)));
        }
        // левая граница снизу вверх
        for (var i = EdgeSamples - 1; i >= 1; i--)
        {
            var s = i / (double)EdgeSamples;
            var y = TopY(ua) + (BottomY(ua) - TopY(ua)) * s;
            ctx.LineTo(new Point(BoundaryX(ua, s, first), y));
        }
        ctx.EndFigure(true);
        return geometry;
    }

    private IBrush Brush(string key, IBrush fallback) => this.TryFindResource(key, ActualThemeVariant, out var res) && res is IBrush b ? b : fallback;

    internal static string BrushKey(MeatZone zone) => zone switch
    {
        MeatZone.Pulp => "BrushDanger",
        MeatZone.OnBone => "BrushWarning",
        _ => "BrushTextMuted",
    };

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Scheme is not { HasParts: true } scheme)
            return;
        var zones = scheme.Zones.Where(z => z.Kg > 0m).ToList();
        if (zones.Count == 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        var scale = Math.Min(Bounds.Width / DesignW, Bounds.Height / DesignH);
        var offset = new Vector((Bounds.Width - DesignW * scale) / 2, (Bounds.Height - DesignH * scale) / 2);
        var outline = new Pen(Brush("BrushBorderStrong", Brushes.Gray), 1.4 / scale, lineJoin: PenLineJoin.Round);
        var fractions = MeatSchemeBuilder.VisualFractions(zones.Select(z => z.Share).ToList());
        var t = Math.Clamp(Explode, 0, 1);
        var mid = (zones.Count - 1) / 2.0;

        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offset.X, offset.Y)))
        {
            var start = 0.0;
            for (var i = 0; i < zones.Count; i++)
            {
                var end = i == zones.Count - 1 ? 1.0 : start + fractions[i];
                var geometry = BuildPiece(start, end, first: i == 0, last: i == zones.Count - 1);
                var shift = (i - mid) * MaxShift * t;
                var lift = i == 1 ? -MaxLift * t : 0;
                using (context.PushTransform(Matrix.CreateTranslation(shift, lift)))
                    context.DrawGeometry(Brush(BrushKey(zones[i].Zone), Brushes.Gray), outline, geometry);
                start = end;
            }
        }
    }
}
