using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-07 (ревью денег): в «Некорректных чеках» у чека с неизвестным исходом (и у отклонённого со следами отправки) есть кнопка «Проведён на сервере» — отдельное действие без снятия баллов
/// (в отличие от «Закрыть без отправки»). У чистого отказа сервера её нет, у неизвестного в статусе написано «Исход неизвестен».</summary>
[Collection("UiScenarios")]
public sealed class IrregularMarkPostedUiTests : IDisposable
{
    private readonly List<string> _ids = new();

    public IrregularMarkPostedUiTests() => TestHost.Ensure();

    public void Dispose()
    {
        try { OfflineDatabase.RemoveIds(_ids); }
        catch (Exception) { /* антивирус */ }
    }

    private OfflineSaleEntry Add(Action<OfflineSaleEntry> tweak)
    {
        var entry = new OfflineSaleEntry
        {
            PaymentMethod = "cash", CashReceived = "30", ShiftId = Guid.NewGuid().ToString(), Status = OfflineSaleEntry.Failed, ReviewNeeded = true,
            CartJson = "{\"items\":[{\"product_id\":\"irr-1\",\"title\":\"Товар\",\"quantity\":1,\"price\":30}]}", LastError = "тест",
        };
        tweak(entry);
        OfflineDatabase.Append(entry);
        _ids.Add(entry.Id);
        return entry;
    }

    /// <summary>Кнопки строк и пункты меню «⋯» (подсказка кнопки «⋯» — список её пунктов).</summary>
    private static List<string> ActionLabels(Window window) =>
        window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)
            .SelectMany(b => new[] { UiDrive.LabelOf(b) ?? "" }.Concat((ToolTip.GetTip(b) as string ?? "").Split('\n')))
            .ToList();

    [AvaloniaFact]
    public async Task MarkPostedButton_IsShownOnlyForUnknownOrSendMarkedReceipts()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Add(e => { e.OutcomeUnknown = true; e.QuickCheckoutAttempted = true; });
        var window = new IrregularReceiptsWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiShot.Settle(10, 30);
            var labels = ActionLabels(window); // 2026-12-24 (аудит №10): редкие действия строки теперь в меню «⋯» — их названия в подсказке кнопки
            labels.Should().Contain("Проведён на сервере", "у чека с неизвестным исходом есть отдельное действие");
            labels.Should().Contain("Закрыть без отправки");
            UiDrive.AllText(window).Should().Contain("Исход неизвестен");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }

        // чистый отказ сервера: «Проведён на сервере» не предлагается
        OfflineDatabase.RemoveIds(_ids);
        _ids.Clear();
        Add(e => e.LastError = "400 нет такого товара");
        var plain = new IrregularReceiptsWindow();
        try
        {
            using var _ = UiShot.Render(plain, new UiSize(1366, 768));
            UiShot.Settle(10, 30);
            ActionLabels(plain).Should().NotContain("Проведён на сервере");
        }
        finally
        {
            plain.Close();
            UiShot.Pump();
        }
    }
}
