using FluentAssertions;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Advisor;

/// <summary>2026-12-04 (ИИ-советник, первая волна): каталог готовых запросов — разделы розницы, языки, права и тумблеры.</summary>
[Collection("UserPreferences")] // 2026-12-05: меняет общее состояние (настройки, язык, статические подмены) — не параллельно
public sealed class AdvisorPromptCatalogTests
{
    private static IReadOnlyList<AdvisorPrompt> For(Func<string, bool>? has = null, Func<string, bool>? cap = null) =>
        AdvisorPromptCatalog.For(has ?? (_ => true), cap ?? (_ => true));

    [Fact]
    public void Six_retail_sections_each_with_prompts()
    {
        AdvisorPromptCatalog.Categories.Select(c => c.Id).Should().Equal("sales", "goods", "stock", "money", "debts", "shifts");
        foreach (var category in AdvisorPromptCatalog.Categories)
            For().Count(p => p.CategoryId == category.Id).Should().BeGreaterThanOrEqualTo(2, category.Id);
        AdvisorPromptCatalog.All.Select(p => p.Id).Should().OnlyHaveUniqueItems();
        AdvisorPromptCatalog.All.Where(p => p.Tool is not null).Select(p => p.Tool).Should()
            .BeEquivalentTo(AdvisorPromptCatalog.ToolInvoicePhoto, AdvisorPromptCatalog.ToolBankStatement, AdvisorPromptCatalog.ToolSupplierOrder);
    }

    [Fact]
    public void Every_prompt_is_detailed_in_five_languages_without_foodservice_words()
    {
        var saved = UserPreferences.Instance.Language;
        try
        {
            var seen = new Dictionary<string, HashSet<string>>();
            foreach (var language in Enum.GetValues<AppLanguage>())
            {
                UserPreferences.Instance.Language = language;
                foreach (var p in AdvisorPromptCatalog.All)
                {
                    p.Short.Should().NotBeNullOrWhiteSpace();
                    p.Full.Length.Should().BeGreaterThanOrEqualTo(60, $"{p.Id} ({language})");
                    (p.Short + " " + p.Full).ToLowerInvariant().Should().NotContainAny("меню блюд", "техкарт", "фудкост", "блюд", "food cost");
                    if (!seen.TryGetValue(p.Id, out var set))
                        seen[p.Id] = set = new HashSet<string>();
                    set.Add(p.Full);
                }
            }
            seen.Values.Should().OnlyContain(s => s.Count == 5, "у каждого запроса пять разных переводов");
        }
        finally
        {
            UserPreferences.Instance.Language = saved;
        }
    }

    [Fact]
    public void Prompts_follow_permissions_and_switches()
    {
        For(has: p => p != PosPermissions.ViewAnalytics).Should().NotContain(p => p.Permission == PosPermissions.ViewAnalytics)
            .And.NotContain(p => p.Id == "profit" || p.Id == "abc" || p.Id == "bank");
        For(has: p => p != PosPermissions.ViewClients).Should().NotContain(p => p.Id == "debtors" || p.Id == "remind");
        For(has: p => p != PosPermissions.ViewProducts).Should().NotContain(p => p.CategoryId == "stock");
        For(cap: c => c != "priv.purchase").Should().NotContain(p => p.Id == "profit" || p.Id == "low_markup");
        For(cap: c => c != "act.stock").Should().NotContain(p => p.Id == "write_off");
        For(cap: c => c != "pro.hints").Should().BeEmpty();
    }

    [Fact]
    public void Chat_title_is_the_short_name_only_for_an_unchanged_catalog_prompt()
    {
        var week = AdvisorPromptCatalog.All.First(p => p.Id == "week");

        AdvisorPromptCatalog.TitleFor(week.Full).Should().Be(week.Short);
        AdvisorPromptCatalog.TitleFor(week.Full + " И по дням.").Should().BeNull();
        AdvisorPromptCatalog.TitleFor("").Should().BeNull();
    }
}
