using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Marketplace;

/// <summary>2026-12-20: деление описания карточки Маркетплейса на пункты списка (просьба владельца: «не длинным текстом»).</summary>
public sealed class MarketplaceTextTests
{
    [Fact]
    public void Russian_SplitsIntoSentences()
    {
        var parts = MarketplaceText.SplitSentences("Наборы «Для плова» кладутся в чек одним нажатием. Каждая позиция — отдельная строка! Видно ли остаток? «Окупаемость» над каталогом.");
        parts.Should().Equal(
            "Наборы «Для плова» кладутся в чек одним нажатием.",
            "Каждая позиция — отдельная строка!",
            "Видно ли остаток?",
            "«Окупаемость» над каталогом.");
    }

    [Fact]
    public void Kyrgyz_SplitsIntoSentences()
    {
        var parts = MarketplaceText.SplitSentences("Топтомдор чекке бир басуу менен түшөт. Өзүн актоо сабы көрүнөт; Ө, Ү, Ң тамгалары менен. Үй. Өзүнчө сап.");
        parts.Should().HaveCount(4);
        parts[0].Should().Be("Топтомдор чекке бир басуу менен түшөт.");
        parts[2].Should().Be("Үй.");
    }

    [Fact]
    public void English_SplitsIntoSentences()
    {
        var parts = MarketplaceText.SplitSentences("Sets go into the receipt in one tap. Each item is a separate line. The “Weigh” window has buttons. 5 buttons are shown.");
        parts.Should().Equal(
            "Sets go into the receipt in one tap.",
            "Each item is a separate line.",
            "The “Weigh” window has buttons.",
            "5 buttons are shown.");
    }

    [Theory]
    [InlineData("Мясо, рёбра и т. е. Вырезка тоже. Нажмите кнопку.", "Мясо, рёбра и т. е. Вырезка тоже.")]
    [InlineData("Берите, напр. Вырезку или рёбра. Нажмите кнопку.", "Берите, напр. Вырезку или рёбра.")]
    [InlineData("Use any item, e.g. A rib. Then press the button.", "Use any item, e.g. A rib.")]
    [InlineData("Бывают мясо, рёбра и т. д. в наборе. Нажмите кнопку.", "Бывают мясо, рёбра и т. д. в наборе.")]
    public void Abbreviations_AreNotSentenceEnds(string text, string first)
    {
        var parts = MarketplaceText.SplitSentences(text);
        parts.Should().HaveCount(2);
        parts[0].Should().Be(first);
    }

    [Fact]
    public void AbbreviationAtEnd_FollowedByCapital_DoesNotSplitOnRub()
    {
        // «руб.» перечислено как сокращение: после него заглавная буква не режет текст — по требованию «не резать на руб.».
        MarketplaceText.SplitSentences("Скидка 100 руб. Нажмите кнопку.").Should().HaveCount(1);
    }

    [Fact]
    public void TdAtSentenceEnd_StillSplits()
    {
        var parts = MarketplaceText.SplitSentences("Мясо, рёбра, кости и т. д. Нажмите кнопку.");
        parts.Should().Equal("Мясо, рёбра, кости и т. д.", "Нажмите кнопку.");
    }

    [Fact]
    public void Numbers_AreNotCut()
    {
        MarketplaceText.SplitSentences("Чайник за 1 800 сом при скидке 0,5 кг и 1.5 м. продаётся").Should().HaveCount(1);
        var parts = MarketplaceText.SplitSentences("Чайник за 1 800 сом. Кнопка 0,5 кг. Версия 2.0 готова. Всё.");
        parts.Should().Equal("Чайник за 1 800 сом.", "Кнопка 0,5 кг.", "Версия 2.0 готова.", "Всё.");
    }

    [Fact]
    public void NumberedItem_IsNotCut()
    {
        MarketplaceText.SplitSentences("1. Нажмите кнопку. 2. Выберите набор.").Should().Equal("1. Нажмите кнопку.", "2. Выберите набор.");
    }

    [Fact]
    public void NoTrailingDot_LastSentenceKept()
    {
        MarketplaceText.SplitSentences("Первое предложение. Второе без точки").Should().Equal("Первое предложение.", "Второе без точки");
    }

    [Theory]
    [InlineData("Одно предложение без точки")]
    [InlineData("Одно предложение с точкой.")]
    [InlineData("Это т. д. и всё, нет заглавной после точки.")]
    public void SingleSentence_StaysAsIs(string text)
    {
        var parts = MarketplaceText.SplitSentences(text);
        parts.Should().Equal(text);
    }

    [Fact]
    public void LowercaseAfterDot_DoesNotSplit()
    {
        MarketplaceText.SplitSentences("Версия 1. и дальше идёт текст").Should().HaveCount(1);
    }

    [Fact]
    public void ClosingQuoteAfterDot_StaysWithSentence()
    {
        MarketplaceText.SplitSentences("Нажмите «Готово.» Затем закройте окно.").Should().Equal("Нажмите «Готово.»", "Затем закройте окно.");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_ReturnsNothing(string? text)
    {
        MarketplaceText.SplitSentences(text).Should().BeEmpty();
    }
}
