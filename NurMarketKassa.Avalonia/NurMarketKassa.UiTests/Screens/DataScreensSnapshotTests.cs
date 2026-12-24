using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using NurMarketKassa.ViewModels.Main;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-07 (волна B, аудит 06.12 п. 5): эталоны экранов С ДАННЫМИ — раньше в эталонах была только пустая корзина и «Сервер недоступен» у владельца, самые важные состояния визуально не стерегутся.
/// (а) главное окно кассы с чеком на 14 строк; (б) сводка программы владельца с цифрами, графиком, способами оплаты и топом товаров (вымышленные данные, поддельный сервер UiFake).
/// Снимаются честно в заявленном размере (UiShot.Render exactSize) — 1366×768 и 1024×640; темы — светлая (ru) и сенсорная (ky). Имена эталонов: main-kassa-basket-… и owner-summary-…
/// Создать: test-safe.ps1 -Phase ui -Filter "FullyQualifiedName~DataScreensSnapshotTests" -UpdateSnapshots (только по этим именам).</summary>
[Collection("UiScenarios")]
public sealed class DataScreensSnapshotTests : IDisposable
{
    private static readonly System.Reflection.PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly bool _savedIsOwner = AppMode.IsOwner;
    private readonly string? _savedShift = PosApp.ActiveShiftId;

    // 2026-12-20: «сегодня» для снимков сводки закреплено (ServerClock.SetSkewForTests): дата в шапке и подписи дней недели графика иначе менялись каждый день, и эталон ky краснел.
    private static readonly DateTime SnapDay = new(2026, 12, 19);

    public DataScreensSnapshotTests()
    {
        TestHost.Ensure();
    }

    public void Dispose()
    {
        IsOwnerProp.SetValue(null, _savedIsOwner);
        SetShift(_savedShift);
        ServerClock.SetSkewForTests(null);
    }

    public static IEnumerable<object[]> Cases() =>
        from combo in new[] { (UiTheme.Light, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Kyrgyz) }
        from size in new[] { UiSize.Large, UiSize.Small }
        select new object[] { combo.Item1, combo.Item2, size.ToString() };

    /// <summary>2026-12-22 (аудит №2, адаптивность): касса — ещё и 1024×600 (целевой минимум: нетбук, моноблок 10"), ru и ky.</summary>
    public static IEnumerable<object[]> KassaCases() =>
        Cases().Concat(
            from combo in new[] { (UiTheme.Light, AppLanguage.Russian), (UiTheme.Touch, AppLanguage.Kyrgyz) }
            select new object[] { combo.Item1, combo.Item2, Compact600.ToString() });

    public static readonly UiSize Compact600 = new(1024, 600);

    private static void SetShift(string? id)
    {
        PosApp.ActiveShiftId = id;
        TestHost.Services.GetRequiredService<NurMarketKassa.Ui.Shared.IAppSession>().ActiveShiftId = id;
    }

    // ---------------------------------------------------------------- (а) касса с чеком на 14 строк

    private static readonly (string Name, string Price, string Qty, string Category)[] Goods =
    [
        ("Хлеб «Бородинский» нарезной", "45.00", "40", "Хлеб"), ("Молоко 3,2 % 1 л", "89.00", "24", "Молочные"), ("Кефир 1 % 0,9 л", "78.00", "18", "Молочные"),
        ("Кока-Кола 1 л", "95.00", "30", "Напитки"), ("Вода питьевая 5 л", "70.00", "32", "Напитки"), ("Сок яблочный 1 л", "110.00", "20", "Напитки"),
        ("Шоколад молочный", "135.50", "48", "Сладости"), ("Печенье овсяное 300 г", "86.00", "25", "Сладости"), ("Масло подсолнечное 1 л", "210.00", "17", "Бакалея"),
        ("Сахар 1 кг", "98.00", "150", "Бакалея"), ("Макароны спагетти 500 г", "64.00", "60", "Бакалея"), ("Чай чёрный 100 пакетиков", "310.00", "12", "Чай, кофе"),
        ("Яйца куриные 10 шт", "132.00", "28", "Яйца"), ("Стиральный порошок 3 кг", "1250.00", "6", "Бытовая химия"),
    ];

    private static string GoodsJson()
    {
        var items = Goods.Select((g, i) => new Dictionary<string, object?>
        {
            ["id"] = "ds-" + (i + 1), ["name"] = g.Name, ["barcode"] = (4710000000000 + i + 1).ToString(), ["price"] = g.Price, ["quantity"] = g.Qty,
            ["is_weight"] = false, ["category"] = g.Category,
        });
        return JsonSerializer.Serialize(new Dictionary<string, object?> { ["count"] = Goods.Length, ["next"] = null, ["previous"] = null, ["results"] = items });
    }

    [AvaloniaTheory]
    [MemberData(nameof(KassaCases))]
    public async Task MainKassa_WithFullBasket_MatchesBaseline(UiTheme theme, AppLanguage lang, string sizeText)
    {
        await TestHost.WarmAsync();
        var size = ScreenCatalog.ParseSize(sizeText)!.Value;
        UiShot.ResetPersistedStateForSnapshots();
        UiFake.Reset();
        UiFake.Server.Server.Reset();
        UiFake.Server.StubLogin();
        UiFake.Server.StubProfile();
        UiFake.Server.Json("GET", "/api/main/products/list/", 200, GoodsJson());
        UiFake.Server.StubCheckout();
        UiFake.Server.StubShiftOpen();
        await Task.Run(() => CatalogCacheService.SyncCatalogFullAsync());
        SetShift(Guid.NewGuid().ToString());
        TrainingMode.Exit();
        UiShot.Setup(theme, lang);
        var main = (MainWindow)ScreenCatalog.Get("main-kassa").Create();
        UiRobot.Reset(main);
        using var guard = UiRobot.Guard();
        try
        {
            using (var _ = UiShot.Render(main, size, exactSize: true)) { }
            main.Activate();
            UiShot.Settle(10, 40);
            var basket = ((MainWindowViewModel)main.DataContext!).Basket;
            // 14 разных товаров, у части — по 2–3 штуки (повторный скан того же кода)
            for (var i = 0; i < Goods.Length; i++)
            {
                var code = (4710000000000 + i + 1).ToString();
                basket.EnqueueBarcode(code);
                if (i % 4 == 1)
                    basket.EnqueueBarcode(code);
            }
            UiRobot.WaitFor(() => basket.Lines.Count >= Goods.Length, 15000).Should().BeTrue($"в чек добавлены все {Goods.Length} товаров (сейчас {basket.Lines.Count})");
            UiShot.Settle(50, 40); // 2026-12-07: подсветка новой строки гаснет за 0,7 с + 0,3 с перехода (BasketPanelView.FlashRow) — ждём по часам, иначе верхняя строка то жёлтая, то нет
            var name = $"main-kassa-basket-{UiShot.Slug(theme, lang, size)}";
            var problem = UiShot.Shoot(main, name, size);
            Assert.True(problem is null, $"{name}: {problem}");
            // 2026-12-22 (аудит №2): на 1024×600 — ещё и «ничего не налезает» (кнопки, поля и подписи окна кассы с полным чеком)
            if (size == Compact600)
            {
                // Буквы товара без фото (tbl-photo) лежат под прозрачной кнопкой строки каталога — это сама строка (клик по ней добавляет товар), не налезание.
                var monograms = OverlapProbe.Collect(main)
                    .Where(i => i.Control is TextBlock && i.Control.GetVisualAncestors().OfType<Border>().Any(b => b.Classes.Contains("tbl-photo")))
                    .Select(i => $"{i.Name} ({i.Rect.X:0},{i.Rect.Y:0} {i.Rect.Width:0}×{i.Rect.Height:0}) ⨯ Button")
                    .ToList();
                OverlapProbe.Find(main).Where(o => !monograms.Any(m => o.StartsWith(m, StringComparison.Ordinal)))
                    .Should().BeEmpty($"{name}: ничего не перекрывается");

                // 2026-12-23 (аудит №5 кассы, А-1): на 1024×600 невыбранные строки чека — в одну линию без кнопок (видно 7–8 строк), выбранная раскрывается в две линии с кнопками.
                var list = main.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "CartLinesList" && l.IsEffectivelyVisible);
                list.Classes.Should().Contain("compactrow", "чек уже 480 на низком экране");
                bool ControlsShown(ListBoxItem item) => item.GetVisualDescendants().OfType<Grid>().Any(g => g.Classes.Contains("line-controls") && g.IsEffectivelyVisible);
                var rows = list.GetVisualDescendants().OfType<ListBoxItem>().Where(i => i.IsEffectivelyVisible && i.Bounds.Height > 0).ToList();
                rows.Count.Should().BeGreaterThanOrEqualTo(7, "в одну линию на 1024×600 видно не меньше 7 строк чека");
                rows.Where(ControlsShown).Should().BeEmpty("у невыбранных строк кнопок нет");
                // 2026-12-24 (аудит кассы №13, Д-7): в строке в одну линию номер «#N.» не съедает ширину названия — его нет; у выбранной строки (две линии) — есть.
                string LineTitle(ListBoxItem item) => item.GetVisualDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("line-title")).Text ?? "";
                rows.Where(r => !r.IsSelected).Select(LineTitle).Should().NotContain(t => t.StartsWith("#", StringComparison.Ordinal), "в одну линию — название без номера");
                list.SelectedIndex = 0;
                UiShot.Settle(10, 40);
                var selected = list.GetVisualDescendants().OfType<ListBoxItem>().First(i => i.IsSelected);
                ControlsShown(selected).Should().BeTrue("выбранная строка — прежние две линии с кнопками");
                LineTitle(selected).Should().StartWith("#", "у выбранной строки номер остаётся");
                var selName = $"main-kassa-basket-selected-{UiShot.Slug(theme, lang, size)}";
                var selProblem = UiShot.Shoot(main, selName, size);
                Assert.True(selProblem is null, $"{selName}: {selProblem}");
                OverlapProbe.Find(main).Where(o => !monograms.Any(m => o.StartsWith(m, StringComparison.Ordinal)))
                    .Should().BeEmpty($"{selName}: ничего не перекрывается");
            }
            else if (size.Width >= 1366)
            {
                // 2026-12-23 (аудит №6, Н-6): на обычном экране строка чека прежняя — класса compactrow нет, кнопки у строк видны.
                var list = main.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "CartLinesList" && l.IsEffectivelyVisible);
                list.Classes.Should().NotContain("compactrow", $"{name}: чек на {sizeText} шире 480 — строка в одну линию не нужна");
                list.GetVisualDescendants().OfType<Grid>().Where(g => g.Classes.Contains("line-controls")).Any(g => g.IsEffectivelyVisible)
                    .Should().BeTrue($"{name}: кнопки строк чека видны как раньше");
            }
        }
        finally
        {
            try { ((MainWindowViewModel)main.DataContext!).Basket.ClearTrainingReceipt(); } catch { /* чек теста не оставляем */ }
            UiRobot.CloseAll();
            UiRobot.Main = null;
            main.Hide(); // закрытие окна кассы подвешивает хост Headless — прячем (как в KassaLookGalleryTests)
            UiShot.Pump();
            UiFake.Reset();
            await Task.Run(() => CatalogCacheService.SyncCatalogFullAsync());
        }
    }

    // ---------------------------------------------------------------- (б) сводка владельца с цифрами

    private static string SaleRow(string id, int number, string total, string item, int daysAgo, string method, string? client = null) =>
        "{\"id\":\"" + id + "\",\"number\":" + number + ",\"status\":\"paid\",\"return_status\":\"none\",\"total\":\"" + total + "\",\"payment_method\":\"" + method + "\""
        + ",\"created_at\":\"" + new DateTimeOffset(SnapDay.AddHours(11 + daysAgo % 4).AddDays(-daysAgo)).ToString("O") + "\",\"first_item_name\":\"" + item + "\",\"user_display\":\"Айбек\""
        + (client is null ? "" : ",\"client\":\"c-1\",\"client_name\":\"" + client + "\"") + "}";

    private static string ReportJson()
    {
        var inv = CultureInfo.InvariantCulture;
        var dynamics = Enumerable.Range(0, 7).Select(i => SnapDay.AddDays(i - 6))
            .Select((d, i) => "{\"date\":\"" + d.ToString("yyyy-MM-dd", inv) + "\",\"value\":" + new[] { 96400, 118250, 87300, 134900, 152600, 171800, 128450 }[i].ToString(inv) + "}");
        return "{\"cards\":{\"revenue\":128450.50,\"transactions\":96,\"avg_check\":1338.0,\"gross_profit\":29540.0,\"margin_percent\":23.0},"
            + "\"charts\":{\"sales_dynamics\":[" + string.Join(",", dynamics) + "],\"payment_methods\":["
            + "{\"method\":\"cash\",\"count\":61,\"total\":78120.0},{\"method\":\"card\",\"count\":29,\"total\":42310.5},{\"method\":\"transfer\",\"count\":6,\"total\":8020.0}]},"
            + "\"tables\":{\"top_products\":[{\"name\":\"Кока-Кола 1 л\",\"sold\":88,\"revenue\":8360.0},{\"name\":\"Хлеб «Бородинский»\",\"sold\":140,\"revenue\":6300.0},"
            + "{\"name\":\"Молоко 3,2 % 1 л\",\"sold\":64,\"revenue\":5696.0},{\"name\":\"Масло подсолнечное 1 л\",\"sold\":22,\"revenue\":4620.0},{\"name\":\"Сахар 1 кг\",\"sold\":41,\"revenue\":4018.0}]}}";
    }

    /// <summary>Заглушки сервера для «Сводки» владельца: вход, отчёт с цифрами (выручка 128 450), последние чеки.</summary>
    private static void StubOwnerSummary()
    {
        UiFake.Reset();
        UiFake.Server.Server.Reset();
        UiFake.Server.Json("POST", "/api/users/auth/login/", 200,
            "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест\",\"role\":\"owner\",\"can_view_settings\":true}}");
        UiFake.Server.Json("GET", "/api/users/profile/", 200,
            "{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест\",\"role\":\"owner\",\"can_view_settings\":true,\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}");
        UiFake.Server.Json("GET", "/api/main/analytics/market/", 200, ReportJson());
        var rows = new[]
        {
            SaleRow("s-1", 2101, "414.00", "Кока-Кола 1 л", 0, "cash"), SaleRow("s-2", 2102, "260.00", "Сыр Российский", 0, "card"),
            SaleRow("s-3", 2103, "1250.00", "Стиральный порошок 3 кг", 0, "cash", "Азамат Усупов"), SaleRow("s-4", 2104, "135.50", "Шоколад молочный", 0, "cash"),
            SaleRow("s-5", 2105, "98.00", "Сахар 1 кг", 0, "cash"), SaleRow("s-6", 2106, "1280.00", "Курица охлаждённая", 0, "card"),
        };
        UiFake.Server.Json("GET", "/api/main/pos/sales/", 200, "{\"count\":6,\"next\":null,\"previous\":null,\"results\":[" + string.Join(",", rows) + "]}");
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task OwnerSummary_WithNumbers_MatchesBaseline(UiTheme theme, AppLanguage lang, string sizeText)
    {
        await TestHost.WarmAsync();
        var size = ScreenCatalog.ParseSize(sizeText)!.Value;
        UiShot.ResetPersistedStateForSnapshots();
        ServerClock.SetSkewForTests(SnapDay.AddHours(12) - DateTime.Now);
        StubOwnerSummary();
        IsOwnerProp.SetValue(null, true);
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        UiShot.Setup(theme, lang);
        var shell = new OwnerShellWindow();
        try
        {
            using (var _ = UiShot.Render(shell, size, exactSize: true)) { }
            // цифры приходят из заглушки сервера после открытия окна: ждём, пока выручка не станет числом
            var shown = UiRobot.WaitFor(() => UiDrive.AllText(shell).Contains("128", StringComparison.Ordinal) && UiDrive.AllText(shell).Contains("Кока", StringComparison.Ordinal), 15000);
            UiShot.Settle(10, 40);
            shown.Should().BeTrue("сводка показала цифры заглушки (выручка 128 450, топ товаров); видно: " + UiDrive.AllText(shell)[..Math.Min(400, UiDrive.AllText(shell).Length)]);
            var name = $"owner-summary-{UiShot.Slug(theme, lang, size)}";
            var problem = UiShot.Shoot(shell, name, size);
            Assert.True(problem is null, $"{name}: {problem}");
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
            UiFake.Reset();
        }
    }
    /// <summary>2026-12-10 (аудит 10.12, дизайн): на ky 1024×640 в сенсорном виде «Түшүм (карызсыз) 128 450…» обрезалось многоточием — число выручки должно показываться целиком (шрифт уменьшается, а не урезается).</summary>
    [AvaloniaTheory]
    [InlineData(UiTheme.Touch, AppLanguage.Kyrgyz, "1024x640")]
    [InlineData(UiTheme.Touch, AppLanguage.Kyrgyz, "1366x768")]
    [InlineData(UiTheme.Light, AppLanguage.Russian, "1024x640")]
    public async Task OwnerSummary_KpiNumbers_AreNotTrimmed(UiTheme theme, AppLanguage lang, string sizeText)
    {
        await TestHost.WarmAsync();
        var size = ScreenCatalog.ParseSize(sizeText)!.Value;
        UiShot.ResetPersistedStateForSnapshots();
        StubOwnerSummary();
        IsOwnerProp.SetValue(null, true);
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        UiShot.Setup(theme, lang);
        var shell = new OwnerShellWindow();
        try
        {
            using (var _ = UiShot.Render(shell, size, exactSize: true)) { }
            UiRobot.WaitFor(() => UiDrive.AllText(shell).Contains("128", StringComparison.Ordinal) && UiDrive.AllText(shell).Contains("Кока", StringComparison.Ordinal), 15000).Should().BeTrue();
            UiShot.Settle(10, 40);
            foreach (var name in new[] { "RevenueValue", "ChecksValue", "AvgValue", "ProfitValue" })
            {
                var value = shell.FindControl<TextBlock>(name)!;
                value.TextLayout.TextLines.Should().NotContain(l => l.HasCollapsed, $"{name} ({theme}/{lang}/{sizeText}) показан целиком, без многоточия");
            }
        }
        finally
        {
            shell.Close();
            UiShot.Pump();
            UiFake.Reset();
        }
    }
}
