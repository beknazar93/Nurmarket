using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-05 (живая проверка на NBS): выручка сервера с погашенным в тот же день долгом (228,20) подписана не так, как «Выручка (без долга)» смены (198,20),
/// — в «Сводке», «Продажах», «Финансах» и «Итоге дня»; суммы не меняются. Путь к «Удалено из чека» назван для обоих видов меню.
/// Снимки: %TEMP%\nurmarket-tests\ui-actual\new1205-repaid-*.png.</summary>
[Collection("UiScenarios")]
public sealed class DebtRepaidCaptionUiTests : IDisposable
{
    private const string Repaid = """
        {"cards":{"revenue":"228.20","transactions":5,"credit_sales_total":"30.00"},
         "charts":{"payment_methods":[{"method":"cash","count":3,"total":"113.20"},{"method":"transfer","count":1,"total":"85.00"},{"method":"debt","count":1,"total":"30.00"}]}}
        """;
    private const string Caption = "Выручка (с погашенными долгами)";

    public DebtRepaidCaptionUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        WindowSingleton.ResetForTests();
    }

    public void Dispose()
    {
        SalesApiService.InvalidateReportCache();
        UiFake.Reset();
        WindowSingleton.ResetForTests();
    }

    private static async Task PrepareAsync(AppLanguage language = AppLanguage.Russian)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, language);
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        SalesApiService.InvalidateReportCache();
        UiFake.Server.Json("GET", "/api/main/analytics/market/", 200, Repaid);
        UiFake.Server.Json("GET", "/api/main/pos/sales/", 200, """{"count":0,"next":null,"results":[]}""");
    }

    private static async Task UntilAsync(Func<bool> done, string because)
    {
        var until = Environment.TickCount64 + 20000;
        while (!done() && Environment.TickCount64 < until)
        {
            await Task.Delay(30);
            UiShot.Settle(1);
        }
        done().Should().BeTrue(because);
        UiShot.Settle(4);
    }

    private static List<string> Texts(Window window) => window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();

    [AvaloniaTheory]
    [InlineData("owner-shell", "RevenueLabel", "RevenueNote")]
    [InlineData("sales", "RevenueLabel", "RevenueNoteText")]
    [InlineData("finance", "FinRevenueLabel", "FinRevenueNote")]
    public async Task Revenue_with_repaid_debt_is_captioned_honestly(string screen, string labelName, string noteName)
    {
        await PrepareAsync();
        var window = ScreenCatalog.Get(screen).Create();
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(window, new UiSize(1366, 768));
            await UntilAsync(() => window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Name == noteName && t.IsEffectivelyVisible),
                $"{screen}: приписка о погашенном долге показана");
            ServiceFormsFitUiTests.Save(window, $"new1205-repaid-{screen}.png");
            var note = UiDrive.Find<TextBlock>(window, noteName);
            note.Text.Should().Contain("погашенный долг").And.Contain(MoneyText.Som(30m));
            UiDrive.Find<TextBlock>(window, labelName).Text.Should().Be(Caption);
            var corner = note.TranslatePoint(new Point(note.Bounds.Width, note.Bounds.Height), window)!.Value;
            corner.X.Should().BeLessThanOrEqualTo(window.Bounds.Width + 1);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task DaySummary_names_repaid_debt_inside_revenue()
    {
        await PrepareAsync();
        var kassa = new Window();
        kassa.Show();
        try
        {
            var dialog = new DaySummaryDialog();
            dialog.Show(kassa);
            await UntilAsync(() => dialog.Loading.IsCompleted, "«Итог дня» загрузился");
            ServiceFormsFitUiTests.Save(dialog, "new1205-repaid-day-summary.png");
            Texts(dialog).Should().Contain(Caption).And.Contain(t => t.Contains("погашенный долг") && t.Contains(MoneyText.Som(30m)));
            UiDrive.Find<TextBlock>(dialog, "DayRevenue").Text.Should().Be(MoneyText.Som(228.20m), "формулы не менялись");
            dialog.Close();
        }
        finally
        {
            kassa.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian, "☰ → Работа", "☰ → Система")]
    [InlineData(AppLanguage.Kyrgyz, "☰ → Иш", "☰ → Система")]
    [InlineData(AppLanguage.English, "☰ → Work", "☰ → System")]
    [InlineData(AppLanguage.Turkish, "☰ → İş", "☰ → Sistem")]
    [InlineData(AppLanguage.Uzbek, "☰ → Ish", "☰ → Tizim")]
    public async Task Removal_control_text_names_menu_group_for_both_menu_views(AppLanguage language, string newMenu, string oldMenu)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, language);
        var sections = AppMode.OwnerSectionsInKassa;
        AppMode.OwnerSectionsInKassa = true; // «Доп. функции» не показываются — путь по группе меню
        var window = new Window();
        try
        {
            var view = new OperationsSettingsView();
            view.LoadBankQrSettings();
            window.Content = view;
            window.Show();
            UiShot.Settle(3);
            view.FindControl<TextBlock>("CartRemovalDesc")!.Text.Should().Contain(newMenu).And.Contain(oldMenu);
        }
        finally
        {
            AppMode.OwnerSectionsInKassa = sections;
            window.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-05: сервера нет — «Продажи» и «Финансы» считают по проданным строкам самой кассы, где долг не отделить: плитки подписаны «с долгом», а не «без долга».</summary>
    [AvaloniaTheory]
    [InlineData("sales", "RevenueLabel", "ReceiptsLabel")]
    [InlineData("finance", "FinRevenueLabel", "FinReceiptsLabel")]
    public async Task Revenue_from_tills_own_history_is_not_captioned_without_debt(string screen, string revenueName, string receiptsName)
    {
        await PrepareAsync();
        UiFake.Server.Json("GET", "/api/main/analytics/market/", 200, "{}");
        var saleId = "caption-" + Guid.NewGuid().ToString("N")[..8];
        SoldLineItemsStore.AppendSale([("p-debt-caption", "Сахар", 2d, 50d, DateTime.UtcNow)], saleId);
        var window = ScreenCatalog.Get(screen).Create();
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(window, new UiSize(1366, 768));
            await UntilAsync(() => !IsLoading(window), "первая загрузка окна закончилась");
            // 2026-12-23: у «Финансов» чтение истории ушло в фон (аудит №7, п. 10) — метод стал LoadFromLocalHistoryAsync, ждём его задачу
            var load = window.GetType().GetMethod("LoadFromLocalHistory", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? window.GetType().GetMethod("LoadFromLocalHistoryAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
            if (load.Invoke(window, [DateTime.Today, DateTime.Today, CancellationToken.None]) is Task pending)
                await pending;
            UiShot.Settle(4);
            window.FindControl<TextBlock>(revenueName)!.Text.Should().Be("Выручка (с долгом)");
            window.FindControl<TextBlock>(receiptsName)!.Text.Should().Be("Чеки (с долгом)");
            if (screen == "finance")
                window.FindControl<TextBlock>("DailyRevenueNote")!.Text.Should().Be("вместе с продажами в долг");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            SoldLineItemsStore.RemoveSales([saleId]); // 2026-12-05: своя продажа следующим сценариям не остаётся
        }
    }

    private static bool IsLoading(Window window) => window.GetType().GetProperty("IsLoading")!.GetValue(window) is true;
}
