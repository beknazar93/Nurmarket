using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-23 (шестой аудит программы владельца, «что нужно для 9»): мясо «По дням» — таймаут на чек, прогресс «N из M», частичный результат при остановке;
/// общий кэш pnl с одним запросом на всех; «Финансы» — валовая и чистая из одного отчёта; топ касс по сети без долга и по id; «Зарплата от прибыли» без opex;
/// пирог остатков по сомам; «—» у возвратов, сверка ok:false без diff, ранжирование поиска меню; выгрузки ABC×XYZ и партий.</summary>
public sealed class OwnerAudit2312Round6Tests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static MeatCarcassSaleInput Sale(int i) => new(new DateTime(2026, 12, 20).AddMinutes(i), Json("""{"items":[]}"""));

    // ------------------------------------------------------------------ п. 1: мясо «По дням»

    private sealed class Progress : IProgress<(int Done, int Total)>
    {
        public readonly List<(int Done, int Total)> Seen = new();
        public void Report((int Done, int Total) value)
        {
            lock (Seen)
                Seen.Add(value);
        }
    }

    [Fact]
    public async Task DaysFetch_ReportsProgress_NOfM_AndKeepsOrder()
    {
        var progress = new Progress();
        var got = await MeatCarcassDaysFetch.RunAsync(Enumerable.Range(0, 10).ToList(), (i, _) => Task.FromResult<MeatCarcassSaleInput?>(Sale(i)), 3, TimeSpan.FromSeconds(5), progress, CancellationToken.None);
        got.Sales.Should().HaveCount(10);
        got.Sales.Select(s => s.SoldAtLocal.Minute).Should().Equal(Enumerable.Range(0, 10), "порядок чеков — как в списке");
        got.Failed.Should().Be(0);
        got.Interrupted.Should().BeFalse();
        got.Planned.Should().Be(10);
        progress.Seen.Should().Contain((0, 10)).And.Contain((10, 10));
        progress.Seen.Select(p => p.Total).Should().OnlyContain(t => t == 10);
    }

    [Fact]
    public async Task DaysFetch_TimeoutIsPerReceipt_SlowReceiptSkipped_OthersLoaded()
    {
        var got = await MeatCarcassDaysFetch.RunAsync(Enumerable.Range(0, 6).ToList(), async (i, t) =>
        {
            if (i == 2)
                await Task.Delay(TimeSpan.FromSeconds(30), t); // висит — сработает таймаут одного чека
            return (MeatCarcassSaleInput?)Sale(i);
        }, 3, TimeSpan.FromMilliseconds(200), null, CancellationToken.None);
        got.Sales.Should().HaveCount(5, "один медленный чек не обрывает всю загрузку");
        got.Failed.Should().Be(1);
        got.Interrupted.Should().BeFalse();
    }

    [Fact]
    public async Task DaysFetch_Cancel_ReturnsAlreadyLoaded_MarkedInterrupted()
    {
        using var cts = new CancellationTokenSource();
        var loaded = 0;
        var got = await MeatCarcassDaysFetch.RunAsync(Enumerable.Range(0, 100).ToList(), async (i, t) =>
        {
            if (Interlocked.Increment(ref loaded) == 7)
                cts.Cancel();
            await Task.Delay(5, t);
            return (MeatCarcassSaleInput?)Sale(i);
        }, 3, TimeSpan.FromSeconds(5), null, cts.Token);
        got.Interrupted.Should().BeTrue();
        got.Sales.Count.Should().BeGreaterThan(0).And.BeLessThan(100, "показывается уже скачанное, а не пусто и не всё");
        got.Planned.Should().Be(100);
        got.Failed.Should().Be(0, "отменённые чеки — не «не загружено»");
    }

    [Fact]
    public async Task DaysFetch_ManyFailuresInARow_IsConnectionBreak_StopsEarly()
    {
        var calls = 0;
        var got = await MeatCarcassDaysFetch.RunAsync(Enumerable.Range(0, 200).ToList(), (i, _) =>
        {
            Interlocked.Increment(ref calls);
            return i < 5 ? Task.FromResult<MeatCarcassSaleInput?>(Sale(i)) : throw new HttpRequestException("нет связи");
        }, 1, TimeSpan.FromSeconds(5), null, CancellationToken.None);
        got.Interrupted.Should().BeTrue();
        got.Sales.Should().HaveCount(5);
        calls.Should().BeLessThan(200, "после обрыва связи остальные чеки не дёргаются");
    }

    [Fact]
    public void DaysRecord_CarriesInterruptedAndPlanned()
    {
        var d = MeatCarcassDaysBuilder.Build([Sale(1)], ["ТУША-1"], true) with { Interrupted = true, Planned = 40 };
        d.SalesRead.Should().Be(1);
        d.Interrupted.Should().BeTrue();
        d.Planned.Should().Be(40);
    }

    // ------------------------------------------------------------------ п. 2: общий кэш pnl

    [Fact]
    public async Task SharedCache_SameKeyAtOnce_OneRequest_ThenFreshFor60s_ClearRefetches()
    {
        var now = new DateTime(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);
        var cache = new SharedRequestCache<int>(TimeSpan.FromSeconds(60), utcNow: () => now);
        var calls = 0;
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> Load(CancellationToken _)
        {
            Interlocked.Increment(ref calls);
            return gate.Task;
        }

        var waits = Enumerable.Range(0, 6).Select(_ => cache.GetAsync("2026-12-01|2026-12-23", Load, TimeSpan.FromSeconds(60), CancellationToken.None)).ToList();
        gate.SetResult(42);
        (await Task.WhenAll(waits)).Should().OnlyContain(v => v == 42);
        calls.Should().Be(1, "шесть мест ждут один общий запрос");

        now = now.AddSeconds(59);
        (await cache.GetAsync("2026-12-01|2026-12-23", _ => Task.FromResult(7), TimeSpan.FromSeconds(60), CancellationToken.None)).Should().Be(42, "младше 60 с — из кэша");
        now = now.AddSeconds(2);
        (await cache.GetAsync("2026-12-01|2026-12-23", _ => Task.FromResult(7), TimeSpan.FromSeconds(60), CancellationToken.None)).Should().Be(7, "старше 60 с — заново");

        cache.Clear(); // F5 / «Обновить»
        (await cache.GetAsync("2026-12-01|2026-12-23", _ => Task.FromResult(8), TimeSpan.FromSeconds(60), CancellationToken.None)).Should().Be(8);
        (await cache.GetAsync("2026-11-01|2026-11-30", _ => Task.FromResult(9), TimeSpan.FromSeconds(60), CancellationToken.None)).Should().Be(9, "другой период — другой ключ");
    }

    [Fact]
    public async Task SharedCache_FailedRequest_NotCached()
    {
        var cache = new SharedRequestCache<int>(TimeSpan.FromSeconds(60));
        var act = () => cache.GetAsync("k", _ => Task.FromException<int>(new HttpRequestException("500")), TimeSpan.FromSeconds(5), CancellationToken.None);
        await act.Should().ThrowAsync<HttpRequestException>();
        await Task.Delay(50);
        (await cache.GetAsync("k", _ => Task.FromResult(5), TimeSpan.FromSeconds(5), CancellationToken.None)).Should().Be(5);
    }

    [Fact]
    public async Task SharedCache_CallerCancel_DoesNotCancelSharedRequest()
    {
        var cache = new SharedRequestCache<int>(TimeSpan.FromSeconds(60));
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();
        var first = cache.GetAsync("k", _ => gate.Task, TimeSpan.FromSeconds(5), cts.Token);
        var second = cache.GetAsync("k", _ => Task.FromResult(-1), TimeSpan.FromSeconds(5), CancellationToken.None);
        cts.Cancel();
        await first.Invoking(t => t).Should().ThrowAsync<OperationCanceledException>();
        gate.SetResult(11);
        (await second).Should().Be(11, "отмена одного окна не обрывает общий запрос для остальных");
    }

    [Fact]
    public void PnlKey_SamePeriodWithPeriodStartAliases_IsSameKey_OtherFiltersDiffer()
    {
        var a = PnlCache.Key("token", PnlCache.Query(new DateTime(2026, 12, 1), new DateTime(2026, 12, 23)));
        var b = PnlCache.Key("token", new Dictionary<string, string> { ["date_from"] = "2026-12-01", ["date_to"] = "2026-12-23", ["period_start"] = "2026-12-01", ["period_end"] = "2026-12-23" });
        var c = PnlCache.Key("token", new Dictionary<string, string> { ["date_from"] = "2026-12-01", ["date_to"] = "2026-12-23", ["branch"] = "2" });
        var other = PnlCache.Key("other-company-token", PnlCache.Query(new DateTime(2026, 12, 1), new DateTime(2026, 12, 23)));
        b.Should().Be(a, "«По категориям» шлёт тот же период двумя наборами имён");
        c.Should().NotBe(a, "другой фильтр — другой ключ");
        other.Should().NotBe(a, "другой вход — другой ключ");
    }

    // ------------------------------------------------------------------ п. 3: «Финансы»

    [Fact]
    public void FinanceTiles_GrossAndNetFromPnl_NetNeverAboveGrossBecauseOfDebt()
    {
        // оплаченные чеки дали валовую 1 000, а в pnl (с долгом) валовая 1 300, расходы 300, operating_profit 1 000
        var t = OwnerReportRules.FinanceProfit(1000m, 300m, 1300m, 1000m, 5000m);
        t.FromPnl.Should().BeTrue();
        t.Gross.Should().Be(1300m);
        t.Net.Should().Be(1000m);
        t.Net.Should().BeLessThanOrEqualTo(t.Gross!.Value, "чистая из того же отчёта при расходах ≥ 0 не больше валовой");
        t.Margin.Should().Be(26m);
        t.Note.Should().Contain("1\u00a0000").And.Contain("оплаченным");

        var noOp = OwnerReportRules.FinanceProfit(1000m, 300m, 1300m, null, null);
        noOp.Net.Should().Be(1000m, "нет operating_profit — валовая pnl − расходы");

        var same = OwnerReportRules.FinanceProfit(1300m, 300m, 1300m, 1000m, 5000m);
        same.Note.Should().BeNull("цифры совпали — без подписи");
    }

    [Fact]
    public void FinanceTiles_NoPnlGross_OldRuleWithReconcileNote_UnknownGrossIsDash()
    {
        var t = OwnerReportRules.FinanceProfit(1000m, 300m, null, 850m, null);
        t.FromPnl.Should().BeFalse();
        t.Gross.Should().Be(1000m);
        t.Net.Should().Be(850m);
        t.Note.Should().NotBeNull("разница объяснена строкой сверки");
        OwnerReportRules.FinanceProfit(null, 300m, null, 850m, null).Net.Should().BeNull("валовая неизвестна — «—»");
    }

    // ------------------------------------------------------------------ п. 4: топ касс по сети

    [Fact]
    public void LanTop_ExcludesDebtAndReturns_GroupsById_NotByName()
    {
        OwnerReportRules.LanTopLine L(string? id, string name, decimal q, decimal sum) => new(id, name, q, sum);
        var top = OwnerReportRules.LanTopProducts(
        [
            (300m, "cash", new[] { L("p1", "Хлеб", 2, 100), L("p2", "Хлеб", 1, 200) }),
            (500m, "debt", new[] { L("p1", "Хлеб", 10, 500) }),
            (-100m, "cash", new[] { L("p1", "Хлеб", -2, -100) }),
            (80m, "card", new[] { L("p1", "Хлеб белый", 1, 50), L(null, "Пакет", 1, 30) }),
        ]);
        top.Should().HaveCount(3, "два разных товара с одним названием не сливаются; товар без id — по названию");
        var p1 = top.Single(g => g.ProductId == "p1");
        p1.Sold.Should().Be(3m, "долг и возврат не входят");
        p1.Revenue.Should().Be(150m);
        p1.Name.Should().Be("Хлеб", "переименованный товар остаётся одной строкой");
        top.Single(g => g.ProductId == "p2").Revenue.Should().Be(200m);
        top.Single(g => g.ProductId is null).Name.Should().Be("Пакет");
    }

    // ------------------------------------------------------------------ п. 5: «Зарплата от прибыли»

    [Fact]
    public void ProfitReport_NoOpexAndNoOperatingProfit_OpexUnknown_MoneyIsDecimal()
    {
        var none = ProfitReport.Parse(Json("""{"revenue":"10000.10","cogs":"6000.05","gross_profit":"4000.05"}"""), null)!;
        none.OpexKnown.Should().BeFalse("без opex чистая молча равнялась бы валовой");
        none.Gross.Should().Be(4000.05m);
        none.Revenue.Should().Be(10000.10m, "деньги — decimal без двоичных хвостов");

        ProfitReport.Parse(Json("""{"revenue":"10000","cogs":"6000","opex":{}}"""), null)!.OpexKnown.Should().BeFalse("пустой блок opex — тоже неизвестно");
        ProfitReport.Parse(Json("""{"revenue":"10000","cogs":"6000","opex":{"total":"1500"}}"""), null)!.Net.Should().Be(2500m);
        ProfitReport.Parse(Json("""{"revenue":"10000","cogs":"6000","opex":{"total":"1500"}}"""), null)!.OpexKnown.Should().BeTrue();
        ProfitReport.Parse(Json("""{"revenue":"10000","cogs":"6000","operating_profit":"2100"}"""), null)!.OpexKnown.Should().BeTrue("операционная прибыль сервера есть");
    }

    [Fact]
    public void ProfitPay_UsesNetProfit_OnlyForNetSchemes()
    {
        var shop = new ProfitPayShopSettings();
        shop.Pool.Base = ProfitPayBase.Margin;
        var margin = new ProfitPayScheme { UserId = "a", Scope = ProfitPayScope.Own, Rule = new ProfitPayRule { Base = ProfitPayBase.Margin, Percent = 5 } };
        var net = new ProfitPayScheme { UserId = "b", Scope = ProfitPayScope.Shop, Rule = new ProfitPayRule { Base = ProfitPayBase.NetProfit, Percent = 5 } };
        var pool = new ProfitPayScheme { UserId = "c", Scope = ProfitPayScope.Pool };
        ProfitPayCalculator.UsesNetProfit(shop, [margin]).Should().BeFalse("«от маржи» считается и без расходов");
        ProfitPayCalculator.UsesNetProfit(shop, [margin, net]).Should().BeTrue();
        ProfitPayCalculator.UsesNetProfit(shop, [pool]).Should().BeFalse();
        shop.Pool.Base = ProfitPayBase.NetProfit;
        ProfitPayCalculator.UsesNetProfit(shop, [pool]).Should().BeTrue("пул от чистой прибыли");
        net.Rule.Base = ProfitPayBase.None; // выключенная схема (Active = Base != None)
        shop.Pool.Base = ProfitPayBase.Margin;
        ProfitPayCalculator.UsesNetProfit(shop, [net]).Should().BeFalse("выключенная схема не в счёт");
    }

    // ------------------------------------------------------------------ п. 7: пирог остатков

    [Fact]
    public void StockPie_ByValueInSom_UnitsNotMixed_SmallWeightNotZero()
    {
        var r = StockValuePie.Build(
        [
            new("Мясо", 0.4, true, 800),    // 320 сом
            new("Сахар", 50, false, 100),   // 5 000 сом
            new("Соль", 3, false, 30),      // 90 сом
            new("Фарш", 2.5, true, 600),    // 1 500 сом
            new("Без цены", 10, false, 0),
            new("Нет остатка", 0, false, 100),
        ], 2, "кг", "шт", "Остальные товары");
        r.Slices.Select(s => s.Label).Should().Equal("Сахар", "Фарш", "Остальные товары");
        r.Slices[0].Value.Should().Be(5000);
        r.Slices[0].Caption.Should().Contain("50 шт");
        r.Slices[1].Caption.Should().Contain("2,5 кг");
        var others = r.Slices[2];
        others.Value.Should().Be(410);
        others.Caption.Should().Contain("3 шт").And.Contain("0,4 кг", "0,4 кг не превращается в «0»; у «Остальных» — единицы");
        r.NoPrice.Should().Be(1);
    }

    // ------------------------------------------------------------------ п. 8: возвраты, сверка, поиск меню

    [Fact]
    public void LocalReturnsTile_EmptyOrUnknownIsDash_LocalIsApproxThisTill()
    {
        OwnerReportRules.LocalReturnsTileText(null).Should().Be("—");
        OwnerReportRules.LocalReturnsTileText(0m).Should().Be("—", "пустой журнал владельца — не «0,00 сом»");
        OwnerReportRules.LocalReturnsTileText(1250m).Should().StartWith("≈ ").And.Contain("1\u00a0250").And.Contain("(эта касса)");
    }

    [Theory]
    [InlineData("""{"ok":true}""", true)]
    [InlineData("""{"ok":false,"diff":"0.00"}""", true)]
    [InlineData("""{"ok":false,"diff":0.004}""", true)]
    [InlineData("""{"ok":false}""", false)]
    [InlineData("""{"ok":false,"diff":null}""", false)]
    [InlineData("""{"ok":false,"diff":"12.50"}""", false)]
    [InlineData("""{"ok":false,"diff":"0","examples":["s1"]}""", false)]
    [InlineData("""{"diff":"0"}""", true)]
    public void ReconcileCheck_OkFalseWithoutDiff_IsNotMatch(string json, bool ok) =>
        OwnerReportRules.ReconcileCheckOk(Json(json)).Should().Be(ok);

    [Fact]
    public void NavSearch_EnterPicksBestMatch_NotFirstInMenuOrder()
    {
        var menu = new[] { "Сводка", "Отчёт по ТМЗ", "Касса и смены", "Товары", "Акт сверки с поставщиком" };
        OwnerReportRules.NavSearchBest(menu, x => x, "то").Should().Be("Товары", "название начинается с запроса — раньше слова внутри");
        OwnerReportRules.NavSearchBest(menu, x => x, "смен").Should().Be("Касса и смены", "слово названия начинается с запроса");
        OwnerReportRules.NavSearchBest(menu, x => x, "верк").Should().Be("Акт сверки с поставщиком", "содержит запрос");
        OwnerReportRules.NavSearchRank("Сводка", "св").Should().Be(0);
        OwnerReportRules.NavSearchRank("Отчёт по ТМЗ", "тмз").Should().Be(1);
        OwnerReportRules.NavSearchRank("Зарплата", "плат").Should().Be(2);
        OwnerReportRules.NavSearchRank("Зарплата", "деньги").Should().Be(3, "найден по ключевым словам — в конце");
        OwnerReportRules.NavSearchBest(Array.Empty<string>(), x => x, "а").Should().BeNull();
    }

    // ------------------------------------------------------------------ п. 9: выгрузки

    [Fact]
    public void AbcXyzExport_AllItems_NotFirst40_CellFilter()
    {
        var today = new DateTime(2026, 12, 23);
        var lines = Enumerable.Range(0, 120).SelectMany(p => Enumerable.Range(0, 8).Select(w => ($"p{p}", $"Товар {p}", 1.0, 100.0 + p, today.AddDays(-w * 7))));
        var r = AbcXyz.Compute(lines, today);
        var all = AbcXyz.ExportTable(r, null, today);
        all.Rows.Should().HaveCount(r.Items.Count).And.HaveCountGreaterThan(40);
        var cell = r.Items.First().Cell;
        AbcXyz.ExportTable(r, cell, today).Rows.Should().HaveCount(r.Items.Count(i => i.Cell == cell));
    }

    [Fact]
    public void BatchExport_HidesCostWithoutRight()
    {
        var report = new BatchProfitReport { Rows = [new BatchProfitRow("b1", "7", new DateTime(2026, 12, 1), "ОсОО Мясо", 400m, 2m, 1000m, 800m)] };
        var withCost = BatchProfitText.ExportTable(report, "Говядина", new DateTime(2026, 12, 1), new DateTime(2026, 12, 23), true);
        withCost.Rows.Single()[6].Should().Be(200m);
        var noCost = BatchProfitText.ExportTable(report, "Говядина", new DateTime(2026, 12, 1), new DateTime(2026, 12, 23), false);
        noCost.Rows.Single()[2].Should().BeNull();
        noCost.Rows.Single()[5].Should().BeNull();
        noCost.Rows.Single()[6].Should().BeNull();
        noCost.Rows.Single()[4].Should().Be(1000m);
    }
}
