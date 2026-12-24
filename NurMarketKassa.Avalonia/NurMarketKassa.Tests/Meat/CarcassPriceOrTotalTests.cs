using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Meat;

/// <summary>2026-12-22 (владелец: «должны быть оба способа»): «Новая туша» — вес + цена за кг (сумма считается сама) ИЛИ вес + сумма закупки (цена за кг считается сама).
/// Ведущее поле — последнее отредактированное; при смене веса пересчитывается ведомое; вес 0 — на ноль не делим. По сумме на сервер уходит total, по цене — price_per_kg.</summary>
public sealed class CarcassPriceOrTotalTests
{
    [Fact]
    public void Price_leads_total_is_weight_times_price_to_kopecks()
    {
        var (price, total) = CarcassCalc.PriceAndTotal(totalLeads: false, gross: 87.5m, price: 571.43m, total: null);
        price.Should().Be(571.43m);
        total.Should().Be(50000.13m, "87,5 × 571,43 = 50 000,125 → 50 000,13");
    }

    [Fact]
    public void Total_leads_price_is_total_over_weight_with_4_digits_and_gives_the_total_back()
    {
        var (price, total) = CarcassCalc.PriceAndTotal(totalLeads: true, gross: 87.5m, price: null, total: 50000m);
        total.Should().Be(50000m);
        price.Should().Be(571.4286m, "50 000 ÷ 87,5 = 571,428571…");
        CarcassCalc.PurchaseTotal(87.5m, price!.Value).Should().Be(50000.00m, "обратная проверка: вес × цена = введённая сумма до копейки");
    }

    [Theory]
    [InlineData("250", "200000", "800")]
    [InlineData("180", "117000", "650")]
    [InlineData("3", "1000", "333.3333")]
    [InlineData("0.125", "99.99", "799.92")]
    public void Total_to_price_and_back_keeps_the_total(string gross, string total, string expectedPrice)
    {
        var g = decimal.Parse(gross, System.Globalization.CultureInfo.InvariantCulture);
        var t = decimal.Parse(total, System.Globalization.CultureInfo.InvariantCulture);
        var price = CarcassCalc.PricePerKgFromTotal(g, t);
        price.Should().Be(decimal.Parse(expectedPrice, System.Globalization.CultureInfo.InvariantCulture));
        CarcassCalc.PurchaseTotal(g, price!.Value).Should().Be(t);
    }

    [Fact]
    public void Heavy_carcass_by_total_sends_the_entered_total_not_weight_times_rounded_price()
    {
        // 450,5 кг на 234 595,38: цена 520,7445 (4 знака), но 450,5 × 520,7445 = 234 595,40 — поэтому по сумме шлётся сама сумма (total), а не цена
        var price = CarcassCalc.PricePerKgFromTotal(450.5m, 234595.38m)!.Value;
        price.Should().Be(520.7445m);
        var r = new MeatCarcassCreateRequest("sup-1", "Бык", 450.5m, price, new DateTime(2026, 12, 22), [new MeatCarcassCreatePart("p-1")], "debt", Total: 234595.38m);
        r.PurchaseSum().Should().Be(234595.38m);
        MeatCarcassCreate.Body(r)["total"].Should().Be("234595.38");
    }

    [Fact]
    public void Weight_change_recalculates_only_the_driven_field()
    {
        // ведёт цена: вес 100 → 120, сумма пересчиталась, цена прежняя
        CarcassCalc.PriceAndTotal(false, 100m, 500m, null).Should().Be(((decimal?)500m, (decimal?)50000m));
        CarcassCalc.PriceAndTotal(false, 120m, 500m, null).Should().Be(((decimal?)500m, (decimal?)60000m));
        // ведёт сумма: вес 100 → 125, цена пересчиталась, сумма прежняя
        CarcassCalc.PriceAndTotal(true, 100m, null, 50000m).Should().Be(((decimal?)500m, (decimal?)50000m));
        CarcassCalc.PriceAndTotal(true, 125m, null, 50000m).Should().Be(((decimal?)400m, (decimal?)50000m));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Zero_weight_divides_nothing_and_the_driven_field_is_empty(int gross)
    {
        CarcassCalc.PricePerKgFromTotal(gross, 50000m).Should().BeNull();
        CarcassCalc.PriceAndTotal(true, gross, null, 50000m).Price.Should().BeNull();
        CarcassCalc.PriceAndTotal(false, gross, 500m, null).Total.Should().BeNull();
        CarcassCalc.PriceAndTotal(true, null, null, 50000m).Price.Should().BeNull("вес не вписан");
        CarcassCalc.PriceAndTotal(true, 100m, null, null).Price.Should().BeNull("сумма не вписана");
    }

    private static MeatCarcassCreateRequest Req(decimal? total) =>
        new("sup-1", "Бык — Чуйская", 87.5m, total is { } t ? CarcassCalc.PricePerKgFromTotal(87.5m, t)!.Value : 571.43m, new DateTime(2026, 12, 22),
            [new MeatCarcassCreatePart("p-1")], "debt", FirstDueDate: new DateTime(2027, 1, 21), Total: total);

    [Fact]
    public void By_total_the_body_has_total_and_no_price_per_kg()
    {
        var body = JsonDocument.Parse(JsonSerializer.Serialize(MeatCarcassCreate.Body(Req(50000m)))).RootElement;
        body.GetProperty("total").GetString().Should().Be("50000.00");
        body.TryGetProperty("price_per_kg", out _).Should().BeFalse("цену за кг сервер делит сам: долг ровно на вписанную сумму");
        body.GetProperty("weight").GetString().Should().Be("87.500");
        Req(50000m).PurchaseSum().Should().Be(50000m);
    }

    [Fact]
    public void By_price_the_body_has_price_per_kg_and_no_total()
    {
        var body = JsonDocument.Parse(JsonSerializer.Serialize(MeatCarcassCreate.Body(Req(null)))).RootElement;
        body.GetProperty("price_per_kg").GetString().Should().Be("571.43");
        body.TryGetProperty("total", out _).Should().BeFalse();
        Req(null).PurchaseSum().Should().Be(50000.13m);
    }

    /// <summary>2026-12-22 (аудит, ответ Умара: price_per_kg до 4 знаков): 4 знака уходят как есть, 2 знака — прежний вид «400.00» (ключ старых попыток тот же).</summary>
    [Fact]
    public void Price_per_kg_keeps_up_to_four_decimals_and_old_two_decimal_form()
    {
        var four = new MeatCarcassCreateRequest("sup-1", "Бык", 87.5m, 571.4286m, new DateTime(2026, 12, 22), [new MeatCarcassCreatePart("p-1")], "debt");
        JsonDocument.Parse(JsonSerializer.Serialize(MeatCarcassCreate.Body(four))).RootElement.GetProperty("price_per_kg").GetString().Should().Be("571.4286");
        var round = four with { PricePerKg = 400m };
        JsonDocument.Parse(JsonSerializer.Serialize(MeatCarcassCreate.Body(round))).RootElement.GetProperty("price_per_kg").GetString().Should().Be("400.00");
    }

    [Fact]
    public void Key_order_of_the_body_is_unchanged_so_old_unanswered_attempts_keep_their_key()
    {
        // порядок как до 22.12: подпись (= JSON тела) у старых записей «без ответа» не меняется — тот же Idempotency-Key
        MeatCarcassCreate.Body(Req(null)).Keys.Take(5).Should().Equal("supplier", "weight", "price_per_kg", "parts", "payment_type");
        MeatCarcassCreate.Body(Req(50000m)).Keys.Take(5).Should().Equal("supplier", "weight", "total", "parts", "payment_type");
        MeatCarcassCreate.Signature(Req(50000m)).Should().NotBe(MeatCarcassCreate.Signature(Req(null)), "по сумме и по цене — разные попытки");
    }

    [Fact]
    public void Old_pending_request_without_total_reads_back_as_price_mode()
    {
        var json = JsonSerializer.Serialize(Req(null));
        var back = JsonSerializer.Deserialize<MeatCarcassCreateRequest>(json.Replace(",\"Total\":null", ""))!;
        back.Total.Should().BeNull();
        MeatCarcassCreate.Signature(back).Should().Be(MeatCarcassCreate.Signature(Req(null)));
    }
}
