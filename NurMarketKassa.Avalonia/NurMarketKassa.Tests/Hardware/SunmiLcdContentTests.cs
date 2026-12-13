using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;

namespace NurMarketKassa.Tests.Hardware;

/// <summary>2026-12-10: маленький экран покупателя Sunmi T2 mini (LED 128×40) — какие строки показываются (общая логика без Android API),
/// обрезка до ширины ряда, деньги общим видом (MoneyText), 5 языков, правило «включён сам».</summary>
[Collection("UserPreferences")]
public sealed class SunmiLcdContentTests : IDisposable
{
    private readonly AppLanguage _old = UserPreferences.Instance.Language;

    public SunmiLcdContentTests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose() => UserPreferences.Instance.Language = _old;

    private static CustomerDisplayCartSnapshot Cart(double total, params string[] titles) => new()
    {
        Lines = titles.Select(t => new CustomerDisplayLine { Title = t, Quantity = 1, LineTotal = total }).ToList(),
        Total = total,
        Subtotal = total,
    };

    [Fact]
    public void Idle_ShowsStoreAndWelcome_OrNurCrmWhenNoName()
    {
        var f = SunmiLcdContent.Build(new CustomerDisplayCartSnapshot(), CustomerDisplayPaymentStatus.Idle, "Магазин Ромашка");
        f.Top.Left.Should().Be("Магазин Ромашка");
        f.Top.Center.Should().BeTrue();
        f.Bottom.Left.Should().Be("Добро пожаловать");
        SunmiLcdContent.Build(new CustomerDisplayCartSnapshot(), CustomerDisplayPaymentStatus.Idle, "  ").Top.Left.Should().Be("NurCRM");
    }

    [Fact]
    public void WithItems_TopIsLastItem_BottomIsTotalOnSharedMoneyFormat()
    {
        var f = SunmiLcdContent.Build(Cart(1250, "Молоко 1 л", "Хлеб"), CustomerDisplayPaymentStatus.Idle, "X");
        // первая строка корзины — последний пробитый товар; 2026-12-11: справа — сумма строки (1 250,00).
        // 2026-12-12: название больше не режется по 16 знакам — размер шрифта подбирает SunmiLcdLayout по ширине в точках
        f.Top.Left.Should().Be("Молоко 1 л");
        f.Top.Right.Should().Be(MoneyText.Amount(1250.0));
        f.Bottom.Left.Should().Be("Итого:");
        f.Bottom.Right.Should().Be(MoneyText.Amount(1250.0)).And.Be("1 250,00");
    }

    [Fact]
    public void LastItemRow_ShowsPriceOfLine_ShortTitleStaysWhole_DiscountIsAddedBack()
    {
        // 2026-12-11 (аудит Android 11.12, п. 2.3): цена пробитого товара видна на маленьком экране
        var f = SunmiLcdContent.Build(Cart(45, "Хлеб"), CustomerDisplayPaymentStatus.Idle, "X");
        f.Top.Left.Should().Be("Хлеб");
        f.Top.Right.Should().Be("45,00");
        // как на большом экране — сумма строки до скидки
        var disc = new CustomerDisplayCartSnapshot
        {
            Lines = [new CustomerDisplayLine { Title = "Чай", Quantity = 1, LineTotal = 90, LineDiscount = 10 }],
            Total = 90,
        };
        SunmiLcdContent.Build(disc, CustomerDisplayPaymentStatus.Idle, "X").Top.Right.Should().Be("100,00");
        f.Top.ToPlain(SunmiLcdContent.MaxChars).Should().HaveLength(SunmiLcdContent.MaxChars);
    }

    [Fact]
    public void LongTitle_IsCutToRowWidth_WithEllipsis()
    {
        var f = SunmiLcdContent.Build(Cart(10, "Печенье овсяное с изюмом и шоколадом 400 г"), CustomerDisplayPaymentStatus.Idle, "X");
        (f.Top.Left.Length + 1 + f.Top.Right.Length).Should().BeLessOrEqualTo(SunmiLcdContent.LayoutChars);
        f.Top.Left.Should().EndWith("…");
        SunmiLcdContent.Fit("  коротко  ").Should().Be("коротко");
        SunmiLcdContent.Fit("а\nб").Should().Be("а б");
    }

    [Fact]
    public void BigAmount_ShortensLabelInsteadOfOverflowing()
    {
        var row = SunmiLcdContent.LabelAmount("Итого:", MoneyText.Amount(1234567.89), SunmiLcdContent.MaxChars);
        (row.Left.Length + 1 + row.Right.Length).Should().BeLessOrEqualTo(SunmiLcdContent.MaxChars);
        row.Right.Should().Be(MoneyText.Amount(1234567.89));
        var huge = SunmiLcdContent.LabelAmount("Итого:", "123 456 789 012,00", SunmiLcdContent.MaxChars);
        huge.Left.Should().BeEmpty();
        huge.Right.Length.Should().BeLessOrEqualTo(SunmiLcdContent.MaxChars);
    }

    [Fact]
    public void Payment_ShowsAmountToPay()
    {
        var f = SunmiLcdContent.Build(Cart(845, "A"), CustomerDisplayPaymentStatus.Processing, "X");
        f.Top.Left.Should().Be("К оплате");
        f.Bottom.Right.Should().Be("845,00 сом");
    }

    [Fact]
    public void AfterCashPayment_ShowsChangeThenThanks_ThenReturnsToIdle()
    {
        var paid = new CustomerDisplayCartSnapshot { CashReceived = 1000, ChangeDue = 155, PaidAmount = 845 };
        var f = SunmiLcdContent.Build(paid, CustomerDisplayPaymentStatus.Success, "X");
        f.Top.Left.Should().Be("Сдача:");
        f.Top.Right.Should().Be("155,00");
        f.Bottom.Left.Should().Be("Спасибо!");

        // без галочки «Показывать сдачу» — только благодарность и сколько оплачено
        var noChange = SunmiLcdContent.Build(paid, CustomerDisplayPaymentStatus.Success, "X", showChange: false);
        noChange.Top.Left.Should().Be("Спасибо!");
        noChange.Bottom.Left.Should().Be("Оплачено:");

        // 3 секунды прошли — простой
        var after = SunmiLcdContent.Build(new CustomerDisplayCartSnapshot(), CustomerDisplayPaymentStatus.Success, "Магазин", successExpired: true);
        after.Top.Left.Should().Be("Магазин");
    }

    [Fact]
    public void AfterCardPayment_NoChange_ShowsThanksAndPaid()
    {
        var card = new CustomerDisplayCartSnapshot { PaidAmount = 500 };
        var f = SunmiLcdContent.Build(card, CustomerDisplayPaymentStatus.Success, "X");
        f.Top.Left.Should().Be("Спасибо!");
        f.Bottom.Right.Should().Be("500,00");
        SunmiLcdContent.SuccessHoldMs.Should().Be(3000);
    }

    [Fact]
    public void Failed_AsksToSeeCashier()
    {
        var f = SunmiLcdContent.Build(Cart(10, "A"), CustomerDisplayPaymentStatus.Failed, "X");
        f.Top.Left.Should().Be("Оплата не прошла");
        f.Bottom.Left.Should().Be("К кассиру");
    }

    [Theory]
    [InlineData(AppLanguage.Russian, "Добро пожаловать", "Итого:")]
    [InlineData(AppLanguage.Kyrgyz, "Кош келиңиз", "Жыйынтык:")]
    [InlineData(AppLanguage.English, "Welcome", "Total:")]
    [InlineData(AppLanguage.Turkish, "Hoş geldiniz", "Toplam:")]
    [InlineData(AppLanguage.Uzbek, "Xush kelibsiz", "Jami:")]
    public void FiveLanguages(AppLanguage language, string welcome, string total)
    {
        UserPreferences.Instance.Language = language;
        SunmiLcdContent.Build(new CustomerDisplayCartSnapshot(), CustomerDisplayPaymentStatus.Idle, "X").Bottom.Left.Should().Be(welcome);
        SunmiLcdContent.Build(Cart(5, "A"), CustomerDisplayPaymentStatus.Idle, "X").Bottom.Left.Should().Be(total);
    }

    [Fact]
    public void AllTexts_FitRowWidth_InEveryLanguage()
    {
        foreach (var language in Enum.GetValues<AppLanguage>())
        {
            UserPreferences.Instance.Language = language;
            var frames = new[]
            {
                SunmiLcdContent.Build(new CustomerDisplayCartSnapshot(), CustomerDisplayPaymentStatus.Idle, "NurCRM"),
                SunmiLcdContent.Build(Cart(99999.99, "Товар"), CustomerDisplayPaymentStatus.Idle, "X"),
                SunmiLcdContent.Build(Cart(99999.99, "Товар"), CustomerDisplayPaymentStatus.Processing, "X"),
                SunmiLcdContent.Build(Cart(1, "Товар"), CustomerDisplayPaymentStatus.Failed, "X"),
                SunmiLcdContent.Build(new CustomerDisplayCartSnapshot { CashReceived = 100000, ChangeDue = 12345.67, PaidAmount = 87654.33 }, CustomerDisplayPaymentStatus.Success, "X"),
                SunmiLcdContent.Build(new CustomerDisplayCartSnapshot { PaidAmount = 87654.33 }, CustomerDisplayPaymentStatus.Success, "X"),
            };
            foreach (var frame in frames)
                foreach (var row in new[] { frame.Top, frame.Bottom })
                    (row.Left.Length + (row.Right.Length > 0 && row.Left.Length > 0 ? 1 : 0) + row.Right.Length)
                        .Should().BeLessOrEqualTo(SunmiLcdContent.LayoutChars, $"{language}: {frame}");
        }
    }

    [Fact]
    public void PlainRow_PadsAmountToTheRight_AndCentersSingleText()
    {
        new SunmiLcdRow("Итого:", "1 250,00").ToPlain(16).Should().Be("Итого:  1 250,00").And.HaveLength(16);
        new SunmiLcdRow("Привет", "", true).ToPlain(16).Should().Be("     Привет");
    }

    [Fact]
    public void Policy_AutoOnlyOnSunmiNonHandheld_WithoutRealSecondScreenOrMiniModel()
    {
        SunmiLcdPolicy.DefaultEnabled("SUNMI", "T2mini", false, false).Should().BeTrue();
        SunmiLcdPolicy.DefaultEnabled("SUNMI", "T2 mini", false, true).Should().BeTrue(); // mini — LED есть и при втором экране
        SunmiLcdPolicy.DefaultEnabled("SUNMI", "T2", false, true).Should().BeFalse();     // у T2 большой второй экран, LED нет
        SunmiLcdPolicy.DefaultEnabled("SUNMI", "V2", true, false).Should().BeFalse();     // ручной аппарат
        SunmiLcdPolicy.DefaultEnabled("Samsung", "T2mini", false, false).Should().BeFalse();
        SunmiLcdPolicy.DefaultEnabled("SUNMI", "T2mini", true, false).Should().BeTrue("2026-12-10: T2 mini — настольная, даже если размер экрана сказал «планшет»");
        SunmiLcdPolicy.DefaultEnabled("SUNMI", "V2", false, false).Should().BeFalse("V2 — ручная, даже если размер экрана сказал «терминал»");
        SunmiLcdPolicy.IsSunmi("Sunmi").Should().BeTrue();
        SunmiLcdPolicy.IsSunmi(null).Should().BeFalse();
    }
}
