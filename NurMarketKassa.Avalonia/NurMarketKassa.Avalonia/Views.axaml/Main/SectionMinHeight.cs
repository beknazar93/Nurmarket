using System;
using Avalonia;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-23 (аудит владельца №5, п. 1): раздел программы владельца прокручивается по высоте (SectionFitHost), только если у его КОРНЯ задан MinHeight:
/// DesiredSize в Avalonia обрезается до выданного места, а минимум строки со звёздочкой (RowDefinition.MinHeight) внутри Grid наверх не доходит.
/// Поэтому на 800×600 строки таблиц/вкладок ниже плиток и шапки сжимались, а «Повторить», «+ Строка», «Открыть Маркетплейс» уходили за край без прокрутки.
/// Здесь корню ставится MinHeight = положение сетки в корне + высоты её строк (у строки со звёздочкой — её MinHeight) + нижний отступ; при нескольких сетках — наибольшее.
/// Высоты строк «Auto» от высоты окна не зависят, поэтому пересчёт не зацикливается; скрытые сетки (другая страница) не учитываются.</summary>
internal static class SectionMinHeight
{
    public static void Track(Control root, params Grid[] grids)
    {
        void Update(object? sender, EventArgs e)
        {
            double need = 0;
            foreach (var grid in grids)
            {
                if (!grid.IsEffectivelyVisible || grid.TranslatePoint(default, root) is not { } at)
                    continue;
                var rows = 0d;
                foreach (var r in grid.RowDefinitions)
                    rows += r.Height.IsStar ? r.MinHeight : r.ActualHeight;
                need = Math.Max(need, at.Y + rows + grid.Margin.Bottom);
            }
            if (need > 0 && Math.Abs(root.MinHeight - need) > 1)
            {
                root.MinHeight = Math.Ceiling(need);
                // желаемый размер корня обрезан до выданного места и не меняется — родители сами не перемеряются; SectionFitHost читает MinHeight только при своём замере
                foreach (var a in root.GetVisualAncestors().OfType<Layoutable>())
                {
                    a.InvalidateMeasure();
                    if (a is SectionFitHost)
                        break;
                }
            }
        }
        foreach (var grid in grids)
            grid.LayoutUpdated += Update;
    }
}
