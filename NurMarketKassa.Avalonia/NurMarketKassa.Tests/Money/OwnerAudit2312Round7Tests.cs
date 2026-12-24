using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Lan;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-23 (седьмой независимый аудит программы владельца): «Сводка» без двойного счёта чеков касс по сети и со средним чеком сервера;
/// «Финансы» — валовая и чистая из pnl, когда сводка прибыль не дала; сверка «разница неизвестна»; «Зарплата от прибыли» — схемы «от маржи» при неизвестных
/// расходах, деньги decimal; подписи групп меню в две строки.</summary>
public sealed class OwnerAudit2312Round7Tests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static readonly DateTime FetchStarted = new(2026, 12, 23, 12, 0, 5, DateTimeKind.Utc);

    private static LanPeerSale Peer(string key, bool uploadedAtSale, DateTime receivedUtc, DateTime? uploadedReceivedUtc = null, string? serverId = null) => new()
    {
        DeviceId = "till-a",
        Sale = new LanSalePayload { SaleKey = key, Uploaded = uploadedAtSale, ServerSaleId = serverId, Total = 1000, PaymentMethod = "cash", CreatedAtUtc = receivedUtc },
        ReceivedAtUtc = receivedUtc,
        UploadedAtUtc = uploadedReceivedUtc,
        UploadedReceivedAtUtc = uploadedReceivedUtc,
    };

    // ------------------------------------------------------------------ п. 1: двойной счёт при живой связи

    [Fact]
    public void LanSales_Online_SameRuleAsOffline_NoDoubleCount_NoLoss()
    {
        var before = FetchStarted.AddSeconds(-4);
        var after = FetchStarted.AddSeconds(3);
        var sales = new[]
        {
            Peer("known-before", true, before),                                  // сервер точно учёл к началу загрузки — уже в отчёте
            Peer("offline-not-yet", false, before),                              // касса без интернета — сервер не видит
            Peer("uploaded-late", false, before, uploadedReceivedUtc: after),    // выгружен ПОСЛЕ начала загрузки — в отчёт мог не попасть (раньше пропадал)
            Peer("in-report-by-id", true, after, serverId: "s-77"),              // сообщение «на сервере» пришло позже, но чек уже в «Последних продажах»
        };
        var add = OwnerReportRules.LanSalesToAdd(sales, hasBase: true, FetchStarted, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "s-77" });
        add.Select(s => s.Sale.SaleKey).Should().BeEquivalentTo("offline-not-yet", "uploaded-late");
    }

    [Fact]
    public void LanSales_NoReport_AllAdded()
    {
        var sales = new[] { Peer("a", true, FetchStarted.AddMinutes(-5)), Peer("b", false, FetchStarted) };
        OwnerReportRules.LanSalesToAdd(sales, hasBase: false, FetchStarted).Should().HaveCount(2, "отчёта нет — показываем то, что знают кассы");
    }

    // ------------------------------------------------------------------ п. 4: средний чек

    [Fact]
    public void SummaryAvgCheck_FromServer_RecalculatedOnlyWithLanSales()
    {
        OwnerReportRules.SummaryAvgCheck(812.40m, 10_000m, 12m, 0).Should().Be((812.40m, false), "сервер прислал avg_check — берём его, а не 10000/12");
        OwnerReportRules.SummaryAvgCheck(null, 10_000m, 8m, 0).Should().Be((1_250m, false), "поля нет — выручка / чеки сервера");
        var lan = OwnerReportRules.SummaryAvgCheck(812.40m, 11_000m, 13m, 1);
        lan.Approx.Should().BeTrue("добавлены чеки касс без интернета — пересчёт с пометкой «≈»");
        lan.Value.Should().Be(11_000m / 13m);
    }

    // ------------------------------------------------------------------ п. 2–3: «Финансы»

    [Fact]
    public void FinanceProfit_SalesSummaryHasNoProfit_PnlGrossAndNetShown_NotDash()
    {
        // сводка «Продажи» прибыль не дала (null), pnl: валовая 3 600, операционная −12 000, выручка 12 000
        var t = OwnerReportRules.FinanceProfit(null, 15_600m, 3_600m, -12_000m, 12_000m);
        t.FromPnl.Should().BeTrue();
        t.Gross.Should().Be(3_600m);
        t.Net.Should().Be(-12_000m, "убыток показывается, а не «—»");
        t.Margin.Should().Be(30m);
        t.MarginRevenue.Should().Be(12_000m, "маржа — от выручки того же отчёта (подсказка у плитки)");
    }

    [Fact]
    public void FinanceProfit_NoPnlGross_NoSalesGross_StillDash()
    {
        // без валовой операционная прибыль не показывается: без права на закупку она раскрыла бы прибыль
        OwnerReportRules.FinanceProfit(null, 300m, null, 850m, null).Net.Should().BeNull();
    }

    // ------------------------------------------------------------------ п. 6: «Сверка отчётов»

    [Fact]
    public void Reconcile_NoDiff_IsUnknown_NotZero()
    {
        var noDiff = Json("""{"name":"sales_vs_cash","ok":false}""");
        OwnerReportRules.ReconcileCheckOk(noDiff).Should().BeFalse();
        OwnerReportRules.ReconcileDiffText(noDiff).Should().Contain("неизвестна").And.NotContain("0,00");
        OwnerReportRules.ReconcileDiffText(Json("""{"ok":false,"diff":"12.5"}""")).Should().Contain("12,50");
        OwnerReportRules.ReconcileDiffText(Json("""{"ok":false,"diff":-3}""")).Should().Contain("3,00");
    }

    // ------------------------------------------------------------------ п. 7: «Зарплата от прибыли»

    private static ProfitPayScheme Scheme(string id, ProfitPayScope scope, ProfitPayBase b, decimal pct) =>
        new() { UserId = id, Name = "Имя " + id, Scope = scope, Rule = new ProfitPayRule { Base = b, Percent = pct } };

    [Fact]
    public void ProfitPay_NetUnknown_MarginSchemesCounted_NetSchemesDash()
    {
        var f = new ProfitPayFigures { Revenue = 10_000m, Cogs = 6_000m, Gross = 4_000m, NetUnknown = true };
        var schemes = new[]
        {
            Scheme("m", ProfitPayScope.Shop, ProfitPayBase.Margin, 10m),
            Scheme("n", ProfitPayScope.Shop, ProfitPayBase.NetProfit, 10m),
        };
        var emps = new[] { new ProfitPayEmployee { UserId = "m", Name = "М" }, new ProfitPayEmployee { UserId = "n", Name = "Н" } };
        var res = ProfitPayCalculator.Compute(new ProfitPayShopSettings(), schemes, f, emps);
        res.NetUnknown.Should().BeTrue();
        var m = res.Lines.Single(l => l.UserId == "m");
        m.Unknown.Should().BeFalse();
        m.Amount.Should().Be(400m, "схема «от маржи» считается: 10 % от 4 000");
        var n = res.Lines.Single(l => l.UserId == "n");
        n.Unknown.Should().BeTrue("чистая прибыль неизвестна — «—», а не надбавка от валовой");
        n.Amount.Should().Be(0m);
        n.Note.Should().NotBeEmpty();
    }

    [Fact]
    public void ProfitPay_NetUnknown_PoolOnNetProfit_NotDistributed()
    {
        var f = new ProfitPayFigures { Revenue = 10_000m, Cogs = 6_000m, Gross = 4_000m, NetUnknown = true };
        var shop = new ProfitPayShopSettings { Pool = new ProfitPayRule { Base = ProfitPayBase.NetProfit, Percent = 10m }, Share = ProfitPayShare.Equal };
        var schemes = new[] { Scheme("a", ProfitPayScope.Pool, ProfitPayBase.NetProfit, 0m), Scheme("b", ProfitPayScope.Pool, ProfitPayBase.NetProfit, 0m) };
        var res = ProfitPayCalculator.Compute(shop, schemes, f, []);
        res.PoolAmount.Should().Be(0m);
        res.Lines.Should().HaveCount(2).And.OnlyContain(l => l.Unknown && l.Amount == 0m);
    }

    [Fact]
    public void ProfitPay_NetKnown_Unchanged()
    {
        var f = new ProfitPayFigures { Revenue = 10_000m, Cogs = 6_000m, Gross = 4_000m, ServerNet = 2_500m };
        var res = ProfitPayCalculator.Compute(new ProfitPayShopSettings(), [Scheme("n", ProfitPayScope.Shop, ProfitPayBase.NetProfit, 10m)], f, []);
        res.NetUnknown.Should().BeFalse();
        res.Lines.Single().Amount.Should().Be(250m);
    }

    [Fact]
    public void ProfitReport_ExpenseLines_AreDecimal_NoBinaryFractions()
    {
        var opex = Json("""{"total":"0.3","salaries":"0.1","rent":"0.2","other":"0"}""");
        var lines = ProfitReport.ExpenseLines(opex, new Dictionary<string, decimal> { ["salaries"] = 0.1m }, []);
        lines.Sum(l => l.Amount).Should().Be(0.3m, "0,1 + 0,2 = ровно 0,3 (в double было 0,30000000000000004)");
        ProfitReport.Parse(Json("""{"revenue":"1000.10","cogs":"600.05","opex":{"total":"0.3","salaries":"0.1","rent":"0.2"}}"""), null)!
            .Lines.Single(l => l.Key == "rent").Amount.Should().Be(0.2m);
    }

    [Fact]
    public void ProfitPay_MoneyFormat_IsCommonMoneyText()
    {
        ProfitPayCalculator.M(1234.5m).Should().Be(MoneyText.Som(1234.5m));
    }

    // ------------------------------------------------------------------ п. 9: подписи групп меню

    [Theory]
    [InlineData("Bosh sahifa", "Bosh\nsahifa")]
    [InlineData("Web sitesi", "Web\nsitesi")]
    [InlineData("Башкы бет", "Башкы бет")]
    [InlineData("Mahsulotlar", "Mahsulotlar")]
    [InlineData("Товары", "Товары")]
    public void RailLabel_LongMultiWord_TwoLines_SingleWordKept(string title, string expected)
    {
        OwnerReportRules.RailLabelText(title).Should().Be(expected);
    }
}
