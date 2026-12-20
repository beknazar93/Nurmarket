using System.Text.Json;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-19 (замечание владельца: «описание в Маркетплейсе не очень подробное, нет гифки и инструкции использования»): храповик для ПЛАТНЫХ серверных карточек — у каждой есть
/// (а) демо-анимация «Как работает» (3–5 кадров), (б) пошаговая инструкция «Как пользоваться» — 3–6 СВОИХ шагов (не заглушка «Что вы увидите…», которую FillGaps дописывает сам),
/// (в) подробное «Что делает» (≥ 180 знаков, с примером в цифрах), (г) «Для кого» — на всех пяти языках. Состав: 29 модулей сервера (TariffBuilderFixture.Live) + «Учёт мяса по тушам» (carcasses) +
/// «ИИ-контроль кассы» + 11 модулей-функций (func:*). Новая платная карточка без любого пункта — красный тест. Исключения (<see cref="HowToDebt"/>) — только «дозаполнить»; расширять список нельзя.</summary>
[Collection("UiScenarios")]
public sealed class MarketplaceHowToTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "howto-" + Guid.NewGuid().ToString("N")[..8]);
    private IDisposable? _fixture;

    public MarketplaceHowToTests() => TestHost.Ensure();

    public void Dispose()
    {
        _fixture?.Dispose();
        FuncModules.Reset();
        ModalShell.WorkingAreaForTests = null;
        TariffDraft.ResetForTests();
    }

    /// <summary>ДОЗАПОЛНИТЬ (список только сокращается, расширять запрещено — ограничение проверяет <see cref="The_debt_list_only_shrinks"/>): платные карточки, у которых пока нет своих 3+ шагов «Как пользоваться»
    /// (на странице стоит заглушка «Что вы увидите…» из последнего кадра демо).</summary>
    private static readonly string[] HowToDebt = [];

    /// <summary>Карточки со своей страницей и текстом в MarketplaceContent.* (Смета, Прокат, Ремонт, Trade-in): у них свои шаги, их проверяет MarketplaceFullPageTests.</summary>
    private static bool OwnCard(string id) => Array.IndexOf(ModuleIds.WithOwnCard, id) >= 0;

    /// <summary>Шаги карточки как на странице: явные шаги записи демо (func:*, carcasses) либо «включить» + «где найти» из текста модуля + дописанные «как пользоваться».</summary>
    private static string[] StepsOf(string id)
    {
        var own = MarketplaceDemos.HowToOf(id);
        return own.Count > 0 ? own.ToArray() : (MarketplaceModuleContent.TextOf(id)?.Steps ?? []).Concat(MarketplaceDemos.ExtraStepsOf(id)).ToArray();
    }

    private static IEnumerable<string> PaidIds() =>
        TariffBuilderFixture.LiveIds.Concat(TariffBuilderFixture.Extra.Select(m => m.Id)).Append(MarketplaceFeatureCards.AiCashControl).Append(MarketplaceFeatureCards.AiProcurement).Append(MarketplaceFeatureCards.MeatCounter).Where(i => !OwnCard(i))
            .Concat(FuncModuleIds.All.Select(i => "func:" + i));

    public static IEnumerable<object[]> Languages() =>
        new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek }.Select(l => new object[] { l });

    [AvaloniaFact]
    public async Task The_debt_list_only_shrinks()
    {
        await TestHost.WarmAsync();
        HowToDebt.Length.Should().BeLessThanOrEqualTo(0, "список «дозаполнить» не растёт: новая платная карточка сразу получает свои шаги и демо");
    }

    [AvaloniaTheory]
    [MemberData(nameof(Languages))]
    public async Task Every_paid_server_card_has_demo_own_steps_full_text_and_audience(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var problems = new List<string>();
        foreach (var id in PaidIds())
        {
            var gaps = new List<string>();
            var demo = MarketplaceDemos.StepsOf(id);
            if (demo.Count is < 3 or > 5)
                gaps.Add($"демо ({demo.Count} кадров)");
            if (!HowToDebt.Contains(id))
            {
                var steps = StepsOf(id);
                if (steps.Length is < 3 or > 6)
                    gaps.Add($"свои шаги 3–6 (сейчас {steps.Length})");
                else if (steps.Any(s => s.Trim().Length < 20))
                    gaps.Add("шаг короче 20 знаков");
            }
            var what = MarketplaceDemos.WhatOf(id);
            if (what.Length == 0)
                what = MarketplaceModuleContent.TextOf(id)?.What ?? "";
            if (what.Length < 180)
                gaps.Add($"«Что делает» {what.Length} знаков (нужно ≥ 180)");
            else if (!what.Any(char.IsDigit))
                gaps.Add("в «Что делает» нет примера в цифрах");
            var audience = MarketplaceDemos.AudienceOf(id);
            if (audience.Count == 0)
                audience = MarketplaceModuleContent.TextOf(id)?.Audience ?? [];
            if (audience.Count == 0)
                gaps.Add("«Для кого»");
            if (gaps.Count > 0)
                problems.Add($"{id}: {string.Join("; ", gaps)}");
        }
        if (lang == AppLanguage.Russian)
            File.WriteAllLines(Path.Combine(Path.GetTempPath(), "nurmarket-tests", "howto-gaps.txt"), problems);
        problems.Should().BeEmpty($"{lang}: у каждой платной серверной карточки есть демо, свои шаги «Как пользоваться», подробное описание и «Для кого»");
    }

    [AvaloniaFact]
    public async Task Paid_card_steps_are_translated_not_copied_from_russian()
    {
        await TestHost.WarmAsync();
        string Sig(string id) => string.Join("|", StepsOf(id));
        var ru = new Dictionary<string, string>();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        foreach (var id in PaidIds())
            ru[id] = Sig(id);
        var same = new List<string>();
        foreach (var lang in new[] { AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UiShot.Setup(UiTheme.Light, lang);
            foreach (var id in PaidIds())
                if (Sig(id) == ru[id])
                    same.Add($"{id} {lang}");
        }
        same.Should().BeEmpty("шаги «Как пользоваться» переведены на все языки");
    }

    /// <summary>Платная карточка «Учёт мяса по тушам» — в каталоге (сервер включает её компаниям) со всей страницей: демо, 4–6 шагов, «Что делает», карточка «Мясо: выход и учёт туш» из каталога убрана.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(Languages))]
    public async Task Carcasses_card_is_complete_and_and_has_no_old_yield_card(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        _fixture?.Dispose();
        _fixture = TariffBuilderFixture.ApplyWithServerExtras(_dir, "condition", "repair");
        var items = new LocalMarketplaceCatalogSource(_ => { }).GetItems().ToList();
        var card = items.Single(i => i.Id == "module:" + ModuleIds.Carcasses);
        MarketplaceFullPageTests.Gaps(card).Should().BeEmpty($"{lang}: страница «Учёт мяса по тушам» полная");
        card.HowTo.Count.Should().BeInRange(4, 6, $"{lang}: инструкция по шагам");
        card.MockDemo.Count.Should().BeInRange(4, 5, $"{lang}: демо — строка чека → «Туша…» → список туш → выбранная туша");
        card.Benefits.Count.Should().Be(3);
        items.Should().NotContain(i => i.Id == "module:" + ModuleIds.CarcassYield, "2026-12-19: карточка «Мясо: выход и учёт туш» убрана из Маркетплейса по решению владельца (неправильная)");
        card.LongDescription.Should().NotContain("Мясо: выход", "в описании нет сравнения с убранной карточкой");
        var marker = lang switch { AppLanguage.Kyrgyz => "Союш…", AppLanguage.Uzbek => "Tusha…", AppLanguage.English => "Carcass…", AppLanguage.Turkish => "Karkas…", _ => "Туша…" };
        card.LongDescription.Should().Contain(marker, $"{lang}: «Что делает» называет кнопку в строке чека");
        string.Join(" ", card.HowTo).Should().Contain(marker, $"{lang}: шаги называют кнопку в строке чека");
        string.Join(" ", card.MockDemo.SelectMany(s => s.Scene.Parts.OfType<MockButton>().Select(b => b.Text))).Should().Contain(marker, $"{lang}: в демо кнопка из кассы");
    }
}
