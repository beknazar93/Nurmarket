using System.Collections;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-04 (ИИ-советник, первая волна): каталог готовых запросов и карточки только ставят текст в поле; «Почему так?» по кнопке; «Дальше» — тоже в поле;
/// строка хода работы под этапами; плитки «неделя к неделе». Разрешения 1920×1080, 1366×768, 1024×768.</summary>
[Collection("UiScenarios")]
public sealed class AdvisorPrompts1204UiTests
{
    public static IEnumerable<object[]> Cases() => new[]
    {
        new object[] { 1920, 1080, AppLanguage.Russian },
        new object[] { 1366, 768, AppLanguage.Uzbek },
        new object[] { 1024, 768, AppLanguage.Kyrgyz },
    };

    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static object? Invoke(AiAdvisorWindow window, string method, params object?[] args) =>
        typeof(AiAdvisorWindow).GetMethod(method, Hidden)!.Invoke(window, args);

    private static T Field<T>(AiAdvisorWindow window, string name) => (T)typeof(AiAdvisorWindow).GetField(name, Hidden)!.GetValue(window)!;

    private static Button Named(Window window, string name) => window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UiShot.Settle(4, 20);
    }

    private static Rect In(Control c, Window w) => new(c.TranslatePoint(default, w)!.Value, c.Bounds.Size);

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public async Task Prompts_only_fill_the_input_and_fit(int width, int height, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var window = new AiAdvisorWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(width, height));
            UiShot.Settle(8, 20);
            var tag = $"{width}x{height} {lang}";
            var input = Field<TextBox>(window, "_input");
            var messages = Field<StackPanel>(window, "_messages");
            var before = messages.Children.Count;

            var tabs = window.GetVisualDescendants().OfType<Button>().Where(b => b.Name?.StartsWith("AdvisorPromptTab_", StringComparison.Ordinal) == true).ToList();
            tabs.Should().HaveCount(6, tag);
            for (var i = 0; i < tabs.Count; i++)
            {
                var r = In(tabs[i], window);
                r.Right.Should().BeLessThanOrEqualTo(window.Bounds.Width + 0.5, tag);
                r.X.Should().BeGreaterThanOrEqualTo(-0.5, tag);
                for (var j = i + 1; j < tabs.Count; j++)
                {
                    var cross = r.Intersect(In(tabs[j], window));
                    (cross.Width > 0.5 && cross.Height > 0.5).Should().BeFalse($"разделы {i} и {j} не налезают ({tag})");
                }
            }

            Click(Named(window, "AdvisorPromptTab_sales"));
            var week = Named(window, "AdvisorPrompt_week");
            week.IsEffectivelyVisible.Should().BeTrue(tag);
            var items = window.GetVisualDescendants().OfType<Button>().Where(b => b.Name?.StartsWith("AdvisorPrompt_", StringComparison.Ordinal) == true).ToList();
            items.Count.Should().BeGreaterThanOrEqualTo(4);
            for (var i = 0; i + 1 < items.Count; i++)
                In(items[i + 1], window).Top.Should().BeGreaterThanOrEqualTo(In(items[i], window).Bottom - 0.5, $"запросы идут друг под другом ({tag})");
            items.Should().OnlyContain(b => In(b, window).Right <= window.Bounds.Width + 0.5 && In(b, window).X >= -0.5, tag);
            Click(week);
            input.Text.Should().Be(AdvisorPromptCatalog.All.First(p => p.Id == "week").Full);
            input.CaretIndex.Should().Be(input.Text!.Length);
            messages.Children.Count.Should().Be(before, "запрос не отправляется сам");

            var card = Field<WrapPanel>(window, "_quick").Children.OfType<Button>().First();
            Click(card);
            input.Text.Should().Be((string)card.Tag!, "прежние карточки тоже ставят вопрос в поле");
            messages.Children.Count.Should().Be(before);

            Click(Named(window, "AdvisorPromptTab_sales"));
            window.GetVisualDescendants().OfType<Button>().Should().NotContain(b => b.Name == "AdvisorPrompt_week", "повторное нажатие сворачивает");

            // Ответ с «Почему так» и «Дальше».
            var body = (SelectableTextBlock)Invoke(window, "AddBubble", "Выручка за неделю упала на 12 %.", false)!;
            var next = "Покажи, какие товары упали сильнее всего за прошедшую неделю по сравнению с позапрошлой";
            Invoke(window, "AddShapeExtras", body, new[] { "Меньше чеков: 40 против 52", "Не было хлеба три дня подряд" }, next);
            UiShot.Settle(6, 20);
            window.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Name == "AdvisorWhyText").IsEffectivelyVisible
                .Should().BeFalse("пункты скрыты, пока не нажали");
            Click(Named(window, "AdvisorWhy"));
            var shown = window.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Name == "AdvisorWhyText");
            shown.IsEffectivelyVisible.Should().BeTrue(tag);
            shown.Text.Should().Contain("40 против 52");
            In(shown, window).Right.Should().BeLessThanOrEqualTo(window.Bounds.Width + 0.5, tag);
            ((string)Invoke(window, "CopyText", body)!).Should().Contain("упала на 12 %").And.Contain("Не было хлеба");
            var step = Named(window, "AdvisorNextStep");
            In(step, window).Right.Should().BeLessThanOrEqualTo(window.Bounds.Width + 0.5, tag);
            In(step, window).Top.Should().BeGreaterThanOrEqualTo(In(shown, window).Bottom - 0.5, tag);
            var count = messages.Children.Count;
            Click(step);
            input.Text.Should().Be(next);
            messages.Children.Count.Should().Be(count);
            var saved = ((IEnumerable)Invoke(window, "CurrentLines")!).Cast<object>().Last();
            ((string?)saved.GetType().GetProperty("Why")!.GetValue(saved)).Should().Contain("Не было хлеба");

            // Ход работы под этапами.
            var tuple = Invoke(window, "AddStageBubble")!;
            var thinking = (SelectableTextBlock)tuple.GetType().GetField("Item1")!.GetValue(tuple)!;
            Invoke(window, "SetStageDetail", thinking, "Смотрю: Склад…");
            UiShot.Settle(4, 20);
            var detail = ((Panel)thinking.Parent!).Children.OfType<TextBlock>().Single(t => t.Tag as string == "stage-detail");
            detail.IsEffectivelyVisible.Should().BeTrue(tag);
            detail.Text.Should().Be("Смотрю: Склад…");

            var clipped = TextClipChecker.Find(window, "advisor-prompts", lang == AppLanguage.Kyrgyz ? "ky" : lang == AppLanguage.Uzbek ? "uz" : "ru");
            clipped.Where(v => v.Detail.Contains("AdvisorPrompt") || v.Detail.Contains("AdvisorWhy") || v.Detail.Contains("AdvisorNext")).Should().BeEmpty(tag);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Week_question_gets_three_tiles_counted_by_the_program()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var current = new OwnerPeriodStats.Period("week", "7 дней", new DateTime(2026, 11, 27), new DateTime(2026, 12, 3), 80000, 400, 200, 20000, 25);
        var previous = new OwnerPeriodStats.Period("prev", "прошлые 7", new DateTime(2026, 11, 20), new DateTime(2026, 11, 26), 100000, 500, 200, 30000, 30);
        var method = typeof(AiAdvisorWindow).GetMethod("WeekTiles", Hidden)!;
        var tiles = ((IEnumerable)method.Invoke(null, new object[] { new OwnerPeriodStats.Comparison("week_vs_prev", "Неделя", current, previous) })!)
            .Cast<OwnerMorningReport.Tile>().ToList();

        tiles.Select(t => t.Title.Split(',')[0]).Should().Equal("Выручка", "Чеки", "Средний чек");
        tiles[1].Value.Should().Be("400");
        tiles[0].Deltas.Single().Percent.Should().BeApproximately(-20, 0.01);
        tiles[1].Deltas.Single().Percent.Should().BeApproximately(-20, 0.01);
        tiles[2].Deltas.Single().Percent.Should().BeApproximately(0, 0.01);
    }
}
