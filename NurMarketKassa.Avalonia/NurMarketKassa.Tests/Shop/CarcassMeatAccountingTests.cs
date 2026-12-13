using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-12-12 (ТЗ владельца «Учёт мяса в мясных магазинах»): туша → категории → продажи по FIFO → аналитика.
/// Главный пример ТЗ: 250 кг × 800 = 200 000; категории разделены на 210 кг, отходы 40 кг; приход на склад 210 × 800 = 168 000.</summary>
[Collection("UserPreferences")]
public sealed class CarcassMeatAccountingTests : IDisposable
{
    private readonly AppLanguage _lang = UserPreferences.Instance.Language;
    private readonly ICarcassStore _store = CarcassJournal.Store;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "carcass-meat-" + Guid.NewGuid().ToString("N")[..8]);

    public CarcassMeatAccountingTests()
    {
        UserPreferences.Instance.Language = AppLanguage.Russian;
        Directory.CreateDirectory(_dir);
        CarcassJournal.Store = new LocalCarcassStore(Path.Combine(_dir, "carcasses.json"));
    }

    public void Dispose()
    {
        UserPreferences.Instance.Language = _lang;
        CarcassJournal.Store = _store;
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private static CarcassSplitLineInput Kg(string key, decimal weight) => new(key, "кг", weight, 0m);

    // ------------------------------------------------------------------ разделение

    [Fact]
    public void Split_TzExample_250kgBy800_DividedWasteAndReceiptTotal()
    {
        var r = CarcassCalc.Split(250m, 800m, false, new[] { Kg("a", 20m), Kg("b", 40m), Kg("c", 150m) }, out var problem, out _);
        problem.Should().Be(CarcassProblem.None);
        r!.Total.Should().Be(200_000m, "сумма закупки туши");
        r.Divided.Should().Be(210m);
        r.Waste.Should().Be(40m, "куплено 250, разделено 210, отходы 40");
        r.WastePercent.Should().Be(16m);
        r.CostPerKg.Should().Be(800m, "равная себестоимость категорий = цена туши за кг");
        r.Lines.Select(l => l.PurchasePerUnit).Should().OnlyContain(p => p == 800m);
        r.ReceiptTotal.Should().Be(168_000m, "приход на склад: 210 кг × 800");
        r.Lines.Single(l => l.Key == "c").Qty.Should().Be(150m);
    }

    [Fact]
    public void Split_WasteInPrice_ReceiptEqualsPurchaseTotal()
    {
        var r = CarcassCalc.Split(250m, 800m, true, new[] { Kg("a", 20m), Kg("b", 40m), Kg("c", 150m) }, out _, out _)!;
        r.CostPerKg.Should().BeApproximately(952.381m, 0.001m, "200 000 ÷ 210 кг");
        Math.Abs(r.ReceiptTotal - 200_000m).Should().BeLessThan(0.1m, "приход ровно на сумму закупки (до копеек округления цены)");
        r.Total.Should().Be(200_000m);
    }

    [Fact]
    public void Split_PieceProduct_UsesPieceWeight_AndRoundsPiecesDown()
    {
        // 17,3 кг по 0,5 кг на штуку → 34 штуки (17 кг), 0,3 кг уходит в отходы; цена штуки = 800 × 0,5
        var r = CarcassCalc.Split(30m, 800m, false, new[] { new CarcassSplitLineInput("p", "шт", 17.3m, 0.5m), Kg("k", 10m) }, out var problem, out _)!;
        problem.Should().Be(CarcassProblem.None);
        var piece = r.Lines.Single(l => l.Key == "p");
        piece.Qty.Should().Be(34m);
        piece.Weight.Should().Be(17m);
        piece.PurchasePerUnit.Should().Be(400m);
        piece.LineTotal.Should().Be(13_600m);
        r.Divided.Should().Be(27m);
        r.Waste.Should().Be(3m);
    }

    [Fact]
    public void Split_Grams_QuantityInGramsPricePerGram()
    {
        var r = CarcassCalc.Split(10m, 800m, false, new[] { new CarcassSplitLineInput("g", "г", 2m, 0m) }, out _, out _)!;
        r.Lines[0].Qty.Should().Be(2000m);
        r.Lines[0].PurchasePerUnit.Should().Be(0.8m);
        r.Lines[0].LineTotal.Should().Be(1_600m);
    }

    [Theory]
    [InlineData(0, 800, "кг", 10, 0, CarcassProblem.NoGross)]
    [InlineData(250.1234, 800, "кг", 10, 0, CarcassProblem.GrossPrecision)]
    [InlineData(250, 0, "кг", 10, 0, CarcassProblem.NoPrice)]
    [InlineData(250, 800, "кг", 0, 0, CarcassProblem.LineWeight)]
    [InlineData(250, 800, "кг", 10.0001, 0, CarcassProblem.LinePrecision)]
    [InlineData(250, 800, "шт", 10, 0, CarcassProblem.LinePieceWeight)]
    [InlineData(250, 800, "шт", 0.3, 0.5, CarcassProblem.LinePieceCount)]
    [InlineData(250, 800, "кг", 251, 0, CarcassProblem.DividedOverGross)]
    [InlineData(2_000_000, 800, "кг", 10, 0, CarcassProblem.TooBig)]
    public void Split_Problems(double gross, double price, string unit, double weight, double piece, CarcassProblem expected)
    {
        var r = CarcassCalc.Split((decimal)gross, (decimal)price, false, new[] { new CarcassSplitLineInput("x", unit, (decimal)weight, (decimal)piece) }, out var problem, out var bad);
        r.Should().BeNull();
        problem.Should().Be(expected);
        if (expected is CarcassProblem.LineWeight or CarcassProblem.LinePrecision or CarcassProblem.LinePieceWeight or CarcassProblem.LinePieceCount)
            bad.Should().Be("x");
    }

    [Fact]
    public void Split_NoLines_IsAProblem()
    {
        CarcassCalc.Split(250m, 800m, false, Array.Empty<CarcassSplitLineInput>(), out var problem, out _).Should().BeNull();
        problem.Should().Be(CarcassProblem.NoLines);
    }

    [Fact]
    public void Split_Rounding_WeightToThreeDecimals_MoneyToKopecks()
    {
        CarcassCalc.Split(100.125m, 333.333m, false, new[] { Kg("a", 60.0625m) }, out var problem, out _).Should().BeNull();
        problem.Should().Be(CarcassProblem.LinePrecision, "вес — до 3 знаков, молча не округляем");
        var ok = CarcassCalc.Split(100.125m, 333.333m, false, new[] { Kg("a", 60.125m) }, out _, out _)!;
        ok.Total.Should().Be(33_374.97m, "100,125 × 333,333 = 33 374,966625 → до копеек");
        ok.Waste.Should().Be(40m);
        ok.Lines[0].LineTotal.Should().Be(20_041.65m, "60,125 × 333,333 = 20 041,646… → до копеек");
    }

    // ------------------------------------------------------------------ аналитика и FIFO

    private static CarcassDoc Doc(string id, int number, DateTime at, params CarcassLine[] lines) => new()
    {
        Id = id, Number = number, At = at, Gross = 250m, PricePerKg = 800m, Total = 200_000m, Lines = lines.ToList(),
    };

    private static CarcassLine Line(string product, decimal weight, decimal cost = 800m, string unit = "кг", decimal piece = 0m) => new()
    {
        ProductId = product, Name = product, Unit = unit, PieceWeight = piece, Weight = weight, CostPerKg = cost,
        Qty = unit == "кг" ? weight : unit == "г" ? weight * 1000m : Math.Round(weight / piece, 0),
    };

    private static IReadOnlyDictionary<string, IReadOnlyList<CarcassSale>> Sales(params (string Product, CarcassSale[] Events)[] rows) =>
        rows.ToDictionary(r => r.Product, r => (IReadOnlyList<CarcassSale>)r.Events, StringComparer.OrdinalIgnoreCase);

    private static readonly DateTime D1 = new(2026, 12, 1, 9, 0, 0);
    private static readonly DateTime D2 = new(2026, 12, 5, 9, 0, 0);

    [Fact]
    public void Fifo_SaleOfCategoryGoesToTheOlderCarcass_ThenToTheNext()
    {
        var older = Doc("A", 1, D1, Line("meat", 100m));
        var newer = Doc("B", 2, D2, Line("meat", 50m, 900m));
        var sales = Sales(("meat", new[]
        {
            new CarcassSale(D1.AddDays(1), 60m, 1_000m),   // до второй туши — всё в A
            new CarcassSale(D2.AddDays(1), 70m, 1_100m),   // 40 кг достраивают A, 30 кг — в B
        }));
        var stats = CarcassCalc.Analyze(new[] { newer, older }, sales).ToDictionary(s => s.Doc.Id);

        stats["A"].SoldKg.Should().Be(100m);
        stats["A"].Revenue.Should().Be(60m * 1_000m + 40m * 1_100m);
        stats["A"].RemainingKg.Should().Be(0m);
        stats["A"].SoldOut.Should().BeTrue();
        stats["B"].SoldKg.Should().Be(30m);
        stats["B"].Revenue.Should().Be(30m * 1_100m);
        stats["B"].RemainingKg.Should().Be(20m);
        stats["B"].SoldOut.Should().BeFalse("на 20 кг остаток");
    }

    [Fact]
    public void Fifo_SaleBeforeTheCarcassExisted_IsNotAssigned_AndOverflowIsIgnored()
    {
        var doc = Doc("A", 1, D2, Line("meat", 10m));
        var sales = Sales(("meat", new[]
        {
            new CarcassSale(D1, 5m, 1_000m),               // до туши — свой товар
            new CarcassSale(D2.AddHours(1), 25m, 1_000m),  // 10 кг — туше, 15 кг сверх принятого — не её
        }));
        var s = CarcassCalc.Analyze(new[] { doc }, sales).Single();
        s.SoldKg.Should().Be(10m);
        s.Revenue.Should().Be(10_000m);
    }

    [Fact]
    public void Fifo_ReturnGoesBackToTheLatestCarcassSoldFrom()
    {
        var a = Doc("A", 1, D1, Line("meat", 10m));
        var b = Doc("B", 2, D2, Line("meat", 10m));
        var sales = Sales(("meat", new[]
        {
            new CarcassSale(D2.AddDays(1), 15m, 1_000m), // 10 из A, 5 из B
            new CarcassSale(D2.AddDays(2), -3m, 1_000m), // возврат 3 → в B (позднюю, откуда брали)
        }));
        var stats = CarcassCalc.Analyze(new[] { a, b }, sales).ToDictionary(s => s.Doc.Id);
        stats["A"].SoldKg.Should().Be(10m);
        stats["B"].SoldKg.Should().Be(2m);
        stats["B"].Revenue.Should().Be(2_000m);
    }

    [Fact]
    public void Profit_TzExample_CurrentAndNet()
    {
        // 250 кг × 800 = 200 000; категории 210 кг: рёбра 40 (по 700), мякоть 170 (по 1200); доп. расход 5 000
        var doc = Doc("A", 1, D1, Line("ribs", 40m), Line("meat", 170m));
        doc.Expenses.Add(new CarcassExpense { Amount = 3_000m, Comment = "разделка" });
        doc.Expenses.Add(new CarcassExpense { Amount = 2_000m, Comment = "доставка" });
        var halfSold = Sales(("ribs", new[] { new CarcassSale(D1.AddDays(1), 40m, 700m) }), ("meat", new[] { new CarcassSale(D1.AddDays(1), 100m, 1_200m) }));
        var s = CarcassCalc.Analyze(new[] { doc }, halfSold).Single();
        s.Purchase.Should().Be(200_000m);
        s.Divided.Should().Be(210m);
        s.Waste.Should().Be(40m);
        s.Revenue.Should().Be(28_000m + 120_000m);
        s.Cogs.Should().Be(140m * 800m, "себестоимость проданного 140 кг × 800");
        s.Expenses.Should().Be(5_000m);
        s.CurrentProfit.Should().Be(148_000m - 112_000m - 5_000m, "текущая: выручка − себестоимость проданного − расходы");
        s.NetProfit.Should().Be(148_000m - 200_000m - 5_000m, "по факту: выручка − закупка туши − расходы (пока в минусе)");
        s.RemainingKg.Should().Be(70m);
        s.SoldOut.Should().BeFalse();

        var allSold = Sales(("ribs", new[] { new CarcassSale(D1.AddDays(1), 40m, 700m) }), ("meat", new[] { new CarcassSale(D1.AddDays(1), 170m, 1_200m) }));
        var done = CarcassCalc.Analyze(new[] { doc }, allSold).Single();
        done.SoldOut.Should().BeTrue();
        done.Revenue.Should().Be(28_000m + 204_000m);
        done.NetProfit.Should().Be(232_000m - 200_000m - 5_000m, "итог после распродажи: 27 000");
    }

    [Fact]
    public void PieceSale_WritesOffPieceWeightTimesQuantity()
    {
        var doc = Doc("A", 1, D1, Line("steak", 17m, 800m, "шт", 0.5m)); // 34 шт по 0,5 кг
        var sales = Sales(("steak", new[] { new CarcassSale(D1.AddDays(1), 10m, 450m) }));
        var s = CarcassCalc.Analyze(new[] { doc }, sales).Single();
        s.Lines[0].SoldUnits.Should().Be(10m);
        s.Lines[0].SoldKg.Should().Be(5m, "10 шт × 0,5 кг");
        s.Lines[0].RemainingKg.Should().Be(12m);
        s.Revenue.Should().Be(4_500m);
        s.Cogs.Should().Be(4_000m);
    }

    [Fact]
    public void WeightSale_InGrams_IsConvertedToKg()
    {
        var doc = Doc("A", 1, D1, Line("liver", 2m, 800m, "г"));
        var sales = Sales(("liver", new[] { new CarcassSale(D1.AddDays(1), 500m, 1.2m) }));
        var s = CarcassCalc.Analyze(new[] { doc }, sales).Single();
        s.SoldKg.Should().Be(0.5m);
        s.Revenue.Should().Be(600m);
    }

    [Fact]
    public void NoSales_AllRemains_AndStatusOnSale()
    {
        var s = CarcassCalc.Analyze(new[] { Doc("A", 1, D1, Line("meat", 100m)) }, Sales()).Single();
        s.SoldKg.Should().Be(0m);
        s.RemainingKg.Should().Be(100m);
        s.Revenue.Should().Be(0m);
        s.SoldOut.Should().BeFalse();
        CarcassTexts.Status(s.SoldOut).Should().Be("В продаже");
        CarcassTexts.Status(true).Should().Be("Распродана");
    }

    // ------------------------------------------------------------------ запись журнала

    private static ReceivingLineVm Posted(string tagId, string productId, string unit, double qty, decimal piece = 0m, int number = 1) => new()
    {
        ProductName = productId, Unit = unit, Quantity = qty, PurchasePrice = 800, Source = ReceivingSource.Warehouse,
        CarcassSplit = new CarcassSplitTag(tagId, number, 250m, 800m, false, 800m, piece),
    };

    [Fact]
    public void OnReceiptPosted_CreatesTheCarcass_FromActualQuantities_AndIsIdempotent()
    {
        var lines = new[] { Posted("T1", "ribs", "кг", 40), Posted("T1", "meat", "кг", 170), Posted("T1", "steak", "шт", 34, 0.5m) };
        foreach (var (l, id) in lines.Zip(new[] { "p-ribs", "p-meat", "p-steak" }))
            typeof(ReceivingLineVm).GetField("_productId", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(l, id);
        CarcassJournal.OnReceiptPosted("R1", "ПР-2026-000001", new DateTime(2026, 12, 12, 10, 0, 0), "s1", "Мясокомбинат", lines);
        CarcassJournal.OnReceiptPosted("R1", "ПР-2026-000001", new DateTime(2026, 12, 12, 10, 5, 0), "s1", "Мясокомбинат", lines); // повтор — не задваивает

        var doc = CarcassJournal.Store.Load().Should().ContainSingle().Subject;
        doc.Id.Should().Be("T1");
        doc.Number.Should().Be(1);
        doc.Title.Should().Be("Туша №1");
        doc.Total.Should().Be(200_000m);
        doc.SupplierName.Should().Be("Мясокомбинат");
        doc.ReceiptNumber.Should().Be("ПР-2026-000001");
        doc.At.Should().Be(new DateTime(2026, 12, 12, 10, 0, 0), "дата туши — первого прихода");
        doc.Lines.Should().HaveCount(3);
        doc.Lines.Single(l => l.ProductId == "p-steak").Weight.Should().Be(17m, "34 шт × 0,5 кг");
        doc.Divided.Should().Be(227m);
    }

    [Fact]
    public void OnReceiptPosted_TakesTheNextNumber_WhenTheNumberIsTaken_AndExpensesSurvive()
    {
        ReceivingLineVm Mk(string tag, string pid)
        {
            var l = Posted(tag, pid, "кг", 10, 0m, number: 1);
            typeof(ReceivingLineVm).GetField("_productId", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(l, pid);
            return l;
        }
        CarcassJournal.OnReceiptPosted("R1", "1", D1, "s", "S", new[] { Mk("T1", "a") });
        CarcassJournal.OnReceiptPosted("R2", "2", D2, "s", "S", new[] { Mk("T2", "b") });
        CarcassJournal.Store.Load().Select(d => d.Number).OrderBy(n => n).Should().Equal(1, 2);

        CarcassJournal.AddExpense("T1", 1_500.555m, "разделка").Should().BeTrue();
        CarcassJournal.AddExpense("T1", 0m, "ноль").Should().BeFalse("сумма больше нуля");
        CarcassJournal.OnReceiptPosted("R1", "1", D2, "s", "S", new[] { Mk("T1", "a") }); // повтор прихода
        var doc = CarcassJournal.Store.Load().Single(d => d.Id == "T1");
        doc.Expenses.Should().ContainSingle().Which.Amount.Should().Be(1_500.56m, "деньги до копеек");
        doc.At.Should().Be(D1);
        CarcassJournal.RemoveExpense("T1", doc.Expenses[0].Id).Should().BeTrue();
        CarcassJournal.Store.Load().Single(d => d.Id == "T1").Expenses.Should().BeEmpty();
    }

    // ------------------------------------------------------------------ 2026-12-13, аудит Т-2/Т-3/Т-5

    private static ReceivingLineVm PostedWithProduct(string tagId, string productId, string unit, double qty)
    {
        var l = Posted(tagId, productId, unit, qty);
        typeof(ReceivingLineVm).GetField("_productId", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(l, productId);
        return l;
    }

    [Fact]
    public void OnReceiptPosted_SecondReceiptOfTheSameCarcass_KeepsTheFirstReceiptLines()
    {
        // первый приход: рёбра и мякоть; второй (часть строк прошла позже): стейк той же туши — запись не затирается
        CarcassJournal.OnReceiptPosted("R1", "ПР-1", D1, "s", "S", new[] { PostedWithProduct("T1", "ribs", "кг", 40), PostedWithProduct("T1", "meat", "кг", 170) });
        CarcassJournal.OnReceiptPosted("R2", "ПР-2", D2, "s", "S", new[] { PostedWithProduct("T1", "steak", "кг", 10) });
        var doc = CarcassJournal.Store.Load().Should().ContainSingle().Subject;
        doc.Lines.Select(l => l.ProductId).Should().BeEquivalentTo(new[] { "ribs", "meat", "steak" });
        doc.ReceiptId.Should().Be("R1", "первый приход остаётся основным");
        doc.ReceiptNumber.Should().Be("ПР-1");
        doc.At.Should().Be(D1);
        doc.Lines.Single(l => l.ProductId == "steak").ReceiptId.Should().Be("R2");
        doc.Divided.Should().Be(220m);

        // повторы обоих приходов (после обрыва) ничего не задваивают
        CarcassJournal.OnReceiptPosted("R2", "ПР-2", D2, "s", "S", new[] { PostedWithProduct("T1", "steak", "кг", 10) });
        CarcassJournal.OnReceiptPosted("R1", "ПР-1", D1, "s", "S", new[] { PostedWithProduct("T1", "ribs", "кг", 40), PostedWithProduct("T1", "meat", "кг", 170) });
        var again = CarcassJournal.Store.Load().Should().ContainSingle().Subject;
        again.Lines.Should().HaveCount(3);
        again.Divided.Should().Be(220m);
    }

    [Fact]
    public void Store_Save_GivesANewCarcassTheNextNumber_WhenTheNumberIsTaken_ButKeepsItOnUpdate()
    {
        CarcassJournal.Store.Save(Doc("A", 1, D1, Line("a", 10m))).Should().BeTrue();
        var b = Doc("B", 1, D2, Line("b", 10m)); // номер 1 успели занять в другой программе
        CarcassJournal.Store.Save(b).Should().BeTrue();
        b.Number.Should().Be(2);
        CarcassJournal.Store.Save(Doc("A", 1, D1, Line("a", 12m))).Should().BeTrue(); // обновление той же туши — номер прежний
        CarcassJournal.Store.Load().OrderBy(d => d.Number).Select(d => (d.Id, d.Number)).Should().Equal(("A", 1), ("B", 2));
    }

    [Fact]
    public void Split_WasteInPrice_KgLines_ReceiptEqualsPurchaseTotalExactly()
    {
        var r = CarcassCalc.Split(250m, 800m, true, new[] { Kg("a", 20m), Kg("b", 40m), Kg("c", 150m) }, out _, out _)!;
        r.ReceiptTotal.Should().Be(200_000m, "сумма по категориям сходится с закупкой ровно");
        r.RoundingDelta.Should().Be(0m);
    }

    [Fact]
    public void Split_WasteInPrice_GramLines_RemainderGoesToTheFinestLine_AndIsNotWorseThanBefore()
    {
        // 210 кг в граммах (цена за грамм до 4 знаков, шаг суммы — до 15 сом): раньше 200 004
        var g = (string k, decimal kg) => new CarcassSplitLineInput(k, "г", kg, 0m);
        var r = CarcassCalc.Split(250m, 800m, true, new[] { g("a", 20m), g("b", 40m), g("c", 150m) }, out _, out _)!;
        Math.Abs(r.ReceiptTotal - 200_000m).Should().BeLessThanOrEqualTo(1m, "остаток отдан строке с самым мелким шагом (20 000 г → шаг 2 сом)");
        r.RoundingDelta.Should().Be(r.ReceiptTotal - 200_000m);
        r.Lines.Select(l => l.Key).Should().Equal(new[] { "a", "b", "c" }, "порядок строк не меняется");
    }

    [Fact]
    public void Split_WasteInPrice_MixedGramsAndKg_KgLineTakesTheRemainder_Exactly()
    {
        var r = CarcassCalc.Split(250m, 800m, true, new[] { new CarcassSplitLineInput("g", "г", 100m, 0m), Kg("k", 110m) }, out _, out _)!;
        r.ReceiptTotal.Should().Be(200_000m, "килограммовая строка добирает копейки граммовой");
        r.RoundingDelta.Should().Be(0m);
    }

    [Fact]
    public void OnReceiptPosted_IgnoresPlainLines_AndStoreRoundTripsDecimals()
    {
        CarcassJournal.OnReceiptPosted("R1", "1", D1, "s", "S", new[] { new ReceivingLineVm { ProductName = "x", Quantity = 5, Source = ReceivingSource.Warehouse } });
        CarcassJournal.Store.Load().Should().BeEmpty();

        var doc = Doc("Z", 7, D1, Line("meat", 12.345m));
        doc.Total = 123.45m;
        CarcassJournal.Store.Save(doc).Should().BeTrue();
        var back = CarcassJournal.Store.Load().Single();
        back.Lines[0].Weight.Should().Be(12.345m);
        back.Total.Should().Be(123.45m);
        CarcassJournal.Store.NextNumber().Should().Be(8);
        CarcassJournal.Store.Delete("Z").Should().BeTrue();
        CarcassJournal.Store.Load().Should().BeEmpty();
    }

    [Fact]
    public void Tag_SurvivesDraftAndQueue_AndBlocksTheMeatYieldBlock()
    {
        var line = Posted("T9", "meat", "кг", 10);
        var tag = line.CarcassSplit;
        var draft = ReceivingLineVm.FromDraft(JsonSerializer.Deserialize<ReceivingDraftLine>(JsonSerializer.Serialize(line.ToDraft()))!);
        draft.CarcassSplit.Should().Be(tag);
        var job = JsonSerializer.Deserialize<JobLine>(JsonSerializer.Serialize(JobLine.From(line)))!;
        job.CarcassSplit.Should().Be(tag);
        job.ToVm().CarcassSplit.Should().Be(tag);
        line.CarcassAllowed.Should().BeFalse("категория туши идёт своим путём — «Выход мяса» у неё не включается");
        new ReceivingLineVm { Unit = "кг" }.CarcassSplit.Should().BeNull();
        // старый черновик без метки читается
        ReceivingLineVm.FromDraft(JsonSerializer.Deserialize<ReceivingDraftLine>("{\"ProductName\":\"x\"}")!).CarcassSplit.Should().BeNull();
    }

    // ------------------------------------------------------------------ продажи: сервер → локальные

    [Fact]
    public async Task SalesSource_WithoutServer_UsesThisPcSales_AsIncomplete()
    {
        var since = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Local);
        var local = new CarcassSalesSource(null, () => new[]
        {
            ("meat", 2.0, 1_000.0, since.AddDays(1).ToUniversalTime()),
            ("other", 9.0, 1.0, since.AddDays(1).ToUniversalTime()),
        });
        var data = await local.LoadAsync(new[] { "meat" }, since, CancellationToken.None);
        data.Complete.Should().BeFalse("данные неполные: только этот ПК");
        data.FromServer.Should().BeFalse();
        data.Note.Should().Contain("Неполные данные");
        data.ByProduct.Should().ContainKey("meat");
        data.ByProduct["meat"].Single().Qty.Should().Be(2m);
        data.ByProduct.Should().NotContainKey("other");
    }

    [Fact]
    public async Task Report_BuildsFromJournalAndSales()
    {
        CarcassJournal.Store.Save(Doc("A", 1, D1, Line("meat", 100m)));
        var data = new CarcassSalesData(Sales(("meat", new[] { new CarcassSale(D1.AddDays(1), 10m, 1_000m) })), true, true);
        var report = await CarcassReports.BuildAsync(CarcassJournal.Store, new FakeSales(data), CancellationToken.None);
        report.Stats.Should().ContainSingle().Which.Revenue.Should().Be(10_000m);
        report.Complete.Should().BeTrue();
    }

    private sealed class FakeSales(CarcassSalesData data) : ICarcassSalesSource
    {
        public Task<CarcassSalesData> LoadAsync(IReadOnlyCollection<string> productIds, DateTime since, CancellationToken ct) => Task.FromResult(data);
    }
}
