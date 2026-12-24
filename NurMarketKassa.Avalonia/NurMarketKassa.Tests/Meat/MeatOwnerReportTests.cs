using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Meat;

/// <summary>2026-12-20 (ТЗ «Мясной отдел», М4): отчёт «Мясо» у владельца — чистая логика. Пустой период, права (закупка/прибыль скрыты), decimal без потерь, сортировка «что продаётся лучше»,
/// туши — цифры сервера как есть, разбор ответа сервера, кнопки суммы и веса, источники продаж (сервер у владельца, история кассы запасным путём).</summary>
[Collection("MeatCounter")]
public sealed class MeatOwnerReportTests : IDisposable
{
    private static readonly DateTime From = new(2026, 12, 14);
    private static readonly DateTime To = new(2026, 12, 20);

    public MeatOwnerReportTests() => Reset();

    public void Dispose() => Reset();

    private static void Reset()
    {
        MeatReportLoader.ResetForTests();
        MeatCarcassSource.LoadOverride = null;
        ServerCarcasses.ResetForTests();
    }

    private static readonly MeatProductInfo Beef = new("p1", "Говядина мякоть", "Мясо", true, 12.5m, 400m);
    private static readonly MeatProductInfo Ribs = new("p2", "Рёбра", "Мясо", true, 7.25m, 250m);
    private static readonly MeatProductInfo Sausage = new("p3", "Колбаса", "Мясо", false, 20m, 300m);
    private static readonly MeatProductInfo Milk = new("p4", "Молоко", "Молочка", false, 99m, 50m);
    private static readonly MeatProductInfo[] Catalog = [Beef, Ribs, Sausage, Milk];

    private static MeatReportInput Input(IReadOnlyList<MeatSaleLine>? sales, bool canSee = true, int? receipts = null, IReadOnlyList<MeatCarcassFigures>? carcasses = null, params string[] categories) =>
        new(Catalog, sales, receipts, categories.Length == 0 ? ["Мясо"] : categories, carcasses, canSee);

    private static MeatCarcassFigures Carcass(string id, string number, DateTime? date, bool open = true, decimal? weight = 250m, decimal? purchase = 85000m, decimal? soldKg = 120m, decimal? revenue = 54000m,
        decimal? left = 130m, decimal? lossKg = 6m, decimal? lossCost = 2100m, decimal? lossPct = 2.4m, decimal? profit = 12000m) =>
        new(id, number, "Говядина", date, open, weight, purchase, soldKg, revenue, 40000m, left, lossKg, lossCost, lossPct, profit, []);

    // ------------------------------------------------------------------ период

    [Fact]
    public void Periods_AreResolvedFromToday()
    {
        var today = new DateTime(2026, 12, 20, 15, 30, 0);
        MeatPeriods.Resolve(MeatPeriodKind.Today, today).Should().Be((new DateTime(2026, 12, 20), new DateTime(2026, 12, 20)));
        MeatPeriods.Resolve(MeatPeriodKind.Yesterday, today).Should().Be((new DateTime(2026, 12, 19), new DateTime(2026, 12, 19)));
        MeatPeriods.Resolve(MeatPeriodKind.Week, today).Should().Be((new DateTime(2026, 12, 14), new DateTime(2026, 12, 20)), "неделя — 7 дней по сегодня включительно");
        MeatPeriods.Resolve(MeatPeriodKind.Month, today).Should().Be((new DateTime(2026, 12, 1), new DateTime(2026, 12, 20)));
        MeatPeriods.Resolve(MeatPeriodKind.Custom, today, new DateTime(2026, 12, 10), new DateTime(2026, 12, 12)).Should().Be((new DateTime(2026, 12, 10), new DateTime(2026, 12, 12)));
        MeatPeriods.Resolve(MeatPeriodKind.Custom, today, new DateTime(2026, 12, 12), new DateTime(2026, 12, 10)).Should().Be((new DateTime(2026, 12, 10), new DateTime(2026, 12, 12)), "перепутанные даты меняются местами");
    }

    // ------------------------------------------------------------------ пустой период и «нет данных»

    [Fact]
    public void EmptyPeriod_ShowsZerosAndStock_NotAnError()
    {
        var r = MeatReportBuilder.Build(Input([]), From, To);
        r.SalesAvailable.Should().BeTrue();
        r.NoCategories.Should().BeFalse();
        r.Summary.SoldKg.Should().Be(0m);
        r.Summary.Revenue.Should().Be(0m);
        r.Summary.Receipts.Should().BeNull();
        r.Summary.AverageReceipt.Should().BeNull();
        r.Best.Should().BeEmpty();
        r.Summary.StockKg.Should().Be(19.75m, "остаток — весовые товары мясных категорий: 12,5 + 7,25");
        r.Summary.StockCost.Should().Be(12.5m * 400m + 7.25m * 250m, "2026-12-20: себестоимость — по тому же набору, что и «Остаток, кг»: только весовые (штучная колбаса и молоко не в счёт)");
    }

    [Fact]
    public void StockCost_UsesTheSameSetAsStockKg_OnlyWeighedProducts()
    {
        // 2026-12-20: «Остаток кг» — весовые товары; «по себестоимости» раньше брала ещё и штучные (колбаса 20 шт × 300) — килограммы и рубли считались по разным наборам.
        var withPieces = MeatReportBuilder.Build(Input([]), From, To);
        withPieces.Summary.StockKg.Should().Be(19.75m);
        withPieces.Summary.StockCost.Should().Be(12.5m * 400m + 7.25m * 250m);
        withPieces.Summary.StockCost.Should().NotBe(12.5m * 400m + 7.25m * 250m + 20m * 300m);

        // только штучное мясо: килограммов нет — и себестоимости остатка нет (не рубли без килограммов)
        var onlyPieces = new MeatReportInput([Sausage], [], null, ["Мясо"], null, CanSeePurchase: true);
        var r = MeatReportBuilder.Build(onlyPieces, From, To);
        r.Summary.StockKg.Should().Be(0m);
        r.Summary.StockCost.Should().BeNull();

        // весовой товар без закупки + штучный с закупкой — тоже нет себестоимости
        var weighedNoPurchase = new MeatProductInfo("p9", "Азу", "Мясо", true, 3m, 0m);
        MeatReportBuilder.Build(new MeatReportInput([weighedNoPurchase, Sausage], [], null, ["Мясо"], null, true), From, To).Summary.StockCost.Should().BeNull();
    }

    [Fact]
    public void NoSales_NoConnection_StockOnly_NotZeros()
    {
        var r = MeatReportBuilder.Build(Input(null), From, To);
        r.SalesAvailable.Should().BeFalse("продажи не получены — цифры не рисуем нулями");
        r.Best.Should().BeEmpty();
        r.Summary.StockKg.Should().Be(19.75m);
    }

    [Fact]
    public void NoCategoriesChosen_NothingIsGuessed()
    {
        var input = new MeatReportInput(Catalog, [new MeatSaleLine("p1", "Говядина мякоть", 5m, 3000m, 400m)], null, [], null, true);
        var r = MeatReportBuilder.Build(input, From, To);
        r.NoCategories.Should().BeTrue();
        r.Summary.SoldKg.Should().Be(0m);
        r.Best.Should().BeEmpty();
    }

    [Fact]
    public void OnlyMeatCategories_AreCounted()
    {
        var sales = new[] { new MeatSaleLine("p1", "Говядина мякоть", 5m, 3000m, 0m), new MeatSaleLine("p4", "Молоко", 40m, 2800m, 0m), new MeatSaleLine(null, "Неизвестный товар", 1m, 100m, 0m) };
        var r = MeatReportBuilder.Build(Input(sales), From, To);
        r.Best.Select(b => b.Name).Should().Equal("Говядина мякоть");
        r.Summary.Revenue.Should().Be(3000m);
    }

    // ------------------------------------------------------------------ агрегаты, decimal, права

    [Fact]
    public void Aggregates_UseDecimal_WithoutFloatingPointDrift()
    {
        var sales = new[]
        {
            new MeatSaleLine("p1", "Говядина мякоть", 0.1m, 40m, 400m),
            new MeatSaleLine("p1", "Говядина мякоть", 0.2m, 80m, 400m),
            new MeatSaleLine("p2", "Рёбра", 1.005m, 301.5m, 250m),
            new MeatSaleLine("p3", "Колбаса", 3m, 1050m, 300m),
        };
        var r = MeatReportBuilder.Build(Input(sales, receipts: 4), From, To);
        r.Summary.SoldKg.Should().Be(1.305m, "0,1 + 0,2 + 1,005 кг: без ошибок двоичной дроби; колбаса штучная — в кг не входит");
        r.Summary.Revenue.Should().Be(1471.5m);
        r.Summary.Receipts.Should().Be(4);
        r.Summary.AverageReceipt.Should().Be(367.88m, "1471,5 / 4 = 367,875 → 367,88 (от нуля)");
        var beef = r.Best.Single(b => b.Name == "Говядина мякоть");
        beef.Qty.Should().Be(0.3m);
        beef.Revenue.Should().Be(120m);
        beef.Profit.Should().Be(0m, "120 − 0,3 × 400 = 0");
        r.Best.Single(b => b.Name == "Рёбра").Profit.Should().Be(50.25m, "301,5 − 1,005 × 250 = 50,25");
    }

    [Fact]
    public void Profit_UsesServerPurchase_ThenCatalog_AndIsEmptyWithoutAnyPurchase()
    {
        var nobody = new MeatProductInfo("p9", "Баранина", "Мясо", true, 3m, 0m);
        var input = new MeatReportInput([Beef, nobody], [new MeatSaleLine("p1", "Говядина мякоть", 2m, 1000m, 0m), new MeatSaleLine("p9", "Баранина", 2m, 900m, 0m)], null, ["Мясо"], null, true);
        var r = MeatReportBuilder.Build(input, From, To);
        r.Best.Single(b => b.Name == "Говядина мякоть").Profit.Should().Be(200m, "закупки в строке продажи нет — берём из каталога: 1000 − 2 × 400");
        r.Best.Single(b => b.Name == "Баранина").Profit.Should().BeNull("закупки нигде нет — прибыли нет, а не «вся выручка»");
        var withServer = new MeatReportInput([Beef], [new MeatSaleLine("p1", "Говядина мякоть", 2m, 1000m, 450m)], null, ["Мясо"], null, true);
        MeatReportBuilder.Build(withServer, From, To).Best.Single().Profit.Should().Be(100m, "закупка из строки продажи важнее каталожной");
    }

    [Fact]
    public void WithoutPurchaseRight_NoCostNoProfit()
    {
        var sales = new[] { new MeatSaleLine("p1", "Говядина мякоть", 5m, 3000m, 400m) };
        var carcasses = new[] { Carcass("c1", "Т-1", From.AddDays(1)) };
        var r = MeatReportBuilder.Build(Input(sales, canSee: false, carcasses: carcasses), From, To);
        r.Summary.StockCost.Should().BeNull("себестоимость остатка — закупка");
        r.Best.Single().Profit.Should().BeNull();
        r.Best.Single().Revenue.Should().Be(3000m, "выручка не секрет");
        var c = r.Carcasses!.Rows.Single();
        c.PurchaseSum.Should().BeNull();
        c.LossCost.Should().BeNull();
        c.Profit.Should().BeNull();
        c.SoldCost.Should().BeNull();
        c.SoldKg.Should().Be(120m, "килограммы видны");
        c.LossKg.Should().Be(6m);
        c.LossPercent.Should().Be(2.4m);
        r.Carcasses.PurchaseSum.Should().BeNull();
        r.Carcasses.Profit.Should().BeNull();
        r.Carcasses.SoldRevenue.Should().Be(54000m);
    }

    // ------------------------------------------------------------------ сортировка

    [Fact]
    public void BestRows_AreSorted_ByRevenueQtyAndProfit_WithNameTieBreak()
    {
        var rows = new[]
        {
            new MeatBestRow("Бёдра", true, 5m, 1000m, 100m),
            new MeatBestRow("Азу", true, 2m, 1000m, null),
            new MeatBestRow("Вырезка", true, 1m, 3000m, 900m),
            new MeatBestRow("Грудинка", false, 9m, 450m, 20m),
        };
        MeatReportBuilder.Sort(rows, MeatBestSort.Revenue).Select(r => r.Name).Should().Equal("Вырезка", "Азу", "Бёдра", "Грудинка");
        MeatReportBuilder.Sort(rows, MeatBestSort.Qty).Select(r => r.Name).Should().Equal("Грудинка", "Бёдра", "Азу", "Вырезка");
        MeatReportBuilder.Sort(rows, MeatBestSort.Profit).Select(r => r.Name).Should().Equal("Вырезка", "Бёдра", "Грудинка", "Азу");
    }

    // ------------------------------------------------------------------ туши

    [Fact]
    public void Carcasses_ArePickedByPeriodOrOpen_AndTotalsAreSimpleSums()
    {
        var all = new[]
        {
            Carcass("c1", "Т-1", From.AddDays(2), open: false),
            Carcass("c2", "Т-2", From.AddDays(-30), open: false),
            Carcass("c3", "Т-3", From.AddDays(-30), open: true, soldKg: 10m, revenue: 5000m, profit: null),
        };
        var block = MeatReportBuilder.BuildCarcasses(all, From, To, canSeePurchase: true)!;
        block.Rows.Select(c => c.Number).Should().Equal("Т-1", "Т-3");
        block.SoldKg.Should().Be(130m);
        block.SoldRevenue.Should().Be(59000m);
        block.Profit.Should().Be(12000m, "суммируются только присланные цифры");
        MeatReportBuilder.BuildCarcasses(null, From, To, true).Should().BeNull("сервер туш не прислал — блока нет");
        MeatReportBuilder.BuildCarcasses([], From, To, true)!.Rows.Should().BeEmpty();
    }

    [Fact]
    public void OpenCarcassFromBeforeThePeriod_IsInTheTotals_WithItsWholeLifeFigures()
    {
        // 2026-12-20: сервер отдаёт цифры туши за всё время туши и по датам их не режет, а открытая туша прошлых месяцев в список входит — поэтому «Итого» окна подписано «за всё время».
        // Здесь фиксируем это поведение: старая открытая туша в итогах целиком, закрытая вне периода — не входит.
        var old = new DateTime(2026, 9, 1);
        var all = new[]
        {
            Carcass("c1", "Т-1", From.AddDays(1), open: false, soldKg: 100m, revenue: 40000m),
            Carcass("c2", "Т-2", old, open: true, soldKg: 70m, revenue: 30000m),
            Carcass("c3", "Т-3", old, open: false, soldKg: 999m, revenue: 999999m),
        };
        var inShortPeriod = MeatReportBuilder.BuildCarcasses(all, From, From.AddDays(2), canSeePurchase: true)!;
        inShortPeriod.Rows.Select(c => c.Number).Should().Equal("Т-1", "Т-2");
        inShortPeriod.SoldKg.Should().Be(170m, "100 за период + 70 открытой туши с сентября — все цифры за всё время туши");
        inShortPeriod.SoldRevenue.Should().Be(70000m);

        // другой период (сентябрь): закрытая декабрьская туша вне периода — её нет в списке, открытая и закрытая сентябрьская — есть
        var septemberOnly = MeatReportBuilder.BuildCarcasses(all, old, old, canSeePurchase: true)!;
        septemberOnly.Rows.Select(c => c.Number).Should().BeEquivalentTo(["Т-2", "Т-3"]);
        septemberOnly.SoldKg.Should().Be(1069m);
    }

    [Fact]
    public void CarcassParser_ReadsServerShape_AndTolerates_Gaps()
    {
        const string json = """
        {"results":[
          {"id":"c1","number":"Т-12","label":"Говядина","status":"open","arrived_at":"2026-12-18T08:00:00Z",
           "purchase":{"weight":250,"total":85000},"sold":{"kg":120.5,"revenue":54000,"cost":40000},"left":129.5,
           "loss":{"kg":6.25,"cost":2100,"percent":2.5},"profit":12000,
           "parts":[{"product":{"id":"p1","name":"Вырезка"},"qty":10},{"name":"Рёбра на кости","qty":30},{"name":"Жир-обрезь","qty":8},{"name":"Пустая часть"}]},
          {"id":"c2","number":"Т-13","status":"closed"},
          {"number":"без id"}
        ]}
        """;
        var list = MeatCarcassParser.Parse(JsonDocument.Parse(json).RootElement);
        list.Should().HaveCount(2, "туша без id пропущена");
        var c = list[0];
        c.Number.Should().Be("Т-12");
        c.IsOpen.Should().BeTrue();
        c.WeightKg.Should().Be(250m);
        c.PurchaseSum.Should().Be(85000m);
        c.SoldKg.Should().Be(120.5m);
        c.SoldRevenue.Should().Be(54000m);
        c.LeftKg.Should().Be(129.5m);
        c.LossKg.Should().Be(6.25m);
        c.LossCost.Should().Be(2100m);
        c.LossPercent.Should().Be(2.5m);
        c.Profit.Should().Be(12000m);
        c.Parts.Select(p => (p.Name, p.Kg, p.Zone)).Should().Equal(("Вырезка", 10m, MeatZone.Pulp), ("Рёбра на кости", 30m, MeatZone.OnBone), ("Жир-обрезь", 8m, MeatZone.BonesFatLoss));
        list[1].IsOpen.Should().BeFalse();
        list[1].SoldKg.Should().BeNull("сервер не прислал — null, а не 0");
        MeatCarcassParser.Parse(JsonDocument.Parse("{\"detail\":\"oops\"}").RootElement).Should().BeEmpty();
        MeatCarcassParser.Parse(JsonDocument.Parse("[]").RootElement).Should().BeEmpty();
    }

    // ------------------------------------------------------------------ категории и кнопки

    [Fact]
    public void SuggestedCategories_AreWeighedOrCarcassParts_NotTheWholeCatalog()
    {
        var products = new[]
        {
            new MeatProductInfo("1", "Говядина", "Мясо", true, 1m, 1m),
            new MeatProductInfo("2", "Яблоки", "Фрукты", true, 1m, 1m),
            new MeatProductInfo("3", "Вырезка", "Деликатесы", false, 1m, 1m),
            new MeatProductInfo("4", "Хлеб", "Выпечка", false, 1m, 1m),
        };
        MeatReportBuilder.SuggestCategories(products, ["Вырезка"]).Should().Equal("Деликатесы", "Мясо", "Фрукты");
        MeatReportBuilder.SuggestCategories(products, null).Should().Equal("Мясо", "Фрукты");
    }

    [Theory]
    [InlineData("100 300 500", true, new[] { 100, 300, 500 })]
    [InlineData("500, 100; 300, 100", true, new[] { 100, 300, 500 })]
    public void Presets_AreParsed_SortedAndDeduplicated(string text, bool ok, int[] expected)
    {
        MeatPresetsText.TryParse(text, out var values, out var error, allowFraction: false, max: 100_000m).Should().Be(ok, error);
        values.Select(v => (int)v).Should().Equal(expected);
    }

    [Fact]
    public void Presets_AcceptFractionalWeights_AndRejectBadInput()
    {
        MeatPresetsText.TryParse("0,1; 0,5 1 2 5", out var weights, out _, allowFraction: true, max: 1000m).Should().BeTrue();
        weights.Should().Equal(0.1m, 0.5m, 1m, 2m, 5m);
        MeatPresetsText.TryParse("100 abc", out _, out var e1).Should().BeFalse();
        e1.Should().Contain("abc");
        MeatPresetsText.TryParse("", out _, out var e2).Should().BeFalse();
        e2.Should().NotBeEmpty();
        MeatPresetsText.TryParse("1 2 3 4 5 6 7", out _, out var e3).Should().BeFalse("не больше 6 значений");
        e3.Should().Contain("6");
        MeatPresetsText.TryParse("0 5", out _, out _).Should().BeFalse("ноль не годится");
        MeatPresetsText.TryParse("100.5", out var rounded, out _, allowFraction: false, max: 100_000m).Should().BeTrue();
        rounded.Should().Equal(new[] { 101m }, "суммы — целые, округление от нуля, как в настройках кассовой части");
        MeatPresetsText.TryParse("200000", out _, out _, allowFraction: false, max: 100_000m).Should().BeFalse("больше предела");
    }

    [Fact]
    public void MenuItem_IsNotAMainKey_SoItGoesToMore()
    {
        OwnerMenuMode.IsMainKey("meatcounter").Should().BeFalse("в режиме «Основное» пункт уходит в группу «Ещё»");
    }

    // ------------------------------------------------------------------ источники продаж

    private static Task<IReadOnlyList<OwnerProductSales.Line>?> ServerLines(params OwnerProductSales.Line[] lines) => Task.FromResult<IReadOnlyList<OwnerProductSales.Line>?>(lines);

    private static List<(string SaleId, DateTime SoldAtUtc, string ProductName, double Quantity, double UnitPrice)> LocalRows() =>
    [
        ("s1", DateTime.UtcNow, "Говядина мякоть", 1.5, 400), ("s1", DateTime.UtcNow, "Молоко", 2, 60), ("s2", DateTime.UtcNow, "Рёбра", 2, 250), ("s2", DateTime.UtcNow, "Говядина мякоть", 0.5, 400),
    ];

    [Fact]
    public async Task Loader_Owner_TakesServer_LocalIsNotRead_AndReceiptsAreUnknown()
    {
        var localRead = false;
        MeatReportLoader.ServerOverride = (_, _, _) => ServerLines(new OwnerProductSales.Line("p1", "Говядина мякоть", 3, 1500, 420));
        MeatReportLoader.LocalOverride = (_, _) => { localRead = true; return LocalRows(); };
        var input = await MeatReportLoader.LoadAsync(Catalog, From, To, ["Мясо"], true, ownerFirstServer: true, CancellationToken.None);
        localRead.Should().BeFalse("у владельца сначала сервер");
        input.Sales!.Single().Should().Be(new MeatSaleLine("p1", "Говядина мякоть", 3m, 1500m, 420m), "закупка за единицу доехала из серверного отчёта");
        input.Receipts.Should().BeNull("серверный отчёт чеки по товарам не даёт — не выдумываем");
    }

    /// <summary>2026-12-22 (аудит №2, У-1): касса — по своей истории; скидка на весь чек (и бонусы) делится на строки чека пропорционально сумме строки — выручка мяса без неё не завышена.</summary>
    [Fact]
    public async Task Loader_Kassa_Local_SubtractsTheOrderDiscountShareOfMeatLines()
    {
        MeatReportLoader.LocalOverride = (_, _) => LocalRows();
        MeatReportLoader.DiscountsOverride = ids => ids.Contains("s1") ? new Dictionary<string, double> { ["s1"] = 72 } : new Dictionary<string, double>();
        var input = await MeatReportLoader.LoadAsync(Catalog, From, To, ["Мясо"], true, ownerFirstServer: false, CancellationToken.None);
        // s1: 1,5 кг × 400 + молоко 2 × 60 = 720, скидка 72 (10 %) → говядина 600 → 540; s2 без скидки: рёбра 500, говядина 200
        input.Sales!.Sum(s => s.Revenue).Should().Be(1240m);
        input.Receipts.Should().Be(2, "местная история — «только эта касса», число чеков есть");
        MeatReportLoader.DiscountsOverride = _ => new Dictionary<string, double>();
        (await MeatReportLoader.LoadAsync(Catalog, From, To, ["Мясо"], true, ownerFirstServer: false, CancellationToken.None)).Sales!.Sum(s => s.Revenue).Should().Be(1300m, "без скидки — как раньше");
    }

    /// <summary>2026-12-23 (аудит №4 кассы, п. 6, Б-6): касса — возвраты покупателей за период вычитаются из «продано» и выручки (раньше «продали 5 кг и вернули» = «продано 5 кг»).</summary>
    [Fact]
    public async Task Loader_Kassa_Local_SubtractsCustomerReturns()
    {
        MeatReportLoader.LocalOverride = (_, _) => LocalRows();
        MeatReportLoader.DiscountsOverride = _ => new Dictionary<string, double>();
        MeatReportLoader.ReturnsOverride = (_, _) => [("Говядина мякоть", 1.5, 600m), ("Молоко", 1, 60m)];
        var input = await MeatReportLoader.LoadAsync(Catalog, From, To, ["Мясо"], true, ownerFirstServer: false, CancellationToken.None);
        input.Sales!.Sum(s => s.Revenue).Should().Be(700m, "1300 − возврат говядины 600; молоко — не мясо");
        input.Sales!.Where(s => s.Name == "Говядина мякоть").Sum(s => s.Qty).Should().Be(0.5m, "продано 2 кг, вернули 1,5");
        var report = MeatReportBuilder.Build(input, From, To);
        report.Summary.Revenue.Should().Be(700m);
    }

    [Fact]
    public async Task Loader_Owner_ServerSilent_FallsBackToLocal_WithReceipts()
    {
        MeatReportLoader.ServerOverride = (_, _, _) => Task.FromResult<IReadOnlyList<OwnerProductSales.Line>?>(null);
        MeatReportLoader.LocalOverride = (_, _) => LocalRows();
        var input = await MeatReportLoader.LoadAsync(Catalog, From, To, ["Мясо"], true, ownerFirstServer: true, CancellationToken.None);
        input.Sales!.Sum(s => s.Qty).Should().Be(4m, "молоко — не мясо");
        input.Receipts.Should().Be(2, "два чека с мясом: s1 и s2");
        var report = MeatReportBuilder.Build(input, From, To);
        report.Summary.AverageReceipt.Should().Be(MeatReportBuilder.Money((1.5m * 400 + 2 * 250 + 0.5m * 400) / 2m));
    }

    [Fact]
    public async Task Loader_ServerAnswersEmpty_MeansNoSales_NotNoConnection()
    {
        MeatReportLoader.ServerOverride = (_, _, _) => ServerLines();
        MeatReportLoader.LocalOverride = (_, _) => throw new InvalidOperationException("локальная история не нужна");
        var input = await MeatReportLoader.LoadAsync(Catalog, From, To, ["Мясо"], true, ownerFirstServer: true, CancellationToken.None);
        input.Sales.Should().NotBeNull();
        input.Sales!.Should().BeEmpty();
    }

    [Fact]
    public async Task Loader_NoServerNoLocal_SalesUnknown()
    {
        MeatReportLoader.ServerOverride = (_, _, _) => Task.FromResult<IReadOnlyList<OwnerProductSales.Line>?>(null);
        MeatReportLoader.LocalOverride = (_, _) => [];
        var input = await MeatReportLoader.LoadAsync(Catalog, From, To, ["Мясо"], true, ownerFirstServer: true, CancellationToken.None);
        input.Sales.Should().BeNull();
        MeatReportBuilder.Build(input, From, To).SalesAvailable.Should().BeFalse();
    }

    [Fact]
    public async Task Loader_Till_PrefersLocalHistory_ThenServer()
    {
        var serverAsked = false;
        MeatReportLoader.ServerOverride = (_, _, _) => { serverAsked = true; return ServerLines(); };
        MeatReportLoader.LocalOverride = (_, _) => LocalRows();
        var input = await MeatReportLoader.LoadAsync(Catalog, From, To, ["Мясо"], true, ownerFirstServer: false, CancellationToken.None);
        serverAsked.Should().BeFalse();
        input.Receipts.Should().Be(2);
        MeatReportLoader.LocalOverride = (_, _) => [];
        await MeatReportLoader.LoadAsync(Catalog, From, To, ["Мясо"], true, ownerFirstServer: false, CancellationToken.None);
        serverAsked.Should().BeTrue("своя история пуста — спрашиваем сервер");
    }

    [Fact]
    public async Task Loader_CarcassesAreSkipped_WhenModuleIsOff_AndRead_WhenOn()
    {
        MeatReportLoader.ServerOverride = (_, _, _) => ServerLines();
        MeatCarcassSource.LoadOverride = _ => Task.FromResult(JsonDocument.Parse("[{\"id\":\"c1\",\"number\":\"Т-1\",\"left\":10}]").RootElement);
        ServerCarcasses.ModuleOverrideForTests = false;
        (await MeatReportLoader.LoadAsync(Catalog, From, To, ["Мясо"], true, true, CancellationToken.None)).Carcasses.Should().BeNull("модуль туш выключен — блока нет, запроса нет");
        ServerCarcasses.ModuleOverrideForTests = true;
        var input = await MeatReportLoader.LoadAsync(Catalog, From, To, ["Мясо"], true, true, CancellationToken.None);
        input.Carcasses!.Single().Number.Should().Be("Т-1");
    }
}
