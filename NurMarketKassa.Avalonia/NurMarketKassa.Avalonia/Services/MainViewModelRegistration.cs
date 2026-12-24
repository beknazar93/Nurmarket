using System.Globalization;
using Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.Configuration;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>
/// Этот файл собирает и регистрирует ViewModel главного окна кассира,
/// связывая каталог, корзину, панель инструментов и обработчики действий UI.
/// </summary>
internal static class MainViewModelRegistration
{
    /// <summary>2026-11-02 (аудит №2, Д3-01): действие меню откладывается на следующий проход цикла диспетчера. Нажатие через UIA
    /// (экранный диктор, касание, автоматизация) — IInvokeProvider.Invoke: он ждёт возврата обработчика, а окно «Возврат», «Скидка»,
    /// «Касса»… открывается вложенным циклом и не возвращает управление, пока открыто — диктор «замолкал». Через Post обработчик
    /// возвращается сразу. Ошибка в действии — в журнал, как и раньше она не должна ронять программу.</summary>
    private static Action Defer(Action action) => () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Пункт меню: действие не выполнено: {ex}", "ERROR");
        }
    });

    public static void AddMainWindowViewModels(IServiceCollection services)
    {
        services.AddSingleton<MainWindowHostBridge>();
        services.AddTransient<MainStatusViewModel>();

        services.AddTransient<MainWindowViewModel>(sp =>
        {
            var bridge = sp.GetRequiredService<MainWindowHostBridge>();
            var session = sp.GetRequiredService<IAppSession>();
            var status = sp.GetRequiredService<MainStatusViewModel>();

            CatalogPanelViewModel catalog = null!;
            BasketPanelViewModel basket = null!;
            basket = new BasketPanelViewModel(
                sp.GetRequiredService<ICartService>(),
                sp.GetRequiredService<IUserPrompts>(),
                sp.GetRequiredService<IPosCheckoutService>(),
                sp.GetRequiredService<IDeferredCartService>(),
                sp.GetRequiredService<ICustomerDisplayService>(),
                sp.GetRequiredService<IWindowService>(),
                sp.GetRequiredService<IDialogService>(),
                sp.GetRequiredService<IDispatcher>(),
                LookupCatalogProduct,
                // 2026-10-20: в пакете перестройки строк (LookupBatch) лимит одного товара считается один раз.
                (productId, salePackageId) => LookupBatch.Memo($"max-cart-qty|{productId}|{salePackageId}",
                    () => GetMaximumCartQuantity(productId, salePackageId, basket)),
                sp.GetService<IPosCheckoutUiFlow>(),
                (product, lineNameOverride) => bridge.AddProductFromCatalog?.Invoke(product, lineNameOverride) ?? Task.CompletedTask,
                () => bridge.OpenDeferredCarts?.Invoke() ?? Task.CompletedTask,
                () => bridge.ApplyOrderDiscount?.Invoke() ?? Task.CompletedTask,
                line => bridge.ReweighCartLine?.Invoke(line) ?? Task.CompletedTask,
                line => bridge.ApplyLineDiscount?.Invoke(line) ?? Task.CompletedTask,
                sp.GetRequiredService<IPermissionService>(),
                sp.GetService<IClientsApiService>(),
                () => bridge.Window?.NavigatePayDebt(),
                (product, weightKg) => bridge.Window?.AddWeighedProductWithKnownWeightAsync(product, weightKg) ?? Task.CompletedTask,
                // После оплаты — перечитать каталог из SQLite без сети (2026-09-07, см. RepublishFromLocalAsync):
                // раньше здесь была полная синхронизация с сервером после КАЖДОЙ продажи.
                onCheckoutSuccess: () => _ = catalog.RepublishFromLocalAsync(),
                addCustomItem: () => bridge.AddCustomItem?.Invoke() ?? Task.CompletedTask,
                onBarcodeNotFound: barcode => bridge.OfferAddUnknownProduct?.Invoke(barcode) ?? Task.CompletedTask,
                replenishStock: (productId, needed, isWeight) =>
                    bridge.ReplenishStockForProduct?.Invoke(productId, needed, isWeight)
                        ?? Task.FromResult(false));
            bridge.GetOtherOpenReceiptQuantity = basket.GetQuantityInOtherOpenReceipts;

            catalog = new CatalogPanelViewModel(
                sp.GetRequiredService<ICatalogCacheService>(),
                sp.GetRequiredService<IDispatcher>(),
                sp.GetRequiredService<IConnectivityService>(),
                product => bridge.TryAddProduct(product),
                sp.GetService<ICatalogApiService>(),
                sp.GetService<MySqlAuditService>(),
                sp.GetService<IUserPrompts>(),
                sp.GetService<IAutonomousAuthService>());

            MainWindowViewModel? main = null;

            var toolbar = new MainToolbarViewModel(
                session,
                status,
                toggleSideMenu: () => main?.ToggleSideMenu(),
                checkCustomerDisplay: () => bridge.Window?.CheckCustomerDisplay(),
                toggleTheme: () => bridge.Window?.ToggleTheme(),
                toggleKeyboard: () => bridge.Window?.ToggleKeyboard(),
                openShiftHandler: () => bridge.Window?.OpenShiftAsync() ?? Task.CompletedTask,
                closeShiftHandler: () => bridge.Window?.CloseShiftAsync() ?? Task.CompletedTask,
                openUpdate: () => bridge.Window?.NavigateSettingsUpdates());

            var sideMenu = new SideMenuViewModel(
                session,
                closeMenu: () => main?.CloseSideMenu(),
                navigateWarehouse: Defer(() => bridge.Window?.NavigateWarehouse()),
                navigateStaffTimesheet: Defer(() => bridge.Window?.NavigateStaffTimesheet()),
                navigateReturn: Defer(() => bridge.Window?.NavigateReturn()),
                navigateDeferredReceipts: Defer(() => bridge.Window?.NavigateDeferredReceipts()),
                navigateFinance: Defer(() => bridge.Window?.NavigateFinance()),
                navigateSales: Defer(() => bridge.Window?.NavigateSales()),
                navigateClients: Defer(() => bridge.Window?.NavigateClients()),
                navigateAbc: Defer(() => bridge.Window?.NavigateAbc()),
                navigatePayDebt: Defer(() => bridge.Window?.NavigatePayDebt()),
                navigateSettings: Defer(() => bridge.Window?.NavigateSettings()),
                navigateMarketplace: Defer(() => bridge.Window?.NavigateMarketplace()),
                navigateCrm: Defer(() => bridge.Window?.NavigateCrm()),
                navigateErrorLogs: Defer(() => bridge.Window?.NavigateErrorLogs()),
                navigateRemoteSupport: Defer(() => bridge.Window?.NavigateRemoteSupport()),
                navigateKnowledgeBase: Defer(() => bridge.Window?.NavigateKnowledgeBase()),
                navigateRestock: Defer(() => bridge.Window?.NavigateRestock()),
                switchCashier: () => bridge.Window?.SwitchCashierAsync() ?? Task.CompletedTask,
                logout: () => bridge.Window?.LogoutAsync() ?? Task.CompletedTask,
                exitApplication: () => bridge.Window?.ExitApplication(),
                permissions: sp.GetService<IPermissionService>(),
                navigateSalary: Defer(() => bridge.Window?.NavigateSalary()),
                openCashOperation: () => bridge.Window?.OpenCashOperationDialogAsync() ?? Task.CompletedTask,
                navigateReceiptHistory: Defer(() => bridge.Window?.NavigateReceiptHistory()),
                // 2026-10-22 (закупки как в вебе): пункт «Закупки» меню ☰ (MainWindow.Purchases.cs).
                navigatePurchases: Defer(() => bridge.Window?.NavigatePurchases()),
                // 2026-11-06: пункт «Неотправленное» меню ☰ (OutboxWindow).
                navigateOutbox: Defer(() => bridge.Window?.NavigateOutbox()));

            main = new MainWindowViewModel(
                toolbar, catalog, basket, sideMenu, session,
                sp.GetService<IUpdateCheckService>(),
                sp.GetService<AppSettings>(),
                sp.GetService<AutoUpdateCoordinator>());
            return main;
        });
    }

    // 2026-10-21: тот же точный поиск, что теперь у всех окон склада (ProductCodeLookup) — один код на кассу и склад
    // (склад не находил товар по скану). Поведение кассы прежнее: штрихкод в базе кассы, затем id.
    private static CatalogProductTileVm? LookupCatalogProduct(string code) => ProductCodeLookup.FindExact(code);

    /// <summary>Максимум для строки чека В ЕЁ СОБСТВЕННЫХ единицах. Остаток каталога хранится в
    /// единицах товара (пачках), а строка поштучной продажи из пачки считается в штуках — поэтому
    /// при <paramref name="salePackageId"/> остаток переводится в штуки. Без этого 3 пачки по 12
    /// давали лимит «3» для строки в штуках: кассир вводил 10 шт, и количество молча обрезалось
    /// до 3 — покупателю пробивали 3 штуки вместо 10.</summary>
    private static double? GetMaximumCartQuantity(string productId, string? salePackageId, BasketPanelViewModel basket)
    {
        var product = LocalProductRepository.Instance.TryGetTileBySku(productId)
            ?? CatalogCacheService.Products.FirstOrDefault(item =>
                string.Equals(item.Id, productId, StringComparison.OrdinalIgnoreCase));
        // Услуге остаток не нужен — «+» в строке чека не упирается в ноль на складе.
        // 2026-11-21: «Продавать товар без остатка (в минус)» включено — у строки чека лимита по остатку нет («+» и ручной ввод не упираются в склад).
        if (product is null || product.IsService)
            return null;
        if (NegativeStockPolicy.Enabled)
            return null;

        var reserved = StockAvailabilityService.CalculateReservedQuantity(productId)
            + basket.GetQuantityInOtherOpenReceipts(productId);
        var availableInStockUnits = Math.Max(0, product.Quantity - reserved);

        // 2026-11-13 (ответ Умара, строймаркет): строка в упаковке (sale_unit:…) считается в упаковках, остаток — в базовых единицах: предел = остаток ÷ множитель.
        if (!string.IsNullOrWhiteSpace(salePackageId) && salePackageId.StartsWith(ProductSaleUnits.LinePrefix, StringComparison.Ordinal)
            && ProductSaleUnits.Find(productId, salePackageId[ProductSaleUnits.LinePrefix.Length..]) is { Factor: > 0m } saleUnit)
            return Math.Floor(availableInStockUnits / (double)saleUnit.Factor + 1e-9);

        if (!string.IsNullOrWhiteSpace(salePackageId)
            && product.PieceOption is { } piece
            && string.Equals(piece.Id, salePackageId, StringComparison.OrdinalIgnoreCase)
            && piece.QuantityInPackage > 0)
        {
            // 2026-12-22 (приёмка Fable Н-17): тот же допуск полштуки, что при добавлении (NegativeStockPolicy.HasStock): осталось 0,332 пачки по 6 = 1,992 шт — «+» до 2 шт без «пополнить склад».
            return NegativeStockPolicy.LimitWithTolerance(availableInStockUnits * piece.QuantityInPackage,
                NegativeStockPolicy.Tolerance(piece) * piece.QuantityInPackage);
        }

        // 2026-12-22 (Н-17): строка пачек товара «поштучно из упаковки» — тот же допуск в пачках (0,5 / штук в пачке); обычный товар — 1e-6, как было.
        return NegativeStockPolicy.LimitWithTolerance(availableInStockUnits, NegativeStockPolicy.Tolerance(product.PieceOption));
    }
}
