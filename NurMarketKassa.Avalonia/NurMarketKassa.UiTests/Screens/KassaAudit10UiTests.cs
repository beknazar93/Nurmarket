using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-24 (независимый аудит кассы №10, У1/А1/Д1): «Некорректные чеки» на 1024×600 — кнопки строк не ниже 44 px, строка не вылезает за окно
/// (одно главное действие и «⋯»); плашка итога оплаты в тёмной теме отличается от светлой (цвет из словаря темы).</summary>
[Collection("UiScenarios")]
public sealed class KassaAudit10UiTests : IDisposable
{
    private readonly List<string> _ids = new();

    public KassaAudit10UiTests() => TestHost.Ensure();

    public void Dispose()
    {
        try { OfflineDatabase.RemoveIds(_ids); }
        catch (Exception) { /* антивирус */ }
    }

    public static IEnumerable<object[]> Languages() => UiShot.Languages.Select(l => new object[] { l });

    [AvaloniaTheory]
    [MemberData(nameof(Languages))]
    public async Task IrregularReceipts_1024x600_TouchButtons_NoOverflow(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var entry = new OfflineSaleEntry
        {
            PaymentMethod = "cash", CashReceived = "30", ShiftId = Guid.NewGuid().ToString(), Status = OfflineSaleEntry.Failed, ReviewNeeded = true,
            OutcomeUnknown = true, QuickCheckoutAttempted = true, // у строки 4 действия: отправить, показать, «проведён на сервере», закрыть
            CartJson = "{\"items\":[{\"product_id\":\"irr-10\",\"title\":\"Товар\",\"quantity\":1,\"price\":30}]}", LastError = "тест",
        };
        OfflineDatabase.Append(entry);
        _ids.Add(entry.Id);
        var window = new IrregularReceiptsWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1024, 560));
            UiShot.Settle(10, 30);
            var grid = window.GetVisualDescendants().OfType<DataGrid>().First(g => g.Name == "ReceiptsGrid");
            var rowButtons = grid.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && b.FindAncestorOfType<DataGridRow>() is not null).ToList();
            rowButtons.Should().NotBeEmpty();
            rowButtons.Should().HaveCountLessThanOrEqualTo(2, "в строке одно главное действие и «⋯»");
            foreach (var b in rowButtons)
            {
                b.Bounds.Height.Should().BeGreaterThanOrEqualTo(44, $"кнопка «{UiDrive.LabelOf(b)}» — цель для пальца");
                var right = b.TranslatePoint(new Point(b.Bounds.Width, 0), window)!.Value.X;
                right.Should().BeLessThanOrEqualTo(window.Bounds.Width + 0.5, $"кнопка «{UiDrive.LabelOf(b)}» не вылезает за окно 1024 px");
            }
            var more = rowButtons.Single(b => (b.Content as string) == "⋯");
            ((ToolTip.GetTip(more) as string) ?? "").Split('\n').Should().HaveCountGreaterThanOrEqualTo(3, "остальные действия — в меню «⋯»");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void PaySummary_DarkTheme_ColorFromThemeDictionary()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var app = Application.Current!;
        app.TryFindResource("PaySummaryBackground", ThemeVariant.Light, out var light).Should().BeTrue();
        app.TryFindResource("PaySummaryBackground", ThemeVariant.Dark, out var dark).Should().BeTrue();
        app.TryFindResource("BrushDialogPanel", ThemeVariant.Dark, out var darkPanel).Should().BeTrue();
        ((ISolidColorBrush)dark!).Color.Should().NotBe(((ISolidColorBrush)light!).Color, "в тёмной теме плашка итога своя (была #191919 во всех темах)");
        ((ISolidColorBrush)dark!).Color.Should().NotBe(((ISolidColorBrush)darkPanel!).Color, "и не сливается с окном");
        app.TryFindResource("CartLossBadgeBackground", ThemeVariant.Dark, out var loss).Should().BeTrue("плашка «убыток» — тоже из словаря темы");
        loss.Should().BeAssignableTo<ISolidColorBrush>();
    }
}
