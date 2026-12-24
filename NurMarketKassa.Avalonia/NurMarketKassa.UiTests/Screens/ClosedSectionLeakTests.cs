using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-07 (память владельца, живая проверка 1.17.81, Б-J1): разделы программы владельца после закрытия должны уходить из памяти. Раздел открывается ТАК ЖЕ,
/// как в программе (OwnerShellWindow.OpenSection — вся обвязка оболочки: масштаб, отслеживание ввода, Esc, подписки Closed), закрывается (Window.Close — как при закрытии
/// спрятанного раздела по простою), затем идут сборки мусора; слабая ссылка на окно обязана очиститься (так же, как её проверяет ClosedObjectWatch). Красный тест — утечка:
/// закрытый раздел кто-то держит (статическое событие без отписки, анимация на общих часах, таймер, замыкание в статическом кэше…); сообщение теста называет цепочку удержания
/// от статического поля (Harness/HeapPath.cs).</summary>
public sealed class ClosedSectionLeakTests
{
    private static T Svc<T>() where T : notnull => TestHost.Services.GetRequiredService<T>();

    /// <summary>Разделы, как их создаёт OwnerShellWindow (OpenSection(key, create)).</summary>
    private static readonly Dictionary<string, Func<Window>> Sections = new()
    {
        ["purchases"] = () => new PurchasesWindow(),
        ["warehouse"] = () => Svc<WarehouseWindow>(),
        // AsSalesAndFinance — internal (отражение: приложение для теста не менялось)
        ["sales+finance"] = () => (Window)typeof(FinanceWindow).GetMethod("AsSalesAndFinance", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(Svc<FinanceWindow>(), null)!,
        ["finance"] = () => Svc<FinanceWindow>(),
        ["sales"] = () => Svc<SalesWindow>(),
        ["clients"] = () => Svc<ClientsWindow>(),
        ["suppliers"] = () => new SuppliersWindow(),
        ["supplierreturns"] = () => new SupplierReturnsWindow(),
        ["debts"] = () => new DebtsWindow(),
        ["abc"] = () => Svc<AbcAnalysisWindow>(),
        // остальные разделы меню владельца, которые поднимаются без железа и сети (WebView-разделы CRM/WhatsApp/редактор сайта не берём)
        ["calculator"] = () => new CalculatorWindow(),
        ["barcodes"] = () => new BarcodePrintSectionWindow(), // 2026-11-11
        ["restock"] = () => Svc<RestockSuggestionsWindow>(),
        ["branches"] = () => new BranchesWindow(),
        ["rentals"] = () => new RentalsWindow(null, null),
        ["investments"] = () => new InvestmentsWindow(),
        ["losssales"] = () => new LossSalesWindow(),
        ["discountreport"] = () => new DiscountsReportWindow(),
        ["bonusanalytics"] = () => new BonusAnalyticsWindow(),
        ["sizesreport"] = () => new SizesReportWindow(),
        ["salary"] = () => new SalaryWindow(),
        ["funnel"] = () => new FunnelWindow(),
        ["mailing"] = () => new ClientMailingWindow(), // 2026-11-26
        ["telegrambot"] = () => new TelegramBotAnalyticsWindow(),
        ["profitcash"] = () => new ProfitCashReconcileWindow(),
        ["siteorders"] = () => new SiteOrdersWindow(),
        ["appshop"] = () => new AppShopWindow(),
        ["marketplace"] = () => new MarketplaceWindow().AsSection(),
        ["settings"] = () => Svc<PosSettingsWindow>(),
        ["kb"] = () => Svc<KnowledgeBaseWindow>(),
        ["logs"] = () => Svc<LogsAndErrorsWindow>(),
        ["analytics"] = () => Svc<FinanceWindow>().AsAnalyticsSection(),
    };

    public static IEnumerable<object[]> Names() => Sections.Keys.Select(k => new object[] { k });

    [AvaloniaTheory]
    [MemberData(nameof(Names))]
    public async Task ClosedSection_IsCollected(string name)
    {
        await TestHost.WarmAsync(); UiRobot.Reset(); // 2026-11-21: UiRobot.Opened (статический) держал окна прежних сценариев и ложно «утекал» в этом тесте в общем прогоне
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var weak = OpenAndClose(name, Sections[name], null);
        AssertCollected(weak, $"Раздел «{name}» остался в памяти после закрытия и сборок мусора — его кто-то держит (подписка на статическое событие, анимация, таймер, кэш).");
        CloseShell();
    }

    /// <summary>«Закупки» без связи: поставщики берутся из памяти кассы, и выбор поставщика подписывается на ServerOutageMonitor.Recovered (так было в живой проверке).</summary>
    [AvaloniaFact]
    public async Task ClosedPurchases_OfflineSuppliers_IsCollected()
    {
        await TestHost.WarmAsync(); UiRobot.Reset(); // 2026-11-21: UiRobot.Opened (статический) держал окна прежних сценариев и ложно «утекал» в этом тесте в общем прогоне
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        PurchaseReceivingService.RememberSuppliers([new SupplierInfo("s-leak-1", "Тестовый поставщик", "0555000111", "", "", "", "", "", "", "", null)]);
        UiFake.Server.Server.Reset(); // заглушки сняты: список поставщиков не придёт → «из памяти кассы»
        var weak = OpenAndClose("purchases", () => new PurchasesWindow(), null);
        AssertCollected(weak, "«Закупки» (поставщики из памяти кассы) остались в памяти после закрытия.");
        CloseShell();
        UiFake.Reset();
    }

    /// <summary>Страница «Приём товара» внутри «Закупок» (свои подписки на статические события настроек наценки) тоже не должна держать окно после закрытия раздела.</summary>
    [AvaloniaFact]
    public async Task ClosedPurchases_WithReceivePage_IsCollected()
    {
        await TestHost.WarmAsync(); UiRobot.Reset(); // 2026-11-21: UiRobot.Opened (статический) держал окна прежних сценариев и ложно «утекал» в этом тесте в общем прогоне
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var weak = OpenAndClose("purchases", () => new PurchasesWindow(), w => ((PurchasesWindow)w).OpenReceive(null));
        AssertCollected(weak, "«Закупки» с открытой страницей «Приём товара» остались в памяти после закрытия.");
        CloseShell();
    }

    /// <summary>Приём открыли и закрыли («← К закупкам»), потом закрыли раздел: подписка на ReceivingMarkupSettingsStore.Changed не должна пережить страницу приёма.</summary>
    [AvaloniaFact]
    public async Task ClosedPurchases_AfterReceivePageClosed_IsCollected()
    {
        await TestHost.WarmAsync(); UiRobot.Reset(); // 2026-11-21: UiRobot.Opened (статический) держал окна прежних сценариев и ложно «утекал» в этом тесте в общем прогоне
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var weak = OpenAndClose("purchases", () => new PurchasesWindow(), w =>
        {
            var p = (PurchasesWindow)w;
            p.OpenReceive(null);
            UiShot.Settle(2, 20);
            typeof(PurchasesWindow).GetMethod("CloseSub", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(p, null);
        });
        AssertCollected(weak, "«Закупки» после закрытия страницы «Приём товара» остались в памяти после закрытия раздела.");
        CloseShell();
    }

    /// <summary>2026-11-27 (живой проход 27.11, журнал владельца: «закрытые разделы всё ещё в памяти: «debts» 247 мин, «salesfinance» 230 мин»): в программе раздел не закрывают
    /// сразу — его прячут переходом на «Сводку»/другой раздел, а закрывает простой (CloseHiddenSection). Проверяем именно этот путь: показан → спрятан → закрыт по простою.</summary>
    [AvaloniaTheory]
    [InlineData("debts")]
    [InlineData("salesfinance")]
    public async Task HiddenThenIdleClosedSection_IsCollected(string key)
    {
        await TestHost.WarmAsync(); UiRobot.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var create = key == "debts" ? Sections["debts"] : Sections["sales+finance"];
        var weak = OpenHideAndIdleClose(key, create);
        AssertCollected(weak, $"Раздел «{key}», закрытый по простою после того, как его спрятали, остался в памяти.");
        CloseShell();
    }

    /// <summary>2026-11-27: в журнале владельца разделы открывались подряд каждые 9 с — шестой по счёту закрывался «давно не открывали», пока ещё грузил данные.
    /// Здесь сервер отвечает на все чтения через 2 с: раздел закрывают посреди загрузки; после ответов он обязан уйти из памяти.</summary>
    [AvaloniaTheory]
    [InlineData("debts")]
    [InlineData("salesfinance")]
    public async Task ClosedWhileLoading_IsCollected(string key)
    {
        await TestHost.WarmAsync(); UiRobot.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        UiFake.Server.Server.Given(WireMock.RequestBuilders.Request.Create().WithPath("/api/*").UsingGet())
            .AtPriority(100)
            .RespondWith(WireMock.ResponseBuilders.Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json")
                .WithBody("{\"count\":0,\"next\":null,\"previous\":null,\"results\":[]}").WithDelay(TimeSpan.FromSeconds(2)));
        try
        {
            var create = key == "debts" ? Sections["debts"] : Sections["sales+finance"];
            var weak = OpenAndClose(key, create, null);
            AssertCollected(weak, $"Раздел «{key}», закрытый посреди загрузки данных, остался в памяти.");
        }
        finally
        {
            CloseShell();
            UiFake.Reset();
        }
    }

    /// <summary>2026-11-28 (скорость и надёжность, утечка памяти владельца): прежние проверки открывали разделы на ПУСТЫХ ответах — строки, карточки и подписки в них
    /// не создавались. Здесь сервер отдаёт 60 продаж (часть — в долг, 8 клиентов): раздел строит строки, уточняет долги, рисует диаграммы; затем показан → спрятан → закрыт
    /// по простою и просто закрыт. Окно обязано уйти из памяти (красный тест называет цепочку удержания).</summary>
    [AvaloniaTheory]
    [InlineData("debts")]
    [InlineData("salesfinance")]
    [InlineData("sales")]
    [InlineData("clients")]
    public async Task ClosedWithLoadedRows_IsCollected(string key)
    {
        await TestHost.WarmAsync(); UiRobot.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var rows = Enumerable.Range(1, 60).Select(i =>
            "{\"id\":\"leak-s-" + i + "\",\"number\":" + (9000 + i) + ",\"status\":\"" + (i % 2 == 0 ? "debt" : "paid") + "\",\"return_status\":\"none\",\"total\":\"" + (100 + i) + ".00\","
            + "\"debt_remaining\":\"" + (i % 2 == 0 ? (100 + i) + ".00" : "0.00") + "\",\"payment_method\":\"" + (i % 2 == 0 ? "debt" : "cash") + "\",\"client\":\"leak-c-" + (i % 8) + "\","
            + "\"client_name\":\"Клиент " + (i % 8) + "\",\"created_at\":\"" + DateTimeOffset.Now.AddHours(-i).ToString("O") + "\",\"first_item_name\":\"Сахар\",\"user_display\":\"Айбек\"}").ToList();
        var clients = Enumerable.Range(0, 8).Select(i => "{\"id\":\"leak-c-" + i + "\",\"name\":\"Клиент " + i + "\",\"phone\":\"05550000" + i + "\",\"debt\":\"100.00\"}").ToList();
        UiFake.Server.Json("GET", "/api/main/pos/sales/", 200, "{\"count\":60,\"next\":null,\"previous\":null,\"results\":[" + string.Join(",", rows) + "]}");
        UiFake.Server.Json("GET", "/api/main/clients/", 200, "{\"count\":8,\"next\":null,\"previous\":null,\"results\":[" + string.Join(",", clients) + "]}");
        try
        {
            var create = key switch { "salesfinance" => Sections["sales+finance"], _ => Sections[key] };
            var weakHidden = OpenHideAndIdleClose(key, create);
            AssertCollected(weakHidden, $"Раздел «{key}» с загруженными строками, закрытый по простою, остался в памяти.");
            CloseShell();
            var weakClosed = OpenAndClose(key, create, null);
            AssertCollected(weakClosed, $"Раздел «{key}» с загруженными строками, закрытый сразу, остался в памяти.");
        }
        finally
        {
            CloseShell();
            UiFake.Reset();
        }
    }

    /// <summary>2026-12-20 (журнал клиента, касса 1.18.12: «закрытые разделы всё ещё в памяти: «warehouse»» 284 раза за две недели): прежняя проверка открывала «Склад» на пустом каталоге и сразу
    /// закрывала. Здесь — как работает владелец: каталог загружен, обход всех вкладок, «Начать ревизию», раздел спрятали и открыли заново (повторный показ окна), нажали «Обновить»,
    /// затем закрыли сразу или по простою. Закрытое окно обязано уйти из памяти (красный тест называет цепочку удержания).</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosedWarehouse_UsedLikeOwner_IsCollected(bool hiddenThenIdle)
    {
        await TestHost.WarmAsync(); UiRobot.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var oldProducts = CatalogCacheService.Products.ToList();
        var syncOverride = typeof(WarehouseWindow).GetProperty("RevisionSyncOverride", BindingFlags.NonPublic | BindingFlags.Static)!;
        try
        {
            var list = new List<NurMarketKassa.Models.Pos.CatalogProductTileVm>(300);
            for (var i = 0; i < 300; i++)
                list.Add(new NurMarketKassa.Models.Pos.CatalogProductTileVm("leak-w-" + i.ToString("D4"), $"Товар утечки № {i}", (100 + i % 900) + ",00 сом", false)
                {
                    Barcode = "46" + i.ToString("D11"), Unit = "шт", Quantity = i % 37, Category = "Категория " + (i % 10),
                });
            CatalogCacheService.SetProducts(list);
            syncOverride.SetValue(null, (Func<CancellationToken, Task<NurMarketKassa.Core.Contracts.CatalogSyncResult>>)(_ => Task.FromResult(new NurMarketKassa.Core.Contracts.CatalogSyncResult { Success = true })));
            var weak = OpenUseWarehouse(hiddenThenIdle);
            Assert.True(_warehouseScannerSubscriptions is 1, $"«Склад» после повторного показа подписан на сервис сканера {_warehouseScannerSubscriptions} раз(а), должен быть один раз (-1 — поле события не найдено).");
            AssertCollected(weak, hiddenThenIdle
                ? "«Склад» после работы (вкладки, ревизия, повторный показ), закрытый по простою, остался в памяти."
                : "«Склад» после работы (вкладки, ревизия, повторный показ), закрытый сразу, остался в памяти.");
        }
        finally
        {
            syncOverride.SetValue(null, null);
            RevisionDraftStore.Delete(); // черновик ревизии не должен остаться на диске (WarehouseToolsLockUiTests)
            CloseShell();
            CatalogCacheService.SetProducts(oldProducts);
            UiFake.Reset();
        }
    }

    private static int _warehouseScannerSubscriptions;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenUseWarehouse(bool hiddenThenIdle)
    {
        var shell = _shell = new OwnerShellWindow { Width = 1366, Height = 800 };
        shell.Show();
        UiShot.Settle(3, 30);
        Window? opened = null;
        var t = typeof(OwnerShellWindow);
        var open = t.GetMethod("OpenSection", BindingFlags.NonPublic | BindingFlags.Instance, null, [typeof(string), typeof(Func<Window>)], null)!;
        var show = t.GetMethods(BindingFlags.NonPublic | BindingFlags.Instance).Single(m => m.Name == "ShowSection" && m.GetParameters().Length == 1);
        open.Invoke(shell, ["warehouse", (Func<Window>)(() => opened = Sections["warehouse"]())]);
        UiShot.Settle(10, 40);
        var wh = (WarehouseWindow)opened!;
        void WalkTabs()
        {
            var tabs = UiDrive.Find<TabControl>(wh, "WarehouseTabs");
            foreach (var item in tabs.Items.OfType<TabItem>().Where(i => i.IsVisible).ToList())
            {
                tabs.SelectedItem = item;
                UiShot.Settle(6, 30);
            }
        }
        WalkTabs();
        // «Ревизия» → «Начать ревизию» (остатки берутся с этого компьютера)
        var tabsCtl = UiDrive.Find<TabControl>(wh, "WarehouseTabs");
        tabsCtl.SelectedItem = UiDrive.Find<TabItem>(wh, "RevisionTabItem");
        UiShot.Settle(6, 30);
        UiDrive.Click(wh, UiDrive.ButtonByText(wh, "Начать ревизию"));
        UiShot.Settle(12, 40);
        // спрятали раздел («Сводка») и открыли заново — окно показывается повторно (Loaded/Opened второй раз)
        show.Invoke(shell, [null]);
        UiShot.Settle(6, 30);
        open.Invoke(shell, ["warehouse", (Func<Window>)(() => throw new InvalidOperationException("раздел «Склад» должен был остаться открытым"))]);
        UiShot.Settle(8, 30);
        WalkTabs();
        // Loaded приходит при каждом повторном показе окна — подписка склада на общий сервис сканера всё равно одна (иначе после закрытия окно держит сам сервис)
        var wedge = TestHost.Services.GetRequiredService<NurMarketKassa.Interfaces.IBarcodeInputService>();
        var field = wedge.GetType().GetField("BarcodeScanned", BindingFlags.NonPublic | BindingFlags.Instance);
        _warehouseScannerSubscriptions = ((Delegate?)field?.GetValue(wedge))?.GetInvocationList().Count(d => d.Target is WarehouseWindow) ?? -1;
        tabsCtl.SelectedItem = UiDrive.Find<TabItem>(wh, "ProductsTabItem");
        UiShot.Settle(4, 30);
        UiDrive.Click(wh, UiDrive.Find<Button>(wh, "RefreshWarehouseButton"));
        UiShot.Settle(12, 40);
        // 2026-12-20: после клика указатель стоит над кнопкой — подсказка оболочки (ToolTipService) держит эту кнопку, а через неё закрытое окно; человек уводит мышь — делаем то же.
        Avalonia.Headless.HeadlessWindowExtensions.MouseMove(shell, new Avalonia.Point(2, 2));
        UiShot.Settle(4, 30);
        wh = null!;
        var weak = new WeakReference(opened);
        if (hiddenThenIdle)
        {
            show.Invoke(shell, [null]);
            UiShot.Settle(6, 30);
            var sections = (System.Collections.IList)t.GetField("_sections", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shell)!;
            var section = sections.Cast<object>().Single(s => (string)s.GetType().GetProperty("Key")!.GetValue(s)! == "warehouse");
            t.GetMethod("CloseHiddenSection", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(shell, [section, "простой (тест)"]);
            section = null;
        }
        else
            opened!.Close();
        opened = null;
        tabsCtl = null!;
        UiShot.Settle(3, 20);
        return weak;
    }

    /// <summary>2026-11-27: обход разделов подряд, как в журнале владельца 27.11 (07:37–07:42): «Продажи и финансы», «Долги клиентов», затем ещё семь разделов —
    /// оболочка сама закрывает спрятанные сверх пяти (TrimHiddenSections). Оба раздела после этого должны уйти из памяти.</summary>
    [AvaloniaFact]
    public async Task SectionsCrawl_TrimmedSalesFinanceAndDebts_AreCollected()
    {
        await TestHost.WarmAsync(); UiRobot.Reset();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var (salesFinance, debts) = Crawl();
        try
        {
            AssertCollected(salesFinance, "«Продажи и финансы», закрытые оболочкой при обходе разделов, остались в памяти.");
            AssertCollected(debts, "«Долги клиентов», закрытые оболочкой при обходе разделов, остались в памяти.");
        }
        finally
        {
            CloseShell();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference SalesFinance, WeakReference Debts) Crawl()
    {
        var shell = _shell = new OwnerShellWindow { Width = 1366, Height = 800 };
        shell.Show();
        UiShot.Settle(3, 30);
        var open = typeof(OwnerShellWindow).GetMethod("OpenSection", BindingFlags.NonPublic | BindingFlags.Instance, null, [typeof(string), typeof(Func<Window>)], null)!;
        WeakReference? sf = null, db = null;
        foreach (var key in new[] { "salesfinance", "debts", "abc", "investments", "losssales", "discountreport", "bonusanalytics", "funnel", "mailing", "calculator" })
        {
            var create = key switch { "salesfinance" => Sections["sales+finance"], _ => Sections[key] };
            Window? w = null;
            open.Invoke(shell, [key, (Func<Window>)(() => w = create())]);
            UiShot.Settle(6, 30);
            if (key == "salesfinance") sf = new WeakReference(w);
            if (key == "debts") db = new WeakReference(w);
            w = null;
        }
        UiShot.Settle(3, 20);
        return (sf!, db!);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenHideAndIdleClose(string key, Func<Window> create)
    {
        var shell = _shell = new OwnerShellWindow { Width = 1366, Height = 800 };
        shell.Show();
        UiShot.Settle(3, 30);
        Window? opened = null;
        var t = typeof(OwnerShellWindow);
        var open = t.GetMethod("OpenSection", BindingFlags.NonPublic | BindingFlags.Instance, null, [typeof(string), typeof(Func<Window>)], null)!;
        open.Invoke(shell, [key, (Func<Window>)(() => opened = create())]);
        UiShot.Settle(10, 40);
        // «Сводка» — раздел спрятан (как переход владельца в другое место)
        var show = t.GetMethods(BindingFlags.NonPublic | BindingFlags.Instance).Single(m => m.Name == "ShowSection" && m.GetParameters().Length == 1);
        show.Invoke(shell, [null]);
        UiShot.Settle(6, 30);
        var weak = new WeakReference(opened);
        // закрытие по простою — как TrimIdleHiddenSections → CloseHiddenSection
        var sections = (System.Collections.IList)t.GetField("_sections", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shell)!;
        var section = sections.Cast<object>().Single(s => (string)s.GetType().GetProperty("Key")!.GetValue(s)! == key);
        t.GetMethod("CloseHiddenSection", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(shell, [section, "простой (тест)"]);
        opened = null;
        section = null;
        UiShot.Settle(3, 20);
        return weak;
    }

    private static OwnerShellWindow? _shell;

    private static void CloseShell()
    {
        _shell?.Close();
        _shell = null;
        UiShot.Settle(2, 20);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenAndClose(string key, Func<Window> create, Action<Window>? afterShow)
    {
        var shell = _shell = new OwnerShellWindow();
        shell.Show();
        UiShot.Settle(3, 30);
        Window? opened = null;
        var open = typeof(OwnerShellWindow).GetMethod("OpenSection", BindingFlags.NonPublic | BindingFlags.Instance, null, [typeof(string), typeof(Func<Window>)], null)!;
        open.Invoke(shell, [key, (Func<Window>)(() => opened = create())]);
        UiShot.Settle(8, 30);
        afterShow?.Invoke(opened!);
        UiShot.Settle(3, 30);
        var weak = new WeakReference(opened);
        // Закрытие — как CloseHiddenSection оболочки: просто Window.Close(); всё остальное (Closed оболочки, ClosedWindowCleanup) должно отработать само.
        opened!.Close();
        opened = null;
        UiShot.Settle(3, 20);
        return weak;
    }

    /// <summary>Красный тест называет виновника: цепочка удержания от статического поля (HeapPath).</summary>
    private static void AssertCollected(WeakReference weak, string message)
    {
        if (Collected(weak))
            return;
        var target = weak.Target;
        Assert.Fail(message + Environment.NewLine + (target is null ? "(объект собрался во время поиска)" : HeapPath.Find(target)));
    }

    private static bool Collected(WeakReference weak)
    {
        // Утечки видны сразу; фоновые запросы закрытого окна (заглушка отвечает «нет связи») за несколько секунд заканчиваются.
        for (var i = 0; i < 40; i++)
        {
            UiShot.Settle(2, 50);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            if (!weak.IsAlive)
                return true;
        }

        return false;
    }
}
