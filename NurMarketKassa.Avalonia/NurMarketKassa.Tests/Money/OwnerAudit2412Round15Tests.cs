using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-24 (пятнадцатый независимый аудит программы владельца): тексты 409 возврата ПОСТАВЩИКУ по ответу сервера 24.12 (negative_stock.available =
/// остаток + уже в этом возврате → «доступно N»; exceeds_returnable.max_qty — только по приходу) и неизменные тексты возврата покупателя; признак «весовой»
/// сервера в окне правки; сравнение «к этому часу» только при достаточной доле вчерашнего дня; одно правило «входит в выручку»; естественные en/tr тексты.</summary>
[Collection("UserPreferences")]
public sealed class OwnerAudit2412Round15Tests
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

    // ------------------------------------------------------------------ пп. 2–3: тексты 409 возврата поставщику

    [Fact]
    public void Supplier409_NegativeStock_SaysAvailable_WithUnit_NotInStock()
    {
        // пример Умара: на складе 5, в этом возврате 3 → сервер присылает available 8
        var e = new ReturnEditException(ReturnEditFailure.NegativeStock, "negative_stock", "x") { ProductId = "p1", Available = 8m };
        var ru = WithLanguage(AppLanguage.Russian, () => ReturnEditErrors.Text(e, _ => "Фарш", ReturnDocKind.Supplier, _ => "кг"));
        ru.Should().Contain("«Фарш»").And.Contain($"доступно 8{Nbsp}кг").And.Contain("уже стоит в этом возврате")
            .And.NotContain("на складе 8", "available у возврата поставщику — не голый остаток");
        WithLanguage(AppLanguage.English, () => ReturnEditErrors.Text(e, _ => "Mince", ReturnDocKind.Supplier, _ => "кг")).Should().Contain($"8{Nbsp}kg available");
        WithLanguage(AppLanguage.Kyrgyz, () => ReturnEditErrors.Text(e, null, ReturnDocKind.Supplier)).Should().Contain("жеткиликтүү");
    }

    [Fact]
    public void Supplier409_ExceedsReturnable_SaysByReceipt()
    {
        var e = new ReturnEditException(ReturnEditFailure.ExceedsReturnable, "exceeds_returnable", "x") { ProductId = "p1", MaxQty = 5m };
        var ru = WithLanguage(AppLanguage.Russian, () => ReturnEditErrors.Text(e, _ => "Хлеб", ReturnDocKind.Supplier, _ => "кг"));
        ru.Should().Contain("«Хлеб»").And.Contain($"по приходу можно не больше 5{Nbsp}кг", "max_qty в 409 — предел только по приходу, склад сервер проверяет отдельно");
        WithLanguage(AppLanguage.English, () => ReturnEditErrors.Text(e, null, ReturnDocKind.Supplier, _ => "кг")).Should().Contain($"at most 5{Nbsp}kg under the receipt");
        WithLanguage(AppLanguage.Russian, () => ReturnEditErrors.Text(new ReturnEditException(ReturnEditFailure.ExceedsReturnable, "exceeds_returnable", ""), null, ReturnDocKind.Supplier))
            .Should().Be(WithLanguage(AppLanguage.Russian, () => ReturnEditErrors.Text(new ReturnEditException(ReturnEditFailure.ExceedsReturnable, "exceeds_returnable", ""))),
                "сервер не прислал ни числа, ни товара — подробностей нет, как раньше");
    }

    [Fact]
    public void Customer409_TextsUnchanged()
    {
        var stock = new ReturnEditException(ReturnEditFailure.NegativeStock, "negative_stock", "x") { ProductId = "p1", Available = 3m };
        var ru = WithLanguage(AppLanguage.Russian, () => ReturnEditErrors.Text(stock, _ => "Молоко"));
        ru.Should().Contain("на складе 3").And.NotContain("доступно");
        WithLanguage(AppLanguage.Russian, () => ReturnEditErrors.Text(stock, _ => "Молоко", ReturnDocKind.Customer, _ => "кг")).Should().Be(ru, "у возврата покупателя тексты прежние");
        var exceeds = new ReturnEditException(ReturnEditFailure.ExceedsReturnable, "exceeds_returnable", "x") { ProductId = "p2", MaxQty = 3m };
        WithLanguage(AppLanguage.Russian, () => ReturnEditErrors.Text(exceeds, _ => "Сыр")).Should().Contain("можно не больше 3").And.NotContain("по приходу");
    }

    // ------------------------------------------------------------------ п. 4: «весовой» с сервера в окне правки

    [Fact]
    public void SupplierReturnEdit_ServerWeightFlag_AllowsFraction_ForPieceUnit()
    {
        var info = SupplierApiService.ParseReturn(Json("""
            {"id":"r1","items":[
              {"id":"l1","product":"нет-в-каталоге-1","product_name":"Колбаса","unit":"шт","qty":"1","purchase_price":"500","is_weight":true},
              {"id":"l2","product":"нет-в-каталоге-2","product_name":"Хлеб","unit":"шт","qty":"2","purchase_price":"30","product_is_weight":false},
              {"id":"l3","product":"нет-в-каталоге-3","product_name":"Чай","unit":"шт","qty":"1","purchase_price":"100"}
            ]}
            """));
        info.Lines[0].IsWeight.Should().BeTrue();
        info.Lines[1].IsWeight.Should().BeFalse();
        info.Lines[2].IsWeight.Should().BeNull("сервер не прислал — запасной путь, каталог ПК");
        var original = SupplierReturnEdit.FromInfo(info);
        original[0].IsWeight.Should().BeTrue();
        var edited = original.ToList();
        edited[0] = edited[0] with { Qty = 1.25 };
        SupplierReturnEdit.Validate(edited, "пересчитали вес", original).Should().BeNull("весовой по признаку сервера — дробь разрешена, как при оформлении");
        edited = original.ToList();
        edited[2] = edited[2] with { Qty = 1.5 };
        WithLanguage(AppLanguage.Russian, () => SupplierReturnEdit.Validate(edited, "пересчитали товар", original)).Should().Contain("целое",
            "штучный без признака сервера и без карточки — только целое (при PATCH сервер это не проверяет)");
    }

    [Fact]
    public void SupplierReturnEdit_ServerSaysPiece_CatalogIgnored()
    {
        var original = new List<SupplierReturnEditLine> { new("l1", "нет-в-каталоге", "Хлеб", "шт", 2, 30, 0, "", IsWeight: false) };
        var frac = original.Select(l => l with { Qty = 1.5 }).ToList();
        WithLanguage(AppLanguage.Russian, () => SupplierReturnEdit.Validate(frac, "пересчитали товар", original)).Should().Contain("целое");
    }

    // ------------------------------------------------------------------ п. 5: «к этому часу» — только при достаточной доле

    [Fact]
    public void SameTimeShare_EarlyMorning_OneSmallCheck_ComparesWholeDay()
    {
        // 08:30: вчера к этому часу один чек на 50 сом из 10 050 — «на 3900% больше» больше не показываем
        var yesterday = new List<(TimeSpan, double)> { (TimeSpan.FromHours(8), 50), (TimeSpan.FromHours(12), 5000), (TimeSpan.FromHours(18), 5000) };
        OwnerReportRules.SameTimeShare(yesterday, TimeSpan.FromHours(8.5)).Should().BeNull("1 чек и 0,5 % дня — сравнение с целым днём");
    }

    [Fact]
    public void SameTimeShare_Thresholds()
    {
        var three = new List<(TimeSpan, double)> { (TimeSpan.FromHours(9), 100), (TimeSpan.FromHours(9.5), 100), (TimeSpan.FromHours(10), 100), (TimeSpan.FromHours(18), 700) };
        OwnerReportRules.SameTimeShare(three, TimeSpan.FromHours(11)).Should().Be(0.3m, "3 чека и 30 % — сравниваем к этому часу");
        OwnerReportRules.SameTimeShare(three, TimeSpan.FromHours(9.7)).Should().BeNull("к этому часу только 2 чека");
        var smallShare = new List<(TimeSpan, double)> { (TimeSpan.FromHours(8), 10), (TimeSpan.FromHours(8.2), 10), (TimeSpan.FromHours(8.4), 10), (TimeSpan.FromHours(18), 1000) };
        OwnerReportRules.SameTimeShare(smallShare, TimeSpan.FromHours(9)).Should().BeNull("3 чека, но меньше 10 % вчерашней выручки");
        var exactly10 = new List<(TimeSpan, double)> { (TimeSpan.FromHours(8), 40), (TimeSpan.FromHours(8.2), 30), (TimeSpan.FromHours(8.4), 30), (TimeSpan.FromHours(18), 900) };
        OwnerReportRules.SameTimeShare(exactly10, TimeSpan.FromHours(9)).Should().Be(0.1m, "ровно 10 % — уже сравниваем к этому часу");
        OwnerReportRules.SameTimeShare([], TimeSpan.FromHours(11)).Should().BeNull();
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("paid", true)]
    [InlineData("PAID", true)]
    [InlineData("partially_returned", true)]
    [InlineData("debt", false)]
    [InlineData("canceled", false)]
    [InlineData(null, true)]
    public void StatusCountsAsRevenue_SameRuleForBothPaths(string? status, bool expected) =>
        OwnerReportRules.StatusCountsAsRevenue(status).Should().Be(expected, "продажа в долг до оплаты не входит ни в выручку, ни в долю «к этому часу»");

    // ------------------------------------------------------------------ п. 9: en/tr

    [Fact]
    public void CompareText_EnglishTurkish_Natural()
    {
        var en = WithLanguage(AppLanguage.English, () => OwnerReportRules.SummaryCompareText(200m, 1000m, 0, sameTime: false))!;
        en.Should().Contain("down 80% on yesterday's full day").And.NotContain("all of yesterday").And.NotContain("from");
        WithLanguage(AppLanguage.English, () => OwnerReportRules.SummaryCompareText(1000m, 1000m, 0, false))!.Should().Contain("the same as yesterday's full day");
        var tr = WithLanguage(AppLanguage.Turkish, () => OwnerReportRules.SummaryCompareText(1200m, 1000m, 0, sameTime: false))!;
        tr.Should().Contain("dünkü günün tamamına göre %20 daha fazla (").And.NotContain(") göre", "«göre» сразу после слова, без суммы в скобках между ними");
        WithLanguage(AppLanguage.Turkish, () => OwnerReportRules.SummaryCompareText(1000m, 1000m, 0, true))!.Should().Contain("dünün bu saatine göre değişiklik yok (");
    }
}
