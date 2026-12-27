using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Converters;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Main.Controls;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using ApiThrottle = NurMarketKassa.Services.Api.ApiThrottle; // 2026-10-30: «Сервер занят» (429), общий щит запросов
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels.Main;
using NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private readonly IAppSession _session;
    private readonly MainWindowHostBridge _hostBridge;
    private readonly ICashShiftService _cashShiftService;
    private readonly IShiftStateService _shiftStateService;
    private readonly IUserPrompts _prompts;
    private readonly IPermissionService _permissions;
    private readonly AvaloniaCustomerDisplayService _customerDisplay;
    private readonly PosHotkeyService _hotkeys = new();
    private readonly IBarcodeInputService _barcodeInputService;
    private readonly CancellationTokenSource _windowCts = new();
    // 2026-11-20: окно уже закрыто и _windowCts освобождён (закрытие по сигналу установщика, пока OnLoaded стоял на await) — Token брать нельзя.
    private volatile bool _windowDisposed;
    private readonly ApplicationStateService _applicationStateService = new();

    private bool _appInitialized;

    private static int _startupsInProgress;

    /// <summary>2026-11-21: сколько окон кассы сейчас выполняют запуск (вход в смену, компания, каталог). Для сквозных тестов окон: закрытое окно прежнего теста доделывает запуск в фоне —
    /// следующий тест дожидается нуля (вместе с CatalogPanelViewModel.ActiveLoads), иначе чужой запуск переписывает общий каталог. В программе не используется.</summary>
    public static int StartupsInProgress => Volatile.Read(ref _startupsInProgress);
    private bool _whatsNewShown;
    private bool _allowMainWindowClose;
    private bool _abandonedBeforeShow; // 2026-11-30 (задача H): окно закрыто, не показавшись, — состояние кассы не сохраняем (оно ещё не загружалось)
    private bool _closeFlowActive;
    private decimal? _shiftCashBalance;
    private ShiftBalanceHelper.ShiftTotals? _shiftTotals;
    private double _lastLoggedCatalogWidth = -1;
    private bool _subscriptionMonitorStarted;
    private bool _subscriptionExpiryHandled;
    private bool _offlineGraceMonitorStarted;
    private bool _offlineGraceExceededHandled;
    private static readonly TimeSpan OfflineGraceCheckInterval = TimeSpan.FromMinutes(15);
    private DateTimeOffset? _lastSubscriptionAlertAt;
    private DateTimeOffset? _lastSubscriptionServerSyncAt;
    private static readonly TimeSpan SubscriptionAlertInterval = TimeSpan.FromMinutes(15);
    /// <summary>Локальный пересчёт отсчёта (дата минус текущее время) — дешёвый, без сети,
    /// поэтому тикает часто. Обращение к серверу происходит отдельно и гораздо реже —
    /// см. SubscriptionServerSyncIntervalNormal/Urgent.</summary>
    private static readonly TimeSpan SubscriptionCheckInterval = TimeSpan.FromSeconds(15);
    /// <summary>Ниже этого порога до конца подписки периодические модалки уступают место
    /// постоянному отсчёту в статус-баре (MainStatusViewModel.SubscriptionCountdownText) —
    /// не дублируем предупреждение двумя разными UI одновременно.</summary>
    private static readonly TimeSpan SubscriptionModalCutoff = TimeSpan.FromHours(3);
    /// <summary>Ниже этого порога до конца подписки — "постоянная синхронизация" с сервером
    /// (SubscriptionServerSyncIntervalUrgent), чтобы факт оплаты (продление даты) подхватился
    /// быстро и предупреждение исчезло без ожидания следующего входа в кассу.</summary>
    private static readonly TimeSpan SubscriptionServerSyncUrgentThreshold = TimeSpan.FromHours(1);
    private static readonly TimeSpan SubscriptionServerSyncIntervalNormal = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SubscriptionServerSyncIntervalUrgent = TimeSpan.FromSeconds(20);
    private double _lastLoggedCartWidth = -1;

    private ColumnDefinition CatalogColumn => MainContentGrid.ColumnDefinitions[0];
    private ColumnDefinition CartColumn => MainContentGrid.ColumnDefinitions[2];
    /// <summary>Parameterless ctor required by Avalonia XAML runtime loader / designer.</summary>
    public MainWindow() : this(
        ResolveService<MainWindowViewModel>(),
        ResolveService<IAppSession>(),
        ResolveService<MainWindowHostBridge>(),
        ResolveService<ICashShiftService>(),
        ResolveService<IShiftStateService>(),
        ResolveService<IUserPrompts>(),
        ResolveService<AvaloniaCustomerDisplayService>())
    {
    }

    private static T ResolveService<T>() where T : notnull
    {
        var sp = App.AppHost?.Services
            ?? throw new InvalidOperationException($"{typeof(T).Name} requires running AppHost DI.");
        return sp.GetRequiredService<T>();
    }

    public MainWindow(
        MainWindowViewModel viewModel,
        IAppSession session,
        MainWindowHostBridge hostBridge,
        ICashShiftService cashShiftService,
        IShiftStateService shiftStateService,
        IUserPrompts prompts,
        AvaloniaCustomerDisplayService customerDisplay)
    {
        RegisterAccessibleButtonNames();
        _viewModel = viewModel;
        _session = session;
        _hostBridge = hostBridge;
        _cashShiftService = cashShiftService;
        _shiftStateService = shiftStateService;
        _prompts = prompts;
        _permissions = ResolveService<IPermissionService>();
        _customerDisplay = customerDisplay;
        _barcodeInputService = ResolveService<IBarcodeInputService>();
        _hostBridge.Window = this;
        WireDialogBridge();

        NurMarketKassa.Services.StartupMark.Step("MainWindow: ctor начат");
        InitializeComponent();
        // 2026-12-11: модуль куплен/отключён при открытой кассе — меню смены («X-отчёт», «Внесение / изъятие») и «Экран покупателя» в меню «⋯» обновляются без перезапуска.
        Action modulesRefresh = () => Dispatcher.UIThread.Post(() =>
        {
            ApplyHeaderMoreItems();
            if (_session is not null)
                ApplyShiftPill();
        });
        FuncModules.Changed += modulesRefresh;
        TariffGate.PacksChanged += modulesRefresh;
        Closed += (_, _) => { FuncModules.Changed -= modulesRefresh; TariffGate.PacksChanged -= modulesRefresh; };
        ApplyHeaderMoreItems();
        NurMarketKassa.Services.StartupMark.Step("MainWindow: InitializeComponent готов");
        // 2026-12-10: боковое меню — не в разметке (см. SideMenuLayer в MainWindow.axaml): Windows и Linux создают его сразу, как раньше; Android — отложенно.
        if (!OperatingSystem.IsAndroid())
            EnsureSideMenuView();
        SideMenuLayer.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && SideMenuLayer.IsVisible)
                EnsureSideMenuView(); // меню открыли раньше, чем оно создалось в простое
        };
        // 2026-10-23 (аудит Б-9): заголовок системной рамки — цветом темы кассы.
        NurMarketKassa.AvaloniaHost.Services.WindowChrome.Apply(this);
        DataContext = _viewModel;
        HookTrainingMode(); // 2026-11-19 (Н-1): полоса учебного режима и пункты меню «Помощь» — сразу при создании окна
        // 2026-10-23 (аудит, круг 5): узкая шапка — по ширине самой шапки (Bounds), а не по экрану.
        KassaHeaderBar.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty)
                UpdateHeaderNarrow();
        };
        // 2026-10-30: содержимое шапки могло стать шире окна (длинное название кассы, большая сумма, крупный шрифт) — страховка ниже.
        KassaHeaderBar.LayoutUpdated += (_, _) => UpdateHeaderNarrow();
        // 2026-10-30 (приёмка 1.17.65, блокер 1): жёсткие минимумы колонок 470 + 490 шире окна при масштабе Windows 150 % — правая панель уходила за край.
        MainContentGrid.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty)
                FitColumnMinimums();
        };
        // 2026-11-01 (аудит «10 из 10», Д-07): окно ниже 640 (моноблок 1024×600) — класс "shortscreen": чек плотнее, видно больше строк (стили в BasketPanelView).
        SizeChanged += (_, _) => UpdateShortScreen();
        CatalogGridSplitter.PointerReleased += OnCatalogGridSplitterPointerReleased;
        CatalogColumn.PropertyChanged += OnCatalogColumnPropertyChanged;
        CartColumn.PropertyChanged += OnCartColumnPropertyChanged;
        // 2026-10-04, Android: экран поворачивается вместе с телефоном — вертикально каталог над чеком.
        if (OperatingSystem.IsAndroid())
            SizeChanged += (_, _) => ApplyPortraitLayout();
        RestoreApplicationState();
        ApplyMarketSphereToCatalog(fromSettings: false);
        MarketSpheres.Changed += OnMarketSphereChanged;
        Tr.LanguageChanged += OnLanguageChangedShiftBalance; // 2026-11-01 (Д-4): «Касса: X сом» пересчитывается при смене языка
        TariffGate.PacksChanged += OnPacksChangedHeaderCash; // 2026-12-07: «Сумма кассы наверху» включают в Маркетплейсе — без перезапуска
        PosDataEvents.SalesChanged += OnPosDataChangedShiftBalance; // 2026-11-01 (живая проверка 1.17.72): поправка ящика после возврата долгового чека → шапка сразу, без F5
        _viewModel.Catalog.StateChanged += OnViewModelStateChanged;
        _viewModel.Basket.StateChanged += OnViewModelStateChanged;
        // 2026-10-04: оплата проведена — состояние на диск сразу, без задержки 0,4 с (иначе после сбоя сразу
        // за оплатой касса восстанавливала оплаченный чек). SaveDebounced с 0 отменяет и прежнюю отложенную запись.
        _viewModel.Basket.PaymentCommitted += (_, _) => _applicationStateService.SaveDebounced(CaptureApplicationState, 0);
        _viewModel.Basket.ShiftDesyncDetected += OnShiftDesyncDetected;
        // 2026-12-17 («Нур маркет»: сервер всю ночь и день отказывал фоновой отправке «смена закрыта», кассир не знал): отказ из очереди чеков тоже помечает смену закрытой и просит открыть её.
        ShiftQueueGate.ClosedByServer -= OnQueueShiftClosedByServer;
        ShiftQueueGate.ClosedByServer += OnQueueShiftClosedByServer;
        // 2026-12-26 (логи сервера, п. 2): сервер отказал внесению/изъятию (403 «нет права «Менять: кассы»», shift_closed) — кассир видит, что операция не записана.
        ShiftCashFlowSync.RefusalNotice -= OnCashFlowRefused;
        ShiftCashFlowSync.RefusalNotice += OnCashFlowRefused;
        _viewModel.Basket.EnsureShiftBeforePayment = EnsureShiftBeforePaymentAsync;
        // 2026-12-26 (аудит кассы, п.4 и п.8): запреты «по часам» и «18+» — ещё раз перед оплатой; после оплаты подтверждения этого чека забываются.
        _viewModel.Basket.ConfirmRestrictionsBeforePayment = ConfirmSaleRestrictionsBeforePaymentAsync;
        _viewModel.Basket.CheckoutSucceeded += (_, _) => SaleRestrictionGuard.ForgetReceipt(_restrictionPaidCartId);
        // 2026-12-23 (решение владельца): «Продать по PIN владельца» после отказа «не хватает товара» — тот же PIN, что у старого чека и просрочки (окно — на UI-потоке).
        // 2026-12-23 (ответ бэкенда #0019a): токен принятого PIN — для X-Confirm-Token повтора этого чека (OwnerPinConfirm; корзина забывает его сразу после повтора).
        _viewModel.Basket.AskOwnerPin = reason => Dispatcher.UIThread.InvokeAsync(async () =>
        {
            // 2026-12-26 (логи сервера): 400 pin_not_set в окне — текст для продажи в минус, ввод выключается.
            var ok = await ExpiredSaleGuard.AskOwnerPinAsync(reason: reason, notSetText: ServerErrorCodes.OwnerPinNotSetForMinusText());
            OwnerPinConfirm.Set(ok ? ExpiredSaleGuard.LastPinToken : null);
            return ok;
        }); // 2026-12-23 (аудит №4, У-1): вопрос — в окне PIN
        // 2026-12-26 (логи сервера: 400 pin_not_set): перед окном PIN — has_pin из users/auth/pin/settings/; PIN не задан — окно не показываем.
        _viewModel.Basket.OwnerPinIsSet = () => App.GetRequiredService<SyncService>().OwnerPinIsSetAsync();
        // 2026-10-04: скан QR клиента NurCRM, а клиента нет в базе — окно «Новый клиент» с телефоном.
        _viewModel.Basket.OfferNewClientFromQr = OfferNewClientFromQrAsync;
        _viewModel.Basket.CheckoutSucceeded += OnCheckoutSucceeded;
        // 2026-10-28: «Обновить» (⟳ / F5) заодно сверяет смену с сервером и обновляет «Касса: N» (корзину не трогает).
        _viewModel.RefreshShiftAsync = async () =>
        {
            await CheckShiftOnServerAsync(force: true).ConfigureAwait(true);
            await RefreshShiftBalanceQuietAsync().ConfigureAwait(true);
        };
        // 2026-10-29: та же сверка смены — шаг SyncCenter.ForceSyncAllAsync (общая «Обновить»).
        SyncCenter.ShiftRefresher = _ => Dispatcher.UIThread.InvokeAsync(() => _viewModel.RefreshShiftAsync?.Invoke() ?? Task.CompletedTask);
        // 2026-11-01 (К-03, приёмка): закрытие офлайн-смены, уже переданной серверу, сначала досылает её внесения/изъятия (CashShiftService).
        CashShiftService.CashOperationsFlusher = (realShiftId, _) => ShiftCashFlowSync.FlushForCloseAsync(realShiftId);
        // 2026-11-01 (К-02, code-review): офлайн-смена передана серверу автоматически — кассир видит плашку, а не молчаливый фон.
        ShiftStateService.OfflineShiftHandedToServer -= OnOfflineShiftHandedToServer;
        ShiftStateService.OfflineShiftHandedToServer += OnOfflineShiftHandedToServer;
        // 2026-11-02 (К3-06, К2-15): сообщения сверки смены (вчерашняя смена закрыта в фоне; касса переключена на смену с другой кассы).
        _shiftNoticeTarget = this;
        ShiftStateService.ShiftNotice -= OnShiftNotice;
        ShiftStateService.ShiftNotice += OnShiftNotice;
        // 2026-11-06 (аудит Этапа 2, Н-2): касса открылась на данных прежней компании, а поздний ответ сервера — другая компания: просим перезапустить, пока не смешались продажи.
        CompanyInfoService.OtherCompanyDetected -= OnOtherCompanyDetected;
        CompanyInfoService.OtherCompanyDetected += OnOtherCompanyDetected;
        // 2026-10-29 (скорость синхронизации): режим окна и «есть товары в чеке» — для адаптивного опроса ленты (3 с / 8 с / 30–60 с).
        NurMarketKassa.AvaloniaHost.Services.SyncActivityWatcher.Attach(this, _viewModel.Basket, () => _viewModel.Basket.HasItems);
        // 2026-11-11 (доступы «с сайта»): владелец поменял доступы на сайте или в программе владельца — меню кассы по новым правам без перезапуска.
        PermissionRecheck.PermissionsChanged -= OnAccessChangedFromSite;
        PermissionRecheck.PermissionsChanged += OnAccessChangedFromSite;
        // 2026-10-20 (живой аудит кассы, К1–К3, К6): как заплатили — для суммы возврата и «Истории чеков» после возврата.
        _viewModel.Basket.CheckoutSucceeded += RememberSaleForReturns;
        // 2026-11-13: «Интерфейс кассира» отняли при открытом чеке — после продажи касса закрывается (см. EnforceCashierInterfaceRight).
        _viewModel.Basket.CheckoutSucceeded += (_, _) =>
        {
            if (_cashierRightLostWarned)
                DispatcherTimer.RunOnce(EnforceCashierInterfaceRight, TimeSpan.FromSeconds(2));
        };
        // 2026-10-20 (К12): оплата долга (в этой кассе, в программе владельца или на соседней кассе) — «Касса» в шапке сразу.
        PosDataEvents.ClientDebtChanged += OnClientDebtChangedRefreshBalance;
        // 2026-10-18, редизайн (этап 6): «Продажа прошла» — плашка внизу вместо окна (MainWindow.SaleDoneBar.cs).
        InitSaleDoneBar();
        ServerOutageMonitor.Recovered += OnServerRecovered;
        ServerOutageMonitor.QueueFlushed += OnQueueFlushed;

        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
        // 2026-10-30: сессия недействительна — одно окно «Сессия истекла. Войдите снова» (данные кассы остаются на месте).
        _sessionPrompt = NurMarketKassa.AvaloniaHost.Services.SessionExpiredPrompt.Attach(this, () => NavigateToLoginAsync());
        // 2026-11-06: заранее — «Через N ч вход истечёт» (refresh-токен живёт 7 суток от входа по паролю); не при чеке с товарами и не во время оплаты.
        _refreshExpiryPrompt = NurMarketKassa.AvaloniaHost.Services.RefreshExpiryPrompt.Attach(this, () => NavigateToLoginAsync(),
            () => _viewModel.Basket.HasItems || _viewModel.Basket.IsBusy);
        Screens.Changed += OnCashierScreensChanged;
        _barcodeInputService.BarcodeScanned += OnBarcodeScanned;
        // 2026-11-27 (вечер): QR-бейдж кассира — не в поиск и не в чек, а вопрос «Сменить кассира?» (CashierBadgeInputGuard и камера/телефон через чек).
        NurMarketKassa.AvaloniaHost.Services.CashierBadgeInputGuard.EnsureRegistered();
        _viewModel.Basket.CashierBadgeScanned += OnCashierBadgeScanned;
        AddHandler(PointerPressedEvent, OnGlobalPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(TextBox.TextChangedEvent, OnQuantityTextChanged, RoutingStrategies.Bubble); // 2026-11-01 (Р-4): штрихкод, установленный в поле количества целиком
        // Tunnel, а не обычный (Bubble) KeyDown="OnMainWindowKeyDown": пока фокус стоит на
        // каком-нибудь тулбарном Button (обычное состояние покоя), встроенная в Avalonia
        // директивная навигация по стрелкам перехватывает Up/Down/Left/Right раньше, чем
        // событие успевает добубниться до окна — Tunnel гарантированно срабатывает первым.
        AddHandler(KeyDownEvent, OnArrowKeyTunnel, RoutingStrategies.Tunnel);
        // 2026-10-20: Enter готового скана — сканеру, раньше «Оплаты» и кнопки с фокусом (см. OnScanEnterTunnel).
        AddHandler(KeyDownEvent, OnScanEnterTunnel, RoutingStrategies.Tunnel);
        InstallRememberedSearchSelection(); // 2026-12-03: «Запомнить последний поиск»
        InstallPopupScanHook();
        // 2026-09-16, тоже Tunnel и по той же причине: если фокус остался внутри списка
        // каталога (обычное дело после клика мышкой по плитке товара — фокус оседает на кнопке
        // плитки, потомке ListBox'а), у ListBox'а уже есть СВОЙ Bubble-обработчик Enter
        // (ProductsList_KeyDown — добавляет/повышает количество выделенного товара) и он
        // срабатывает раньше, чем событие добубнится до окна, помечая его Handled — до
        // OnMainWindowKeyDown оно уже не доходит. Из-за этого "Оплатить по Enter" не работал,
        // а вместо этого просто прибавлялось количество товара (репорт пользователя). Tunnel
        // гарантированно выполняется раньше любого Bubble-обработчика внутри окна.
        // 2026-09-27: здесь же — все действия на одиночных клавишах (Настройки → Клавиши):
        // оплата (Enter), добавить товар (Num +), убавить/убрать (Num −).
        AddHandler(KeyDownEvent, OnPlainHotkeyTunnel, RoutingStrategies.Tunnel);
        // NOTE: the cart's +/- quantity buttons keeping keyboard focus after a click (so the
        // next scan's Enter re-fires them instead of completing) is now fixed narrowly at the
        // button level (Focusable="False" in BasketPanelView.axaml) instead of here. Two prior
        // attempts at a window-wide fix (tunneling all KeyDown; restoring focus after every
        // Button.Click) both broke the scanner more broadly than the bug they fixed — do not
        // reintroduce either without confirming real hardware still scans correctly afterward.

        ApplyFullscreenPreference();
        // 2026-10-30: окно кассы всегда целиком в рабочей области своего экрана (старый размер, другой монитор, масштаб Windows).
        NurMarketKassa.AvaloniaHost.Services.WindowFitGuard.Attach(this);
        // 2026-11-11 (жалоба «частое сворачивание — кривые кнопки, пол-окна»): после разворачивания (серия — один раз, через 150 мс) —
        // перерисовка окна и пересчёт колонок, низкого экрана и узкой шапки по настоящему размеру.
        NurMarketKassa.AvaloniaHost.Services.WindowRestoreGuard.Attach(this, () =>
        {
            FitColumnMinimums();
            UpdateShortScreen();
            UpdateHeaderNarrow();
        });
        // Масштаб — до показа окна: UiScaleHelper дождётся, пока окно окажется на экране, и
        // первый же кадр кассы будет подогнан под экран, а не в родных 1280×840.
        RefreshUiScale();
        _viewModel.Toolbar.UpdateThemeGlyph(UserPreferences.Instance.DarkTheme);
        NurMarketKassa.Services.StartupMark.Step("MainWindow: ctor готов");
    }

    private NurMarketKassa.AvaloniaHost.Views.Main.Controls.SideMenuView? _sideMenuView;

    /// <summary>2026-12-10: создать боковое меню ☰ (один раз). Android вызывает из простоя после показа окна кассира (AndroidIdleWarmup) или при первом открытии ☰.</summary>
    internal void EnsureSideMenuView()
    {
        if (_sideMenuView is not null)
            return;
        _sideMenuView = new NurMarketKassa.AvaloniaHost.Views.Main.Controls.SideMenuView
        {
            DataContext = _viewModel.SideMenu,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
        };
        SideMenuLayer.Children.Add(_sideMenuView);
    }

    /// <summary>False означает, что подписка NurCRM просрочена — вызывающий код обязан
    /// показать компании сообщение об оплате и НЕ показывать главное окно кассы.</summary>
    public async Task<bool> InitializeApplicationAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (_appInitialized)
            return true;

        // Разделы владельца в кассе — в автономном режиме и на тарифе «Старт» (см.
        // AppMode.ShowOwnerSectionsInKassa). С «Стандарта» они в программе «NurMarket Владелец»,
        // которая ставится вместе с кассой (ярлык — OwnerShortcuts; с 04.12.2026 ставить ли его, решает тариф: OwnerShortcutFlow).
        NurMarketKassa.Services.AppMode.OwnerSectionsInKassa =
            App.GetRequiredService<IAutonomousAuthService>().IsCurrentSessionAutonomous;
        // 2026-10-02: прокат (одежда и услуги). Залог приходуется в кассу смены — перед прокатом
        // открываем смену; стоимость проката — строкой «Прокат №…» в текущем чеке.
        _viewModel.SideMenu.NavigateRentalAction ??= () =>
        {
            var window = new NurMarketKassa.AvaloniaHost.Views.RentalsWindow(
                async () =>
                {
                    if (!_session.IsShiftOpen)
                        await OpenShiftAsync().ConfigureAwait(true);
                    return _session.IsShiftOpen;
                },
                (name, price) => _viewModel.Basket.AddCustomItem(name, price, 1, false));
            _ = window.ShowDialog(this);
        };
        // 2026-12-27 (утечка UI-прогона: статическое OpenRentals держало закрытое окно кассы): было «??=» — после смены кассира (новое окно) «Прокат» из «Ещё»
        // вёл в меню старого, закрытого окна. Теперь ставит каждое окно (действие берётся в момент нажатия) и снимает своё при закрытии.
        Action openRentals = () => _viewModel.SideMenu.NavigateRentalAction?.Invoke();
        NurMarketKassa.AvaloniaHost.Views.Main.Controls.BasketExtraActions.OpenRentals = openRentals;
        Closed += (_, _) =>
        {
            if (NurMarketKassa.AvaloniaHost.Views.Main.Controls.BasketExtraActions.OpenRentals == openRentals)
                NurMarketKassa.AvaloniaHost.Views.Main.Controls.BasketExtraActions.OpenRentals = null;
        };
        // 2026-11-13: «Ремонт и сервис» и «Trade-in / скупка» — подключаемые функции Маркетплейса (MainWindow.ServiceDesk.cs).
        _viewModel.SideMenu.NavigateRepairAction ??= NavigateRepair;
        _viewModel.SideMenu.NavigateTradeInAction ??= NavigateTradeIn;
        _viewModel.SideMenu.NavigateEstimateAction ??= NavigateEstimate; // 2026-11-19: «Смета»
        _viewModel.SideMenu.NavigatePartsOrdersAction ??= NavigatePartsOrders; // 2026-11-20: «Заказы под клиента» (Автозапчасти)
        // 2026-11-13 (Н-1): «Мастер первого запуска» и «Учебная продажа» в меню «Помощь» (MainWindow.Training.cs).
        _viewModel.SideMenu.NavigateFirstRunWizardAction ??= NavigateFirstRunWizard;
        _viewModel.SideMenu.NavigateTrainingSaleAction ??= NavigateTrainingSale;
        // 2026-10-17, редизайн (этап 4): журнал «Удалено из чека» — владельцу и администратору (как «Настройки»).
        _viewModel.SideMenu.NavigateCartRemovalsAction ??= () =>
        {
            if (!Authorize(PosPermissions.ViewSettings))
                return;
            // 2026-12-11 (схема «Старта»): журнал — платная плитка Маркетплейса; без покупки — окно с ценой, а не бесплатный обход через меню.
            if (!PaidTools.CardOpen(MarketplaceToolCards.CartRemovals))
            {
                MarketplaceToolCards.Open(MarketplaceToolCards.CartRemovals, this);
                return;
            }
            _ = PosDialogHost.ShowAsync(new CartRemovalsWindow(), this);
        };
        // 2026-12-04 (этап 1 «касса и программа владельца вместе»): «Доп. функции» (MainWindow.Extras.cs).
        _viewModel.SideMenu.NavigateExtrasAction ??= NavigateExtras;
        // 2026-10-02: «Оформить как прокат» из окна оплаты.
        _viewModel.Basket.RentalFromCart ??= async (items, clientId, clientName) =>
        {
            // Цена за сутки по умолчанию — сумма строк чека (у товара-услуги «Аренда…» это и есть цена суток).
            var perDay = Convert.ToDouble(CartTotalsCalculator.Calculate(ResolveCartService().Root).TotalDue);
            var dlg = new NurMarketKassa.AvaloniaHost.Views.NewRentalWindow(items, clientId, clientName, perDay);
            var created = await dlg.ShowDialog<NurMarketKassa.Services.Api.RentalDto?>(this).ConfigureAwait(true);
            return created is null ? null : (created, dlg.RentTotal);
        };
        // 2026-11-06 (аудит №5, Л4-09): оплату чека с прокатом отменили — кассир может отменить неоплаченный прокат (возврат без штрафа: вещи на склад, залог клиенту).
        _viewModel.Basket.CancelUnpaidRental ??= async rentalId =>
        {
            try
            {
                var done = await App.GetRequiredService<NurMarketKassa.Services.Api.RentalsApi>().ReturnAsync(rentalId, "ok", 0).ConfigureAwait(true);
                return done is not null;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Прокат: отмена неоплаченного не удалась ({NurMarketKassa.Services.Api.RentalsApi.Describe(ex)}).", "WARNING");
                return false;
            }
        };
        _viewModel.SideMenu.RefreshEntitlements();

        progress?.Report(Tr.T("Загрузка кассы...", "Касса жүктөлүүдө...", "Loading the till…", "Kasa yükleniyor...", "Kassa yuklanmoqda..."));

        if (AccountCatalogIsolation.RequireForcedCatalogSync)
            _viewModel.Catalog.StatusText = Tr.T("Требуется синхронизация каталога для нового пользователя.", "Жаңы колдонуучу үчүн каталогду синхрондоштуруу керек.", "Catalog sync is required for the new user.", "Yeni kullanıcı için katalog senkronizasyonu gerekiyor.", "Yangi foydalanuvchi uchun katalogni sinxronlash kerak.");

        progress?.Report(Tr.T("Загрузка профиля...", "Профиль жүктөлүүдө...", "Loading profile…", "Profil yükleniyor...", "Profil yuklanmoqda..."));
        // 2026-09-10: автономный (офлайн) режим — компании на сервере не существует вообще,
        // этот вызов раньше всё равно уходил в сеть при КАЖДОМ запуске (падал в catch ниже, не
        // ронял кассу, но тратил время на заведомо обречённый запрос и логировал лишнее
        // предупреждение). Тарифных ограничений (Старт/Стандарт) в автономном режиме тоже нет —
        // RefreshEntitlements не нужен, доступ и так полный (см. PermissionService).
        // 2026-09-12: IsCurrentSessionAutonomous, не OfflineModeHelper.UseLocalOperations — тот
        // же класс бага, что и с остатком кассы (см. ShiftStateService.RefreshAsync): обычный
        // аккаунт, просто начавший сессию без сети, не должен НАВСЕГДА пропускать эту попытку.
        if (!App.GetRequiredService<IAutonomousAuthService>().IsCurrentSessionAutonomous)
        {
            try
            {
                // 2026-11-03 (С-03): startup — свежую компанию окна входа не грузим второй раз, а при медленном сервере (8 с) открываемся с кэшем подписки.
                // 2026-12-10: на Android запрос компании уже начат до создания окна (App) — берём его результат; иначе — как раньше.
                var prefetch = CompanyInfoService.TakeStartupPrefetch();
                var subscription = prefetch is not null
                    ? await prefetch.ConfigureAwait(true)
                    : await CompanyInfoService.RefreshAsync(App.AuthApi, cancellationToken, startup: true).ConfigureAwait(true);
                NurMarketKassa.Services.StartupMark.Step("InitApp: компания получена");
                // Единственное место на пути автовхода, где компания уже известна: до сюда
                // касса ещё ничего не продала, поэтому разделить данные аккаунтов можно здесь.
                AccountDataIsolation.SwitchTo(CompanyInfoService.LastCompany?.Id);
                NurMarketKassa.Services.StartupMark.Step("InitApp: изоляция данных аккаунта переключена");
                await AccountDataIsolation.EnsureAccountDataLoadedAsync(progress, cancellationToken).ConfigureAwait(true); // 2026-10-29: «Загружаем данные аккаунта…» до открытия окна
                NurMarketKassa.Services.StartupMark.Step("InitApp: данные аккаунта загружены");
                // Тариф компании (Старт/Стандарт) становится известен только сейчас — без этого
                // пункт «Клиенты» в боковом меню остаётся видимым до первого его открытия
                // (2026-09-07, см. комментарий у SideMenuViewModel.CanViewClients).
                _viewModel.SideMenu.RefreshEntitlements();
                if (subscription != null && !ProceedPastSubscriptionCheck(subscription))
                    return false;
                // 2026-10-25, ТЗ «оприходование в фоне» (Q5): очередь приходов в фоне догружает незавершённое (после смены данных аккаунта).
                // 2026-11-30 (задача H): после проверки подписки — при отказе окно закрывается, не показав вопрос «Выйти / Подождать».
                NurMarketKassa.AvaloniaHost.Views.BackgroundReceiptsHost.Start();
            }
            catch (OperationCanceledException)
            {
                return true;
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Company profile unavailable during offline bootstrap: {ex}", "WARNING");
            }
        }

        NurMarketKassa.Services.StartupMark.Step("InitApp: компания и данные аккаунта готовы");
        progress?.Report(Tr.T("Обновление смены...", "Смена жаңыртылууда...", "Updating the shift…", "Vardiya güncelleniyor...", "Smena yangilanmoqda..."));
        // 2026-11-06 (шаг 14): каталог из локальной базы не зависит от смены — его тёплый старт идёт параллельно со сверкой смены (раньше после неё: −0,4…1 с на запуске).
        _viewModel.StartCatalogWarmup();
        await RefreshShiftStateAtStartupAsync(cancellationToken).ConfigureAwait(true);
        StartPhoneSalePrint(); // 2026-10-27, К-П1: печать чеков телефона на этой кассе (по умолчанию выключено)

        NurMarketKassa.Services.StartupMark.Step("InitApp: смена обновлена");
        progress?.Report(Tr.T("Подготовка рабочего места...", "Жумуш орду даярдалууда...", "Preparing the workstation…", "Çalışma alanı hazırlanıyor...", "Ish joyi tayyorlanmoqda..."));
        await _viewModel.InitializeAsync(cancellationToken).ConfigureAwait(true);
        NurMarketKassa.Services.StartupMark.Step("InitApp: ViewModel.InitializeAsync готов");

        // 2026-09-12: НАЙДЕН реальный источник дублирующего текста под жёлтым баннером каталога
        // — эта строка безусловно перетирала аккуратный StatusText, который только что выставил
        // CatalogPanelViewModel.RefreshCatalogAsync (вызванный чуть выше, из _viewModel.
        // InitializeAsync), сырым OfflineBootstrapMessage. Для автономного режима это давало
        // повторяющий жёлтый баннер текст "Автономный режим — работа без интернета." — кассир
        // специально просил его убрать. Для обычного (временно недоступного NurCRM) офлайна
        // сообщение остаётся — там оно несёт полезную причину простоя, которую сам каталог не
        // знает.
        if (!string.IsNullOrWhiteSpace(_session.OfflineBootstrapMessage)
            && !App.GetRequiredService<IAutonomousAuthService>().IsCurrentSessionAutonomous)
            _viewModel.Catalog.StatusText = _session.OfflineBootstrapMessage!;

        if (AccountCatalogIsolation.RequireForcedCatalogSync)
            AccountCatalogIsolation.ClearForcedCatalogSyncFlag();

        _appInitialized = true;
        // 2026-11-08: автоотметка «при входе в кассу» (режим включается в настройках; по умолчанию выкл).
        StaffAutoMark.OnLogin();
        ShowOperationsLockedNoticeIfDue(); // 2026-12-11: раздел «Операции» платный — плашка один раз
        ShowCustomerDisplayLockedNoticeIfDue(); // 2026-12-11: экран покупателя платный — плашка один раз
        ShowGraceNoticeIfDue(); // 2026-12-13: действующим клиентам «Старта» функции ещё 30 дней — плашка владельцу/администратору
        return true;
    }

    // ----------------------------------------------------------------
    //  Обработчики событий шапки и панели чека (MainWindow.axaml)
    // ----------------------------------------------------------------

    /// <summary>Переключение темы Light/Dark (иконка луны/солнца в шапке).</summary>
    private void ToggleTheme_Click(object? sender, RoutedEventArgs e) => ToggleTheme();

    /// <summary>Открытие смены (кнопка «🔓 Открыть смену» в шапке).</summary>
    private async void OpenShift_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await OpenShiftAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            PosLogger.Log("Open shift canceled.", "DEBUG");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 2026-12-24 (аудит кассы №13, О-9): как в CloseShift_Click — async void ловил только отмену, любая другая ошибка открытия смены
            // роняла процесс без объяснения. Теперь — в журнал и понятное сообщение кассиру (сырое сообщение исключения не показываем).
            PosLogger.Log($"Открытие смены не выполнено: {ex}", "ERROR");
            var shown = ServerOutageMonitor.UserText(ex);
            _prompts.ShowError(Tr.T(
                "Не удалось открыть смену: " + shown,
                "Сменаны ачуу мүмкүн болгон жок: " + shown,
                "Could not open the shift: " + shown,
                "Vardiya açılamadı: " + shown,
                "Smenani ochib bo'lmadi: " + shown));
        }
    }

    /// <summary>2026-12-24 (аудит кассы №11, п. 3, Д-3): кнопка «Войти заново» на плашке «Вход истекает через N ч» — тот же вопрос, что при закрытии смены
    /// (RefreshExpiryPrompt: подтверждение, затем окно входа; чек и корзины сохраняются).</summary>
    private void LoginExpiryRelogin_Click(object? sender, RoutedEventArgs e) =>
        NurMarketKassa.AvaloniaHost.Services.RefreshExpiryPrompt.OfferAsync(this, () => NavigateToLoginAsync()).FireAndForget("касса: «Войти заново» с плашки"); // ошибки — в журнал

    /// <summary>Закрытие смены (кнопка «🔒 Закрыть смену» в шапке).</summary>
    private async void CloseShift_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var wasOpen = _session.IsShiftOpen;
            await CloseShiftAsync().ConfigureAwait(true);
            // 2026-11-06: смена закрыта, вход истекает в ближайшие сутки — лучшее время войти заново (продажи и корзины сохранятся).
            if (wasOpen && !_session.IsShiftOpen)
                await NurMarketKassa.AvaloniaHost.Services.RefreshExpiryPrompt.OfferAsync(this, () => NavigateToLoginAsync()).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            PosLogger.Log("Close shift canceled.", "DEBUG");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 2026-12-18 (аудит оптимизации): async void ловил только отмену — любая другая ошибка закрытия смены убивала процесс без объяснения. Теперь — в журнал и сообщение кассиру.
            PosLogger.Log($"Закрытие смены не выполнено: {ex}", "ERROR");
            var shown = ServerOutageMonitor.UserText(ex); // понятный текст, сырое сообщение исключения кассиру не показываем
            _prompts.ShowError(Tr.T(
                "Не удалось закрыть смену: " + shown,
                "Сменаны жабуу мүмкүн болгон жок: " + shown,
                "Could not close the shift: " + shown,
                "Vardiya kapatılamadı: " + shown,
                "Smenani yopib bo'lmadi: " + shown));
        }
    }

    internal void ToggleTheme()
    {
        var app = Application.Current;
        if (app is null)
            return;

        // Текущее состояние берём из сохранённой настройки, а НЕ из app.ActualThemeVariant.
        // 2026-09-22, живой баг («при смене тёмного режима каталог и корзина остаются
        // тёмными»): ActualThemeVariant у Application расходится с реально применённой темой —
        // второе нажатие подряд вычисляло то же самое значение, что и первое, поэтому
        // RequestedThemeVariant переставлялся, а UserPreferences.DarkTheme не менялся. Дальше
        // часть кистей бралась из словаря нового варианта, а всё, что зависит от
        // prefs.DarkTheme (обои, тонировка, экран покупателя), оставалось от старого — экран
        // получался наполовину светлым, наполовину тёмным. UserPreferences.DarkTheme — то же
        // значение, по которому тема восстанавливается при запуске (App.axaml.cs), поэтому
        // переключатель и старт теперь не могут разойтись.
        var prefs = UserPreferences.Instance;
        var newIsDark = !prefs.DarkTheme;

        // 2026-09-21, живой баг («при переходе на светлую тему интерфейс ломается»): здесь
        // менялся ТОЛЬКО RequestedThemeVariant. Но акцентная тема (AccentThemeService) хранит
        // свои 22 кисти прямо в Application.Resources, а они перекрывают словарь темы — и после
        // переключения там оставались цвета, посчитанные для ПРЕДЫДУЩЕГО варианта: панели и
        // плитки оставались тёмными, текст становился тёмным по тёмному, цены — синими из
        // тёмной палитры. На «золотой» теме баг не проявлялся, потому что она снимает все
        // перекрытия и портиться нечему. App.ApplyTheme делает это правильно — переиспользуем
        // его вместо урезанной копии (он же синхронизирует экран покупателя).
        // Настройка меняется ДО применения: App.ApplyTheme по пути обновляет экран покупателя,
        // а тот берёт режим из prefs.DarkTheme — при обратном порядке он получал старое значение.
        prefs.DarkTheme = newIsDark;
        App.ApplyTheme(newIsDark);
        prefs.SaveToDisk();
        _viewModel.Toolbar.UpdateThemeGlyph(newIsDark);
        RefreshBackgroundWallpaper();
        WindowChrome.RepaintAll(); // 2026-10-23 (Б-9): заголовки окон — под новую тему (раньше в тёмной оставались белыми)
    }

    /// <summary>2026-09-15, по явной просьбе пользователя ("убери его, верни виртуальную
    /// клавиатуру Windows!") — свою FrmKeyboard пробовали как раз-таки замену системной osk.exe
    /// (см. историю правок этого метода), но пользователю она не подошла, нужна именно
    /// привычная клавиатура Windows. Возвращена системная osk.exe без собственной FrmKeyboard.</summary>
    internal void ToggleKeyboard()
    {
        // 2026-10-21 (пакет 6, п. 58): повторное нажатие «Клавиатура» закрывает открытую клавиатуру Windows (было — только
        // поднимало её наверх, закрыть можно было лишь крестиком osk).
        if (OperatingSystem.IsWindows() && WindowsOperatingSystemKeyboardService.TryCloseVisible())
            return;
        // 2026-12-03: своя клавиатура — то же правило: повторное нажатие прячет.
        if (OwnKeyboard.IsShown)
        {
            OwnKeyboard.Hide();
            return;
        }
        App.GetRequiredService<IOperatingSystemKeyboardService>().ShowSystemKeyboard();

        // 2026-09-30, «экранная клавиатура не работает»: без поля ввода в фокусе набранное на
        // клавиатуре Windows уходило в буфер сканера штрихкодов (OnKeyDown → _barcodeInputService)
        // и пропадало. Если кассир не выбрал поле — ставим курсор в поиск товара.
        if (FocusManager?.GetFocusedElement() is not TextBox)
            ActiveCatalogSurface?.FocusProductSearch();
    }

    /// <summary>Этап 7 бэклога "Доработки" ("Упрощение"): при неудачной проверке экрана
    /// покупателя — короткое сообщение с двумя кнопками ("Открыть настройки"/"Понятно") вместо
    /// обычного предупреждения, сразу ведущее в Настройки → Монитор, где это чаще всего и
    /// настраивается/чинится.</summary>
    internal void CheckCustomerDisplay()
    {
        if (!CustomerDisplayGate.Available)
            return; // 2026-12-11: не куплен «Касса Плюс»
        var result = _customerDisplay.TestSecondaryScreen(this);
        if (result.IsSuccess)
        {
            // 2026-10-21 (пакет 6, п. 56): «Экран покупателя открыт на …» — строкой под чеком, без окна, которое надо закрывать.
            _viewModel.Basket.CartMessage = result.Message;
        }
        else
        {
            var openSettings = PosConfirmDialog.Show(
                this,
                Tr.T("Экран покупателя", "Сатып алуучунун экраны", "Customer display", "Müşteri ekranı", "Xaridor ekrani"),
                result.Message,
                confirmText: Tr.T("Открыть настройки", "Жөндөөлөрдү ачуу", "Open settings", "Ayarları aç", "Sozlamalarni ochish"),
                cancelText: Tr.T("Понятно", "Түшүнүктүү", "Got it", "Anladım", "Tushunarli"));

            if (openSettings && Authorize(PosPermissions.ViewSettings))
            {
                var settingsWindow = App.GetRequiredService<PosSettingsWindow>();
                settingsWindow.NavigateToMonitor();
                settingsWindow.Show(this);
            }
        }

        Dispatcher.UIThread.Post(Activate, DispatcherPriority.Background);
    }

    // ---- 2026-11-01 (живая регрессия Р-4): штрихкод в поле количества — по накопленным цифрам и по «значение установлено целиком» ----
    private string _qtyScanDigits = "";
    private string _qtyScanBefore = "";
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBox, string> _qtyLastShortText = new();
    private string _quantityBoxBeforeScan = "";

    /// <summary>2026-10-04: наличные чеков офлайн-очереди, которых не было в остатке смены, когда
    /// его получили (см. OfflineQueueCash) — чтобы отправленные потом чеки не считались дважды.</summary>
    private OfflineQueueCashSnapshot _queueCashAtBalance = OfflineQueueCashSnapshot.Empty;

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        PlaceOnPrimaryScreen();
        // Сразу после переноса на основной экран, а не в конце метода, как раньше: ниже есть
        // модальное «Касса обновлена» (первый запуск после установки) и ожидания — всё это
        // время касса стояла без подгонки, в родных 100% (на 1024×768 при 125% — в 1,6 раза
        // крупнее экрана).
        RefreshUiScale();
        if (!_appInitialized)
        {
            Interlocked.Increment(ref _startupsInProgress);
            try
            {
                await InitializeApplicationAsync(null, _windowCts.Token).ConfigureAwait(true);
            }
            finally
            {
                Interlocked.Decrement(ref _startupsInProgress);
            }
        }

        // 2026-10-18, аудит доступов: без доступа «Интерфейс кассира» в кассу не пускаем — понятное сообщение
        // и окно входа. Ревью безопасности 18.10 (решение владельца): сохранённый вход НЕ стираем — после
        // включения доступа на сайте касса снова войдёт им (без связи — когда сохранённый вход узнает о доступе).
        if (!_permissions.HasPermission(PosPermissions.ViewCashier))
        {
            PosLogger.Log("Вход в кассу: нет доступа «Интерфейс кассира» — окно входа, сохранённый вход оставлен.", "AUTH");
            _prompts.ShowWarning(PermissionService.DeniedMessage(_permissions, PosPermissions.ViewCashier)); // 2026-11-13: при can_use_pos=false — «Работа на кассе»
            await NavigateToLoginAsync(keepSavedLogin: true).ConfigureAwait(true);
            return;
        }

        // 2026-11-08 (решение владельца «рабочее время сотрудника»): у кассира с включённым ограничением вход вне его времени — отказ с сообщением; у всех остальных
        // (по умолчанию ограничения нет) ничего не происходит. Дальше — слежение за концом рабочего времени и бездействием (MainWindow.WorkTime.cs).
        if (!await EnforceWorkTimeOnEntryAsync().ConfigureAwait(true))
            return;
        StartWorkTimeWatch();
        StartMidnightShiftWatch(); // 2026-11-28: автозакрытие смены в 23:59 (только «Продуктовый», только если было движение)
        StartOwnerShortcutWatch(); // 2026-12-04: ярлык программы владельца по тарифу (MainWindow.OwnerShortcut.cs)
        PhoneRequestBar.Released += RestoreScannerFocus; // 2026-12-05: «укажите номер телефона» — после кнопок фокус снова у сканера
        PhoneRequestBar.Start();
        ClientVersionBar.Released += RestoreScannerFocus; // 2026-12-17: «Вышла новая версия» — после кнопок фокус снова у сканера (проверка версии сама стартует при показе окна)
        AndroidIdleWarmup.Start(this); // 2026-12-10: боковое меню ☰ на Android создаётся в простое после показа окна (раньше — при запуске)

        // Здесь (а не в InitializeApplicationAsync) — окно уже гарантированно видимо и может
        // быть owner'ом диалога, независимо от того, был ли _appInitialized уже true к этому
        // моменту (LoginWindow может вызвать InitializeApplicationAsync до Show() этого окна).
        // Телеграм-бот владельца отвечает на команды, только пока касса включена: своего
        // сервера у программы нет, новые сообщения она спрашивает сама (getUpdates).
        // 2026-10-29 (аварийный аудит кассы, п. 7): при запуске база оказалась повреждена и заменена копией — кассир должен об этом знать.
        if (NurMarketKassa.Services.DatabaseService.TakeStartupNotice() is { Length: > 0 } dbNotice)
            _prompts.ShowWarning(dbNotice);
        StartTelegramBot();
        // 2026-09-30: бота могут подключить в программе владельца уже при открытой кассе, а команды
        // может держать программа владельца и потом закрыться — раз в минуту пробуем снова
        // (повторный вызов на работающем опросе ничего не делает).
        if (_telegramRetryTimer is null)
        {
            _telegramRetryTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _telegramRetryTimer.Tick += (_, _) => StartTelegramBot();
            _telegramRetryTimer.Start();
        }
        // 2026-11-05 (ревью волн 0–3, В1/С9): очередь оповещений «до утра» (например недостача при закрытии смены ночью) и накопленные подозрительные операции
        // досылает и касса — раньше это делала только программа владельца, и сообщение могло не прийти никогда. Файлы общие, повтора не будет.
        if (_shopAlertsFlushTimer is null)
        {
            _shopAlertsFlushTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
            _shopAlertsFlushTimer.Tick += (_, _) => _ = FlushShopAlertsQuietAsync();
            _shopAlertsFlushTimer.Start();
            FraudMonitor.StartDigest();
        }
        // 2026-10-22 (аудит новой сборки, П1): раз в 90 с сверяем смену с сервером (он мог закрыть её сам в 23:00).
        if (_shiftWatchTimer is null)
        {
            // 2026-10-29: раз в 30 с (было 90) — смена закрыта/«Касса: N» изменена на другом устройстве (внесение/изъятие у владельца) видны быстрее.
            _shiftWatchTimer = new DispatcherTimer { Interval = SyncCenter.ShiftWatchInterval };
            _shiftWatchTimer.Tick += (_, _) =>
            {
                // 2026-12-17 («Нур маркет»: касса не заметила закрытие смены ночью): компьютер «спал» (между тактами больше 3 минут) или наступила новая дата — сверяем смену с сервером сразу, принудительно,
                // до первой продажи; не ждём обычного такта, пауз и «тихого» режима. Сети после сна ещё может не быть — тогда сверка просто ничего не меняет, а обычные такты повторят её через 30 с.
                var tickNowUtc = DateTime.UtcNow;
                var woke = ShiftWatchWake.ShouldForceCheck(_lastShiftTickUtc, tickNowUtc, _lastShiftTickDate, DateTime.Now);
                _lastShiftTickUtc = tickNowUtc;
                _lastShiftTickDate = DateTime.Now.Date;
                if (woke)
                {
                    PosLogger.Log("Сторож смены: касса «проснулась» или наступила новая дата — сверяю смену с сервером.", "SHIFT");
                    CheckShiftOnServerAsync(force: true).FireAndForget("смена: проверка на сервере");
                    RefreshShiftAgeAsync().FireAndForget("смена: возраст смены");
                    return;
                }
                if (SyncCenter.ShouldPause())
                    return;
                // 2026-10-30 (оптимизация кассы, Б3): окно свёрнуто / нет ввода > 10 мин — ходим на сервер в 4 раза реже (каждый 4-й такт, 120 с);
                // кассир вернулся — сразу снова каждые 30 с.
                if (SyncCenter.IsQuiet() && (++_shiftQuietTicks & 3) != 0)
                    return;
                CheckShiftOnServerAsync().FireAndForget("смена: проверка на сервере");
                RefreshShiftAgeAsync().FireAndForget("смена: возраст смены"); // 2026-10-22 (смена 23 ч): тот же таймер, без второго
                // 2026-10-29: «Касса: N» с сервера — через такт (раз в минуту): запрос тихий, без окон, оплате не мешает.
                if (_session.IsShiftOpen && (++_shiftWatchTicks & 1) == 0)
                    RefreshShiftBalanceQuietAsync().FireAndForget("смена: обновление баланса");
            };
            RefreshShiftAgeAsync().FireAndForget("смена: возраст смены");
            _shiftWatchTimer.Start();
        }
        // 2026-10-01: один раз предложить перенести бота на сервер NurCRM (работает круглые сутки).
        ServerBotOffer.Schedule(this);
        // 2026-10-06, владелец: «новым клиентам при первом запуске спрашивать сферу маркета» — только на новой установке.
        _ = MarketSphereChoiceWindow.MaybeAskAsync(this);
        // 2026-11-21: слабый ПК (мало памяти/ядер) — один раз предложить режим слабого устройства (включается сразу, без перезапуска).
        _ = NurMarketKassa.AvaloniaHost.Services.WeakPcAdvisor.MaybeAskAsync(this);
        // 2026-12-02: одна строка о железе и режимах в журнал + сторож подвисаний интерфейса; вопрос «Это сенсорный экран?» (моноблок, где Windows видит палец как мышь).
        NurMarketKassa.AvaloniaHost.Services.DeviceDiagnostics.Start(this);
        _ = NurMarketKassa.AvaloniaHost.Services.TouchModeAdvisor.MaybeAskAsync(this);
        // 2026-11-13 (Н-1): учебный режим (полоса под шапкой) и мастер первого запуска — новому магазину с пустым каталогом, один раз; повторно — меню «Помощь».
        HookTrainingMode();
        _ = MaybeOfferFirstRunWizardAsync();

        // 2026-10-27 (приёмка 26.10, Д-5): экран покупателя открываем ДО модального окна «Касса обновлена» (оно держит этот метод,
        // пока его не закроют, и экран покупателя после обновления не появлялся); причина и итог — в журнал (CUSTOMER_DISPLAY).
        // Если окно кассы свёрнуто или не показано, повторяем при первой активации (Activated) — см. сторожа в сервисе.
        if (CustomerDisplayGate.Active) // 2026-12-11: не куплен «Касса Плюс» — окно не открывается (значение настройки не трогаем)
        {
            var result = _customerDisplay.OpenForSession(this, "запуск кассы");
            if (result.IsSuccess)
                Dispatcher.UIThread.Post(Activate, DispatcherPriority.Background);
            else
                _ = OfferExtendClonedDisplayAsync();
        }

        if (!_whatsNewShown)
        {
            _whatsNewShown = true;
            ShowWhatsNewIfUpdated();
        }

        // 2026-11-20 (журнал 09:53:31, Critical ObjectDisposedException): после await выше окно могли закрыть («Закрытие по сигналу системы/установщика»);
        // OnClosed освободил _windowCts — монитор подписки и офлайн-льготы запускать не для чего.
        if (_windowDisposed)
            return;
        if (!_subscriptionMonitorStarted)
        {
            _subscriptionMonitorStarted = true;
            // Стартовое предупреждение (если оно уже было показано в ProceedPastSubscriptionCheck
            // при входе) не должно сразу же повториться фоновым монитором — отсчёт 30 минут
            // начинается с этого момента.
            _lastSubscriptionAlertAt = DateTimeOffset.Now;
            _ = MonitorSubscriptionAsync(_windowCts.Token);
        }

        if (!_offlineGraceMonitorStarted)
        {
            _offlineGraceMonitorStarted = true;
            _ = MonitorOfflineGraceAsync(_windowCts.Token);
        }

        RefreshBackgroundWallpaper();
        RefreshLayoutMode();
    }

    private string _altLayoutId = "";

    private string _shiftAgeLine = "";

    /// <summary>2026-11-06 (шаг 32, 20.3): сколько запуск кассы ждёт сверку смены с сервером, если у этого кассира на ПК уже сохранена открытая смена (дальше окно открывается по ней, а сверка доделывается фоном).</summary>
    /// 2026-12-11 (аудит Android 11.12, п. 7.2): на Android сверка (0,9–1,9 с сети) не держит открытие окна вовсе — окно открывается по сохранённой смене сразу,
    /// а оплата дожидается итога сверки (PaymentStartupGate, до 8 с), поэтому деньги по устаревшей смене не уходят.
    private static readonly TimeSpan StartupShiftWait = OperatingSystem.IsAndroid() ? TimeSpan.Zero : TimeSpan.FromSeconds(2);

}
