using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Configuration;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels;
using NurMarketKassa.ViewModels.Main;
using NurMarketKassa.ViewModels.Settings;

namespace NurMarketKassa.AvaloniaHost;

public partial class App : Application
{
    public static IHost? AppHost { get; private set; }

    // Отменяется в desktop.Exit ДО того, как хост будет уничтожен — без этого автовход
    // (медленная/зависшая сеть) продолжает выполняться после DisposeApplicationHost() и
    // падает с ObjectDisposedException на уже освобождённых сервисах/DI-контейнере.
    private static readonly CancellationTokenSource ShutdownCts = new();

    // Bridge for ported services/views (same pattern as WPF App.*).
    public static ICatalogApiService CatalogApi { get; private set; } = null!;
    public static ISalesApiService SalesApi { get; private set; } = null!;
    public static IShiftApiService ShiftApi { get; private set; } = null!;
    public static IAuthApiService AuthApi { get; private set; } = null!;
    public static MySqlAuditService AuditDb { get; private set; } = null!;
    public static string? PosCashboxId { get; set; }
    public static bool ExitWithoutLoginRedirect { get; set; }
    public static bool IsOfflineBootstrap { get; set; }
    public static string? OfflineBootstrapMessage { get; set; }

    public static string? CurrentUserId
    {
        get => TryGetSession()?.CurrentUserId;
        set
        {
            var session = TryGetSession();
            if (session != null) session.CurrentUserId = value;
        }
    }

    public static string? CurrentUserDisplayName
    {
        get => TryGetSession()?.CurrentUserDisplayName;
        set
        {
            var session = TryGetSession();
            if (session != null) session.CurrentUserDisplayName = value;
        }
    }

    public static T GetRequiredService<T>() where T : notnull =>
        AppHost!.Services.GetRequiredService<T>();

    public static void ApplyTheme(bool dark)
    {
        if (Current is not App app)
            return;

        app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        AccentThemeService.Apply(UserPreferences.Instance.AccentTheme, dark);

        // Экран покупателя следует за темой кассы, когда в Настройки → Монитор выбрана
        // "Системная" (2026-09-07) — тот же ApplySettings-путь, что уже используется для
        // синхронизации акцентного цвета (см. SyncCustomerDisplayAccent) ниже.
        GetRequiredService<AvaloniaCustomerDisplayService>().ApplySettings(UserPreferences.Instance.CustomerDisplay);
    }

    /// <summary>Меняет только акцентный цвет (кнопки/вкладки/цены/фокус во всей программе),
    /// не трогая светлый/тёмный режим. См. AccentThemeService.</summary>
    public static void ApplyAccentTheme(string themeId)
    {
        UserPreferences.Instance.AccentTheme = themeId;
        SyncCustomerDisplayAccent(themeId);
        UserPreferences.Instance.SaveToDisk();
        AccentThemeService.Apply(themeId, UserPreferences.Instance.DarkTheme);
        // Цвета «как тема кассы» у экрана покупателя (2026-09-28): фон, панели и текст — не только
        // акцент, поэтому перекрашиваем его при любой смене темы, а не только при смене акцента.
        GetRequiredService<AvaloniaCustomerDisplayService>().RefreshStyle();

        // "Жидкое стекло" включает имитацию живого блюра на кассе автоматически (без ручной
        // настройки обоев в Кастомизации) — остальные темы её выключают, если фото не выбрано.
        GetRequiredService<MainWindowHostBridge>().Window?.RefreshBackgroundWallpaper();
    }

    /// <summary>Переключает раскладку главного экрана кассы (2026-09-06) — "standard" (текущая,
    /// каталог+корзина рядом) или "onec" (альтернативная, в стиле 1С "Рабочее место кассира":
    /// крупные плитки, чек фиксированной колонкой справа, numpad для количества). Применяется
    /// мгновенно на уже открытой кассе — тот же трёхшаговый идиом, что и ApplyAccentTheme.</summary>
    public static void ApplyMainLayoutMode(string mode)
    {
        UserPreferences.Instance.MainLayoutMode = mode;
        if (UserPreferences.Instance.SimpleKassa is { Enabled: true } simple)
            simple.Enabled = false; // 2026-12-04: выбрали вид кассы — «Простая касса» выключается, иначе выбор не был бы виден
        UserPreferences.Instance.SaveToDisk();
        GetRequiredService<MainWindowHostBridge>().Window?.RefreshLayoutMode();
        // 2026-09-28, «при смене вида кассы меняй и 2 экран покупателя тоже»: открытый экран
        // покупателя с видом «как у кассы» перестраивается сразу, без перезапуска.
        GetRequiredService<AvaloniaCustomerDisplayService>().RefreshStyle();
    }

    /// <summary>Экран покупателя (2-й экран) подхватывает акцентный цвет выбранной темы кассы —
    /// при каждой смене темы, не только при первом запуске. Если окно экрана покупателя сейчас
    /// открыто, оно обновляется вживую через AvaloniaCustomerDisplayService.ApplySettings, а не
    /// только при следующем открытии.</summary>
    private static void SyncCustomerDisplayAccent(string themeId)
    {
        var swatchHex = AccentThemeService.GetAccentHex(themeId);
        if (swatchHex is null)
            return;

        var display = UserPreferences.Instance.CustomerDisplay;
        // 2026-10-20, аудит программы владельца: «Лесная» → «Классическая» меняла CustomerDisplay.AccentColor #FACC15 → #F7D617
        // (акцент классической темы ≠ цвету по умолчанию экрана), исходный цвет не возвращался. С 2026-09-28 у экрана
        // покупателя выбор UseThemeColors: true — цвета и так берутся из темы (RefreshStyle), false — свои цвета владельца,
        // их тема трогать не должна. Перезаписываем акцент только у старых настроек без этого выбора (null).
        if (display.UseThemeColors is not null)
            return;
        if (string.Equals(display.AccentColor, swatchHex, StringComparison.OrdinalIgnoreCase))
            return;

        display.AccentColor = swatchHex;
        GetRequiredService<AvaloniaCustomerDisplayService>().ApplySettings(display);
    }

    private static ResourceDictionary LoadThemeDictionary(string source) =>
        AvaloniaXamlLoader.Load(new Uri(source, UriKind.Absolute)) as ResourceDictionary
        ?? throw new InvalidOperationException($"Failed to load theme: {source}");

    public override void Initialize()
    {
        // 2026-12-10 (скорость запуска Android, цель окно кассира ≤ 8 с): хост служб (4,6 с на эмуляторе) собирается в фоне сразу, пока грузится разметка приложения и рисуется заставка,
        // а не после заставки — раньше он стоял в цепочке запуска целиком. Не получилось — соберётся на потоке интерфейса, как раньше.
        PrebuildHostEarly();
        AvaloniaXamlLoader.Load(this);
        NurMarketKassa.Services.StartupMark.Step("App.Initialize: разметка приложения загружена");
    }

    /// <summary>2026-12-10: Android — начать сборку хоста служб в фоне (повторный вызов ничего не делает). Вызывается из App.Initialize (после настройки Avalonia; из MainActivity.OnCreate, до неё, программа зависала).</summary>
    public static void PrebuildHostEarly()
    {
        if (OperatingSystem.IsAndroid() && _androidHostTask is null)
        {
            _androidHostTask = Task.Run(BuildHost);
        }
    }

    /// <summary>2026-10-04, Android-касса: заменить время жизни приложения (AndroidBootstrap.InstallLifetime).
    /// Только здесь — до base.RegisterServices: после неё Avalonia запрещает менять ApplicationLifetime
    /// (живое падение на телефоне). В Windows и Linux не задано.</summary>
    public static Action<Application>? BeforeRegisterServices { get; set; }

    public override void RegisterServices()
    {
        BeforeRegisterServices?.Invoke(this);
        base.RegisterServices();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // 2026-12-10 (владелец: «на Android касса очень лагает»; замер на эмуляторе-планшете): всё ниже шло внутри Activity.OnCreate одним
        // куском ~16 с (сборка хоста 4,6 с, службы, заставка) — Android не показывал ни одного кадра («Displayed +32 s», «Skipped 1387 frames»,
        // ANR при касании). Теперь на Android сначала показывается заставка, хост собирается в фоновом потоке после первых кадров,
        // остальное — как раньше, на потоке интерфейса (второй вызов этого метода). Windows и Linux не меняются.
        if (OperatingSystem.IsAndroid() && _androidEarlySplash is null && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime androidDesktop)
        {
            _androidEarlySplash = new SplashWindow();
            androidDesktop.MainWindow = _androidEarlySplash;
            _androidEarlySplash.Show();
            NurMarketKassa.Services.StartupMark.Step("заставка создана и показана");
            _ = ContinueAndroidStartupAsync();
            return;
        }
        NurMarketKassa.Services.StartupMark.Step("OnFramework: основной проход"); // 2026-12-10: замер старта по шагам
        NurMarketKassa.AvaloniaHost.Services.LowPerformanceLive.Attach(); // 2026-11-21: режим слабого устройства — на лету, без перезапуска (и в кассе, и в программе владельца)
        // 2026-10-23: закрытое окно с бегущей полосой загрузки оставалось в памяти (утечка владельца, круг 5) — см. WindowLeakGuard.
        NurMarketKassa.AvaloniaHost.Services.WindowLeakGuard.Install();
        // 2026-11-27 (вечер): строка QR-бейджа кассира со сканера не попадает ни в одно поле ни в одном окне (CashierBadgeInputGuard).
        NurMarketKassa.AvaloniaHost.Services.CashierBadgeInputGuard.EnsureRegistered();
        // 2026-10-27 (приёмка 1.17.63, Д-10): имена для диктора (ячейки таблиц, кнопки прокрутки, поля без имени) — и в кассе, не только в программе владельца.
        NurMarketKassa.AvaloniaHost.Views.AutomationNaming.Install();
#if !NURPORTABLE
        // 2026-12-12 (владелец: «веб- и встроенная камера как сканер штрихкодов и QR-кодов»): Windows — окно «Сканер камерой» (WebView2 + ZXing), и в кассе, и в программе владельца.
        NurMarketKassa.AvaloniaHost.Services.WindowsCameraScanner.Install();
#endif
        AppHost = _androidPrebuiltHost ?? BuildHost(); // 2026-12-10: на Android хост уже собран в фоне (ContinueAndroidStartupAsync)
        _androidPrebuiltHost = null;

        PosLogger.Configure(AppHost.Services.GetRequiredService<ILoggerFactory>());
        // 2026-10-05: бонусы покупателей — на сервере NurCRM (ServerLoyalty).
        ServerLoyalty.ApiProvider = () => AppHost?.Services.GetService<NurMarketApiClient>();
        // 2026-10-05: настройки аккаунта — на сервере, подтягиваются на любом устройстве (SettingsCloudSync).
        SettingsCloudSync.ApiProvider = () => AppHost?.Services.GetService<NurMarketApiClient>();
        // 2026-12-26 (логи сервера: PATCH app-settings/nurmarket-kassa/ — 413, 31 раз за день): настройка больше предела сервера — один раз плашкой, какая именно.
        SettingsCloudSync.PushProblem += text => Avalonia.Threading.Dispatcher.UIThread.Post(() => AppHost?.Services.GetService<IUserPrompts>()?.ShowNotice(text, keep: true));
        // 2026-10-29: окно настроек с несохранёнными правками — настройки компании с сервера ждут (SettingsCloudSync.RefreshCompanyAsync).
        SettingsCloudSync.EditingProbe = () => Avalonia.Threading.Dispatcher.UIThread.CheckAccess()
            ? PosSettingsWindow.HasUnsavedEdits()
            : Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(PosSettingsWindow.HasUnsavedEdits).GetAwaiter().GetResult();
        // 2026-10-18, аудит: личный код сотрудника подходит только вошедшему кассиру (EmployeeAccessGate).
        EmployeeAccessGate.CurrentUserProvider = () => AppHost?.Services.GetService<NurMarketApiClient>()?.UserPayload ?? default;
        // 2026-12-06 (второе ревью консигнации, п. 3): повтор строки «consign:…» из очереди «долг не записан» идёт через ConsignmentService — права как у «Начислить» (владелец/администратор).
        SupplierDebtRecorder.ConsignmentRefusal = ConsignmentWindow.MoneyRefusal;
        // 2026-11-09 (жалоба «все права выданы, а „Склад“ закрыт»): после возврата связи — перечитать профиль (права), а не жить на сохранённом входе.
        PermissionRecheck.Attach(() => AppHost?.Services.GetService<IAuthApiService>(), () => AppHost?.Services.GetService<IAutonomousAuthService>());
        // 2026-11-11 (доступы и маркетплейс «с сайта»): раз в ~10 мин фоновая проверка обновляет и компанию (тариф, пакеты), и каталог купленных тем.
        AccessSync.CompanyRefresher = async ct =>
        {
            if (AppHost?.Services.GetService<IAuthApiService>() is { } authApi)
                await CompanyInfoService.RefreshAsync(authApi, ct).ConfigureAwait(false);
            // 2026-11-28: владелец/админ в «Продуктовом» (автозакрытие смены 23:59 включено) — серверное автозакрытие NurCRM выключается один раз за запуск, тихо, без окон
            // (ключ ShiftAutoClose общих настроек компании, только слиянием; см. ServerShiftAutoClose).
            _ = ServerShiftAutoClose.EnsureAsync(CancellationToken.None);
        };
        AccessSync.ThemesRefresher = ct => MarketplaceThemesClient.Shared.RefreshAsync(force: false, ct);
        // 2026-12-23 (ТЗ «Докачка модулей Маркетплейса»): пакеты контента модулей — каталог при старте и раз в час, скачивание в фоне (пауза на время оплаты); никогда не роняет запуск.
        NurMarketKassa.AvaloniaHost.Services.MarketplaceModulePackages.Install();
        // 2026-10-06: срок долга, названный клиентом, — на сервер после продажи «В долг».
        DebtDueDateSync.ApiProvider = () => AppHost?.Services.GetService<NurMarketApiClient>();
        // 2026-10-29: возврат и оплата долга без связи уходят на сервер из очереди (SalesOfflineOpsApi), кэш клиентов для «в долг» обновляется с сервера.
        SalesOfflineOpsApi.DebtApiProvider = () => AppHost?.Services.GetService<ClientDebtsApiService>();
        // 2026-10-29 (ревью, В-3): поправка ящика после возврата без связи по долговому чеку — сервер не вычитает наличные, как и в онлайн-окне возврата.
        OfflineOperationsReplayer.DrawerReader = shiftId => AppHost?.Services.GetService<NurMarketApiClient>() is { } api
            ? ExchangeCashCorrections.ReadExpectedCashAsync(api, shiftId)
            : Task.FromResult<decimal?>(null);
        // 2026-11-01 (Д-1): общий расчёт «ожидаемо в ящике» (X/Z, Telegram, утренний отчёт, выплата зарплаты) знает поправки кассы.
        ShiftExpectedCash.CorrectionProvider = ExchangeCashCorrections.ForShift;
        // 2026-11-06 (аудит №5, А5-07): часы ПК/терминала отличаются от серверных (по согласным замерам) — предупреждение кассиру, как «Время на телефоне неверное» в мобилке. Раз в 30 минут, пока так и есть.
        ServerClock.WrongClockDetected += diff => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var ahead = diff < TimeSpan.Zero; // diff = сервер − устройство; меньше нуля — часы устройства спешат
            var by = diff.Duration().TotalDays >= 1 ? $"{diff.Duration().TotalDays:0.#} " + Tr.T("дн.", "күн", "days", "gün", "kun") : $"{diff.Duration().TotalMinutes:0} " + Tr.T("мин.", "мүн.", "min", "dk", "daq.");
            SuccessToast.Show(Tr.T(
                $"Часы устройства неверны: {(ahead ? "спешат" : "отстают")} от сервера на {by}. Исправьте дату и время в настройках — иначе чеки без связи уйдут с неверной датой.",
                $"Түзмөктүн сааты туура эмес: серверден {by} {(ahead ? "алдыда" : "артта")}. Күндү жана убакытты жөндөөлөрдөн оңдоңуз — болбосо байланышсыз чектер туура эмес күн менен кетет.",
                $"The device clock is wrong: it is {by} {(ahead ? "ahead of" : "behind")} the server. Fix the date and time in settings, otherwise offline receipts will be sent with a wrong date.",
                $"Cihaz saati yanlış: sunucudan {by} {(ahead ? "ileride" : "geride")}. Ayarlardan tarih ve saati düzeltin, aksi halde çevrimdışı fişler yanlış tarihle gönderilir.",
                $"Qurilma soati noto'g'ri: serverdan {by} {(ahead ? "oldinda" : "orqada")}. Sozlamalardan sana va vaqtni to'g'rilang, aks holda aloqasiz cheklar noto'g'ri sana bilan ketadi."),
                ToastKind.Warning, TimeSpan.FromSeconds(30));
        });
        OfflineOperationsReplayer.DrawerCorrector = (shiftId, key, overstated, cashOut, what) =>
            ExchangeCashCorrections.RecordIfKnownServerError(shiftId, key, overstated, cashOut, what);
        OfflineClientCache.Refresher = async (fullClients, ct) =>
        {
            if (AppMode.IsOwner || AppHost is null || !TariffGate.CanUseDebtBasics) // 2026-12-03: список должников нужен и облегчённому долгу «Старта»
                return;
            if (fullClients && AppHost.Services.GetService<IClientsApiService>() is { } clients)
                await clients.GetClientsAsync(null, ct).ConfigureAwait(false);
            if (AppHost.Services.GetService<ClientDebtsApiService>() is { } debts)
                await debts.GetDebtorsAsync(0, ct).ConfigureAwait(false);
        };
        // Смена компании = смена набора локальных данных. Подписка здесь, один раз на запуск:
        // так разделение срабатывает на любом пути входа, включая смену кассира.
        // 2026-10-29: при смене компании всё прежнее стирается; неотправленное — только по решению пользователя (UnsentDataDialog).
        AccountDataIsolation.UnsentDecisionHandler = UnsentDataDialog.Ask;
        AccountDataIsolation.UnsentExported += UnsentDataDialog.ShowExported;
        // 2026-11-05 (аудит №4, Л4-01/Л4-04): вопрос при любой смене компании; сбой переноса данных — сообщение и выход из входа.
        AccountDataIsolation.CompanyChangeConfirmHandler = UnsentDataDialog.ConfirmCompanyChange;
        AccountDataIsolation.SwitchFailedHandler = UnsentDataDialog.ShowSwitchFailed;        CompanyInfoService.CompanyChanged += id => AccountDataIsolation.SwitchTo(id);
        // 2026-10-04: общий кеш размеров/цветов одежды (окно выбора размера, прокат, бот) — см. ProductVariantCache.
        ProductVariantCache.Loader = (productId, token) => CatalogApi.GetProductVariantsAsync(productId, token);
        CompanyInfoService.CompanyChanged += _ => ProductVariantCache.Clear();
        // 2026-10-06 (О-01, магазин одежды): справочник штрихкодов размеров — скан этикетки размера сразу добавляет
        // этот размер. Сервер такой штрихкод не находит (ТЗ бэкенда, часть 14, п. 14.4), поэтому касса в сфере «Одежда»
        // сама тихо обходит каталог (см. VariantBarcodeIndex). 2026-10-06 (О-74): и программа владельца — ей нужны остатки
        // размеров для «Заканчиваются размеры»; справочник общий, что проверила касса, программа не перепроверяет.
        CompanyInfoService.CompanyChanged += _ => VariantBarcodeIndex.Clear();
        CompanyInfoService.CompanyChanged += _ => ProductExpiryIndex.Clear(); // 2026-12-03: сроки годности прежней компании не показывать новой
        _ = VariantBarcodeIndex.RunBackgroundAsync(
                () => MarketSpheres.IsClothing,
                () =>
                {
                    // Каталог обновляется в другом потоке — список мог поменяться во время перебора; тогда в следующий раз.
                    try
                    {
                        return CatalogCacheService.Products.ToList()
                            .Where(p => !p.MustWeigh && !p.IsService && !p.IsBundle && !string.IsNullOrWhiteSpace(p.Id))
                            .Select(p => p.Id)
                            .ToList();
                    }
                    catch (InvalidOperationException)
                    {
                        return Array.Empty<string>();
                    }
                },
                CancellationToken.None);
        // 2026-10-06, владелец: «очень долгая загрузка» отчёта «Размеры и цвета» — программа владельца в «Одежде» заранее
        // и медленно запоминает состав чеков за 30 дней (SaleSizesCache); отчёт потом читает с сервера только новые чеки.
        CompanyInfoService.CompanyChanged += _ => SaleSizesCache.Clear();
        if (NurMarketKassa.Services.AppMode.IsOwner)
            _ = SaleSizesCache.RunBackgroundAsync(
                () => MarketSpheres.IsClothing && TariffGate.CanUseSalesAnalytics && CompanyInfoService.LastCompany is not null,
                CancellationToken.None);
        // 2026-10-06, владелец: «к ИИ и боту дай полный доступ к товарам» — общие действия с товаром (ProductActions):
        // кнопка «±» склада, ИИ-советник и бот меняют остаток тем же документом ревизии, что и «Списание».
        ProductActions.InventoryApi = AppHost.Services.GetService<NurMarketKassa.Services.Api.IInventoryApiService>();
        // 2026-10-06, владелец: «дай доступ ИИ к табелю сотрудников» — те же смены и тот же расчёт, что окно «Табель».
        // 2026-10-06, владелец «почему долго??»: список смен сервер отдаёт 3–7 с — для ИИ он держится 10 минут, загрузка одна
        // на все запросы (чат, звонок, заранее при открытии советника).
        var shiftsLock = new object();
        Task<IReadOnlyList<NurMarketKassa.Models.ShiftHistoryEntry>>? shiftsLoad = null;
        var shiftsAt = DateTime.MinValue;
        async Task<IReadOnlyList<NurMarketKassa.Models.ShiftHistoryEntry>> LoadShiftsCachedAsync(CancellationToken token)
        {
            Task<IReadOnlyList<NurMarketKassa.Models.ShiftHistoryEntry>> load;
            lock (shiftsLock)
            {
                // 3 минуты: только что закрытая смена должна быстро попасть в архив для ИИ.
                if (shiftsLoad is null || shiftsLoad.IsFaulted || (shiftsLoad.IsCompleted && DateTime.UtcNow - shiftsAt > TimeSpan.FromMinutes(3)))
                {
                    shiftsAt = DateTime.UtcNow;
                    shiftsLoad = ShiftHistoryService.LoadAsync(CancellationToken.None);
                }
                load = shiftsLoad;
            }
            var list = await load.WaitAsync(token).ConfigureAwait(false);
            if (list.Count == 0)
                lock (shiftsLock)
                    if (shiftsLoad == load)
                        shiftsLoad = null; // пусто — скорее всего, сервер не ответил: в следующий раз загрузить заново
            return list;
        }
        // 2026-10-06, владелец (снимок бота: «закрытых архивных Z-отчётов по прошлым сменам зафиксировано не было»):
        // «архив смен тоже показывай в Телеграм-боте». Последние закрытые смены — для ИИ в боте и в программе владельца.
        TelegramAiChat.ShiftArchiveProvider = async token =>
        {
            var shifts = await LoadShiftsCachedAsync(token).ConfigureAwait(false);
            var closed = shifts.Where(s => s.ClosedAt is not null).OrderByDescending(s => s.ClosedAt).Take(10).ToList();
            var sb = new System.Text.StringBuilder("АРХИВ СМЕН (Z-отчёты, последние закрытые смены с сервера NurCRM):\n");
            foreach (var s in closed)
                sb.Append($"• Смена {s.ShiftNumber}, кассир {AiPseudonyms.Staff(s.Cashier)}: открыта {s.OpenedAt:dd.MM.yyyy HH:mm}, закрыта {s.ClosedAt:dd.MM.yyyy HH:mm}; выручка {s.Revenue:0.##} сом"
                          + (s.CashSales is { } cash ? $" (наличные {cash:0.##}" + (s.NonCashSales is { } nc ? $", безнал {nc:0.##})" : ")") : "")
                          + (s.SalesCount is { } n ? $", чеков {n}" : "")
                          + (s.OpeningCash is { } op ? $", в кассе на начало {op:0.##}" : "")
                          + (s.ClosingCash is { } cl ? $", при закрытии {cl:0.##}" : "") + " сом\n");
            if (closed.Count == 0)
                sb.Append("Закрытых смен на сервере нет.\n");
            foreach (var open in shifts.Where(s => s.ClosedAt is null && s.OpenedAt is not null))
                sb.Append($"Открыта сейчас: смена {open.ShiftNumber}, кассир {AiPseudonyms.Staff(open.Cashier)}, с {open.OpenedAt:dd.MM.yyyy HH:mm}, выручка {open.Revenue:0.##} сом.\n");
            return sb.ToString();
        };
        // 2026-10-07, владелец: «ИИ сам собирает информацию и выводит таблицей» — чеки за период по вопросу.
        TelegramAiChat.SalesDetailMatcher = OwnerSalesData.LooksLikeQuestion;
        TelegramAiChat.SalesDetailProvider = async (question, token) => (await OwnerSalesData.BuildAsync(question, token).ConfigureAwait(false)).Table;
        // 2026-10-21 (бот, К2): выручка в боте (/segodnya, /nedelya, /mesyac и сводка ИИ бота) — тот же расчёт сервера, что «Сводка» и
        // Нур Советник (OwnerPeriodStats); местная история кассы — только запасной путь бота с пометкой.
        TelegramReportBuilder.ServerRevenueProvider = async (period, token) =>
        {
            var snap = await OwnerPeriodStats.GetAsync(token).ConfigureAwait(false);
            if (snap?.Get(period) is not { } p)
                return null;
            static string Pct(double? v) => v is { } d ? (d >= 0 ? "▲ +" : "▼ −") + Math.Abs(d).ToString("0.#", System.Globalization.CultureInfo.GetCultureInfo("ru-RU")) + " %" : "—";
            string? note = period switch
            {
                "today" when snap.Get("yesterday") is { } y => Tr.T("Вчера: ", "Кечээ: ", "Yesterday: ", "Dün: ", "Kecha: ") + OwnerPeriodStats.Money(y.Revenue),
                "week" when snap.Compare("week_vs_prev") is { } c => Tr.T("7 полных дней к прошлым 7: ", "7 толук күн мурунку 7ге: ", "Last 7 full days vs previous 7: ",
                    "Son 7 tam gün önceki 7'ye göre: ", "Oxirgi 7 to'liq kun oldingi 7 kunga: ") + Pct(c.RevenueDeltaPercent),
                "month" when snap.Compare("month_vs_prev") is { } c => Tr.T("К тем же дням прошлого месяца: ", "Өткөн айдын ошол күндөрүнө: ", "Vs the same days last month: ",
                    "Geçen ayın aynı günlerine göre: ", "O'tgan oyning shu kunlariga: ") + Pct(c.RevenueDeltaPercent),
                _ => null,
            };
            return new TelegramReportBuilder.ServerRevenue((double)p.Revenue, p.Checks, (double)p.AvgCheck, (double)p.Profit, note); // 2026-12-24 (аудит владельца №9): деньги периода теперь decimal
        };
        TelegramReportBuilder.ServerRevenueAiTextProvider = async token => (await OwnerPeriodStats.GetAsync(token).ConfigureAwait(false))?.ToAiText();
        // 2026-10-21, «Нур Советник до 10» (О2): бот владельцу (/dolgi) — те же точные долги, что «Сводка» и «Долги клиентов».
        // (О5) в табеле и архиве смен для ИИ — кассиры кодами [С1] (AiPseudonyms), имена подставляются на этом ПК.
        TelegramBotPollingService.ExactDebtorsProvider = async token =>
        {
            var facts = await OwnerShopFacts.GetDebtsAsync(token, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            return facts.Exact
                ? facts.Debtors.Select(d => new NurMarketKassa.Services.Api.DebtorInfo(d.ClientId, d.Name, d.Phone.Length > 0 ? d.Phone : null, null, d.Amount, d.Checks,
                    d.Oldest.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))).ToList()
                : null;
        };
        TelegramAiChat.TimesheetProvider = async (from, to, token) =>
        {
            var shifts = await LoadShiftsCachedAsync(token).ConfigureAwait(false);
            var rows = StaffTimesheetService.Aggregate(shifts, from, to);
            static string H(TimeSpan t) => $"{(int)t.TotalHours} ч {t.Minutes:00} мин";
            var sb = new System.Text.StringBuilder($"ТАБЕЛЬ (смены кассы {from:dd.MM}–{to:dd.MM}; часы — по закрытым сменам):\n");
            foreach (var r in rows)
                sb.Append($"• {AiPseudonyms.Staff(r.Cashier)}: смен {r.ShiftCount}, дней {r.DaysWorked}, отработано {H(r.TotalWorked)} (в среднем {H(r.AverageShift)} за смену), "
                          + $"выручка смен {r.TotalRevenue:0.##} сом, первая смена {r.FirstShift:dd.MM HH:mm}, последняя {r.LastShift:dd.MM HH:mm}\n");
            if (rows.Count == 0)
                sb.Append("За этот период закрытых смен нет.\n");
            foreach (var open in shifts.Where(s => s.ClosedAt is null && s.OpenedAt is not null))
                sb.Append($"Сейчас на смене: {AiPseudonyms.Staff(open.Cashier)} с {open.OpenedAt:dd.MM HH:mm}.\n");
            return sb.ToString();
        };
        ProductActions.RequestCatalogRefresh = () => AppHost?.Services.GetService<SyncService>()?.RequestCatalogSyncNow();
        // 2026-11-19 (ответ Умара 19.11): после удаления прихода сервер возвращает закупочную цену (deltas.purchase_price) — короткая плашка владельцу «Закупочная цена возвращена: было X → стало Y».
        PurchasePriceDelta.Notifier = text => Avalonia.Threading.Dispatcher.UIThread.Post(() => AppHost?.Services.GetService<NurMarketKassa.Core.Contracts.IUserPrompts>()?.ShowToast(text));
        // Действие ИИ «photo» — тот же поиск фото, что у кнопки «Найди фото» советника (Open Food Facts, затем интернет).
        ProductActionPlan.PhotoFinder = async (product, token) =>
        {
            var (found, _) = await ProductPhotoFinder.SearchAsync(new[] { product }, null, token, webLimit: 1).ConfigureAwait(false);
            if (found.FirstOrDefault() is not { } candidate)
                return new ProductActions.Result(false, Tr.T($"«{product.Title}»: фото не нашлось.", $"«{product.Title}»: сүрөт табылган жок.", $"“{product.Title}”: no photo found.",
                    $"«{product.Title}»: fotoğraf bulunamadı.", $"«{product.Title}»: surat topilmadi."));
            var ok = await ProductPhotoFinder.ApplyAsync(candidate, token).ConfigureAwait(false);
            return new ProductActions.Result(ok, ok
                ? Tr.T($"«{product.Title}»: фото поставлено ({candidate.Source}).", $"«{product.Title}»: сүрөт коюлду ({candidate.Source}).", $"“{product.Title}”: photo set ({candidate.Source}).",
                    $"«{product.Title}»: fotoğraf eklendi ({candidate.Source}).", $"«{product.Title}»: surat qo'yildi ({candidate.Source}).")
                : Tr.T($"«{product.Title}»: фото не загрузилось.", $"«{product.Title}»: сүрөт жүктөлгөн жок.", $"“{product.Title}”: the photo didn't upload.",
                    $"«{product.Title}»: fotoğraf yüklenmedi.", $"«{product.Title}»: surat yuklanmadi."));
        };
        // 2026-10-05, ТЗ часть 7: события допродажи уходят на сервер (UpsellServerSync).
        UpsellServerSync.ApiProvider = () => AppHost?.Services.GetService<NurMarketKassa.Services.Api.RecommendationsApi>();
        // 2026-10-05, ТЗ часть 7, раздел 3: ошибки и падения — отчётами на сервер поддержки (ErrorReportService).
        var reportsApi = AppHost.Services.GetRequiredService<NurMarketApiClient>();
        ErrorReportService.Sender = body => reportsApi.RequestAsync(System.Net.Http.HttpMethod.Post, "api/support/error-reports/", body, null,
            CancellationToken.None, TimeSpan.FromSeconds(20));
        ErrorReportService.Start();
        // 2026-12-25 (ответ бэкенда #0027a): касса раз в 60 с сообщает серверу, что на связи (окно владельца «Кассы магазина»); программа владельца сигнал не шлёт.
        NurMarketKassa.Services.Devices.DeviceHeartbeat.ApiProvider = () => AppHost?.Services.GetService<NurMarketApiClient>();
        NurMarketKassa.Services.Devices.DeviceHeartbeat.Start();
        // Догрузка истории продаж с сервера живёт в приложении, а вызывает её фоновая
        // синхронизация из Infrastructure — связываем их здесь.
        SalesHistoryBackfillHook.Register(SalesHistoryBackfill.RunAsync);
        RegisterGlobalExceptionHandlers();
        // 2026-09-30: все окна-модалки — в пределах экрана кассы (маленькие/квадратные экраны).
        NurMarketKassa.AvaloniaHost.Views.Dialogs.DialogScreenFit.RegisterForAllWindows();
        // 2026-10-04: два пальца на сенсоре — прокрутка, а не два нажатия сразу (см. TouchGuard).
        TouchGuard.Register();
        TouchSliderGuard.Register(); // 2026-11-21: ползунки не слушались пальцев — прокрутка страницы забирала касание
        // 2026-10-06, моноблоки клиентов: касание поля ввода пальцем — клавиатура Windows (TouchKeyboardAuto).
        TouchKeyboardAuto.Register();
        SearchBoxEscape.Register(); // 2026-10-29: Esc очищает поле поиска (аудит поисков)
        NumericFocus.Register(); // 2026-11-26: «0» в числовом поле выделяется при фокусе (цифра заменяет ноль), numField/numZero
        TouchFit.Register(); // 2026-11-28: моноблок/малый экран (≤1100×800) или касание пальцем — цели нажатия окна кассы и диалогов не меньше 44 (Tovi TQ8 1024×768)

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Never construct LoginWindow speculatively. The credential-free
            // splash remains the only visual until auto-auth reaches a final state.
            // 2026-12-10: на Android заставка уже на экране (показана до сборки хоста) — та же самая, второй раз не показываем.
            var splash = _androidEarlySplash ?? new SplashWindow();
            if (!ReferenceEquals(desktop.MainWindow, splash))
                desktop.MainWindow = splash;
            if (!splash.IsVisible)
                splash.Show();
            // 2026-11-11: проверка запуска с нестандартным режимом отрисовки (маркер аварийного отката) — см. RenderModeSettings.
            NurMarketKassa.AvaloniaHost.Services.RenderModeSettings.WatchStartup(desktop);
            // 2026-11-05 (С-03): «Выйти» на затянувшейся заставке — отменяем запуск и закрываем программу (смена и данные не затрагиваются).
            splash.ExitRequested += () =>
            {
                try { ShutdownCts.Cancel(); }
                catch { /* уже отменён */ }
                desktop.Shutdown();
            };
            // 2026-09-23. Чекпоинт WAL висел ТОЛЬКО на desktop.Exit. Когда кассир
            // выключает компьютер через «Пуск», Windows шлёт запрос на завершение сеанса и
            // затем убивает процесс — Exit не срабатывает, и несведённый WAL остаётся на
            // диске. Это самый частый способ выключения кассы и наиболее вероятный
            // оставшийся источник «database disk image is malformed».
            // 2026-10-25, ТЗ «оприходование в фоне» (Q5): незавершённые приходы в фоне — один вопрос «Выйти / Подождать», очередь остаётся на диске.
            desktop.ShutdownRequested += (_, e) => BackgroundReceiptsHost.OnShutdownRequested(desktop, e);
            desktop.ShutdownRequested += (_, _) =>
            {
                // 2026-10-17, ревью этапа 4: дописать очередь журнала «Удалено из чека» (не дольше 2 с).
                try { NurMarketKassa.Services.CartRemovalLogStore.FlushAsync().Wait(TimeSpan.FromSeconds(2)); }
                catch { /* журнал удалений не должен мешать выключению */ }
                try { NurMarketKassa.Services.DatabaseService.CheckpointWal(); }
                catch (Exception ex) { NurMarketKassa.Services.PosLogger.Log($"WAL checkpoint (shutdown) failed: {ex.Message}", "WARNING"); }
            };

            NurMarketKassa.AvaloniaHost.Services.MemoryDiagnostics.Start(); // 2026-11-05 (аудит №3, Р3-01): раз в 5 минут — память в журнал
            NurMarketKassa.AvaloniaHost.Services.ScalesGate.Install(); // 2026-11-30 (задача I): «Весы» — отдельное дополнение; тариф узнаёт, настроены ли весы (льгота 30 дней)
            NurMarketKassa.AvaloniaHost.Services.ScaleAutoSendService.Start(); // 2026-11-13: автоотправка изменённых товаров на весы (только у весов с включённой галочкой); 2026-11-29: отправка на весы — в программе владельца; 2026-12-04: и в кассе на «Старте», «Мини» и «Своё», где весы подключены (служба сама проверяет на каждом цикле)
            // 2026-11-13 (Л-12): раз в сутки в фоне — сверка «касса ↔ сервер»; кассиру тост ТОЛЬКО при расхождениях, подробности — запись WARNING в «Логи и ошибки»; сама ничего не правит.
            NurMarketKassa.Services.DailyReconciliation.Start(report => MainStatusViewModel.TryShowInfoToast(report.ShortText, warning: true));
            // 2026-11-29 (жалоба «смена сферы магазина в вебе не влияет в десктопе»): вид магазина взят с сайта — кассиру короткое сообщение; меню пересобирается сразу (TariffGate.PacksChanged),
            // окна, открытые до смены, перестроятся после перезапуска.
            NurMarketKassa.Services.MarketSphereSync.AppliedFromServer += sphere => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var title = NurMarketKassa.Services.SphereCatalog.Get(sphere).Title.Get();
                MainStatusViewModel.TryShowInfoToast(Tr.T(
                    $"Вид магазина изменён на сайте: {title}. Меню обновлено; открытые окна перестроятся после перезапуска.",
                    $"Дүкөндүн түрү сайтта өзгөртүлдү: {title}. Меню жаңыртылды; ачык терезелер кайра ишке киргизгенден кийин кайра курулат.",
                    $"The store type was changed on the website: {title}. The menu is updated; open windows will rebuild after a restart.",
                    $"Mağaza türü sitede değiştirildi: {title}. Menü güncellendi; açık pencereler yeniden başlatmadan sonra yenilenir.",
                    $"Do'kon turi saytda o'zgartirildi: {title}. Menyu yangilandi; ochiq oynalar qayta ishga tushgandan keyin qayta tuziladi."));
            });
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                try { NurMarketKassa.Services.DatabaseService.CheckpointWal(); }
                catch { /* процесс уже завершается — логировать некуда */ }
            };

            // 2026-12-16 (автообновление): вопрос «Установить сейчас?» после закрытия смены.
            AutoUpdateUi.Install(AppHost?.Services.GetService<AutoUpdateCoordinator>());
            desktop.Exit += (_, _) =>
            {
                // 2026-12-16 (автообновление): скачанное обновление ставится после выхода, касса сама не запускается. Не бросает.
                try { AppHost?.Services.GetService<AutoUpdateCoordinator>()?.ScheduleInstallOnExit(); }
                catch { /* выход не должен зависеть от обновления */ }
                ShutdownCts.Cancel();
                try { NurMarketKassa.Services.CartRemovalLogStore.FlushAsync().Wait(TimeSpan.FromSeconds(2)); }
                catch { /* журнал удалений не должен мешать выходу */ }
                try { NurMarketKassa.Services.Lan.LanSyncService.Instance.Stop(); }
                catch { /* соседи сами перестанут ждать это место через 45 секунд */ }
                // Сливает WAL в основной файл БД при штатном закрытии — без этого несколько раз
                // за 2026-09-04 недописанный WAL для редко используемых таблиц приводил к
                // "database disk image is malformed" при следующем запуске (см.
                // DatabaseService.CheckpointWal). Не спасает от taskkill /F (тот вообще не даёт
                // коду выполниться), но перекрывает обычное закрытие окна/Stop-Process.
                try { NurMarketKassa.Services.DatabaseService.CheckpointWal(); }
                catch { /* завершение процесса не должно зависеть от этого */ }
                DisposeApplicationHost();
            };
            // Ежедневная резервная копия локальной базы — в фоне, чтобы не задерживать показ
            // экрана кассира. В базе лежит очередь непроведённых офлайн-продаж, которой нет
            // больше нигде: сервер про неё по определению не знает.
            _ = Task.Run(() =>
            {
                try { NurMarketKassa.Services.DatabaseService.EnsureDailyBackup(); }
                catch { /* страховка не должна мешать запуску кассы */ }
            });
            NurMarketKassa.Services.FuncModules.WarmCacheInBackground(); // 2026-12-11 (раунд 4): кэш платных модулей читается с диска не на UI-потоке

            _ = StartHostAndAuthenticationAsync(desktop, splash);
        }

        NurMarketKassa.AvaloniaHost.Services.PlanBlockPrompt.Install(); // 2026-11-20: окно «Тариф» при 403 plan_client_not_allowed / plan_limit (тариф «Мини»)
        base.OnFrameworkInitializationCompleted();
    }

    private static IHost BuildHost() =>
        Host.CreateDefaultBuilder()
            .ConfigureServices(ConfigureServices)
            .Build();

    // 2026-12-10: Android — заставка, показанная до сборки хоста, и хост, собранный в фоне (см. начало OnFrameworkInitializationCompleted).
    private static SplashWindow? _androidEarlySplash;
    private static IHost? _androidPrebuiltHost;
    private static Task<IHost>? _androidHostTask;

    private async Task ContinueAndroidStartupAsync()
    {
        try
        {
            NurMarketKassa.Services.StartupMark.Step("заставка показана, жду кадры");
            var viaFrames = await WaitForSplashFramesAsync().ConfigureAwait(true);
            NurMarketKassa.Services.StartupMark.Step(viaFrames ? "кадры заставки прошли" : "кадры заставки не пришли за срок");
            // Сборка контейнера служб только регистрирует типы (окна и службы создаются позже) — потоку интерфейса она не нужна. Обычно уже готова (Initialize).
            _androidPrebuiltHost = await (_androidHostTask ?? Task.Run(BuildHost)).ConfigureAwait(false);
            NurMarketKassa.Services.StartupMark.Step("хост собран");
        }
        catch (Exception ex)
        {
            _androidPrebuiltHost = null; // соберётся как раньше, на потоке интерфейса
            PosLogger.Log($"Android: фоновая сборка хоста не удалась, собираю на потоке интерфейса: {ex.GetType().Name}: {ex.Message}", "WARNING");
        }
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(OnFrameworkInitializationCompleted);
    }

    /// <summary>2026-12-10: дать Android нарисовать заставку (два кадра), прежде чем занимать поток интерфейса; не дольше 2 с.</summary>
    private static Task<bool> WaitForSplashFramesAsync()
    {
        // 2026-12-10: срок 2 с → 0,7 с; результат — пришли ли кадры (true) или вышел срок (false): в замере запуска видно, чего ждали.
        var done = new TaskCompletionSource<bool>();
        // 2026-12-12 (замер до окна входа): срок 0,7 → 0,4 с. Кадры на эмуляторе за срок не приходят ни разу, таймер всё равно срабатывает позже срока (поток занят первым кадром заставки, 1,0 с вместо 0,7) —
        // лишние 0,3 с стояли в цепочке запуска впустую; хост к этому моменту уже собран в фоне.
        Avalonia.Threading.DispatcherTimer.RunOnce(() => done.TrySetResult(false), TimeSpan.FromMilliseconds(400));
        var top = _androidEarlySplash is null ? null : Avalonia.Controls.TopLevel.GetTopLevel(_androidEarlySplash); // настоящий TopLevel Avalonia (на Android есть свой Shell/TopLevel)
        if (top is null)
            Avalonia.Threading.DispatcherTimer.RunOnce(() => done.TrySetResult(false), TimeSpan.FromMilliseconds(300));
        else
            top.RequestAnimationFrame(_ => top.RequestAnimationFrame(_ => done.TrySetResult(true)));
        return done.Task;
    }

    private static async Task StartHostAndAuthenticationAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        SplashWindow splash)
    {
        try
        {
            NurMarketKassa.Services.StartupMark.Step("перед AppHost.StartAsync");
            await AppHost!.StartAsync().ConfigureAwait(true);
            NurMarketKassa.Services.StartupMark.Step("AppHost.StartAsync готов");
            UiDispatcherHolder.Current = AppHost.Services.GetRequiredService<IDispatcher>();
            AvaloniaHostServiceRegistration.InitializeAuthInfrastructure(AppHost.Services);
            NurMarketKassa.Services.StartupMark.Step("InitializeAuthInfrastructure готов");
            AvaloniaHostServiceRegistration.InitializePosInfrastructure(AppHost.Services);
            NurMarketKassa.Services.StartupMark.Step("InitializePosInfrastructure готов");

            var settings = AppHost.Services.GetRequiredService<AppSettings>();
            var session = AppHost.Services.GetRequiredService<IAppSession>();
            CatalogApi = AppHost.Services.GetRequiredService<ICatalogApiService>();
            SalesApi = AppHost.Services.GetRequiredService<ISalesApiService>();
            ShiftApi = AppHost.Services.GetRequiredService<IShiftApiService>();
            AuthApi = AppHost.Services.GetRequiredService<IAuthApiService>();
            // 2026-11-19 (eKassa, ТЗ Умара п. 4): фискальный чек не получен — жёлтое предупреждение; владельцу и админу — «Повторить отправку» (POST ekassa/retry/).
            FiscalServerReceipt.NotSent += isReturn => Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    var prompts = AppHost!.Services.GetRequiredService<IUserPrompts>();
                    var role = "";
                    var payload = AuthApi.UserPayload;
                    var user = payload.ValueKind == System.Text.Json.JsonValueKind.Object && payload.TryGetProperty("user", out var u0) && u0.ValueKind == System.Text.Json.JsonValueKind.Object ? u0 : payload;
                    if (user.ValueKind == System.Text.Json.JsonValueKind.Object && user.TryGetProperty("role", out var r) && r.ValueKind == System.Text.Json.JsonValueKind.String)
                        role = r.GetString() ?? "";
                    var canRetry = role.Equals("owner", StringComparison.OrdinalIgnoreCase) || role.Equals("admin", StringComparison.OrdinalIgnoreCase);
                    var what = isReturn
                        ? Tr.T("Возврат не ушёл в налоговую.", "Кайтаруу салыкка жөнөгөн жок.", "The return did not reach the tax service.", "İade vergi dairesine gitmedi.", "Qaytarish soliqqa ketmadi.")
                        : Tr.T("Чек не ушёл в налоговую.", "Чек салыкка жөнөгөн жок.", "The receipt did not reach the tax service.", "Fiş vergi dairesine gitmedi.", "Chek soliqqa ketmadi.");
                    if (!canRetry)
                    {
                        prompts.ShowWarning(what + " " + Tr.T("Сервер отправит его повторно. Сообщите администратору.", "Сервер аны кайра жөнөтөт. Администраторго айтыңыз.", "The server will resend it. Tell the administrator.", "Sunucu yeniden gönderecek. Yöneticiye bildirin.", "Server uni qayta yuboradi. Administratorga xabar bering."));
                        return;
                    }
                    var again = await prompts.ConfirmAsync(what + " " + Tr.T("Сервер отправит его повторно. Повторить отправку сейчас?", "Сервер аны кайра жөнөтөт. Азыр кайра жөнөтөбүзбү?", "The server will resend it. Retry now?", "Sunucu yeniden gönderecek. Şimdi tekrar denensin mi?", "Server uni qayta yuboradi. Hozir qayta yuboraylikmi?"),
                        Tr.T("Повторить отправку", "Кайра жөнөтүү", "Retry", "Tekrar dene", "Qayta yuborish"), Tr.T("Позже", "Кийинчерээк", "Later", "Sonra", "Keyinroq")).ConfigureAwait(true);
                    if (!again) return;
                    await AppHost.Services.GetRequiredService<NurMarketKassa.Services.NurMarketApiClient>()
                        .RequestAsync(System.Net.Http.HttpMethod.Post, "api/ekassa/retry/", new Dictionary<string, object?>(), null, default, TimeSpan.FromSeconds(60)).ConfigureAwait(true);
                    prompts.ShowToast(Tr.T("Повторная отправка запущена.", "Кайра жөнөтүү башталды.", "Retry started.", "Yeniden gönderim başladı.", "Qayta yuborish boshlandi."));
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"eKassa: предупреждение/повтор не выполнены: {ex.Message}", "WARNING");
                }
            });
            AuditDb = AppHost.Services.GetRequiredService<MySqlAuditService>();

            NurMarketKassa.App.InitializeFromHost(
                settings, AuthApi, CatalogApi, SalesApi, ShiftApi, AuditDb, session);
            NurMarketKassa.App.SyncFromSession(session);
            // 2026-10-27 (Н-16): строка с ShiftCashOperationsNetProvider убрана вместе с мёртвым старым X/Z-отчётом CashShiftService.
            PosCashboxId = NurMarketKassa.App.PosCashboxId;
            CurrentUserId = NurMarketKassa.App.CurrentUserId;
            ApplyTheme(UserPreferences.Instance.DarkTheme);
            LocalizationManager.Apply(LanguagePackGate.EnforceOnStartup());
            // 2026-09-07: если 15-минутный мастер-доступ истёк, пока касса была закрыта —
            // сбрасываем сразу при старте, а не ждём таймера (который тоже переставится ниже).
            NurMarketKassa.Services.StartupMark.Step("тема и язык применены");
            LicenseKeys.ExpireIfDue();

            // Пока CrashReportService.UploadEndpoint не задан (появится в будущем обновлении) —
            // не делает ничего, отчёты просто продолжают копиться локально.
            _ = CrashReportService.TryUploadPendingReportsAsync();
            // 2026-10-01: отчёты о сбоях — в бот поддержки (если он подключён, см. SupportLogService).
            _ = SupportLogService.TrySendPendingCrashReportsAsync();
            // 2026-10-01: создать клиент бота на сервере заранее — опрос Telegram спрашивает у него режим.
            _ = AppHost!.Services.GetRequiredService<NurMarketKassa.Services.Api.ServerTelegramBotApi>();

            await CompleteAuthenticationStartupAsync(desktop, splash, session).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            PosLogger.Log("Application startup canceled.", "DEBUG");
            if (!ShutdownCts.IsCancellationRequested)
                desktop.Shutdown();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Application host startup failed: {ex}", "CRITICAL");
            // Хост уже мог быть уничтожен через desktop.Exit (ShutdownCts) — тогда
            // AppHost.Services недоступен, и попытка показать LoginWindow только
            // добавит вторую, ничего не объясняющую ошибку поверх первой.
            if (!ShutdownCts.IsCancellationRequested)
                ShowLoginWindow(desktop, splash);
        }
    }

    /// <summary>Сообщение, которое видит кассир при неожиданной ошибке — без технических деталей.</summary>
    private static string UserFacingErrorMessage => Tr.T(
        "Произошла ошибка в программе. Программисты уже знают о таких случаях и работают над " +
        "исправлением. Попробуйте повторить действие ещё раз — если ошибка повторяется, " +
        "сообщите администратору.", "Программада ката кетти. Программисттер мындай учурлардан кабардар жана аларды оңдоп жатышат. Аракетти дагы бир жолу кайталап көрүңүз — ката кайталанса, администраторго кабарлаңыз.", "An error occurred in the app. The developers are aware of this kind of issue and are working on a fix. Please try again — if the error persists, contact your administrator.", "Programda bir hata oluştu. Geliştiriciler bu tür durumlardan haberdar ve düzeltme üzerinde çalışıyor. İşlemi tekrar deneyin — hata devam ederse yöneticinize bildirin.", "Dasturda xatolik yuz berdi. Dasturchilar bunday holatlardan xabardor va tuzatish ustida ishlamoqda. Amalni yana bir bor takrorlab ko'ring — agar xato takrorlansa, administratorga xabar bering.");

    private static void RegisterGlobalExceptionHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var exception = args.ExceptionObject as Exception;
            PosLogger.Log(
                $"Unhandled application exception. Terminating={args.IsTerminating}. {exception}",
                "CRITICAL");
            if (exception != null)
                CrashReportService.WriteReport(exception, $"AppDomain (Terminating={args.IsTerminating})");
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            var onlyCancellation = args.Exception.Flatten().InnerExceptions.All(
                exception => exception is OperationCanceledException);
            // 2026-11-28: обрыв сети / освобождённый окном замок в «забытой» фоновой задаче — не ошибка программы: предупреждение без отчёта в поддержку.
            var benign = !onlyCancellation && UnobservedTaskPolicy.IsBenignNetworkOrDisposed(args.Exception);
            PosLogger.Log(
                onlyCancellation
                    ? "Unobserved task completed by cancellation."
                    : benign
                        ? $"Unobserved task: сеть оборвалась или окно закрыто ({args.Exception.GetBaseException().GetType().Name}: {args.Exception.GetBaseException().Message})."
                        : $"Unobserved task exception: {args.Exception}",
                onlyCancellation ? "DEBUG" : benign ? "WARNING" : "ERROR");
            if (!onlyCancellation && !benign)
                CrashReportService.WriteReport(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };

        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, args) =>
        {
            PosLogger.Log($"Unhandled Avalonia UI exception: {args.Exception}", "CRITICAL");
            // 2026-10-29: Android — TargetInvocationException сам ничего не говорит; настоящая причина — во вложенных исключениях.
            if (args.Exception is System.Reflection.TargetInvocationException or AggregateException || args.Exception.InnerException is not null)
            {
                var chain = new List<string>();
                for (var e = args.Exception; e is not null; e = e.InnerException)
                    chain.Add($"{e.GetType().FullName}: {e.Message}");
                var root = args.Exception.GetBaseException();
                PosLogger.Log($"Причина (цепочка): {string.Join(" -> ", chain)}. Исходное место: {root.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}", "CRITICAL");
            }
            CrashReportService.WriteReport(args.Exception, "Avalonia UI thread");

            // 2026-10-04, владелец: «если 2 пальца касаются — появляется какая-то ошибка». Сбой во время касания
            // двумя пальцами записан выше (журнал и отчёт); окно «Произошла ошибка» кассиру не показываем.
            if (TouchGuard.MultiTouchRecently)
            {
                PosLogger.Log("Сбой во время касания двумя пальцами — окно ошибки не показано (подробности выше).", "WARNING");
                args.Handled = true;
                return;
            }

            // Пробуем удержать кассу живой вместо аварийного закрытия — ошибка уже
            // произошла и залогирована, но кассиру лучше увидеть понятное сообщение
            // и продолжить работу, чем потерять открытую смену/корзину из-за краша.
            try
            {
                var lifetime = Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
                var owner = lifetime?.Windows.FirstOrDefault(w => w.IsActive) ?? lifetime?.MainWindow;
                PosDialogs.Error(owner, UserFacingErrorMessage, Tr.T("Ошибка", "Ката", "Error", "Hata", "Xato"));
                args.Handled = true;
            }
            catch (Exception dialogEx)
            {
                // Если даже диалог показать не удалось — не рискуем, даём приложению упасть штатно.
                PosLogger.Log($"Failed to show friendly error dialog: {dialogEx.GetType().Name}", "WARNING");
                args.Handled = false;
            }
        };
    }

    private static void DisposeApplicationHost()
    {
        if (AppHost is null)
            return;
        try
        {
            AppHost.Dispose();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Application host disposal failed: {ex}", "ERROR");
        }
    }

    private static async Task CompleteAuthenticationStartupAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        SplashWindow splash,
        IAppSession appSession)
    {
        try
        {
            // 2026-09-10: если последний успешный вход на этом ПК был автономным (локальный
            // логин/пароль, без NurCRM) — тихо продолжаем его здесь же, ДО обычного
            // AutoLoginAsync ниже. Без этой ветки касса на каждом перезапуске сначала
            // пыталась бы восстановить старую (часто уже протухшую) NurCRM-сессию — экран
            // "Работать автономно" даже не успевал бы показаться, MainWindow открывался бы
            // сразу в обычном (сетевом) режиме. Уровень доверия тот же, что и у обычного
            // автовхода ниже — пароль повторно не спрашивается.
            if (await TryAutoResumeAutonomousSessionAsync(desktop, splash, appSession).ConfigureAwait(true))
                return;

            var authentication = AppHost!.Services
                .GetRequiredService<IOnlineOfflineAuthenticationService>();
            // 2026-12-10 (Android, Sunmi T2 Mini «без тормозов»): на Android сохранённая сессия открывает окно кассира сразу, а проверка сервером идёт в фоне
            // (раньше окно ждало ответа сервера до 3 с таймаута; «Сессия истекла» — обычным путём SessionExpiryMonitor). Windows и Linux — как раньше.
            var result = OperatingSystem.IsAndroid()
                ? await authentication.AutoLoginFastAsync(ShutdownCts.Token)
                : await authentication.AutoLoginAsync(ShutdownCts.Token);

            NurMarketKassa.Services.StartupMark.Step("автовход выполнен");
            if (!result.IsSuccess || result.Session is null)
            {
                // 2026-11-06 (В-7): сохранённый вход отброшен из-за срока — на экране входа объясняем, почему просят пароль (раньше молча).
                if (!result.IsSuccess && result.Failure == AuthenticationFailure.SessionExpired
                    && !string.Equals(result.ErrorMessage, "Сохранённая сессия отсутствует.", StringComparison.Ordinal))
                    NurMarketKassa.ViewModels.AuthViewModel.StartupNotice = Tr.T("Срок входа истёк — введите пароль", "Кирүүнүн мөөнөтү бүттү — сырсөздү киргизиңиз",
                        "Your sign-in has expired — enter your password", "Oturum süresi doldu — şifrenizi girin", "Kirish muddati tugadi — parolni kiriting");
                ShowLoginWindow(desktop, splash);
                return;
            }

            // 2026-11-06 (аудит №4, Л4-19): программа владельца на ПК с кассой после автовхода просит PIN владельца — иначе кассир открывал бы финансы по ярлыку.
            // Режим без связи (вход из кэша) проверить PIN не может — тоже обычный вход с паролем.
            // 2026-11-06 (Л4-19, решение владельца): защита — ОПЦИЯ «Просить PIN владельца при запуске на ПК с кассой», по умолчанию выключена (у большинства PIN не задан).
            if (OwnerStartupGate.ShouldAskPin(NurMarketKassa.Services.AppMode.IsOwner, OwnerStartupGate.KassaInstalledHere(), UserPreferences.Instance.AskOwnerPinOnKassaPc))
            {
                PosLogger.Log("Программа владельца на ПК с кассой: после автовхода запрошен PIN владельца.", "SECURITY");
                splash.SuspendSlowNotice(); // 2026-11-06 (Л4-19): ждём PIN, а не сервер — надпись «Сервер отвечает медленно» под окном PIN ложная
                var pinOk = false;
                try
                {
                    pinOk = result.Mode != AuthenticationMode.Offline && await ExpiredSaleGuard.AskOwnerPinAsync().ConfigureAwait(true);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    PosLogger.Log($"PIN владельца при запуске не проверен ({ex.GetType().Name}: {ex.Message}) — обычный вход.", "WARNING");
                }
                if (!pinOk)
                {
                    PosLogger.Log("PIN владельца при запуске не принят — показан экран входа с паролем.", "SECURITY");
                    NurMarketKassa.ViewModels.AuthViewModel.StartupLogin = result.Session.Login; // 2026-11-06 (Л4-19): после «Отмена» Email на экране входа уже подставлен
                    NurMarketKassa.ViewModels.AuthViewModel.StartupNotice = Tr.T("На этом ПК стоит касса — войдите с паролем владельца", "Бул ПКда касса бар — ээсинин сырсөзү менен кириңиз",
                        "A till is installed on this PC — sign in with the owner password", "Bu bilgisayarda kasa var — sahip şifresiyle girin", "Bu kompyuterda kassa o'rnatilgan — egasi paroli bilan kiring");
                    ShowLoginWindow(desktop, splash);
                    return;
                }
            }

            ApplyAuthenticatedSession(appSession, result);
            NurMarketKassa.App.SyncFromSession(appSession);
            PosCashboxId = appSession.ActiveTerminal;

            // Разделение данных аккаунтов (AccountDataIsolation) здесь НЕ вызывается: на
            // автовходе компания ещё не загружена, а ключ по пользователю разрезал бы данные
            // одной компании между её кассирами. Оно произойдёт в MainWindow.InitializeApplicationAsync
            // сразу после CompanyInfoService.RefreshAsync — до любой продажи.
            AccountCatalogIsolation.PrepareForAuthenticatedUser("", appSession.CurrentUserId);
            AuditDb.LogEvent(
                "auth",
                "auto_login",
                new { mode = result.Mode.ToString(), userId = appSession.CurrentUserId },
                appSession.CurrentUserId);
            // 2026-11-27: кассир с QR-бейджем вошёл автовходом — его вход сохраняется для входа по QR (и когда придёт список бейджей).
            if (!NurMarketKassa.Services.AppMode.IsOwner)
                CashierBadgeVault.StartAutoRemember(AppHost.Services.GetRequiredService<IAuthSessionManager>());
            AppHost.Services.GetRequiredService<SyncService>().Start();
            NurMarketKassa.Services.Lan.LanSyncService.Instance.Start();

            // 2026-12-10 (скорость запуска Android): запрос компании (подписка, тариф) уходит на сервер ДО создания окна кассира — окно строится ~2 с, ответ приходит за это время;
            // окно потом берёт готовый результат (CompanyInfoService.StartupPrefetch), а не начинает запрос после своего создания. Только Android; Windows и Linux — как раньше.
            if (OperatingSystem.IsAndroid() && !NurMarketKassa.Services.AppMode.IsOwner && !AppHost!.Services.GetRequiredService<IAutonomousAuthService>().IsCurrentSessionAutonomous)
                CompanyInfoService.StartupPrefetch = CompanyInfoService.RefreshAsync(AuthApi, ShutdownCts.Token, startup: true);
            // 2026-12-20: для режима --owner в журнал пишется «окно владельца», а не «окно кассира»
            var shellName = NurMarketKassa.Services.AppMode.IsOwner ? "окна владельца" : "окна кассира";
            NurMarketKassa.Services.StartupMark.Step("перед созданием " + shellName);
            var mainWindow = ResolveMainShell();
            NurMarketKassa.Services.StartupMark.Step((NurMarketKassa.Services.AppMode.IsOwner ? "окно владельца" : "окно кассира") + " создано");
            var shell = (IMainShell)mainWindow;
            var canOpen = await shell.InitializeApplicationAsync(null, ShutdownCts.Token);
            NurMarketKassa.Services.StartupMark.Step("InitializeApplicationAsync готов");
            if (!canOpen)
            {
                // 2026-11-30 (задача H): подписка истекла — не закрываем программу (раньше окно-«ошибка» и Shutdown, и так при каждом запуске: сохранённый вход
                // не стирался, до экрана входа не доходили), а показываем экран входа с понятным текстом. Данные и сохранённый вход на месте.
                if (NurMarketKassa.AvaloniaHost.Services.SubscriptionLoginGate.TakePending() is { } subscriptionNotice)
                {
                    shell.AbandonBeforeShow();
                    NurMarketKassa.ViewModels.AuthViewModel.StartupLogin = result.Session.Login;
                    NurMarketKassa.ViewModels.AuthViewModel.StartupNotice = subscriptionNotice;
                    ShowLoginWindow(desktop, splash);
                    return;
                }
                splash.Close();
                desktop.Shutdown();
                return;
            }

            desktop.MainWindow = mainWindow;
            shell.PlaceOnPrimaryScreen();
            mainWindow.Show();
            NurMarketKassa.Services.StartupMark.Step("mainWindow.Show вернулся");
            NurMarketKassa.Services.StartupMark.FirstWindowShown("автовход"); // 2026-11-05: замер старта (аудит скорости, 20.1)
            splash.Close();
        }
        catch (OperationCanceledException)
        {
            PosLogger.Log("Automatic startup authentication canceled (app closing).", "AUTH");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Automatic startup authentication failed: {ex}", "AUTH");
            // Если приложение уже закрывается (ShutdownCts), AppHost/desktop уничтожены —
            // показывать окно входа здесь означает обращаться к disposed-объектам.
            if (!ShutdownCts.IsCancellationRequested)
                ShowLoginWindow(desktop, splash);
        }
    }

    /// <summary>2026-09-10: см. вызов в CompleteAuthenticationStartupAsync. Возвращает true, если
    /// автономная сессия была продолжена (тогда MainWindow уже показан или приложение уже
    /// закрывается — вызывающий код должен просто return) — false означает "на этом ПК автономный
    /// режим не активен/не был последним входом", и обычный AutoLoginAsync должен выполняться как
    /// раньше, без каких-либо изменений.</summary>
    private static async Task<bool> TryAutoResumeAutonomousSessionAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        SplashWindow splash,
        IAppSession appSession)
    {
        // Программа владельца работает только с NurCRM: автономного (локального) входа у неё нет.
        if (NurMarketKassa.Services.AppMode.IsOwner)
            return false;

        var autonomous = AppHost!.Services.GetRequiredService<IAutonomousAuthService>();
        var (resumed, email, displayName) = autonomous.TryAutoResume();
        if (!resumed)
            return false;

        appSession.CurrentUserId = email;
        appSession.CurrentUserDisplayName = displayName;
        appSession.PosCashboxDisplayName = displayName;
        appSession.ActiveTerminal = null;
        appSession.IsOfflineBootstrap = true;
        appSession.OfflineBootstrapMessage = Tr.T("Автономный режим — работа без интернета.", "Автономдук режим — интернетсиз иштөө.", "Offline mode — working without internet.", "Çevrimdışı mod — internetsiz çalışma.", "Oflayn rejim — internetsiz ishlash.");

        NurMarketKassa.App.SyncFromSession(appSession);
        PosCashboxId = appSession.ActiveTerminal;
        IsOfflineBootstrap = true;
        OfflineBootstrapMessage = appSession.OfflineBootstrapMessage;

        // Ни CompanyInfoService.RefreshAsync, ни AccountCatalogIsolation.PrepareForAuthenticatedUser,
        // ни SyncService.Start() — все три про NurCRM, которого у автономного аккаунта нет (см. тот
        // же комментарий в LoginWindow.axaml.cs.OnLoginSuccess).
        var mainWindow = CreateMainWindow();
        var canOpen = await mainWindow.InitializeApplicationAsync(null, ShutdownCts.Token).ConfigureAwait(true);
        if (!canOpen)
        {
            splash.Close();
            desktop.Shutdown();
            return true;
        }

        desktop.MainWindow = mainWindow;
        mainWindow.PlaceOnPrimaryScreen();
        mainWindow.Show();
        NurMarketKassa.Services.StartupMark.FirstWindowShown("автономный вход"); // 2026-11-05: замер старта (аудит скорости, 20.1)
        splash.Close();
        return true;
    }

    private static void ApplyAuthenticatedSession(
        IAppSession appSession,
        AuthenticationResult result)
    {
        var authenticated = result.Session!;
        var offline = result.Mode == AuthenticationMode.Offline;

        appSession.CurrentUserId = authenticated.UserId;
        appSession.CurrentUserDisplayName = authenticated.DisplayName;
        appSession.ActiveTerminal = authenticated.BranchId;
        appSession.PosCashboxDisplayName = authenticated.DisplayName;
        appSession.IsOfflineBootstrap = offline;
        appSession.OfflineBootstrapMessage = offline
            ? Tr.T("Нет связи с сервером. Используются локальные данные.", "Сервер менен байланыш жок. Жергиликтүү маалыматтар колдонулууда.", "No connection to the server. Using local data.", "Sunucuyla bağlantı yok. Yerel veriler kullanılıyor.", "Server bilan aloqa yo'q. Mahalliy ma'lumotlar ishlatilmoqda.")
            : null;

        IsOfflineBootstrap = offline;
        OfflineBootstrapMessage = appSession.OfflineBootstrapMessage;
        CurrentUserId = authenticated.UserId;
    }

    /// <summary>Главное окно после входа: касса или программа владельца (см. AppMode). Три места
    /// входа — автовход, автономный вход и окно входа — берут окно только отсюда.</summary>
    internal static Window ResolveMainShell() =>
        NurMarketKassa.Services.AppMode.IsOwner
            ? GetRequiredService<OwnerShellWindow>()
            : CreateMainWindow();

    // 2026-12-28 (память): окно кассы — в своей области служб. Его модели (MainWindowViewModel, MainStatusViewModel) — transient IDisposable: корневой контейнер держал
    // каждую до выхода из программы, а с ними и закрытое окно кассы — после каждого «Выйти» и нового входа (новое окно в том же хосте) прежнее оставалось в памяти.
    internal static MainWindow CreateMainWindow()
    {
        var scope = AppHost!.Services.CreateScope();
        var window = scope.ServiceProvider.GetRequiredService<MainWindow>();
        window.Closed += (_, _) => scope.Dispose();
        return window;
    }

    private static void ShowLoginWindow(
        IClassicDesktopStyleApplicationLifetime desktop,
        SplashWindow splash)
    {
        // This is the only place in startup where LoginWindow is resolved.
        NurMarketKassa.Services.StartupMark.Step("перед созданием окна входа"); // 2026-12-12: замер старта до окна входа (Android, оптимизация памяти/скорости)
        var loginWindow = AppHost!.Services.GetRequiredService<LoginWindow>();
        desktop.MainWindow = loginWindow;
        loginWindow.Show();
        splash.Close();
        NurMarketKassa.Services.StartupMark.Step("окно входа показано");
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        var logDirectory = Path.Combine(
            NurMarketKassa.Services.AppPaths.Local,
            NurMarketKassa.Services.AppMode.DataFolderName,
            "Logs");
#if DEBUG
        const LogLevel minimumLogLevel = LogLevel.Debug;
#else
        const LogLevel minimumLogLevel = LogLevel.Information;
#endif
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.SetMinimumLevel(minimumLogLevel);
            builder.AddProvider(new SafeFileLoggerProvider(
                Path.Combine(logDirectory, "nurmarket-kassa.log"),
                minimumLogLevel));
        });

        services.AddSingleton<IDispatcher, AvaloniaDispatcher>();
        services.AddSingleton<ProductThumbService>();
        services.AddSingleton<ISettingsImagePicker, AvaloniaSettingsImagePicker>();
        // 2026-11-06: В4 АЛ-5 — osk.exe есть только в Windows; на Linux и Android — пустая служба.
        if (OperatingSystem.IsWindows())
            services.AddSingleton<IOperatingSystemKeyboardService, WindowsOperatingSystemKeyboardService>();
        else
            services.AddSingleton<IOperatingSystemKeyboardService, NullOperatingSystemKeyboardService>();
        services.AddSingleton<IAppSession, AvaloniaAppSession>();
        services.AddSingleton<IWindowService, AvaloniaWindowService>();
        services.AddSingleton<IDialogService, AvaloniaDialogService>();

        AvaloniaHostServiceRegistration.AddAuthInfrastructure(services);
        AvaloniaHostServiceRegistration.AddPosInfrastructure(services);
        MainViewModelRegistration.AddMainWindowViewModels(services);

        // ViewModels (host-local + shared)
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<LoginViewModel>();
        services.AddTransient<WarehouseViewModel>();

        // Windows / views
        services.AddTransient<LoginWindow>();
        services.AddTransient<MainWindow>();
        services.AddTransient<OwnerShellWindow>();
        services.AddTransient<CheckoutDialog>();
        services.AddTransient<AdminSupportWindow>();
        services.AddTransient<WarehouseWindow>();
        services.AddTransient<ShiftsHistoryWindow>();
        services.AddTransient<ShiftHistoryView>();
        services.AddTransient<ShiftSummaryView>();
        services.AddTransient<ServicesWindow>();
        services.AddTransient<SalesWindow>();
        services.AddTransient<AbcAnalysisWindow>();
        services.AddTransient<FinanceWindow>();
        services.AddTransient<IrregularReceiptsWindow>();
        services.AddTransient<ScalesPluWindow>();
        services.AddTransient<LogsAndErrorsWindow>();
        services.AddTransient<RemoteSupportWindow>();
        services.AddTransient<KnowledgeBaseWindow>();
        services.AddTransient<RestockSuggestionsWindow>();
        services.AddTransient<ClientsWindow>();
        services.AddTransient<PayDebtDialog>();
        services.AddTransient<CrmWebViewWindow>();
        services.AddTransient<PosSettingsWindow>();
        services.AddTransient<FilterWindow>();
        services.AddTransient<OpenShiftDialog>();
        services.AddTransient<CloseShiftDialog>();
        services.AddTransient<CashHistoryDialog>();
        services.AddTransient<ReturnSaleDialog>();
        services.AddTransient<ReturnLineReasonDialog>();
        services.AddTransient<ProductDetailDialog>();
        services.AddTransient<WeighedProductDialog>();
        services.AddTransient<OrderDiscountDialog>();
        services.AddTransient<DeferredCartsDialog>();
        services.AddTransient<ReceiptPreviewDialog>();
        services.AddTransient<FinanceDateRangeDialog>();
        services.AddTransient<NoStockDialog>();
        services.AddTransient<NewOperationDialog>();
        services.AddTransient<ShiftDetailsDialog>();
        services.AddTransient<ShiftActionsMenu>();
        services.AddTransient<PosAlertDialog>();
        services.AddTransient<PosConfirmDialog>();
        services.AddTransient<PaymentConfirmationDialog>();
        services.AddTransient<PrinterNotConnectedDialog>();
        services.AddTransient<SaleSuccessDialog>();
        services.AddTransient<PaymentStockBlockedDialog>();
        services.AddTransient<DeferredStockIssuesDialog>();
    }

    private static IAppSession? TryGetSession()
    {
        try { return AppHost?.Services.GetService<IAppSession>(); }
        catch (Exception ex)
        {
            PosLogger.Log($"Session resolution failed: {ex}", "WARNING");
            return null;
        }
    }
}
