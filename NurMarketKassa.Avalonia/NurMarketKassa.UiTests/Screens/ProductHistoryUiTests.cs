using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-05 («История товара»): окно из карточки товара и меню «⋯» склада — журнал «было → стало», права на закупку, нет связи, догрузка страницами,
/// раскладка на 1920×1080, 1366×768, 1024×768 и сенсоре. Сервер — подставной (в памяти).</summary>
[Collection("UiScenarios")]
public sealed class ProductHistoryUiTests
{
    public ProductHistoryUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
    }

    private sealed class FakeSource : IProductHistorySource
    {
        public readonly List<string> Calls = [];
        public Exception? Fail;
        public int Pages = 1;

        public Task<ProductHistoryPage<ProductChange>> ChangesAsync(string productId, int page, CancellationToken ct)
        {
            Calls.Add($"changes {page}");
            if (Fail is not null)
                throw Fail;
            var json = page == 1
                ? """
                  {"count":COUNT,"results":[
                    {"id":"c1","at":"2026-12-01T10:15:00+06:00","op":"update","user_name":"Айгуль Токтогулова","source_label":"Сайт NurCRM","ip":"10.0.0.7",
                     "changes":{"purchase_price":["40.0000","45.5000"],"price":["55.00","60.00"],"name":["Молоко пастеризованное «Весёлый молочник» 3,2 %","Молоко пастеризованное «Весёлый молочник» 3,2 % в плёнке, 1 литр"],"category_id":["k1","k2"]}},
                    {"id":"c2","at":"2026-11-30T09:00:00+06:00","op":"update","user_name":"Админ","source_label":"Касса NurMarket 1.18.3","changes":{"purchase_price":["39","40"],"markup_percent":["10","12.50"]}},
                    {"id":"c3","at":"2026-11-21T09:00:00+06:00","op":"create","user_name":"Админ","source_label":"Загрузка файла",
                     "changes":{"name":"Молоко","price":"55.00","purchase_price":"39.0000","barcode":"4600000000001","unit":"шт","article":"ML-1","plu":"15","description":"Свежее","country":"Кыргызстан","minimum_quantity":"5"}}
                  ]}
                  """.Replace("COUNT", Pages > 1 ? "4" : "3")
                : """{"count":4,"results":[{"id":"c4","at":"2026-11-21T08:00:00+06:00","op":"barcode_insert","user_name":"Склад","source_label":"Мобильное приложение","changes":{"barcode":"4609999999999"}}]}""";
            return Task.FromResult(ProductHistoryApi.ParseChanges(JsonDocument.Parse(json).RootElement.Clone()));
        }

        public readonly List<DateTime?> Periods = [];
        public readonly List<ProductMovementGroup> Groups = [];
        public bool Filters; // сервер отбирает по виду
        public bool RejectFilter; // сервер отвечает 400 на параметр отбора
        public bool HasMonthly; // у сервера есть сводка по месяцам

        public Task<IReadOnlyList<ProductMonthSales>?> MonthlyAsync(string productId, int months, CancellationToken ct)
        {
            Calls.Add($"monthly {months}");
            if (Fail is not null)
                throw Fail;
            if (!HasMonthly)
                throw new ApiException("not found", 404);
            var start = ProductHistoryText.SalesFrom(DateTime.Today);
            IReadOnlyList<ProductMonthSales> list = Enumerable.Range(0, months).Select(i => start.AddMonths(i))
                .Select((m, i) => new ProductMonthSales(m.Year, m.Month, 1200 + i, 3, true, true, 172000.5 + i, 180, 1500, 99887.25)).ToList();
            return Task.FromResult<IReadOnlyList<ProductMonthSales>?>(list);
        }

        private static ProductMovement Op(DateTime at, string type, double? qty, double? price = null, string doc = "", string reason = "", string label = "") =>
            new(new DateTimeOffset(at), type, qty, price, doc, "Айгуль Токтогулова", "Центральный", null, null, reason, false, label, "", "");

        public Task<ProductHistoryPage<ProductMovement>> MovementsAsync(string productId, int page, int pageSize, DateTime? from, ProductMovementGroup group, CancellationToken ct)
        {
            Calls.Add($"movements {page}");
            Periods.Add(from);
            Groups.Add(group);
            if (Fail is not null)
                throw Fail;
            if (RejectFilter && group != ProductMovementGroup.All)
                throw new ApiException("bad filter", 400);
            var today = DateTime.Today.AddMinutes(1);
            var month = new DateTime(today.Year, today.Month, 1).AddHours(12);
            if (pageSize == 200) // график: по продаже в каждом из 12 месяцев и возврат в текущем
            {
                var year = Enumerable.Range(0, 12).Select(i => Op(i == 0 ? today : month.AddMonths(-i), "sale", -(1200 - i * 90), 60)).ToList();
                year.Insert(1, Op(today, "return", 3, 60));
                return Task.FromResult(new ProductHistoryPage<ProductMovement>(year, year.Count, year.Count, false));
            }
            List<ProductMovement> rows = page == 1
                ?
                [
                    Op(today, "sale", -2, 60, "2204"),
                    Op(today.AddDays(-1), "receipt", 12, 45.5, "ПР-2026-000123", "ОсОО «Поставка молочной продукции», оплата в долг", "Накладная поставщика"),
                    Op(today.AddDays(-2), "manual_edit", -1),
                ]
                : [Op(today.AddDays(-40), "write_off", -1, null, "СП-4", "Истёк срок годности")];
            if (Filters && group != ProductMovementGroup.All)
            {
                var found = new List<ProductMovement> { Op(today.AddDays(-40), "write_off", -1, null, "СП-4", "Истёк срок годности") };
                return Task.FromResult(new ProductHistoryPage<ProductMovement>(found, 1, 1, false));
            }

            return Task.FromResult(new ProductHistoryPage<ProductMovement>(rows, rows.Count, 4, false));
        }

        public Task<IReadOnlyDictionary<string, string>> NamesAsync(ProductHistoryRef kind, CancellationToken ct)
        {
            Calls.Add($"names {kind}");
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { ["k1"] = "Молочные", ["k2"] = "Молоко и сливки" });
        }
    }

    private static ProductHistoryWindow Create(FakeSource? source, bool money, Func<string?>? unavailable = null) =>
        new("p1", "Молоко пастеризованное «Весёлый молочник» 3,2 % в плёнке, 1 литр", "шт", money, source, unavailable);

    private static async Task Ready(ProductHistoryWindow w)
    {
        await w.Pending;
        UiShot.Settle(4);
    }

    [AvaloniaFact]
    public async Task Owner_SeesPurchaseHistory_CashierDoesNot()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        foreach (var money in new[] { true, false })
        {
            var source = new FakeSource();
            var window = Create(source, money);
            try
            {
                ServiceFormsFitUiTests.ShowLikeInApp(window, new UiSize(1366, 768));
                await Ready(window);
                var text = UiDrive.AllText(window);

                text.Should().Contain("Цена продажи: 55,00 сом → 60,00 сом").And.Contain("Категория: Молочные → Молоко и сливки").And.Contain("Айгуль Токтогулова · откуда: Сайт NurCRM");
                if (money)
                    text.Should().Contain("Цена закупки: 40,00 сом → 45,50 сом").And.Contain("Наценка: 10 % → 12,5 %").And.Contain("IP 10.0.0.7");
                else
                    text.ToLowerInvariant().Should().NotContain("закуп").And.NotContain("наценк").And.NotContain("45,50").And.NotContain("39,00").And.NotContain("30.11.2026", "правка одной закупки кассиру не показывается")
                        .And.NotContain("10.0.0.7");
                text.Should().NotContain("purchase_price").And.NotContain("barcode_insert");
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
    }

    [AvaloniaFact]
    public async Task Offline_ShowsMessage_RetryLoads_ThenNextPage()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var source = new FakeSource { Pages = 2 };
        var offline = true;
        var window = Create(source, true, () => offline ? ProductHistoryWindow.OfflineText() : null);
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(window, new UiSize(1366, 768));
            await Ready(window);
            UiDrive.AllText(window).Should().Contain("Нет связи с сервером");
            source.Calls.Should().BeEmpty("без связи сервер не спрашиваем");

            offline = false;
            source.Fail = new HttpRequestException("boom");
            UiDrive.Click(window, UiDrive.Find<Button>(window, "HistoryRetry"));
            await Ready(window);
            UiDrive.AllText(window).Should().Contain("Сервер NurCRM недоступен").And.NotContain("boom");

            source.Fail = null;
            UiDrive.Click(window, UiDrive.Find<Button>(window, "HistoryRetry"));
            await Ready(window);
            UiDrive.AllText(window).Should().Contain("Молоко и сливки").And.NotContain("4609999999999");

            var more = UiDrive.Find<Button>(window, "HistoryMore");
            more.IsVisible.Should().BeTrue();
            more.BringIntoView();
            UiShot.Settle(3);
            UiDrive.Click(window, more);
            await Ready(window);
            UiDrive.AllText(window).Should().Contain("Добавлен штрихкод").And.Contain("4609999999999").And.Contain("Молоко и сливки", "первая страница остаётся");
            source.Calls.Where(c => c.StartsWith("changes")).Should().Equal("changes 1", "changes 1", "changes 2");
            more.IsVisible.Should().BeFalse();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task WarehouseMenu_And_Card_OpenHistory()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var product = new CatalogProductTileVm("p1", "Хлеб", "40.00 сом", false) { Unit = "шт" };
        var warehouse = TestHost.Services.GetRequiredService<WarehouseWindow>();
        var card = new ProductEditDialog(null!, product);
        try
        {
            using var _ = UiShot.Render(warehouse, new UiSize(1366, 768));
            warehouse.BuildRowMenu(product).Items.OfType<MenuItem>().Select(i => Avalonia.Automation.AutomationProperties.GetName(i) ?? "").Should().Contain(ProductHistoryWindow.ButtonText);

            card.StartOnReceiptsTab = true;
            ServiceFormsFitUiTests.ShowLikeInApp(card, new UiSize(1366, 768));
            UiShot.Settle(6);
            var button = UiDrive.Find<Button>(card, "ProductHistoryButton");
            button.IsEffectivelyVisible.Should().BeTrue();
            button.Bounds.Height.Should().BeGreaterThanOrEqualTo(44);
            OverlapProbe.Find(card).Should().BeEmpty();
        }
        finally
        {
            card.Close();
            warehouse.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Movements_Filter_Period_And_Rights()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        foreach (var money in new[] { true, false })
        {
            var source = new FakeSource();
            var window = Create(source, money);
            try
            {
                ServiceFormsFitUiTests.ShowLikeInApp(window, new UiSize(1366, 768));
                await Ready(window);
                source.Calls.Should().NotContain(c => c.StartsWith("movements"), "движение грузится только при открытии вкладки");

                UiDrive.Click(window, UiDrive.Find<Button>(window, "HistoryTabMovements"));
                await Ready(window);
                var text = UiDrive.AllText(window);
                text.Should().Contain("Продажа № 2204").And.Contain("Цена: 60,00 сом").And.Contain("Приёмка от поставщика").And.Contain("+12 шт").And.Contain("Загружено операций: 3 из 4.");
                if (money)
                    text.Should().Contain("Цена в документе: 45,50 сом").And.Contain("ОсОО «Поставка");
                else
                    text.Should().NotContain("45,50").And.NotContain("ОсОО").And.NotContain("Накладная");
                text.Should().NotContain("manual_edit").And.NotContain("write_off");

                // Отбор «Списания»: на первой странице их нет — окно само берёт следующую.
                UiDrive.Find<ComboBox>(window, "HistoryType").SelectedIndex = (int)ProductMovementGroup.WriteOff;
                await Ready(window);
                text = UiDrive.AllText(window);
                text.Should().Contain("Списание № СП-4").And.Contain("Причина: Истёк срок годности").And.NotContain("Продажа № 2204");
                // Параметр отбора этот сервер пропускает — окно отбирает само, как раньше.
                source.Calls.Where(c => c.StartsWith("movements")).Should().Equal("movements 1", "movements 1", "movements 2");
                source.Groups.Should().Equal(ProductMovementGroup.All, ProductMovementGroup.WriteOff, ProductMovementGroup.WriteOff);

                UiDrive.Click(window, UiDrive.Find<Button>(window, "HistoryPeriodWeek"));
                await Ready(window);
                source.Periods[^1].Should().Be(DateTime.Today.AddDays(-6));
                source.Periods[0].Should().BeNull("по умолчанию — всё время");
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Movements_ServerFilter_OrFallbackOn400(bool reject)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var source = new FakeSource { Filters = !reject, RejectFilter = reject };
        var window = Create(source, true);
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(window, new UiSize(1366, 768));
            await Ready(window);
            window.ShowTab(ProductHistoryWindow.HistoryTab.Movements);
            await Ready(window);

            UiDrive.Find<ComboBox>(window, "HistoryType").SelectedIndex = (int)ProductMovementGroup.WriteOff;
            await Ready(window);
            var text = UiDrive.AllText(window);
            text.Should().Contain("Списание № СП-4").And.Contain("Цена в документе: —").And.NotContain("Продажа № 2204").And.NotContain("Отбор по виду");
            if (reject)
                source.Groups.Should().Equal(ProductMovementGroup.All, ProductMovementGroup.WriteOff, ProductMovementGroup.All, ProductMovementGroup.All);
            else
            {
                source.Groups.Should().Equal(ProductMovementGroup.All, ProductMovementGroup.WriteOff);
                text.Should().Contain("Загружено операций: 1 из 1.");
            }

            UiDrive.Find<ComboBox>(window, "HistoryType").SelectedIndex = (int)ProductMovementGroup.All;
            await Ready(window);
            UiDrive.AllText(window).Should().Contain("Продажа № 2204");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Sales_FromServerSummary_OneRequest_RightsKept()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        foreach (var money in new[] { true, false })
        {
            var source = new FakeSource { HasMonthly = true };
            var window = Create(source, money);
            try
            {
                ServiceFormsFitUiTests.ShowLikeInApp(window, new UiSize(1366, 768));
                await Ready(window);
                window.ShowTab(ProductHistoryWindow.HistoryTab.Sales);
                await Ready(window);
                var text = UiDrive.AllText(window);

                source.Calls.Where(c => !c.StartsWith("changes") && !c.StartsWith("names")).Should().Equal("monthly 12");
                text.Should().Contain("За 12 месяцев:").And.Contain("продано 1211 шт (172").And.Contain("посчитаны сервером");
                if (money)
                    text.Should().Contain("приход 1500 шт (99").And.NotContain("(—)");
                else
                    text.Should().Contain("приход 1500 шт (—)").And.NotContain("887,25");
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
    }

    [AvaloniaFact]
    public async Task Sales_ByMonth_Chart_And_Offline()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var source = new FakeSource();
        var offline = true;
        var window = Create(source, false, () => offline ? ProductHistoryWindow.OfflineText() : null);
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(window, new UiSize(1366, 768));
            await Ready(window);
            window.ShowTab(ProductHistoryWindow.HistoryTab.Sales);
            await Ready(window);
            UiDrive.AllText(window).Should().Contain("Нет связи с сервером");
            source.Calls.Should().BeEmpty();

            offline = false;
            UiDrive.Click(window, UiDrive.Find<Button>(window, "SalesRetry"));
            await Ready(window);
            var text = UiDrive.AllText(window);
            text.Should().Contain("Продано по месяцам, шт").And.Contain("продано 1200 шт · возвраты 3 шт").And.Contain("За 12 месяцев:").And.NotContain("не загружено");
            window.GetVisualDescendants().OfType<Grid>().Should().Contain(g => g.Name == "SalesChart");
            source.Periods.Should().Equal(ProductHistoryText.SalesFrom(DateTime.Today));
            source.Calls.Should().Equal("monthly 12", "movements 1"); // сервер без сводки — прежний расчёт по операциям
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    public static IEnumerable<object[]> Matrix() => NewWindowCheck.Matrix();

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Layout_Movements_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(() => Create(new FakeSource(), true), "product-history-moves", theme, lang, new UiSize(w, h), x => Open((ProductHistoryWindow)x, ProductHistoryWindow.HistoryTab.Movements));
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Layout_Sales_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(() => Create(new FakeSource { HasMonthly = true }, true), "product-history-sales", theme, lang, new UiSize(w, h), x => Open((ProductHistoryWindow)x, ProductHistoryWindow.HistoryTab.Sales));
    }

    private static async Task Open(ProductHistoryWindow w, ProductHistoryWindow.HistoryTab tab)
    {
        await Ready(w);
        w.ShowTab(tab);
        await Ready(w);
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public async Task Layout_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(() => Create(new FakeSource { Pages = 2 }, true), "product-history", theme, lang, new UiSize(w, h), x => Ready((ProductHistoryWindow)x));
    }
}
