using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-24 (независимый аудит владельца №13, п. 9): снимки «Финансов» на 1024 показывали только «Сервер недоступен» — как выглядят плитки с ДАННЫМИ
/// на маленьком экране, не проверялось. Здесь «Финансы» с ответом сервера (выручка, возвраты, наличные/безнал, чеки, долг) на 1024×600, русский и кыргызский,
/// обычный и сенсорный вид: цифры на плитках, «Сервер недоступен» нет, подписи плиток не обрезаны, плитки не вылезают за окно, прокрутки вбок нет.
/// Снимки: %TEMP%\nurmarket-tests\ui-actual\finance-data-*-1024x600.png.
/// 2026-12-24 (независимый аудит владельца №14, О-3, Б-1, А-1): тест сверяет СУММЫ плиток (выручка, возвраты, наличные, безнал) с ответом сервера — плитка «Возвраты»
/// показывала «0,00 сом» при returns_total 1350, и тест этого не видел; список возвратов (pos/returns) подменён — и упавшим (запасное cards.returns_total), и с данными;
/// в сенсорном виде вкладки «Финансов» не ниже 44.</summary>
[Collection("UiScenarios")]
public sealed class FinanceDataSmallScreenUiTests : IDisposable
{
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly bool _savedIsOwner = AppMode.IsOwner;

    private const string Report = """
        {"cards":{"revenue":"128450.50","transactions":214,"credit_sales_total":"5200.00","returns_total":"1350.00","returns_count":3,"avg_check":"600.24"},
         "charts":{"payment_methods":[{"method":"cash","count":120,"total":"70210.50"},{"method":"card","count":70,"total":"40200.00"},{"method":"transfer","count":20,"total":"12840.00"},{"method":"debt","count":4,"total":"5200.00"}],
                   "sales_dynamics":[]}}
        """;

    public FinanceDataSmallScreenUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        WindowSingleton.ResetForTests();
    }

    public void Dispose()
    {
        SalesApiService.InvalidateReportCache();
        IsOwnerProp.SetValue(null, _savedIsOwner);
        TouchFit.ResetForTests();
        UiFake.Reset();
        WindowSingleton.ResetForTests();
    }

    public static IEnumerable<object[]> Cases()
    {
        foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz })
        foreach (var touch in new[] { false, true })
            yield return [lang, touch];
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task Finance_WithServerData_Fits1024x600(AppLanguage lang, bool touch)
    {
        // 2026-12-24 (аудит №14, Б-1): список возвратов не ответил — плитка берёт cards.returns_total, а не пустой журнал ПК
        await RunFinance(lang, touch, null, 1350m);
    }

    /// <summary>2026-12-24 (аудит №14, О-3): список возвратов сервера пришёл — плитка равна его сумме (без аннулированных), а не cards.returns_total.</summary>
    [AvaloniaFact]
    public async Task Finance_ReturnsList_SumOnTile()
    {
        await RunFinance(AppLanguage.Russian, false,
            """[{"id":"r1","sale":"s1","amount":"400.00"},{"id":"r2","sale":"s2","amount":"250.50"}]""", 650.50m);
    }

    private async Task RunFinance(AppLanguage lang, bool touch, string? returnsList, decimal expectedReturns)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        UiFake.Server.Json("POST", "/api/users/auth/login/", 200,
            "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Владелец\",\"role\":\"owner\",\"can_view_settings\":true}}");
        UiFake.Server.Json("GET", "/api/users/profile/", 200,
            "{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест Владелец\",\"role\":\"owner\",\"can_view_settings\":true,\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}");
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        SalesApiService.InvalidateReportCache();
        UiFake.Server.Json("GET", "/api/main/analytics/market/", 200, Report);
        UiFake.Server.Json("GET", "/api/main/pos/sales/", 200, """{"count":0,"next":null,"results":[]}""");
        if (returnsList is null)
            UiFake.Server.Error("GET", "/api/main/pos/returns/", 500);
        else
            UiFake.Server.Json("GET", "/api/main/pos/returns/", 200, returnsList);
        IsOwnerProp.SetValue(null, true);
        if (touch)
        {
            TouchFit.Register();
            TouchFit.OwnerForcedForTests = true;
        }

        var screen = new UiSize(1024, 600);
        var window = ScreenCatalog.Get("finance").Create();
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(window, screen);
            if (touch)
            {
                TouchFit.Walk(window);
                UiShot.Settle(4, 30);
            }
            var total = UiDrive.Find<TextBlock>(window, "TotalSalesText");
            var until = Environment.TickCount64 + 20000;
            while (string.IsNullOrWhiteSpace(total.Text) || total.Text == "—" || IsLoading(window))
            {
                if (Environment.TickCount64 > until)
                    break;
                await Task.Delay(30);
                UiShot.Settle(1);
            }
            UiShot.Settle(6, 30);
            var refunds = UiDrive.Find<TextBlock>(window, "TotalRefundsText");
            var refundsUntil = Environment.TickCount64 + 10000;
            while (refunds.Text != MoneyText.Som(expectedReturns) && Environment.TickCount64 < refundsUntil)
            {
                await Task.Delay(30);
                UiShot.Settle(1);
            }
            var tag = $"{(lang == AppLanguage.Kyrgyz ? "ky" : "ru")}{(touch ? "-touch" : "")}{(returnsList is null ? "" : "-returns")}";
            ServiceFormsFitUiTests.Save(window, $"finance-data-{tag}-1024x600.png");

            // 1. Данные пришли: выручка — цифры сервера, «Сервер недоступен» нет
            total.Text.Should().NotBeNullOrWhiteSpace($"{tag}: плитка выручки с данными");
            total.Text.Should().MatchRegex(@"\d", $"{tag}: в плитке выручки — сумма, а не прочерк");
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();
            texts.Should().NotContain(t => t.Contains("Сервер недоступен") || t.Contains("Сервер жеткиликсиз"), $"{tag}: снимок с данными, а не «сервер недоступен»");

            // 1а. 2026-12-24 (аудит №14, О-3, Б-1): суммы плиток — ровно ответ сервера (выручка, возвраты, наличные, безнал = карта + перевод)
            total.Text.Should().Be(MoneyText.Som(128450.50m), $"{tag}: выручка — cards.revenue");
            refunds.Text.Should().Be(MoneyText.Som(expectedReturns), $"{tag}: возвраты — сумма сервера, а не «0,00» по журналу ПК");
            UiDrive.Find<TextBlock>(window, "CashText").Text.Should().Be(MoneyText.Som(70210.50m), $"{tag}: наличные");
            UiDrive.Find<TextBlock>(window, "NonCashText").Text.Should().Be(MoneyText.Som(53040m), $"{tag}: безнал — карта и перевод, без долга");

            // 1б. 2026-12-24 (аудит №14, А-1): в сенсорном виде вкладки «Финансов» — цель для пальца не ниже 44
            var tabs = window.GetVisualDescendants().OfType<TabItem>().Where(t => t.IsEffectivelyVisible).ToList();
            tabs.Should().NotBeEmpty($"{tag}: вкладки «Финансов» видны");
            if (touch)
                tabs.Should().OnlyContain(t => t.Bounds.Height >= 43.5, $"{tag}: вкладки в сенсорном виде не ниже 44");

            // 2. Плитки в окне и подписи целиком
            var tiles = window.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("sec-kpi") && b.IsEffectivelyVisible).ToList();
            tiles.Should().HaveCountGreaterThanOrEqualTo(6, $"{tag}: шесть плиток «Финансов»");
            foreach (var tile in tiles)
            {
                var corner = tile.TranslatePoint(new Point(tile.Bounds.Width, 0), window)!.Value;
                corner.X.Should().BeLessThanOrEqualTo(window.Bounds.Width + 1, $"{tag}: плитка «{tile.Tag}» не вылезает за окно 1024");
                foreach (var tb in tile.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
                {
                    if (tb.FindAncestorOfType<Viewbox>() is not null)
                        continue; // число в Viewbox ужимается целиком, его не обрезает
                    NotTrimmed(tb, $"{tag}: плитка «{tile.Tag}», «{tb.Text}»");
                }
            }

            // 3. Прокрутки вбок нет
            foreach (var sv in window.GetVisualDescendants().OfType<ScrollViewer>().Where(s => s.IsEffectivelyVisible && s.FindAncestorOfType<DataGrid>() is null && s.FindAncestorOfType<TabControl>() is null))
                sv.Extent.Width.Should().BeLessThanOrEqualTo(sv.Viewport.Width + 2, $"{tag}: без горизонтальной прокрутки ({sv.Name})");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    private static bool IsLoading(Window window) => window.GetType().GetProperty("IsLoading")?.GetValue(window) is true;

    /// <summary>Текст не обрезан: перенос — все строки умещаются в высоту; без переноса — строка умещается в ширину (как WarehouseKpiTilesUiTests.NotTrimmed).</summary>
    private static void NotTrimmed(TextBlock tb, string what)
    {
        var typeface = new Typeface(tb.FontFamily ?? FontFamily.Default, tb.FontStyle, tb.FontWeight, tb.FontStretch);
        var wraps = tb.TextWrapping != TextWrapping.NoWrap;
        var ft = new FormattedText(tb.Text ?? "", CultureInfo.CurrentUICulture, tb.FlowDirection, typeface, tb.FontSize, null)
        { MaxTextWidth = wraps ? Math.Max(1, tb.Bounds.Width) : double.PositiveInfinity };
        if (wraps)
            ft.Height.Should().BeLessThanOrEqualTo(tb.Bounds.Height + 3, $"{what}: текст целиком (нужно {ft.Height:0.#}, есть {tb.Bounds.Height:0.#})");
        else
            ft.Width.Should().BeLessThanOrEqualTo(tb.Bounds.Width + 3, $"{what}: текст целиком по ширине (нужно {ft.Width:0.#}, есть {tb.Bounds.Width:0.#})");
    }
}
