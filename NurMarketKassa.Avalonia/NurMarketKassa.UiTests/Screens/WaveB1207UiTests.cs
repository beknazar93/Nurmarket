using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-07 (волна B, аудит 06.12 «дизайн и удобство», пп. 3, 6, 7): (а) «Финансы» 1024×640 — блок «Сервер недоступен» не рисует полосу прокрутки (вертикальная линия через текст и «Повторить»);
/// (б) «Финансы» и «Продажи» внутри оболочки владельца — без своих ☰ и «Назад»; (в) сенсорная тема — подписи под значками бокового меню владельца остаются и на 1024×640;
/// (г) «Приём товара» на низком окне: редкие поля шапки и кнопки панели свёрнуты (но достижимы), инструкция пустой таблицы — одна строка и «?», без налезаний и обрезки текста.</summary>
[Collection("UiScenarios")]
public sealed class WaveB1207UiTests : IDisposable
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly PropertyInfo IsOwnerProp = typeof(AppMode).GetProperty(nameof(AppMode.IsOwner))!;
    private readonly bool _savedIsOwner = AppMode.IsOwner;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-waveb-ui-" + Guid.NewGuid().ToString("N"));

    public WaveB1207UiTests()
    {
        TestHost.Ensure();
        Directory.CreateDirectory(_dir);
        ReceivingDraftStore.DataDirOverride = _dir;
        ReceivingDraftStore.Disabled = false;
        ReceivingDraftStore.ResetForTests();
        ReceivingViewPrefs.FileOverride = Path.Combine(_dir, "receiving-view.json");
        ReceivingViewPrefs.ResetForTests();
    }

    public void Dispose()
    {
        IsOwnerProp.SetValue(null, _savedIsOwner);
        ReceivingDraftStore.Disabled = true;
        ReceivingDraftStore.DataDirOverride = null;
        ReceivingDraftStore.ResetForTests();
        ReceivingViewPrefs.FileOverride = null;
        ReceivingViewPrefs.ReloadForTests();
        try { Directory.Delete(_dir, true); } catch (IOException) { /* антивирус */ }
    }

    // ---------------------------------------------------------------- (а) линия в «Финансах»

    [AvaloniaTheory]
    [InlineData(UiTheme.Light, AppLanguage.Russian)]
    [InlineData(UiTheme.Touch, AppLanguage.Kyrgyz)]
    public async Task Finance1024x640_OfflineBlock_HasNoScrollBar(UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiFake.Reset(); // 2026-12-21: заглушки «Финансов» от соседних тестов сняты — сервер отвечает сбоем, иначе вместо блока «Сервер недоступен» грузятся данные
        // 2026-12-23: соседние тесты (DebtRepaidCaptionUiTests, ReceiptHistoryPeriodTests) пишут в общую тестовую базу продажи «сейчас» — с ними «Финансы»
        // без связи честно показывают данные кассы, и блока нет. Сегодняшние продажи тестовой базы убираем.
        NurMarketKassa.Services.SoldLineItemsStore.RemoveSales(NurMarketKassa.Services.SoldLineItemsStore.KnownSaleIdsBetween(DateTime.Today.ToUniversalTime(), DateTime.Today.AddDays(1).ToUniversalTime()));
        UiShot.ResetPersistedStateForSnapshots();
        UiShot.Setup(theme, lang);
        var window = ScreenCatalog.Get("finance").Create();
        try
        {
            using var _ = UiShot.Render(window, UiSize.Small);
            UiShot.Settle(12, 40);
            var block = window.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("state-block") && b.IsEffectivelyVisible);
            block.Should().NotBeNull("без связи в «Финансах» на месте таблицы стоит блок «Сервер недоступен»");
            var scroll = block!.GetVisualDescendants().OfType<ScrollViewer>().First();
            scroll.Extent.Height.Should().BeLessThanOrEqualTo(scroll.Viewport.Height + 0.5, $"блок целиком влезает в 1024×640 без прокрутки: extent {scroll.Extent.Height}, viewport {scroll.Viewport.Height} ({theme} {lang})");
            block.GetVisualDescendants().OfType<ScrollBar>().Where(b => b.IsEffectivelyVisible && b.Orientation == Avalonia.Layout.Orientation.Vertical && b.Bounds.Width > 0 && b.Visibility != ScrollBarVisibility.Hidden
                && b.Maximum > 0).Should().BeEmpty("полоса прокрутки рисовала вертикальную линию через текст и «Повторить»");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ---------------------------------------------------------------- (б) одна навигация владельца

    [AvaloniaFact]
    public async Task OwnerSections_FinanceAndSales_HaveNoOwnHamburgerNorBack()
    {
        await TestHost.WarmAsync();
        IsOwnerProp.SetValue(null, true);
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var finance = TestHost.Services.GetRequiredService<FinanceWindow>();
        var sales = TestHost.Services.GetRequiredService<SalesWindow>();
        try
        {
            finance.AsOwnerSection();
            sales.AsOwnerSection();
            foreach (var w in new Window[] { finance, sales })
            {
                using var _ = UiShot.Render(w, UiSize.Large);
                UiShot.Settle(6, 30);
                w.GetVisualDescendants().OfType<Button>().Where(b => b.Name is "HamburgerButton" or "ExitButton" or "BackButton" && b.IsEffectivelyVisible)
                    .Should().BeEmpty($"в оболочке владельца у «{w.GetType().Name}» нет своих ☰ и «Назад»: навигация — боковое меню оболочки");
            }
        }
        finally
        {
            foreach (var w in new Window[] { finance, sales })
                w.Close();
            UiShot.Pump();
        }
    }

    // ---------------------------------------------------------------- (в) подписи бокового меню в сенсорной теме

    [AvaloniaTheory]
    [InlineData(1024, 640)]
    [InlineData(1366, 768)]
    public async Task OwnerRail_TouchTheme_KeepsCaptionsUnderIcons(int width, int height)
    {
        await TestHost.WarmAsync();
        UiShot.ResetPersistedStateForSnapshots();
        UiShot.Setup(UiTheme.Touch, AppLanguage.Kyrgyz);
        var window = new OwnerShellWindow();
        try
        {
            using var _ = UiShot.Render(window, new UiSize(width, height));
            UiShot.Settle(14, 40);
            var groups = window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("railGroup")).ToList();
            groups.Count.Should().BeGreaterThan(4, "в тёмной колонке есть кнопки групп");
            var labels = groups.Select(g => g.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Classes.Contains("railLabel"))).ToList();
            labels.Should().OnlyContain(t => t != null, "у каждой кнопки группы есть подпись");
            labels.Where(t => !t!.IsVisible).Select(t => t!.Text).Should().BeEmpty($"в сенсорной теме подписи не пропадают («только значки» — для остальных тем) ({width}x{height})");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    // ---------------------------------------------------------------- (г) «Приём товара» на низком окне

    private static void StubOwner()
    {
        UiFake.Reset();
        var fake = UiFake.Server;
        fake.Json("POST", "/api/users/auth/login/", 200,
            "{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест\",\"role\":\"owner\",\"can_view_settings\":true}}");
        fake.Json("GET", "/api/users/profile/", 200,
            "{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест\",\"role\":\"owner\",\"can_view_settings\":true,\"company\":{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}");
        fake.Json("GET", "/api/main/clients/", 200, "{\"count\":1,\"results\":[{\"id\":\"sa\",\"full_name\":\"Альфа Дистрибуция\",\"phone\":\"+996700000001\",\"type\":\"suppliers\"}]}");
        fake.Json("GET", "/api/main/suppliers/receipts/", 200, "{\"results\":[]}");
    }

    private static T Named<T>(Visual root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static List<string> Problems(Window window, string tag)
    {
        window.MouseMove(new Point(2, 2));
        foreach (var c in window.GetVisualDescendants().OfType<Control>().ToList())
            ToolTip.SetIsOpen(c, false);
        UiShot.Settle(4);
        var found = new List<string>();
        found.AddRange(FormFieldsOverlapUiTests.FindViolations(window, "purchases-receive-wave-b").Select(v => v.Key + " — " + v.Detail));
        found.AddRange(OverlapProbe.Find(window));
        found.AddRange(TextClipChecker.Find(window, "purchases-receive-wave-b", tag).Select(v => v.Detail));
        return found;
    }

    [AvaloniaTheory]
    [InlineData(1024, 640, UiTheme.Touch, AppLanguage.Russian)]
    [InlineData(1024, 640, UiTheme.Light, AppLanguage.Kyrgyz)]
    [InlineData(1366, 768, UiTheme.Light, AppLanguage.Russian)]
    public async Task Receive_ShortWindow_FoldsRareFields_AndStaysClean(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        StubOwner();
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
        var window = new PurchasesWindow();
        var tag = $"{w}x{h}-{theme}-{lang}";
        var short1024 = h < 700;
        try
        {
            using var _ = UiShot.Render(window, new UiSize(w, h));
            window.OpenReceive(null);
            UiShot.Settle(14, 30);

            var more = Named<Button>(window, "ReceiveMoreFieldsButton");
            var moreTools = Named<Button>(window, "ReceiveMoreToolsButton");
            var comment = Named<TextBox>(window, "ReceiveCommentBox");
            more.IsEffectivelyVisible.Should().Be(short1024, "«Комментарий, ЭСФ ▾» есть только на низком окне " + tag);
            moreTools.IsEffectivelyVisible.Should().Be(short1024, "«⋯» вместо «Обнулить» и «Очистить» только на низком окне " + tag);
            comment.IsEffectivelyVisible.Should().Be(!short1024, "комментарий свёрнут на низком окне, на высоком — на месте " + tag);
            var ky = lang == AppLanguage.Kyrgyz;
            foreach (var name in ky ? new[] { "Сандарды тазалоо", "Товарлар тизмесин тазалоо" } : new[] { "Очистить количества", "Очистить список товаров" })
            {
                var b = window.GetVisualDescendants().OfType<Button>().Single(x => Avalonia.Automation.AutomationProperties.GetName(x) == name);
                b.IsEffectivelyVisible.Should().Be(!short1024, $"«{name}» " + tag);
            }
            // пустая таблица: одна строка и «?», без сплошного абзаца
            window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "")
                .Should().NotContain(t => t.Contains("прокручивайте") || t.Contains("сыдырбаңыз"), "полная инструкция — только по «?» " + tag);
            var help = Named<Button>(window, "ReceiveEmptyHelpButton");
            help.IsEffectivelyVisible.Should().BeTrue("рядом со строкой — кнопка «?» " + tag);
            help.Bounds.Height.Should().BeGreaterThanOrEqualTo(44, "цель касания " + tag);

            Problems(window, tag).Should().BeEmpty("налезаний и обрезки текста нет " + tag);

            if (short1024)
            {
                // «Комментарий, ЭСФ ▾» открывает свёрнутые поля
                UiDrive.Click(window, more);
                UiShot.Settle(8, 30);
                comment.IsEffectivelyVisible.Should().BeTrue("по нажатию поля открываются " + tag);
                Named<TextBox>(window, "ReceiveCommentBox").Bounds.Height.Should().BeGreaterThan(0);
                Problems(window, tag + "-open").Should().BeEmpty("с раскрытыми полями тоже без налезаний " + tag);
            }
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
