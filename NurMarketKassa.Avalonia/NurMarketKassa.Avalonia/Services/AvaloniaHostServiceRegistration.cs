using System.Text;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.Configuration;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.AvaloniaHost.ViewModels;

namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>
/// Этот файл регистрирует в DI Avalonia-хоста инфраструктурные сервисы:
/// SQLite, REST API клиенты сайта, каталог, корзину, смену и вспомогательные зависимости кассы.
/// </summary>
internal static class AvaloniaHostServiceRegistration
{
    /// <summary>2026-10-05: своя проверка обновлений платформы (Android — APK с GitHub, AndroidApkUpdateService)
    /// вместо Velopack Windows-кассы. Ставится до регистрации служб (AndroidBootstrap.BeforeAvalonia).</summary>
    public static Func<IAppUpdateService>? PlatformAppUpdateService { get; set; }

    public static void AddAuthInfrastructure(IServiceCollection services)
    {
        var settings = AppSettings.Load();
        UserPreferences.LoadFromDiskAndMergeDefaults(settings);
        // 2026-10-05: платформенные доводки настроек — только после чтения файла (Android: встроенный принтер POS).
        UserPreferences.AfterLoadedFromDisk?.Invoke();
        AntiFraudSettingsStore.SeedForFreshInstall(freshInstall: !UserPreferences.SettingsFileExistedAtLoad, settingsUnread: UserPreferences.SettingsReadFailedAtLoad); // 2026-12-18 (решение владельца): новая установка — контроль включён с мягкими порогами; обновление настройки не трогает
        // 2026-12-13 (аудит 13.12, С-1…С-3): снимок «что было включено до схемы «Старт»» — один раз, пока в настройках только то, что клиент включил до обновления.
        StartSchemeGrandfather.Capture(freshInstall: !UserPreferences.SettingsFileExistedAtLoad, settingsUnread: UserPreferences.SettingsReadFailedAtLoad); // 2026-12-13: настройки не прочитаны — снимок не берём

        services.AddSingleton(settings);
        services.AddSingleton<IUpdateCheckService, UpdateCheckService>();
        if (PlatformAppUpdateService is { } platformUpdates)
            services.AddSingleton(_ => platformUpdates());
        else
            services.AddSingleton<IAppUpdateService, VelopackUpdateService>();
        services.AddSingleton<AutoUpdateCoordinator>(); // 2026-12-16: автообновление (фоновая закачка, установка при выходе / после смены)
        services.AddSingleton(_ => DatabaseService.Instance);
        services.AddSingleton<ILocalAccountsStore, LocalAccountsManager>();
        services.AddSingleton<IConnectivityService, ConnectivityService>();
        services.AddSingleton<IOfflineLoginSupport, OfflineLoginSupport>();
        services.AddSingleton<NurMarketApiClient>();
        services.AddSingleton<IAuthApiService, AuthApiService>();
        services.AddSingleton<IPermissionService, PermissionService>(sp =>
        {
            var service = new PermissionService(
                sp.GetRequiredService<IAuthApiService>(),
                sp.GetRequiredService<IAutonomousAuthService>());

            // Потолок скидки должен действовать во всех местах ввода одинаково, а сервис прав
            // доступен не везде (проект ViewModels его не видит). Крючок ставим один раз здесь,
            // когда сервис уже собран, — см. MaxDiscountGate.AppliesNow.
            MaxDiscountGate.IsExempt = () => service.HasPermission(PosPermissions.ViewSettings);
            return service;
        });
        services.AddSingleton<IAuthSessionManager, SecureStorageService>();
        services.AddSingleton<IOnlineOfflineAuthenticationService, OnlineOfflineAuthenticationService>();
        services.AddSingleton<IAutonomousAuthService, AutonomousAuthService>();
        services.AddSingleton<AuthService>();
        services.AddSingleton<IAuthService, PosAuthService>();
    }

    public static void AddPosInfrastructure(IServiceCollection services)
    {
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblies(
            typeof(IPosSessionService).Assembly,
            typeof(PosCheckoutService).Assembly));

        services.AddSingleton<ICatalogApiService, CatalogApiService>();
        services.AddSingleton<ISalesApiService, SalesApiService>();
        services.AddSingleton<IClientsApiService, ClientsApiService>();
        // 2026-09-28: новые адреса NurCRM — должники, погашение долга одной суммой, telegram_chat_id,
        // малый остаток, вид магазина (docs/BACKEND_API.md, BE-03/04/05/12/18).
        services.AddSingleton<ClientDebtsApiService>();
        // 2026-09-29: заказы и настройки витрины (сайта) для программы владельца.
        services.AddSingleton<ShowcaseApiService>();
        services.AddSingleton<ShowcaseExtrasApiService>(); // 2026-11-08: отзывы и коллекции витрины (п.37, п.39)
        // 2026-10-01, ТЗ часть 5: бот и ИИ на сервере NurCRM.
        services.AddSingleton<ServerTelegramBotApi>();
        services.AddSingleton<ClientMessagingApi>(); // 2026-11-08: согласия клиента, каналы, тихие часы, журнал сообщений бота (п. 31, 35)
        services.AddSingleton<ConnectionSpeedTest>(); // 2026-11-08: замер скорости связи (п. 34)
        services.AddSingleton<TariffApi>(); // 2026-11-08: тариф «Своё» — каталог, расчёт, заявка (п. 32)
        services.AddSingleton<NurMarketKassa.Services.Billing.BillingApi>(); // 2026-11-19: оплата подписки через ELQR (окно «Подписка»)
        // 2026-10-02: прокат (аренда) для одежды и услуг — документ ведёт сервер NurCRM.
        services.AddSingleton<RentalsApi>();
        // 2026-10-05, ТЗ часть 7: журнал допродажи и итоги по всем кассам на сервере.
        services.AddSingleton<RecommendationsApi>();
        services.AddSingleton<IShiftApiService, ShiftApiService>();
        services.AddSingleton<IInventoryApiService, InventoryApiService>();
        services.AddSingleton<ICatalogCacheService, AvaloniaCatalogCacheService>();
        services.AddSingleton<ICartService, CartService>();
        services.AddSingleton<IShiftStateService, ShiftStateService>();
        services.AddSingleton<Core.Contracts.IOfflinePosStateStore, OfflinePosStateStoreAdapter>();
        services.AddSingleton<ICashShiftService, CashShiftService>();
        services.AddSingleton<IPosCheckoutService, PosCheckoutService>();
        services.AddSingleton<IDeferredCartService, DeferredCartService>();
        services.AddSingleton<IMySqlConnectionSettings, AvaloniaMySqlConnectionSettings>();
        services.AddSingleton<IStockAuditWriter, AvaloniaStockAuditWriter>();
        services.AddSingleton<IStockService, StockService>();
        services.AddSingleton<ILocalStockLedger, LocalStockLedger>();
        services.AddSingleton<IServerStockGateway, AvaloniaServerStockGateway>();
        services.AddSingleton<AvaloniaLocalStockAdapter>();
        services.AddSingleton<ILocalStockProvider>(sp => sp.GetRequiredService<AvaloniaLocalStockAdapter>());
        services.AddSingleton<IStockCatalogUpdater>(sp => sp.GetRequiredService<AvaloniaLocalStockAdapter>());
        services.AddSingleton<ISyncConflictResolver, SyncConflictResolver>();
        services.AddSingleton<SyncService>();
        services.AddSingleton<CustomerDisplayStateService>();
        services.AddSingleton<CustomerDisplayViewModel>();
        services.AddSingleton<AvaloniaCustomerDisplayService>();
        services.AddSingleton<ICustomerDisplayService>(sp => sp.GetRequiredService<AvaloniaCustomerDisplayService>());

        // Prefer AppSettings already registered by AddAuthInfrastructure.
        AppSettings settings = AppSettings.Load();
        foreach (var descriptor in services)
        {
            if (descriptor.ServiceType == typeof(AppSettings)
                && descriptor.ImplementationInstance is AppSettings registered)
            {
                settings = registered;
                break;
            }
        }

        if (HardwareModeHelper.UsePhysicalScale())
            services.AddSingleton<IWeightScaleService, ComWeightScaleService>();
        else if (HardwareModeHelper.UseDemoHardware(settings))
            services.AddSingleton<IWeightScaleService, VirtualWeightScaleService>();
        else
            services.AddSingleton<IWeightScaleService, ComWeightScaleService>();

        if (HardwareModeHelper.UsePhysicalPrinter())
            services.AddSingleton<IReceiptPrinterService, LptReceiptPrinterService>();
        else if (HardwareModeHelper.UseDemoHardware(settings))
            services.AddSingleton<IReceiptPrinterService, VirtualReceiptPrinterService>();
        else
            services.AddSingleton<IReceiptPrinterService, LptReceiptPrinterService>();

        services.AddSingleton<MySqlSettings>(sp => sp.GetRequiredService<AppSettings>().MySql);
        services.AddSingleton<MySqlAuditService>(sp =>
        {
            var audit = new MySqlAuditService(sp.GetRequiredService<MySqlSettings>());
            try
            {
                audit.Initialize();
            }
            catch (Exception ex)
            {
                PosLogger.Log($"MySql audit init skipped: {ex}", "AUDIT");
            }

            return audit;
        });

        services.AddSingleton<IUserPrompts, AvaloniaUserPrompts>();
        services.AddSingleton<IBarcodeInputService, AvaloniaKeyboardWedgeBarcodeService>();
        services.AddSingleton<IPosCheckoutUiFlow, AvaloniaPosCheckoutUiFlow>();
        services.AddSingleton<IWeightInputPrompt, AvaloniaWeightInputPrompt>();
        services.AddSingleton<IShiftOpenCoordinator, AvaloniaShiftOpenCoordinator>();
        services.AddSingleton<ScaleWeightProvider>();
        services.AddSingleton<IScaleWeightProvider>(sp => sp.GetRequiredService<ScaleWeightProvider>());
        // 2026-10-27: голосовое управление кассой убрано (есть ИИ-ассистент) — сервисы голоса больше не регистрируются.
    }

    public static void InitializeAuthInfrastructure(IServiceProvider services)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try
        {
            var database = services.GetRequiredService<DatabaseService>();
            database.EnsureSchema();
            database.PurgeLegacySavedPasswords();
            OfflineAuthSessionStore.Clear();
            UserPreferences.Instance.LastLoginEmail = "";
            UserPreferences.Instance.LastLoginPassword = "";
            UserPreferences.Instance.SaveToDisk();
            var localAccounts = services.GetRequiredService<ILocalAccountsStore>();
            localAccounts.EnsureSchema();
            localAccounts.PurgeLegacyCredentials();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Auth schema init skipped (offline): {ex}", "AUTH");
        }
    }

    public static void InitializePosInfrastructure(IServiceProvider services)
    {
        // 2026-10-27: встроенный справочник готовых наименований — источник для GlobalProductCatalog (сама копия создаётся при первом поиске).
        GlobalProductsAsset.Register();

        try
        {
            services.GetRequiredService<IStockService>().Initialize();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"STOCK init failed: {ex}", "STOCK");
        }

        try
        {
            LocalProductRepository.Instance.EnsureSchema();
            _ = LocalProductRepository.Instance.WarmUpCacheAsync();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CATALOG warm-up failed: {ex}", "CATALOG");
        }

        // Весы, дисплей цены и принтер держит касса; программе владельца (AppMode) они не нужны.
        if (NurMarketKassa.Services.AppMode.IsOwner)
            return;

        try
        {
            services.GetRequiredService<IWeightScaleService>().Start();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"SCALE startup failed: {ex.Message}", "SCALE");
        }

        try
        {
            PoleDisplayService.Instance.Start();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"POLE_DISPLAY startup failed: {ex.Message}", "POLE_DISPLAY");
        }

        try
        {
            PrinterKeepAliveService.Instance.Start();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"PRINTER keep-alive startup failed: {ex.Message}", "PRINTER");
        }
    }
}
