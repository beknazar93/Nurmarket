using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Hardware;

namespace NurMarketKassa.Tests.Hardware;

/// <summary>2026-12-12 (жалоба владельца с настоящего Sunmi T2 Mini: «Добро пожаловат» вместо «Добро пожаловать»): подбор размера шрифта под ряд 128×40 —
/// всё помещается целиком, обрезка только крайняя и с «…», сумма справа не режется. Мера ширины подменена: знак ≈ 0,56 размера шрифта
/// (запас против «Roboto Condensed Bold» на Android), поэтому тест не зависит от Android.</summary>
[Collection("UserPreferences")]
public sealed class SunmiLcdLayoutTests : IDisposable
{
    private const float Usable = 128f - 2 * 3f; // поля по 3 точки (AndroidSunmiLcd.BaseMargin)
    private static readonly Func<string, float, float> Measure = (text, size) => text.Length * size * 0.56f;
    private readonly AppLanguage _old = UserPreferences.Instance.Language;

    public void Dispose() => UserPreferences.Instance.Language = _old;

    private static float Width(SunmiLcdRowLayout l) =>
        Measure(l.Left, l.TextSize) + Measure(l.Right, l.TextSize) + (l.Left.Length > 0 && l.Right.Length > 0 ? SunmiLcdLayout.Gap : 0f);

    [Fact]
    public void Greeting_RussianFull_FitsWholeBySmallerFont_NotCut()
    {
        var row = new SunmiLcdRow("Добро пожаловать", "", true);
        var l = SunmiLcdLayout.Fit(row, Usable, Measure);
        l.Left.Should().Be("Добро пожаловать", "жалоба владельца: последние буквы терялись");
        l.Truncated.Should().BeFalse();
        l.TextSize.Should().BeLessThan(SunmiLcdLayout.MaxSize).And.BeGreaterOrEqualTo(SunmiLcdLayout.MinSize);
        Width(l).Should().BeLessOrEqualTo(Usable);
    }

    [Fact]
    public void ShortText_KeepsBiggestFont()
    {
        var l = SunmiLcdLayout.Fit(new SunmiLcdRow("Хлеб", "45,00"), Usable, Measure);
        l.TextSize.Should().Be(SunmiLcdLayout.MaxSize);
        l.Truncated.Should().BeFalse();
    }

    [Theory]
    [InlineData(AppLanguage.Russian)]
    [InlineData(AppLanguage.Kyrgyz)]
    [InlineData(AppLanguage.English)]
    [InlineData(AppLanguage.Turkish)]
    [InlineData(AppLanguage.Uzbek)]
    public void EveryLanguage_TypicalFrames_FitWithoutCutting(AppLanguage language)
    {
        UserPreferences.Instance.Language = language;
        var carts = new[]
        {
            new CustomerDisplayCartSnapshot(),
            new CustomerDisplayCartSnapshot { Lines = [new CustomerDisplayLine { Title = "Молоко 1 л", Quantity = 1, LineTotal = 95 }], Total = 95 },
            new CustomerDisplayCartSnapshot { Lines = [new CustomerDisplayLine { Title = "Хлеб", Quantity = 2, LineTotal = 90 }], Total = 12345.5 },
            new CustomerDisplayCartSnapshot { CashReceived = 2000, ChangeDue = 155, PaidAmount = 845, Total = 845 },
        };
        foreach (var status in new[] { CustomerDisplayPaymentStatus.Idle, CustomerDisplayPaymentStatus.Processing, CustomerDisplayPaymentStatus.Success, CustomerDisplayPaymentStatus.Failed })
            foreach (var cart in carts)
            {
                var frame = SunmiLcdContent.Build(cart, status, "NurMarket");
                foreach (var row in new[] { frame.Top, frame.Bottom })
                {
                    var l = SunmiLcdLayout.Fit(row, Usable, Measure);
                    Width(l).Should().BeLessOrEqualTo(Usable, $"{language} {status}: {row}");
                    l.Truncated.Should().BeFalse($"{language} {status}: {row} — типичная строка помещается целиком");
                    l.Left.Should().Be(row.Left);
                    l.Right.Should().Be(row.Right);
                }
            }
        // отдельно: четыре приветствия и «Сдача»/«Итого» всех языков
        SunmiLcdLayout.Fit(new SunmiLcdRow(SunmiLcdContent.Build(new CustomerDisplayCartSnapshot(), CustomerDisplayPaymentStatus.Idle, "X").Bottom.Left, "", true), Usable, Measure)
            .Truncated.Should().BeFalse();
    }

    [Fact]
    public void LongTitle_IsShrunkFirst_ThenCutWithEllipsis_AmountStaysWhole()
    {
        var row = new SunmiLcdRow("Печенье овсяное с изюмом и шоколадом 400 г", "1 250,00");
        var l = SunmiLcdLayout.Fit(row, Usable, Measure);
        l.TextSize.Should().Be(SunmiLcdLayout.MinSize, "сначала самый мелкий шрифт, потом обрезка");
        l.Truncated.Should().BeTrue();
        l.Left.Should().EndWith("…").And.NotBe(row.Left);
        row.Left.StartsWith(l.Left[..^1], StringComparison.Ordinal).Should().BeTrue("обрезан только конец");
        l.Right.Should().Be("1 250,00");
        Width(l).Should().BeLessOrEqualTo(Usable);
    }

    [Fact]
    public void MediumTitle_FitsBySmallerFontWithoutCut()
    {
        var l = SunmiLcdLayout.Fit(new SunmiLcdRow("Молоко Домик 1л", "95,00"), Usable, Measure);
        l.Truncated.Should().BeFalse();
        l.TextSize.Should().BeLessThan(SunmiLcdLayout.MaxSize);
        l.Left.Should().Be("Молоко Домик 1л");
        Width(l).Should().BeLessOrEqualTo(Usable);
    }

    [Fact]
    public void AmountLongerThanScreen_OnlyAmountRemains_CutWithEllipsis()
    {
        var l = SunmiLcdLayout.Fit(new SunmiLcdRow("Итого:", "123 456 789 012 345 678,00"), Usable, Measure);
        l.Left.Should().BeEmpty();
        l.Truncated.Should().BeTrue();
        Width(l).Should().BeLessOrEqualTo(Usable);
    }

    [Fact]
    public void Property_AnyRow_NeverWiderThanUsable()
    {
        var rnd = new Random(12);
        for (var i = 0; i < 500; i++)
        {
            string Word(int max) => new string(Enumerable.Range(0, rnd.Next(0, max)).Select(_ => "абвгдежзий лмн0123456789,"[rnd.Next(25)]).ToArray()).Trim();
            var row = new SunmiLcdRow(Word(60), Word(22), rnd.Next(2) == 0);
            var l = SunmiLcdLayout.Fit(row, Usable, Measure);
            Width(l).Should().BeLessOrEqualTo(Usable + 0.01f, row.ToString());
            l.TextSize.Should().BeInRange(SunmiLcdLayout.MinSize, SunmiLcdLayout.MaxSize);
        }
    }

    [Fact]
    public void TestFrame_HasTwoRowsWithAmount_InAllLanguages()
    {
        foreach (var language in Enum.GetValues<AppLanguage>())
        {
            UserPreferences.Instance.Language = language;
            var f = SunmiLcdContent.TestFrame();
            f.Top.Left.Should().NotBeNullOrWhiteSpace();
            f.Bottom.Right.Should().Be(MoneyText.Amount(1234.5));
            SunmiLcdLayout.Fit(f.Top, Usable, Measure).Truncated.Should().BeFalse();
        }
    }
}
