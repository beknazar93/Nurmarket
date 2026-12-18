using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-17 (ответ Умара 16–17.12, «округление как на сервере»): цена — 2 знака, количество — 3 знака; весовая строка вниз до единицы компании (som → 1, иначе 0,01);
/// подытог — сумма строк; скидки строк суммируются; скидка чека % = (подытог − скидки строк) × % / 100 (половина вверх); итог = подытог − скидки.
/// Плюс причина «Сумма чека на сервере другая» (разбор по строкам) и данные «смена закрыта» (data.last_shift). Тесты меняют общие статические настройки.</summary>
[Collection("ServerFeatures")]
public sealed class Rounding1217Tests : IDisposable
{
    private readonly string _savedServerUnit = UserPreferences.Instance.ScaleBarcodeAmountUnit;
    private readonly string? _savedLocalUnit = UserPreferences.Instance.ScaleBarcodeAmountUnitLocal;
    private readonly AppLanguage _savedLanguage = UserPreferences.Instance.Language;

    public Rounding1217Tests()
    {
        UserPreferences.Instance.Language = AppLanguage.Russian;
        UserPreferences.Instance.ScaleBarcodeAmountUnitLocal = null;
        SetUnit("tiyin");
    }

    public void Dispose()
    {
        UserPreferences.Instance.ScaleBarcodeAmountUnit = _savedServerUnit;
        UserPreferences.Instance.ScaleBarcodeAmountUnitLocal = _savedLocalUnit;
        UserPreferences.Instance.Language = _savedLanguage;
        QuantityRules.WeightLineFloorEnabled = () => NurMarketKassa.Services.Api.ServerCapabilities.Has(NurMarketKassa.Services.Api.ServerCapabilities.WeightLineTotalFloor);
        QuantityRules.WeightStep = QuantityRules.DefaultWeightStep;
    }

    private static void SetUnit(string unit)
    {
        UserPreferences.Instance.ScaleBarcodeAmountUnit = unit;
        QuantityRules.WeightLineFloorEnabled = () => true; // сервер с признаком weight_line_total_floor (как в бою)
        QuantityRules.WeightStep = QuantityRules.DefaultWeightStep;
    }

    private static JsonObject Line(double qty, double price, bool weighed = false, double? discount = null)
    {
        var line = new JsonObject { ["product_id"] = Guid.NewGuid().ToString(), ["quantity"] = qty, ["unit_price"] = price };
        if (weighed)
        {
            line["server_is_weight"] = true;
            line["is_weight"] = true;
        }
        if (discount is { } d)
            line["discount_total"] = d;
        return line;
    }

    private static JsonObject Cart(double? orderPercent, params JsonObject[] lines)
    {
        var cart = new JsonObject { ["items"] = new JsonArray(lines.Select(l => (JsonNode?)l.DeepClone()).ToArray()) };
        if (orderPercent is { } p)
            cart["order_discount_percent"] = p;
        return cart;
    }

    private static CartTotalsCalculator.CartTotals Calc(JsonObject cart)
    {
        using var doc = JsonDocument.Parse(cart.ToJsonString());
        return CartTotalsCalculator.Calculate(doc.RootElement);
    }

    // ───────────── цена 2 знака, количество 3 знака ─────────────

    [Theory]
    [InlineData(1.115, 3, 3.36)]     // цена 1,115 → 1,12 (половина вверх) × 3; без правила вышло бы 3,345 → 3,35
    [InlineData(41.055, 2, 82.12)]   // 41,055 → 41,06
    [InlineData(0.005, 1, 0.01)]     // граница .005 цены: вверх
    [InlineData(0.004, 1, 0.00)]     // ниже границы — вниз
    public void Price_IsRoundedToTwoDecimals_HalfUp(double price, double qty, double expected)
    {
        QuantityRules.GrossExact(qty, price).Should().Be((decimal)expected);
        Calc(Cart(null, Line(qty, price))).TotalDue.Should().Be(expected);
    }

    [Theory]
    [InlineData(0.0005, 100, 0.10)]   // количество 0,0005 → 0,001 (половина вверх) × 100
    [InlineData(0.0004, 100, 0.00)]
    [InlineData(1.2345, 10, 12.35)]   // 1,2345 → 1,235 × 10 = 12,35
    public void Quantity_IsRoundedToThreeDecimals_HalfUp(double qty, double price, double expected)
    {
        QuantityRules.GrossExact(qty, price).Should().Be((decimal)expected);
    }

    // ───────────── весовые: вниз до единицы компании ─────────────

    [Theory]
    [InlineData("tiyin", 768.38)] // 3,840 кг × 200,10 = 768,384 → вниз до 0,01
    [InlineData("som", 768.00)]   // вниз до целого сома
    public void WeighedLine_FloorsToCompanyUnit(string unit, double expected)
    {
        SetUnit(unit);
        Calc(Cart(null, Line(3.840, 200.10, weighed: true))).TotalDue.Should().Be(expected);
    }

    [Theory]
    [InlineData("tiyin", 62.10)]  // весовая 0,486 × 66 = 32,076 → 32,07; штучная 3 × 10,005 → цена 10,01 → 30,03
    [InlineData("som", 62.03)]    // весовая вниз до 32; штучная та же
    public void MixedReceipt_WeighedFloor_PlusPieceHalfUp(string unit, double expected)
    {
        SetUnit(unit);
        var totals = Calc(Cart(null, Line(0.486, 66, weighed: true), Line(3, 10.005)));
        totals.TotalDue.Should().Be(expected);
        totals.Subtotal.Should().Be(expected);
    }

    [Fact]
    public void WeighedLines_AreFlooredEach_ThenSummed()
    {
        // две весовые строки: 0,486 × 66 = 32,076 → 32,07 и 0,333 × 33 = 10,989 → 10,98; сумма 43,05 (а не floor(43,065) = 43,06)
        var totals = Calc(Cart(null, Line(0.486, 66, weighed: true), Line(0.333, 33, weighed: true)));
        totals.TotalDue.Should().Be(43.05);
    }

    // ───────────── скидки строк и скидка чека ─────────────

    [Fact]
    public void LineDiscounts_ThenOrderPercent_OnBoundary_HalfUp()
    {
        // A: 2 × 33,33 = 66,66 − скидка 6,62; B: 1 × 10,00. Подытог 76,66, скидки строк 6,62, база 70,04; 12,5 % = 8,755 → 8,76; итог 61,28.
        var totals = Calc(Cart(12.5, Line(2, 33.33, discount: 6.62), Line(1, 10.00)));
        totals.Subtotal.Should().Be(76.66);
        totals.LineDiscounts.Should().Be(6.62);
        totals.OrderDiscount.Should().Be(8.76);
        totals.TotalDue.Should().Be(61.28);
    }

    [Fact]
    public void OrderPercent_IsCountedFromSubtotalMinusLineDiscounts_NotFromSubtotal()
    {
        // подытог 100, скидка строки 10, скидка чека 10 % от 90 = 9,00 (а не 10,00); итог 81
        var totals = Calc(Cart(10, Line(1, 100, discount: 10)));
        totals.OrderDiscount.Should().Be(9.00);
        totals.TotalDue.Should().Be(81.00);
    }

    [Fact]
    public void LineDiscounts_AreSummed_ThenRounded()
    {
        var totals = Calc(Cart(null, Line(1, 50, discount: 0.01), Line(1, 50, discount: 0.02), Line(1, 50, discount: 0.03)));
        totals.LineDiscounts.Should().Be(0.06, "скидки строк складываются суммами до копейки");
        totals.TotalDue.Should().Be(149.94);
    }

    [Theory]
    [InlineData("tiyin")]
    [InlineData("som")]
    public void ThousandRandomReceipts_MatchIndependentReference(string unit)
    {
        SetUnit(unit);
        var step = unit == "som" ? 1m : 0.01m;
        var rnd = new Random(1217);
        for (var n = 0; n < 1000; n++)
        {
            var lines = new List<JsonObject>();
            var weighed = new List<decimal>();
            decimal piece = 0m, lineDiscounts = 0m;
            for (var i = 0; i < rnd.Next(1, 5); i++)
            {
                var isW = rnd.Next(2) == 0;
                var qty = isW ? Math.Round(rnd.NextDouble() * 9 + 0.001, 3) : rnd.Next(1, 8);
                var price = Math.Round(rnd.NextDouble() * 500 + 0.5, rnd.Next(2, 4)); // иногда 3 знака
                double? disc = !isW && rnd.Next(4) == 0 ? Math.Round(rnd.NextDouble() * 5, 2) : null;
                lines.Add(Line(qty, price, isW, disc));
                var gross = Ref(qty, price);
                if (isW)
                    weighed.Add(Math.Floor(gross / step) * step);
                else
                {
                    piece += gross;
                    lineDiscounts += (decimal)(disc ?? 0);
                }
            }
            var pct = rnd.Next(3) == 0 ? (double?)rnd.Next(1, 30) : null;
            var subtotal = weighed.Sum() + Math.Round(piece, 2, MidpointRounding.AwayFromZero);
            var baseAmount = Math.Max(0m, Math.Round(subtotal - lineDiscounts, 2, MidpointRounding.AwayFromZero));
            var order = pct is { } p ? Math.Round(baseAmount * (decimal)p / 100m, 2, MidpointRounding.AwayFromZero) : 0m;
            var expected = Math.Max(0m, Math.Round(subtotal - lineDiscounts, 2, MidpointRounding.AwayFromZero) - order);

            Calc(Cart(pct, lines.ToArray())).TotalDue.Should().Be((double)expected, $"случай {n}: {Cart(pct, lines.ToArray()).ToJsonString()}");
        }
    }

    /// <summary>Эталон в тесте: цена до 2 знаков × количество до 3 знаков, половина вверх.</summary>
    private static decimal Ref(double qty, double price) =>
        Math.Round((decimal)qty, 3, MidpointRounding.AwayFromZero) * Math.Round((decimal)price, 2, MidpointRounding.AwayFromZero);

    // ───────────── причина «Сумма чека на сервере другая» ─────────────

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void Explain_NamesTheLine_AndTheDifference()
    {
        var kassa = Cart(null, Line(2, 50.00), Line(0.486, 66, weighed: true));
        kassa["items"]![0]!["product_name"] = "Хлеб";
        kassa["items"]![1]!["product_name"] = "Сыр весовой";
        // касса: 100,00 и 32,07 (весовая вниз). Сервер вернул 100,00 и 32,08.
        var server = Parse("{\"items\":[{\"line_total\":100.00},{\"line_total\":32.08}],\"total\":132.08}");
        var why = CheckoutTotalExplainer.Explain(kassa.ToJsonString(), server, 132.07m, 132.08m);

        why.ServerHasLines.Should().BeTrue();
        why.Lines.Should().ContainSingle();
        why.Lines[0].Index.Should().Be(2);
        why.Lines[0].Name.Should().Be("Сыр весовой");
        why.Lines[0].Kassa.Should().Be(32.07m);
        why.Lines[0].Server.Should().Be(32.08m);
        why.Lines[0].Difference.Should().Be(0.01m);
        why.CashierText.Should().Contain("Сыр весовой").And.Contain("32.07").And.Contain("32.08").And.Contain("+0.01");
        why.LogText.Should().Contain("РАЗНИЦА").And.Contain("132.07").And.Contain("132.08").And.Contain("весовая");
    }

    [Fact]
    public void Explain_LineTotalBeforeOrAfterLineDiscount_IsNotADifference()
    {
        var kassa = Cart(null, Line(1, 100, discount: 10));
        var gross = Parse("{\"items\":[{\"line_total\":100.00}],\"total\":90.00}");
        var net = Parse("{\"items\":[{\"line_total\":90.00}],\"total\":90.00}");
        CheckoutTotalExplainer.Explain(kassa.ToJsonString(), gross, 90m, 90m).Lines.Should().BeEmpty();
        CheckoutTotalExplainer.Explain(kassa.ToJsonString(), net, 90m, 90m).Lines.Should().BeEmpty();
    }

    [Fact]
    public void Explain_ServerSentNoLines_ReportsWhatTheTillCounted()
    {
        var kassa = Cart(10, Line(1, 100, discount: 10));
        var server = Parse("{\"total\":80.00,\"subtotal\":100.00,\"discount_total\":20.00}");
        var why = CheckoutTotalExplainer.Explain(kassa.ToJsonString(), server, 81m, 80m);

        why.ServerHasLines.Should().BeFalse();
        why.Lines.Should().BeEmpty();
        why.CashierText.Should().Contain("не прислал").And.Contain("100.00").And.Contain("10.00").And.Contain("9.00").And.Contain("20.00");
        why.LogText.Should().Contain("касса: подытог 100.00").And.Contain("сервер: подытог 100.00");
    }

    [Fact]
    public void Explain_DifferentLineCount_SaysSo_AndDoesNotGuessByIndex()
    {
        var kassa = Cart(null, Line(1, 10), Line(1, 10));
        var server = Parse("{\"items\":[{\"line_total\":20.00}],\"total\":20.00}");
        var why = CheckoutTotalExplainer.Explain(kassa.ToJsonString(), server, 20m, 20m);

        why.LineCountDiffers.Should().BeTrue();
        why.Lines.Should().BeEmpty();
        why.CashierText.Should().Contain("касса 2, сервер 1");
    }

    [Fact]
    public void Explain_BadKassaJson_DoesNotThrow()
    {
        var why = CheckoutTotalExplainer.Explain("{не json", Parse("{\"total\":10}"), 11m, 10m);
        why.Lines.Should().BeEmpty();
        why.CashierText.Should().NotBeNullOrWhiteSpace();
        CheckoutTotalExplainer.Explain((string?)null, Parse("{}"), 0m, 0m).LogText.Should().NotBeNull();
    }

    [Fact]
    public void Explain_TextIsFiveLanguages()
    {
        var kassa = Cart(null, Line(1, 10)).ToJsonString();
        var server = Parse("{\"items\":[{\"line_total\":10.50}],\"total\":10.50}");
        var texts = new List<string>();
        foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UserPreferences.Instance.Language = lang;
            texts.Add(CheckoutTotalExplainer.Explain(kassa, server, 10m, 10.5m).CashierText);
        }
        texts.Distinct().Should().HaveCount(5, "на каждом языке своя надпись");
    }

    // ───────────── «смена закрыта»: data.last_shift ─────────────

    private const string ShiftClosedBody = "{\"code\":\"shift_closed\",\"detail\":\"Смена закрыта\",\"data\":{\"last_shift\":{\"shift_id\":\"s-77\",\"closed_at\":\"2026-12-17T20:00:00Z\",\"close_reason\":\"auto_midnight\",\"closed_by\":\"system\"}}}";

    [Fact]
    public void LastShift_Parses_AllFields_AsUtc()
    {
        var info = LastShiftInfo.TryParse(Parse(ShiftClosedBody));
        info.Should().NotBeNull();
        info!.ShiftId.Should().Be("s-77");
        info.CloseReason.Should().Be(LastShiftInfo.AutoMidnight);
        info.ClosedBy.Should().Be("system");
        info.ClosedAtUtc.Should().Be(new DateTime(2026, 12, 17, 20, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void LastShift_TimeWithoutZone_IsTreatedAsUtc()
    {
        var info = LastShiftInfo.TryParse(Parse("{\"data\":{\"last_shift\":{\"closed_at\":\"2026-12-17T20:00:00\",\"close_reason\":\"manual\"}}}"));
        info!.ClosedAtUtc.Should().Be(new DateTime(2026, 12, 17, 20, 0, 0, DateTimeKind.Utc));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"code\":\"shift_closed\"}")]
    [InlineData("{\"data\":{}}")]
    [InlineData("{\"data\":{\"last_shift\":{}}}")]
    [InlineData("{\"data\":{\"last_shift\":\"x\"}}")]
    [InlineData("[1]")]
    public void LastShift_NoData_IsNull(string body) =>
        LastShiftInfo.TryParse(Parse(body)).Should().BeNull("без данных — всё как раньше");

    [Fact]
    public void LastShiftOf_OnlyForShiftClosedCode()
    {
        ShiftRefusal.LastShiftOf(new ApiException("x", 409, Parse(ShiftClosedBody))).Should().NotBeNull();
        ShiftRefusal.LastShiftOf(new ApiException("x", 409, Parse(ShiftClosedBody.Replace("shift_closed", "cash_short")))).Should().BeNull("чужой код — смену не трогаем");
        ShiftRefusal.LastShiftOf(new ApiException("x", 409)).Should().BeNull();
        ShiftRefusal.LastShiftOf(new InvalidOperationException()).Should().BeNull();
    }

    [Theory]
    [InlineData("manual", "вручную")]
    [InlineData("auto_midnight", "автоматически в полночь")]
    [InlineData("auto_24h", "автоматически через 24 ч")]
    [InlineData("employee_deleted", "сотрудник удалён")]
    public void ClosedNote_TimeLocal_AndReason(string reason, string words)
    {
        var closed = new DateTime(2026, 12, 17, 20, 0, 0, DateTimeKind.Utc);
        var local = closed.ToLocalTime();
        var note = ShiftRefusal.ClosedNote(new LastShiftInfo("s", closed, reason, "system"), nowLocal: local.AddMinutes(30));
        note.Should().Be($"Смена закрыта в {local:HH:mm} (местное время) — {words}.");
    }

    [Fact]
    public void ClosedNote_OtherDay_ShowsDate()
    {
        var closed = new DateTime(2026, 12, 16, 20, 0, 0, DateTimeKind.Utc);
        var local = closed.ToLocalTime();
        ShiftRefusal.ClosedNote(new LastShiftInfo(null, closed, LastShiftInfo.Auto24h, null), nowLocal: local.AddDays(1))
            .Should().Be($"Смена закрыта в {local:dd.MM HH:mm} (местное время) — автоматически через 24 ч.");
    }

    [Fact]
    public void ClosedNote_PartialData_AndNoData()
    {
        ShiftRefusal.ClosedNote(null).Should().BeNull();
        ShiftRefusal.ClosedNote(new LastShiftInfo("s", null, null, null)).Should().BeNull("есть только id — показывать нечего");
        ShiftRefusal.ClosedNote(new LastShiftInfo(null, null, LastShiftInfo.Manual, "user")).Should().Be("Смена закрыта — вручную.");
        ShiftRefusal.ClosedNote(new LastShiftInfo(null, null, null, "user")).Should().Be("Смена закрыта — вручную.", "закрыл человек, причины нет");
        ShiftRefusal.ClosedNote(new LastShiftInfo(null, null, "something_new", "system")).Should().BeNull("незнакомая причина не выдумывается");
        var closed = new DateTime(2026, 12, 17, 20, 0, 0, DateTimeKind.Utc);
        ShiftRefusal.ClosedNote(new LastShiftInfo(null, closed, "something_new", "system"), nowLocal: closed.ToLocalTime())
            .Should().Be($"Смена закрыта в {closed.ToLocalTime():HH:mm} (местное время).");
    }

    [Fact]
    public void ClosedNote_IsFiveLanguages()
    {
        var closed = new DateTime(2026, 12, 17, 20, 0, 0, DateTimeKind.Utc);
        var info = new LastShiftInfo(null, closed, LastShiftInfo.AutoMidnight, "system");
        var texts = new List<string>();
        foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UserPreferences.Instance.Language = lang;
            texts.Add(ShiftRefusal.ClosedNote(info, closed.ToLocalTime())!);
        }
        texts.Distinct().Should().HaveCount(5);
    }

    [Fact]
    public void FailedResult_CarriesLastShift()
    {
        var info = new LastShiftInfo("s", DateTime.UtcNow, LastShiftInfo.Manual, "user");
        var result = PosCheckoutResult.Failed("Смена закрыта", info);
        result.IsSuccess.Should().BeFalse();
        result.LastShift.Should().Be(info);
        PosCheckoutResult.Failed("x").LastShift.Should().BeNull();
    }
}
