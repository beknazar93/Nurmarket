using System.Net.Http;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Lan;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-23 (восьмой независимый аудит программы владельца): вид туши кодом; без двойного счёта чеков касс по сети (перечитать отчёт);
/// склад категорий без «родитель + подкатегории» дважды; строки pnl by=category — только если сходятся с итогом; знак отрицательных сумм; список туш в памяти и детали по мере прихода.</summary>
[Collection("MeatCounter")]
public sealed class OwnerAudit2312Round8Tests : IDisposable
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    public OwnerAudit2312Round8Tests() => ResetMeat();

    public void Dispose() => ResetMeat();

    private static void ResetMeat()
    {
        MeatCarcassSource.LoadOverride = null;
        MeatCarcassSource.PageOverride = null;
        MeatCarcassSource.ResetDetailsForTests();
        ServerCarcasses.ResetForTests();
    }

    // ------------------------------------------------------------------ п. 1: kind туши — кодом

    [Fact]
    public void CarcassKind_IsSentAsCode_NotAsInterfaceLabel()
    {
        foreach (var lang in new[] { "ru", "ky", "en", "tr", "uz" })
        {
            _ = lang; // код не зависит от языка интерфейса
            MeatCarcassCreate.KindCode("bull", "").Should().Be("bull");
            MeatCarcassCreate.KindCode("chicken", "мусор").Should().Be("chicken", "свой текст только у «Другое»");
        }
        MeatCarcassCreate.KindCode(CarcassKinds.Other, "  Зубр ").Should().Be("Зубр", "у «Другое» — свой текст владельца");
        MeatCarcassCreate.KindCode(CarcassKinds.Other, new string('К', 80)).Should().HaveLength(CarcassKinds.NameMax);
        MeatCarcassCreate.KindCode("", "Зубр").Should().BeEmpty("вид не выбран — поле не шлётся");
        MeatCarcassCreate.KindCode(null, null).Should().BeEmpty();
    }

    [Fact]
    public void CarcassBody_Shared_HasKindCode()
    {
        var body = MeatCarcassCreate.Body(new MeatCarcassCreateRequest("sup-1", "Бык — Чуйская", 300m, 400m, new DateTime(2026, 12, 24),
            new List<MeatCarcassCreatePart> { new("p1") }, "cash", 0m, null, "cb-1", null,
            Mode: ServerCarcasses.SharedMode, Kind: MeatCarcassCreate.KindCode("bull", "")));
        body["kind"]!.ToString().Should().Be("bull");
        body["mode"]!.ToString().Should().Be(ServerCarcasses.SharedMode);
    }

    // ------------------------------------------------------------------ п. 3 (деньги 2): чек выгружен во время загрузки отчёта

    private static readonly DateTime FetchStarted = new(2026, 12, 23, 12, 0, 5, DateTimeKind.Utc);

    private static LanPeerSale Peer(string key, bool uploadedAtSale, DateTime receivedUtc, DateTime? uploadedReceivedUtc = null, string? serverId = null) => new()
    {
        DeviceId = "till-b",
        Sale = new LanSalePayload { SaleKey = key, Uploaded = uploadedAtSale, ServerSaleId = serverId, Total = 500, PaymentMethod = "cash", CreatedAtUtc = receivedUtc },
        ReceivedAtUtc = receivedUtc,
        UploadedAtUtc = uploadedReceivedUtc,
        UploadedReceivedAtUtc = uploadedReceivedUtc,
    };

    [Fact]
    public void LanSale_UploadedDuringFetch_NotInRecentRows_TriggersServerRecheck()
    {
        var before = FetchStarted.AddSeconds(-30);
        var after = FetchStarted.AddSeconds(2);
        // 5 чеков кассы Б выгружены во время загрузки; среди 8 «Последних продаж» их нет (вытеснены другими кассами)
        var uploadedLate = Enumerable.Range(1, 5).Select(i => Peer("late-" + i, false, before, uploadedReceivedUtc: after, serverId: "s-" + i)).ToList();
        var recent = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "other-1", "other-2" };
        OwnerReportRules.LanNeedsServerRecheck(uploadedLate, hasBase: true, FetchStarted, recent).Should().BeTrue("отчёт мог их уже посчитать — перечитать сервер, а не держать двойной счёт 2 минуты");
        // после перечитывания начало загрузки позже — чеки отсекаются, перечитывать больше нечего
        var refetch = after.AddSeconds(1);
        OwnerReportRules.LanSalesToAdd(uploadedLate, hasBase: true, refetch, recent).Should().BeEmpty();
        OwnerReportRules.LanNeedsServerRecheck(uploadedLate, hasBase: true, refetch, recent).Should().BeFalse();
    }

    [Fact]
    public void LanSale_NoRecheck_ForOfflineOrKnownBeforeOrInReport()
    {
        var before = FetchStarted.AddSeconds(-30);
        var sales = new[]
        {
            Peer("offline", false, before),                                                  // касса без интернета — сервер не видит, добавляем, перечитывать нечего
            Peer("known-before", true, before),                                              // сервер учёл до начала загрузки
            Peer("in-report", true, FetchStarted.AddSeconds(3), serverId: "s-9"),            // позже, но id уже в строках отчёта
        };
        OwnerReportRules.LanNeedsServerRecheck(sales, hasBase: true, FetchStarted, new HashSet<string> { "s-9" }).Should().BeFalse();
        OwnerReportRules.LanNeedsServerRecheck(sales, hasBase: false, FetchStarted).Should().BeFalse("отчёта нет — сверять не с чем");
    }

    // ------------------------------------------------------------------ п. 4 (деньги 3): склад категорий

    private static readonly IReadOnlyList<CategoryAnalyticsData.Node> Tree = new[]
    {
        new CategoryAnalyticsData.Node("dairy", "Молочка", null, 0),
        new CategoryAnalyticsData.Node("milk", "Молоко", "dairy", 1),
        new CategoryAnalyticsData.Node("cheese", "Сыр", "dairy", 1),
    };

    private static JsonElement? Stock(decimal value, params string[] ids)
    {
        var rows = string.Join(",", ids.Select(i => "{\"id\":\"" + i + "\",\"name\":\"" + i + "\",\"quantity\":1}"));
        return Json("{\"cards\":{\"inventory_value\":\"" + value.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\",\"total_stock_quantity\":" + ids.Length
            + "},\"tables\":{\"products_stock\":[" + rows + "]}}");
    }

    [Fact]
    public void StockOfCategories_ParentIncludesChildren_NotCountedTwice()
    {
        var queries = new List<string?> { "dairy", "milk", "cheese" };
        var stocks = new[] { Stock(3000m, "m1", "m2", "c1"), Stock(2000m, "m1", "m2"), Stock(1000m, "c1") };
        CategoryAnalyticsData.DropNestedStocks(queries, stocks, Tree);
        stocks.Count(s => s is not null).Should().Be(1, "сервер по «Молочке» уже отдал молоко и сыр — их ответы в сумму не идут");
        stocks[0].Should().NotBeNull();
    }

    [Fact]
    public void StockOfCategories_ParentWithoutChildren_AllSummed()
    {
        var queries = new List<string?> { "dairy", "milk", "cheese" };
        var stocks = new[] { Stock(500m, "d1"), Stock(2000m, "m1", "m2"), Stock(1000m, "c1") };
        CategoryAnalyticsData.DropNestedStocks(queries, stocks, Tree);
        stocks.Should().OnlyContain(s => s != null, "товары не пересекаются — сервер подкатегории не включает, складываем как раньше");
    }

    // ------------------------------------------------------------------ п. 5 (деньги 4): pnl by=category

    [Fact]
    public void PnlCategories_UsedOnlyWhenRowsMatchTheTotal()
    {
        var flat = Json("""{"revenue":"1000.00","gross_profit":"300.00","by_category":[{"id":"a","name":"A","revenue":"600","gross_profit":"200"},{"id":"b","name":"B","revenue":"400","gross_profit":"100"}]}""");
        CategoryAnalyticsData.CheckedPnlCategories(CategoryAnalyticsData.ParsePnlCategories(flat), flat).Should().HaveCount(2);

        // иерархия: родитель + подкатегории — Σ строк вдвое больше итога → запасной путь ABC
        var nested = Json("""{"revenue":"1000.00","gross_profit":"300.00","by_category":[{"id":"p","name":"P","revenue":"1000","gross_profit":"300"},{"id":"a","name":"A","revenue":"600","gross_profit":"200"},{"id":"b","name":"B","revenue":"400","gross_profit":"100"}]}""");
        CategoryAnalyticsData.CheckedPnlCategories(CategoryAnalyticsData.ParsePnlCategories(nested), nested).Should().BeNull();

        // строки без «Без товара», но вместе с ним сходятся
        var custom = Json("""{"revenue":"1100.00","gross_profit":"350.00","breakdown":{"custom_services":{"revenue":"100","gross_profit":"50"}},"by_category":[{"id":"a","name":"A","revenue":"1000","gross_profit":"300"}]}""");
        CategoryAnalyticsData.CheckedPnlCategories(CategoryAnalyticsData.ParsePnlCategories(custom), custom).Should().HaveCount(1);

        // итога нет — проверить нечем
        var noTotal = Json("""{"by_category":[{"id":"a","name":"A","revenue":"1000","gross_profit":"300"}]}""");
        CategoryAnalyticsData.CheckedPnlCategories(CategoryAnalyticsData.ParsePnlCategories(noTotal), noTotal).Should().BeNull();
    }

    // ------------------------------------------------------------------ п. 6: знак отрицательной суммы

    [Fact]
    public void SignedMoney_NegativeValue_NoDoubleMinus()
    {
        OwnerReportRules.SignedMoney("− ", 123m).Should().Be("− " + MoneyText.Som(123m));
        OwnerReportRules.SignedMoney("− ", -123m).Should().Be("+ " + MoneyText.Som(123m)).And.NotContain("− −");
        OwnerReportRules.SignedMoney("+ ", -5m).Should().Be("− " + MoneyText.Som(5m));
        OwnerReportRules.SignedMoney("− ", null).Should().Be(MoneyText.NotANumber);
    }

    // ------------------------------------------------------------------ п. 9: туши — детали по мере прихода

    [Fact]
    public async Task CarcassReport_ReportsPartialResults_BeforeAllDetails()
    {
        ServerCarcasses.ModuleOverrideForTests = true;
        MeatCarcassSource.LoadOverride = _ => Task.FromResult(Json("""
            [{"id":"c5","number":"ТУША-5","arrived_at":"2026-12-10T08:00:00Z","left":100},
             {"id":"c6","number":"ТУША-6","arrived_at":"2026-12-12T08:00:00Z","left":50}]
            """));
        var release = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        MeatCarcassSource.DetailOverride = (id, _) => id == "c5"
            ? Task.FromResult(Json("""{"id":"c5","number":"ТУША-5","parts":[]}"""))
            : release.Task;
        var partials = new List<MeatCarcassReportInput>();
        var load = MeatCarcassSource.LoadReportAsync(new DateTime(2026, 12, 1), new DateTime(2026, 12, 22), CancellationToken.None, p => { lock (partials) partials.Add(p); });
        for (var i = 0; i < 50 && partials.Count == 0; i++)
            await Task.Delay(20);
        load.IsCompleted.Should().BeFalse("деталь второй туши ещё не пришла");
        lock (partials)
            partials.Should().NotBeEmpty("первую тушу показываем, не дожидаясь остальных").And.Subject.First().Carcasses.Should().HaveCount(2, "вторая — шапкой из списка");
        release.SetException(new HttpRequestException("нет связи"));
        (await load).Carcasses.Should().HaveCount(2);
    }

    [Fact]
    public async Task CarcassList_WithoutOverrides_IsNotCachedAcrossTestOverrides()
    {
        // подмены тестов кэш не используют: новый ответ подмены виден сразу
        ServerCarcasses.ModuleOverrideForTests = true;
        MeatCarcassSource.LoadOverride = _ => Task.FromResult(Json("""[{"id":"c1","number":"1","left":1}]"""));
        (await MeatCarcassSource.LoadAsync(CancellationToken.None))!.Should().HaveCount(1);
        MeatCarcassSource.LoadOverride = _ => Task.FromResult(Json("""[{"id":"c1","number":"1","left":1},{"id":"c2","number":"2","left":1}]"""));
        (await MeatCarcassSource.LoadAsync(CancellationToken.None))!.Should().HaveCount(2);
        MeatCarcassSource.InvalidateList(); // не падает и без кэша
    }
}
