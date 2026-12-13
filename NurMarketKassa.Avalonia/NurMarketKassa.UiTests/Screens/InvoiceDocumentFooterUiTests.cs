using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Models;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-11 (баг владельца со снимка «Приход ПР-2026-000111»): в просмотре прихода нижний ряд кнопок («Закрыть … Повторить, Изменить») вылезал за правый край окна,
/// а «Наименование» было уже «Примечания». Проверка на 1024×768, 1366×768, 1920×1080 и на окне 1240 (меньше заданных 1272) в светлой, тёмной и сенсорной темах:
/// все кнопки ряда целиком внутри окна, столбец названия шире столбца примечания.</summary>
[Collection("UiScenarios")]
public sealed class InvoiceDocumentFooterUiTests
{
    // (площадь «экрана» для окна, размер окна на снимке): 1024×768 и 1366×768 — компактный вид; 1920×1080 — карточка 1272; 1240 — окно сжато под экран (как на снимке владельца).
    public static IEnumerable<object[]> Cases()
    {
        var sizes = new (string Name, double AreaW, double AreaH, int W, int H)[]
        {
            ("1024x768", 1024, 728, 1024, 728),
            ("1366x768", 1366, 728, 1366, 728),
            ("1920x1080", 1920, 1040, 1272, 864),
            ("1240-wide", 1296, 879, 1240, 820),
        };
        foreach (var s in sizes)
            foreach (var theme in new[] { UiTheme.Light, UiTheme.Dark, UiTheme.Touch })
                foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz })
                    yield return new object[] { s.Name, s.AreaW, s.AreaH, s.W, s.H, theme, lang };
    }

    private static SupplierReceipt Receipt() => new("rc1", "s1", "Поставщик", "кассир", new DateTime(2026, 12, 6, 10, 0, 0), 2, 1000, 0,
        new[]
        {
            new SupplierReceiptLine("l1", "rl1", "Aos Extra povседневное средство для мытья посуды", "", 12, 20, 0, "шт", Barcode: "4604049095412"),
            new SupplierReceiptLine("l2", "rl2", "Сахар-рафинад 1 кг", "", 3, 50, 0, "шт", Barcode: "4600000000028"),
        });

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task InvoiceDocument_Footer_FitsInsideWindow_AndNameColumnIsWiderThanNote(string name, double areaW, double areaH, int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        var tag = $"{name} {theme} {lang}";
        InvoiceDocumentWindow.AreaOverride = (areaW, areaH);
        var window = new InvoiceDocumentWindow(Receipt(), null, false, null, null, showReturnRepeat: true);
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            UiShot.Settle(12);

            // ряд кнопок внизу: WrapPanel, в котором лежит кнопка «Закрыть» (modal-cancel)
            var footer = window.GetVisualDescendants().OfType<WrapPanel>()
                .First(p => p.Children.OfType<Button>().Any(b => b.Classes.Contains("modal-cancel")));
            var buttons = footer.Children.OfType<Button>().Where(b => b.IsVisible).ToList();
            buttons.Count.Should().BeGreaterThanOrEqualTo(5, tag);
            // запас на поля оболочки (2×16) и подвала (2×24): ряд с «Изменить» (её в тесте нет — нужен владелец) переносится, а не вылезает
            footer.MaxWidth.Should().BeLessThanOrEqualTo(window.Bounds.Width - 80, $"предел ширины ряда кнопок меньше внутренней ширины окна ({tag})");
            foreach (var b in buttons)
            {
                var box = new Rect(b.TranslatePoint(default, window)!.Value, b.Bounds.Size);
                box.Left.Should().BeGreaterThanOrEqualTo(0, $"«{UiDrive.LabelOf(b)}» не за левым краем ({tag})");
                box.Right.Should().BeLessThanOrEqualTo(window.Bounds.Width + 0.5, $"«{UiDrive.LabelOf(b)}» не за правым краем окна ({tag})");
                box.Bottom.Should().BeLessThanOrEqualTo(window.Bounds.Height + 0.5, $"«{UiDrive.LabelOf(b)}» не ниже окна ({tag})");
            }

            // таблица: «Наименование» (первый звёздный столбец) шире последнего столбца («Примечание»)
            var head = window.GetVisualDescendants().OfType<Grid>().First(g => g.ColumnDefinitions.Count >= 8 && g.ColumnDefinitions[0].Width.IsAbsolute && g.ColumnDefinitions[0].Width.Value == 4);
            var nameCol = head.ColumnDefinitions.First(c => c.Width.IsStar);
            var noteCol = head.ColumnDefinitions[^1];
            nameCol.ActualWidth.Should().BeGreaterThan(noteCol.ActualWidth, $"название получает оставшуюся ширину, примечание ужимается ({tag})");
            nameCol.ActualWidth.Should().BeGreaterThanOrEqualTo(150, $"название не обрезано до нескольких букв ({tag})");
        }
        finally
        {
            InvoiceDocumentWindow.AreaOverride = null;
            window.Close();
            UiShot.Pump();
        }
    }
}
