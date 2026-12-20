using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-11 (замечание владельца по странице «Касса Плюс»: «оформление слабое, нет демо, описание неполное, инструкции нет»): ЕДИНАЯ схема страницы для ВСЕХ плиток-функций Маркетплейса —
/// местных и серверных (func:*), модулей, пакетов, «бывших Доп. функций». У каждой: «Что делает» (не короткая фраза), «Что внутри» (≥3 пункта), «Как начать» (3–6 шагов), «Для кого», демонстрация «Как работает»
/// (3–5 шагов макета или кадры окон), всё на 5 языках (непустое и не копия русского). Новая плитка без любого пункта — красный тест.</summary>
[Collection("UiScenarios")]
public sealed class MarketplaceFullPageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "fullpage-" + Guid.NewGuid().ToString("N")[..8]);
    private IDisposable? _fixture;

    public MarketplaceFullPageTests() => TestHost.Ensure();

    public void Dispose()
    {
        _fixture?.Dispose();
        FuncModules.Reset();
        ModalShell.WorkingAreaForTests = null;
        TariffDraft.ResetForTests();
    }

    public static IEnumerable<object[]> Languages() =>
        new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek }.Select(l => new object[] { l });

    private static string Code(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", AppLanguage.English => "en", AppLanguage.Turkish => "tr", _ => "ru" };

    private static string FuncJson() => """{"plan":"start","legacy_days":60,"items":[""" + string.Join(",", FuncModuleIds.All.Select(id =>
        $$"""{"id":"{{id}}","description":{"ru":"Описание {{id}}","ky":"Сүрөттөмө {{id}}","en":"About {{id}}","tr":"Açıklama {{id}}","uz":"Tavsif {{id}}"},"monthly":300,"price_start":300,"free_on_plan":false,"enabled":false,"source":"off","until":null,"permissions":["{{FuncRights.All.First(r => r.Module == id).Code}}"]}""")) + "]}";

    private IReadOnlyList<MarketplaceItem> Catalog()
    {
        _fixture?.Dispose();
        _fixture = TariffBuilderFixture.Apply(_dir, "condition", "repair");
        using var doc = JsonDocument.Parse(FuncJson());
        FuncModules.SetForTests(FuncModulesSnapshot.Parse(doc.RootElement.Clone()));
        return new LocalMarketplaceCatalogSource(_ => { }).GetItems().Where(i => i.Kind is MarketplaceKind.Feature or MarketplaceKind.Service && !i.IsComingSoon).ToList();
    }

    /// <summary>Что не хватает странице плитки (пусто — страница полная).</summary>
    internal static List<string> Gaps(MarketplaceItem i)
    {
        var gaps = new List<string>();
        if (string.IsNullOrWhiteSpace(i.BlurbText) || i.BlurbText.Length < 20)
            gaps.Add("строка «что делает»");
        if (i.LongDescription.Length < 90 || i.LongDescription.StartsWith("Описание ", StringComparison.Ordinal))
            gaps.Add("«Что делает» (полное)");
        if (i.Features.Count < 3)
            gaps.Add("«Что внутри» ≥3");
        if (i.HowTo.Count is < 3 or > 6)
            gaps.Add($"«Как начать» 3–6 шагов (сейчас {i.HowTo.Count})");
        if (i.Audience.Count < 1)
            gaps.Add("«Для кого»");
        if (!(i.MockDemo.Count is >= 3 and <= 5) && i.Steps.Count < 3 && i.Demo is null)
            gaps.Add($"демо «Как работает» (сейчас {i.MockDemo.Count})");
        return gaps;
    }

    [AvaloniaTheory]
    [MemberData(nameof(Languages))]
    public async Task Every_feature_tile_has_the_full_page_in_every_language(AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, lang);
        var items = Catalog();
        items.Count.Should().BeGreaterThan(40, "в каталоге все плитки-функции");
        var problems = items.Select(i => (i.Id, Gaps: Gaps(i))).Where(x => x.Gaps.Count > 0).Select(x => $"{x.Id}: {string.Join("; ", x.Gaps)}").ToList();
        if (lang == AppLanguage.Russian)
            File.WriteAllLines(Path.Combine(Path.GetTempPath(), "nurmarket-tests", "fullpage-gaps.txt"), problems);
        problems.Should().BeEmpty($"{lang}: у каждой плитки-функции полная страница");
    }

    [AvaloniaFact]
    public async Task Func_tile_texts_are_translated_not_copied_from_russian()
    {
        await TestHost.WarmAsync();
        string Sig(MarketplaceItem i) => i.LongDescription + "|" + string.Join("|", i.HowTo) + "|" + string.Join("|", i.Features) + "|" + string.Join("|", i.Audience);
        var ru = new Dictionary<string, string>();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        foreach (var i in Catalog().Where(i => i.Id.StartsWith("func:", StringComparison.Ordinal)))
            ru[i.Id] = Sig(i);
        ru.Should().HaveCount(11);
        var same = new List<string>();
        foreach (var lang in new[] { AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UiShot.Setup(UiTheme.Light, lang);
            foreach (var i in Catalog().Where(i => i.Id.StartsWith("func:", StringComparison.Ordinal)))
                if (Sig(i) == ru[i.Id])
                    same.Add($"{i.Id} {lang}");
        }
        same.Should().BeEmpty("тексты страниц модулей-функций переведены на все языки");
    }

    [AvaloniaFact]
    public async Task Func_header_shows_module_not_the_kassa_version()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var cards = Catalog().Where(i => i.Id.StartsWith("func:", StringComparison.Ordinal)).ToList();
        cards.Should().OnlyContain(c => c.VersionIsMinimum && c.Version == "", "сервер min_app_version не прислал — версии нет, шапка пишет «Модуль NurCRM»");
    }

    // ───────────── вёрстка страницы: 1024×640, 1366×768, 1920×1080, светлая и тёмная тема ─────────────

    public static IEnumerable<object[]> PageCases()
    {
        foreach (var theme in new[] { UiTheme.Light, UiTheme.Dark })
        {
            yield return new object[] { 1024, 640, theme, AppLanguage.Russian };
            yield return new object[] { 1366, 768, theme, AppLanguage.Russian };
            yield return new object[] { 1920, 1080, theme, AppLanguage.Russian };
            yield return new object[] { 1024, 640, theme, AppLanguage.Kyrgyz };
        }
    }

    private static readonly string[] LocalTiles = ["loyalty", "timesheet", "analytics", "pricetag", "bulktag", "labeleditor", "export", "telegram", "shiftstats", "language"];

    [AvaloniaTheory]
    [MemberData(nameof(PageCases))]
    public async Task Func_and_local_tile_pages_are_complete_and_do_not_clip_or_overlap(int width, int height, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        Catalog(); // реестр компании и модули-функции сервера
        ModalShell.WorkingAreaForTests = new Size(width, height);
        var window = new MarketplaceWindow();
        try
        {
            using (UiShot.Render(window, new UiSize(width, height))) { }
            var store = window.GetVisualDescendants().OfType<MarketplaceStoreView>().First();
            foreach (var id in FuncModuleIds.All.Select(i => "func:" + i).Concat(LocalTiles))
            {
                store.OpenItem(id);
                UiShot.Settle(4);
                var all = UiDrive.AllText(window);
                foreach (var title in new[] { Tr.T("Что делает", "Эмне кылат", "What it does", "Ne yapar", "Nima qiladi"), Tr.T("Как пользоваться", "Кантип колдонуу", "How to use it", "Nasıl kullanılır", "Qanday foydalaniladi") })
                    if (id.StartsWith("func:", StringComparison.Ordinal))
                        all.Should().Contain(title, $"{id} {width}×{height} {theme} {lang}: раздел «{title}» на странице");
                if (id.StartsWith("func:", StringComparison.Ordinal))
                {
                    window.GetVisualDescendants().OfType<MarketplaceMockDemoPlayer>().Should().ContainSingle($"{id}: демонстрация вместо баннера с одной фразой");
                    all.Should().Contain(Tr.T("Модуль NurCRM", "NurCRM модулу", "NurCRM module", "NurCRM modülü", "NurCRM moduli"), $"{id}: в шапке «Модуль NurCRM», а не версия кассы");
                    all.Should().NotContain(Tr.T("версия ", "версия ", "version ", "sürüm ", "versiya "), $"{id}: версии кассы в шапке нет");
                }
                TextClipChecker.Find(window, $"full-{id}", Code(lang)).Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{id} {width}×{height} {theme} {lang}: текст не обрезан");
                FormFieldsOverlapUiTests.FindViolations(window, $"full-{id}").Select(v => v.Key + " — " + v.Detail).Should().BeEmpty($"{id} {width}×{height} {theme} {lang}: поля и подписи не налезают");
            }
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
