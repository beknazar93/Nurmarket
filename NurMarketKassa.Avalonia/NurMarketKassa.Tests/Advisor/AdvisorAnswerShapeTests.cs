using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Advisor;

/// <summary>2026-12-04 (ИИ-советник, первая волна): разбор служебных блоков «ПОЧЕМУ:» и «ДАЛЕЕ:» в конце ответа.</summary>
public sealed class AdvisorAnswerShapeTests
{
    [Fact]
    public void Why_and_next_are_cut_from_the_end()
    {
        var shape = AdvisorAnswerShape.Parse("Выручка упала на 12 %.\nПодробности ниже.\n\nПОЧЕМУ:\n• Меньше чеков: 40 против 52\n• Не было хлеба\n\nДАЛЕЕ: Покажи, какие товары упали сильнее всего");

        shape.Body.Should().Be("Выручка упала на 12 %.\nПодробности ниже.");
        shape.Why.Should().Equal("Меньше чеков: 40 против 52", "Не было хлеба");
        shape.Next.Should().Be("Покажи, какие товары упали сильнее всего");
    }

    [Fact]
    public void Markdown_decoration_and_inline_item_are_understood()
    {
        var shape = AdvisorAnswerShape.Parse("Выручка выросла.\r\n**ПОЧЕМУ:** • Больше чеков\r\n- Выше средний чек\r\n**ДАЛЕЕ:** Покажи продажи по дням");

        shape.Body.Should().Be("Выручка выросла.");
        shape.Why.Should().Equal("Больше чеков", "Выше средний чек");
        shape.Next.Should().Be("Покажи продажи по дням");
    }

    [Theory]
    [InlineData("Вчера всё как обычно.")]
    [InlineData("Почему мало продаж? Потому что выходной.")]
    [InlineData("| Причина | Сумма |\n|---|---|\n| ПОЧЕМУ: | 5 |")]
    [InlineData("ПОЧЕМУ:\n• первое\n\nА это обычный абзац после списка.")]
    public void Ordinary_text_is_not_touched(string answer)
    {
        var shape = AdvisorAnswerShape.Parse(answer);

        shape.Body.Should().Be(answer);
        shape.Why.Should().BeEmpty();
        shape.Next.Should().BeNull();
    }

    [Fact]
    public void Empty_next_gives_no_button_and_long_next_is_cut()
    {
        AdvisorAnswerShape.Parse("Итог.\nДАЛЕЕ:").Should().Match<AdvisorAnswerShape.Shape>(s => s.Body == "Итог." && s.Next == null);

        var next = AdvisorAnswerShape.Parse("Итог.\nДАЛЕЕ: " + new string('а', 400)).Next!;
        next.Length.Should().Be(AdvisorAnswerShape.MaxNextLength);
        next.Should().EndWith("…");
    }

    [Fact]
    public void Answer_made_of_blocks_only_stays_whole()
    {
        const string answer = "ПОЧЕМУ:\n• По данным причину не видно";

        AdvisorAnswerShape.Parse(answer).Body.Should().Be(answer);
    }

    [Fact]
    public void Rule_is_sent_for_a_text_question_and_not_for_a_photo()
    {
        var build = typeof(TelegramAiChat).GetMethod("BuildOwnerSystem", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        string SystemText(bool image)
        {
            var tuple = build.Invoke(null, new object?[] { "Как прошёл вчерашний день?", Array.Empty<AiSection>(), new AiAccess(true, true, true, true), image, null, false })!;
            return (string)tuple.GetType().GetField("Item1")!.GetValue(tuple)!;
        }

        SystemText(false).Should().Contain(AdvisorAnswerShape.Rule);
        SystemText(true).Should().NotContain("ФОРМА ОТВЕТА");
    }
}
