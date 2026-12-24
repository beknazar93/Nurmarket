using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Lan;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-24 (четырнадцатый независимый аудит программы владельца): плитка «Возвраты» без ответа сервера — не ложный «0,00»; день чека кассы по сети —
/// по поправке часов кассы, а не ПК владельца; сравнение «сегодня/вчера» — к этому же часу или явно «за весь день», «столько же» вместо «на 0% больше»;
/// признак «весовой» в возврате поставщику — с сервера, каталог ПК — запасной.</summary>
[Collection("UserPreferences")]
public sealed class OwnerAudit2412Round14Tests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private const char Nbsp = '\u00A0';

    private static T WithLanguage<T>(AppLanguage lang, Func<T> body)
    {
        var saved = UserPreferences.Instance.Language;
        try
        {
            UserPreferences.Instance.Language = lang;
            return body();
        }
        finally
        {
            UserPreferences.Instance.Language = saved;
        }
    }

    // ------------------------------------------------------------------ Б-1: плитка «Возвраты»

    [Fact]
    public void ReturnsTile_ServerSum_Shown()
    {
        WithLanguage(AppLanguage.Russian, () => OwnerReportRules.FinanceReturnsTileText(1350m, null)).Should().Be($"1{Nbsp}350,00 сом");
        WithLanguage(AppLanguage.Russian, () => OwnerReportRules.FinanceReturnsTileText(0m, 500m)).Should().Be("0,00 сом", "сервер сказал «0» — это правда, журнал ПК не нужен");
    }

    [Fact]
    public void ReturnsTile_NoServer_EmptyJournal_IsDash_NotZero()
    {
        OwnerReportRules.FinanceReturnsTileText(null, 0m).Should().Be("—", "у владельца журнал ПК пустой — «0,00 сом» был ложным");
        OwnerReportRules.FinanceReturnsTileText(null, null).Should().Be("—");
        var local = WithLanguage(AppLanguage.Russian, () => OwnerReportRules.FinanceReturnsTileText(null, 200m));
        local.Should().StartWith("≈ ").And.Contain("200,00").And.Contain("(эта касса)", "журнал ПК — только с пометкой, не как итог магазина");
    }

    // ------------------------------------------------------------------ Б-2: день чека кассы по сети

    [Fact]
    public void LanSaleDay_OwnerClockBehind2h_Receipt2230_StaysToday()
    {
        var receipt = new DateTime(2026, 12, 24, 22, 30, 0, DateTimeKind.Local); // время чека по верным часам кассы
        try
        {
            ServerClock.SetSkewForTests(TimeSpan.FromHours(2)); // часы ПК владельца отстают на 2 ч
            OwnerReportRules.LanSaleDay(receipt.ToUniversalTime(), 0).Should().Be(new DateTime(2026, 12, 24), "поправка ПК владельца к чеку кассы не относится");
            OwnerReportRules.LanSaleDay(receipt.ToUniversalTime()).Should().Be(new DateTime(2026, 12, 24), "старая касса без поправки — день по времени чека");
            var sale = new LanPeerSale { Sale = new LanSalePayload { CreatedAtUtc = receipt.ToUniversalTime(), Total = 300, PaymentMethod = "cash", ClockSkewSeconds = 0 } };
            OwnerReportRules.LanNotOnServer([sale], new DateTime(2026, 12, 24), new DateTime(2026, 12, 24)).Checks.Should().Be(1, "чек 22:30 — в «сегодня», а не в «завтра»");
        }
        finally
        {
            ServerClock.SetSkewForTests(null);
        }
    }

    [Fact]
    public void LanSaleDay_KassaClockBehind_UsesKassaSkew()
    {
        var receipt = new DateTime(2026, 12, 24, 23, 0, 0, DateTimeKind.Local); // по часам кассы, которые отставали на 2 ч
        OwnerReportRules.LanSaleDay(receipt.ToUniversalTime(), TimeSpan.FromHours(2).TotalSeconds).Should().Be(new DateTime(2026, 12, 25));
        OwnerReportRules.LanSaleDay(receipt.ToUniversalTime(), double.NaN).Should().Be(new DateTime(2026, 12, 24), "мусор вместо поправки — без сдвига");
    }

    [Fact]
    public void LanPayload_OldKassaWithoutSkew_ReadsNull()
    {
        var p = JsonSerializer.Deserialize<LanSalePayload>("""{"SaleKey":"k1","CreatedAtUtc":"2026-12-24T16:30:00Z","Total":100}""")!;
        p.ClockSkewSeconds.Should().BeNull();
        var back = JsonSerializer.Deserialize<LanSalePayload>(JsonSerializer.Serialize(new LanSalePayload { SaleKey = "k2", ClockSkewSeconds = 7200 }))!;
        back.ClockSkewSeconds.Should().Be(7200);
    }

    // ------------------------------------------------------------------ Б-3: «сегодня против вчера»

    [Fact]
    public void ShareByTimeOfDay_CountsUntilNow()
    {
        var yesterday = new List<(TimeSpan, double)> { (TimeSpan.FromHours(9), 100), (TimeSpan.FromHours(10.5), 100), (TimeSpan.FromHours(18), 200) };
        OwnerReportRules.ShareByTimeOfDay(yesterday, TimeSpan.FromHours(11)).Should().Be(0.5m);
        OwnerReportRules.ShareByTimeOfDay([], TimeSpan.FromHours(11)).Should().BeNull("вчерашних чеков нет — сравнение с целым днём");
    }

    [Fact]
    public void CompareText_SameTime_And_WholeDay_Labelled()
    {
        var same = WithLanguage(AppLanguage.Russian, () => OwnerReportRules.SummaryCompareText(1200m, 1000m, 0, sameTime: true))!;
        same.Should().Contain("на 20% больше").And.Contain("вчера к этому часу").And.NotContain("чем за вчера");
        var whole = WithLanguage(AppLanguage.Russian, () => OwnerReportRules.SummaryCompareText(200m, 1000m, 0, sameTime: false))!;
        whole.Should().Contain("на 80% меньше").And.Contain("вчера за весь день", "неполный день против полного — подписано явно");
        WithLanguage(AppLanguage.English, () => OwnerReportRules.SummaryCompareText(200m, 1000m, 0, false))!.Should().Contain("yesterday's full day"); // 2026-12-24 (аудит №15, п. 9): естественный английский вместо «all of yesterday»
        WithLanguage(AppLanguage.Kyrgyz, () => OwnerReportRules.SummaryCompareText(1200m, 1000m, 0, true))!.Should().Contain("ушул саатка");
    }

    [Fact]
    public void CompareText_Equal_SaysSame_NotZeroPercent()
    {
        var ru = WithLanguage(AppLanguage.Russian, () => OwnerReportRules.SummaryCompareText(1000m, 1000m, 0, true))!;
        ru.Should().Contain("столько же").And.NotContain("0%");
        WithLanguage(AppLanguage.Russian, () => OwnerReportRules.SummaryCompareText(1003m, 1000m, 1, false))!.Should().Contain("столько же").And.Contain("за прошлую неделю");
        OwnerReportRules.SummaryCompareText(1000m, null, 0, true).Should().BeNull();
        OwnerReportRules.SummaryCompareText(1000m, 0m, 0, true).Should().BeNull();
    }

    // ------------------------------------------------------------------ п. 9: признак «весовой» с сервера

    [Fact]
    public void SupplierReturn_ServerWeightFlag_Wins()
    {
        SupplierReturnQty.ServerIsWeight(Json("""{"is_weight":true}""")).Should().BeTrue();
        SupplierReturnQty.ServerIsWeight(Json("""{"product_is_weight":false}""")).Should().BeFalse();
        SupplierReturnQty.ServerIsWeight(Json("""{"product":{"id":"p1","is_weight":true}}""")).Should().BeTrue();
        SupplierReturnQty.ServerIsWeight(Json("""{"product":"p1","unit":"шт"}""")).Should().BeNull("сервер не прислал — запасной путь, каталог ПК");
        SupplierReturnQty.CardIsWeight("нет-такого-товара", true).Should().BeTrue("признак сервера сильнее каталога ПК");
        SupplierReturnQty.CardIsWeight("нет-такого-товара", null).Should().BeFalse();
        SupplierReturnQty.AllowsFraction("шт", SupplierReturnQty.CardIsWeight("x", true)).Should().BeTrue();
    }

    // ------------------------------------------------------------------ правка возврата поставщику: предел по приходу (ответ сервера 24.12)

    [Fact]
    public void SupplierReturnEdit_Limit_FromReceiptReturnablePlusSavedQty()
    {
        // принято 10, в этом возврате 3, в другом 2, на складе 5 → returnable_qty строки прихода 5, предел правки 8
        var info = SupplierApiService.ParseReturn(Json("""
            {"id":"r1","receipt_id":"rc1","items":[
              {"id":"l1","product":"p1","product_name":"Хлеб","unit":"шт","qty":"3","purchase_price":"30","receipt_item_id":"ri1","returnable_qty":"99"},
              {"id":"l2","product":"p2","product_name":"Фарш","unit":"кг","qty":"0.400","purchase_price":"500","receipt_item_id":"ri2","max_qty":"1.250"},
              {"id":"l3","product":"p3","product_name":"Чай","unit":"уп","qty":"1","purchase_price":"100"}
            ]}
            """));
        info.Lines[0].MaxQty.Should().BeNull("returnable_qty в строке возврата не бывает — не читаем");
        info.Lines[0].ReceiptItemId.Should().Be("ri1");
        var receipt = Json("""{"id":"rc1","items":[{"id":"ri1","qty":"10","returnable_qty":"5"},{"id":"ri2","qty":"2","returnable_qty":"0.1"}]}""");
        var limited = SupplierReturnEdit.ApplyReceiptLimits(info, receipt);
        limited.Lines[0].MaxQty.Should().Be(8, "5 можно вернуть по приходу + 3, сохранённые в этом возврате");
        limited.Lines[1].MaxQty.Should().Be(1.25, "max_qty сервера — как есть");
        limited.Lines[2].MaxQty.Should().BeNull("строка без receipt_item_id — предела по приходу нет, решает сервер");
        SupplierReturnEdit.FromInfo(limited)[0].MaxQty.Should().Be(8);
        SupplierReturnEdit.ApplyReceiptLimits(info, Json("""{"id":"rc1"}""")).Lines[0].MaxQty.Should().BeNull("строк прихода нет — не уверены, null");
        SupplierReturnEdit.ApplyReceiptLimits(info, Json("""{"items":[{"id":"ri1","qty":"10"}]}""")).Lines[0].MaxQty.Should().BeNull("нет returnable_qty — null");
    }

    [Fact]
    public void SupplierReturnEdit_Limit_UsesSavedQty_NotTyped()
    {
        var info = SupplierApiService.ParseReturn(Json("""{"id":"r1","receipt_id":"rc1","items":[{"id":"l1","product":"p1","product_name":"Хлеб","unit":"шт","qty":"3","purchase_price":"30","receipt_item_id":"ri1"}]}"""));
        var original = SupplierReturnEdit.FromInfo(SupplierReturnEdit.ApplyReceiptLimits(info, Json("""{"items":[{"id":"ri1","returnable_qty":"5"}]}""")));
        var typed = original.Select(l => l with { Qty = 9 }).ToList();
        WithLanguage(AppLanguage.Russian, () => SupplierReturnEdit.Validate(typed, "пересчитали товар", original)).Should().Contain("больше 8", "предел — от сохранённого qty (3), а не от введённого");
        var ok = original.Select(l => l with { Qty = 8 }).ToList();
        SupplierReturnEdit.Validate(ok, "пересчитали товар", original).Should().BeNull();
    }

    [Fact]
    public void SupplierReturnEdit_PieceFraction_Blocked_ServerDoesNotCheckOnPatch()
    {
        var original = new List<SupplierReturnEditLine> { new("l1", "нет-в-каталоге", "Хлеб", "шт", 2, 30, 0, "") };
        var frac = original.Select(l => l with { Qty = 1.5 }).ToList();
        WithLanguage(AppLanguage.Russian, () => SupplierReturnEdit.Validate(frac, "пересчитали товар", original)).Should().Contain("целое", "при PATCH сервер целое не проверяет — проверяет программа");
        var kg = new List<SupplierReturnEditLine> { new("l1", "нет-в-каталоге", "Фарш", "кг", 1, 400, 0, "") };
        SupplierReturnEdit.Validate(kg.Select(l => l with { Qty = 0.75 }).ToList(), "ошиблись весом", kg).Should().BeNull("кг — дробь до 3 знаков");
    }

    [Fact]
    public void SupplierReturnEdit_409_ClearTexts()
    {
        var exceeds = new ReturnEditException(ReturnEditFailure.ExceedsReturnable, "exceeds_returnable", "x") { ProductId = "p1", MaxQty = 5m };
        var ru = WithLanguage(AppLanguage.Russian, () => ReturnEditErrors.Text(exceeds, id => id == "p1" ? "Хлеб" : null));
        ru.Should().Contain("больше, чем можно вернуть").And.Contain("«Хлеб»").And.Contain("не больше 5");
        var stock = new ReturnEditException(ReturnEditFailure.NegativeStock, "negative_stock", "x") { ProductId = "p1", Available = 4m };
        WithLanguage(AppLanguage.Russian, () => ReturnEditErrors.Text(stock, _ => "Хлеб")).Should().Contain("Не хватает остатка").And.Contain("4");
        WithLanguage(AppLanguage.Kyrgyz, () => ReturnEditErrors.Text(stock, _ => "Хлеб")).Should().Contain("калдык жетишпейт");
        WithLanguage(AppLanguage.English, () => ReturnEditErrors.Text(exceeds)).Should().Contain("at most 5");
    }

    // ------------------------------------------------------------------ О-1: общий разборщик

    [Fact]
    public void OwnerJsonMoney_CommaIsNotANumber()
    {
        var e = Json("""{"a":"450.5","b":"450,5","c":"1e3"}""");
        OwnerJsonMoney.NumOrNull(e, "a").Should().Be(450.5m);
        OwnerJsonMoney.NumOrNull(e, "b").Should().BeNull("«450,5» не становится 4505");
        OwnerJsonMoney.NumOrNull(e, "c").Should().Be(1000m);
    }
}
