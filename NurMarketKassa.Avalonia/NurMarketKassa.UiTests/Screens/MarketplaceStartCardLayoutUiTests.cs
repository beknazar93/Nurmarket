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

/// <summary>2026-12-13 (живая проверка на тестовой кассе «Старт», окно Маркетплейса 1016×859): страница функции, которой на «Старте» нет отдельным модулем
/// («Мясо: выход и учёт туш»), показывала длинную подпись «Чтобы установить — смените тариф на «Стандарт»…» одной строкой крупным шрифтом в блоке справа —
/// блок раздувался на всю ширину, название слева сжималось в колонку шириной в одну букву. Подпись переносится, название читается.</summary>
[Collection("UiScenarios")]
public sealed class MarketplaceStartCardLayoutUiTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "start-card-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly IDisposable _plan = SavedPlan.Keep(); // 2026-12-27 (Б1): имя, код и ключ компании тарифа и ключ данных ПК
    private IDisposable? _fixture;

    public MarketplaceStartCardLayoutUiTests() => TestHost.Ensure();

    public void Dispose()
    {
        _fixture?.Dispose();
        _plan.Dispose();
        ModalShell.WorkingAreaForTests = null;
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    [AvaloniaTheory]
    [InlineData(1016, 859, UiTheme.Dark, AppLanguage.Russian)]
    [InlineData(1024, 640, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1024, 640, UiTheme.Light, AppLanguage.Kyrgyz)]
    [InlineData(1366, 768, UiTheme.Light, AppLanguage.Uzbek)]
    public async Task StartPlan_StandardOnlyCard_TitleStaysReadable_AndHintWraps(int width, int height, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        _fixture = TariffBuilderFixture.Apply(_dir, "condition", "repair");
        SavedPlan.Set("Старт"); // 2026-12-27 (Б1): после фикстуры — она меняет ключ данных ПК, а сохранённый тариф действует только для этой компании
        ModalShell.WorkingAreaForTests = new Size(width, height);
        var window = new MarketplaceWindow();
        try
        {
            using (UiShot.Render(window, new UiSize(width, height))) { }
            var store = window.GetVisualDescendants().OfType<MarketplaceStoreView>().First();
            store.OpenItem("module:plu_catalog"); // 2026-12-19: «Мясо: выход и учёт туш» убрано из Маркетплейса — та же «только Стандарт» плитка: PLU в каталоге
            UiShot.Settle(6);
            var title = Tr.T("PLU весовых товаров в каталоге", "Каталогдо салмактуу товарлардын PLU коду", "PLU of weighed products in the catalog", "Katalogda tartılı ürünlerin PLU kodu", "Katalogda vaznli tovarlarning PLU kodi");
            var heading = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Text == title);
            heading.Bounds.Width.Should().BeGreaterThan(160, $"название «{title}» не сжато в узкую колонку ({width}×{height} {theme} {lang})");
            // крупная (18) подпись у кнопки — «Чтобы установить…»: переносится, а не растягивает блок на весь экран
            var big = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.FontSize == 18 && (t.Text ?? "").Length > 40).ToList();
            big.Should().NotBeEmpty("подпись «Чтобы установить — смените тариф…» у кнопки «Сменить тариф»");
            big.Should().Contain(t => t.Bounds.Width <= 321, "подпись у кнопки «Сменить тариф» переносится (до 320 точек), а не растягивает блок на весь экран");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
