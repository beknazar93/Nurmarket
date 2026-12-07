using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-06 (ТЗ «Склад лучше UMAG», волна 1 «слепая ревизия»; решение владельца): кассир при включённой настройке «Ревизия вслепую» не видит учёт, разницу и деньги по расхождению
/// (ни в строке, ни в карточке, ни в подвале, ни в окне «Завершить ревизию»), остатки на вкладке «Склад» скрыты, пока идёт ревизия; расхождения — только после PIN владельца или бейджа
/// старшего. Владелец и администратор видят всё сразу. Роль — настоящая (вход по поддельному серверу), PIN/бейдж подменён готовым ответом (RevisionAskSeniorOverride).</summary>
[Collection("UiScenarios")]
public sealed class RevisionBlindUiTests : IDisposable
{
    private const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
    private const double BookQuantity = 137; // приметное число: на экране слепого кассира его быть не должно
    private readonly List<CatalogProductTileVm> _saved;
    private readonly bool _savedBlind = UserPreferences.Instance.RevisionBlind;

    public RevisionBlindUiTests()
    {
        TestHost.Ensure();
        _saved = CatalogCacheService.Products.ToList();
    }

    public void Dispose()
    {
        UserPreferences.Instance.RevisionBlind = _savedBlind;
        SetStatic("RevisionAskSeniorOverride", null);
        SetStatic("RevisionSyncOverride", null);
        try { RevisionDraftStore.Delete(); } catch (IOException) { /* антивирус */ }
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
    }

    private static void SetStatic(string name, object? value) => typeof(WarehouseWindow).GetProperty(name, Hidden)!.SetValue(null, value);

    private static object? Call(object target, string method, params object?[] args) =>
        target.GetType().GetMethods(Hidden).Single(m => m.Name == method && m.GetParameters().Length == args.Length).Invoke(target, args);

    private static bool WaitFor(Func<bool> condition, int ms = 8000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition() && DateTime.UtcNow < until)
            UiShot.Settle(1, 30);
        return condition();
    }

    private static void SetCatalog()
    {
        UiShot.Settle(10, 30);
        CatalogCacheService.Products.Clear();
        for (var i = 1; i <= 4; i++)
            CatalogCacheService.Products.Add(new CatalogProductTileVm("rb1206-" + i, "Товар ревизии " + i, "130 сом", false)
            {
                Barcode = "46000001206" + i.ToString("00"), Unit = "шт", Quantity = BookQuantity, PurchasePrice = 100,
            });
    }

    private static async Task LoginAsync(string role)
    {
        UiFake.Reset();
        var fake = UiFake.Server;
        var settings = role is "owner" or "admin" ? "true" : "false";
        fake.Json("POST", "/api/users/auth/login/", 200,
            $"{{\"access\":\"test-access\",\"refresh\":\"test-refresh\",\"user\":{{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест\",\"role\":\"{role}\",\"can_view_settings\":{settings}}}}}");
        fake.Json("GET", "/api/users/profile/", 200,
            $"{{\"id\":\"u1\",\"email\":\"cashier@test.kg\",\"full_name\":\"Тест\",\"role\":\"{role}\",\"can_view_settings\":{settings},\"company\":{{\"id\":\"fake-company-1\",\"name\":\"Тест\"}}}}");
        await TestHost.Services.GetRequiredService<NurMarketApiClient>().LoginAsync("cashier@test.kg", "12345678");
    }

    private static RevisionSession? Rev(WarehouseWindow w) => (RevisionSession?)typeof(WarehouseWindow).GetField("_rev", Hidden)!.GetValue(w);

    private static bool StockHidden(WarehouseWindow w) => (bool)typeof(WarehouseWindow).GetProperty("RevisionStockHidden", Hidden)!.GetValue(w)!;

    /// <summary>Открыть вкладку «Ревизия» и начать ревизию (сервер — заглушка, остатки с этого компьютера).</summary>
    private static WarehouseWindow BeginRevision(UiSize size)
    {
        SetStatic("RevisionSyncOverride", (Func<CancellationToken, Task<CatalogSyncResult>>)(_ => Task.FromResult(new CatalogSyncResult { Success = true })));
        var window = TestHost.Services.GetRequiredService<WarehouseWindow>();
        UiShot.Render(window, size);
        UiShot.Settle(10);
        SetCatalog();
        var tabs = UiDrive.Find<TabControl>(window, "WarehouseTabs");
        tabs.SelectedItem = UiDrive.Find<TabItem>(window, "RevisionTabItem");
        UiShot.Settle(8);
        Call(window, "RevisionBeginAsync", false);
        WaitFor(() => Rev(window) is not null, 20000).Should().BeTrue("ревизия начата");
        UiShot.Settle(10);
        return window;
    }

    private static void ScanAndCount(WarehouseWindow window, string barcode, string number)
    {
        var search = window.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible && (t.Watermark?.ToString() ?? "").StartsWith("Скан или поиск"));
        search.Focus();
        UiShot.Pump();
        foreach (var ch in barcode)
            window.KeyTextInput(ch.ToString());
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Enter, Avalonia.Input.RawInputModifiers.None);
        UiShot.Settle(10);
        window.KeyTextInput(number);
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Enter, Avalonia.Input.RawInputModifiers.None);
        UiShot.Settle(10);
    }

    private static string RevisionScreenText(WarehouseWindow window)
    {
        window.UpdateLayout();
        return UiDrive.AllText(window);
    }

    private static List<string> Overlaps(WarehouseWindow window)
    {
        window.UpdateLayout();
        var found = new List<string>(OverlapProbe.Find(window));
        found.AddRange(FormFieldsOverlapUiTests.FindViolations(window, "revision-blind-1206").Select(v => v.Key + " — " + v.Detail));
        return found;
    }

    [AvaloniaTheory]
    [InlineData(1366, 768, UiTheme.Light, AppLanguage.Russian)]
    [InlineData(1024, 640, UiTheme.Touch, AppLanguage.Russian)]
    public async Task Cashier_BlindRevision_ShowsNoBookNoDifference_AndNoWarehouseStock(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await LoginAsync("cashier");
        UserPreferences.Instance.RevisionBlind = true;
        var window = BeginRevision(new UiSize(w, h));
        try
        {
            var session = Rev(window)!;
            RevisionRowView_ShowBook().Should().BeFalse("слепой режим: колонок «Учёт» и «Разница» нет");
            ((bool)typeof(WarehouseWindow).GetProperty("RevisionBlindNow", Hidden)!.GetValue(window)!).Should().BeTrue();

            // пересчитали: 100 при учёте 137 — недостача 37, но кассир этого не видит
            ScanAndCount(window, "4600000120601", "100");
            session.Rows.First(r => r.ProductId == "rb1206-1").Fact.Should().Be(100);

            var text = RevisionScreenText(window);
            text.Should().NotContain("137", "учётный остаток слепому кассиру не показывается");
            text.Should().NotContain("37", "разница тоже");
            text.Should().NotContain("Учёт").And.NotContain("Разница").And.NotContain("Сумма разницы").And.NotContain("Закупка");
            text.Should().NotContain("расхожд", "число расхождений не раскрываем (фильтр, подвал, сообщение)");
            text.Should().Contain("Посчитано 1 из 4").And.Contain("не посчитано 3");
            text.Should().Contain("100", "свой факт кассир видит");

            var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => UiDrive.LabelOf(b) ?? "").ToList();
            buttons.Should().NotContain(b => b.Contains("Сошлось") || b.Contains("Выгрузить") || b.Contains("Пересчёт дня"), "«Факт равен учёту», выгрузка с учётом и подбор «Пересчёта дня» — только после подтверждения старшего");
            Overlaps(window).Where(p => p.Contains("Revision") || p.Contains("rev")).Should().BeEmpty("поля слепого экрана не налезают друг на друга " + w + "x" + h);

            // остатки на вкладке «Склад» скрыты, пока идёт ревизия
            StockHidden(window).Should().BeTrue();
            window.Classes.Contains("rev-blind").Should().BeTrue();
            var tabs = UiDrive.Find<TabControl>(window, "WarehouseTabs");
            tabs.SelectedItem = UiDrive.Find<TabItem>(window, "ProductsTabItem");
            UiShot.Settle(10);
            var grid = window.GetVisualDescendants().OfType<DataGrid>().First(g => g.Name == "ProductsGrid");
            grid.Columns.Where(c => c.SortMemberPath == "Quantity").Should().OnlyContain(c => !c.IsVisible, "колонка «Остаток» скрыта");
            window.GetVisualDescendants().OfType<Avalonia.Controls.Border>().Where(b => b.Classes.Contains("stock")).Should().OnlyContain(b => !b.IsEffectivelyVisible, "плашки остатка не видны");
        }
        finally
        {
            Call(window, "RevisionDetach");
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Cashier_RevealDifferences_OnlyAfterSeniorPinOrBadge()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await LoginAsync("cashier");
        UserPreferences.Instance.RevisionBlind = true;
        var window = BeginRevision(new UiSize(1366, 768));
        try
        {
            var session = Rev(window)!;
            ScanAndCount(window, "4600000120601", "100");
            var asked = 0;

            // PIN не принят — расхождения не показываются
            SetStatic("RevisionAskSeniorOverride", (Func<Task<(bool, string?)>>)(() => { asked++; return Task.FromResult<(bool, string?)>((false, null)); }));
            var denied = (Task<bool>)Call(window, "RevisionRevealAsync", session)!;
            WaitFor(() => denied.IsCompleted).Should().BeTrue();
            denied.Result.Should().BeFalse();
            asked.Should().Be(1);
            session.BlindApprovedBy.Should().BeNull();
            RevisionRowView_ShowBook().Should().BeFalse();
            RevisionScreenText(window).Should().NotContain("137").And.NotContain("Разница");

            // бейдж старшего принят — учёт, разница и расхождения видны, кто подтвердил — запомнен
            SetStatic("RevisionAskSeniorOverride", (Func<Task<(bool, string?)>>)(() => Task.FromResult<(bool, string?)>((true, "Айгуль (бейдж)"))));
            var granted = (Task<bool>)Call(window, "RevisionRevealAsync", session)!;
            WaitFor(() => granted.IsCompleted).Should().BeTrue();
            granted.Result.Should().BeTrue();
            session.BlindApprovedBy.Should().Be("Айгуль (бейдж)");
            UiShot.Settle(10);
            RevisionRowView_ShowBook().Should().BeTrue();
            var text = RevisionScreenText(window);
            text.Should().Contain("Учёт").And.Contain("Разница").And.Contain("137").And.Contain("−37").And.Contain("с расхождением 1");
        }
        finally
        {
            Call(window, "RevisionDetach");
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Cashier_HandOff_SavesDraft_AndKeepsWarehouseStockHidden_UntilDraftIsGone()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await LoginAsync("cashier");
        UserPreferences.Instance.RevisionBlind = true;
        var window = BeginRevision(new UiSize(1366, 768));
        try
        {
            ScanAndCount(window, "4600000120601", "100");
            Call(window, "RevisionHandOff", Rev(window)!);
            UiShot.Settle(10);
            Rev(window).Should().BeNull("рабочий экран закрыт");
            RevisionDraftStore.Peek().Should().NotBeNull("подсчёт сохранён в черновик для старшего");
            RevisionDraftStore.Peek()!.Counted.Should().Be(1);
            StockHidden(window).Should().BeTrue("черновик не проведён — остатки на «Складе» по-прежнему скрыты");

            RevisionDraftStore.Delete();
            Call(window, "RevisionApplyStockHiding");
            StockHidden(window).Should().BeFalse("ревизия закончена — остатки на месте");
            window.Classes.Contains("rev-blind").Should().BeFalse();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-07 (аудит 07.12, дыра №8): слепая ревизия обходилась — остаток был виден на плитках и в списке ГЛАВНОГО экрана кассы. Пока ревизия идёт, слепому кассиру остаток каталога скрыт;
    /// владельцу, при выключенной настройке и после ревизии — виден.</summary>
    [AvaloniaFact]
    public async Task MainCatalog_HidesStockFromBlindCashier_WhileRevisionIsOpen()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        RevisionBlindGate.ResetForTests();
        RevisionBlindGate.NoteDraft(false);
        try
        {
            await LoginAsync("cashier");
            UserPreferences.Instance.RevisionBlind = true;
            using var built = NurMarketKassa.UiTests.Harness.CatalogListFixture.Create(1366, 700);
            UiShot.Render(built.Window).Dispose();
            built.View.Classes.Contains("rev-blind").Should().BeFalse("ревизии нет — остатки на месте");

            RevisionBlindGate.SetSessionOpen(true);
            WaitFor(() => built.View.Classes.Contains("rev-blind"), 4000).Should().BeTrue("подсчёт открыт — каталог скрывает остаток слепому кассиру");
            UiShot.Render(built.Window).Dispose();
            var stockTexts = built.View.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("rev-stock")).ToList();
            stockTexts.Should().NotBeEmpty("у плитки, шапки колонки и строки списка есть метка остатка");
            stockTexts.Should().OnlyContain(t => t.Opacity == 0, "остаток прозрачный — место осталось, раскладка не прыгает");

            UserPreferences.Instance.RevisionBlind = false;
            RevisionBlindGate.Refresh();
            WaitFor(() => !built.View.Classes.Contains("rev-blind"), 4000).Should().BeTrue("настройка выключена — как раньше");

            UserPreferences.Instance.RevisionBlind = true;
            RevisionBlindGate.Refresh();
            WaitFor(() => built.View.Classes.Contains("rev-blind"), 4000).Should().BeTrue();
            RevisionBlindGate.SetSessionOpen(false);
            WaitFor(() => !built.View.Classes.Contains("rev-blind"), 4000).Should().BeTrue("ревизия закончена — остаток снова виден");

            await LoginAsync("owner");
            RevisionBlindGate.SetSessionOpen(true);
            built.View.Classes.Contains("rev-blind").Should().BeFalse("владелец видит остатки всегда");
            UiShot.Settle(6, 30);
            built.View.Classes.Contains("rev-blind").Should().BeFalse();
        }
        finally
        {
            RevisionBlindGate.ResetForTests();
        }
    }

    [AvaloniaFact]
    public async Task BlindFinishDialog_ShowsOnlyCounted_AndReturnsChoice()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var type = typeof(WarehouseWindow).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.Dialogs.RevisionBlindFinishDialog")!;
        var s = RevisionSession.Start(Enumerable.Range(1, 4).Select(i => new CatalogProductTileVm("fd" + i, "Товар " + i, "10,00 сом", false) { Quantity = BookQuantity, Barcode = "4600000130" + i.ToString("000") }).ToList(),
            new RevisionOptions { PersistDraft = false });
        s.SetFact(s.Rows[0], 100);
        var dialog = (Window)Activator.CreateInstance(type, Hidden | System.Reflection.BindingFlags.CreateInstance, null, new object[] { s.GetTotals() }, null)!;
        try
        {
            UiShot.Render(dialog, new UiSize(640, 420));
            UiShot.Settle(6);
            var text = UiDrive.AllText(dialog);
            text.Should().Contain("Посчитано 1 из 4").And.Contain("Не посчитано: 3");
            text.Should().NotContain("137").And.NotContain("−37").And.NotContain("Недостача").And.NotContain("Излишек");
            var labels = dialog.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => UiDrive.LabelOf(b) ?? "").ToList();
            labels.Should().Contain(l => l.Contains("Передать на проверку")).And.Contain(l => l.Contains("Показать расхождения"));
            UiDrive.Click(dialog, UiDrive.ButtonByText(dialog, "Передать на проверку"));
            type.GetProperty("Choice", Hidden)!.GetValue(dialog)!.ToString().Should().Be("Handoff");
        }
        finally
        {
            dialog.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Owner_SeesBookAndDifferenceAtOnce_EvenWithBlindSetting_AndStockStaysOnWarehouse()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await LoginAsync("owner");
        UserPreferences.Instance.RevisionBlind = true;
        var window = BeginRevision(new UiSize(1366, 768));
        try
        {
            RevisionRowView_ShowBook().Should().BeTrue();
            ((bool)typeof(WarehouseWindow).GetProperty("RevisionBlindNow", Hidden)!.GetValue(window)!).Should().BeFalse();
            ScanAndCount(window, "4600000120601", "100");
            var text = RevisionScreenText(window);
            text.Should().Contain("Учёт").And.Contain("Разница").And.Contain("137").And.Contain("с расхождением 1");
            StockHidden(window).Should().BeFalse("старшему остатки на «Складе» не скрываем");
        }
        finally
        {
            Call(window, "RevisionDetach");
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task SettingOff_CashierSeesEverything_AsBefore()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        await LoginAsync("cashier");
        UserPreferences.Instance.RevisionBlind = false;
        var window = BeginRevision(new UiSize(1366, 768));
        try
        {
            RevisionRowView_ShowBook().Should().BeTrue();
            ScanAndCount(window, "4600000120601", "100");
            RevisionScreenText(window).Should().Contain("137").And.Contain("Разница");
            StockHidden(window).Should().BeFalse();
        }
        finally
        {
            Call(window, "RevisionDetach");
            window.Close();
            UiShot.Pump();
        }
    }

    private static bool RevisionRowView_ShowBook() =>
        (bool)typeof(WarehouseWindow).Assembly.GetType("NurMarketKassa.AvaloniaHost.Views.RevisionRowView")!.GetProperty("ShowBook")!.GetValue(null)!;
}
