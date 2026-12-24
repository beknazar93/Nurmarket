using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-19 (аудит 19.12, программа владельца): быстрая и честная загрузка отчётов — страницы по несколько сразу без дублей и пропусков, кэш по периоду, «сначала прошлое»,
/// продажи по товарам с сервера (пополнение, ABC для «Пересчёта дня») с локальной базой как запасным путём. Без сети.</summary>
public sealed class OwnerReportsLoadingTests
{
    private const int Size = 200;

    private static JsonElement Row(int n) => JsonDocument.Parse($"{{\"id\":\"s{n}\",\"status\":\"paid\"}}").RootElement.Clone();

    /// <summary>Страница k (с 1) списка из <paramref name="total"/> чеков, по Size на страницу.</summary>
    private static IReadOnlyList<JsonElement> PageOf(int k, int total) =>
        Enumerable.Range((k - 1) * Size + 1, Math.Max(0, Math.Min(Size, total - (k - 1) * Size))).Select(Row).ToList();

    private static string Id(JsonElement row) => row.GetProperty("id").GetString()!;

    // ── SalesListPager ──

    [Fact]
    public async Task Pager_StitchesPages_NoDuplicatesNoGaps_InOrder()
    {
        var total = Size * 6 + 37;
        var loaded = await SalesListPager.LoadAsync((k, _) => Task.FromResult(PageOf(k, total)), Size, 60, CancellationToken.None);
        loaded.Truncated.Should().BeFalse();
        loaded.Rows.Select(Id).Should().Equal(Enumerable.Range(1, total).Select(i => "s" + i), "каждый чек ровно один раз и по порядку");
    }

    [Fact]
    public async Task Pager_ServerShiftsPages_DuplicatesDropped_NothingLost()
    {
        // Пока листали, пришла новая продажа: каждая следующая страница начинается с 5 чеков предыдущей.
        var total = Size * 4 + 10;
        IReadOnlyList<JsonElement> Shifted(int k)
        {
            var start = (k - 1) * (Size - 5) + 1;
            return start > total ? new List<JsonElement>() : Enumerable.Range(start, Math.Min(Size, total - start + 1)).Select(Row).ToList();
        }
        var loaded = await SalesListPager.LoadAsync((k, _) => Task.FromResult(Shifted(k)), Size, 60, CancellationToken.None);
        loaded.Rows.Select(Id).Distinct().Should().HaveCount(loaded.Rows.Count, "повторов нет");
        loaded.Rows.Select(Id).Should().Contain(Enumerable.Range(1, total).Select(i => "s" + i), "ничего не потеряно");
    }

    [Fact]
    public async Task Pager_ServerRepeatsLastPage_Stops()
    {
        var total = Size * 2;
        var asked = 0;
        var loaded = await SalesListPager.LoadAsync((k, _) =>
        {
            Interlocked.Increment(ref asked);
            return Task.FromResult(PageOf(Math.Min(k, 2), total)); // за последней страницей — повтор последней
        }, Size, 60, CancellationToken.None);
        loaded.Rows.Should().HaveCount(total);
        loaded.Truncated.Should().BeFalse();
        asked.Should().BeLessThanOrEqualTo(1 + SalesListPager.MaxParallel);
    }

    [Fact]
    public async Task Pager_AtMostFourAtOnce_AndReallyParallel()
    {
        int running = 0, peak = 0;
        var total = Size * 20;
        var loaded = await SalesListPager.LoadAsync(async (k, _) =>
        {
            var now = Interlocked.Increment(ref running);
            int seen;
            while ((seen = Volatile.Read(ref peak)) < now && Interlocked.CompareExchange(ref peak, now, seen) != seen) { }
            await Task.Delay(20);
            Interlocked.Decrement(ref running);
            return PageOf(k, total);
        }, Size, 60, CancellationToken.None, parallel: 99);
        loaded.Rows.Should().HaveCount(total);
        peak.Should().BeInRange(2, SalesListPager.MaxParallel, "страницы идут волнами, но не больше четырёх сразу");
    }

    [Fact]
    public async Task Pager_AllPagesFull_ReportsTruncated_WithExactLimit()
    {
        var loaded = await SalesListPager.LoadAsync((k, _) => Task.FromResult(PageOf(k, Size * 100)), Size, 10, CancellationToken.None);
        loaded.Truncated.Should().BeTrue("упёрлись в предел страниц — это надо сказать, а не тихо оборвать");
        loaded.Rows.Should().HaveCount(Size * 10);
        loaded.Rows.Select(Id).Distinct().Should().HaveCount(Size * 10);
        SalesListPager.TruncatedNote(Size * 10).Should().Contain((Size * 10).ToString("N0"));
    }

    [Fact]
    public async Task Pager_PageBeyondEndFails_IsIgnored_ButNeededPageFailureIsNot()
    {
        var total = Size + 30; // конец списка — на странице 2; страницы 3 и 4 той же волны сервер отвергает
        var loaded = await SalesListPager.LoadAsync((k, _) => k <= 2 ? Task.FromResult(PageOf(k, total)) : Task.FromException<IReadOnlyList<JsonElement>>(new HttpRequestException("404")),
            Size, 60, CancellationToken.None);
        loaded.Rows.Should().HaveCount(total);

        var act = async () => await SalesListPager.LoadAsync((k, _) => k == 2 ? Task.FromException<IReadOnlyList<JsonElement>>(new HttpRequestException("нет связи")) : Task.FromResult(PageOf(k, Size * 5)),
            Size, 60, CancellationToken.None);
        await act.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task Pager_Cancel_Throws()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var act = async () => await SalesListPager.LoadAsync((k, _) => Task.FromResult(PageOf(k, Size * 5)), Size, 60, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ── DiscountReport: загрузка списка ──

    [Fact]
    public async Task DiscountReceipts_ParallelPages_AllDiscountedFound_NoDoubles()
    {
        var total = DiscountReport.ListPageSize * 5 + 11;
        JsonElement Receipt(int i) => JsonDocument.Parse($"{{\"id\":\"d{i}\",\"status\":\"paid\",\"discount_total\":\"{(i % 3 == 0 ? 5 : 0)}\",\"created_at\":\"2026-12-04T12:00:00\"}}").RootElement.Clone();
        var day = new DateTime(2026, 12, 4);
        var result = await DiscountReport.LoadReceiptsAsync((k, _) => Task.FromResult<IReadOnlyList<JsonElement>>(
            Enumerable.Range((k - 1) * DiscountReport.ListPageSize + 1, Math.Max(0, Math.Min(DiscountReport.ListPageSize, total - (k - 1) * DiscountReport.ListPageSize))).Select(Receipt).ToList()),
            day, day, CancellationToken.None);
        result.Checked.Should().Be(total);
        result.Receipts.Should().HaveCount(total / 3);
        result.Receipts.Select(r => r.Id).Distinct().Should().HaveCount(result.Receipts.Count);
        result.Truncated.Should().BeFalse();
    }

    [Fact]
    public async Task DiscountReceipts_Cached10Minutes_FreshSkipsCache()
    {
        var day = new DateTime(2031, 3, 3); // период, которого нет у других тестов (кэш общий на процесс)
        var asked = 0;
        Task<IReadOnlyList<JsonElement>> Page(int k, CancellationToken _)
        {
            Interlocked.Increment(ref asked);
            return Task.FromResult<IReadOnlyList<JsonElement>>(k == 1
                ? new List<JsonElement> { JsonDocument.Parse("{\"id\":\"c1\",\"status\":\"paid\",\"discount_total\":\"7\",\"created_at\":\"2031-03-03T10:00:00\"}").RootElement.Clone() }
                : new List<JsonElement>());
        }
        var first = await DiscountReport.LoadReceiptsCachedAsync(Page, day, day, CancellationToken.None);
        var afterFirst = asked;
        var second = await DiscountReport.LoadReceiptsCachedAsync(Page, day, day, CancellationToken.None);
        asked.Should().Be(afterFirst, "второй раз — из памяти, на сервер не ходили");
        second.Receipts.Should().BeEquivalentTo(first.Receipts);
        await DiscountReport.LoadReceiptsCachedAsync(Page, day, day, CancellationToken.None, fresh: true);
        asked.Should().BeGreaterThan(afterFirst, "«Обновить» читает заново");
    }

    // ── ReportCache / StaleFirst ──

    [Fact]
    public void ReportCache_FreshWithinTtl_StaleKeptForShowing_OldestEvicted()
    {
        var now = new DateTime(2026, 12, 19, 10, 0, 0, DateTimeKind.Utc);
        var cache = new ReportCache<int>(TimeSpan.FromMinutes(10), 2, () => now);
        cache.Set("a", 1);
        now = now.AddMinutes(9);
        cache.TryGet("a", out var v).Should().BeTrue();
        v.Should().Be(1);
        now = now.AddMinutes(2);
        cache.TryGet("a", out _).Should().BeFalse("старше 10 минут — не свежее");
        cache.TryGetAny("a", out var old, out var at).Should().BeTrue("но показать прошлое можно");
        old.Should().Be(1);
        at.Should().Be(new DateTime(2026, 12, 19, 10, 0, 0, DateTimeKind.Utc));
        cache.Set("b", 2);
        now = now.AddSeconds(1);
        cache.Set("c", 3);
        cache.TryGetAny("a", out _, out _).Should().BeFalse("ёмкость 2 — вытеснена самая старая");
        cache.TryGetAny("c", out _, out _).Should().BeTrue();
    }

    [Fact]
    public async Task StaleFirst_ShowsPastImmediately_ThenFresh()
    {
        var cache = new ReportCache<string>(TimeSpan.FromMinutes(5));
        cache.Set("k", "старый");
        var shown = new List<string>();
        var gate = new TaskCompletionSource<string>();
        var task = StaleFirst.LoadAsync(cache, "k", _ => gate.Task, shown.Add, CancellationToken.None);
        shown.Should().Equal("старый");
        task.IsCompleted.Should().BeFalse("свежий ещё грузится — прошлый уже на экране");
        gate.SetResult("новый");
        var result = await task;
        result.Should().Be(new StaleFirst.Result<string>("новый", false, false));
        cache.TryGetAny("k", out var now, out _).Should().BeTrue();
        now.Should().Be("новый");
    }

    [Fact]
    public async Task StaleFirst_LoadFails_KeepsPast_NoPast_Throws()
    {
        var cache = new ReportCache<string>(TimeSpan.FromMinutes(5));
        var first = async () => await StaleFirst.LoadAsync(cache, "k", _ => Task.FromException<string>(new HttpRequestException("нет связи")), null, CancellationToken.None);
        await first.Should().ThrowAsync<HttpRequestException>("прошлого нет — ошибку видит окно, как раньше");

        cache.Set("k", "прошлый");
        var kept = await StaleFirst.LoadAsync(cache, "k", _ => Task.FromException<string>(new HttpRequestException("нет связи")), null, CancellationToken.None);
        kept.Should().Be(new StaleFirst.Result<string>("прошлый", true, true));
    }

    // ── Продажи по товарам с сервера: пополнение и ABC ──

    private static readonly DateTime Today = new(2026, 12, 19);

    private static List<(string ProductId, string ProductName, double Quantity, DateTime SoldAt)> LocalSales(params (string Id, double Qty, int DaysAgo)[] rows) =>
        rows.Select(r => (r.Id, "Товар " + r.Id, r.Qty, DateTime.UtcNow.AddDays(-r.DaysAgo))).ToList();

    private static OwnerProductSales.ServerLoader Server(IReadOnlyList<OwnerProductSales.Line>? answer, Action? asked = null) => (_, _, _) =>
    {
        asked?.Invoke();
        return Task.FromResult(answer);
    };

    [Fact]
    public async Task Restock_Owner_TakesServer_LocalNotTouched()
    {
        var localRead = false;
        var sales = await OwnerProductSales.LoadRestockAsync(true, 30, Today, DateTime.UtcNow,
            Server(new[] { new OwnerProductSales.Line("p1", "Молоко", 90, 4500) }),
            _ => { localRead = true; return LocalSales(("zz", 1, 1)); }, CancellationToken.None);
        localRead.Should().BeFalse("у владельца сначала сервер");
        sales.FromServer.Should().BeTrue();
        sales.SpanDays.Should().Be(30);
        sales.ByProduct["p1"].Quantity.Should().Be(90);
        sales.ByProduct.Should().NotContainKey("zz");
    }

    [Fact]
    public async Task Restock_Owner_ServerSilent_FallsBackToLocal()
    {
        var sales = await OwnerProductSales.LoadRestockAsync(true, 7, Today, DateTime.UtcNow, Server(null),
            _ => LocalSales(("p1", 5, 2), ("p1", 3, 1), ("p2", 1, 1)), CancellationToken.None);
        sales.FromServer.Should().BeFalse();
        sales.ByProduct["p1"].Quantity.Should().Be(8);
        sales.SpanDays.Should().BeApproximately(2, 0.05, "скорость — от первой известной продажи, как раньше");
    }

    [Fact]
    public async Task Restock_Owner_ServerAnswersEmpty_NoFallback()
    {
        var sales = await OwnerProductSales.LoadRestockAsync(true, 30, Today, DateTime.UtcNow, Server(Array.Empty<OwnerProductSales.Line>()),
            _ => LocalSales(("p1", 5, 2)), CancellationToken.None);
        sales.FromServer.Should().BeTrue();
        sales.ByProduct.Should().BeEmpty("сервер ответил: продаж за период нет");
    }

    [Fact]
    public async Task Restock_Kassa_LocalFirst_ServerOnlyWhenLocalEmpty()
    {
        var asked = 0;
        var local = await OwnerProductSales.LoadRestockAsync(false, 30, Today, DateTime.UtcNow, Server(new[] { new OwnerProductSales.Line("p9", "Х", 1, 1) }, () => asked++),
            _ => LocalSales(("p1", 5, 2)), CancellationToken.None);
        local.FromServer.Should().BeFalse();
        asked.Should().Be(0);

        var viaServer = await OwnerProductSales.LoadRestockAsync(false, 30, Today, DateTime.UtcNow, Server(new[] { new OwnerProductSales.Line("p9", "Х", 6, 1) }, () => asked++),
            _ => LocalSales(), CancellationToken.None);
        viaServer.FromServer.Should().BeTrue();
        asked.Should().Be(1);
    }

    [Fact]
    public async Task Restock_LocalDbBroken_IsEmptyForecast_NotCrash()
    {
        var sales = await OwnerProductSales.LoadRestockAsync(true, 30, Today, DateTime.UtcNow, Server(null),
            _ => throw new InvalidOperationException("база не открылась"), CancellationToken.None);
        sales.ByProduct.Should().BeEmpty();
        sales.SpanDays.Should().Be(1.0);
    }

    [Fact]
    public async Task AbcClasses_Owner_FromServerRevenue_80_15_5()
    {
        var lines = new[]
        {
            new OwnerProductSales.Line("a", "Главный", 10, 7000),
            new OwnerProductSales.Line("b", "Средний", 10, 1700),
            new OwnerProductSales.Line("c", "Мелкий", 10, 1000),
            new OwnerProductSales.Line("d", "Совсем мелкий", 10, 300),
        };
        var localRead = false;
        var classes = await OwnerProductSales.LoadAbcClassesAsync(true, Today, Server(lines),
            _ => { localRead = true; return new(); }, CancellationToken.None);
        localRead.Should().BeFalse();
        classes["a"].Should().Be("A");
        classes["b"].Should().Be("A", "до него набрано 70 %, он пересекает 80 % — остаётся в A по правилу «доля ДО позиции»");
        classes["c"].Should().Be("B");
        classes["d"].Should().Be("C");
    }

    [Fact]
    public async Task AbcClasses_ServerSilent_UsesLocalSales()
    {
        var classes = await OwnerProductSales.LoadAbcClassesAsync(true, Today, Server(null), _ => new List<(string, string, double, double, DateTime)>
        {
            // 2026-12-23: даты от зашитого Today, а не от «сейчас» — с 23.12 «сейчас − 3 дня» оказалось позже Today (19.12), и продажи выпадали из периода
            ("a", "Главный", 10, 100, Today.AddDays(-3).AddHours(12).ToUniversalTime()),
            ("b", "Мелкий", 1, 1, Today.AddDays(-3).AddHours(12).ToUniversalTime()),
        }, CancellationToken.None);
        classes["a"].Should().Be("A");
        classes.Should().ContainKey("b");
    }
}
