using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;
using static NurMarketKassa.Services.DiscountReport;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-05 (идея из UMAG): отчёт по всем скидкам — деньги. Скидка строки, скидка на весь чек (не размазывается), весовой товар, 100 %,
/// долг, частичный возврат, отменённый чек, переписанный сервером чек, фильтры, предел и отмена чтения составов. Без сети.</summary>
public sealed class DiscountReportTests
{
    private static readonly DateTime Day = new(2026, 12, 4);

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static string N(decimal v) => v.ToString(CultureInfo.InvariantCulture);

    private static Receipt Sale(string id, decimal subtotal, decimal discount, string status = "paid", string cashier = "Айгуль", string client = "",
        decimal bonus = 0m, int hour = 12) =>
        new(id, "2" + id, Day.AddHours(hour), status, cashier, client, subtotal, subtotal - discount, discount, bonus);

    private static string Line(string name, decimal qty, decimal price, decimal lineDiscount, decimal? lineTotal = null, string extra = "") =>
        $"{{\"product\":\"p-{name}\",\"product_name\":\"{name}\",\"quantity\":\"{N(qty)}\",\"unit_price\":\"{N(price)}\",\"discount\":\"{N(lineDiscount)}\",\"line_discount\":\"{N(lineDiscount)}\"," +
        $"\"line_total\":{N(lineTotal ?? Math.Round(qty * price - lineDiscount, 2, MidpointRounding.AwayFromZero))}{extra}}}";

    private static JsonElement Detail(params string[] lines) => Json("{\"items\":[" + string.Join(",", lines) + "]}");

    private static Dictionary<string, ReceiptLines> Read(params (Receipt R, JsonElement D)[] sales) =>
        sales.ToDictionary(s => s.R.Id, s => Split(s.R, s.D)!);

    [Fact]
    public void LineDiscount_PricesPerUnit_AmountAndPercent()
    {
        var r = Sale("1", subtotal: 200m, discount: 20m);
        var row = Split(r, Detail(Line("Хлеб", 2, 100, 20)))!.Rows.Should().ContainSingle().Subject;
        row.WholeReceipt.Should().BeFalse();
        row.Product.Should().Be("Хлеб");
        row.Quantity.Should().Be(2m);
        row.Before.Should().Be(100m);
        row.After.Should().Be(90m);
        row.Discount.Should().Be(20m);
        row.Percent.Should().Be(10m);
        row.Marks.Should().Be(Mark.None);
    }

    [Fact]
    public void WholeReceiptDiscount_IsItsOwnRow_NotSpreadOverProducts()
    {
        var r = Sale("1", subtotal: 500m, discount: 50m);
        var row = Split(r, Detail(Line("Чай", 1, 200, 0), Line("Сахар", 3, 100, 0)))!.Rows.Should().ContainSingle("товары без своей скидки в отчёт не попадают").Subject;
        row.WholeReceipt.Should().BeTrue();
        ProductText(row).Should().Be("Скидка на весь чек");
        row.Quantity.Should().BeNull();
        row.Before.Should().Be(500m);
        row.After.Should().Be(450m);
        row.Discount.Should().Be(50m);
        row.Percent.Should().Be(10m);
    }

    [Fact]
    public void LineAndReceiptDiscounts_TogetherEqualReceiptDiscountTotal()
    {
        var r = Sale("1", subtotal: 500m, discount: 50m);
        var rows = Split(r, Detail(Line("Чай", 1, 200, 20), Line("Сахар", 3, 100, 0)))!.Rows;
        rows.Should().HaveCount(2);
        rows.Single(x => !x.WholeReceipt).Discount.Should().Be(20m);
        var whole = rows.Single(x => x.WholeReceipt);
        whole.Discount.Should().Be(30m, "скидка на чек = discount_total − скидки строк");
        whole.Before.Should().Be(480m, "сумма чека после скидок строк");
        whole.After.Should().Be(450m);
        rows.Sum(x => x.Discount).Should().Be(r.Discount);
    }

    /// <summary>Строки настоящего чека NBS (весовой по сумме): 1,409 × 1100, скидка 0,02; и 0,909 × 1100,12 без скидки.</summary>
    [Fact]
    public void WeighedProduct_KeepsGramsAndKopecks()
    {
        var r = Sale("1", subtotal: 2549.91m, discount: 0.02m);
        var detail = Json("""
            {"items":[
              {"product_name":"Алма","quantity":"0.909","price":"1100.12","unit_price":"1100.12","discount":"0.00","line_discount":"0.00","line_total":1000.0,"is_weight":true,"unit":"кг"},
              {"product_name":"Банан","quantity":"1.409","unit_price":"1100.00","discount":"0.02","line_discount":"0.02","line_total":1549.88,"is_weight":true,"unit":"кг"}
            ]}
            """);
        var rows = Split(r, detail)!.Rows;
        var row = rows.Should().ContainSingle("0,909 без скидки в отчёт не идёт, остатка на чек нет").Subject;
        row.Product.Should().Be("Банан");
        row.Quantity.Should().Be(1.409m);
        row.Weighed.Should().BeTrue();
        QuantityText(row).Should().Be("1,409 кг");
        row.Before.Should().Be(1100.00m);
        row.After.Should().Be(1099.99m);
        row.Discount.Should().Be(0.02m);
        row.Percent.Should().Be(0m);
    }

    [Fact]
    public void FullDiscount_Line_And_Receipt_Are100Percent()
    {
        var line = Split(Sale("1", subtotal: 100m, discount: 100m), Detail(Line("Алма", 0.5m, 200, 100, 0m, ",\"is_weight\":true")))!.Rows.Single();
        (line.Before, line.After, line.Discount, line.Percent).Should().Be((200m, 0m, 100m, 100m));

        var whole = Split(Sale("2", subtotal: 100m, discount: 100m), Detail(Line("Сок", 1, 100, 0)))!.Rows.Single();
        (whole.WholeReceipt, whole.Before, whole.After, whole.Discount, whole.Percent).Should().Be((true, 100m, 0m, 100m, 100m));
    }

    /// <summary>Старый весовой чек с «−0,01» в сумме строки (до 1.18.0): цена после — 0, не минус, процент не больше 100.</summary>
    [Fact]
    public void FullDiscount_NegativeKopeckLine_ShowsZeroPrice()
    {
        var row = Split(Sale("1", subtotal: 999.99m, discount: 1000m), Detail(Line("Мясо", 0.909m, 1100.10m, 1000m, -0.01m)))!.Rows.Single(x => !x.WholeReceipt);
        row.After.Should().Be(0m);
        row.Percent.Should().Be(100m);
        row.Discount.Should().Be(1000m, "сумма скидки — как записал сервер");
    }

    /// <summary>Цена строки не сходится с суммой (упаковка: цена за штуку, количество упаковок) — «цена до» из суммы до скидки.</summary>
    [Fact]
    public void PriceBefore_FallsBackToGrossPerQuantity()
    {
        var row = Split(Sale("1", subtotal: 240m, discount: 24m), Detail(Line("Вода", 2, 10, 24, 216m)))!.Rows.Single();
        (row.Before, row.After, row.Percent).Should().Be((120m, 108m, 10m));
    }

    [Fact]
    public void RewrittenReceiptAfterReturn_RemainderIsMarked_NotInventedPrices()
    {
        // Старый чек: сервер убрал возвращённую строку, а скидку и subtotal оставил.
        var r = Sale("1", subtotal: 200m, discount: 20m, status: "partially_returned");
        var rows = Split(r, Detail(Line("Хлеб", 1, 100, 10)))!.Rows;
        var whole = rows.Single(x => x.WholeReceipt);
        whole.Marks.Should().HaveFlag(Mark.LinesChanged).And.HaveFlag(Mark.PartlyReturned);
        (whole.Before, whole.After, whole.Percent).Should().Be(((decimal?)null, (decimal?)null, (decimal?)null));
        whole.Discount.Should().Be(10m);
    }

    [Fact]
    public void LinesAboveReceiptDiscount_ShownAsIs_AndCountedAsMismatch()
    {
        var r = Sale("1", subtotal: 200m, discount: 10m, status: "partially_returned");
        var split = Split(r, Detail(Line("Хлеб", 2, 100, 20)))!;
        split.LinesExceedReceipt.Should().BeTrue();
        split.Rows.Should().ContainSingle().Which.Discount.Should().Be(20m);
        var view = Build(new[] { r }, new Dictionary<string, ReceiptLines> { ["1"] = split }, null, null, Show.All);
        view.Gaps.Mismatched.Should().Be(1);
        view.Totals.Discount.Should().Be(10m, "итог — по чеку сервера");
    }

    [Fact]
    public void DetailWithoutItems_IsUnread_NotZero() => Split(Sale("1", 100m, 10m), Json("{\"id\":\"1\"}")).Should().BeNull();

    // ── Статусы: как соседние отчёты ──

    [Fact]
    public void Totals_MatchCashiersReport_DebtSeparate_CanceledOut_PartialReturnInFull()
    {
        var sales = new[]
        {
            Sale("1", 500m, 50m),
            Sale("2", 300m, 30m, status: "partially_returned"),
            Sale("3", 200m, 20m, status: "debt"),
            Sale("4", 900m, 90m, status: "canceled"),
            Sale("5", 100m, 10m, status: "returned"),
        };
        var lines = Read(sales.Select(s => (s, Detail(Line("Товар", 1, s.Subtotal, 0)))).ToArray());
        var view = Build(sales, lines, null, null, Show.All);

        view.Totals.Discount.Should().Be(80m, "оплаченные и частично возвращённые целиком");
        view.Totals.Receipts.Should().Be(2);
        view.Totals.DebtDiscount.Should().Be(20m);
        view.Totals.DebtReceipts.Should().Be(1);
        view.Totals.OnReceipt.Should().Be(80m);
        view.Totals.OnLines.Should().Be(0m);
        view.Gaps.Dropped.Should().Be(2);
        view.Gaps.DroppedDiscount.Should().Be(100m);
        view.Rows.Select(r => r.Receipt.Id).Should().BeEquivalentTo(new[] { "1", "2", "3" }, "отменённых и возвращённых в строках нет");
        view.Rows.Single(r => r.Receipt.Id == "3").Marks.Should().HaveFlag(Mark.Debt);
        view.Rows.Single(r => r.Receipt.Id == "2").Marks.Should().HaveFlag(Mark.PartlyReturned);

        var cashiers = OwnerReportsMath.ByCashier(sales.Select(s => new OwnerReportsMath.SaleFact(s.At, s.Cashier, s.Total, s.Discount, s.Status)).ToList());
        cashiers.Sum(c => c.DiscountSum).Should().Be(view.Totals.Discount, "та же цифра, что «Кассиры и часы»");
    }

    [Fact]
    public void Filters_Cashier_Product_Kind()
    {
        var a = Sale("1", 500m, 50m, cashier: "Айгуль", hour: 10);
        var b = Sale("2", 300m, 30m, cashier: "Бакыт", hour: 11);
        var lines = Read((a, Detail(Line("Чай зелёный", 1, 200, 20), Line("Сахар", 3, 100, 0))), (b, Detail(Line("Чай чёрный", 3, 100, 5))));
        var all = new[] { a, b };

        Cashiers(all).Should().Equal("Айгуль", "Бакыт");
        Build(all, lines, null, null, Show.All).Rows.Select(r => r.Receipt.Id).Should().Equal("2", "2", "1", "1");

        var cashier = Build(all, lines, "Бакыт", null, Show.All);
        cashier.Totals.Discount.Should().Be(30m);
        cashier.Totals.FromRows.Should().BeFalse();

        var product = Build(all, lines, null, "  чай ", Show.All);
        product.Rows.Should().HaveCount(2).And.OnlyContain(r => !r.WholeReceipt, "у скидки на весь чек нет товара");
        product.Totals.Discount.Should().Be(25m);
        product.Totals.FromRows.Should().BeTrue();

        var whole = Build(all, lines, null, null, Show.Receipt);
        whole.Rows.Should().OnlyContain(r => r.WholeReceipt);
        whole.Totals.Discount.Should().Be(55m);

        var onLines = Build(all, lines, null, null, Show.Lines);
        onLines.Rows.Should().OnlyContain(r => !r.WholeReceipt);
        onLines.Totals.Discount.Should().Be(25m);
    }

    [Fact]
    public void Bonuses_AreInsideReceiptDiscount_AndNamed()
    {
        var r = Sale("1", 500m, 70m, bonus: 40m);
        var view = Build(new[] { r }, Read((r, Detail(Line("Чай", 5, 100, 0)))), null, null, Show.All);
        view.Totals.Discount.Should().Be(70m);
        view.Totals.Bonus.Should().Be(40m);
        view.Rows.Single().Marks.Should().HaveFlag(Mark.Bonus);
    }

    // ── Список чеков и составы ──

    [Fact]
    public void Parse_ReadsServerFields_SkipsDraftsAndOtherDays()
    {
        var row = Json("""{"id":"a1","number":2204,"status":"PAID","subtotal":"500.00","discount_total":"50.00","total":"450.00","created_at":"2026-12-04T10:15:00+06:00","user_display":"Айгуль","client_name":"Азамат","bonus_used":"5.00"}""");
        var r = Parse(row, Day.AddDays(-1), Day.AddDays(2))!;
        (r.Number, r.Status, r.Subtotal, r.Discount, r.Total, r.BonusUsed, r.Cashier, r.Client).Should().Be(("2204", "paid", 500m, 50m, 450m, 5m, "Айгуль", "Азамат"));
        Parse(Json("""{"id":"a2","status":"new","discount_total":"5","created_at":"2026-12-04T10:15:00+06:00"}"""), Day.AddDays(-1), Day.AddDays(2)).Should().BeNull();
        Parse(row, Day.AddDays(5), Day.AddDays(6)).Should().BeNull();
    }

    [Fact]
    public async Task LoadReceipts_KeepsOnlyDiscounted_StopsOnRepeatedPage()
    {
        var page = Enumerable.Range(1, ListPageSize)
            .Select(i => Json($"{{\"id\":\"s{i}\",\"status\":\"paid\",\"discount_total\":\"{(i % 4 == 0 ? 10 : 0)}\",\"created_at\":\"2026-12-04T12:00:00\"}}")).ToList();
        var asked = 0;
        var result = await LoadReceiptsAsync((_, _) =>
        {
            asked++;
            return Task.FromResult<IReadOnlyList<JsonElement>>(page);
        }, Day, Day, CancellationToken.None);
        asked.Should().BeInRange(2, 1 + SalesListPager.MaxParallel, "повтор последней страницы — конец списка (2026-12-19: страницы идут волнами, лишние запросы за концом допустимы)");
        result.Checked.Should().Be(ListPageSize);
        result.Receipts.Should().HaveCount(ListPageSize / 4);
        result.Truncated.Should().BeFalse();
    }

    private static List<Receipt> Many(int count) => Enumerable.Range(1, count).Select(i => Sale(i.ToString(), 100m, 10m) with { At = Day.AddMinutes(i) }).ToList();

    [Fact]
    public async Task LoadLines_Limit_ReadsNewest_AndSaysHowManyLeft()
    {
        var sales = Many(10);
        var load = await LoadLinesAsync(sales, (_, _) => Task.FromResult(Detail(Line("Х", 1, 100, 10))), CancellationToken.None, limit: 4);
        load.Wanted.Should().Be(10);
        load.OverLimit.Should().Be(6);
        load.Lines.Keys.Should().BeEquivalentTo(new[] { "10", "9", "8", "7" });
        var view = Build(sales, load.Lines, null, null, Show.All);
        view.Totals.Discount.Should().Be(100m, "«Скидок всего» — по списку чеков, даже если составы прочитаны не все");
        view.Totals.OnLines.Should().Be(40m);
        view.Gaps.Unread.Should().Be(6);
        view.Gaps.UnreadDiscount.Should().Be(60m);
    }

    [Fact]
    public async Task LoadLines_NoConnection_GivesUp_InsteadOfAskingForEveryReceipt()
    {
        var asked = 0;
        var load = await LoadLinesAsync(Many(200), (_, _) =>
        {
            Interlocked.Increment(ref asked);
            return Task.FromException<JsonElement>(new HttpRequestException("нет связи"));
        }, CancellationToken.None);
        load.GaveUp.Should().BeTrue();
        load.Lines.Should().BeEmpty();
        asked.Should().BeLessThan(30);
    }

    [Fact]
    public async Task LoadLines_Cancel_KeepsWhatWasRead()
    {
        using var cts = new CancellationTokenSource();
        var asked = 0;
        var load = await LoadLinesAsync(Many(50), async (_, ct) =>
        {
            if (Interlocked.Increment(ref asked) > 5)
            {
                cts.Cancel();
                await Task.Delay(Timeout.Infinite, ct);
            }
            return Detail(Line("Х", 1, 100, 10));
        }, cts.Token);
        load.Cancelled.Should().BeTrue();
        load.Lines.Count.Should().BeInRange(1, 5);
        load.Wanted.Should().Be(50);
    }

    [Fact]
    public async Task LoadLines_SkipsCanceledReceipts()
    {
        var sales = new[] { Sale("1", 100m, 10m, status: "canceled"), Sale("2", 100m, 0m), Sale("3", 100m, 10m, status: "debt") };
        var load = await LoadLinesAsync(sales, (_, _) => Task.FromResult(Detail(Line("Х", 1, 100, 10))), CancellationToken.None);
        load.Lines.Keys.Should().Equal("3");
    }

    // ── Excel ──

    [Fact]
    public void ExportTable_DebtInOwnColumn_TotalsMatchTiles_AndFileIsWritten()
    {
        var paid = Sale("1", 500m, 50m, client: "Азамат");
        var debt = Sale("2", 200m, 20m, status: "debt");
        var view = Build(new[] { paid, debt }, Read((paid, Detail(Line("Чай", 5, 100, 20))), (debt, Detail(Line("Сок", 2, 100, 20)))), null, null, Show.All);
        var table = ExportTable(view, Day, Day, "неполный: нет строк по чекам — 1");

        table.Period.Should().Contain("04.12.2026").And.Contain("неполный");
        var discount = table.Columns.ToList().FindIndex(c => c.Title.StartsWith("Скидка, "));
        var inDebt = table.Columns.ToList().FindIndex(c => c.Title.StartsWith("Скидка в долг"));
        discount.Should().BeGreaterThan(0);
        inDebt.Should().BeGreaterThan(discount);
        table.Rows.Should().HaveCount(3).And.OnlyContain(r => r.Length == table.Columns.Count);
        table.Rows.Sum(r => (decimal?)r[discount] ?? 0m).Should().Be(view.Totals.Discount);
        table.Rows.Sum(r => (decimal?)r[inDebt] ?? 0m).Should().Be(view.Totals.DebtDiscount);

        var path = Path.Combine(Path.GetTempPath(), "nurmarket-tests", $"discounts-{Guid.NewGuid():N}.xlsx");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            SectionTableExport.ExportToExcel(path, table, "Тест");
            new FileInfo(path).Length.Should().BeGreaterThan(1000);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
