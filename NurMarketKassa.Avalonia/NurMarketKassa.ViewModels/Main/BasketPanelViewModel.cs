using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Core.Domain;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels;

namespace NurMarketKassa.ViewModels.Main;

/// <summary>
/// Этот файл отвечает за панель чека на главном экране кассира:
/// строки корзины, пересчёт итогов, добавление по штрихкоду и управление текущим чеком.
/// </summary>
public sealed partial class BasketPanelViewModel : ViewModelBase, IDisposable
{
    public const int MaxOpenReceipts = 10;

    /// <summary>2026-09-17: скан промахнулся мимо локального кэша — прежде чем спросить сервер
    /// напрямую, ждём не дольше этого времени (короткий сетевой запрос не должен подвешивать
    /// сканирование на кассе при плохой связи).
    /// 2026-10-04: 4 → 2 с (требование владельца: действие кассира не ждёт сеть дольше 1–2 с;
    /// живой сервер находит товар по штрихкоду за доли секунды).</summary>
    private static readonly TimeSpan ServerBarcodeLookupTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Антидребезг: код, который сервер только что не нашёл, не переспрашиваем это
    /// время — иначе повторное сканирование одного и того же несуществующего штрих-кода долбило
    /// бы сервер на каждый скан.</summary>
    private static readonly TimeSpan ServerBarcodeMissTtl = TimeSpan.FromSeconds(45);
    private readonly Dictionary<string, DateTime> _serverBarcodeMissCache = new(StringComparer.Ordinal);

    private readonly ICartService _cart;
    private readonly IUserPrompts _prompts;
    private readonly IPosCheckoutService _checkout;
    private readonly IDeferredCartService _deferredCart;
    private readonly ICustomerDisplayService _customerDisplay;
    private readonly IWindowService _windowService;
    private readonly IDialogService _dialogService;
    private readonly IDispatcher _dispatcher;
    private readonly IPosCheckoutUiFlow? _checkoutUiFlow;
    private readonly IPermissionService? _permissions;
    private readonly Func<string, CatalogProductTileVm?>? _catalogLookup;
    /// <summary>(productId, salePackageId) → максимум для ЭТОЙ строки в её собственных единицах.
    /// Второй параметр обязателен: при поштучной продаже из пачки количество строки считается в
    /// штуках, а остаток каталога — в пачках, и без конвертации 10 штук сравнивались с «3 пачки»
    /// и молча обрезались до 3 (покупателю пробивали 3 вместо 10).</summary>
    private readonly Func<string, string?, double?>? _stockLimitLookup;
    private readonly Func<CatalogProductTileVm, string?, Task>? _addProductFromCatalog;
    private readonly Func<Task>? _openDeferredCarts;
    private readonly Func<Task>? _applyOrderDiscount;
    private readonly Func<CartLineItemVm, Task>? _reweighCartLine;
    private readonly Func<CartLineItemVm, Task>? _applyLineDiscount;
    private readonly IClientsApiService? _clientsApi;
    private readonly Action? _openPayDebt;
    private readonly Func<CatalogProductTileVm, double, Task>? _addWeighedProductWithKnownWeight;
    private readonly Action? _onCheckoutSuccess;
    private readonly Func<Task>? _addCustomItem;
    private readonly Func<string, Task>? _onBarcodeNotFound;

    /// <summary>Пополнение склада прямо из строки чека: id товара, нужное количество,
    /// весовой ли товар. true — склад пополнен и количество можно ставить.</summary>
    private readonly Func<string, double, bool, Task<bool>>? _replenishStock;

    private string _barcodeInput = "";
    private string _manualQuantity = "1";
    private string _activeReceiptTitle = Tr.T("Основной чек", "Негизги чек", "Main receipt", "Ana fiş", "Asosiy chek");
    private double _subtotal;
    private double _discount;
    private double _orderDiscount; // 2026-10-22 (аудит 1.17.59, П-В): скидка на чек отдельной строкой над «Итого»
    private double _total;
    private int _lineCount;
    private double _totalQuantity;
    private string _cartMessage = "";
    private bool _isBusy;
    private string _orderDiscountPercent = "";
    private string _orderDiscountSum = "";
    private string _activeSessionId = "";
    private string? _previousSessionId;
    private string? _paidSessionId;
    private string? _paidSessionPreviousId;
    private readonly List<OpenReceiptSession> _sessions = new();
    private bool _suppressTabRebuild;
    private bool _isMoreActionsVisible;
    private double? _lastCashReceivedForDisplay;
    private double? _lastChangeDueForDisplay;
    // 2026-10-26, владелец (второй монитор): сколько оплачено (безнал, смешанная, предоплата долга), экран показывает итог оплаты,
    // и номер сброса — чтобы поздний сброс прошлой оплаты не стёр показ следующей.
    private double? _lastPaidAmountForDisplay;
    private bool _customerDisplayShowsPayment;
    private int _customerDisplayResetVersion;
    private readonly List<string> _pendingInsufficientStockNotes = new();

    public BasketPanelViewModel(
        ICartService cart,
        IUserPrompts prompts,
        IPosCheckoutService checkout,
        IDeferredCartService deferredCart,
        ICustomerDisplayService customerDisplay,
        IWindowService windowService,
        IDialogService dialogService,
        IDispatcher dispatcher,
        Func<string, CatalogProductTileVm?>? catalogLookup = null,
        Func<string, string?, double?>? stockLimitLookup = null,
        IPosCheckoutUiFlow? checkoutUiFlow = null,
        Func<CatalogProductTileVm, string?, Task>? addProductFromCatalog = null,
        Func<Task>? openDeferredCarts = null,
        Func<Task>? applyOrderDiscount = null,
        Func<CartLineItemVm, Task>? reweighCartLine = null,
        Func<CartLineItemVm, Task>? applyLineDiscount = null,
        IPermissionService? permissions = null,
        IClientsApiService? clientsApi = null,
        Action? openPayDebt = null,
        Func<CatalogProductTileVm, double, Task>? addWeighedProductWithKnownWeight = null,
        Action? onCheckoutSuccess = null,
        Func<Task>? addCustomItem = null,
        Func<string, Task>? onBarcodeNotFound = null,
        Func<string, double, bool, Task<bool>>? replenishStock = null)
    {
        _cart = cart;
        _prompts = prompts;
        _checkout = checkout;
        _deferredCart = deferredCart;
        _customerDisplay = customerDisplay;
        _windowService = windowService;
        _dialogService = dialogService;
        _dispatcher = dispatcher;
        _catalogLookup = catalogLookup;
        _stockLimitLookup = stockLimitLookup;
        _checkoutUiFlow = checkoutUiFlow;
        _addProductFromCatalog = addProductFromCatalog;
        _openDeferredCarts = openDeferredCarts;
        _applyOrderDiscount = applyOrderDiscount;
        _reweighCartLine = reweighCartLine;
        _applyLineDiscount = applyLineDiscount;
        _permissions = permissions;
        _clientsApi = clientsApi;
        _openPayDebt = openPayDebt;
        _addWeighedProductWithKnownWeight = addWeighedProductWithKnownWeight;
        _onCheckoutSuccess = onCheckoutSuccess;
        _addCustomItem = addCustomItem;
        _onBarcodeNotFound = onBarcodeNotFound;
        _replenishStock = replenishStock;

        AddByBarcodeCommand = new RelayCommand(SubmitBarcodeInput, CanAddByBarcode);
        PayCommand = new AsyncRelayCommand(PayAsync, () => HasItems && !IsBusy);
        DeferCartCommand = new AsyncRelayCommand(DeferCartAsync, () => HasItems && !IsBusy && CanHoldReceipt); // 2026-12-11: не куплено «Долги Pro» — и по клавише не откладывается (служебный DeferCartAsync при выходе работает)
        HoldReceiptCommand = DeferCartCommand;
        DeleteReceiptCommand = new AsyncRelayCommand(DeleteActiveReceiptAsync, CanDeleteActiveReceiptCore);
        ClearCartCommand = new AsyncRelayCommand(ClearCartAsync, () => HasItems && !IsBusy);
        NewReceiptCommand = new RelayCommand(() => { if (!BlockedInTraining()) CreateNewReceipt(); }); // 2026-11-13 (Н-1): в учебном режиме чек один
        SelectReceiptTabCommand = new RelayCommand<ReceiptTabVm>(SelectReceiptTab, tab => tab != null && !tab.IsActive);
        RemoveLineCommand = new AsyncRelayCommand<CartLineItemVm>(RemoveLineAsync, line => line != null && !string.IsNullOrEmpty(line.ItemId));
        IncreaseQuantityCommand = new RelayCommand<CartLineItemVm>(IncreaseQuantity, CanChangeLineQuantity);
        DecreaseQuantityCommand = new RelayCommand<CartLineItemVm>(DecreaseQuantity, CanDecreaseLineQuantity);
        SetQuantityCommand = new RelayCommand<CartLineItemVm>(SetLineQuantity, CanChangeLineQuantity);
        // 2026-10-06 (О-03): «Размер» на строке — окно выбора размера показывает главное окно (ChangeVariantLine).
        ChangeVariantLineCommand = new AsyncRelayCommand<CartLineItemVm>(
            line => line != null && ChangeVariantLine != null ? ChangeVariantLine(line) : Task.CompletedTask,
            line => line != null && !string.IsNullOrWhiteSpace(line.VariantId) && !IsBusy);
        WeighLineCommand = new RelayCommand<CartLineItemVm>(WeighLine, line =>
            line is { IsWeight: true } && !string.IsNullOrEmpty(line.ItemId) && _reweighCartLine != null);
        LineDiscountCommand = new AsyncRelayCommand<CartLineItemVm>(ApplyLineDiscountAsync, line =>
            line != null && HasItems && !IsBusy && _applyLineDiscount != null);
        // 2026-10-03, клиент: «опт не только на весь чек, но и на сам товар — переключатель».
        WholesaleLineCommand = new RelayCommand<CartLineItemVm>(line => { if (DemandPriceRight()) ToggleWholesale(line); }, line => line is { CanWholesale: true } && !IsBusy); // 2026-11-01 (К2-06): оптовая цена — только с правом «Изменение цены»
        WholesaleAllCommand = new RelayCommand(ToggleWholesaleAll, () => HasItems && !IsBusy);
        IncreaseManualQuantityCommand = new RelayCommand(IncreaseManualQuantity);
        DecreaseManualQuantityCommand = new RelayCommand(DecreaseManualQuantity);
        ToggleMoreActionsCommand = new RelayCommand(() => IsMoreActionsVisible = !IsMoreActionsVisible);
        OpenDeferredCartsCommand = new AsyncRelayCommand(OpenDeferredCartsAsync, () => !IsBusy);
        OpenPayDebtCommand = new RelayCommand(() => { if (!BlockedInTraining()) _openPayDebt?.Invoke(); }); // 2026-11-13 (Н-1)
        ApplyOrderDiscountCommand = new AsyncRelayCommand(ApplyOrderDiscountAsync, () => HasItems && !IsBusy);
        AddCustomItemCommand = new AsyncRelayCommand(AddCustomItemAsync);
        // 2026-11-06 (аудит №5, Л5-09): быстрые товары идут тем же путём, что скан и каталог (_addProductFromCatalog окна): открытая смена, проверка просрочки
        // (ExpiredSaleGuard), взвешивание, остаток. Раньше команда вызывала AddProductFromCatalog напрямую и обходила «Запретить без PIN» для просроченного.
        AddQuickProductCommand = new AsyncRelayCommand<CatalogProductTileVm>(
            product => product != null ? AddFoundCatalogProductAsync(product) : Task.CompletedTask,
            product => product != null && !IsBusy);
        RefreshQuickProducts();
        // Каталог мог обновиться (синхронизация, отметка звёздочкой) — перечитываем.
        // 2026-10-27, аудит С-24: подписки на статические события — именованные, снимаются в Dispose (иначе при каждой смене
        // кассира прежняя модель чека оставалась жить и обрабатывала события).
        _catalogChanged = () => _dispatcher.InvokeAsync(RefreshQuickProducts);
        CatalogCacheService.CatalogChanged += _catalogChanged;
        // Быстрые товары можно отключить в Настройки → Экран (2026-09-28).
        _showQuickChanged = () => _dispatcher.InvokeAsync(() => OnPropertyChanged(nameof(HasQuickProducts)));
        UserPreferences.ShowQuickProductsChanged += _showQuickChanged;

        // Смена языка интерфейса: кнопка «Оплатить» и подписи строк чека собираются в коде (2026-09-07).
        _languageChanged = () => _dispatcher.InvokeAsync(() =>
        {
            OnPropertyChanged(nameof(PayButtonText));
            OnPropertyChanged(nameof(QuickProductsTitle)); // 2026-11-13 (Н-2)
            OnPropertyChanged(nameof(PendingQuantityText));
            OnPropertyChanged(nameof(SubtotalDisplay));
            OnPropertyChanged(nameof(DiscountDisplay));
            OnPropertyChanged(nameof(TotalDisplay));
            // Названия вкладок чеков («Основной чек», «Чек 2») тоже собираются в коде.
            RenameReceiptSessions();
            SyncLinesFromCart();
        });
        Tr.LanguageChanged += _languageChanged;
        ReturnPreviousReceiptCommand = new AsyncRelayCommand(RestoreLastHeldReceiptAsync, () => !IsBusy && HasHeldReceipts);
        RestoreLastHeldReceiptCommand = ReturnPreviousReceiptCommand;

        EnsureCartInitialized();
        EnsurePrimarySession();
        Lines.CollectionChanged += (_, _) => NotifyLineState();
        // 2026-10-01, «Умная допродажа»: чек изменился — подбираем подсказку «С этим часто берут».
        Lines.CollectionChanged += (_, _) => ScheduleUpsell();
        AcceptUpsellCommand = new AsyncRelayCommand(AcceptUpsellAsync, () => _upsell != null && !IsBusy);
        SkipUpsellCommand = new RelayCommand(SkipUpsell, () => _upsell != null);
        _upsellChanged = () => _dispatcher.InvokeAsync(ScheduleUpsell);
        UserPreferences.UpsellEnabledChanged += _upsellChanged;
        // 2026-12-11: модуль «Долги Pro» куплен/отключён — «Отложить» и «Список отлож.» появляются/пропадают без перезапуска.
        _parkedAccessChanged = () => _dispatcher.InvokeAsync(NotifyHeldReceiptsChanged);
        FuncModules.Changed += _parkedAccessChanged;
        TariffGate.PacksChanged += _parkedAccessChanged;
        // 2026-12-03: чек фоновой отправки проведён сервером — плашка «Продажа прошла» получает id продажи (копия чека — с номером и QR).
        _backgroundSent = (entryId, saleId) => _dispatcher.Post(() =>
        {
            if (LastSale is { QueueEntryId: { } queued } last && string.Equals(queued, entryId, StringComparison.Ordinal))
                LastSale = last with { SavedOffline = false, SaleId = saleId ?? last.SaleId };
        });
        BackgroundCheckoutNotice.Sent += _backgroundSent;
        UpdateCartTotals();
        RebuildReceiptTabs();
    }

    private readonly Action _catalogChanged;
    private readonly Action _showQuickChanged;
    private readonly Action _languageChanged;
    private readonly Action _upsellChanged;
    private readonly Action _parkedAccessChanged;
    private readonly Action<string, string?> _backgroundSent;
    private int _disposed;

    /// <summary>2026-10-27 (С-24): отписка от статических событий — модель чека больше не нужна (смена кассира, выход на вход).</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        CatalogCacheService.CatalogChanged -= _catalogChanged;
        UserPreferences.ShowQuickProductsChanged -= _showQuickChanged;
        Tr.LanguageChanged -= _languageChanged;
        UserPreferences.UpsellEnabledChanged -= _upsellChanged;
        FuncModules.Changed -= _parkedAccessChanged;
        TariffGate.PacksChanged -= _parkedAccessChanged;
        BackgroundCheckoutNotice.Sent -= _backgroundSent;
    }

    public event EventHandler? StateChanged;

    /// <summary>Сервер отклонил оплату, сославшись на то, что смена не открыта — а локальный
    /// индикатор в шапке (простой флаг "есть ли сохранённый ID смены", без сверки с сервером)
    /// продолжает показывать её открытой. Смена могла открыться офлайн (получила временный ID,
    /// о котором сервер не знает) либо быть закрытой удалённо. MainWindow подписывается и
    /// поправляет локальное состояние/тулбар той же логикой, что и обычное закрытие смены.</summary>
    public event EventHandler? ShiftDesyncDetected;

    /// <summary>Вызывается перед оплатой (на UI-потоке). Если смены нет — окно кассы сверяется с
    /// сервером и при необходимости открывает смену; false — платить нельзя.</summary>
    public Func<Task<bool>>? EnsureShiftBeforePayment { get; set; }

    /// <summary>Оплата прошла (на UI-потоке). Окно кассы по нему подтягивает остаток смены.</summary>
    public event EventHandler? CheckoutSucceeded;

    /// <summary>2026-10-18, ревью этапа 6: последняя проведённая продажа (для плашки «Продажа прошла» и «Печать
    /// копии»). Заполняется на UI-потоке прямо перед <see cref="CheckoutSucceeded"/>.</summary>
    public LastSaleInfo? LastSale { get; private set; }

    /// <summary>2026-10-04: оплата проведена, корзина уже новая — состояние кассы нужно записать на диск
    /// немедленно (вызывается на UI-потоке, раньше окна «Платёж принят»).</summary>
    public event EventHandler? PaymentCommitted;

    public ObservableCollection<CartLineItemVm> Lines { get; } = new();
    public ObservableCollection<ReceiptTabVm> ReceiptTabs { get; } = new();

    /// <summary>Избранные товары — показываются в правой панели, пока чек пуст.
    ///
    /// До этого половина экрана при пустой корзине была занята рисунком тележки и подписью
    /// «Выберите товар слева». Кассир и так знает, что делать; а вот товары, которые он пробивает
    /// каждый день, стоило положить под руку — их отмечают звёздочкой в каталоге.</summary>
    public ObservableCollection<CatalogProductTileVm> QuickProducts { get; } = new();

    public bool HasQuickProducts => UserPreferences.Instance.ShowQuickProducts && QuickProducts.Count > 0;

    private bool _quickProductsAreFrequent;

    /// <summary>2026-11-13 (Н-2): заголовок блока в пустом чеке — «Быстрые товары» (отмечены ★) или «Частые товары» (избранного нет — по продажам этой кассы).</summary>
    public string QuickProductsTitle => _quickProductsAreFrequent
        ? Tr.T("Частые товары", "Көп сатылган товарлар", "Frequent products", "Sık satılan ürünler", "Ko'p sotiladigan mahsulotlar")
        : Tr.T("Быстрые товары", "Ыкчам товарлар", "Quick products", "Hızlı ürünler", "Tezkor mahsulotlar");

    private static DateTime _frequentAtUtc;
    private static List<string> _frequentIds = new();

    /// <summary>До 8 товаров, которые чаще всего были в чеках этой кассы за 14 дней (по числу строк продаж, а не по количеству: килограммы не перевешивают штуки).
    /// Список товаров пересчитывается не чаще раза в 10 минут; сами плитки (цена, остаток) берутся из текущего каталога.</summary>
    private static IReadOnlyList<CatalogProductTileVm> LoadFrequentTiles()
    {
        try
        {
            if (DateTime.UtcNow - _frequentAtUtc > TimeSpan.FromMinutes(10))
            {
                _frequentIds = SoldLineItemsStore.LoadSince(DateTime.UtcNow.AddDays(-14))
                    .Where(l => !string.IsNullOrWhiteSpace(l.ProductId))
                    .GroupBy(l => l.ProductId, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(g => g.Count())
                    .Take(24)
                    .Select(g => g.Key)
                    .ToList();
                _frequentAtUtc = DateTime.UtcNow;
            }
            if (_frequentIds.Count == 0)
                return Array.Empty<CatalogProductTileVm>();
            var wanted = new HashSet<string>(_frequentIds, StringComparer.OrdinalIgnoreCase);
            var byId = new Dictionary<string, CatalogProductTileVm>(StringComparer.OrdinalIgnoreCase);
            foreach (var tile in CatalogCacheService.Products.ToArray())
                if (tile?.Id is { Length: > 0 } id && wanted.Contains(id))
                    byId[id] = tile;
            return _frequentIds.Where(byId.ContainsKey).Select(id => byId[id]).Take(8).ToList();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Частые товары не посчитаны: {ex.Message}", "WARNING");
            return Array.Empty<CatalogProductTileVm>();
        }
    }

    public ICommand AddQuickProductCommand { get; private set; } = null!;

    /// <summary>Перечитывает избранное из каталога. Вызывается при старте и когда каталог
    /// обновился — иначе отмеченный только что товар появился бы здесь лишь после перезапуска.</summary>
    public void RefreshQuickProducts()
    {
        try
        {
            var favourites = LocalProductRepository.Instance.LoadFavoriteTiles();
            // 2026-11-13 (Н-2): избранного (★) нет — в пустом чеке лежат товары, которые эта касса продавала чаще всего за две недели.
            var frequent = favourites.Count == 0;
            if (frequent)
                favourites = LoadFrequentTiles();

            QuickProducts.Clear();
            foreach (var product in favourites)
                QuickProducts.Add(product);

            _quickProductsAreFrequent = frequent && favourites.Count > 0;
            OnPropertyChanged(nameof(HasQuickProducts));
            OnPropertyChanged(nameof(QuickProductsTitle));

        }
        catch (Exception ex)
        {
            PosLogger.Log($"Быстрые товары не обновились: {ex.Message}", "WARNING");
        }
    }

    public string BarcodeInput
    {
        get => _barcodeInput;
        set
        {
            if (!SetProperty(ref _barcodeInput, value ?? ""))
                return;
            (AddByBarcodeCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    public string ManualQuantity
    {
        get => _manualQuantity;
        set
        {
            if (!SetProperty(ref _manualQuantity, value ?? "1"))
                return;
            // 2026-11-13 (Н-2): метка «× 3 — следующий товар» под чеком (нижнего поля количества в виде «Классика» больше нет).
            OnPropertyChanged(nameof(HasPendingQuantity));
            OnPropertyChanged(nameof(PendingQuantityText));
        }
    }

    /// <summary>2026-11-13 (Н-2): набрано количество для следующего товара («3*» или поле «Количество») — не 1.</summary>
    public bool HasPendingQuantity => !string.IsNullOrWhiteSpace(_manualQuantity) && _manualQuantity.Trim() != "1";

    public string PendingQuantityText => Tr.T($"× {_manualQuantity} — следующий товар", $"× {_manualQuantity} — кийинки товар", $"× {_manualQuantity} — next item",
        $"× {_manualQuantity} — sonraki ürün", $"× {_manualQuantity} — keyingi mahsulot");

    /// <summary>2026-11-13 (Н-2): Esc — сбросить набранное «N*» (количество снова 1).</summary>
    public void ResetPendingQuantity()
    {
        if (HasPendingQuantity)
            ManualQuantity = "1";
    }

    public string ActiveReceiptTitle
    {
        get => _activeReceiptTitle;
        set => SetProperty(ref _activeReceiptTitle, value ?? "");
    }

    public double Subtotal
    {
        get => _subtotal;
        private set
        {
            if (!SetProperty(ref _subtotal, value))
                return;
            OnPropertyChanged(nameof(SubtotalDisplay));
        }
    }

    public double Discount
    {
        get => _discount;
        private set
        {
            if (!SetProperty(ref _discount, value))
                return;
            OnPropertyChanged(nameof(DiscountDisplay));
        }
    }

    /// <summary>2026-10-22 (аудит 1.17.59, П-В, Б9): скидка на весь чек — отдельной строкой «Скидка на чек −N» над «Итого»,
    /// чтобы кассир видел, откуда меньшая сумма (зелёное «Скидка 50% применена» гаснет). Только показ.</summary>
    public double OrderDiscountAmount
    {
        get => _orderDiscount;
        private set
        {
            if (!SetProperty(ref _orderDiscount, value))
                return;
            OnPropertyChanged(nameof(HasOrderDiscount));
            OnPropertyChanged(nameof(OrderDiscountText));
            OnPropertyChanged(nameof(OrderDiscountValue));
        }
    }

    public bool HasOrderDiscount => _orderDiscount > 0.004;

    public string OrderDiscountText =>
        ActiveCouponLabel() // 2026-12-10: скидка чека — от скидочного купона: подпись «Купон …XA»
        ?? Tr.T("Скидка на чек", "Чекке арзандатуу", "Receipt discount", "Fiş indirimi", "Chek chegirmasi");

    public string OrderDiscountValue => "−" + MoneyText.Som(_orderDiscount);

    public double Total
    {
        get => _total;
        private set
        {
            if (!SetProperty(ref _total, value))
                return;
            OnPropertyChanged(nameof(TotalDisplay));
            OnPropertyChanged(nameof(TotalAmount));
            OnPropertyChanged(nameof(PayButtonText));
        }
    }

    public int LineCount
    {
        get => _lineCount;
        private set => SetProperty(ref _lineCount, value);
    }

    public double TotalQuantity
    {
        get => _totalQuantity;
        private set => SetProperty(ref _totalQuantity, value);
    }

    // 2026-10-19, К1: суммы на экране — одним видом «1 234,50» (MoneyText), как у владельца; только показ.
    // 2026-11-02 (К3-07): «Сумма» = сумма показанных строк (подытог по правилу сервера минус округление) — строка «Округление» ниже сводит её с подытогом.
    public string SubtotalDisplay => MoneyText.Som(Subtotal - (double)_roundingAdjustment);

    /// <summary>2026-11-02 (К3-07 аудита №2): строка «Округление весовых −0,01» над «Итого» — сумма строк на экране + округление = подытог сервера
    /// (сервер округляет сумму весовых вниз, а показывает строки половиной вверх). Только показ, итог не меняется; нет разности — строки нет.</summary>
    public bool HasRoundingAdjustment => _roundingAdjustment != 0m;
    public string RoundingAdjustmentText => CartTotalsCalculator.RoundingLabel(_roundingWeighed);
    public string RoundingAdjustmentValue => (_roundingAdjustment < 0 ? "−" : "+") + MoneyText.Som(Math.Abs(_roundingAdjustment));

    private decimal _roundingAdjustment;
    private bool _roundingWeighed;

    private void SetRounding(decimal adjustment, bool weighed)
    {
        if (_roundingAdjustment == adjustment && _roundingWeighed == weighed)
            return;
        _roundingAdjustment = adjustment;
        _roundingWeighed = weighed;
        OnPropertyChanged(nameof(HasRoundingAdjustment));
        OnPropertyChanged(nameof(RoundingAdjustmentText));
        OnPropertyChanged(nameof(RoundingAdjustmentValue));
        OnPropertyChanged(nameof(SubtotalDisplay));
        OnPropertyChanged(nameof(PayButtonText)); // 2026-11-05 (ревью п. 19)
    }
    public string DiscountDisplay => MoneyText.Som(Discount);
    public string TotalDisplay => MoneyText.Som(Total);
    public string TotalAmount => MoneyText.Amount(Total);
    // 2026-11-05 (аудит №4, Д4-05): на кнопке — сумма («Оплатить 524,70 сом»): кассир видит, сколько возьмёт, не глядя на итог выше.
    // 2026-11-05 (ревью волн 0–3, п. 19): при округлении весовых окно оплаты может показать другую «к оплате» — сумму на кнопке тогда не пишем, чтобы кассир не видел две разные суммы.
    public string PayButtonText =>
        Total > 0.005 && _roundingAdjustment == 0m
            ? $"{Tr.T("Оплатить", "Төлөө", "Pay", "Öde", "To'lash")} {MoneyText.Som(Total)}"
            : Tr.T("Оплатить", "Төлөө", "Pay", "Öde", "To'lash");

    public string CartMessage
    {
        get => _cartMessage;
        set
        {
            if (!SetProperty(ref _cartMessage, value ?? ""))
            {
                // 2026-10-21: то же сообщение ещё раз (второй «+ Новый чек» на пустом чеке) — снова показываем полный срок.
                ScheduleCartMessageClear(_cartMessage);
                return;
            }
            OnPropertyChanged(nameof(HasCartMessage));
            ScheduleCartMessageClear(_cartMessage);
        }
    }

    public bool HasCartMessage => !string.IsNullOrWhiteSpace(CartMessage);

    /// <summary>2026-10-21 (пакет 6, п. 15): строка под чеком гаснет сама — «Операция проведена, но чек не напечатался…»
    /// висела в панели часами. Короткие подсказки — 12 с, длинные (с объяснением, что делать) — 45 с.</summary>
    private CancellationTokenSource? _cartMessageCts;

    private void ScheduleCartMessageClear(string message)
    {
        _cartMessageCts?.Cancel();
        _cartMessageCts = null;
        if (string.IsNullOrWhiteSpace(message))
            return;
        var cts = _cartMessageCts = new CancellationTokenSource();
        var delay = TimeSpan.FromSeconds(message.Length > 70 ? 45 : 12);
        _ = Task.Delay(delay, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled)
                return;
            _dispatcher.Post(() =>
            {
                if (!cts.IsCancellationRequested && ReferenceEquals(_cartMessage, message))
                    CartMessage = "";
            });
        }, TaskScheduler.Default);
    }

    // 2026-10-27 (аудит кассы, С-10): пока идёт закрытие смены, касса «занята» — оплата, добавление товара и остальные команды
    // не работают (чек, набранный за эти секунды, закрытие смены стирало бы молча). Снимает MainWindow.ApplyShiftClosedAsync.
    private bool _shiftClosing;

    public void SetShiftClosing(bool closing)
    {
        if (_shiftClosing == closing)
            return;
        _shiftClosing = closing;
        // 2026-10-27 (ревью, См-3): IsBusy сканы не останавливал — сканер и телефон клали товар в чек, который закрытие смены стирает
        // (покупатель у кассы, чек пропадает молча). Теперь, как на время оплаты, сканы копятся (PaymentScanGate.Hold) и после закрытия
        // идут в чек по порядку — в новый, пустой (смена закрыта) или в тот же (закрытие отменено/не вышло). Не теряются и не дублируются.
        if (closing)
            _scanGate.Hold();
        else if (!_paymentInProgress && _scanGate.Release())
            _ = ProcessScanQueueAsync();
        OnPropertyChanged(nameof(IsBusy));
        RaiseCartCommands();
    }

    public bool IsBusy
    {
        get => _isBusy || _shiftClosing;
        private set
        {
            if (!SetProperty(ref _isBusy, value))
                return;
            (PayCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            (DeferCartCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            (OpenDeferredCartsCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            (ApplyOrderDiscountCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            (ReturnPreviousReceiptCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            (DeleteReceiptCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            // 2026-10-20, живая проверка: в «1С» «Очистить» оставалась серой при товарах в чеке — после скана
            // (IsBusy → false) её доступность не пересчитывалась.
            (ClearCartCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    public bool IsMoreActionsVisible
    {
        get => _isMoreActionsVisible;
        set => SetProperty(ref _isMoreActionsVisible, value);
    }

    public bool HasItems => Lines.Count > 0;
    public bool HasLines => HasItems;
    public bool IsEmpty => Lines.Count == 0;
    /// <summary>2026-12-11 (схема «Старт»): кнопка «Отложить» видна только при купленном модуле «Долги Pro» (на «Стандарте» и вне «Старта» — всегда).</summary>
    public bool CanHoldReceipt => NurMarketKassa.Services.PaidTools.IsOpen(NurMarketKassa.Services.PaidTool.ParkedReceipts);

    /// <summary>2026-12-11: «Список отлож.» и «Вернуть последний» — при купленном модуле ИЛИ пока у клиента остались отложенные чеки (их нельзя потерять: открыть и провести можно всегда).</summary>
    public bool ShowDeferredList => NurMarketKassa.Services.PaidTools.ShowParkedList(HasHeldReceipts);

    public bool HasHeldReceipts => DeferredCartsStore.Count() > 0 || _sessions.Any(s => s.DeferredAt != null && s.Id != _activeSessionId); // 2026-11-21: и чеки-вкладки «Отложен ЧЧ:ММ»

    /// <summary>2026-11-21 (владелец: «список отложенных должен показывать все»): чеки, отложенные кнопкой «Отложить» (вкладки «Отложен ЧЧ:ММ»), в виде записей —
    /// окно «Отложенные» показывает их вместе с очередью. Id записи = id вкладки.</summary>
    public IReadOnlyList<DeferredCartEntry> GetHeldTabEntries() =>
        _sessions.Where(s => s.DeferredAt != null && s.Id != _activeSessionId)
            .Select(s => new DeferredCartEntry { Id = s.Id, Label = s.BaseName, SavedAt = new DateTimeOffset(s.DeferredAt!.Value), CartJson = s.CartJson })
            .ToList();

    public bool IsHeldTab(string id) =>
        _sessions.Any(s => s.Id == id && s.DeferredAt != null && s.Id != _activeSessionId);

    /// <summary>Открыть чек-вкладку из окна «Отложенные» (то же, что нажатие на вкладку).</summary>
    public bool OpenHeldTab(string id)
    {
        if (!IsHeldTab(id))
            return false;
        SelectReceiptTab(new ReceiptTabVm(id, "", false, null));
        return true;
    }

    /// <summary>Закрыть отложенную вкладку, чьи позиции перенесены в текущий чек (активную и не отложенную не трогает).</summary>
    public void RemoveHeldTab(string id)
    {
        var session = _sessions.FirstOrDefault(s => s.Id == id && s.DeferredAt != null && s.Id != _activeSessionId);
        if (session is null)
            return;
        _sessions.Remove(session);
        RenameReceiptSessions();
        RebuildReceiptTabs();
        NotifyHeldReceiptsChanged();
        RaiseCartCommands();
    }
    public bool CanDeleteActiveReceipt => CanDeleteActiveReceiptCore();
    public bool IsAtReceiptLimit => _sessions.Count >= MaxOpenReceipts;

    public double GetQuantityInOtherOpenReceipts(string productId) =>
        _sessions
            .Where(session => session.Id != _activeSessionId)
            .Sum(session => OpenReceiptSnapshot.SumProductQuantity(session.CartJson, productId));

    /// <summary>Способ оплаты, который окно оплаты выберет сразу, — для кнопок «Наличные» и
    /// «Безнал» в раскладках кассы (2026-09-28): "cash" или "transfer". null — как всегда
    /// (наличные). Сбрасывается в начале каждой оплаты, поэтому обычное «Оплатить» его не видит.</summary>
    public string? PreferredPaymentMethod { get; set; }

    public ICommand AddByBarcodeCommand { get; }
    public ICommand PayCommand { get; }
    public ICommand DeferCartCommand { get; }
    public ICommand HoldReceiptCommand { get; }
    public ICommand DeleteReceiptCommand { get; }
    public ICommand ClearCartCommand { get; }
    public ICommand NewReceiptCommand { get; }
    public ICommand SelectReceiptTabCommand { get; }
    public ICommand RemoveLineCommand { get; }
    public ICommand IncreaseQuantityCommand { get; }
    public ICommand DecreaseQuantityCommand { get; }
    public ICommand SetQuantityCommand { get; }
    public ICommand WeighLineCommand { get; }

    /// <summary>2026-10-06 (О-03): «Размер» на строке чека.</summary>
    public ICommand ChangeVariantLineCommand { get; }

    /// <summary>Окно выбора другого размера/цвета для строки — ставит главное окно кассы.</summary>
    public Func<CartLineItemVm, Task>? ChangeVariantLine { get; set; }

    /// <summary>2026-10-17, этап 4 («Контроль удалений»): окно «Убрать из чека?» с причиной — ставит главное окно
    /// кассы. null-ответ — кассир нажал «Оставить», строка остаётся. Спрашивается только при включённой
    /// настройке и сумме строки от порога (UserPreferences.AskCartRemovalReason / CartRemovalReasonThreshold).</summary>
    public Func<CartRemovalReasonRequest, Task<CartRemovalReasonAnswer?>>? AskRemovalReason { get; set; }

    /// <summary>2026-10-06 (О-03): строка чека меняется на другой размер/цвет того же товара с тем же количеством.
    /// Скидка строки не переносится — цена у другого варианта может быть своя.</summary>
    public void ReplaceLineVariant(CartLineItemVm line, CatalogProductTileVm product, double unitPrice, string variantId, string label, string? size, string? color)
    {
        if (line is null || product is null || string.IsNullOrWhiteSpace(line.ItemId) || string.IsNullOrWhiteSpace(variantId))
            return;
        try
        {
            EnsureCartInitialized();
            var qty = line.Quantity > 0 ? line.Quantity : 1;
            _cart.RemoveItem(line.ItemId);
            _cart.AddVariantItem(product, qty, unitPrice, variantId, label, size, color);
            SyncLinesAndTotals();
            CartMessage = Tr.T("Размер заменён.", "Өлчөм алмаштырылды.", "Size changed.", "Beden değiştirildi.", "O'lcham almashtirildi.");
            PosLogger.Log($"CART: строка {line.ItemId} ({line.Title}) заменена на вариант {variantId} ({label}).", "CART");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CART change variant failed: {ex}", "CART");
            _prompts.ShowError(Tr.T("Не удалось сменить размер.", "Өлчөмдү алмаштыруу мүмкүн болгон жок.", "Could not change the size.", "Beden değiştirilemedi.", "O'lchamni almashtirib bo'lmadi."));
        }
    }
    public ICommand LineDiscountCommand { get; }
    public ICommand WholesaleLineCommand { get; }
    public ICommand WholesaleAllCommand { get; }
    public ICommand IncreaseManualQuantityCommand { get; }
    public ICommand DecreaseManualQuantityCommand { get; }
    public ICommand ToggleMoreActionsCommand { get; }
    public ICommand OpenDeferredCartsCommand { get; }
    public ICommand OpenPayDebtCommand { get; }
    public ICommand ApplyOrderDiscountCommand { get; }
    public ICommand AddCustomItemCommand { get; }
    public ICommand ReturnPreviousReceiptCommand { get; }
    public ICommand RestoreLastHeldReceiptCommand { get; }


    public BasketPanelState CaptureState()
    {
        PersistActiveSessionSnapshot();
        return new BasketPanelState
        {
            ActiveSessionId = _activeSessionId,
            Sessions = _sessions
                .Select(session => new OpenReceiptSessionState
                {
                    Id = session.Id,
                    CartJson = OpenReceiptSnapshot.CloneCartJson(session.CartJson),
                    DeferredAt = session.DeferredAt,
                })
                .ToList(),
        };
    }

    public void RestoreState(BasketPanelState? state)
    {
        if (state?.Sessions is null || state.Sessions.Count == 0)
            return;

        // 2026-12-10 (аудит 10.12, дыра 4): купоны открытых чеков поднимаются из файла по ВОССТАНОВЛЕННЫМ вкладкам; признак «уже поднято» и прежние связи сбрасываются.
        _couponsHydrated = false;
        _appliedCoupons.Clear();
        _lostCoupons.Clear();
        _couponLostNote = null;
        _ = Task.Run(CouponAppliedStore.Default.Warm); // 2026-12-11 (аудит 11.12, п. 9): файл купонов вкладок читается вне UI-потока, разбор вкладок ниже берёт его из памяти
        _sessions.Clear();
        foreach (var savedSession in state.Sessions.Where(s => !string.IsNullOrWhiteSpace(s.Id)))
        {
            _sessions.Add(new OpenReceiptSession
            {
                Id = savedSession.Id,
                CartJson = OpenReceiptSnapshot.CloneCartJson(savedSession.CartJson),
                DeferredAt = savedSession.DeferredAt,
            });
        }

        if (_sessions.Count == 0)
        {
            EnsurePrimarySession(resetCart: true);
            return;
        }

        RenameReceiptSessions();
        _activeSessionId = _sessions.Any(s => s.Id == state.ActiveSessionId)
            ? state.ActiveSessionId
            : _sessions[0].Id;

        var active = GetActiveSession();
        if (active is null)
            return;

        EnsureCouponsHydrated(); // 2026-12-10: до ApplySessionToCart — потерянный купон активной вкладки снимается при её открытии
        ActiveReceiptTitle = active.BaseName;
        ApplySessionToCart(active);
        SyncLinesAndTotals();
        CartMessage = _couponLostNote ?? "";
        RaiseCartCommands();
    }
    public void RefreshFromCart()
    {
        SyncLinesAndTotals();
    }

    /// <param name="refresh">2026-10-20 (живой аудит кассы, К5): false — скидка записана в чек, но экран кассы и экран
    /// покупателя не обновлены (окно кассы сначала спросит «Продажа в убыток… применить?», потом RefreshFromCart).</param>
    public bool ApplyOrderDiscount(string? mode, string? value, bool clear = false, bool refresh = true)
    {
        if (!_cart.HasCart || _cart.LineCount == 0)
        {
            _prompts.ShowWarning(Tr.T("Добавьте товары перед применением скидки.", "Арзандатууну колдонуудан мурун товар кошуңуз.", "Add products before applying a discount.", "İndirim uygulamadan önce ürün ekleyin.", "Chegirma qo'llashdan oldin mahsulot qo'shing."));
            return false;
        }

        if (!clear)
        {
            var normalized = OrderDiscountHelper.NormalizeDecimal(value ?? "");
            var isPercent = string.Equals(mode, "percent", StringComparison.OrdinalIgnoreCase);
            var validationError = isPercent
                ? OrderDiscountHelper.ValidatePercent(normalized)
                : OrderDiscountHelper.ValidateSum(normalized);
            if (validationError != null)
            {
                _prompts.ShowWarning(validationError);
                return false;
            }

            // 2026-09-08: "Максимальная скидка" — реальное серверное ограничение (видно на
            // app.nurcrm.kg, Моя компания → Касса), владелец явно попросил, чтобы касса его
            // применяла. На владельца/админа (ViewSettings) не действует, как и на сайте.
            // 2026-09-23: проверка переехала в MaxDiscountGate — одна точка правды для корзины
            // и окна оплаты. Прежнее условие было fail-open: `!(_permissions?.HasPermission(...)
            // ?? true)` снимало потолок, когда сервис прав не подан, то есть отключало
            // ограничение ровно тогда, когда о пользователе ничего не известно.
            if (isPercent
                && MaxDiscountGate.Limit is { } limitPercent
                && double.TryParse(normalized, NumberStyles.Any, CultureInfo.InvariantCulture, out var enteredPercent)
                && MaxDiscountGate.Exceeds(enteredPercent, isPercent: true, baseSum: 0))
            {
                _prompts.ShowWarning(Tr.T(
                    $"Скидка не может превышать {limitPercent:0.##}% — таково ограничение для сотрудников.",
                    $"Арзандатуу {limitPercent:0.##}%дан ашпашы керек — бул кызматкерлер үчүн чектөө.",
                    $"The discount can't exceed {limitPercent:0.##}% — that's the limit set for employees.",
                    $"İndirim en fazla %{limitPercent:0.##} olabilir — personel için belirlenen sınır budur.",
                    $"Chegirma {limitPercent:0.##}%dan oshmasligi kerak — bu xodimlar uchun belgilangan chegara."));
                return false;
            }

            if (!isPercent
                && double.TryParse(normalized, NumberStyles.Any, CultureInfo.InvariantCulture, out var fixedAmount))
            {
                var totals = CartTotalsCalculator.Calculate(_cart.Root);
                var maximum = Math.Max(0, totals.Subtotal - totals.LineDiscounts);
                if (fixedAmount > maximum + 1e-6)
                {
                    _prompts.ShowWarning(Tr.T(
                        $"Скидка не может превышать сумму товаров: {MoneyText.Amount(maximum)} сом.",
                        $"Арзандатуу товарлардын суммасынан ашпашы керек: {MoneyText.Amount(maximum)} сом.", $"The discount can't exceed the total of the items: {MoneyText.Amount(maximum)} som.", $"İndirim, ürünlerin toplam tutarını aşamaz: {MoneyText.Amount(maximum)} som.", $"Chegirma mahsulotlar summasidan oshmasligi kerak: {MoneyText.Amount(maximum)} so'm."));
                    return false;
                }

                // Тот же лимит «Максимальная скидка», что и для процентов. Без этого его обходили
                // одним переключением режима: сотруднику с лимитом 10% на чеке 1000 сом «10% → 50»
                // запрещалось, а «сумма → 900» проходило — то есть ограничение не работало вовсе.
                if (MaxDiscountGate.Limit is { } limitForSum
                    && !(_permissions?.HasPermission(PosPermissions.ViewSettings) ?? true)
                    && maximum > 1e-6)
                {
                    var effectivePercent = fixedAmount / maximum * 100.0;
                    if (effectivePercent > (double)limitForSum + 1e-6)
                    {
                        var allowedSum = maximum * (double)limitForSum / 100.0;
                        _prompts.ShowWarning(Tr.T(
                            $"Скидка не может превышать {limitForSum:0.##}% — это {MoneyText.Amount(allowedSum)} сом для текущего чека.",
                            $"Арзандатуу {limitForSum:0.##}%дан ашпашы керек — учурдагы чек үчүн бул {MoneyText.Amount(allowedSum)} сом.",
                            $"The discount can't exceed {limitForSum:0.##}% — that is {MoneyText.Amount(allowedSum)} som for this receipt.",
                            $"İndirim en fazla %{limitForSum:0.##} olabilir — bu fiş için {MoneyText.Amount(allowedSum)} som.",
                            $"Chegirma {limitForSum:0.##}%dan oshmasligi kerak — bu chek uchun {MoneyText.Amount(allowedSum)} so'm."));
                        return false;
                    }
                }
            }
        }

        var percent = !clear && string.Equals(mode, "percent", StringComparison.OrdinalIgnoreCase) ? value : null;
        var total = !clear && !string.Equals(mode, "percent", StringComparison.OrdinalIgnoreCase) ? value : null;
        ReceiptSnapshotCartEditor.PatchOrderDiscount(_cart, percent, total);
        if (refresh)
            RefreshFromCart();
        // 2026-10-04: убыток проверяет окно кассы (LossWarningText) — подтверждение «Я знаю что делаю»
        // или откат к прежней скидке (RestoreOrderDiscount).
        return true;
    }

    /// <summary>Скидка на чек сейчас: (процент, сумма) строками — для отката, если кассир не подтвердил убыток.</summary>
    public (string? Percent, string? Total) ReadOrderDiscount()
    {
        if (!_cart.HasCart || _cart.Root.ValueKind != JsonValueKind.Object)
            return (null, null);
        static string? Num(JsonElement root, string name) =>
            root.TryGetProperty(name, out var v) && JsonNumericReader.TryToDouble(v, out var d) && d > 0
                ? d.ToString(CultureInfo.InvariantCulture)
                : null;
        return (Num(_cart.Root, "order_discount_percent"), Num(_cart.Root, "order_discount_total"));
    }

    /// <param name="refresh">2026-10-20 (К5): false — откат скидки, которую экран ещё не показывал (обновлять нечего).</param>
    public void RestoreOrderDiscount(string? percent, string? total, bool refresh = true)
    {
        ReceiptSnapshotCartEditor.PatchOrderDiscount(_cart, percent, total);
        if (refresh)
            RefreshFromCart();
    }

    // ------------------------------------------------------------------ продажа в убыток

    /// <summary>2026-10-03, владелец: «если в убыток даёт скидку — предупреждение на экране; рядом с товаром
    /// показывать, сколько убытка, и фиксировать в админке». Убыток строки = закупка × количество − сумма
    /// строки после скидки на позицию и её доли скидки на весь чек. Только если на чеке есть скидка и
    /// у товара указана закупочная цена: без скидки «цена ниже закупки» — это вопрос цен, не кассира.</summary>
    public void UpdateLossMarks()
    {
        try
        {
            double orderDiscount = 0;
            if (_cart.HasCart && _cart.Root.ValueKind == JsonValueKind.Object)
                orderDiscount = CartTotalsCalculator.Calculate(_cart.Root).OrderDiscount;
            var gross = Lines.Sum(l => Math.Max(0, l.LineTotal));
            var share = gross > 0 ? Math.Clamp(orderDiscount / gross, 0, 1) : 0;
            foreach (var line in Lines)
            {
                double loss = 0;
                var cost = UnitCostOf(line);
                line.UnitCost = cost;
                line.CanWholesale = !line.IsManualPrice && (line.IsWholesale || WholesalePriceOf(line) > 0); // 2026-12-03: цену кассира опт не перебивает
                if (cost > 0 && (line.HasDiscount || line.IsManualPrice || share > 0)) // 2026-12-03: цена, введённая кассиром, тоже может уйти ниже закупки
                {
                    var net = Math.Max(0, line.LineTotal) * (1 - share);
                    loss = Math.Round(Math.Max(0, cost * line.Quantity - net), 2);
                }
                line.LossAmount = loss;
            }
            OnPropertyChanged(nameof(LossTotal));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Убыток по строкам не посчитан: {ex.Message}", "WARNING");
        }
    }

    public double LossTotal => Lines.Sum(l => l.LossAmount);

    // ------------------------------------------------------------------ опт

    /// <summary>Оптовая цена товара строки (за единицу строки); 0 — у товара её нет.</summary>
    private double WholesalePriceOf(CartLineItemVm line)
    {
        // 2026-11-13: у строки в упаковке своя оптовая цена упаковки (wholesale_price единицы продажи), а не оптовая цена базовой единицы.
        if (SaleUnitOfLine(line.ProductId, line.SalePackageId) is { } saleUnit)
            return saleUnit.WholesalePrice is > 0m ? (double)saleUnit.WholesalePrice.Value : 0;
        if (string.IsNullOrWhiteSpace(line.ProductId) || _catalogLookup?.Invoke(line.ProductId) is not { } tile || tile.WholesalePrice <= 0)
            return 0;
        if (!string.IsNullOrWhiteSpace(line.SalePackageId) && tile.PieceOption is { QuantityInPackage: > 0 } piece
            && string.Equals(piece.Id, line.SalePackageId, StringComparison.OrdinalIgnoreCase))
            return Math.Round(tile.WholesalePrice / piece.QuantityInPackage, 2);
        return tile.WholesalePrice;
    }

    /// <summary>2026-11-13: строка в единице продажи (упаковка) — единица товара по «условному id» sale_unit:… проекции строки; null — обычная строка.</summary>
    private static ProductSaleUnits.Unit? SaleUnitOfLine(string? productId, string? salePackageId) =>
        !string.IsNullOrWhiteSpace(salePackageId) && salePackageId.StartsWith(ProductSaleUnits.LinePrefix, StringComparison.Ordinal)
            ? ProductSaleUnits.Find(productId, salePackageId[ProductSaleUnits.LinePrefix.Length..])
            : null;

    /// <summary>Строка ↔ оптовая цена. Только у локального (ещё не отправленного) чека — серверную корзину
    /// касса так не правит.</summary>
    private void ToggleWholesale(CartLineItemVm? line, bool refresh = true)
    {
        if (line is null || string.IsNullOrWhiteSpace(line.ItemId) || !(_cart.IsStaging || _cart.IsLocalOffline))
            return;
        try
        {
            if (ReceiptSnapshotCartEditor.SetLineWholesale(_cart, line.ItemId, !line.IsWholesale, WholesalePriceOf(line)) && refresh)
            {
                RefreshFromCart();
                CartMessage = !line.IsWholesale
                    ? Tr.T($"«{line.Title}» — по оптовой цене.", $"«{line.Title}» — дүң баада.", $"“{line.Title}” — at the wholesale price.", $"«{line.Title}» — toptan fiyatla.", $"«{line.Title}» — ulgurji narxda.")
                    : Tr.T($"«{line.Title}» — снова по розничной цене.", $"«{line.Title}» — кайра чекене баада.", $"“{line.Title}” — back to the retail price.", $"«{line.Title}» — yeniden perakende fiyatla.", $"«{line.Title}» — yana chakana narxda.");
                PosLogger.Log($"Опт: строка «{line.Title}» → {(line.IsWholesale ? "розница" : "опт")}.", "CART");
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Опт: строку не переключить ({ex.Message}).", "WARNING");
        }
    }

    // ── 2026-11-12 (ХМ8, ТЗ хозмаг): «цена прораба» — клиент, отмеченный «Покупает по оптовой цене (прораб)» (ClientPriceGroups), в чеке даёт опт по всем
    // строкам, у которых есть оптовая цена (остальные остаются в рознице). Только «Хозтовары»; до ответа сервера по Б-55 (уровни цен) — локальная отметка.
    // 2026-11-20 (Автозапчасти, часть Б): та же механика и для сферы «Автозапчасти» — уровень называется «СТО / мастер».
    private static bool ForemanPriceOn => CompanyModules.IsOn(ModuleIds.ClientPrice, MarketSpheres.Profile.ForemanPriceAvailable) || AutoPartsRules.Active; // 2026-11-21: модуль client_price (Хозмаг, Строймаг, Канцтовары) вместо «только Хозмаг / Строймаг»

    /// <summary>2026-11-13 (проверка, находка «высокая»): у кассира есть право «Изменение цены в кассе» (владелец/админ — всегда), без запроса и сообщения. Опт по ЛОКАЛЬНОЙ отметке «прораб»
    /// меняет цену продажи, поэтому без права отметка цены не меняет — как тумблер «Оптовый» (<see cref="DemandPriceRight"/>). Цены серверного уровня (price_level) назначает владелец на сервере —
    /// их это правило не затрагивает.</summary>
    private bool HasPriceRightQuiet => _permissions is null || _permissions.HasPermission(PosPermissions.EditPrice);

    /// <summary>Уровень цен клиента с сервера (поле price_level списка клиентов, память кассы) или null.</summary>
    private static string? PriceLevelOf(ClientOption? client) => client is null ? null : PriceLevelPricing.LevelOf(client.Id);

    /// <summary>2026-11-13 (ответ Умара, строймаркет): сначала серверный уровень цен клиента (в чеке есть строки без цены этого уровня); иначе локальная отметка «прораб» — только у кассира с правом
    /// на цену и если есть строки с оптовой ценой, ещё не по опту (после перевода таких строк нет — повторного перевода не будет).</summary>
    private bool ForemanRepriceNeeded(ClientOption? client)
    {
        if (client == null || !ForemanPriceOn)
            return false;
        if (PriceLevelOf(client) is { } level)
            return ReceiptSnapshotCartEditor.HasLinesWithoutPriceLevel(_cart, level);
        return HasPriceRightQuiet && ClientPriceGroups.IsForeman(client.Id) && Lines.Any(l => l.CanWholesale && !l.IsWholesale);
    }

    /// <summary>2026-11-13: цены клиента в чеке — по серверному уровню (quote; нет связи — последние полученные цены уровня; цены нет — обычная, с предупреждением) либо по локальной отметке (с правом на цену).</summary>
    private async Task ApplyClientPricesAsync(ClientOption client)
    {
        if (PriceLevelOf(client) is { } level)
        {
            await ApplyPriceLevelAsync(client, level).ConfigureAwait(false);
            return;
        }
        if (!HasPriceRightQuiet)
        {
            PosLogger.Log($"Цена прораба: клиент {client.Id} отмечен, но у кассира нет права «Изменение цены» — опт не включён.", "WARNING");
            return;
        }
        await RunOnUiThreadAsync(() => ApplyForemanPrice(client)).ConfigureAwait(false);
    }

    private async Task ApplyPriceLevelAsync(ClientOption client, string level)
    {
        var lines = new List<PriceLevelLine>();
        await RunOnUiThreadAsync(() =>
        {
            foreach (var it in CartDisplayHelper.EnumerateItems(_cart.Root))
            {
                var productId = CartDisplayHelper.TryProductId(it);
                var itemId = CartDisplayHelper.TryItemId(it);
                if (string.IsNullOrEmpty(productId) || string.IsNullOrEmpty(itemId) || !ReceiptSnapshotCartEditor.IsPriceLevelEligible(it)) // 2026-11-14: и упаковки/варианты — не в quote
                    continue;
                if (it.TryGetProperty(ReceiptSnapshotCartEditor.PriceLevelField, out var mark) && mark.ValueKind == JsonValueKind.String && mark.GetString() == level)
                    continue;
                lines.Add(new PriceLevelLine(itemId, productId, CartDisplayHelper.LineQuantity(it)));
            }
        }).ConfigureAwait(false);
        if (lines.Count == 0)
            return;

        var result = await PriceLevelPricing.ResolveAsync(client.Id, level, lines).ConfigureAwait(false);
        await RunOnUiThreadAsync(() =>
        {
            var applied = 0;
            foreach (var (itemId, price) in result.PriceByItem)
                if (ReceiptSnapshotCartEditor.SetLinePriceLevel(_cart, itemId, level, price))
                    applied++;
            if (applied > 0)
                RefreshFromCart();
            PosLogger.Log($"Цена по уровню {level}: клиент {client.Id}, строк {applied}, из памяти={result.FromCache}, без цены={result.Missing}.", "CART");
            if (result.Missing > 0 || result.FromCache)
            {
                var missing = result.Missing;
                _prompts.ShowWarning(result.FromCache
                    ? Tr.T($"Нет связи с сервером: цены уровня клиента «{client.Name}» — последние полученные. Строк без цены уровня (останутся по обычной цене): {missing}.",
                        $"Сервер менен байланыш жок: «{client.Name}» кардарынын деңгээл баалары — акыркы алынгандар. Деңгээл баасы жок саптар (кадимки баада калат): {missing}.",
                        $"No connection to the server: price-level prices for “{client.Name}” are the last received ones. Lines without a level price (they stay at the usual price): {missing}.",
                        $"Sunucuyla bağlantı yok: «{client.Name}» müşterisinin seviye fiyatları son alınanlardır. Seviye fiyatı olmayan satırlar (normal fiyatta kalır): {missing}.",
                        $"Server bilan aloqa yo'q: «{client.Name}» mijozining daraja narxlari — oxirgi olinganlar. Daraja narxi yo'q qatorlar (oddiy narxda qoladi): {missing}.")
                    : Tr.T($"Для {missing} поз. цены уровня клиента «{client.Name}» нет — они остаются по обычной цене.",
                        $"«{client.Name}» кардарынын деңгээл баасы {missing} саптар үчүн жок — алар кадимки баада калат.",
                        $"There is no price-level price for {missing} lines for “{client.Name}” — they stay at the usual price.",
                        $"«{client.Name}» müşterisi için {missing} satırın seviye fiyatı yok — normal fiyatta kalır.",
                        $"«{client.Name}» mijozi uchun {missing} qatorning daraja narxi yo'q — oddiy narxda qoladi."));
            }
            else if (applied > 0)
            {
                CartMessage = Tr.T($"Цены клиента «{client.Name}» (уровень цен): {applied} поз.", $"«{client.Name}» кардарынын баалары (баа деңгээли): {applied} саптар.",
                    $"Prices for “{client.Name}” (price level): {applied} lines.", $"«{client.Name}» müşterisinin fiyatları (fiyat seviyesi): {applied} satır.",
                    $"«{client.Name}» mijozining narxlari (narx darajasi): {applied} qator.");
            }
        }).ConfigureAwait(false);
    }

    private void ApplyForemanPrice(ClientOption client)
    {
        var candidates = Lines.Where(l => l.CanWholesale && !l.IsWholesale).ToList();
        if (candidates.Count == 0)
        {
            // 2026-11-20 (Автозапчасти): у деталей чека нет цены СТО — остаются по рознице, кассиру подсказка (продажу не блокируем).
            if (AutoPartsRules.Active && Lines.Any(l => !l.CanWholesale))
                CartMessage = Tr.T($"Клиент «{client.Name}» ({AutoPartsRules.PriceLevelName}): у товаров нет цены СТО — по рознице.",
                    $"«{client.Name}» кардары ({AutoPartsRules.PriceLevelName}): товарларда СТО баасы жок — чекене баада.",
                    $"Customer “{client.Name}” ({AutoPartsRules.PriceLevelName}): no garage price on these items — retail price.",
                    $"Müşteri «{client.Name}» ({AutoPartsRules.PriceLevelName}): ürünlerde servis fiyatı yok — perakende fiyat.",
                    $"Mijoz «{client.Name}» ({AutoPartsRules.PriceLevelName}): mahsulotlarda STO narxi yo'q — chakana narxda.");
            return;
        }
        _applyingWholesaleMode = true;
        try
        {
            foreach (var line in candidates)
                ToggleWholesale(line, refresh: false);
            RefreshFromCart();
        }
        finally
        {
            _applyingWholesaleMode = false;
        }
        // Режим «Оптовый» чека включается тоже: товары, отсканированные дальше, сразу по цене прораба.
        _isWholesaleMode = true;
        OnPropertyChanged(nameof(IsWholesaleMode));
        RememberWholesaleModeLines();
        if (AutoPartsRules.Active)
            CartMessage = Tr.T($"Цена «{AutoPartsRules.PriceLevelName}»: {client.Name} — по {candidates.Count} поз.", $"«{AutoPartsRules.PriceLevelName}» баасы: {client.Name} — {candidates.Count} позиция.",
                $"“{AutoPartsRules.PriceLevelName}” price: {client.Name} — {candidates.Count} lines.", $"«{AutoPartsRules.PriceLevelName}» fiyatı: {client.Name} — {candidates.Count} satır.",
                $"«{AutoPartsRules.PriceLevelName}» narxi: {client.Name} — {candidates.Count} ta qator.");
        else
        CartMessage = Tr.T($"Цена прораба: {client.Name} — опт по {candidates.Count} поз.", $"Прораб баасы: {client.Name} — {candidates.Count} позиция дүң баада.",
            $"Foreman price: {client.Name} — wholesale on {candidates.Count} lines.", $"Usta fiyatı: {client.Name} — {candidates.Count} satır toptan.",
            $"Prorab narxi: {client.Name} — {candidates.Count} ta qator ulgurji narxda.");
        PosLogger.Log($"Цена прораба: клиент {client.Id} отмечен как «прораб» — опт по строкам: {candidates.Count}.", "CART");
    }

    /// <summary>«Опт на весь чек»: если хоть одна строка с оптовой ценой ещё в рознице — все такие на опт,
    /// иначе все обратно в розницу.</summary>
    private void ToggleWholesaleAll()
    {
        if (!DemandPriceRight())
            return;
        var candidates = Lines.Where(l => l.CanWholesale).ToList();
        if (candidates.Count == 0)
        {
            _prompts.ShowWarning(Tr.T("У товаров этого чека не указана оптовая цена (карточка товара → «Оптовая цена»).",
                "Бул чектеги товарлардын дүң баасы көрсөтүлгөн эмес (товардын карточкасы → «Дүң баа»).",
                "The products in this receipt have no wholesale price (product card → “Wholesale price”).",
                "Bu fişteki ürünlerin toptan fiyatı yok (ürün kartı → «Toptan fiyat»).",
                "Bu chekdagi mahsulotlarning ulgurji narxi ko'rsatilmagan (mahsulot kartasi → «Ulgurji narx»)."));
            return;
        }
        var toWholesale = candidates.Any(l => !l.IsWholesale);
        foreach (var line in candidates.Where(l => l.IsWholesale != toWholesale).ToList())
            ToggleWholesale(line, refresh: false);
        RefreshFromCart();
        CartMessage = toWholesale
            ? Tr.T("Чек — по оптовым ценам.", "Чек — дүң бааларда.", "Receipt at wholesale prices.", "Fiş toptan fiyatlarla.", "Chek ulgurji narxlarda.")
            : Tr.T("Чек — снова по розничным ценам.", "Чек — кайра чекене бааларда.", "Receipt back at retail prices.", "Fiş yeniden perakende fiyatlarla.", "Chek yana chakana narxlarda.");
    }

    // 2026-10-04, клиент: «поставить тумблер сверху (Оптовый/Розничный) для продажи оптовой ценой или по
    // розничной; место, чтобы поставить галочку оптовой продажи определённого товара». Тумблер действует на
    // текущий чек: включили — все строки с оптовой ценой и всё, что отсканируют дальше, по опту; галочка «Опт»
    // у строки по-прежнему меняет один товар. Новый (пустой) или другой чек — снова «Розничный», чтобы
    // следующего покупателя случайно не пробить по оптовым ценам.
    private bool _isWholesaleMode;
    private bool _applyingWholesaleMode;
    private string _wholesaleModeSessionId = "";
    private readonly HashSet<string> _wholesaleModeSeenLines = new(StringComparer.Ordinal);

    public bool IsWholesaleMode
    {
        get => _isWholesaleMode;
        set
        {
            if (_isWholesaleMode == value)
                return;
            // 2026-11-01 (К2-06): включить «Оптовый» может только сотрудник с правом «Изменение цены в кассе»; без права тумблер возвращается.
            if (value && !_applyingWholesaleMode && !DemandPriceRight())
            {
                OnPropertyChanged();
                return;
            }
            _isWholesaleMode = value;
            OnPropertyChanged();
            if (_applyingWholesaleMode)
                return;
            var candidates = Lines.Where(l => l.CanWholesale && l.IsWholesale != value).ToList();
            _applyingWholesaleMode = true;
            try
            {
                foreach (var line in candidates)
                    ToggleWholesale(line, refresh: false);
                if (candidates.Count > 0)
                    RefreshFromCart();
            }
            finally
            {
                _applyingWholesaleMode = false;
            }
            RememberWholesaleModeLines();
            CartMessage = value
                ? Tr.T("Оптовая продажа: товары с оптовой ценой — по опту.", "Дүң сатуу: дүң баасы бар товарлар — дүң баада.", "Wholesale sale: items with a wholesale price at wholesale.", "Toptan satış: toptan fiyatı olan ürünler toptan fiyatla.", "Ulgurji savdo: ulgurji narxi bor mahsulotlar ulgurji narxda.")
                : Tr.T("Розничная продажа.", "Чекене сатуу.", "Retail sale.", "Perakende satış.", "Chakana savdo.");
            PosLogger.Log($"Опт: тумблер чека → {(value ? "оптовый" : "розничный")}, строк переключено {candidates.Count}.", "CART");
        }
    }

    private void RememberWholesaleModeLines()
    {
        _wholesaleModeSessionId = _activeSessionId;
        _wholesaleModeSeenLines.Clear();
        foreach (var line in Lines)
            if (!string.IsNullOrEmpty(line.ItemId))
                _wholesaleModeSeenLines.Add(line.ItemId);
    }

    /// <summary>После каждого обновления строк: другой или пустой чек — тумблер в «Розничный»; в оптовом
    /// режиме новые строки с оптовой ценой сразу по опту (уже бывшие строки не трогаем — их могли
    /// снять галочкой вручную).</summary>
    private void ApplyWholesaleModeToNewLines()
    {
        if (_applyingWholesaleMode)
            return;
        // Пустой чек сбрасывает режим, только если в нём уже были строки (чек оплачен или очищен):
        // включить «Оптовый» до первого скана можно.
        var newReceipt = (Lines.Count == 0 && _wholesaleModeSeenLines.Count > 0) || _wholesaleModeSessionId != _activeSessionId;
        // 2026-11-21 («Базар», режим «Опт», пункт 6 задания): оптовая цена по умолчанию — новый чек начинается «Оптовым» (только у кассира с правом на цену; кассир может снять тумблер на этом чеке).
        // Вне «Базара» и в режиме «Розница» умолчание — «Розничный», как всегда.
        var wholesaleDefault = BazaarModules.WholesaleMode && HasPriceRightQuiet;
        if (newReceipt)
        {
            if (_isWholesaleMode != wholesaleDefault)
            {
                _isWholesaleMode = wholesaleDefault;
                OnPropertyChanged(nameof(IsWholesaleMode));
            }
            RememberWholesaleModeLines(); // чек и его строки учтены: тумблер, который кассир потом снимет, больше не возвращается
        }
        if (!_isWholesaleMode)
        {
            RememberWholesaleModeLines();
            return;
        }

        var fresh = Lines.Where(l => !string.IsNullOrEmpty(l.ItemId) && !_wholesaleModeSeenLines.Contains(l.ItemId)).ToList();
        foreach (var line in fresh)
            _wholesaleModeSeenLines.Add(line.ItemId);
        var toWholesale = fresh.Where(l => l.CanWholesale && !l.IsWholesale).ToList();
        if (toWholesale.Count == 0)
            return;
        _applyingWholesaleMode = true;
        try
        {
            foreach (var line in toWholesale)
                ToggleWholesale(line, refresh: false);
            RefreshFromCart();
        }
        finally
        {
            _applyingWholesaleMode = false;
        }
        RememberWholesaleModeLines();
    }

    private double UnitCostOf(CartLineItemVm line) => UnitCostOf(line.ProductId, line.SalePackageId);

    private double UnitCostOf(string? productId, string? salePackageId)
    {
        if (string.IsNullOrWhiteSpace(productId) || _catalogLookup?.Invoke(productId) is not { } tile || tile.PurchasePrice <= 0)
            return 0;
        // 2026-11-13: закупка упаковки = закупка базовой единицы × множитель (для проверки «ниже закупки» и убытка).
        if (SaleUnitOfLine(productId, salePackageId) is { Factor: > 0m } saleUnit)
            return tile.PurchasePrice * (double)saleUnit.Factor;
        if (!string.IsNullOrWhiteSpace(salePackageId) && tile.PieceOption is { QuantityInPackage: > 0 } piece
            && string.Equals(piece.Id, salePackageId, StringComparison.OrdinalIgnoreCase))
            return tile.PurchasePrice / piece.QuantityInPackage;
        return tile.PurchasePrice;
    }

    /// <summary>2026-11-13 (сервер bc1112): есть ли у кассира право «Продажа ниже закупки» (can_sell_below_cost). Нет сервиса прав (тесты, автономный режим) — не ограничиваем.</summary>
    public bool CanSellBelowCost => _permissions is null || _permissions.HasPermission(PosPermissions.SellBelowCost);

    private static decimal ToMoney(double v) => double.IsFinite(v) ? (decimal)v : 0m;

    /// <summary>2026-11-13: строки чека, проданные после скидки (на строку и/или на чек — <paramref name="orderDiscount"/>) ниже закупки. Закупочной цены нет — не проверяем. Вызывать на UI-потоке.</summary>
    private IReadOnlyList<BelowCostHit> FindBelowCostHits(double orderDiscount) =>
        BelowCostGuard.Find(
            Lines.Select(l => new BelowCostLine(l.Title, ToMoney(UnitCostOf(l)), ToMoney(l.Quantity), ToMoney(l.LineTotal), l.HasDiscount || l.IsManualPrice)).ToList(),
            ToMoney(orderDiscount));

    /// <summary>2026-10-20 (живой аудит кассы, К5): тот же расчёт убытка, что LossWarningText, но прямо по чеку (корзине), а не по
    /// строкам экрана. Окно кассы записывает скидку в чек БЕЗ обновления экрана и экрана покупателя, спрашивает «Продажа в
    /// убыток… применить?» по этому тексту и только после «Да» показывает скидку (раньше покупатель видел её до ответа).
    /// null — убытка нет.</summary>
    public string? LossWarningTextFromCart(bool afterPriceChange = false)
    {
        try
        {
            if (!_cart.HasCart || _cart.Root.ValueKind != JsonValueKind.Object)
                return null;
            var root = _cart.Root;
            var items = CartDisplayHelper.EnumerateItems(root).ToList();
            static double TotalOf(JsonElement it) =>
                double.TryParse(CartDisplayHelper.LineTotal(it), NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0;
            var orderDiscount = CartTotalsCalculator.Calculate(root).OrderDiscount;
            var gross = items.Sum(it => Math.Max(0, TotalOf(it)));
            var share = gross > 0 ? Math.Clamp(orderDiscount / gross, 0, 1) : 0;
            var loss = new List<(string Title, double Loss)>();
            foreach (var it in items)
            {
                var cost = UnitCostOf(CartDisplayHelper.TryProductId(it), CartDisplayHelper.SalePackageId(it));
                var qty = CartDisplayHelper.LineQuantity(it);
                var lineTotal = TotalOf(it);
                var hasDiscount = CartDisplayHelper.EffectiveLineDiscount(it) > 1e-6 || ReceiptSnapshotCartEditor.IsManualPriceLine(it) // 2026-12-03
                                  || lineTotal + 1e-6 < CartDisplayHelper.UnitPrice(it) * qty;
                if (cost <= 0 || !(hasDiscount || share > 0))
                    continue;
                var net = Math.Max(0, lineTotal) * (1 - share);
                var value = Math.Round(Math.Max(0, cost * qty - net), 2);
                if (value > 0.005)
                    loss.Add((CartDisplayHelper.ItemName(it), value));
            }
            if (loss.Count == 0)
                return null;
            var total = loss.Sum(l => l.Loss);
            var lossWord = Tr.T("убыток", "зыян", "loss", "zarar", "zarar");
            var list = string.Join("\n", loss.Take(5).Select(l => $"• {l.Title}: {lossWord} {MoneyText.Som(l.Loss)}"));
            PosLogger.Log($"{(afterPriceChange ? "Цена" : "Скидка")} в убыток: {total:0.00} сом по {loss.Count} поз. (до применения).", "CART");
            if (afterPriceChange) // 2026-12-03: правка цены, а не скидка
                return Tr.T($"С такой ценой товар продаётся дешевле закупки — убыток {MoneyText.Amount(total)} сом.\n{list}",
                    $"Мындай баа менен товар сатып алуу баасынан арзан сатылат — зыян {MoneyText.Amount(total)} сом.\n{list}",
                    $"At this price the item sells below cost — loss {MoneyText.Amount(total)} som.\n{list}",
                    $"Bu fiyatla ürün alış fiyatının altında satılıyor — zarar {MoneyText.Amount(total)} som.\n{list}",
                    $"Bunday narxda mahsulot xarid narxidan arzon sotiladi — zarar {MoneyText.Amount(total)} so'm.\n{list}");
            return Tr.T(
                $"Со скидкой товар продаётся дешевле закупки — убыток {MoneyText.Amount(total)} сом.\n{list}",
                $"Арзандатуу менен товар сатып алуу баасынан арзан сатылат — зыян {MoneyText.Amount(total)} сом.\n{list}",
                $"With this discount the item sells below cost — loss {MoneyText.Amount(total)} som.\n{list}",
                $"Bu indirimle ürün alış fiyatının altında satılıyor — zarar {MoneyText.Amount(total)} som.\n{list}",
                $"Chegirma bilan mahsulot xarid narxidan arzon sotilmoqda — zarar {MoneyText.Amount(total)} so'm.\n{list}");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Убыток по чеку до применения скидки не посчитан: {ex.Message}", "WARNING");
            return null;
        }
    }

    /// <summary>Скидка увела чек в убыток — предупреждение кассиру (после скидки на чек или на позицию).</summary>
    public void WarnIfSellingAtLoss()
    {
        if (LossWarningText() is { } text)
            _prompts.ShowWarning(text);
    }

    /// <summary>2026-10-04, клиент: «если скидку случайно выдать в убыток — предупреждающий экран, и только
    /// после подтверждения (кнопка «Я знаю что делаю») добавить скидку». Текст предупреждения или null,
    /// если после скидки убытка нет.</summary>
    public string? LossWarningText()
    {
        UpdateLossMarks();
        var loss = Lines.Where(l => l.HasLoss).ToList();
        if (loss.Count == 0)
            return null;
        var total = loss.Sum(l => l.LossAmount);
        var list = string.Join("\n", loss.Take(5).Select(l => $"• {l.Title}: {l.LossDisplayText}"));
        PosLogger.Log($"Скидка в убыток: {total:0.00} сом по {loss.Count} поз.", "CART");
        return Tr.T(
            $"Со скидкой товар продаётся дешевле закупки — убыток {MoneyText.Amount(total)} сом.\n{list}",
            $"Арзандатуу менен товар сатып алуу баасынан арзан сатылат — зыян {MoneyText.Amount(total)} сом.\n{list}",
            $"With this discount the item sells below cost — loss {MoneyText.Amount(total)} som.\n{list}",
            $"Bu indirimle ürün alış fiyatının altında satılıyor — zarar {MoneyText.Amount(total)} som.\n{list}",
            $"Chegirma bilan mahsulot xarid narxidan arzon sotilmoqda — zarar {MoneyText.Amount(total)} so'm.\n{list}");
    }

    /// <summary>2026-10-15: снимок убыточных строк чека ДО оплаты. Раньше журнал убытков писался после
    /// CheckoutAsync(...).ConfigureAwait(false): UpdateLossMarks правил свойства строк не с UI-потока
    /// («Call from invalid thread» глотался try/catch — запись терялась), а _cart.Root к тому моменту
    /// уже новая пустая корзина — скидка на весь чек терялась, убыток занижался. Вызывать на UI-потоке;
    /// строки не меняет. <paramref name="orderDiscount"/> — скидка на чек из окна оплаты (с бонусами).</summary>
    private List<LossSaleLine> CaptureLossLines(double orderDiscount)
    {
        var result = new List<LossSaleLine>();
        try
        {
            var gross = Lines.Sum(l => Math.Max(0, l.LineTotal));
            var share = gross > 0 ? Math.Clamp(orderDiscount / gross, 0, 1) : 0;
            foreach (var line in Lines)
            {
                var cost = UnitCostOf(line);
                if (cost <= 0 || !(line.HasDiscount || line.IsManualPrice || share > 0))
                    continue;
                var net = Math.Max(0, line.LineTotal) * (1 - share);
                var loss = Math.Round(Math.Max(0, cost * line.Quantity - net), 2);
                if (loss <= 0.005)
                    continue;
                result.Add(new LossSaleLine
                {
                    Title = line.Title,
                    Quantity = line.Quantity,
                    Unit = line.Unit,
                    UnitPrice = line.UnitPrice,
                    UnitCost = cost,
                    Net = Math.Round(cost * line.Quantity - loss, 2),
                    Loss = loss,
                });
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Убыток по чеку не посчитан: {ex.Message}", "WARNING");
        }
        return result;
    }

    /// <summary>Оплаченный чек с убытком — в журнал для программы владельца (LossSalesStore).
    /// 2026-10-15: пишет из снимка <see cref="CaptureLossLines"/>, снятого до оплаты, — UI не трогает,
    /// можно вызывать с любого потока.</summary>
    private static void RecordLossSale(string? saleId, IReadOnlyList<LossSaleLine>? lossLines)
    {
        try
        {
            if (lossLines is not { Count: > 0 })
                return;
            LossSalesStore.Append(new LossSaleRecord
            {
                At = DateTimeOffset.Now,
                SaleId = saleId,
                Cashier = PosApp.CurrentUserDisplayName ?? "",
                Lines = lossLines.ToList(),
            });
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Продажа в убыток не записана: {ex.Message}", "WARNING");
        }
    }

    public void AddProductFromCatalog(CatalogProductTileVm product, string? lineNameOverride = null)
    {
        if (product is null)
            return;

        try
        {
            EnsureCartInitialized();
            var qty = ParseQuantity(ManualQuantity, product.MustWeigh, QuantityRules.ForTile(product)); // 2026-10-26 (ХМ2)
            if (qty > MaxLineQuantity) // 2026-11-01 (К-07): в «Кол-во» попал штрихкод — товар не добавляем, количество сбрасываем
            {
                ManualQuantity = "1";
                ShowQuantityWarning(QuantityTooLargeMessage());
                return;
            }
            var before = SnapshotQuantities();
            if (string.IsNullOrWhiteSpace(lineNameOverride))
                _cart.AddItem(product, qty);
            else
                _cart.AddItem(product, qty, lineNameOverride);
            SyncLinesAndTotals();
            // Количество всегда сбрасывается на 1 после добавления — иначе следующий товар
            // (в том числе штучный после весового или после упаковки) молча добавится с чужим
            // количеством вместо ожидаемой 1 штуки.
            ManualQuantity = "1";
            AfterProductAdded(before);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CART add failed: {ex}", "CART");
            _prompts.ShowError(Tr.T("Не удалось добавить товар в чек.", "Товарды чекке кошуу мүмкүн болгон жок.", "Could not add the product to the receipt.", "Ürün fişe eklenemedi.", "Mahsulotni chekka qo'shib bo'lmadi."));
        }
    }

    /// <summary>2026-11-26 («По сумме» в окне «Взвесить»): весовой товар на введённую сумму — вес до грамма и точная сумма строки (на сервер уйдёт line_total, чек ровно на сумму).
    /// Нельзя (нет признака сервера, акция, скидка в строке) — вес добавляется обычным способом, вес × цена.</summary>
    public void AddWeighedByAmount(CatalogProductTileVm product, double kg, decimal amount)
    {
        if (product is null || kg <= 0)
            return;

        try
        {
            EnsureCartInitialized();
            var before = SnapshotQuantities();
            if (!ReceiptSnapshotCartEditor.AddWeighedAmount(_cart, product, kg, amount))
                _cart.AddItem(product, kg);
            SyncLinesAndTotals();
            ManualQuantity = "1";
            AfterProductAdded(before);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CART add (by amount) failed: {ex}", "CART");
            _prompts.ShowError(Tr.T("Не удалось добавить товар в чек.", "Товарды чекке кошуу мүмкүн болгон жок.", "Could not add the product to the receipt.", "Ürün fişe eklenemedi.", "Mahsulotni chekka qo'shib bo'lmadi."));
        }
    }

    /// <summary>Поштучная продажа из упаковки: количество и цена строки заданы явно вызывающим
    /// кодом (диалог выбора "Целая пачка / Поштучно"), а не полем ManualQuantity. salePackageId —
    /// ID упаковки на сервере (ProductPackageOption.Id): при оформлении уходит как
    /// "sale_package_id" вместо unit_price, как делает сайт — иначе сервер отклоняет цену за
    /// штуку проверкой "не ниже закупочной", даже если она настроена корректно.</summary>
    public void AddProductFromCatalogWithOverride(
        CatalogProductTileVm product, double quantity, double unitPriceOverride, string? salePackageId = null)
    {
        if (product is null || quantity <= 0)
            return;

        try
        {
            EnsureCartInitialized();
            var before = SnapshotQuantities();
            _cart.AddItem(product, quantity, unitPriceOverride, salePackageId);
            SyncLinesAndTotals();
            AfterProductAdded(before);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CART add (piece) failed: {ex}", "CART");
            _prompts.ShowError(Tr.T("Не удалось добавить товар в чек.", "Товарды чекке кошуу мүмкүн болгон жок.", "Could not add the product to the receipt.", "Ürün fişe eklenemedi.", "Mahsulotni chekka qo'shib bo'lmadi."));
        }
    }

    /// <summary>2026-11-13 (ответ Умара, строймаркет): добавить товар в единице продажи (упаковка 1,44 м²). Количество — в упаковках (поле «Количество» кассы, по умолчанию 1);
    /// остаток проверяется в базовых единицах: чек + это добавление (qty × factor) не больше остатка за вычетом отложенных и других открытых чеков. Не хватает — предупреждение,
    /// строка не добавляется (на сервере продажа не пройдёт). Опт — по режиму «Оптовый» чека, если у упаковки есть оптовая цена.</summary>
    private async Task AddScannedSaleUnitAsync(CatalogProductTileVm product, ProductSaleUnits.Unit unit)
    {
        // 2026-11-14 (ответ Умара 13.11 вечер): сервер знает упаковку только по id — без id не продаём, говорим понятно.
        if (!unit.HasServerId)
        {
            await RunOnUiThreadAsync(() => _prompts.ShowWarning(SaleUnitNotSavedException.Text)).ConfigureAwait(false);
            return;
        }

        var qty = ParseQuantity(ManualQuantity, false);
        if (qty > MaxLineQuantity)
        {
            await RunOnUiThreadAsync(() =>
            {
                ManualQuantity = "1";
                ShowQuantityWarning(QuantityTooLargeMessage());
            }).ConfigureAwait(true);
            return;
        }

        var needed = QuantityRules.ToMoneyDecimal(qty) * unit.Factor;
        var inCart = CartDisplayHelper.EnumerateItems(_cart.Root)
            .Where(it => string.Equals(CartDisplayHelper.TryProductId(it), product.Id, StringComparison.OrdinalIgnoreCase))
            .Sum(it => CartDisplayHelper.LineQuantityInStockUnits(it, product));
        var available = _stockLimitLookup?.Invoke(product.Id, null);
        if (available is { } free && !product.IsService && QuantityRules.ToMoneyDecimal(inCart) + needed > QuantityRules.ToMoneyDecimal(free) + 0.0005m)
        {
            var left = Math.Max(0d, free - inCart).ToString("0.###", CultureInfo.InvariantCulture);
            await RunOnUiThreadAsync(() => _prompts.ShowWarning(Tr.T(
                $"«{product.Title}»: не хватает остатка для {qty:0.###} × {unit.Label(product.Unit)}. Можно добавить ещё {left} {product.Unit}.",
                $"«{product.Title}»: {qty:0.###} × {unit.Label(product.Unit)} үчүн калдык жетишсиз. Дагы {left} {product.Unit} кошсо болот.",
                $"“{product.Title}”: not enough stock for {qty:0.###} × {unit.Label(product.Unit)}. You can add {left} {product.Unit} more.",
                $"«{product.Title}»: {qty:0.###} × {unit.Label(product.Unit)} için stok yetersiz. {left} {product.Unit} daha eklenebilir.",
                $"«{product.Title}»: {qty:0.###} × {unit.Label(product.Unit)} uchun qoldiq yetarli emas. Yana {left} {product.Unit} qo'shish mumkin."))).ConfigureAwait(false);
            return;
        }

        await RunOnUiThreadAsync(() => AddSaleUnitFromCatalog(product, unit, qty)).ConfigureAwait(true);
    }

    /// <summary>2026-11-13: строка чека в единице продажи (см. <see cref="AddScannedSaleUnitAsync"/>); оптовая цена упаковки — в оптовом режиме чека.</summary>
    public void AddSaleUnitFromCatalog(CatalogProductTileVm product, ProductSaleUnits.Unit unit, double quantity)
    {
        if (product is null || unit is null || quantity <= 0)
            return;
        if (!unit.HasServerId) // 2026-11-14: упаковка без id ещё не сохранена на сервере
        {
            _prompts.ShowWarning(SaleUnitNotSavedException.Text);
            return;
        }

        try
        {
            EnsureCartInitialized();
            var before = SnapshotQuantities();
            _cart.AddSaleUnitItem(product, unit.Key, quantity, _isWholesaleMode && unit.WholesalePrice is > 0m);
            SyncLinesAndTotals();
            ManualQuantity = "1";
            AfterProductAdded(before);
            CartMessage = $"{unit.Label(product.Unit)} × {quantity:0.###}";
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CART add (sale unit) failed: {ex}", "CART");
            _prompts.ShowError(Tr.T("Не удалось добавить товар в чек.", "Товарды чекке кошуу мүмкүн болгон жок.", "Could not add the product to the receipt.", "Ürün fişe eklenemedi.", "Mahsulotni chekka qo'shib bo'lmadi."));
        }
    }

    /// <summary>2026-10-01, магазин одежды: вариант товара (размер/цвет) по цене варианта.</summary>
    public void AddVariantFromCatalog(
        CatalogProductTileVm product, double quantity, double unitPrice, string variantId, string label, string? size, string? color)
    {
        if (product is null || quantity <= 0 || string.IsNullOrWhiteSpace(variantId))
            return;

        try
        {
            EnsureCartInitialized();
            var before = SnapshotQuantities();
            _cart.AddVariantItem(product, quantity, unitPrice, variantId, label, size, color);
            SyncLinesAndTotals();
            AfterProductAdded(before);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CART add (variant) failed: {ex}", "CART");
            _prompts.ShowError(Tr.T("Не удалось добавить товар в чек.", "Товарды чекке кошуу мүмкүн болгон жок.", "Could not add the product to the receipt.", "Ürün fişe eklenemedi.", "Mahsulotni chekka qo'shib bo'lmadi."));
        }
    }

    // ── 2026-11-06 (Д4-06, VM): отклик на добавление — какая строка добавлена и сколько стало (вид подсвечивает её на 600 мс, «×2» мигает при повторном скане) ──────────
    // Строку статуса «Товар добавлен.» вид (волна В7) убирает, поставив AddFlashUiReady = true; пока этого нет, надпись остаётся, как раньше.

    /// <summary>Вид показывает подсветку добавленной строки и сам поставит true; тогда надпись «Товар добавлен.» не пишется.</summary>
    public bool AddFlashUiReady { get; set; }

    /// <summary>Id строки чека, которую только что добавили или у которой выросло количество.</summary>
    public string? LastAddedItemId { get; private set; }

    /// <summary>Это повторный скан того же товара (строка уже была, количество выросло) — «×N» мигает.</summary>
    public bool LastAddedWasRepeat { get; private set; }

    /// <summary>Количество в добавленной строке после добавления.</summary>
    public double LastAddedQuantity { get; private set; }

    /// <summary>Растёт при каждом добавлении (в том числе повторном скане той же строки) — вид по нему запускает подсветку.</summary>
    public int AddFlashVersion { get; private set; }

    private Dictionary<string, double> SnapshotQuantities()
    {
        var map = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var item in _cart.Items)
            if (!string.IsNullOrEmpty(item.Id))
                map[item.Id!] = item.Quantity;
        return map;
    }

    private void AfterProductAdded(Dictionary<string, double> before)
    {
        string? addedId = null;
        var repeat = false;
        var qty = 0.0;
        foreach (var item in _cart.Items)
        {
            if (string.IsNullOrEmpty(item.Id))
                continue;
            if (!before.TryGetValue(item.Id!, out var old))
            {
                addedId = item.Id;
                repeat = false;
                qty = item.Quantity;
            }
            else if (Math.Abs(old - item.Quantity) > 1e-9)
            {
                addedId = item.Id;
                repeat = true;
                qty = item.Quantity;
                break;
            }
        }
        LastAddedItemId = addedId;
        LastAddedWasRepeat = repeat;
        LastAddedQuantity = qty;
        AddFlashVersion++;
        OnPropertyChanged(nameof(LastAddedItemId));
        OnPropertyChanged(nameof(LastAddedWasRepeat));
        OnPropertyChanged(nameof(LastAddedQuantity));
        OnPropertyChanged(nameof(AddFlashVersion));
        if (!AddFlashUiReady)
            CartMessage = Tr.T("Товар добавлен.", "Товар кошулду.", "Product added.", "Ürün eklendi.", "Mahsulot qo'shildi.");
    }

    public void CreateNewReceipt()
    {
        // 2026-10-02: на пустом чеке «+ Новый чек» не открывает ещё одну пустую вкладку.
        if (LineCount == 0 && GetActiveSession() is { DeferredAt: null } current)
        {
            CartMessage = Tr.T($"«{current.BaseName}» и так пустой — добавляйте товары.", $"«{current.BaseName}» бош — товарларды кошуңуз.",
                $"“{current.BaseName}” is already empty — add products.", $"«{current.BaseName}» zaten boş — ürün ekleyin.", $"«{current.BaseName}» bo'sh — mahsulot qo'shing.");
            return;
        }

        if (!TryEnsureReceiptSlotAvailable())
            return;

        PersistActiveSessionSnapshot();

        var session = new OpenReceiptSession
        {
            Id = Guid.NewGuid().ToString("N"),
            CartJson = "{}",
        };
        _sessions.Add(session);
        RenameReceiptSessions();
        _previousSessionId = _activeSessionId;
        _activeSessionId = session.Id;
        ActiveReceiptTitle = session.BaseName;

        _cart.ResetForNewReceipt();
        SyncLinesAndTotals();
        CartMessage = Tr.T($"Открыт «{session.BaseName}».", $"«{session.BaseName}» ачылды.",
            $"Opened “{session.BaseName}”.", $"«{session.BaseName}» açıldı.", $"«{session.BaseName}» ochildi.");
        RaiseCartCommands();
    }

    /// <param name="closedShiftId">2026-10-17, этап 4: id закрытой смены — для журнала «Удалено из чека»
    /// (к этому моменту PosApp.ActiveShiftId уже пуст).</param>
    public void ClearAfterShiftClose(string? closedShiftId = null)
    {
        // 2026-10-06, стресс-тест перед 1.17.54: «Отложить чек» с 27.09 оставляет чек вкладкой «Отложен ЧЧ:ММ», а закрытие
        // смены стирало все вкладки — отложенный чек пропадал молча (предупреждение спрашивает только про текущий чек).
        // Теперь стирается только текущий чек; другие вкладки с товарами остаются, как раньше оставался список «Отложенные».
        var kept = _sessions
            .Where(s => s.Id != _activeSessionId && GetSessionSummary(s).Lines > 0)
            .ToList();
        // 2026-10-17, этап 4: неоплаченные строки текущего чека, стёртые закрытием смены, — в журнал удалений.
        LogCartRemovals(CurrentCartItems(), CartRemovalLogStore.KindShiftClose, shiftId: closedShiftId);
        _cart.Clear();
        _sessions.Clear();
        EnsurePrimarySession();
        if (kept.Count > 0)
        {
            _sessions.AddRange(kept);
            RenameReceiptSessions();
            PosLogger.Log($"SHIFT: после закрытия смены сохранены вкладки с товарами: {kept.Count}.", "SHIFT");
        }
        SyncLinesAndTotals();
        CartMessage = kept.Count > 0
            ? Tr.T($"Отложенные чеки сохранены: {kept.Count}.", $"Калтырылган чектер сакталды: {kept.Count}.", $"Held receipts kept: {kept.Count}.",
                $"Bekleyen fişler korundu: {kept.Count}.", $"Kutishdagi cheklar saqlandi: {kept.Count}.")
            : "";
        RebuildReceiptTabs();
        PushCustomerDisplay();
        RaiseCartCommands();
    }

    private void SelectReceiptTab(ReceiptTabVm? tab)
    {
        if (tab is null || tab.IsActive || string.IsNullOrWhiteSpace(tab.Id))
            return;

        var target = _sessions.FirstOrDefault(s => s.Id == tab.Id);
        if (target is null)
            return;

        // 2026-10-02, владелец: «если чек пустой, почему автоматически он не закрывается?». Пустая
        // вкладка закрывалась только после оплаты; при переключении на другую она оставалась висеть
        // («Чек 2 • 0 тов.»). Теперь пустую обычную (не отложенную) вкладку, с которой уходят, убираем.
        var leaving = GetActiveSession();
        var dropLeaving = leaving != null && leaving.Id != target.Id && leaving.DeferredAt == null
                          && LineCount == 0 && _sessions.Count > 1;

        PersistActiveSessionSnapshot();
        _previousSessionId = dropLeaving ? null : _activeSessionId;
        _activeSessionId = target.Id;
        if (dropLeaving)
        {
            _sessions.Remove(leaving!);
            PosLogger.Log("Пустая вкладка чека закрыта при переходе на другую.", "CART");
        }
        // Открыли отложенный чек — покупатель вернулся, дальше это обычный чек.
        var wasHeld = target.DeferredAt != null;
        if (wasHeld)
        {
            target.DeferredAt = null;
            RenameReceiptSessions();
        }
        ActiveReceiptTitle = target.BaseName;
        ApplySessionToCart(target);
        SyncLinesAndTotals();
        CartMessage = wasHeld
            ? Tr.T("Отложенный чек снова открыт.", "Калтырылган чек кайра ачылды.", "The held receipt is open again.",
                "Bekleyen fiş yeniden açıldı.", "Kutishdagi chek qayta ochildi.")
            : Tr.T($"Активен «{target.BaseName}».", $"«{target.BaseName}» активдүү.",
                $"Active: “{target.BaseName}”.", $"Etkin: «{target.BaseName}».", $"Faol: «{target.BaseName}».");
        RaiseCartCommands();
    }

    /// <summary>2026-09-26, стресс-тест (149 сканов подряд с паузой 150 мс — в чек попал каждый
    /// второй): пока касса добавляла предыдущий товар, команда была занята (IsBusy и сама
    /// AsyncRelayCommand не пускают повторный запуск), Enter следующего скана отбрасывался, а
    /// очистка поля после добавления стирала уже набранный следующий код. Со сканером это то
    /// же самое: сервис сканера кладёт код в это же поле и зовёт эту же команду. Теперь код
    /// забирается из поля сразу и встаёт в очередь — сканы обрабатываются по порядку, ни один
    /// не теряется, и поле свободно для следующего скана.</summary>
    // 2026-10-27 (аудит кассы, С-4): очередь сканов вынесена в PaymentScanGate — на время оплаты (Hold) сканы копятся и не попадают
    // в оплачиваемый чек; после оплаты (Release) уходят в чек по порядку.
    private readonly PaymentScanGate _scanGate = new();

    /// <summary>2026-10-27 (ревью Ф-3): идёт оплата — сканы только копятся. Телефон-сканер в это время получает «busy», а не «added»,
    /// чтобы товар не ушёл в чек следующего покупателя.</summary>
    public bool IsScanQueueHeld => _scanGate.IsHeld;

    private bool CanAddByBarcode() => !string.IsNullOrWhiteSpace(BarcodeInput);

    private void SubmitBarcodeInput()
    {
        var text = BarcodeInput;
        BarcodeInput = "";
        EnqueueBarcode(text);
    }

    /// <summary>2026-11-27 (вечер): отсканирован QR-бейдж кассира (строка — секрет, не показывать и не писать в журнал).</summary>
    public event Action<string>? CashierBadgeScanned;

    /// <summary>Скан в очередь добавления (поле ввода, «Добавить», сервис сканера).</summary>
    public void EnqueueBarcode(string? barcode)
    {
        if (string.IsNullOrWhiteSpace(barcode))
            return;

        // 2026-11-27: QR-бейдж кассира на открытой кассе — не товар: в чек и в поиск не идёт, в журнал не пишется (код бейджа — ключ входа).
        if (CashierBadgeCode.LooksLikeBadge(barcode))
        {
            // 2026-11-27 (вечер): окно кассы спрашивает «Сменить кассира на …?» (MainWindow.OnCashierBadgeScanned); без окна — только подсказка.
            if (CashierBadgeScanned is { } onBadge)
            {
                onBadge(barcode.Trim());
                return;
            }
            CartMessage = Tr.T("Это QR-бейдж кассира — по нему входят на экране входа. Чтобы сменить кассира: ☰ → «Сменить кассира».",
                "Бул кассирдин QR-бейджи — аны менен кирүү экранында киришет. Кассирди алмаштыруу үчүн: ☰ → «Кассирди алмаштыруу».",
                "This is a cashier QR badge — it is used on the sign-in screen. To switch cashier: ☰ → “Switch cashier”.",
                "Bu bir kasiyer QR rozeti — giriş ekranında kullanılır. Kasiyeri değiştirmek için: ☰ → «Kasiyer değiştir».",
                "Bu kassirning QR-beydji — u bilan kirish ekranida kiriladi. Kassirni almashtirish uchun: ☰ → «Kassirni almashtirish».");
            return;
        }

        if (_scanGate.Enqueue(barcode.Trim()))
            _ = ProcessScanQueueAsync();
        else if (_shiftClosing)
            CartMessage = Tr.T("Идёт закрытие смены — товар добавится сразу после него.", "Смена жабылып жатат — товар андан кийин эле кошулат.",
                "The shift is closing — the item will be added right after.", "Vardiya kapanıyor — ürün hemen ardından eklenecek.",
                "Smena yopilmoqda — mahsulot undan keyin qo'shiladi.");
    }

    private async Task ProcessScanQueueAsync()
    {
        while (_scanGate.TryTakeNext(out var next))
            await AddByBarcodeAsync(next).ConfigureAwait(true);
    }

    /// <summary>2026-09-28, срочно (живая проверка владельца): весы TM-30F печатают этикетку с
    /// префиксом 21 и СУММОЙ в штрихкоде (2101003013207 = «Алма» 0,220 кг × 60 = 13,20), а режим
    /// компании с сервера «по весу» — касса читала 01320 как 1,320 кг и брала 79,20. Ручная
    /// настройка в окне TM-30F оказалась незаметной. Теперь при ПЕРВОМ скане этикетки с
    /// нестандартным префиксом (не 20 и не 25) касса один раз спрашивает, что напечатано, показывает
    /// оба варианта в деньгах и запоминает ответ для этого префикса на этом компьютере.</summary>
    private async Task<WeightBarcodeParseResult> ConfirmWeightBarcodeKindAsync(
        string barcode, WeightBarcodeParseResult weighted, CatalogProductTileVm product)
    {
        var code = barcode.Trim();
        var prefix = code[..2];
        if (prefix is "20" or "25")
            return weighted;
        var prefs = UserPreferences.Instance;
        var amountSet = UserPreferences.ParseAmountPrefixes(prefs.ScaleAmountPrefixes);
        var weightSet = UserPreferences.ParseAmountPrefixes(prefs.ScaleWeightPrefixes);
        if (amountSet.Contains(prefix) || weightSet.Contains(prefix))
            return weighted;

        var useCodeLayout = string.Equals(WeightBarcodeParser.Layout, "code", StringComparison.OrdinalIgnoreCase);
        if (!int.TryParse(useCodeLayout ? code.Substring(8, 4) : code.Substring(7, 5), out var raw) || raw <= 0)
            return weighted;
        var price = LocalCartService.ParsePrice(product.PriceLine);
        var asWeight = new WeightBarcodeParseResult(weighted.ProductCode, raw / 1000.0, WeightBarcodeValueKind.Weight);
        var amountValue = WeightBarcodeParser.AmountFromRaw(raw, WeightBarcodeParser.AmountUnit);
        var asAmount = new WeightBarcodeParseResult(weighted.ProductCode, amountValue, WeightBarcodeValueKind.Amount);
        var inv = CultureInfo.InvariantCulture;
        var wKg = asWeight.Value.ToString("0.000", inv);
        var wSum = (asWeight.Value * price).ToString("0.00", inv);
        var aSum = asAmount.Value.ToString("0.00", inv);
        var aKg = price > 0 ? asAmount.ResolveWeightKg(price).ToString("0.000", inv) : "?";
        var name = product.Title;

        // 2026-10-22 (модалки, пакет 1): кнопки — сами ответы: «Сумма … сом» (главная) и «Вес … кг» (вторая; Esc и ✕ — тоже
        // «вес», как прежнее «Нет»). Текст больше не называет кнопки «Да» / «Нет». Смысл ответов и запоминание — прежние.
        // 2026-11-11: правила штрихкода задаются в программе владельца и едут в кассы через облако — подсказка «где поменять» ведёт туда.
        var isAmount = await _prompts.ConfirmAsync(Tr.T(
            $"Этикетка весов с префиксом {prefix} ({name}). Что напечатано на этикетке — сумма или вес?\n\nСумма: {aSum} сом (вес {aKg} кг)\nВес: {wKg} кг (сумма {wSum} сом)\n\nСверьте с этикеткой. Ответ запомнится для префикса {prefix}; поменять — в программе владельца: Товары → Весы.",
            $"{prefix} префикстүү тараза этикеткасы ({name}). Этикеткада эмне басылган — сумма же салмак?\n\nСумма: {aSum} сом (салмагы {aKg} кг)\nСалмак: {wKg} кг (суммасы {wSum} сом)\n\nЭтикетка менен салыштырыңыз. Жооп {prefix} префикси үчүн эсте калат; өзгөртүү — ээсинин программасында: Товарлар → Тараза.",
            $"Scale label with prefix {prefix} ({name}). What is printed on the label — total or weight?\n\nTotal: {aSum} som (weight {aKg} kg)\nWeight: {wKg} kg (total {wSum} som)\n\nCompare with the label. The answer is remembered for prefix {prefix}; change it in the owner's program: Products → Scales.",
            $"{prefix} önekli terazi etiketi ({name}). Etikette ne basılı — tutar mı ağırlık mı?\n\nTutar: {aSum} som (ağırlık {aKg} kg)\nAğırlık: {wKg} kg (tutar {wSum} som)\n\nEtiketle karşılaştırın. Cevap {prefix} öneki için hatırlanır; değiştirmek için işletme sahibi programında: Ürünler → Tartılar.",
            $"{prefix} prefiksli tarozi yorlig'i ({name}). Yorliqda nima bosilgan — summa yoki vazn?\n\nSumma: {aSum} so'm (vazn {aKg} kg)\nVazn: {wKg} kg (summa {wSum} so'm)\n\nYorliq bilan solishtiring. Javob {prefix} prefiksi uchun eslab qolinadi; o'zgartirish — egasi dasturida: Mahsulotlar → Tarozilar."),
            Tr.T($"Сумма {aSum} сом", $"Суммасы {aSum} сом", $"Total {aSum} som", $"Tutar {aSum} som", $"Summa {aSum} so'm"),
            Tr.T($"Вес {wKg} кг", $"Салмак {wKg} кг", $"Weight {wKg} kg", $"Ağırlık {wKg} kg", $"Vazn {wKg} kg")).ConfigureAwait(true);

        if (isAmount)
        {
            amountSet.Add(prefix);
            weightSet.Remove(prefix);
        }
        else
        {
            weightSet.Add(prefix);
            amountSet.Remove(prefix);
        }
        prefs.ScaleAmountPrefixes = string.Join(",", amountSet.OrderBy(p => p, StringComparer.Ordinal));
        prefs.ScaleWeightPrefixes = string.Join(",", weightSet.OrderBy(p => p, StringComparer.Ordinal));
        WeightBarcodeParser.AmountPrefixes = amountSet;
        // 2026-09-28: и правило «вес» — парсер теперь учитывает его сам (WeightPrefixes), даже
        // если режим компании прочёл бы этот префикс как сумму (Настройки → Весы → «Штрих-код»).
        WeightBarcodeParser.WeightPrefixes = weightSet;
        prefs.SaveToDisk();
        PosLogger.Log($"[SCALE] prefix {prefix} confirmed as {(isAmount ? "amount" : "weight")} by cashier", "CART");
        return isAmount ? asAmount : asWeight;
    }

    /// <summary>2026-11-05: цифры значения (5 или 4) из весового штрихкода по раскладке компании.</summary>
    private static bool TryReadLabelRaw(string barcode, out int raw)
    {
        raw = 0;
        var code = barcode.Trim();
        if (code.Length != 13)
            return false;
        var useCodeLayout = string.Equals(WeightBarcodeParser.Layout, "code", StringComparison.OrdinalIgnoreCase);
        return int.TryParse(useCodeLayout ? code.Substring(8, 4) : code.Substring(7, 5), out raw) && raw > 0;
    }

    /// <summary>2026-11-05, срочный хотфикс (весы TM-30F у клиента: 2500001768001 = «Банан» 3,840 кг × 200 = 768,00 сом, цифры 76800 — тыйыны):
    /// у компании на сервере стояло «som», касса читала 76 800 сом и вес 384 кг. Защита перед добавлением весового товара по этикетке:
    /// (1) режим «сумма», цена известна, при текущей единице вес больше 600 кг, а при другой — реальный → один раз спрашиваем
    /// «Исправить единицу суммы?» (Да — запоминается на этой кассе навсегда, важнее сайта); товар не найден или режим «вес» — не угадываем;
    /// (2) вес всё равно больше 600 кг → предупреждение «проверьте этикетку/единицу суммы»: «Всё равно добавить» / «Отмена» (по умолчанию не добавлять).
    /// Возвращает исправленный разбор либо null — товар не добавлять.</summary>
    private async Task<WeightBarcodeParseResult?> GuardWeightBarcodeAsync(string barcode, WeightBarcodeParseResult weighted, CatalogProductTileVm product)
    {
        var price = LocalCartService.ParsePrice(product.PriceLine);
        var weightKg = weighted.ResolveWeightKg(price);
        if (!WeightBarcodeParser.IsUnrealisticLabel(weighted, weightKg))
        {
            // 2026-11-06 (жалоба «у Rongta не видит суммы больше 999»): поле суммы на этикетке заполнено до предела (все девятки) — весы не вместили настоящую сумму.
            // Вместо молчаливой продажи на предельную сумму — понятное сообщение; «Всё равно добавить» оставляет прежнее поведение.
            if (weighted.Kind == WeightBarcodeValueKind.Amount && WeightBarcodeParser.IsAmountFieldFull(barcode))
            {
                var proceed = await _prompts.ConfirmAsync(RongtaBarcodeFormat.AmountFieldFullMessage(weighted.Value),
                    Tr.T("Всё равно добавить", "Баары бир кошуу", "Add anyway", "Yine de ekle", "Baribir qo'shish"),
                    Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(true);
                if (!proceed)
                {
                    PosLogger.Log($"[SCALE] label {barcode}: amount field is full ({weighted.Value:0.00}), rejected by cashier", "CART");
                    return null;
                }
            }
            return weighted;
        }

        var inv = CultureInfo.InvariantCulture;
        var name = product.Title;
        if (weighted.Kind == WeightBarcodeValueKind.Amount && price > 0 && TryReadLabelRaw(barcode, out var raw)
            && WeightBarcodeParser.SuggestAmountUnit(raw, price, WeightBarcodeParser.AmountUnit) is { } other)
        {
            var fixedAmount = WeightBarcodeParser.AmountFromRaw(raw, other);
            var fixedKg = new WeightBarcodeParseResult(weighted.ProductCode, fixedAmount, WeightBarcodeValueKind.Amount).ResolveWeightKg(price);
            var amountNow = weighted.Value.ToString("0.##", inv);
            var kgNow = weightKg.ToString("0.###", inv);
            var sumNew = fixedAmount.ToString("0.00", inv);
            var kgNew = fixedKg.ToString("0.###", inv);
            var tiyin = other == WeightBarcodeParser.UnitTiyin;
            var fix = await _prompts.ConfirmAsync(Tr.T(
                $"«{name}»: по этикетке выходит {amountNow} сом и вес {kgNow} кг — так не бывает.\n\nЕсли цифры на этикетке {(tiyin ? "в тыйынах" : "в сомах")}, это {sumNew} сом и {kgNew} кг. Исправить единицу суммы на {(tiyin ? "тыйыны" : "сомы")}? Запомнится на этой кассе (важнее настройки сайта).",
                $"«{name}»: этикетка боюнча {amountNow} сом жана салмагы {kgNow} кг чыгат — мындай болбойт.\n\nЭгер этикеткадагы сандар {(tiyin ? "тыйын менен" : "сом менен")} болсо, бул {sumNew} сом жана {kgNew} кг. Сумманын бирдигин {(tiyin ? "тыйынга" : "сомго")} оңдойбузбу? Ушул кассада эстеп калат (сайттын жөндөөсүнөн маанилүү).",
                $"“{name}”: the label gives {amountNow} som and {kgNow} kg — that cannot be right.\n\nIf the label digits are in {(tiyin ? "tiyin" : "som")}, it is {sumNew} som and {kgNew} kg. Change the amount unit to {(tiyin ? "tiyin" : "som")}? It is remembered on this till (overrides the website setting).",
                $"«{name}»: etikete göre {amountNow} som ve {kgNow} kg çıkıyor — bu olamaz.\n\nEtiketteki haneler {(tiyin ? "tiyin" : "som")} ise, bu {sumNew} som ve {kgNew} kg eder. Tutar birimi {(tiyin ? "tiyin" : "som")} olarak düzeltilsin mi? Bu kasada hatırlanır (site ayarından önemlidir).",
                $"«{name}»: yorliq bo'yicha {amountNow} so'm va {kgNow} kg chiqadi — bunday bo'lmaydi.\n\nAgar yorliqdagi raqamlar {(tiyin ? "tiyinda" : "so'mda")} bo'lsa, bu {sumNew} so'm va {kgNew} kg. Summa birligi {(tiyin ? "tiyin" : "so'm")}ga to'g'rilansinmi? Shu kassada eslab qolinadi (sayt sozlamasidan ustun)."),
                Tr.T($"Да, {(tiyin ? "в тыйынах" : "в сомах")}", $"Ооба, {(tiyin ? "тыйын менен" : "сом менен")}", $"Yes, in {(tiyin ? "tiyin" : "som")}", $"Evet, {(tiyin ? "tiyin" : "som")}", $"Ha, {(tiyin ? "tiyinda" : "so'mda")}"),
                Tr.T("Нет, не менять", "Жок, өзгөртпөө", "No, keep it", "Hayır, değiştirme", "Yo'q, o'zgartirmaslik")).ConfigureAwait(true);
            if (fix)
            {
                UserPreferences.Instance.SetLocalScaleAmountUnit(other);
                PosLogger.Log($"[SCALE] amount unit fixed to {other} on this till (was {(tiyin ? "som" : "tiyin")}; label {barcode}, price {price})", "CART");
                return new WeightBarcodeParseResult(weighted.ProductCode, fixedAmount, WeightBarcodeValueKind.Amount);
            }
        }

        var kgText = weightKg.ToString("0.###", inv);
        var add = await _prompts.ConfirmAsync(Tr.T(
            $"Вес {kgText} кг — проверьте этикетку и единицу суммы (Настройки → Весы → «Настроить по этикетке»). Товар «{name}» нереально тяжёлый для одной этикетки.",
            $"Салмагы {kgText} кг — этикетканы жана сумманын бирдигин текшериңиз (Жөндөөлөр → Таразалар → «Этикетка боюнча жөндөө»). «{name}» бир этикетка үчүн өтө оор.",
            $"Weight {kgText} kg — check the label and the amount unit (Settings → Scales → “Set up from a label”). “{name}” is unrealistically heavy for one label.",
            $"Ağırlık {kgText} kg — etiketi ve tutar birimini kontrol edin (Ayarlar → Teraziler → «Etiketten ayarla»). «{name}» tek etiket için gerçekçi olmayacak kadar ağır.",
            $"Vazn {kgText} kg — yorliq va summa birligini tekshiring (Sozlamalar → Tarozilar → «Yorliq bo'yicha sozlash»). «{name}» bitta yorliq uchun haddan tashqari og'ir."),
            Tr.T("Всё равно добавить", "Баары бир кошуу", "Add anyway", "Yine de ekle", "Baribir qo'shish"),
            Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(true);
        if (!add)
        {
            PosLogger.Log($"[SCALE] label {barcode}: weight {kgText} kg rejected by cashier", "CART");
            return null;
        }
        return weighted;
    }

    private async Task AddByBarcodeAsync(string barcode)
    {
        // 2026-11-13 (Н-2, одно поле ввода): «3*код», «1,5*код» — количество перед кодом; «3*» отдельно — количество для следующего скана.
        // Количество кладётся в то же поле «Количество», из которого его берёт обычное добавление (правила дробных единиц и остатка — те же).
        string? prefixQuantityText = null;
        if (ScanQuantityPrefix.TryParse(barcode, out var prefixQuantity, out var prefixRest))
        {
            var text = ScanQuantityPrefix.QuantityText(prefixQuantity);
            if (prefixRest.Length == 0)
            {
                await RunOnUiThreadAsync(() =>
                {
                    ManualQuantity = text;
                    CartMessage = Tr.T($"Количество {text} — отсканируйте товар (Esc — отмена).", $"Саны {text} — товарды сканерлеңиз (Esc — жокко чыгаруу).",
                        $"Quantity {text} — scan the product (Esc to cancel).", $"Miktar {text} — ürünü okutun (Esc — iptal).", $"Miqdor {text} — mahsulotni skanerlang (Esc — bekor qilish).");
                }).ConfigureAwait(false);
                return;
            }
            prefixQuantityText = text;
            barcode = prefixRest;
            await RunOnUiThreadAsync(() => ManualQuantity = text).ConfigureAwait(false);
        }
        // 2026-11-28 (аудит штрихкодов): код без управляющих символов (GS, STX/ETX сканера) и без пробелов внутри цифрового кода («4870 2025 21261» набран руками или вставлен
        // из накладной) — как на складе (ProductCodeLookup.Normalize). Раньше такой код не находился, а «Добавить товар» заводил карточку со штрихкодом с пробелами.
        // Буквенные коды (QR клиента NURCRM…, Code 128 с пробелами) не меняются, кроме краёв.
        var normalizedBarcode = ProductCodeLookup.Normalize(barcode);
        if (normalizedBarcode.Length > 0)
            barcode = normalizedBarcode;
        var quantityBeforeScan = ManualQuantity;
        await RunOnUiThreadAsync(() => IsBusy = true).ConfigureAwait(false);
        try
        {
            // 2026-12-10: скидочный купон (NMC + 10 знаков) — раньше QR клиента и поиска товара; в журнал код не пишется (только маска).
            if (CouponCode.TryParse(barcode, out var scannedCoupon))
            {
                await HandleCouponScanAsync(scannedCoupon).ConfigureAwait(true);
                return;
            }

            // 2026-10-04, ТЗ разработчика NurCRM: QR клиента «NURCRM» + 12 цифр телефона проверяем ПЕРВЫМ,
            // до товара и весового кода. Только строки с префиксом NURCRM — обычные штрихкоды идут дальше как
            // были. Раньше строки журнала ниже: полный номер клиента в журнал не пишем (там будет маска).
            if (ClientQrCode.TryParse(barcode, out var clientQr))
            {
                await HandleClientQrAsync(clientQr!).ConfigureAwait(true);
                return;
            }

            // 2026-09-15, диагностика живой жалобы ("штрих-М не читает") — снять после того как
            // разберёмся с реальным примером кода весов Штрих-М: без этой строки не видно, что
            // именно пришло со сканера и на каком именно шаге код не распознался.
            PosLogger.Log(
                $"[DEBUG] Barcode scanned: '{barcode}' (len={barcode.Length}), " +
                $"weightLayout={WeightBarcodeParser.Layout}, weightMode={WeightBarcodeParser.Mode}",
                "CART");
            // 2026-09-30: префиксы весов с прямой отправкой (Rongta — сумма в этикетке), в т.ч. записанные
            // программой владельца на этом компьютере.
            ScaleLabelCodeRegistry.ApplySharedAmountPrefixes();

            // Прямое совпадение по каталогу проверяем ПЕРВЫМ: у любого настоящего EAN-13
            // штрих-кода, начинающегося с "2", контрольная сумма технически валидна (это
            // свойство всех корректно сгенерированных штрих-кодов, не только весовых), поэтому
            // если сначала пробовать распознать код как весовой, обычные товары с барcode,
            // начинающимся на "2", никогда не находились бы — попытка декодировать вес
            // "успешно" срабатывала бы раньше, чем прямой поиск. Весовые же коды с весов
            // никогда не совпадают ни с одним товаром напрямую (каждое взвешивание уникально),
            // так что они всё равно корректно попадут в ветку ниже.
            // 2026-11-13 (ответ Умара 13.11, строймаркет): штрихкод упаковки товара (sale_units[].barcode) — строка в УПАКОВКАХ по цене упаковки; проверяется раньше прочего:
            // у упаковки свой код, а у основного товара его нет среди штрихкодов. Код, совпавший с основным штрихкодом товара, упаковкой не считается.
            if (ProductSaleUnits.FindByBarcode(barcode) is { } saleUnitHit
                && _catalogLookup?.Invoke(saleUnitHit.ProductId) is { } saleUnitProduct
                && !string.Equals(saleUnitProduct.Barcode?.Trim(), barcode.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                await AddScannedSaleUnitAsync(saleUnitProduct, saleUnitHit.Unit).ConfigureAwait(true);
                return;
            }

            var product = _catalogLookup?.Invoke(barcode);

            if (product != null)
            {
                // 2026-11-12 (ХМ3, ТЗ хозмаг): скан коробки (доп. штрихкод с количеством N) в «Хозтоварах» при включённой галочке добавляет N базовых единиц
                // одной строкой, повтор — ещё N. Иначе (другая сфера, галочка выкл, N ≤ 1) — как раньше: +1 и имя варианта.
                if (PackScanRules.Find(product, barcode, out var packQuantity) is { } packVariant)
                {
                    await AddScannedPackAsync(product, packVariant, packQuantity).ConfigureAwait(true);
                    return;
                }

                await AddFoundCatalogProductAsync(product, ResolveVariantLineName(product, barcode)).ConfigureAwait(true);
                return;
            }

            // 2026-10-06, исследование «Кассы для одежды» (О-01): штрихкод размера (этикетка «Платье — 44, Красный»)
            // — сразу этот размер, без окна выбора. Справочник ведёт касса (VariantBarcodeIndex): сервер такой
            // штрихкод пока не находит. Проверяется до весового кода: внутренние штрихкоды размеров тоже бывают на «2».
            if (MarketSpheres.IsClothing && VariantBarcodeIndex.Find(barcode) is { } variantHit)
            {
                var variantProduct = CatalogCacheService.Products.FirstOrDefault(p =>
                    string.Equals(p.Id, variantHit.ProductId, StringComparison.OrdinalIgnoreCase));
                if (variantProduct != null)
                {
                    PosLogger.Log($"[DEBUG] Barcode is a size/color label: product {variantHit.ProductId}, variant {variantHit.Variant.Id}.", "CART");
                    _scannedVariant = (variantHit.ProductId, variantHit.Variant);
                    await AddFoundCatalogProductAsync(variantProduct).ConfigureAwait(true);
                    _scannedVariant = null;
                    return;
                }
            }

            // 2026-12-04 (владелец: «добавь возможность добавить плу весовых товаров в штрих коды»): ценник кассы с PLU весового товара (29 + PLU + 00000). Веса и суммы
            // в нём нет — товар добавляется обычным путём, окно взвешивания спрашивает или берёт вес. Товара с таким PLU нет — дальше как для любого незнакомого кода.
            if (PluShelfBarcode.TryParse(barcode, out var shelfPlu))
            {
                var shelfProduct = PluLabels.FindWeighed(shelfPlu, CatalogCacheService.Products, out var shelfAmbiguous);
                if (shelfAmbiguous)
                {
                    PosLogger.Log($"[SCALE] shelf tag {barcode}: PLU {shelfPlu} belongs to several weighed products — not added", "CART");
                    await RunOnUiThreadAsync(() => _prompts.ShowWarning(PluLabels.Duplicate(shelfPlu))).ConfigureAwait(false);
                    return;
                }
                // Ценник напечатан до смены PLU: номер освободился или перешёл другому товару — те же вопросы, что для этикетки весов.
                if (ScalePluHistory.CheckLabel(shelfPlu.ToString("00000", CultureInfo.InvariantCulture), shelfProduct) is { } staleTag)
                {
                    if (staleTag.Kind == ScalePluHistory.LabelProblemKind.Freed)
                    {
                        await RunOnUiThreadAsync(() => _prompts.ShowWarning(staleTag.Message)).ConfigureAwait(false);
                        return;
                    }
                    if (!await _prompts.ConfirmAsync(staleTag.Message, Tr.T("Добавить", "Кошуу", "Add", "Ekle", "Qo'shish"),
                            Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(true))
                        return;
                    ScalePluHistory.Accept(staleTag);
                }
                if (shelfProduct != null)
                {
                    PosLogger.Log($"[DEBUG] Barcode is a PLU shelf tag: PLU {shelfPlu}, product {shelfProduct.Id}.", "CART");
                    await AddFoundCatalogProductAsync(shelfProduct).ConfigureAwait(true);
                    return;
                }
            }

            // Штрих-код весов (Штрих-М и совместимые) несёт вес прямо в самом коде — обычным
            // поиском по штрих-коду товар так не найти, код на каждое взвешивание уникален.
            // 2026-10-06 (Р-08, магазин одежды): в сфере «Одежда» весовых этикеток обычно нет, а внутренние
            // штрихкоды одежды начинаются на «2» — незнакомый код на «2» открывал «сумма или вес?». Там весовой
            // код разбираем, только если кассир явно настроил этот префикс (Настройки → Весы → «Штрих-код»).
            if (WeightBarcodeAllowedHere(barcode) && WeightBarcodeParser.TryParse(barcode, out var weighted))
            {
                PosLogger.Log(
                    $"[DEBUG] Barcode parsed as weight/amount code: productCode={weighted.ProductCode}, kind={weighted.Kind}",
                    "CART");
                var weighedProduct = LocalCartService.FindByEmbeddedCode(weighted.ProductCode);
                // 2026-11-13 (сервер «ev1311»: архив освобождает PLU, возврат даёт новый): этикетка со старым PLU не должна молча продать другой товар.
                // PLU свободен — понятное сообщение вместо «не найден»; PLU уже у другого товара — спросить кассира (подтверждение помнится до перезапуска).
                if (ScalePluHistory.CheckLabel(weighted.ProductCode, weighedProduct) is { } staleLabel)
                {
                    if (staleLabel.Kind == ScalePluHistory.LabelProblemKind.Freed)
                    {
                        PosLogger.Log($"[SCALE] label {barcode}: old PLU {weighted.ProductCode} is free — not added", "CART");
                        await RunOnUiThreadAsync(() => _prompts.ShowWarning(staleLabel.Message)).ConfigureAwait(false);
                        return;
                    }

                    var takeNew = await _prompts.ConfirmAsync(staleLabel.Message,
                        Tr.T("Добавить", "Кошуу", "Add", "Ekle", "Qo'shish"),
                        Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(true);
                    if (!takeNew)
                    {
                        PosLogger.Log($"[SCALE] label {barcode}: old PLU {weighted.ProductCode} now belongs to another product — rejected by cashier", "CART");
                        return;
                    }
                    ScalePluHistory.Accept(staleLabel);
                }
                if (weighedProduct is null)
                {
                    // 2026-11-28 (аудит штрихкодов): обычный штрихкод на «20…29» с верной контрольной цифрой (внутренние коды 1С и других программ, коды магазина) у товара,
                    // которого ещё нет в базе кассы (заведён на сайте/другой кассе минуту назад), разбирался как этикетка весов и давал «Весовой товар с PLU N не найден» —
                    // сервер не спрашивали, и товар нельзя было ни продать, ни завести. Если префикс НЕ настроен у магазина как префикс весов, сначала спрашиваем сервер по
                    // этому коду (как для любого незнакомого кода); не нашёлся — прежнее сообщение про PLU. Настроенный префикс весов — сразу сообщение (без задержки).
                    if (!ProductCodeLookup.ScalePrefixConfigured(barcode))
                    {
                        var asRegular = await TryFindProductOnServerAsync(barcode).ConfigureAwait(true);
                        if (asRegular.Product is { } regularProduct)
                        {
                            PosLogger.Log($"[DEBUG] Barcode '{barcode}' looked like a scale label (no PLU match) but is a regular product on the server: {regularProduct.Id}.", "CART");
                            await AddFoundCatalogProductAsync(regularProduct, ResolveVariantLineName(regularProduct, barcode)).ConfigureAwait(true);
                            return;
                        }
                    }
                    // 2026-11-06 (весы РС-200, ТЗ Умара): для весовой этикетки — «Весовой товар с PLU N не найден. Проверьте PLU товара в NurCRM».
                    await RunOnUiThreadAsync(() => _prompts.ShowWarning(ScanMessages.WeightPluNotFound(weighted.ProductCode))).ConfigureAwait(false);
                    return;
                }

                weighted = await ConfirmWeightBarcodeKindAsync(barcode, weighted, weighedProduct).ConfigureAwait(true);
                // 2026-11-05: защита от «384 кг» (неверная единица суммы) — исправить единицу / добавить всё равно / отмена.
                var guarded = await GuardWeightBarcodeAsync(barcode, weighted, weighedProduct).ConfigureAwait(true);
                if (guarded is null)
                    return;
                weighted = guarded;
                var weightKg = weighted.ResolveWeightKg(LocalCartService.ParsePrice(weighedProduct.PriceLine));
                if (_addWeighedProductWithKnownWeight != null)
                {
                    await _addWeighedProductWithKnownWeight(weighedProduct, weightKg).ConfigureAwait(true);
                    // 2026-10-27 (ревью денег, К-4): на этикетке напечатана СУММА — строку помечаем: сверка цен перед оплатой не должна превратить
                    // 91 сом с этикетки в 101 (меняется цена, а вес восстановлен по прежней).
                    if (weighted.Kind == WeightBarcodeValueKind.Amount && weighted.Value > 0)
                        ReceiptSnapshotCartEditor.MarkLabelAmountLine(_cart, weighedProduct.Id, weighted.Value);
                }
                return;
            }

            // 2026-11-06 (весы РС-200, ТЗ Умара): этикетка весов с неверной контрольной цифрой — сканер считал её с ошибкой. Не идём в серверный поиск и не предлагаем «Добавить на склад»:
            // предупреждение «отсканируйте ещё раз», кассир остаётся в поле сканирования.
            if (WeightBarcodeParser.IsCustomLabelWithBadCheckDigit(barcode))
            {
                PosLogger.Log("[DEBUG] Barcode looks like a scale label with a bad EAN-13 check digit — rescan requested.", "CART");
                await RunOnUiThreadAsync(() => _prompts.ShowWarning(ScanMessages.BadScan)).ConfigureAwait(false);
                return;
            }

            PosLogger.Log("[DEBUG] Barcode not in catalog and not a valid weight/amount code.", "CART");

            // 2026-09-17: локальный кэш мог ещё не досинхронизироваться с сайтом (товар
            // добавили/поменяли на сайте только что) — прежде чем сказать кассиру "не найдено",
            // быстро спрашиваем сервер напрямую по этому штрих-коду.
            var serverLookup = await TryFindProductOnServerAsync(barcode).ConfigureAwait(true);
            if (serverLookup.Product is { } serverProduct)
            {
                await AddFoundCatalogProductAsync(serverProduct, ResolveVariantLineName(serverProduct, barcode)).ConfigureAwait(true);
                return;
            }

            if (serverLookup.Unavailable)
            {
                await RunOnUiThreadAsync(() => _prompts.ShowWarning(Tr.T(
                    "Не удалось проверить штрихкод на сервере. Проверьте связь и повторите сканирование; создание нового товара пока недоступно.",
                    "Штрихкодду серверден текшерүү мүмкүн болгон жок. Байланышты текшерип, кайра сканерлеңиз; азырынча жаңы товар түзүү жеткиликсиз.",
                    "The barcode could not be verified with the server. Check the connection and scan again; creating a new product is unavailable for now.",
                    "Barkod sunucuda doğrulanamadı. Bağlantıyı kontrol edip tekrar tarayın; şu anda yeni ürün oluşturma kullanılamıyor.",
                    "Shtrix-kodni serverda tekshirib bo'lmadi. Ulanishni tekshirib qayta skanerlang; hozircha yangi mahsulot yaratib bo'lmaydi."))).ConfigureAwait(false);
                return;
            }

            // 2026-11-11 (разбор «Кыргызстанские штрихкоды», п. 9): обычный EAN-13/EAN-8 с неверной контрольной цифрой — скорее всего ошибка чтения:
            // сначала «Проверьте штрихкод… отсканируйте ещё раз» (кнопка «Всё равно добавить» ведёт к обычному «Добавить товар»).
            if (!await ScanMessages.ConfirmUnknownCodeAsync(_prompts, barcode).ConfigureAwait(true))
                return;

            if (_onBarcodeNotFound != null && !TrainingMode.IsActive) // 2026-11-13 (Н-1): в учебном режиме новый товар не заводим — только сообщение ниже
            {
                // Неизвестный штрих-код (2026-09-07): вместо голого предупреждения — предложить
                // добавить товар на склад (карточка с подставленным кодом) или пропустить.
                await _onBarcodeNotFound(barcode).ConfigureAwait(true);
                return;
            }

            await RunOnUiThreadAsync(() =>
                _prompts.ShowWarning(Tr.T("Товар не найден в каталоге.", "Товар каталогдон табылган жок.", "Product not found in the catalog.", "Ürün katalogda bulunamadı.", "Mahsulot katalogda topilmadi."))).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CART barcode add failed: {ex}", "CART");
            await RunOnUiThreadAsync(() =>
                _prompts.ShowError(Tr.T("Ошибка добавления товара.", "Товарды кошууда ката кетти.", "Error adding the product.", "Ürün eklenirken hata oluştu.", "Mahsulotni qo'shishda xato."))).ConfigureAwait(false);
        }
        finally
        {
            // 2026-11-13 (Н-2): количество из «N*» не было использовано (весовая этикетка — вес в самом коде; товар не найден) — не оставляем его следующему товару.
            if (quantityBeforeScan != "1" && ManualQuantity == quantityBeforeScan && (prefixQuantityText is not null || ScanQuantityPrefix.LooksLikeScaleLabel(barcode)))
            {
                // 2026-12-04: в ценнике с PLU веса нет — сообщения «вес взят из штрихкода» для него не бывает.
                var scaleLabel = ScanQuantityPrefix.LooksLikeScaleLabel(barcode) && !PluShelfBarcode.TryParse(barcode, out _);
                await RunOnUiThreadAsync(() =>
                {
                    ManualQuantity = "1";
                    if (scaleLabel)
                        CartMessage = Tr.T("Весовая этикетка: вес взят из штрихкода, количество перед «*» не применено.",
                            "Салмак этикеткасы: салмак штрихкоддон алынды, «*» алдындагы сан колдонулган жок.",
                            "Scale label: the weight comes from the barcode, the quantity before “*” was not applied.",
                            "Terazi etiketi: ağırlık barkoddan alındı, «*» önündeki miktar uygulanmadı.",
                            "Tarozi yorlig'i: vazn shtrix-koddan olindi, «*» oldidagi miqdor qo'llanmadi.");
                }).ConfigureAwait(false);
            }
            await RunOnUiThreadAsync(() => IsBusy = false).ConfigureAwait(false);
        }
    }

    /// <summary>2026-10-06 (О-01): отсканирован штрихкод размера — вариант уже известен; окно добавления товара
    /// берёт его через <see cref="TakeScannedVariant"/> и не открывает выбор размера.</summary>
    private (string ProductId, ProductVariantDto Variant)? _scannedVariant;

    /// <summary>Вариант из скана штрихкода размера для этого товара (один раз); null — скана размера не было.</summary>
    public ProductVariantDto? TakeScannedVariant(string productId)
    {
        if (_scannedVariant is not { } scanned || !string.Equals(scanned.ProductId, productId, StringComparison.OrdinalIgnoreCase))
            return null;
        _scannedVariant = null;
        return scanned.Variant;
    }

    /// <summary>2026-10-06 (Р-08): в сфере «Одежда» весовой код — только с явно настроенным префиксом.</summary>
    private static bool WeightBarcodeAllowedHere(string barcode)
    {
        if (!MarketSpheres.IsClothing)
            return true;
        var code = barcode.Trim();
        if (code.Length < 2)
            return false;
        var prefix = code[..2];
        var allowed = WeightBarcodeParser.AmountPrefixes.Contains(prefix) || WeightBarcodeParser.WeightPrefixes.Contains(prefix);
        if (!allowed)
            PosLogger.Log($"[DEBUG] Clothing mode: prefix {prefix} is not set up as a scale label — not parsed as weight.", "CART");
        return allowed;
    }

    /// <summary>«Дополнительные штрихкоды» (2026-09-21): если отсканированный код — это доп.
    /// штрихкод варианта (не основной штрихкод товара) и у варианта задано название, строка
    /// чека получает комбинированное имя «Название товара + название варианта» (например,
    /// «Асу вода» + «Клубничный» → «Асу вода Клубничный»), как на сайте. Количество варианта
    /// ("Кол-во в упаковке") здесь намеренно не используется — это просто описательное поле
    /// сайта, а не множитель для количества строки чека.</summary>
    private static string? ResolveVariantLineName(CatalogProductTileVm product, string scannedBarcode)
    {
        var variant = product.AlternateBarcodeVariants?.FirstOrDefault(v =>
            string.Equals(v.Barcode?.Trim(), scannedBarcode, StringComparison.OrdinalIgnoreCase));
        if (variant is null || string.IsNullOrWhiteSpace(variant.Name))
            return null;

        return $"{product.Title} {variant.Name}".Trim();
    }

    /// <summary>2026-11-12 (ХМ3): добавить в чек N единиц по скану коробки. Количество кладётся в поле «Количество» на время добавления
    /// (так делают окна кассы: проверка остатка и ввод идут тем же путём) и возвращается обратно, даже если добавление отменили.
    /// Если кассир заранее набрал количество (2 коробки) — оно умножается на N.</summary>
    private async Task AddScannedPackAsync(CatalogProductTileVm product, AlternateBarcodeVariant variant, double packQuantity)
    {
        var previous = ManualQuantity;
        var typed = double.TryParse(previous?.Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var t)
            && t >= 1d ? Math.Round(t) : 1d;
        var total = packQuantity * typed;
        var text = PackScanRules.QuantityText(total);
        await RunOnUiThreadAsync(() =>
        {
            ManualQuantity = text;
            CartMessage = PackScanRules.Label(variant, packQuantity) + " → +" + text + " " + (product.Unit ?? "");
        }).ConfigureAwait(true);
        try
        {
            await AddFoundCatalogProductAsync(product).ConfigureAwait(true);
        }
        finally
        {
            // Поле обычно сбрасывается само после добавления; если нет (настройка «не сбрасывать») или добавление отменено — вернуть прежнее.
            await RunOnUiThreadAsync(() =>
            {
                if (ManualQuantity == text)
                    ManualQuantity = previous ?? "1";
            }).ConfigureAwait(true);
        }
    }

    private async Task AddFoundCatalogProductAsync(CatalogProductTileVm product, string? lineNameOverride = null)
    {
        if (_addProductFromCatalog != null)
            await _addProductFromCatalog(product, lineNameOverride).ConfigureAwait(true);
        else
            await RunOnUiThreadAsync(() => AddProductFromCatalog(product, lineNameOverride)).ConfigureAwait(false);
    }

    /// <summary>2026-09-17: скан не нашёл товар в локальном кэше — прежде чем показать кассиру
    /// "не найдено", быстро спрашиваем сервер напрямую (поиск по штрих-коду). Локальный кэш
    /// синхронизируется периодически и может на минуту-другую отставать от сайта: товар уже
    /// добавлен/изменён в NurCRM, а кассир ещё не видит его при сканировании. Короткий таймаут
    /// и антидребезг промахов — чтобы повторные сканы несуществующего кода не долбили сервер и
    /// не подвешивали интерфейс, если сети нет вовсе.</summary>
    private sealed record BarcodeServerLookup(CatalogProductTileVm? Product, bool Unavailable);

    private async Task<BarcodeServerLookup> TryFindProductOnServerAsync(string barcode)
    {
        // 2026-10-15: намеренный автономный режим (UseLocalOperations) — товары и так создаются
        // локально (ProductEditDialog), сервер не спрашиваем: сразу «не найдено» → предложение
        // добавить товар, как было до 1.17.58. Проверяем раньше CatalogApi: в автономном
        // запуске API может быть не создан, и это не повод блокировать добавление товара.
        // 2026-10-16: и раньше IsServerOutage — при автономном входе без интернета монитор аварии
        // тоже уходит в Outage, и скан незнакомого кода говорил «сервер недоступен» вместо
        // предложения добавить товар локально.
        if (OfflineModeHelper.UseLocalOperations)
            return new(null, false);

        // 2026-10-15: авария сервера (временная) — «сервер недоступен», новый товар не создаём:
        // иначе после восстановления связи появится дубль товара, который уже есть на сайте.
        if (OfflineModeHelper.IsServerOutage)
            return new(null, true);

        if (string.IsNullOrWhiteSpace(barcode) || PosApp.CatalogApi is null)
            return new(null, true);

        if (_serverBarcodeMissCache.TryGetValue(barcode, out var missedAt) &&
            DateTime.UtcNow - missedAt < ServerBarcodeMissTtl)
            return new(null, false);

        try
        {
            using var cts = new CancellationTokenSource(ServerBarcodeLookupTimeout);
            var results = await PosApp.CatalogApi.ProductsSearchAsync(barcode, limit: 5, cts.Token).ConfigureAwait(true);
            // 2026-11-06 (класс Б, Б-2): запись найденного на сервере товара — общая с ProductCodeLookup (полная карточка, слияние «только пустые поля»,
            // поиск среди доп. штрихкодов); раньше плитка из ответа поиска перезаписывала полную запись пустыми PLU, артикулом, фасовкой и закупкой.
            // 2026-11-28 (аудит штрихкодов): сверка ответа — по всем записям кода (12 ↔ 13 цифр, GTIN-14 ↔ EAN-13), как на складе (ProductCodeLookup.FindOnServerAsync). Раньше только
            // «как пришёл»: сканер дал UPC-A «762497741537», на сервере товар с «0762497741537» — касса считала товар новым и предлагала завести дубль.
            var resolved = await ProductCodeLookup.ResolveServerResultsAsync(PosApp.CatalogApi, results, ProductCodeLookup.Candidates(barcode), PosApp.Settings?.ApiBaseUrl ?? "").ConfigureAwait(true);
            if (resolved.Tile == null)
            {
                if (resolved.Unavailable)
                    return new(null, true);
                _serverBarcodeMissCache[barcode] = DateTime.UtcNow;
                return new(null, false);
            }

            var tile = resolved.Tile;

            PosLogger.Log($"[DEBUG] Barcode '{barcode}' missing from local cache but found on server: productId={tile.Id}.", "CART");
            return new(tile, false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Server barcode fallback lookup failed for '{barcode}': {ex.GetType().Name}: {ex.Message}", "CART");
            return new(null, true);
        }
    }

    /// <summary>2026-10-04, ТЗ 1.17.48 P0-5: пока открыт вопрос «пополнить склад?» по строке — оплату не начинаем
    /// (кассир ввёл количество и сразу нажал «Оплатить»: поле применилось по уходу фокуса, а чек ушёл бы со
    /// старым количеством). Во время оплаты поздние правки количества про склад не спрашивают.</summary>
    private async Task PayAsync()
    {
        // 2026-10-18, аудит доступов: продажа/оплата — только с доступом «Продажа» (владельца/админа и компании без
        // выставленных доступов не запирает — см. PermissionService). Сам чек не трогаем.
        if (_permissions is not null && !_permissions.HasPermission(PosPermissions.Sale))
        {
            PosLogger.Log($"Permission denied: {PosPermissions.Sale}", "WARNING");
            // 2026-11-13 (живая проверка доступов, ошибка 3): при can_use_pos=false называем «Работа на кассе», а не включённую «Продажу».
            _prompts.ShowWarning(NurMarketKassa.Services.PermissionService.DeniedMessage(_permissions, PosPermissions.Sale));
            return;
        }

        if (!_stockOffersOpen.IsEmpty)
        {
            CartMessage = Tr.T(
                "Сначала ответьте на вопрос о пополнении склада.",
                "Адегенде кампаны толуктоо суроосуна жооп бериңиз.",
                "Answer the restock question first.",
                "Önce stok ekleme sorusunu yanıtlayın.",
                "Avval omborni to'ldirish savoliga javob bering.");
            return;
        }

        _paymentInProgress = true;
        // 2026-10-27 (аудит кассы, С-4): на время оплаты сканы копятся в очереди и в оплачиваемый чек не попадают.
        _scanGate.Hold();
        try
        {
            await PayCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _paymentInProgress = false;
            await ClearPromoMarkerAsync().ConfigureAwait(false); // 2026-12-10: promo_code из снимка чека убирается после оплаты (успех или отказ)
            // Оплата закончилась (проведена, отменена или упала): накопленные сканы — в чек по порядку (после успеха это уже новый чек).
            // 2026-10-27 (ревью, См-3): идёт закрытие смены — сканы держит оно, их отпустит SetShiftClosing(false).
            if (!_shiftClosing && _scanGate.Release())
            {
                try
                {
                    await RunOnUiThreadAsync(() => { _ = ProcessScanQueueAsync(); }).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"PAY: накопленные во время оплаты сканы запущены без UI-потока: {ex.Message}", "WARNING");
                    _ = ProcessScanQueueAsync();
                }
            }
        }
    }

    /// <summary>2026-10-27: сверка цен строк чека с сервером перед оплатой (кассир не должен пробить устаревшую цену).
    /// Не бросает: любая ошибка = оплата как раньше. Плашка — лёгкая, под шапкой, без окна и без отъёма фокуса у сканера.</summary>
    private async Task SyncPricesBeforePaymentAsync()
    {
        try
        {
            var api = PosApp.CatalogApi;
            var outcome = await CartPriceSync.RefreshAsync(
                _cart,
                api is null ? null : api.ProductsDetailAsync,
                OfflineModeHelper.SellLocally,
                applyOnCartThread: PriceApplyOnUi(GetActiveSession()?.Id)).ConfigureAwait(true);
            // 2026-10-27 (ревью денег, К-6): плашка и пересчёт экрана — на UI-потоке (в повторе после 409 метод идёт с потока пула).
            await RunOnUiThreadAsync(() => AnnouncePriceChanges(outcome.Changes)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"PRICE_SYNC skipped: {ex.GetType().Name}: {ex.Message}", "PAYMENT");
        }
    }

    /// <summary>2026-10-27 (К-6): выполняет действие при Dispose — снять «занято», если оплата вышла рано.</summary>
    private sealed class BusyReset : IDisposable
    {
        private Action? _action;

        public BusyReset(Action action) => _action = action;

        public void Dispose() => Interlocked.Exchange(ref _action, null)?.Invoke();
    }

    /// <summary>2026-10-27 (ревью денег, К-6): цены от сверки ложатся в чек на UI-потоке (там же правит чек кассир) и только если вкладка чека та же,
    /// что была в начале сверки. Раньше запись шла с фонового потока: удалённая кассиром строка «воскресала», а окно оплаты могло открыться для другого чека.</summary>
    private CartPriceSync.ApplyOnCartThread PriceApplyOnUi(string? sessionId) =>
        async apply =>
        {
            var applied = new List<ReceiptSnapshotCartEditor.LinePriceChange>();
            await RunOnUiThreadAsync(() =>
            {
                if (!string.Equals(GetActiveSession()?.Id, sessionId, StringComparison.Ordinal))
                {
                    PosLogger.Log("PRICE_SYNC: вкладка чека сменилась, пока сверялись цены — цены в чек не записаны.", "PAYMENT");
                    return;
                }

                applied = apply();
            }).ConfigureAwait(false);
            return applied;
        };

    /// <summary>Строки чека уже получили актуальную цену: пересчитать экран, показать плашку, положить цену в каталог кассы.
    /// 2026-10-27: вынесено из SyncPricesBeforePaymentAsync — тот же путь нужен после отказа сервера 409 price_changed.</summary>
    private void AnnouncePriceChanges(IReadOnlyList<ReceiptSnapshotCartEditor.LinePriceChange> priceChanges)
    {
        if (priceChanges.Count == 0)
            return;

        SyncLinesAndTotals();
        var text = CartPriceSync.ToastText(priceChanges);
        // 2026-10-27 (приёмка 1.17.63, Д-6): текст ещё и ждёт открытия окна оплаты — там он стоит, пока кассир не закроет окно
        // (плашка гасла через 4 с, одновременно с открытием окна оплаты, и прочитать её не успевали).
        _priceChangeNotice = text;
        if (!MainStatusViewModel.TryShowInfoToast(text))
            CartMessage = text;

        // Каталог кассы тоже устарел для этих товаров — кладём в него свежую цену (иначе следующий скан снова даст старую).
        var changes = priceChanges.ToList();
        _ = Task.Run(() =>
        {
            try
            {
                LocalProductRepository.Instance.UpdatePrices(changes.Select(c => (c.ProductId, c.NewPrice)));
                CatalogCacheService.NotifyCatalogChanged();
            }
            catch (Exception ex)
            {
                PosLogger.Log($"PRICE_SYNC: цена в каталоге кассы не обновлена: {ex.Message}", "WARNING");
            }
        });
    }

    /// <summary>2026-10-27 (Б-03 сервера, PRICE_SYNC): сервер отказал в продаже — 409 price_changed (цена строки устарела). Цены строк берём из
    /// ответа сервера (price_mismatch → current); если их нет или ни одна строка не поменялась — запрашиваем у сервера карточки товаров
    /// (CartPriceSync). Возвращает изменённые строки (пусто — чек не изменился). Чек уже обновлён и показан: SyncLinesAndTotals + плашка.</summary>
    private async Task<IReadOnlyList<ReceiptSnapshotCartEditor.LinePriceChange>> ApplyServerRejectedPricesAsync(
        IReadOnlyList<ServerPriceMismatch>? mismatches)
    {
        CartPriceSync.Invalidate(); // код-ревью (Ж-02): сервер отклонил цену (409) — кэш «сверено недавно» больше не верим
        var changes = new List<ReceiptSnapshotCartEditor.LinePriceChange>();
        try
        {
            var current = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in mismatches ?? Array.Empty<ServerPriceMismatch>())
                if (!string.IsNullOrWhiteSpace(m.ProductId) && double.IsFinite(m.Current) && m.Current > 0)
                    current[m.ProductId.Trim()] = m.Current;
            if (current.Count > 0)
            {
                List<ReceiptSnapshotCartEditor.LinePriceChange>? fromReply = null;
                await RunOnUiThreadAsync(() => fromReply = ReceiptSnapshotCartEditor.ApplyCatalogPrices(_cart, current)).ConfigureAwait(false);
                if (fromReply is not null)
                    changes.AddRange(fromReply);
            }
            if (changes.Count == 0)
            {
                var api = PosApp.CatalogApi;
                CartPriceSync.Outcome? outcome = null;
                await _dispatcher.InvokeAsync(async () =>
                    outcome = await CartPriceSync.RefreshAsync(_cart, api is null ? null : api.ProductsDetailAsync, OfflineModeHelper.SellLocally,
                        applyOnCartThread: PriceApplyOnUi(GetActiveSession()?.Id),
                        budget: CartPriceSync.RetryBudget, force: true).ConfigureAwait(true)).ConfigureAwait(false); // 2026-11-01 (Ж-02): после отказа сервера цены берём с сервера, а не из кэша «сверено недавно»
                if (outcome is not null)
                    changes.AddRange(outcome.Changes);
            }

            if (changes.Count > 0)
                await RunOnUiThreadAsync(() => AnnouncePriceChanges(changes)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PosLogger.Log($"PRICE_SYNC: цены после отказа сервера не обновлены: {ex.GetType().Name}: {ex.Message}", "PAYMENT");
        }

        return changes;
    }

    /// <summary>2026-11-13 (Н-1): учебная продажа. Окно оплаты настоящее (чтобы новичок увидел его таким, каким оно будет), но после «Оплатить» чек просто очищается.
    /// НЕ вызывается: сверка цен с сервером, проверка/открытие смены, проверка склада, служба оплаты (сервер и офлайн-очередь), печать, денежный ящик, история продаж,
    /// журнал убытка, баллы, обновление остатков каталога, событие PaymentCommitted. Клиенты (долг) в окне не подключены — способ «в долг» без клиента не проходит.</summary>
    /// <summary>2026-11-13 (Н-1): действия с настоящими данными (отложенные чеки, новый чек, оплата долга) в учебном режиме не выполняются — строка под чеком объясняет почему.</summary>
    private bool BlockedInTraining()
    {
        if (!TrainingMode.IsActive)
            return false;
        _dispatcher.Post(() => CartMessage = TrainingMode.BlockedText);
        return true;
    }

    /// <summary>2026-11-13 (Н-1): в учебный режим можно войти только с одним пустым чеком — настоящие товары в чеке учебная оплата стёрла бы.</summary>
    public bool CanEnterTraining => _sessions.Count <= 1 && Lines.Count == 0 && !IsBusy;

    /// <summary>2026-11-13 (Н-1): выход из учебного режима — учебные товары из чека убираются (без журнала удалений).</summary>
    public void ClearTrainingReceipt()
    {
        try
        {
            if (Lines.Count == 0)
                return;
            _cart.ResetForNewReceipt();
            _orderDiscountPercent = "";
            _orderDiscountSum = "";
            SyncLinesAndTotals();
            CartMessage = "";
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Учебный режим: чек не очищен при выходе: {ex.Message}", "TRAINING");
        }
    }

    private async Task TrainingPayAsync(string? preferredMethod)
    {
        await RunOnUiThreadAsync(() => IsBusy = true).ConfigureAwait(true);
        try
        {
            var totals = CartTotalsCalculator.Calculate(_cart.Root);
            // Флажок «Печатать чек» не трогаем (он запоминается в настройках кассира); печати в учебном режиме нет в любом случае.
            var checkoutVm = new CheckoutViewModel(totals, _orderDiscountPercent, _orderDiscountSum);
            if (preferredMethod == "transfer")
                checkoutVm.IsTransfer = true;
            checkoutVm.PriceChangeNotice = Tr.T(
                "Учебный режим: оплата не настоящая. Введите, сколько дал покупатель, и нажмите «Оплатить» (Enter).",
                "Окуу режими: төлөм чыныгы эмес. Сатып алуучу канча бергенин жазып, «Төлөө» (Enter) баскычын басыңыз.",
                "Training mode: the payment is not real. Enter how much the customer gave and press “Pay” (Enter).",
                "Eğitim modu: ödeme gerçek değil. Müşterinin verdiği tutarı girip «Öde»ye (Enter) basın.",
                "O'quv rejimi: to'lov haqiqiy emas. Xaridor qancha berganini kiriting va «To'lash» (Enter) tugmasini bosing.");
            checkoutVm.ScanSink = EnqueueBarcode;
            checkoutVm.HasRentableItems = false;
            var confirmed = await _windowService.ShowDialogAsync<CheckoutViewModel, bool?>(checkoutVm).ConfigureAwait(false);
            if (confirmed != true || !TrainingMode.IsActive)
            {
                PosLogger.Log("Учебный режим: оплата отменена.", "TRAINING");
                return;
            }

            var total = checkoutVm.EffectiveTotalDue;
            PosLogger.Log($"Учебный режим: учебная продажа на {total:0.00} ({_cart.LineCount} поз., способ {checkoutVm.PaymentMethod}) — никуда не записана.", "TRAINING");
            await RunOnUiThreadAsync(() =>
            {
                _cart.ResetForNewReceipt();
                _orderDiscountPercent = "";
                _orderDiscountSum = "";
                SyncLinesAndTotals();
                CartMessage = Tr.T(
                    $"Учебная продажа на {total:0.00} прошла. Деньги и товары не учтены — так же пройдёт настоящая продажа.",
                    $"{total:0.00} суммасындагы окуу сатуусу өттү. Акча жана товарлар эсепке алынган жок — чыныгы сатуу да ушундай өтөт.",
                    $"The training sale of {total:0.00} is done. Money and stock were not recorded — a real sale goes the same way.",
                    $"{total:0.00} tutarındaki eğitim satışı tamamlandı. Para ve stok kaydedilmedi — gerçek satış da böyle geçer.",
                    $"{total:0.00} summalik o'quv sotuvi o'tdi. Pul va tovarlar hisobga olinmadi — haqiqiy sotuv ham shunday o'tadi.");
                TrainingMode.NoteSaleDone();
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Учебный режим: учебная оплата не прошла: {ex.GetType().Name}: {ex.Message}", "TRAINING");
        }
        finally
        {
            await RunOnUiThreadAsync(() => IsBusy = false).ConfigureAwait(false);
        }
    }

    /// <param name="priceRetry">2026-10-27: сколько раз подряд сервер отклонил чек (409 price_changed) и мы вернули кассира в окно оплаты.</param>
    /// <summary>2026-10-27 (Д-6): последнее сообщение «Цена изменилась…» — окно оплаты показывает его у себя (CheckoutViewModel.PriceChangeNotice).</summary>
    private string? _priceChangeNotice;

    private async Task PayCoreAsync(int priceRetry = 0)
    {
        if (priceRetry == 0)
            _priceChangeNotice = null;
        // Способ оплаты от кнопок «Наличные»/«Безнал» раскладки (2026-09-28) — одноразовый:
        // забираем сразу, чтобы следующее обычное «Оплатить» открылось как всегда.
        var preferredMethod = PreferredPaymentMethod;
        PreferredPaymentMethod = null;

        if (Lines.Count == 0)
            return;

        // 2026-11-13 (Н-1): учебный режим — отдельный путь без сервера, смены, склада, очереди и журналов (ни одна строка ниже не выполняется).
        if (TrainingMode.IsActive)
        {
            await TrainingPayAsync(preferredMethod).ConfigureAwait(false);
            return;
        }

        // 2026-10-27 (ревью денег, К-6): «занято» ДО сверки цен (она идёт до 2 с): за это время кассир не должен нажать «+», удалить строку или
        // переключить вкладку — чек под ногами у оплаты не меняется. Снимается в finally основной оплаты ниже, а при раннем выходе (или сбое
        // до неё) — этим защитником, чтобы касса не осталась «занятой» навсегда.
        await RunOnUiThreadAsync(() => IsBusy = true).ConfigureAwait(true);
        using var busyGuard = new BusyReset(() => _dispatcher.Post(() => IsBusy = false));

        // 2026-10-27, жалоба «на складе 195, а касса продаёт за 205»: цены обычных строк — с сервера, до акций и итога окна оплаты.
        // Нет связи / сервер молчит больше 2 с — оплата идёт как раньше (см. CartPriceSync).
        await SyncPricesBeforePaymentAsync().ConfigureAwait(true);

        // 2026-09-28, денежный баг продажи №1136: акции товаров NurCRM — по последнему каталогу,
        // ДО того как посчитан итог окна оплаты (строка могла попасть в чек раньше, чем касса
        // узнала об акции). Иначе окно показало бы полную цену, а сервер провёл бы со скидкой.
        var promotionsRefreshed = false;
        await RunOnUiThreadAsync(() =>
        {
            if (!ReceiptSnapshotCartEditor.RefreshPromotionRules(_cart))
                return;
            promotionsRefreshed = true;
            SyncLinesAndTotals();
        }).ConfigureAwait(true);
        if (promotionsRefreshed)
            PosLogger.Log("PAY: акции товаров в чеке обновлены по каталогу перед оплатой.", "PAYMENT");

        // 2026-09-21, живой баг владельца: чек из одной «Доп. услуги» типа «Расход» (без единого
        // товара) реально уходит в минус, но экран показывал «Итог: 0.00» как бесплатную продажу —
        // после клика «Оплатить» сервер отвечал «Внутренняя ошибка сервера (500)» на нонсенсной для
        // него отрицательной продаже. Ловим это здесь, ДО похода на сервер, с понятным сообщением
        // вместо непонятной серверной ошибки (см. CartTotalsCalculator.RawTotal).
        var precheckTotals = CartTotalsCalculator.Calculate(_cart.Root);
        // 2026-12-05 (строгий режим сервера): «Расход» / Trade-in уходят скидкой на чек — ровно 0 тоже не отправить (раньше такой чек шёл на сервер и отклонялся пустой продажей).
        if (!OfflineModeHelper.UseLocalOperations && ExpenseLines.Has(_cart.Root) && precheckTotals.RawTotal is >= -0.005 and < 0.005)
        {
            CartMessage = ExpenseLines.UnpayableText();
            return;
        }

        if (precheckTotals.RawTotal < -0.005)
        {
            CartMessage = Tr.T(
                "Итог чека отрицательный из-за «Расхода» — добавьте товар или уменьшите сумму расхода.",
                "«Чыгаша» себебинен чектин жыйынтыгы терс болуп калды — товар кошуңуз же чыгаша суммасын азайтыңыз.",
                "The receipt total is negative because of an “Expense” line — add a product or reduce the expense amount.",
                "«Gider» satırı yüzünden fiş toplamı negatif — bir ürün ekleyin veya gider tutarını azaltın.",
                "Chek summasi «Xarajat» sababli manfiy — mahsulot qo'shing yoki xarajat summasini kamaytiring.");
            return;
        }

        PosLogger.Log("PAY start", "PAYMENT");

        // 2026-09-26, лог магазина: после ответа «Смена не открыта» касса сбрасывала смену, но
        // следующее «Оплатить» снова шло без смены — и так раз за разом, пока кассир сам не
        // нажмёт «Открыть смену» или не отсканирует новый товар. Теперь без смены оплата сначала
        // сверяется с сервером и при необходимости предлагает открыть смену.
        if (EnsureShiftBeforePayment is { } ensureShift && !await ensureShift().ConfigureAwait(true))
        {
            PosLogger.Log("PAY aborted: shift not open", "PAYMENT");
            return;
        }

        // 2026-12-10: купон чека проверяется заново до оплаты (срок, остаток, клиент, минимум); не прошёл — снят из чека и оплата остановлена.
        string? couponStop = null;
        var couponSessionId = GetActiveSession()?.Id;
        if (_appliedCoupons.Count > 0)
            await Task.Run(CouponUseJournal.Default.Warm).ConfigureAwait(true); // 2026-12-11 (аудит 11.12, п. 9): журнал купонов читается вне UI-потока, проверка ниже берёт его из памяти
        await RunOnUiThreadAsync(() => couponStop = PrepareCouponForPayment(couponSessionId)).ConfigureAwait(true);
        if (couponStop is not null)
        {
            PosLogger.Log("PAY aborted: coupon no longer valid", "PAYMENT");
            CartMessage = couponStop;
            return;
        }

        // Захватываем ID сессии ДО сетевого запроса оплаты: пока он в полёте (может занять
        // секунду и больше), UI-поток свободен, и кассир вполне может успеть переключиться на
        // другую вкладку чека (обычное дело — параллельно обслуживает другого покупателя).
        // Если определять "какую вкладку только что оплатили" уже ПОСЛЕ ответа сервера через
        // "текущая активная сессия", можно по ошибке удалить не оплаченный, а тот чек, на
        // который кассир успел переключиться, — включая чужие ещё не оплаченные товары.
        _paidSessionId = GetActiveSession()?.Id;
        _paidSessionPreviousId = _previousSessionId;
        // 2026-10-04: клиент, выбранный в этом чеке сканом QR клиента NurCRM, и сам чек — чтобы
        // после оплаты снять клиента именно с него (_paidSessionId обнуляется позже).
        var receiptClient = GetActiveSession()?.Client;
        var paidSessionId = _paidSessionId;

        await RunOnUiThreadAsync(() =>
        {
            IsBusy = true;
            // 2026-10-26: новая оплата — итог прошлой на экране покупателя больше не нужен, а его отложенный сброс не должен задеть эту.
            ForgetPaymentOnCustomerDisplay();
            _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Processing, Tr.T("Идёт оплата...", "Төлөм жүрүп жатат...", "Processing payment...", "Ödeme işleniyor...", "To'lov amalga oshirilmoqda..."));
        }).ConfigureAwait(false);

        var paymentStatusActive = false;
        try
        {
            if (_checkoutUiFlow != null)
            {
                PosLogger.Log("PAY prepare checkout (stock check)", "PAYMENT");
                var prepared = await _checkoutUiFlow.PrepareCheckoutAsync().ConfigureAwait(false);
                if (!prepared)
                {
                    PosLogger.Log("PAY aborted: stock blocked", "PAYMENT");
                    await RunOnUiThreadAsync(() =>
                        _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Idle)).ConfigureAwait(false);
                    return;
                }
            }

            // 2026-11-12 (ХМ8): клиент чека (QR) — прораб: опт по всем строкам ДО подсчёта итога окна оплаты, иначе окно и сервер разошлись бы в цене.
            if (receiptClient != null)
            {
                var repriceReceiptClient = false;
                await RunOnUiThreadAsync(() => repriceReceiptClient = ForemanRepriceNeeded(receiptClient)).ConfigureAwait(false);
                if (repriceReceiptClient)
                    await ApplyClientPricesAsync(receiptClient).ConfigureAwait(false); // 2026-11-13: уровень цен сервера / локальная отметка (только с правом на цену)
            }

            var totals = CartTotalsCalculator.Calculate(_cart.Root);
            PosLogger.Log(
                $"PAY dialog open: lines={_cart.LineCount}, total={totals.TotalDue:0.00}",
                "PAYMENT");

            // Диалог оплаты всегда открывается через AvaloniaWindowService на UI-потоке.
            var checkoutVm = new CheckoutViewModel(totals, _orderDiscountPercent, _orderDiscountSum, _clientsApi, _customerDisplay);
            if (preferredMethod == "transfer")
                checkoutVm.IsTransfer = true;
            checkoutVm.PriceChangeNotice = _priceChangeNotice ?? ""; // 2026-10-27 (Д-6)
            // 2026-11-13 (находка проверяющего п. 4): скидка на чек вводится в этом окне — проверка «ниже закупки» идёт при каждом её изменении, до приёма денег (QR/карта).
            // Право выдали на сайте при открытом чеке — окно один раз перечитывает профиль и проверяет заново. Блок после окна (ниже) остаётся страховкой.
            checkoutVm.BelowCostRecheck = BelowCostGuard.RecheckProfileAsync;
            checkoutVm.BelowCostCheck = discountAndPoints =>
                CanSellBelowCost || FindBelowCostHits(discountAndPoints) is not { Count: > 0 } hits ? null : BelowCostGuard.BlockedText(hits);
            checkoutVm.ScanSink = EnqueueBarcode; // 2026-10-27 (Д-7): скан во время оплаты — в очередь, оплата удержана (_scanGate.Hold)
            if (receiptClient != null)
                checkoutVm.PreselectClient(receiptClient);
            // 2026-11-12 (ХМ8): клиент-прораб выбран уже В окне оплаты — окно закрывается, чек пересчитывается по опту и окно открывается снова (см. ниже).
            checkoutVm.ForemanRepriceCheck = ForemanRepriceNeeded;
            // 2026-10-02: после «Оформить как прокат» в чеке только строка проката — кнопку больше не показываем.
            checkoutVm.HasRentableItems = CartDisplayHelper.EnumerateItems(_cart.Root).Any(it => !CartDisplayHelper.IsCustomLine(it));
            await RunOnUiThreadAsync(() => AttachCheckoutDisplay(checkoutVm)).ConfigureAwait(false); // 2026-10-27 (В-2)
            var confirmed = await _windowService
                .ShowDialogAsync<CheckoutViewModel, bool?>(checkoutVm)
                .ConfigureAwait(false);

            if (confirmed != true && checkoutVm.ForemanClient is { } foremanClient)
            {
                PosLogger.Log($"PAY: выбран клиент-прораб {foremanClient.Id} — чек пересчитан по опту, окно оплаты открывается снова.", "PAYMENT");
                await RunOnUiThreadAsync(() =>
                {
                    ClearCheckoutDisplay(push: true);
                    var session = GetActiveSession();
                    if (session != null)
                        session.Client = foremanClient;
                }).ConfigureAwait(false);
                await ApplyClientPricesAsync(foremanClient).ConfigureAwait(false); // 2026-11-13: уровень цен сервера / локальная отметка (только с правом на цену)
                PreferredPaymentMethod = preferredMethod;
                await PayCoreAsync(priceRetry).ConfigureAwait(false);
                return;
            }

            if (confirmed != true && checkoutVm.RentalRequested)
            {
                PosLogger.Log("PAY: кассир выбрал «Оформить как прокат».", "PAYMENT");
                await RunOnUiThreadAsync(() =>
                {
                    ClearCheckoutDisplay(push: true); // 2026-10-27 (В-2)
                    _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Idle);
                }).ConfigureAwait(false);
                var clientId = checkoutVm.ClientId;
                var clientName = checkoutVm.HasSelectedClient ? checkoutVm.SelectedClientName : null;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(300).ConfigureAwait(false);   // окно оплаты закрылось, IsBusy снят
                    await _dispatcher.InvokeAsync(() => ConvertCartToRentalAsync(clientId, clientName)).ConfigureAwait(false);
                });
                return;
            }

            if (confirmed != true)
            {
                PosLogger.Log("PAY canceled by cashier", "PAYMENT");
                await RunOnUiThreadAsync(() =>
                {
                    ClearCheckoutDisplay(push: true); // 2026-10-27 (В-2)
                    _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Idle);
                }).ConfigureAwait(false);
                // 2026-11-06 (аудит №5, Л4-09): прокат из чека уже оформлен на сервере (вещи списаны, залог принят), а оплату отменили — предлагаем отменить прокат, а не оставлять его висеть.
                // 2026-11-06 (аудит Этапа 2, С-2): прокат привязан к чеку — спрашиваем только про тот чек, который оплачивали.
                await OfferCancelUnpaidRentalAsync(paidSessionId).ConfigureAwait(false);
                return;
            }

            // 2026-12-10 (аудит 10.12, дыра 6): скидка/баллы, изменённые в окне оплаты, при серверном купоне сервер отбросил бы молча — купон снимается, дальше скидка окна идёт как ручная.
            await RunOnUiThreadAsync(() => DropServerCouponIfDiscountEdited(checkoutVm)).ConfigureAwait(false);

            var cashReceived = checkoutVm.CashReceivedForApi;
            // 2026-11-21 («Базар», модуль currencies): наличные приняты в валюте — в снимок чека (fx_payment), оттуда в payment.payments[] тела продажи и в офлайн-очередь; сомы — поле убирается.
            await RunOnUiThreadAsync(() => ReceiptSnapshotCartEditor.SetFxPayment(_cart, checkoutVm.FxPaymentForApi)).ConfigureAwait(false);

            PosLogger.Log(
                // 2026-09-28: итог окна оплаты в журнале — по нему кассир взял деньги (см. продажу №1136).
                $"PAY API checkout: method={checkoutVm.PaymentMethod}, window_total={checkoutVm.EffectiveTotalDue:0.00}, cash={cashReceived}, print={checkoutVm.IsPrintReceiptEnabled}, " +
                $"consultant={checkoutVm.ConsultantIdForApi ?? "-"}",
                "PAYMENT");

            // 2026-11-13 (сервер bc1112): скидка (на строку или на чек из окна оплаты) увела цену ниже закупочной, а права «Продажа ниже закупки» (can_sell_below_cost) нет —
            // продажу НЕ отправляем: сервер откажет, а офлайн-очередь взяла бы деньги за чек, который потом не проведут. Закупочной цены нет — строка не проверяется.
            var belowCostNoRight = !CanSellBelowCost;
            if (belowCostNoRight)
            {
                IReadOnlyList<BelowCostHit>? belowCostHits = null;
                var belowCostDiscount = checkoutVm.OrderDiscountAmount + checkoutVm.PointsRedeemed;
                await RunOnUiThreadAsync(() => belowCostHits = FindBelowCostHits(belowCostDiscount)).ConfigureAwait(false);
                // 2026-12-03 (оплата не ждёт сервер): профиль (до 6 с при медленном сервере) перечитываем ТОЛЬКО если строки ниже закупки найдены — у кассира без права и без скидки оплата не ждёт.
                // 2026-11-13: перед отказом — перечитать профиль (право могли выдать на сайте).
                if (belowCostHits is { Count: > 0 })
                {
                    // 2026-12-05 (ТЗ «оплата на плохой связи», п. 6): профиль не ответил за 1,5 с — отказываем по правам, что есть (запрос доработает сам; повторная «Оплатить» увидит новое право).
                    await Task.WhenAny(BelowCostGuard.RecheckProfileAsync(), Task.Delay(BelowCostRecheckWait)).ConfigureAwait(false);
                    belowCostNoRight = !CanSellBelowCost;
                }
                if (belowCostNoRight && belowCostHits is { Count: > 0 })
                {
                    PosLogger.Log($"PAY aborted: цена со скидкой ниже закупки по {belowCostHits.Count} поз., права can_sell_below_cost нет.", "WARNING");
                    var belowCostText = BelowCostGuard.BlockedText(belowCostHits);
                    await RunOnUiThreadAsync(() =>
                    {
                        ClearCheckoutDisplay(push: true);
                        _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Idle);
                        _prompts.ShowWarning(belowCostText);
                    }).ConfigureAwait(false);
                    return;
                }
            }

            // 2026-11-01 (К-08, code-review): состояние ожидания ЭТОЙ оплаты — окно «Проводим оплату…» берёт из него текст про медленный сервер.
            var paymentWait = new PaymentWaitState();
            if (_checkoutUiFlow != null)
            {
                await _checkoutUiFlow.ShowPaymentProcessingAsync(totals.TotalDue, paymentWait.Snapshot).ConfigureAwait(false);
                paymentStatusActive = true;
            }

            // 2026-10-15: убыточные строки — снимком ДО оплаты и на UI-потоке: после CheckoutAsync корзина
            // уже новая (скидка на чек потеряна), а мы — на потоке пула. Скидка на чек — из окна оплаты.
            List<LossSaleLine>? lossLines = null;
            var lossOrderDiscount = checkoutVm.OrderDiscountAmount + checkoutVm.PointsRedeemed;
            await RunOnUiThreadAsync(() => lossLines = CaptureLossLines(lossOrderDiscount)).ConfigureAwait(false);

            var payRequest = new PosCheckoutRequest
            {
                PaymentMethod = checkoutVm.PaymentMethod,
                CashReceived = cashReceived,
                PrintReceipt = checkoutVm.IsPrintReceiptEnabled,
                OrderDiscountBody = checkoutVm.PendingOrderDiscountBody,
                ClientId = checkoutVm.ClientId,
                NonCashReceived = checkoutVm.NonCashReceivedForApi,
                ConsultantId = checkoutVm.ConsultantIdForApi,
                ConsultantCommissionEnabled = checkoutVm.ConsultantCommissionEnabledForApi,
                ConsultantCommissionPercent = checkoutVm.ConsultantCommissionPercentForApi,
                ConsultantName = checkoutVm.ConsultantNameForReceipt,
                ClientObjectId = checkoutVm.ClientObjectIdForApi, // 2026-11-14: объект прораба (хозмаг)
                // 2026-09-28, продажа №1136: сумма, которую кассир видел и взял, — с ней сервис
                // оплаты сверяет итог запроса/серверной корзины перед отправкой.
                ExpectedTotal = checkoutVm.EffectiveTotalDue,
                DebtSchedule = checkoutVm.DebtScheduleForApi,
                // 2026-10-20, владелец (долг Д5): клиент — в чек продажи «в долг» (имя и телефон маской).
                ClientNameForReceipt = checkoutVm.IsDebtMode ? checkoutVm.SelectedClient?.Name : null,
                ClientPhoneForReceipt = checkoutVm.IsDebtMode ? checkoutVm.SelectedClient?.Phone : null,
                Wait = paymentWait,
                // 2026-12-03 (владелец: «оплата моментальная, отправка в фоне»): чек оформляется сразу, на сервер уходит в фоне.
                BackgroundSend = CanSendInBackground(UserPreferences.Instance.LoyaltyEnabled, checkoutVm.ClientId, checkoutVm.PointsRedeemed),
            };
            var result = await _checkout.CheckoutAsync(payRequest).ConfigureAwait(false);

            // 2026-10-30 (приёмка 1.17.66, «Важно» 1): сервер отвечает 429 дольше срока оплаты — он ЖИВ, но занят (автономный режим не включался). Кассир выбирает:
            // «Повторить» или «Отложить в очередь» (только наличные/безнал; чек уйдёт тем же ключом, дубля не будет). Ключ повтора сохранён сервисом оплаты.
            for (var busyRound = 0; !result.IsSuccess && result.ServerBusy && busyRound < 5; busyRound++)
            {
                if (_checkoutUiFlow != null)
                {
                    await _checkoutUiFlow.ClosePaymentProcessingAsync().ConfigureAwait(false);
                    paymentStatusActive = false;
                }

                // Esc/закрытие окна = «Повторить» (безопасно: тот же ключ); в очередь чек уходит только явной кнопкой. Без очереди: «Повторить» / «Отмена».
                var retryText = Tr.T("Повторить", "Кайталоо", "Retry", "Tekrar dene", "Qayta urinish");
                var busyAnswer = await _prompts.ConfirmAsync(result.ErrorMessage ?? "",
                    result.CanDeferToQueue ? Tr.T("Отложить в очередь", "Кезекке коюу", "Defer to queue", "Kuyruğa al", "Navbatga qo'yish") : retryText,
                    result.CanDeferToQueue ? retryText : Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(false);
                var retryNow = result.CanDeferToQueue ? !busyAnswer : busyAnswer;
                if (!retryNow && !result.CanDeferToQueue)
                {
                    PosLogger.Log("PAY: кассир отказался повторять оплату после «Сервер занят» (способ без очереди).", "PAYMENT");
                    if (_checkoutUiFlow != null)
                    {
                        await _checkoutUiFlow.ShowPaymentProcessingAsync(totals.TotalDue, paymentWait.Snapshot).ConfigureAwait(false);
                        paymentStatusActive = true;
                    }

                    result = PosCheckoutResult.Failed(Tr.T("Оплата не проведена: сервер был занят. Чек остался в кассе — повторите оплату позже.",
                        "Төлөм өткөрүлгөн жок: сервер бош эмес болчу. Чек кассада калды — төлөмдү кийинчерээк кайталаңыз.",
                        "The payment was not made: the server was busy. The receipt is kept in the till — retry the payment later.",
                        "Ödeme yapılmadı: sunucu meşguldü. Fiş kasada kaldı — ödemeyi daha sonra tekrar deneyin.",
                        "To'lov o'tkazilmadi: server band edi. Chek kassada qoldi — to'lovni keyinroq qaytaring."));
                    break;
                }

                if (!retryNow)
                {
                    payRequest.DeferToQueue = true;
                    PosLogger.Log("PAY: кассир выбрал «Отложить в очередь» после «Сервер занят».", "PAYMENT");
                }

                if (_checkoutUiFlow != null)
                {
                    await _checkoutUiFlow.ShowPaymentProcessingAsync(totals.TotalDue, paymentWait.Snapshot).ConfigureAwait(false);
                    paymentStatusActive = true;
                }

                result = await _checkout.CheckoutAsync(payRequest).ConfigureAwait(false);
            }

            // 2026-10-29: «в долг» без связи, лимит клиента неизвестен или данные старые — касса спрашивает кассира; согласился — оплата повторяется с подтверждением
            // (сервис оплаты сам не оформит такую продажу без него). Корзина после отказа восстановлена сервисом оплаты.
            if (!result.IsSuccess && result.OfflineDebtConfirmRequired)
            {
                var question = result.ErrorMessage ?? "";
                var accepted = await _prompts.ConfirmAsync(question,
                    Tr.T("Оформить в долг", "Карызга жазуу", "Record on credit", "Veresiye kaydet", "Qarzga rasmiylashtirish"),
                    Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(false);
                if (accepted)
                {
                    payRequest.OfflineDebtConfirmed = true;
                    PosLogger.Log("PAY: кассир подтвердил «в долг» без связи при неполной проверке клиента.", "PAYMENT");
                    result = await _checkout.CheckoutAsync(payRequest).ConfigureAwait(false);
                }
                else
                {
                    PosLogger.Log("PAY: кассир отказался от «в долг» без связи при неполной проверке клиента.", "PAYMENT");
                    result = PosCheckoutResult.Failed(Tr.T("Продажа «в долг» без связи отменена. Чек сохранён — выберите другой способ оплаты или повторите позже.",
                        "Байланышсыз «карызга» сатуу жокко чыгарылды. Чек сакталды — башка төлөм ыкмасын тандаңыз же кийинчерээк кайталаңыз.",
                        "The credit sale without a connection was canceled. The receipt is kept — choose another payment method or try again later.",
                        "Bağlantısız veresiye satış iptal edildi. Fiş kayıtlı — başka bir ödeme yöntemi seçin veya daha sonra tekrar deneyin.",
                        "Aloqasiz «qarzga» sotuv bekor qilindi. Chek saqlandi — boshqa to'lov usulini tanlang yoki keyinroq qayta urinib ko'ring."));
                }
            }

            // 2026-11-14 (ответ Умара 13.11 вечер): клиент превысил лимит долга (409 credit_limit_exceeded). Владелец/админ может провести продажу с override_credit_limit — спрашиваем;
            // кассир видит текст ошибки (ниже). Согласие касается только этой оплаты.
            if (!result.IsSuccess && result.CreditLimitExceeded && EmployeeAccessGate.CurrentUserIsOwnerOrAdmin())
            {
                if (_checkoutUiFlow != null)
                {
                    await _checkoutUiFlow.ClosePaymentProcessingAsync().ConfigureAwait(false);
                    paymentStatusActive = false;
                }
                var allowOver = await _prompts.ConfirmAsync(result.ErrorMessage ?? "",
                    Tr.T("Провести с превышением", "Ашыруу менен өткөрүү", "Record over the limit", "Limiti aşarak kaydet", "Limitdan oshirib o'tkazish"),
                    Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(false);
                if (allowOver)
                {
                    payRequest.OverrideCreditLimit = true;
                    PosLogger.Log("PAY: владелец/админ подтвердил продажу в долг сверх лимита клиента (override_credit_limit).", "PAYMENT");
                    if (_checkoutUiFlow != null)
                    {
                        await _checkoutUiFlow.ShowPaymentProcessingAsync(totals.TotalDue, paymentWait.Snapshot).ConfigureAwait(false);
                        paymentStatusActive = true;
                    }
                    result = await _checkout.CheckoutAsync(payRequest).ConfigureAwait(false);
                }
                else
                {
                    PosLogger.Log("PAY: владелец отказался проводить продажу сверх лимита долга.", "PAYMENT");
                    result = PosCheckoutResult.Failed(Tr.T("Продажа «в долг» не проведена: превышен лимит долга клиента. Чек сохранён — выберите другой способ оплаты или уменьшите долг.",
                        "«Карызга» сатуу өткөрүлгөн жок: кардардын карыз лимити ашты. Чек сакталды — башка төлөм ыкмасын тандаңыз же карызды азайтыңыз.",
                        "The credit sale was not recorded: the client's debt limit is exceeded. The receipt is kept — choose another payment method or reduce the debt.",
                        "Veresiye satış kaydedilmedi: müşterinin borç limiti aşıldı. Fiş saklandı — başka bir ödeme yöntemi seçin veya borcu azaltın.",
                        "«Qarzga» sotuv o'tkazilmadi: mijozning qarz limiti oshdi. Chek saqlandi — boshqa to'lov usulini tanlang yoki qarzni kamaytiring."));
                }
            }

            // 2026-12-16 (аудит 16.12, дыра 3): сервер отказал «смена не открыта» — продажа НЕ создана. Раньше: ошибка → снова «Оплатить» → открыть смену → платить заново.
            // Теперь одна кнопка: открываем смену тем же путём, что и перед оплатой (EnsureShiftBeforePayment — сверка с сервером, окно «Открыть смену» с начальной суммой),
            // и повторяем ТУ ЖЕ оплату тем же запросом (сумма и способ те же). Дубля нет: отказ по существу ничего не создаёт, а тело с новой сменой — новый ключ идемпотентности.
            // Один раз за оплату. Не открылась смена или кассир отказался — чек остаётся в корзине, дальше обычное сообщение об ошибке.
            if (!result.IsSuccess && LooksLikeShiftNotOpenError(result.ErrorMessage) && EnsureShiftBeforePayment is { } openShiftAndRetry)
            {
                PosLogger.Log("PAY: сервер отказал «смена не открыта» — предложено открыть смену и провести этот же чек.", "PAYMENT");
                ShiftDesyncDetected?.Invoke(this, EventArgs.Empty); // касса приводит локальную смену в соответствие серверу (откроется заново ниже)
                if (_checkoutUiFlow != null)
                {
                    await _checkoutUiFlow.ClosePaymentProcessingAsync().ConfigureAwait(false);
                    paymentStatusActive = false;
                }
                var openAndPay = await _prompts.ConfirmAsync(
                    Tr.T("Смена не открыта на сервере — продажа НЕ проведена, чек остался в кассе. Открыть смену и провести этот чек?",
                        "Смена серверде ачык эмес — сатуу ӨТКӨРҮЛГӨН ЖОК, чек кассада калды. Сменаны ачып, ушул чекти өткөрөлүбү?",
                        "The shift is not open on the server — the sale was NOT recorded, the receipt is kept in the till. Open the shift and record this receipt?",
                        "Vardiya sunucuda açık değil — satış KAYDEDİLMEDİ, fiş kasada kaldı. Vardiyayı açıp bu fişi işleyelim mi?",
                        "Smena serverda ochiq emas — sotuv O'TKAZILMADI, chek kassada qoldi. Smenani ochib, shu chekni o'tkazamizmi?"),
                    Tr.T("Открыть смену и провести этот чек", "Сменаны ачып, ушул чекти өткөрүү", "Open shift and record this receipt", "Vardiyayı aç ve bu fişi işle", "Smenani ochib, shu chekni o'tkazish"),
                    Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(false);
                if (!openAndPay)
                {
                    PosLogger.Log("PAY: кассир отказался открывать смену — чек остался в корзине.", "PAYMENT");
                    result = PosCheckoutResult.Failed(Tr.T("Оплата не проведена: нет открытой смены. Чек остался в кассе — откройте смену и оплатите ещё раз.",
                        "Төлөм өткөрүлгөн жок: ачык смена жок. Чек кассада калды — сменаны ачып, кайра төлөңүз.",
                        "The payment was not made: there is no open shift. The receipt is kept in the till — open the shift and pay again.",
                        "Ödeme yapılmadı: açık vardiya yok. Fiş kasada kaldı — vardiyayı açıp tekrar ödeyin.",
                        "To'lov o'tkazilmadi: ochiq smena yo'q. Chek kassada qoldi — smenani ochib, qayta to'lang."));
                    await ReopenProcessingForResultAsync(totals.TotalDue, paymentWait).ConfigureAwait(false);
                    paymentStatusActive = _checkoutUiFlow != null;
                }
                else if (!await openShiftAndRetry().ConfigureAwait(false))
                {
                    PosLogger.Log("PAY: смену открыть не удалось — оплата не повторена, чек остался в корзине.", "PAYMENT");
                    result = PosCheckoutResult.Failed(Tr.T("Смену открыть не удалось — оплата не проведена. Чек остался в кассе: проверьте связь, откройте смену и оплатите ещё раз.",
                        "Сменаны ачуу мүмкүн болгон жок — төлөм өткөрүлгөн жок. Чек кассада калды: байланышты текшерип, сменаны ачып, кайра төлөңүз.",
                        "The shift could not be opened — the payment was not made. The receipt is kept in the till: check the connection, open the shift and pay again.",
                        "Vardiya açılamadı — ödeme yapılmadı. Fiş kasada kaldı: bağlantıyı kontrol edin, vardiyayı açıp tekrar ödeyin.",
                        "Smenani ochib bo'lmadi — to'lov o'tkazilmadi. Chek kassada qoldi: aloqani tekshiring, smenani ochib, qayta to'lang."));
                    await ReopenProcessingForResultAsync(totals.TotalDue, paymentWait).ConfigureAwait(false);
                    paymentStatusActive = _checkoutUiFlow != null;
                }
                else
                {
                    PosLogger.Log("PAY: смена открыта — повтор оплаты того же чека (та же сумма и способ).", "PAYMENT");
                    if (_checkoutUiFlow != null)
                    {
                        await _checkoutUiFlow.ShowPaymentProcessingAsync(totals.TotalDue, paymentWait.Snapshot).ConfigureAwait(false);
                        paymentStatusActive = true;
                    }
                    result = await _checkout.CheckoutAsync(payRequest).ConfigureAwait(false);
                }
            }

            if (!result.IsSuccess)
            {
                var error = string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? PaymentErrorMessages.GenericFailure
                    : result.ErrorMessage;
                // 2026-10-27 (Б-03 сервера, PRICE_SYNC): сервер не провёл чек — цена строки устарела (409 price_changed). Берём актуальные цены
                // (из ответа сервера или карточек товаров), обновляем чек и после сообщения возвращаем кассира в окно оплаты с новым итогом.
                // Новая оплата — новое тело, значит новый ключ идемпотентности (PosCheckoutService.Quick), второго списания нет: сервер ничего не создал.
                IReadOnlyList<ReceiptSnapshotCartEditor.LinePriceChange>? rejectedChanges = null;
                // 2026-11-27 (expected_total): 409 total_mismatch — продажа НЕ проведена; строки сервера ложатся на чек (корзина не теряется), кассир снова в окне оплаты с новым итогом.
                var totalMismatchRecalculated = false;
                if (result.TotalMismatchRejected)
                {
                    var payload = result.TotalMismatchPayload;
                    await RunOnUiThreadAsync(() => totalMismatchRecalculated = ApplyTotalMismatch(payload)).ConfigureAwait(false);
                }
                if (result.PriceChanged)
                {
                    rejectedChanges = await ApplyServerRejectedPricesAsync(result.PriceChanges).ConfigureAwait(false);
                    if (rejectedChanges.Count > 0)
                    {
                        error = CartPriceSync.ToastText(rejectedChanges) + " " + Tr.T(
                            "Продажа НЕ проведена — проверьте новый итог и оплатите ещё раз.",
                            "Сатуу ӨТКӨРҮЛГӨН ЖОК — жаңы жыйынтыкты текшерип, кайра төлөңүз.",
                            "The sale was NOT recorded — check the new total and pay again.",
                            "Satış KAYDEDİLMEDİ — yeni toplamı kontrol edip tekrar ödeyin.",
                            "Sotuv O'TKAZILMADI — yangi jami summani tekshirib, yana to'lang.");
                    }
                    else
                    {
                        var names = result.PriceChanges is { Count: > 0 } pc ? string.Join(", ", pc.Take(3).Select(m => m.Name)) : "—";
                        error = Tr.T(
                            // 2026-10-29 (приёмка 1.17.65, В-2): без «удалите позиции и добавьте заново» — обычные строки (в том числе чека, начатого без связи)
                            // обновляются выше сами; сюда доходят только особые строки (опт, упаковка, своя цена), и повтор оплаты сверит их снова.
                            $"Цена изменилась на сервере ({names}), но касса не смогла сама пересчитать эти строки. Продажа НЕ проведена. Нажмите «Обновить» в каталоге и оплатите ещё раз — цены будут запрошены повторно.",
                            $"Сервердеги баа өзгөрдү ({names}), бирок касса бул саптарды өзү кайра эсептей алган жок. Сатуу ӨТКӨРҮЛГӨН ЖОК. Каталогдо «Жаңыртуу» баскычын басып, кайра төлөңүз — баалар кайра суралат.",
                            $"The price changed on the server ({names}), but the till could not recalculate these lines itself. The sale was NOT recorded. Press “Refresh” in the catalog and pay again — prices will be requested again.",
                            $"Fiyat sunucuda değişti ({names}) ancak kasa bu satırları kendisi yeniden hesaplayamadı. Satış KAYDEDİLMEDİ. Katalogda «Yenile»ye basıp tekrar ödeyin — fiyatlar yeniden istenecek.",
                            $"Narx serverda o'zgardi ({names}), lekin kassa bu qatorlarni o'zi qayta hisoblay olmadi. Sotuv O'TKAZILMADI. Katalogda «Yangilash»ni bosib, yana to'lang — narxlar qayta so'raladi.");
                    }
                }

                PosLogger.Log($"PAY failed result: {error}", "PAYMENT");
                // 2026-12-10 (аудит 10.12, дыра 1): сервер отказал по купону — продажа не проведена, купон со скидкой снимается из чека (кассир решает, продавать ли без него).
                if (result.CouponRejected)
                    await RunOnUiThreadAsync(() => DropRefusedCoupon(paidSessionId)).ConfigureAwait(false);
                // 2026-09-28: после отказа (в том числе сверки суммы с сервером) чек мог
                // обновиться данными серверной корзины — экран показывает то, что реально в чеке.
                await RunOnUiThreadAsync(() =>
                {
                    ClearCheckoutDisplay(push: false); // 2026-10-27 (В-2): ниже SyncLinesAndTotals сам обновит экран покупателя
                    SyncLinesAndTotals();
                }).ConfigureAwait(false);
                if (LooksLikeShiftNotOpenError(error))
                    ShiftDesyncDetected?.Invoke(this, EventArgs.Empty);
                if (_checkoutUiFlow != null)
                {
                    await _checkoutUiFlow.ShowPaymentResultAsync(false, error).ConfigureAwait(false);
                    paymentStatusActive = false;
                }
                await RunOnUiThreadAsync(() =>
                {
                    _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Failed, error);
                    if (_checkoutUiFlow == null)
                        _prompts.ShowError(error);
                }).ConfigureAwait(false);
                // 2026-10-27: цены обновлены — назад в окно оплаты (не больше двух раз подряд: дальше ошибка, чтобы не крутиться вхолостую).
                if ((rejectedChanges is { Count: > 0 } || totalMismatchRecalculated) && priceRetry < 2)
                {
                    PosLogger.Log($"PRICE_SYNC: цены чека обновлены после отказа сервера — окно оплаты открыто снова (повтор {priceRetry + 1}).", "PRICE_SYNC");
                    PreferredPaymentMethod = preferredMethod;
                    await PayCoreAsync(priceRetry + 1).ConfigureAwait(false);
                }

                return;
            }

            PosLogger.Log(
                $"PAY success: offline={result.SavedOffline}, total={result.TotalAmount:0.00}",
                "PAYMENT");
            // 2026-10-27 (Б-03): сервер провёл чек и заметил расхождение цены — только журнал (PRICE_SYNC уже написан) и тост.
            if (!string.IsNullOrWhiteSpace(result.PriceMismatchNote))
            {
                var mismatchNote = result.PriceMismatchNote;
                await RunOnUiThreadAsync(() => MainStatusViewModel.TryShowInfoToast(mismatchNote)).ConfigureAwait(false);
            }
            // 2026-11-05 (сервер ceba67c): сервер объединил одинаковые строки — ненавязчивый тост, чек не ломается.
            if (!string.IsNullOrWhiteSpace(result.ServerWarningNote))
            {
                var warningNote = result.ServerWarningNote;
                await RunOnUiThreadAsync(() => MainStatusViewModel.TryShowInfoToast(warningNote)).ConfigureAwait(false);
            }

            LogPendingInsufficientStockOverrideIfAny(result);
            // 2026-10-29 (ревью, В-7): онлайн-продажа «в долг» — долг клиента в кэше растёт сразу (для проверки лимита «в долг» без связи).
            if (!result.SavedOffline && checkoutVm.IsDebtMode && !string.IsNullOrWhiteSpace(checkoutVm.ClientId))
            {
                try
                {
                    decimal.TryParse(cashReceived, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var prepaidNow);
                    var debtNow = Math.Round((decimal)result.TotalAmount, 2, MidpointRounding.AwayFromZero) - Math.Max(0m, prepaidNow); // 2026-11-01: половина вверх, как сервер (раньше банковское)
                    if (debtNow > 0m)
                        NurMarketKassa.Services.OfflineClientCache.ApplyConfirmed(checkoutVm.ClientId, "sale:" + (TryReadSaleId(result) ?? Guid.NewGuid().ToString("N")), debtNow);
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"Кэш клиентов: долг после онлайн-продажи не пересчитан: {ex.Message}", "WARNING");
                }
            }
            // 2026-12-03: чек в очереди (фоновая отправка или без связи) номера продажи ещё не имеет — привязки пишутся под временной ссылкой и переносятся после отправки
            var queuedId = result.SavedOffline ? result.QueueEntryId : null;
            var saleRef = TryReadSaleId(result) ?? (string.IsNullOrWhiteSpace(queuedId) ? null : QueuedSaleRef.Of(queuedId));
            RecordSoldLineItemsForHistory(saleRef);
            RecordLossSale(saleRef, lossLines);
            CreditOrRedeemLoyaltyPoints(checkoutVm, result, saleRef);
            RecordCouponUseAfterSale(checkoutVm, saleRef, result); // 2026-12-10: применение скидочного купона — только после успешной оплаты
            if (!string.IsNullOrWhiteSpace(queuedId))
                QueuedSaleRef.RelinkIfSynced(queuedId); // фоновая отправка успела раньше этих записей
            // 2026-10-04, стресс-тест на Android: касса, закрытая сразу после оплаты (сбой, разряд, смахнули из
            // недавних), при запуске восстанавливала ОПЛАЧЕННЫЙ чек с товарами — риск продать их второй раз.
            // Корзина к этому месту уже новая (PosCheckoutService), а на диск состояние попадало только после окна
            // «Платёж принят» и ещё 0,4 с. Теперь окно кассы пишет его сразу (MainWindow, PaymentCommitted).
            await RunOnUiThreadAsync(() => PaymentCommitted?.Invoke(this, EventArgs.Empty)).ConfigureAwait(false);
            // Каталог должен мгновенно отразить проданный остаток (та же логика, что и после
            // пополнения склада при нулевом остатке — RefreshCatalogCommand делает полную
            // синхронизацию с сервером, а не только точечный пересчёт проданных позиций).
            // ОБЯЗАТЕЛЬНО через диспетчер: к этому месту метод уже выполняется в продолжении
            // после ConfigureAwait(false) (см. комментарий ниже про OpenNextDeferredCartIfAnyAsync)
            // — прямой вызов ICommand.Execute трогает Avalonia UI не с UI-потока и рушит
            // приложение ("Call from invalid thread").
            if (_onCheckoutSuccess != null)
                await _dispatcher.InvokeAsync(_onCheckoutSuccess).ConfigureAwait(false);

            if (_checkoutUiFlow != null)
            {
                // 2026-12-03: фоновая отправка — для кассира это обычная прошедшая оплата (не «сохранено до восстановления связи»).
                var successMessage = result.SavedOffline && !result.SentInBackground
                    ? OfflineModeHelper.IsServerOutage
                        // 2026-09-29: авария сервера — кассиру коротко, что с чеком, без причин сбоя.
                        ? Tr.T("Чек сохранён, отправится автоматически.", "Чек сакталды, автоматтык түрдө жөнөтүлөт.",
                            "Receipt saved, it will be sent automatically.", "Fiş kaydedildi, otomatik olarak gönderilecek.",
                            "Chek saqlandi, avtomatik ravishda yuboriladi.")
                        : Tr.T(
                        "Оплата сохранена. Данные будут отправлены при восстановлении связи.",
                        "Төлөм сакталды. Байланыш калыбына келгенде маалымат жиберилет.", "Payment saved. The data will be sent once the connection is restored.", "Ödeme kaydedildi. Veriler bağlantı yeniden kurulunca gönderilecek.", "To'lov saqlandi. Ma'lumotlar aloqa tiklanganda yuboriladi.")
                    : Tr.T("Платёж принят. Открываем новый чек.", "Төлөм кабыл алынды. Жаңы чек ачылууда.", "Payment accepted. Opening a new receipt.", "Ödeme alındı. Yeni fiş açılıyor.", "To'lov qabul qilindi. Yangi chek ochilmoqda.");
                await _checkoutUiFlow.ShowPaymentResultAsync(true, successMessage).ConfigureAwait(false);
                paymentStatusActive = false;
            }

            // 2026-09-28, продажа №1136: сервер провёл продажу не на ту сумму, что была в окне
            // оплаты, — кассир должен увидеть это сразу и вернуть/добрать разницу, а не узнать
            // из Z-отчёта. Окно модальное (после окна «Платёж принят»): пропустить его нельзя.
            if (!string.IsNullOrWhiteSpace(result.TotalMismatchWarning))
            {
                PosLogger.Log(
                    $"PAY total mismatch shown to cashier: window={checkoutVm.EffectiveTotalDue:0.00}, server={result.TotalAmount:0.00}",
                    "WARNING");
                await _dialogService.ShowErrorAsync(result.TotalMismatchWarning).ConfigureAwait(false);
            }

            await RunOnUiThreadAsync(() =>
            {
                // 2026-10-20, владелец (долг Д5): продажа «в долг» — покупатель видит, сколько в долг и до какого числа.
                var thanks = Tr.T("Спасибо за покупку!", "Сатып алганыңыз үчүн рахмат!", "Thank you for your purchase!", "Alışverişiniz için teşekkürler!", "Xaridingiz uchun rahmat!");
                if (checkoutVm.IsDebtMode && checkoutVm.DebtScheduleForApi is { } debtPlan)
                {
                    var debtSum = MoneyText.Som(debtPlan.Payments.Sum(p => p.Amount));
                    var dueText = debtPlan.LastDueDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
                    thanks += "\n" + Tr.T($"В долг {debtSum} — до {dueText}", $"Карызга {debtSum} — {dueText} чейин", $"On credit {debtSum} — until {dueText}",
                        $"Veresiye {debtSum} — {dueText} tarihine kadar", $"Qarzga {debtSum} — {dueText} gacha");
                }
                ClearCheckoutDisplay(push: false); // 2026-10-27 (В-2): чек оплачен — дальше экран строится по новому чеку
                // 2026-10-26: внесено / сдача / оплачено и «Оплата принята» — одним вызовом (раньше здесь стояли суммы для наличных и статус).
                ShowPaymentResultOnCustomerDisplay(checkoutVm.PaymentMethod, cashReceived,
                    result.TotalMismatchWarning != null ? result.TotalAmount : checkoutVm.EffectiveTotalDue, thanks);
                // 2026-10-04: чек оплачен — клиент QR остаётся у этого покупателя, а не переходит к следующему.
                ForgetReceiptClient(paidSessionId);
                SyncLinesAndTotals();
                // 2026-12-03: фоновая отправка могла пройти, пока шло окно «Платёж принят», — тогда плашка сразу с номером продажи
                var sentId = result.SentInBackground && result.QueueEntryId is { } bgId && OfflineOperationsStore.ServerIdOf(bgId) is { Length: > 0 } serverId ? serverId : null;
                // 2026-10-18, ревью этапа 6: что реально проведено — для плашки «Продажа прошла» и копии именно этого чека.
                LastSale = new LastSaleInfo(
                    result.TotalAmount,
                    checkoutVm.PaymentMethod,
                    _lastCashReceivedForDisplay,
                    cashReceived,
                    _lastChangeDueForDisplay,
                    result.SavedOffline && sentId is null,
                    TryReadSaleId(result) ?? sentId,
                    result.CartJsonSnapshot,
                    DateTime.Now,
                    // 2026-10-21 (ревью денег, п. 1): безналичная часть — для журнала возвратов.
                    checkoutVm.NonCashReceivedForApi,
                    TryReadSaleNumber(result),
                    result.SentInBackground ? result.QueueEntryId : null);
                // 2026-11-05 (волна 2-Б, функция 8): клиент с привязанным к боту телефоном получает чек в Telegram (в фоне; выключено — ничего).
                TelegramReceiptDelivery.AfterSale(checkoutVm.ClientId, checkoutVm.SelectedClient?.Phone, result.CartJsonSnapshot, TryReadSaleNumber(result), result.TotalAmount,
                    checkoutVm.PaymentMethod, cashReceived, DateTime.Now, result.SavedOffline);
                CheckoutSucceeded?.Invoke(this, EventArgs.Empty);
                CartMessage = result.SavedOffline
                    ? result.InfoMessage ?? Tr.T("Оплата сохранена локально.", "Төлөм локалдык түрдө сакталды.", "Payment saved locally.", "Ödeme yerel olarak kaydedildi.", "To'lov shu kompyuterda saqlandi.")
                    : result.InfoMessage ?? Tr.T("Оплата выполнена. Новый чек открыт.", "Төлөм аткарылды. Жаңы чек ачылды.", "Payment completed. A new receipt has been opened.", "Ödeme tamamlandı. Yeni fiş açıldı.", "To'lov amalga oshirildi. Yangi chek ochildi.");
                if (!string.IsNullOrEmpty(paidSessionId) && _rentalsAwaitingPayment.Remove(paidSessionId, out var paidRental))
                {
                    var rentalNo = paidRental.Number;
                    CartMessage = Tr.T($"Прокат №{rentalNo} оплачен. Он закроется, когда клиент вернёт вещь: «Прокат» → номер с чека → «Принять возврат».",
                        $"Прокат №{rentalNo} төлөндү. Кардар буюмду кайтарганда жабылат: «Прокат» → чектеги номер → «Кайтарууну кабыл алуу».",
                        $"Rental #{rentalNo} paid. It closes when the client returns the item: “Rentals” → number from the receipt → “Take back”.",
                        $"Kiralama №{rentalNo} ödendi. Müşteri ürünü iade edince kapanır: «Kiralama» → fişteki numara → «İadeyi al».",
                        $"Prokat №{rentalNo} to'landi. Mijoz buyumni qaytarganda yopiladi: «Prokat» → chekdagi raqam → «Qaytarishni qabul qilish».");
                }
            }).ConfigureAwait(false);

            // 2026-10-04, отчёт о производительности (п. 9): чек печатается в фоне, уже после сброса чека —
            // не напечатался, кассир видит то же сообщение, что раньше показывалось сразу после оплаты.
            if (result.ReceiptPrintTask is { } printTask)
                _ = ReportReceiptNotPrintedAsync(printTask, result.SavedOffline);
            // 2026-12-05: долг с предоплатой — итог фоновой проверки заменяет «касса проверяет».
            if (result.DebtPrepaymentTask is { } debtPrepayment)
                _ = ReportDebtPrepaymentAsync(debtPrepayment, result.InfoMessage);

            if (_checkoutUiFlow != null)
            {
                // Нажатие "Оплатить" в диалоге чекаута уже было подтверждением кассира —
                // чек уже напечатан выше (если PrintReceipt был включён), доп. модалка
                // "Оплата выполнена" с кнопками печати/закрытия только добавляла лишний клик.
                PosLogger.Log("PAY success, no extra confirmation dialog", "PAYMENT");

                // Если у кассира есть другие отложенные чеки (например, очередь ожидающих клиентов),
                // открываем самый старый вместо пустого нового чека.
                // Must run via the dispatcher: by this point we're on a thread-pool continuation
                // (every await above uses ConfigureAwait(false)), but everything this call chain
                // touches (RefreshFromCart -> SyncLinesFromCart -> RaiseCartCommands, window
                // creation) requires the UI thread and previously threw "Call from invalid thread".
                await _dispatcher.InvokeAsync(() => _checkoutUiFlow.OpenNextDeferredCartIfAnyAsync())
                    .ConfigureAwait(false);
            }
            else if (!string.IsNullOrWhiteSpace(result.InfoMessage) && result.SavedOffline)
            {
                await _dialogService.ShowInfoAsync(result.InfoMessage).ConfigureAwait(false);
            }

            PosLogger.Log("PAY finished", "PAYMENT");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"PAY failed: {ex}", "PAYMENT");
            var error = PaymentErrorMessages.ForCashier(ex);
            if (LooksLikeShiftNotOpenError(error))
                ShiftDesyncDetected?.Invoke(this, EventArgs.Empty);
            var errorShownInStatus = false;
            if (_checkoutUiFlow != null && paymentStatusActive)
            {
                try
                {
                    await _checkoutUiFlow.ShowPaymentResultAsync(false, error).ConfigureAwait(false);
                    errorShownInStatus = true;
                }
                catch (Exception statusEx)
                {
                    PosLogger.Log($"PAY error status dialog failed: {statusEx}", "PAYMENT");
                }
                finally
                {
                    paymentStatusActive = false;
                }
            }
            await RunOnUiThreadAsync(() =>
            {
                _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Failed, error);
                if (!errorShownInStatus)
                    _prompts.ShowError(error);
            }).ConfigureAwait(false);
        }
        finally
        {
            await RunOnUiThreadAsync(() =>
            {
                IsBusy = false;
                ClearCheckoutDisplay(push: true); // 2026-10-27 (В-2): ошибка до результата — экран покупателя снова по чеку
            }).ConfigureAwait(false);
            _ = ResetCustomerDisplayStatusAfterDelayAsync();
        }
    }

    /// <summary>2026-10-04, п. 9: дождаться фоновой печати чека и, если чек не напечатан, сказать кассиру
    /// теми же словами, что и раньше (тогда — сразу после оплаты, до сброса чека).</summary>
    /// <summary>2026-12-05: учтена — спокойное подтверждение на месте «проверяет» (если строку уже сменило другое сообщение, не перебиваем).
    /// Не подтверждена — тост и строка под чеком (когда она свободна): сначала проверить долг, деньги повторно не брать.</summary>
    private async Task ReportDebtPrepaymentAsync(Task<DebtPrepaymentOutcome> check, string? checkingMessage)
    {
        try
        {
            var outcome = await check.ConfigureAwait(false);
            if (!outcome.Confirmed)
                CatalogCacheService.RaiseToast(outcome.Message, true);
            await RunOnUiThreadAsync(() =>
            {
                if (string.Equals(CartMessage, checkingMessage, StringComparison.Ordinal) || (!outcome.Confirmed && !HasCartMessage))
                    CartMessage = outcome.Message;
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"PAY: итог проверки предоплаты долга не показан: {ex.Message}", "PAYMENT");
        }
    }

    private async Task ReportReceiptNotPrintedAsync(Task<bool> printTask, bool savedOffline)
    {
        bool printed;
        try
        {
            printed = await printTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"PAY: фоновая печать чека упала: {ex.Message}", "PRINTER");
            printed = false;
        }

        if (printed)
            return;

        PosLogger.Log("PAY: чек не напечатан (печать после оплаты, в фоне) — кассиру показано сообщение.", "PRINTER");
        var message = savedOffline
            ? Tr.T("Продажа сохранена, но чек не напечатан; используйте повторную печать.",
                "Сатуу сакталды, бирок чек басылган жок; чекти кайра басып чыгарыңыз.",
                "The sale is saved, but the receipt wasn't printed; use reprint.",
                "Satış kaydedildi ancak fiş yazdırılmadı; yeniden yazdırmayı kullanın.",
                "Sotuv saqlandi, lekin chek chop etilmadi; qayta chop etishdan foydalaning.")
            : Tr.T("Оплата выполнена, но чек не напечатан; используйте повторную печать.",
                "Төлөм аткарылды, бирок чек басылган жок; чекти кайра басып чыгарыңыз.",
                "Payment completed, but the receipt wasn't printed; use reprint.",
                "Ödeme tamamlandı ancak fiş yazdırılmadı; yeniden yazdırmayı kullanın.",
                "To'lov amalga oshirildi, lekin chek chop etilmadi; qayta chop etishdan foydalaning.");
        try
        {
            await RunOnUiThreadAsync(() => CartMessage = message).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"PAY: сообщение «чек не напечатан» не показано: {ex.Message}", "PRINTER");
        }
    }

    /// <summary>2026-12-16 (дыра 3): окно «Проводим оплату…» закрыто ради вопроса «открыть смену?»; перед показом ошибки открываем его снова — окно результата показывается в нём
    /// (без окна ShowPaymentResultAsync ничего не показывает и кассир не увидит причину).</summary>
    private async Task ReopenProcessingForResultAsync(double totalDue, PaymentWaitState wait)
    {
        if (_checkoutUiFlow != null)
            await _checkoutUiFlow.ShowPaymentProcessingAsync(totalDue, wait.Snapshot).ConfigureAwait(false);
    }

    /// <summary>Отличает отказ сервера "смена не открыта" от прочих ошибок оплаты (нехватка
    /// наличных, сбой сети и т.п.) по тексту ответа или по коду shift_not_open — логика в ShiftRefusal (2026-12-16: вынесена для тестов, добавлен код).</summary>
    internal static bool LooksLikeShiftNotOpenError(string? error) => ShiftRefusal.LooksLikeShiftNotOpen(error);

    /// <summary>
    /// Вызывается из MainWindow.Dialogs.cs (TryReplenishStockForOverrideAsync) после того, как
    /// кассир нажал «Подтвердить и добавить» на предупреждении о нулевом остатке И реально
    /// пополнил склад через инвентаризационный акт — товар уже добавлен в чек, здесь только
    /// запоминается причина для журнала «Некорректные чеки» (см. LogPendingInsufficientStockOverrideIfAny,
    /// который запишет запись после того, как этот чек реально будет оплачен).
    /// </summary>
    public void RecordInsufficientStockOverride(string productName, double soldQuantity, double addedQuantity, string unit)
    {
        var soldText = FormatQty(soldQuantity);
        var addedText = FormatQty(addedQuantity);
        _pendingInsufficientStockNotes.Add(
            $"{productName} — продано {soldText} {unit} (остаток был равен нулю, пополнено на складе: {addedText} {unit})");
    }

    private static string FormatQty(double value) =>
        value.ToString(value % 1 < 1e-6 ? "0" : "0.###", CultureInfo.InvariantCulture);

    private void LogPendingInsufficientStockOverrideIfAny(PosCheckoutResult result)
    {
        if (_pendingInsufficientStockNotes.Count == 0)
            return;

        try
        {
            IrregularReceiptsStore.Append(new IrregularReceiptEntry
            {
                Tag = IrregularReceiptEntry.InsufficientStock,
                // 2026-10-23 (аудит, круг 8, В-1): в журнале некорректных чеков — имя кассира, id только если имени нет.
                CashierName = !string.IsNullOrWhiteSpace(PosApp.CurrentUserDisplayName) ? PosApp.CurrentUserDisplayName : PosApp.CurrentUserId,
                Note = string.Join("; ", _pendingInsufficientStockNotes),
                Total = result.TotalAmount,
                CartJson = result.CartJsonSnapshot ?? "{}",
            });
        }
        catch (Exception ex)
        {
            PosLogger.Log($"IRREGULAR receipt log failed: {ex}", "IRREGULAR");
        }
        finally
        {
            _pendingInsufficientStockNotes.Clear();
        }
    }

    /// <summary>Пишет проданные позиции в локальную историю (AI-фичи 2026-09-03, п.1 — прогноз
    /// пополнения склада). ДОЛЖНО вызываться до SyncLinesFromCart() — тот заново наполняет Lines
    /// для следующего чека, стирая только что проданные позиции.</summary>
    /// <summary>Номер продажи из ответа сервера на оплату. У офлайн-продажи его нет — тогда
    /// строка истории останется без номера, и бэкфилл на другой кассе подтянет этот чек как
    /// чужой. Задвоения не будет: свою запись касса делает только у себя, а после выгрузки
    /// офлайн-чека сервер вернёт тот же чек уже с номером.</summary>
    private static string? TryReadSaleId(PosCheckoutResult result)
    {
        if (result.CheckoutResponse is not { } response || response.ValueKind != System.Text.Json.JsonValueKind.Object)
            return null;

        foreach (var key in new[] { "id", "sale_id", "sale" })
        {
            if (!response.TryGetProperty(key, out var value))
                continue;

            var text = value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : value.ToString();
            if (!string.IsNullOrWhiteSpace(text))
                return text;
        }

        return null;
    }

    /// <summary>2026-11-03 (Д-2): номер чека (number) из ответа оплаты; нет поля (офлайн) — null.</summary>
    private static string? TryReadSaleNumber(PosCheckoutResult result)
    {
        if (result.SavedOffline || result.CheckoutResponse is not { } response || response.ValueKind != System.Text.Json.JsonValueKind.Object)
            return null;
        if (!response.TryGetProperty("number", out var value))
            return null;
        var text = value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : value.ToString();
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private void RecordSoldLineItemsForHistory(string? saleId)
    {
        // 2026-10-01: подсказки допродажи этого чека получают номер продажи (выручка допродажи).
        try { UpsellService.LinkSale(_upsellCartKey, saleId); }
        catch (Exception ex) { PosLogger.Log($"Допродажа: продажа не привязана ({ex.Message}).", "WARNING"); }

        try
        {
            var soldAt = DateTime.UtcNow;

            // 2026-09-23. Раньше сюда писалась UnitPrice — цена ДО скидки на позицию, а сама
            // скидка строки не сохранялась нигде. Вся аналитика, которая считает по этой
            // таблице (выгрузка в Excel и Word, Telegram-сводки, ABC, сезонность), завышала
            // выручку ровно на сумму построчных скидок. Пишем фактическую цену за единицу:
            // LineTotal уже за вычетом скидки строки.
            //
            // Скидка на ВЕСЬ чек и оплата бонусами сюда не входят намеренно — они лежат
            // отдельно (ClientLoyaltyStore.RecordSaleAdjustment) и вычитаются на уровне отчёта,
            // иначе вычлись бы дважды.
            var lines = Lines
                .Where(l => !string.IsNullOrWhiteSpace(l.ProductId))
                .Select(l => (
                    l.ProductId,
                    l.Title,
                    l.Quantity,
                    EffectiveUnitPrice: l.Quantity > 0
                        ? Math.Max(0, l.LineTotal) / l.Quantity
                        : l.UnitPrice,
                    soldAt))
                .ToList();

            if (lines.Count > 0)
                SoldLineItemsStore.AppendSale(lines, saleId);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Sold line item history write failed: {ex.Message}", "WARNING");
        }
    }

    /// <summary>Бонусная программа (AI-фичи 2026-09-04) — локальная, см. ClientLoyaltyStore.
    /// Начисляет заработанные баллы и списывает те, что кассир применил в диалоге оплаты, ОДНИМ
    /// изменением баланса (earned - redeemed), а не двумя отдельными записями.</summary>
    /// <summary>2026-12-05 (ТЗ «оплата на плохой связи», п. 5, осторожный вариант): ждать сервер заставляет только СПИСАНИЕ баллов (на другой кассе их могли уже потратить).
    /// Начисление не держит кассира: у чека в очереди операция ждёт номер продажи (<see cref="QueuedSaleRef"/>) и уходит после отправки чека.</summary>
    public static bool CanSendInBackground(bool loyaltyEnabled, string? clientId, double pointsRedeemed) =>
        !(loyaltyEnabled && !string.IsNullOrWhiteSpace(clientId) && pointsRedeemed >= 0.005);

    /// <summary>2026-12-05: сколько оплата ждёт перечитывание профиля перед отказом «ниже закупки».</summary>
    private static readonly TimeSpan BelowCostRecheckWait = TimeSpan.FromSeconds(1.5);

    private void CreditOrRedeemLoyaltyPoints(CheckoutViewModel checkoutVm, PosCheckoutResult result, string? saleRef)
    {
        // Скидку и списанные бонусы записываем ВСЕГДА, ещё до проверок бонусной программы:
        // скидка бывает и на чеке без клиента, а отчёту смены она нужна не меньше. Сервер
        // разделить эти две величины не может — он получает их одной суммой.
        RecordSaleAdjustmentForReports(checkoutVm, saleRef);

        if (!UserPreferences.Instance.LoyaltyEnabled)
            return;

        var clientId = checkoutVm.ClientId;
        if (string.IsNullOrWhiteSpace(clientId))
            return;

        try
        {
            var delta = checkoutVm.EarnedPointsPreview - checkoutVm.PointsRedeemed;
            ClientLoyaltyStore.AdjustBalance(clientId, delta);

            // 2026-09-13, живой баг: без привязки к ID продажи полный возврат чека не мог
            // найти и отменить эти же баллы — покупатель сохранял бонусы за возвращённый
            // товар навсегда.
            // 2026-09-21: здесь стоял PosSaleRowFormatter.TrySaleId — извлекатель для СТРОКИ
            // СПИСКА продаж. Он знает только id/sale_id/uuid/pk и не умеет ни вложенный
            // "sale": {...}, ни обёртку "data": {...}, которую checkout иногда возвращает.
            // На таком ответе id не находился, баллы при этом уже были начислены выше —
            // то есть возврат чека не мог их отменить НИКОГДА.
            // 2026-12-03: у чека в очереди saleId — временная ссылка (QueuedSaleRef): серверная операция с баллами ждёт номер продажи, локальная запись переносится на него.
            var saleId = saleRef;
            // 2026-10-05, запрос NurCRM: бонусы на сервере — списание и начисление отдельными операциями с номером чека
            // (сначала списание, чтобы хватило баланса). Без связи — очередь ServerLoyalty.
            var redeemed = checkoutVm.PointsRedeemed;
            var earned = checkoutVm.EarnedPointsPreview;
            _ = Task.Run(async () =>
            {
                if (redeemed >= 0.005)
                    await ServerLoyalty.PostAsync(clientId, -redeemed, "redeem", saleId, null).ConfigureAwait(false);
                if (earned >= 0.005)
                    await ServerLoyalty.PostAsync(clientId, earned, "earn", saleId, null).ConfigureAwait(false);
            });

            if (!string.IsNullOrEmpty(saleId))
            {
                ClientLoyaltyStore.RecordTransaction(saleId, clientId, delta);
            }
            else if (Math.Abs(delta) >= 0.005)
            {
                // Баланс уже изменён (иначе списанные баллы остались бы у покупателя), но без
                // id продажи привязки нет и возврат эти баллы не отменит. Для автономного режима это
                // известное ограничение, для онлайновой продажи — признак, что ответ сервера изменился.
                PosLogger.Log(
                    $"Лояльность: баллы изменены на {delta:0.##}, но id продажи не найден — возврат их не отменит " +
                    $"(offline={result.SavedOffline}).",
                    "WARNING");
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Loyalty balance update failed: {ex.Message}", "WARNING");
        }
    }

    /// <summary>Складывает в локальную таблицу скидку чека и ту её часть, что оплачена
    /// бонусами — отсюда отчёты смены берут строки «Скидки» и «Оплачено бонусами».
    /// 2026-12-03: для чека в очереди <paramref name="saleId"/> — временная ссылка (QueuedSaleRef), после отправки запись переносится на номер продажи.</summary>
    private static void RecordSaleAdjustmentForReports(CheckoutViewModel checkoutVm, string? saleId)
    {
        try
        {
            if (string.IsNullOrEmpty(saleId))
                return;

            var discount = checkoutVm.OrderDiscountAmount + checkoutVm.PointsRedeemed;
            ClientLoyaltyStore.RecordSaleAdjustment(
                saleId, PosApp.ActiveShiftId, discount, checkoutVm.PointsRedeemed);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Shift adjustment write failed: {ex.Message}", "WARNING");
        }
    }

    private async Task ResetCustomerDisplayStatusAfterDelayAsync()
    {
        try
        {
            // 2026-10-26, владелец (второй монитор): итог оплаты («внесено», «сдача») держался ровно 4 с, хотя в настройках
            // «Очистить экран через, сек.» — например, 10. Теперь после удачной оплаты ждём не меньше этой настройки.
            var version = Interlocked.Increment(ref _customerDisplayResetVersion);
            var delayMs = 4000;
            if (_customerDisplayShowsPayment)
                delayMs = Math.Max(delayMs, UserPreferences.Instance.CustomerDisplay.ClearDelaySeconds * 1000);
            await Task.Delay(delayMs).ConfigureAwait(false);
            await RunOnUiThreadAsync(() =>
            {
                // началась новая оплата или следующий покупатель — экран уже очищен, этот сброс устарел
                if (version != Volatile.Read(ref _customerDisplayResetVersion))
                    return;
                _lastCashReceivedForDisplay = null;
                _lastChangeDueForDisplay = null;
                _lastPaidAmountForDisplay = null;
                _customerDisplayShowsPayment = false;
                _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Idle);
                PushCustomerDisplay();
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"PAY status reset failed: {ex}", "PAYMENT");
        }
    }

    /// <summary>2026-10-26, владелец (второй монитор): итог удачной оплаты на экране покупателя — «Оплата принята», сколько
    /// внесено и сдача (наличные), для безнала, смешанной оплаты и предоплаты долга — сколько оплачено, без выдуманной сдачи.
    /// Только показ: деньги и чек не меняются. Раньше это стояло прямо в PayCoreAsync и умело только наличные.</summary>
    private void ShowPaymentResultOnCustomerDisplay(string paymentMethod, string cashReceived, double effectiveTotal, string message)
    {
        var parsed = double.TryParse(cashReceived, NumberStyles.Any, CultureInfo.InvariantCulture, out var cashPaid);
        if (paymentMethod == "cash" && parsed)
        {
            _lastCashReceivedForDisplay = cashPaid;
            // 2026-09-13, живой баг: totals был посчитан ДО открытия диалога оплаты, а
            // кассир мог внутри него применить скидку на чек или списать баллы лояльности
            // (checkoutVm.EffectiveTotalDue меняется, totals.TotalDue — нет). С клиента
            // списывается верная (пересчитанная) сумма, но экран покупателя показывал
            // сдачу от СТАРОЙ суммы — например, скидка снизила сумму на 85 сом, а сдача на
            // экране покупателя показывала на 85 сом меньше, чем реально нужно вернуть.
            // 2026-09-28: если сервер провёл продажу на другую сумму (TotalMismatchWarning),
            // сдача на экране покупателя — от суммы сервера (effectiveTotal уже учитывает это).
            _lastChangeDueForDisplay = Math.Max(0, cashPaid - effectiveTotal);
        }
        else
        {
            _lastCashReceivedForDisplay = null;
            _lastChangeDueForDisplay = null;
        }
        // оплачено: наличные, безнал и смешанная — весь чек; «в долг» — только предоплата, если она была
        _lastPaidAmountForDisplay = paymentMethod == "debt"
            ? (parsed && cashPaid > 0.004 ? cashPaid : null)
            : (effectiveTotal > 0.004 ? effectiveTotal : null);
        _customerDisplayShowsPayment = true;
        _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Success, message);
    }

    /// <summary>2026-10-26: убрать итог прошлой оплаты (суммы и пометку) и отменить её отложенный сброс экрана.</summary>
    private void ForgetPaymentOnCustomerDisplay()
    {
        Interlocked.Increment(ref _customerDisplayResetVersion);
        _lastCashReceivedForDisplay = null;
        _lastChangeDueForDisplay = null;
        _lastPaidAmountForDisplay = null;
        _customerDisplayShowsPayment = false;
    }

    /// <summary>public (не private): нужен извне для автосохранения текущего чека при
    /// принудительном выходе — например, когда во время работы истекает подписка компании
    /// (см. MainWindow.HandleSubscriptionExpiredDuringSessionAsync, в другой сборке).</summary>
    public async Task DeferCartAsync()
    {
        if (BlockedInTraining())
            return;
        await RunOnUiThreadAsync(() => IsBusy = true).ConfigureAwait(false);
        try
        {
            if (!HasItems)
            {
                await RunOnUiThreadAsync(() =>
                    _prompts.ShowWarning(Tr.T("Корзина пуста — нечего откладывать.", "Себет бош — калтырууга эч нерсе жок.", "The cart is empty — nothing to hold.", "Sepet boş — beklemeye alınacak bir şey yok.", "Savat bo'sh — kutishga qo'yadigan narsa yo'q."))).ConfigureAwait(false);
                return;
            }

            PersistActiveSessionSnapshot();

            // 2026-09-27, владелец: «при нажатии "Отложить чек" новый чек же должен выходить» —
            // раньше чек уходил в скрытый список «Отложенные» (⋮ Ещё), корзина пустела, и казалось,
            // что чек пропал. Теперь он остаётся вкладкой «Отложен ЧЧ:ММ» рядом, а кассиру
            // открывается новый пустой чек. Прежний путь — только когда вкладок уже максимум.
            if (_sessions.Count < MaxOpenReceipts)
            {
                await RunOnUiThreadAsync(() =>
                {
                    var held = GetActiveSession();
                    if (held != null)
                        held.DeferredAt = DateTime.Now;
                    CreateNewReceipt();
                    var heldName = held?.BaseName ?? "";
                    CartMessage = Tr.T($"Чек отложен — он во вкладке «{heldName}». Открыт новый чек.",
                        $"Чек калтырылды — ал «{heldName}» өтмөгүндө. Жаңы чек ачылды.",
                        $"Receipt held — it's in the “{heldName}” tab. A new receipt is open.",
                        $"Fiş beklemeye alındı — «{heldName}» sekmesinde. Yeni fiş açıldı.",
                        $"Chek kutishga qo'yildi — u «{heldName}» yorlig'ida. Yangi chek ochildi.");
                    PushCustomerDisplay();
                    NotifyHeldReceiptsChanged();
                    RaiseCartCommands();
                }).ConfigureAwait(false);
                return;
            }

            var result = await _deferredCart
                .DeferCurrentCartAsync(startNewSale: false)
                .ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                await RunOnUiThreadAsync(() =>
                    _prompts.ShowWarning(result.ErrorMessage ?? Tr.T("Не удалось отложить чек.", "Чекти калтыруу мүмкүн болгон жок.", "Could not hold the receipt.", "Fiş beklemeye alınamadı.", "Chekni kutishga qo'yib bo'lmadi."))).ConfigureAwait(false);
                return;
            }

            await RunOnUiThreadAsync(() =>
            {
                _cart.ResetForNewReceipt();
                // 2026-10-04: чек ушёл в «Отложенные» без клиента QR — вкладка теперь для нового покупателя.
                ForgetReceiptClient(_activeSessionId);
                PersistActiveSessionSnapshot();
                SyncLinesAndTotals();
                CartMessage = Tr.T($"Отложено: «{result.Label}». Текущий чек очищен.", $"Калтырылды: «{result.Label}». Учурдагы чек тазаланды.",
                    $"Held: “{result.Label}”. Current receipt cleared.", $"Beklemeye alındı: «{result.Label}». Mevcut fiş temizlendi.",
                    $"Kutishga qo'yildi: «{result.Label}». Joriy chek tozalandi.");
                NotifyHeldReceiptsChanged();
                RaiseCartCommands();
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"DEFER failed: {ex}", "DEFER");
            await RunOnUiThreadAsync(() =>
                _prompts.ShowError(Tr.T("Не удалось отложить чек.", "Чекти калтыруу мүмкүн болгон жок.", "Could not hold the receipt.", "Fiş beklemeye alınamadı.", "Chekni kutishga qo'yib bo'lmadi."))).ConfigureAwait(false);
        }
        finally
        {
            await RunOnUiThreadAsync(() => IsBusy = false).ConfigureAwait(false);
        }
    }

    private async Task RestoreLastHeldReceiptAsync()
    {
        if (BlockedInTraining())
            return;
        await RunOnUiThreadAsync(() => IsBusy = true).ConfigureAwait(false);
        try
        {
            var latest = DeferredCartsStore.TryGetLatest();
            if (latest is null && GetHeldTabEntries().OrderByDescending(x => x.SavedAt).FirstOrDefault() is { } heldTab)
            {
                // 2026-11-21: очередь пуста, но есть чек-вкладка «Отложен ЧЧ:ММ» — возвращаем её (раньше «Нет отложенных чеков»).
                await RunOnUiThreadAsync(() => { OpenHeldTab(heldTab.Id); }).ConfigureAwait(false);
                return;
            }
            if (latest is null)
            {
                await RunOnUiThreadAsync(() =>
                    _prompts.ShowWarning(Tr.T("Нет отложенных чеков для возврата.", "Кайтаруу үчүн калтырылган чектер жок.", "No held receipts to restore.", "Geri getirilecek bekletilen fiş yok.", "Qayta ochish uchun kutishdagi cheklar yo'q."))).ConfigureAwait(false);
                return;
            }

            await RunOnUiThreadAsync(() =>
            {
                PersistActiveSessionSnapshot();
                var currentHasItems = HasItems;
                var currentJson = OpenReceiptSnapshot.CloneCartJson(OpenReceiptSnapshot.Capture(_cart).CartJson);

                if (currentHasItems)
                {
                    // Вариант Б: SWAP — текущий уходит в архив.
                    DeferredCartsStore.Add(new DeferredCartEntry
                    {
                        Label = BuildHeldLabel(Tr.T("Обмен", "Алмашуу", "Swap", "Değişim", "Almashtirish")),
                        CartJson = currentJson,
                    });
                }

                ApplyCartJson(latest.CartJson);
                DeferredCartsStore.RemoveIds(new[] { latest.Id });
                // 2026-10-04: во вкладке теперь чек другого покупателя — клиента QR с неё снимаем.
                ForgetReceiptClient(_activeSessionId);

                SyncLinesAndTotals();
                CartMessage = currentHasItems
                    ? Tr.T("Чеки обменяны с последним отложенным.", "Чектер акыркы калтырылган менен алмаштырылды.", "Receipts swapped with the last held one.", "Mevcut fiş, son bekletilen fişle yer değiştirdi.", "Cheklar oxirgi kutishdagi chek bilan almashtirildi.")
                    : Tr.T($"Возвращён отложенный чек «{latest.Label}».", $"Калтырылган «{latest.Label}» чеги кайтарылды.",
                        $"Restored held receipt “{latest.Label}”.", $"Bekletilen fiş geri getirildi: «{latest.Label}».",
                        $"Kutishdagi chek qayta ochildi: «{latest.Label}».");
                NotifyHeldReceiptsChanged();
                RaiseCartCommands();
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"RESTORE held failed: {ex}", "DEFER");
            await RunOnUiThreadAsync(() =>
                _prompts.ShowError(Tr.T("Не удалось вернуть отложенный чек.", "Калтырылган чекти кайтаруу мүмкүн болгон жок.", "Could not restore the held receipt.", "Bekletilen fiş geri getirilemedi.", "Kutishdagi chekni qayta ochib bo'lmadi."))).ConfigureAwait(false);
        }
        finally
        {
            await RunOnUiThreadAsync(() => IsBusy = false).ConfigureAwait(false);
        }
    }

    // 2026-10-22 (модалки, пакет 1, живой аудит): при одном чеке «Удалить чек» была серой — теперь она очищает
    // единственный чек (с подтверждением «Очистить чек»), если в нём есть товары.
    private bool CanDeleteActiveReceiptCore() => (_sessions.Count > 1 || HasItems) && !IsBusy;

    /// <summary>2026-10-18, владелец: «Удалить чек» (вкладку с товарами) — тот же личный код доступа CartDelete, что у
    /// «Очистить чек», если код задан в настройках (Сотрудники / сайт); без кода — как раньше, сразу.</summary>
    private async Task DeleteActiveReceiptAsync()
    {
        var active = GetActiveSession();
        if (active is null)
            return;
        // 2026-10-22 (модалки, пакет 1): единственный чек не удаляется, а очищается — тот же путь, что «Очистить чек»
        // (вопрос, право DeleteCartItem, код CartDelete, журнал удалённого).
        if (_sessions.Count <= 1)
        {
            await ClearCartAsync().ConfigureAwait(false);
            return;
        }
        string? confirmedBy = null;
        if (_sessions.Count > 1 && CurrentCartItems().Any())
        {
            // 2026-10-20 (живой аудит кассы, К11): вкладка с товарами удалялась одним нажатием (без кода CartDelete — вовсе без
            // вопроса). Теперь — как «Очистить корзину»: сначала вопрос, потом (если задан) код.
            var count = CurrentCartItems().Count();
            if (!await _prompts.ConfirmAsync(Tr.T(
                    $"Удалить «{active.BaseName}» вместе с товарами (позиций: {count})?",
                    $"«{active.BaseName}» товарлары менен өчүрүлсүнбү (позиция: {count})?",
                    $"Delete “{active.BaseName}” with its items ({count})?",
                    $"«{active.BaseName}» ürünleriyle birlikte silinsin mi ({count} kalem)?",
                    $"«{active.BaseName}» mahsulotlari bilan o'chirilsinmi (pozitsiyalar: {count})?"),
                    // 2026-10-22 (модалки, пакет 1): глагол и красная кнопка — удаление с товарами необратимо.
                    Tr.T("Удалить чек", "Чекти өчүрүү", "Delete receipt", "Fişi sil", "Chekni o'chirish"),
                    danger: true).ConfigureAwait(false))
                return;
            // 2026-10-18, ревью: как у «Очистить чек» (аудит 16.09) — без права удалять позиции вкладку с товарами не удалить.
            if (!DemandPermission(PosPermissions.DeleteCartItem))
                return;
            if (!await DemandEmployeeAccessCodeAsync(
                    NurMarketKassa.Services.EmployeeAccessGate.CartDelete,
                    Tr.T("Удаление чека", "Чекти өчүрүү", "Deleting the receipt", "Fiş silme", "Chekni o'chirish"),
                    Tr.T($"Введите свой код доступа, чтобы удалить «{active.BaseName}» с товарами.",
                        $"«{active.BaseName}» товарлары менен өчүрүү үчүн жеке кодуңузду киргизиңиз.",
                        $"Enter your access code to delete “{active.BaseName}” with its items.",
                        $"«{active.BaseName}» fişini ürünleriyle silmek için erişim kodunuzu girin.",
                        $"«{active.BaseName}»ni mahsulotlari bilan o'chirish uchun kirish kodingizni kiriting."))
                    .ConfigureAwait(false))
                return;
            confirmedBy = _lastAccessCodeOwner;
        }
        await _dispatcher.InvokeAsync(() => DeleteActiveReceipt(active.Id, confirmedBy));
    }

    private void DeleteActiveReceipt(string expectedSessionId, string? confirmedBy)
    {
        var active = GetActiveSession();
        if (active is null)
            return;
        // 2026-10-18: пока спрашивали код, активной стала другая вкладка — её не удаляем (и говорим об этом).
        if (!string.Equals(active.Id, expectedSessionId, StringComparison.Ordinal))
        {
            CartMessage = Tr.T("Чек не удалён — открыта другая вкладка. Откройте нужный чек и удалите снова.",
                "Чек өчүрүлгөн жок — башка өтмөк ачык. Керектүү чекти ачып, кайра өчүрүңүз.",
                "Receipt not deleted — another tab is open. Open the receipt and delete it again.",
                "Fiş silinmedi — başka bir sekme açık. Fişi açıp yeniden silin.",
                "Chek o'chirilmadi — boshqa varaq ochiq. Kerakli chekni ochib, qayta o'chiring.");
            return;
        }

        if (_sessions.Count <= 1)
        {
            _prompts.ShowWarning(Tr.T("«Основной чек» удалить нельзя.", "«Негизги чек» өчүрүлбөйт.", "The “Main receipt” cannot be deleted.", "«Ana fiş» silinemez.", "«Asosiy chek»ni o'chirib bo'lmaydi."));
            return;
        }

        var index = _sessions.FindIndex(s => s.Id == active.Id);
        if (index < 0)
            return;

        // 2026-10-17, этап 4: строки удаляемой вкладки (это текущий чек) — в журнал «Удалено из чека».
        LogCartRemovals(CurrentCartItems(), CartRemovalLogStore.KindReceipt, confirmedBy: confirmedBy);
        _sessions.RemoveAt(index);
        RenameReceiptSessions();
        var nextIndex = Math.Clamp(index - 1, 0, _sessions.Count - 1);
        var next = _sessions[nextIndex];
        _activeSessionId = next.Id;
        ActiveReceiptTitle = next.BaseName;
        ApplySessionToCart(next);
        SyncLinesAndTotals();
        CartMessage = Tr.T($"Чек удалён. Активен «{next.BaseName}».", $"Чек өчүрүлдү. «{next.BaseName}» активдүү.",
            $"Receipt deleted. Active: “{next.BaseName}”.", $"Fiş silindi. Etkin: «{next.BaseName}».", $"Chek o'chirildi. Faol: «{next.BaseName}».");
        RaiseCartCommands();
    }

    private void ClearReceipt()
    {
        _cart.ResetForNewReceipt();
        // 2026-10-04: чек очищен — и клиент QR с него снимается.
        ForgetReceiptClient(_activeSessionId);
        PersistActiveSessionSnapshot();
        SyncLinesAndTotals();
        CartMessage = "";
        RaiseCartCommands();
    }

    private async Task ClearCartAsync()
    {
        if (!HasItems || IsBusy)
            return;

        // 2026-10-22 (модалки, пакет 1): «Очистить чек» — красная, рядом «Отмена» (было «Продолжить»).
        // 2026-11-06 (Д4-40, решение владельца): если вид показывает «Вернуть» (ClearUndoUiReady), вопроса нет — чек можно вернуть 5 секунд. Без «Вернуть» вопрос остаётся.
        if (!ClearUndoUiReady
            && !await _prompts.ConfirmAsync(Tr.T("Очистить текущий чек? Все товары будут убраны из чека.", "Учурдагы чекти тазалайсызбы? Бардык товарлар чектен алынат.",
                    "Clear the current receipt? All items will be removed.", "Mevcut fiş temizlensin mi? Tüm ürünler fişten çıkarılacak.",
                    "Joriy chekni tozalaysizmi? Barcha mahsulotlar chekdan olib tashlanadi."),
                Tr.T("Очистить чек", "Чекти тазалоо", "Clear receipt", "Fişi temizle", "Chekni tozalash"),
                danger: true).ConfigureAwait(false))
            return;

        // 2026-09-16, живой баг аудита ("обход PIN на очистку корзины") — удаление ОДНОЙ позиции
        // (RemoveLineAsync ниже) требует код доступа CartDelete, а полная очистка корзины раньше
        // спрашивала только "точно?" без кода — кассир без права на удаление мог обнулить всю
        // корзину в обход защиты, хотя это как минимум не менее разрушительное действие.
        if (!DemandPermission(PosPermissions.DeleteCartItem))
            return;
        if (!await DemandEmployeeAccessCodeAsync(
                NurMarketKassa.Services.EmployeeAccessGate.CartDelete,
                Tr.T("Очистка корзины", "Себетти тазалоо", "Clearing the cart", "Sepet temizleme", "Savatni tozalash"),
                Tr.T("Введите свой код доступа, чтобы очистить корзину.",
                    "Себетти тазалоо үчүн жеке кодуңузду киргизиңиз.",
                    "Enter your access code to clear the cart.",
                    "Sepeti temizlemek için erişim kodunuzu girin.",
                    "Savatni tozalash uchun kirish kodingizni kiriting."))
                .ConfigureAwait(false))
            return;

        // 2026-10-17, этап 4: кто подтвердил кодом — снимаем сразу, до следующего вопроса о коде.
        var confirmedBy = _lastAccessCodeOwner;
        string? undoJson = null;
        await _dispatcher.InvokeAsync(() =>
        {
            // 2026-11-06 (Д4-40): снимок чека до очистки — для «Вернуть».
            undoJson = OpenReceiptSnapshot.Capture(_cart).CartJson;
            // 2026-10-17, этап 4: каждая строка очищенного чека — в журнал «Удалено из чека» (одно действие — один BatchId).
            LogCartRemovals(CurrentCartItems(), CartRemovalLogStore.KindClear, confirmedBy: confirmedBy);
            ClearReceipt();
        }).ConfigureAwait(false);
        // 2026-11-06 (Д4-40): плашка «Чек очищен · Вернуть» вместо вопроса.
        if (ClearUndoUiReady && !string.IsNullOrWhiteSpace(undoJson))
        {
            await _dispatcher.InvokeAsync(() => OfferClearUndo(undoJson!)).ConfigureAwait(false);
            return;
        }
        // 2026-10-23 (аудит П-9): вместо окна «Сообщение» — лёгкая плашка под шапкой; окно — только если плашка недоступна.
        var clearedText = Tr.T("Корзина очищена.", "Себет тазаланды.", "Cart cleared.", "Sepet temizlendi.", "Savat tozalandi.");
        if (!MainStatusViewModel.TryShowInfoToast(clearedText))
            _prompts.ShowToast(clearedText);
    }

    // ── 2026-11-06 (Д4-40, решение владельца): «Очистить чек» без вопроса + «Вернуть» на 5 секунд ─────────────────────────────────────────────
    // Вид (BasketPanelView, волна В7) привязывает плашку к IsClearUndoVisible / ClearUndoText / UndoClearCommand и ставит ClearUndoUiReady = true. Пока вид этого не умеет,
    // вопрос «Очистить текущий чек?» остаётся: стереть чек одним нажатием без возврата нельзя.

    /// <summary>Вид показывает плашку «Чек очищен · Вернуть» и сам поставит true. true — «Очистить чек» не задаёт вопрос.</summary>
    public bool ClearUndoUiReady { get; set; }

    /// <summary>Сколько после очистки доступно «Вернуть» (в тестах можно сократить).</summary>
    public static TimeSpan ClearUndoWindow { get; set; } = TimeSpan.FromSeconds(5);

    private string? _clearUndoJson;
    private string? _clearUndoSessionId;
    private int _clearUndoVersion;
    private bool _isClearUndoVisible;
    private ICommand? _undoClearCommand;

    public bool IsClearUndoVisible
    {
        get => _isClearUndoVisible;
        private set => SetProperty(ref _isClearUndoVisible, value);
    }

    public string ClearUndoText => Tr.T("Чек очищен", "Чек тазаланды", "Receipt cleared", "Fiş temizlendi", "Chek tozalandi");

    public string UndoClearText => Tr.T("Вернуть", "Кайтаруу", "Undo", "Geri al", "Qaytarish");

    public ICommand UndoClearCommand => _undoClearCommand ??= new RelayCommand(UndoClear);

    private void OfferClearUndo(string cartJson)
    {
        _clearUndoJson = cartJson;
        _clearUndoSessionId = _activeSessionId;
        var version = Interlocked.Increment(ref _clearUndoVersion);
        IsClearUndoVisible = true;
        _ = Task.Run(async () =>
        {
            await Task.Delay(ClearUndoWindow).ConfigureAwait(false);
            _dispatcher.Post(() =>
            {
                if (version != Volatile.Read(ref _clearUndoVersion))
                    return;
                _clearUndoJson = null;
                IsClearUndoVisible = false;
            });
        });
    }

    private void UndoClear()
    {
        var json = _clearUndoJson;
        var sessionId = _clearUndoSessionId;
        Interlocked.Increment(ref _clearUndoVersion);
        _clearUndoJson = null;
        IsClearUndoVisible = false;
        if (string.IsNullOrWhiteSpace(json))
            return;
        // Вернуть можно только в тот же пустой чек: если кассир уже начал новый или перешёл на другую вкладку — не затираем его товары.
        if (!string.Equals(sessionId, _activeSessionId, StringComparison.Ordinal) || _cart.LineCount > 0 || IsBusy)
        {
            CartMessage = Tr.T("Чек уже не вернуть: в нём новые товары или открыта другая вкладка.", "Чекти кайтаруу мүмкүн эмес: ага жаңы товарлар кошулду же башка өтмөк ачык.",
                "The receipt cannot be restored: new items were added or another tab is open.", "Fiş geri getirilemez: yeni ürünler eklendi veya başka bir sekme açık.",
                "Chekni qaytarib bo'lmaydi: unga yangi mahsulotlar qo'shilgan yoki boshqa varaq ochiq.");
            return;
        }

        ApplyCartJson(json);
        PersistActiveSessionSnapshot();
        SyncLinesAndTotals();
        RaiseCartCommands();
        PosLogger.Log("CART: очистка чека отменена кассиром («Вернуть» в течение 5 с).", "CART");
        CartMessage = Tr.T("Чек возвращён.", "Чек кайтарылды.", "Receipt restored.", "Fiş geri getirildi.", "Chek qaytarildi.");
    }

    /// <summary>2026-11-29 (жалоба «товар долго лежит в корзине — в редких случаях трудно удалить»): команда удаления одна на все строки и занята, пока открыто окно причины/кода доступа
    /// или не закончилось прошлое удаление; нажатие «удалить» в это время молча пропадало. Теперь кассир видит подсказку, а в журнале остаётся строка [CART].</summary>
    internal void NotifyRemoveLineBusy()
    {
        PosLogger.Log("CART: нажатие «удалить из чека» пропущено — команда удаления занята (открыто окно причины/кода доступа или прошлое удаление не закончилось).", "CART");
        CartMessage = Tr.T("Удаление занято: закончите прошлое действие (окно причины или кода доступа) и нажмите «Удалить» ещё раз.",
            "Өчүрүү бош эмес: мурунку аракетти (себеп же кирүү коду терезеси) бүтүрүп, «Өчүрүү» баскычын кайра басыңыз.",
            "Removal is busy: finish the previous action (reason or access code window) and press “Delete” again.",
            "Silme meşgul: önceki işlemi (neden veya erişim kodu penceresi) bitirin ve «Sil» düğmesine yeniden basın.",
            "O'chirish band: oldingi amalni (sabab yoki kirish kodi oynasi) tugating va «O'chirish» tugmasini yana bosing.");
    }

    private async Task RemoveLineAsync(CartLineItemVm? line)
    {
        if (line is null || string.IsNullOrWhiteSpace(line.ItemId))
            return;
        if (!DemandPermission(PosPermissions.DeleteCartItem))
            return;

        // 2026-10-17, этап 4 («Контроль удалений», макет MCancelled): при включённой настройке и строке от порога —
        // окно «Убрать из чека?» с причиной; «Оставить» (Esc) — строка остаётся. По умолчанию выключено.
        CartRemovalReasonAnswer? reason = null;
        if (NeedsRemovalReason(line))
        {
            var request = new CartRemovalReasonRequest(line.Title, line.Quantity, line.Unit, line.LineTotal,
                CanRemoveOne: !line.IsWeight && line.Quantity > 1 + 1e-6 && FractionalRule(line) == null); // 2026-10-26 (ХМ2): «Только 1» не для метров
            reason = await AskRemovalReason!(request).ConfigureAwait(true);
            if (reason is null || !IsLineInCart(line))
                return;
        }

        if (!await DemandEmployeeAccessCodeAsync(
                NurMarketKassa.Services.EmployeeAccessGate.CartDelete,
                Tr.T("Удаление товара", "Товарды өчүрүү", "Removing an item", "Ürün silme", "Mahsulotni o'chirish"),
                Tr.T($"Введите свой код доступа, чтобы удалить «{line.Title}» из чека.",
                    $"«{line.Title}» товарын чектен өчүрүү үчүн жеке кодуңузду киргизиңиз.",
                    $"Enter your access code to remove \"{line.Title}\" from the receipt.",
                    $"«{line.Title}» ürününü fişten silmek için erişim kodunuzu girin.",
                    $"«{line.Title}» mahsulotini chekdan o'chirish uchun kirish kodingizni kiriting."))
                .ConfigureAwait(true)) // 2026-11-29: было false — на Android (асинхронное окно кода) продолжение уходило в пул, а SyncLinesAndTotals меняет Lines экрана; true возвращает на UI-поток
            return;

        // 2026-12-05: кто подтвердил — окно PIN бейджем старшего (если так) и окно кода.
        var confirmedBy = CartRemovalLogStore.JoinConfirmations(reason?.SeniorConfirmedBy, _lastAccessCodeOwner);

        // 2026-10-17, этап 4: снимок строки до удаления — для журнала «Удалено из чека».
        var removed = CurrentCartItems().FirstOrDefault(item => string.Equals(item.Id, line.ItemId, StringComparison.Ordinal));
        if (reason is { OnlyOne: true } && removed is { MustWeigh: false, Quantity: > 1 })
        {
            // «Только 1 шт» — то же, что «−» у строки (DecreaseQuantity): количество на одну меньше.
            // 2026-10-17, ревью этапа 4: в журнал — на сколько реально уменьшилась сумма строки (при скидке строки
            // суммой это не средняя цена со скидкой).
            var totalBefore = (double)removed.LineTotal;
            _cart.UpdateQuantity(line.ItemId, Math.Round(removed.Quantity - 1, 0));
            var after = CurrentCartItems().FirstOrDefault(item => string.Equals(item.Id, line.ItemId, StringComparison.Ordinal));
            double? oneTotal = after is null ? null : Math.Round(totalBefore - (double)after.LineTotal, 2);
            LogCartRemovals(new[] { removed }, CartRemovalLogStore.KindOne, reason, confirmedBy, onlyOne: true,
                oneLineTotal: oneTotal);
            RefreshChangedLine(line);
            return;
        }

        _cart.RemoveItem(line.ItemId);
        if (removed is not null)
            LogCartRemovals(new[] { removed }, CartRemovalLogStore.KindLine, reason, confirmedBy);
        SyncLinesAndTotals();
        RaiseCartCommands();
    }

    /// <summary>2026-10-17, этап 4: спрашивать ли причину удаления этой строки. Понятия «пречек» (печать чека до
    /// оплаты) в кассе нет, поэтому условие — только сумма строки от порога.</summary>
    private bool NeedsRemovalReason(CartLineItemVm line)
    {
        var prefs = UserPreferences.Instance;
        return AskRemovalReason != null
               && NurMarketKassa.Services.OperationsGate.AskCartRemovalReason // 2026-12-11: раздел «Операции» платный
               && line.LineTotal + 0.005 >= Math.Max(0, prefs.CartRemovalReasonThreshold);
    }

    /// <summary>2026-10-17, этап 4: строки текущего чека (снимок) — пустой список, если корзины нет.</summary>
    private IReadOnlyList<CartItem> CurrentCartItems()
    {
        try
        {
            return _cart.HasCart ? _cart.Items.ToList() : Array.Empty<CartItem>();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Журнал удалений: строки чека не прочитаны: {ex.Message}", "WARNING");
            return Array.Empty<CartItem>();
        }
    }

    /// <summary>2026-10-17, этап 4 («Контроль удалений»): убранные из текущего чека строки — в журнал
    /// «Удалено из чека» (CartRemovalLogStore, запись в фоне). Ошибка здесь удаление не отменяет.</summary>
    private void LogCartRemovals(IReadOnlyList<CartItem> items, string kind, CartRemovalReasonAnswer? reason = null,
        string? confirmedBy = null, bool onlyOne = false, string? shiftId = null, double? oneLineTotal = null)
    {
        try
        {
            if (items.Count == 0 || TrainingMode.IsActive) // 2026-11-13 (Н-1): учебный режим — в журнал удалений и «Подозрительные операции» ничего не пишем
                return;
            var at = DateTimeOffset.Now;
            var batchId = items.Count > 1 ? Guid.NewGuid().ToString("N") : null;
            var receipt = GetActiveSession()?.BaseName;
            var records = items.Select(item =>
            {
                var quantity = onlyOne ? 1 : item.Quantity;
                var lineTotal = onlyOne && oneLineTotal is { } one && one >= 0
                    ? one
                    : onlyOne && item.Quantity > 0
                    ? Math.Round((double)item.LineTotal / item.Quantity, 2)
                    : (double)item.LineTotal;
                return new CartRemovalRecord
                {
                    At = at,
                    Kind = kind,
                    BatchId = batchId,
                    ShiftId = shiftId ?? PosApp.ActiveShiftId,
                    CashboxId = PosApp.PosCashboxId,
                    CompanyId = CompanyInfoService.LastCompany?.Id,
                    // 2026-10-23 (аудит, круг 8, В-1): «??» не ловит пустую строку — берём первое непустое.
                    Cashier = !string.IsNullOrWhiteSpace(PosApp.CurrentUserDisplayName) ? PosApp.CurrentUserDisplayName!
                        : !string.IsNullOrWhiteSpace(PosApp.CurrentUserId) ? PosApp.CurrentUserId! : "",
                    CartId = _cart.CartId,
                    Receipt = receipt,
                    ProductId = item.ProductId,
                    Title = item.Name,
                    Quantity = quantity,
                    Unit = Lines.FirstOrDefault(l => string.Equals(l.ItemId, item.Id, StringComparison.Ordinal))?.Unit,
                    UnitPrice = (double)item.UnitPrice,
                    LineTotal = lineTotal,
                    Reason = reason?.Reason,
                    Note = string.IsNullOrWhiteSpace(reason?.Note) ? null : reason!.Note!.Trim(),
                    ConfirmedBy = confirmedBy,
                };
            }).ToList();
            CartRemovalLogStore.Append(records);
            FraudMonitor.OnRemovals(records); // 2026-11-05 (волна 2-Б, функция 2): крупные удаления и «много за смену» — в «Подозрительные операции»
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Журнал удалений: запись не поставлена: {ex.Message}", "WARNING");
        }
    }

    private static bool CanChangeLineQuantity(CartLineItemVm? line) =>
        line != null && !string.IsNullOrEmpty(line.ItemId);

    private static bool CanDecreaseLineQuantity(CartLineItemVm? line) =>
        CanChangeLineQuantity(line) && line!.Quantity > (line.IsWeight ? 0.1 : 1) + 1e-6;

    /// <summary>2026-10-27 (аудит кассы, Н-10): знаков после запятой при шаге «+»/«−». Строка с дробным количеством (0,5) не весовая по
    /// признаку товара — раньше «+» округлял её до целого (0,5 → 2). Теперь дробь сохраняется: 0,5 → 1,5.</summary>
    private static int StepDecimals(CartLineItemVm line) =>
        line.IsWeight || Math.Abs(line.Quantity - Math.Round(line.Quantity)) > 1e-6 ? 3 : 0;

    private void IncreaseQuantity(CartLineItemVm? line)
    {
        if (!CanChangeLineQuantity(line))
            return;

        if (!string.IsNullOrWhiteSpace(line!.ProductId) && _stockLimitLookup != null)
            line.MaxStockQuantity = _stockLimitLookup(line.ProductId, line.SalePackageId);

        var rule = FractionalRule(line); // 2026-10-26 (ХМ2): метры/м²/литры — шаг единицы, не 1
        var step = line.IsWeight ? 0.1 : rule != null ? (double)rule.Step : 1;
        var next = rule != null ? QuantityRules.Normalize(line.Quantity + step, rule) : Math.Round(line.Quantity + step, StepDecimals(line));
        if (line.MaxStockQuantity is { } limit && next > limit + 1e-6)
        {
            // Не тупик: предлагаем пополнить склад — ровно так же, как при добавлении товара
            // из каталога. Фоновая задача, потому что команда кнопки «+» синхронная.
            _ = OfferReplenishThenSetQuantityAsync(line, next, limit);
            return;
        }

        _cart.UpdateQuantity(line.ItemId, next);
        RefreshChangedLine(line);
    }

    /// <summary>Упёрлись в остаток при изменении количества ПРЯМО В ЧЕКЕ. До 2026-09-22 здесь
    /// показывалось тупиковое «Достигнут лимит остатка» с единственной кнопкой «Закрыть», хотя
    /// пополнение склада в кассе есть и на пути «добавить из каталога» предлагается всегда.
    /// Теперь спрашиваем и, если кассир согласился и акт пополнения реально прошёл, ставим
    /// запрошенное количество.</summary>
    private async Task OfferReplenishThenSetQuantityAsync(CartLineItemVm line, double desired, double limit)
    {
        // 2026-10-04, ТЗ 1.17.48 P0-1: окно вопроса забирало фокус у поля количества, LostFocus применял то же
        // число ещё раз и открывал второе окно, третье… — «Нет» и Esc будто не работали, выйти можно было только
        // «Да» (менял склад). Теперь один вопрос на строку за раз. P0-5: строки уже нет в чеке (чек оплачен,
        // строка удалена) или идёт оплата — не спрашиваем, поле возвращаем к количеству строки.
        if (_paymentInProgress || !IsLineInCart(line) || !_stockOffersOpen.TryAdd(line.ItemId, 0))
        {
            if (!_stockOffersOpen.ContainsKey(line.ItemId))
                ResetQuantityInput(line);
            return;
        }

        try
        {
            await OfferReplenishThenSetQuantityCoreAsync(line, desired, limit).ConfigureAwait(false);
        }
        finally
        {
            _stockOffersOpen.TryRemove(line.ItemId, out _);
        }
    }

    /// <summary>2026-10-04, ТЗ 1.17.48 P0-1/P0-5: вопрос «пополнить склад?» по строке уже открыт (ключ — id строки).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _stockOffersOpen = new(StringComparer.Ordinal);

    /// <summary>2026-10-04, ТЗ P0-5: идёт оплата — поздние правки количества старых строк не спрашивают про склад.</summary>
    private volatile bool _paymentInProgress;

    private bool IsLineInCart(CartLineItemVm line) =>
        !string.IsNullOrEmpty(line.ItemId)
        && _cart.Items.Any(item => string.Equals(item.Id, line.ItemId, StringComparison.Ordinal));

    /// <summary>Поле количества — обратно к фактическому количеству строки (отказ, ошибка пополнения).</summary>
    private static void ResetQuantityInput(CartLineItemVm line) => line.QuantityInput = line.QuantityDisplay;

    private async Task OfferReplenishThenSetQuantityCoreAsync(CartLineItemVm line, double desired, double limit)
    {
        var formattedLimit = limit.ToString(line.IsWeight ? "0.###" : "0", CultureInfo.InvariantCulture);
        CartMessage = Tr.T($"Достигнут лимит остатка: {formattedLimit} {line.Unit}.", $"Калдык чегине жетти: {formattedLimit} {line.Unit}.",
            $"Stock limit reached: {formattedLimit} {line.Unit}.", $"Stok sınırına ulaşıldı: {formattedLimit} {line.Unit}.",
            $"Qoldiq chegarasiga yetildi: {formattedLimit} {line.Unit}.");

        if (_replenishStock == null || TrainingMode.IsActive || string.IsNullOrWhiteSpace(line.ProductId)) // 2026-11-13 (Н-1): учебный режим склад не пополняет
        {
            ResetQuantityInput(line);
            _prompts.ShowWarning(CartMessage);
            return;
        }

        var confirmed = await _prompts.ConfirmAsync(Tr.T(
            $"На складе только {formattedLimit} {line.Unit}. Продолжить и пополнить склад?",
            $"Кампада болгону {formattedLimit} {line.Unit} бар. Улантып, кампаны толуктайсызбы?",
            $"Only {formattedLimit} {line.Unit} in stock. Continue and restock?",
            $"Stokta yalnızca {formattedLimit} {line.Unit} var. Devam edip depoya stok eklemek ister misiniz?",
            $"Omborda faqat {formattedLimit} {line.Unit} bor. Davom etib, omborni to'ldirasizmi?"),
            // 2026-10-22 (модалки, пакет 1): глагол вместо «Продолжить»; «Отмена» (Esc) — как прежнее «Нет».
            Tr.T("Пополнить склад", "Кампаны толуктоо", "Restock", "Stok ekle", "Omborni to'ldirish"))
            .ConfigureAwait(false);
        // 2026-10-04, ТЗ P0-1/P0-5: «Нет» (Esc) — поле к количеству строки, склад не трогаем; строки уже нет
        // в чеке (оплатили, пока висел вопрос) — тоже ничего не делаем.
        var stillInCart = false;
        await RunOnUiThreadAsync(() =>
        {
            stillInCart = IsLineInCart(line);
            if (!confirmed || !stillInCart || _paymentInProgress)
                ResetQuantityInput(line);
        }).ConfigureAwait(false);
        if (!confirmed || !stillInCart || _paymentInProgress)
            return;

        if (!await _replenishStock(line.ProductId!, desired, line.IsWeight).ConfigureAwait(false))
        {
            await RunOnUiThreadAsync(() => ResetQuantityInput(line)).ConfigureAwait(false);
            return;
        }

        await RunOnUiThreadAsync(() =>
        {
            // Остаток перечитываем заново: акт пополнения уже прошёл, и прежний лимит устарел.
            if (_stockLimitLookup != null)
                line.MaxStockQuantity = _stockLimitLookup(line.ProductId!, line.SalePackageId);

            var allowed = line.MaxStockQuantity is { } fresh && desired > fresh + 1e-6 ? fresh : desired;
            _cart.UpdateQuantity(line.ItemId, allowed);
            RefreshChangedLine(line);
            CartMessage = string.Empty;
        }).ConfigureAwait(false);
    }

    private void DecreaseQuantity(CartLineItemVm? line)
    {
        if (!CanChangeLineQuantity(line))
            return;

        var rule = FractionalRule(line!); // 2026-10-26 (ХМ2)
        var minimum = line!.IsWeight ? 0.1 : rule != null ? (double)rule.Min : 1;
        if (line.Quantity <= minimum + 1e-6)
        {
            CartMessage = rule != null
                ? QuantityRules.MinimumMessage(rule, line.Unit)
                : line.IsWeight
                ? Tr.T("Минимальный вес — 0,1 кг.", "Минималдуу салмак — 0,1 кг.", "Minimum weight is 0.1 kg.", "Minimum ağırlık 0,1 kg'dır.", "Minimal og'irlik — 0,1 kg.")
                : Tr.T("Меньше 1 нельзя.", "1ден аз болушу мүмкүн эмес.", "Cannot be less than 1.", "1'den az olamaz.", "1 dan kam bo'lishi mumkin emas.");
            return;
        }

        var step = line.IsWeight ? 0.1 : rule != null ? (double)rule.Step : 1;
        var next = rule != null ? QuantityRules.Normalize(line.Quantity - step, rule) : Math.Round(line.Quantity - step, StepDecimals(line));
        if (next < minimum)
            next = minimum;

        _cart.UpdateQuantity(line.ItemId, next);
        RefreshChangedLine(line);
    }

    private void SetLineQuantity(CartLineItemVm? line)
    {
        if (!CanChangeLineQuantity(line))
            return;
        // 2026-10-04, ТЗ P0-5: поле старой строки теряет фокус уже после оплаты — строки в чеке нет, применять нечего.
        if (!IsLineInCart(line!))
            return;

        var rule = FractionalRule(line!); // 2026-10-26 (ХМ2)
        var minimum = line!.IsWeight ? 0.1 : rule != null ? (double)rule.Min : 1;
        // 2026-10-27 (приёмка 1.17.63, Д-8): разбор без «1e3»/тысяч (NumberStyles.Any принимал «1e3» как 1000 шт).
        if (!double.TryParse(line.QuantityInput.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var typed)
            || typed <= 0)
        {
            // Не удалось разобрать ввод — возвращаем поле к актуальному количеству.
            line.QuantityInput = line.QuantityDisplay;
            return;
        }

        // 2026-11-01 (аудит 10 из 10, К-07, живая проверка Д-3): штрихкод, попавший в поле количества строки («20001»), не должен стать количеством.
        if (typed > MaxLineQuantity)
        {
            line.QuantityInput = line.QuantityDisplay;
            ShowQuantityWarning(QuantityTooLargeMessage());
            return;
        }

        // 2026-10-27 (приёмка 1.17.63, Д-8): «1,5» у штучного товара молча округлялось (до 2 шт.) и, упираясь в остаток, открывало сразу два
        // модальных окна. Теперь — одно понятное сообщение в чеке (без окна), поле возвращается к прежнему количеству.
        if (!line.IsWeight && rule == null && Math.Abs(typed - Math.Round(typed)) > 1e-9 && Math.Abs(line.Quantity - Math.Round(line.Quantity)) < 1e-6)
        {
            line.QuantityInput = line.QuantityDisplay;
            CartMessage = Tr.T("У штучного товара количество целое: 1, 2, 3… Дробное — только у весовых.",
                "Даана товардын саны бүтүн: 1, 2, 3… Бөлчөк сан — салмак менен сатылуучуларда гана.",
                "Whole pieces only: 1, 2, 3… Fractions are for weighed items.",
                "Adetli üründe miktar tam sayı olmalı: 1, 2, 3… Kesirli miktar yalnızca tartılan ürünlerde.",
                "Donalab sotiladigan mahsulotda miqdor butun: 1, 2, 3… Kasr faqat tarozida o'lchanadiganlarda.");
            return;
        }

        if (!string.IsNullOrWhiteSpace(line.ProductId) && _stockLimitLookup != null)
            line.MaxStockQuantity = _stockLimitLookup(line.ProductId, line.SalePackageId);

        var next = rule != null ? QuantityRules.Normalize(typed, rule) : Math.Round(typed, line.IsWeight ? 3 : 0);
        if (rule != null && typed < minimum - 1e-6)
            CartMessage = QuantityRules.MinimumMessage(rule, line.Unit);
        if (next < minimum)
            next = minimum;

        if (line.MaxStockQuantity is { } limit && next > limit + 1e-6)
        {
            // Как и у кнопки «+»: сначала предлагаем пополнить склад, и только если кассир
            // отказался — обрезаем количество до остатка.
            _ = OfferReplenishThenSetQuantityAsync(line, next, limit);
            return;
        }

        _cart.UpdateQuantity(line.ItemId, next);
        RefreshChangedLine(line);
    }

    private void RefreshChangedLine(CartLineItemVm line)
    {
        var updated = _cart.Items.FirstOrDefault(item =>
            string.Equals(item.Id, line.ItemId, StringComparison.Ordinal));
        if (updated is null)
        {
            SyncLinesFromCart();
            return;
        }

        // Keep the same row and RepeatButton alive while the pointer is held.
        // Recreating Lines here stops Avalonia's repeat sequence after one tick.
        line.Quantity = updated.Quantity;
        line.LineTotal = (double)updated.LineTotal;
        line.DiscountAmount = (double)updated.LineDiscount;
        line.DiscountPercent = updated.DiscountPercent is { } percent ? (double)percent : null;
        line.FixedDiscountAmount = updated.FixedDiscountAmount is { } fixedAmount ? (double)fixedAmount : null;
        UpdateCartTotals();
        RaiseCartCommands();
    }

    private void WeighLine(CartLineItemVm? line)
    {
        if (line is null || !line.IsWeight || string.IsNullOrWhiteSpace(line.ItemId))
            return;
        if (!DemandPermission(PosPermissions.ViewScales))
            return;

        if (_reweighCartLine != null)
            _ = _reweighCartLine(line);
    }

    private async Task ApplyLineDiscountAsync(CartLineItemVm? line)
    {
        if (line is null || string.IsNullOrWhiteSpace(line.ItemId) || _applyLineDiscount == null)
            return;
        if (!DemandPermission(PosPermissions.ApplyDiscount))
            return;

        // 2026-09-28, проверено на сервере (продажи 1143, 1144): у товара с акцией NurCRM сервер
        // сам назначает скидку строки по акции, а скидку кассира на эту строку не принимает —
        // касса показала бы одну сумму, а продажа прошла бы на другую. Предлагаем скидку на чек.
        if (ReceiptSnapshotCartEditor.LineHasPromotion(_cart, line.ItemId))
        {
            _prompts.ShowWarning(Tr.T(
                $"На «{line.Title}» действует акция NurCRM — скидку этой строки назначает сервер по акции, свою скидку на неё поставить нельзя. Используйте скидку на весь чек.",
                $"«{line.Title}» товарына NurCRM акциясы колдонулат — бул саптын арзандатуусун сервер акция боюнча коёт, өз арзандатууңузду коюуга болбойт. Бүт чекке арзандатууну колдонуңуз.",
                $"A NurCRM promotion applies to “{line.Title}” — the server sets this line's discount from the promotion, so you can't add your own. Use a discount on the whole receipt.",
                $"«{line.Title}» için NurCRM kampanyası geçerli — bu satırın indirimini sunucu kampanyaya göre belirler, kendi indiriminizi ekleyemezsiniz. Tüm fişe indirim uygulayın.",
                $"«{line.Title}» uchun NurCRM aksiyasi amal qiladi — bu qator chegirmasini server aksiya bo'yicha belgilaydi, o'z chegirmangizni qo'yib bo'lmaydi. Butun chekka chegirma qo'llang."));
            return;
        }

        if (!await DemandCashierPasswordAsync(
                Tr.T("Изменение позиции", "Позицияны өзгөртүү", "Editing line item", "Kalem düzenleme", "Pozitsiyani o'zgartirish"),
                Tr.T($"Введите пароль кассы, чтобы изменить «{line.Title}» в чеке.",
                    $"«{line.Title}» товарын чекте өзгөртүү үчүн касса сырсөзүн киргизиңиз.", $"Enter the till password to change “{line.Title}” in the receipt.", $"«{line.Title}» ürününü fişte değiştirmek için kasa şifresini girin.", $"Chekdagi «{line.Title}» pozitsiyasini o'zgartirish uchun kassa parolini kiriting."))
                .ConfigureAwait(false))
            return;

        _ = _applyLineDiscount(line);
    }

    /// <summary>2026-11-01 (контрольный аудит, К2-06): оптовая цена строки/чека меняет цену продажи — нужно право «Изменение цены в кассе» (PosPermissions.EditPrice).
    /// Владелец/админ — всегда; если сервер не прислал поле — не блокируем (см. PermissionService.IsPriceEditAllowed). Отказ — понятное сообщение на 5 языках.</summary>
    private bool DemandPriceRight()
    {
        if (_permissions is null || _permissions.HasPermission(PosPermissions.EditPrice))
            return true;
        PosLogger.Log($"Permission denied: {PosPermissions.EditPrice} (оптовая цена)", "WARNING");
        _prompts.ShowWarning(Tr.T("Оптовая цена доступна сотруднику с правом «Изменение цены в кассе». Попросите владельца включить его в программе владельца: Управление → Сотрудники.", // 2026-11-13: сотрудники теперь в программе владельца
            "Дүң баа «Кассада баасын өзгөртүү» укугу бар кызматкерге жеткиликтүү. Ээсинен аны ээсинин программасында күйгүзүүнү сураңыз: Башкаруу → Кызматкерлер.",
            "The wholesale price is available to staff with the “Price change at checkout” permission. Ask the owner to enable it in the owner's program: Management → Employees.",
            "Toptan fiyat «Kasada fiyat değiştirme» yetkisi olan çalışanlara açıktır. Sahibinden sahibin programında açmasını isteyin: Yönetim → Personel.",
            "Ulgurji narx «Kassada narxni o'zgartirish» huquqiga ega xodimga ochiq. Egasidan uni egasining dasturida yoqishni so'rang: Boshqaruv → Xodimlar."));
        return false;
    }

    private bool DemandPermission(string permission)
    {
        if (_permissions is null || _permissions.HasPermission(permission))
            return true;
        PosLogger.Log($"Permission denied: {permission}", "WARNING");
        // 2026-11-13 (живая проверка доступов, замечание 5): отказ называет право (скидка, удаление из чека и т. д.), а не общее «Недостаточно прав».
        _prompts.ShowWarning(NurMarketKassa.Services.PermissionService.DeniedMessage(_permissions, permission));
        return false;
    }

    /// <summary>Второй фактор для удаления/изменения позиций чека — пароль кассы
    /// (Company.cashier_password) сверх обычной проверки прав. Если пароль не настроен
    /// на бэкенде (пусто/null), проверка отключена — не ломает существующие компании.</summary>
    private async Task<bool> DemandCashierPasswordAsync(string title, string message)
    {
        var password = CompanyInfoService.LastCompany?.CashierPassword;
        if (string.IsNullOrEmpty(password))
            return true;

        return await _prompts.ConfirmWithPasswordAsync(title, message, password).ConfigureAwait(false);
    }

    /// <summary>2026-09-08: личный код доступа сотрудника (EmployeeAccessGate) для действия
    /// action — не активен для владельца/админа (есть ViewSettings) и не активен вовсе, пока
    /// владелец не впишет хотя бы один код в Настройки → Сотрудники.</summary>
    private async Task<bool> DemandEmployeeAccessCodeAsync(string action, string title, string message)
    {
        // 2026-10-17, этап 4: чей код подошёл — для журнала «Удалено из чека» (null — код не спрашивали).
        _lastAccessCodeOwner = null;
        if (!NurMarketKassa.Services.EmployeeAccessGate.IsActiveFor(action, _permissions))
            return true;

        Func<string, bool> validator = entered =>
        {
            // 2026-10-18, ревью: проверка и «чей код» — один расчёт PBKDF2.
            if (!NurMarketKassa.Services.EmployeeAccessGate.TryValidate(action, entered, out var matchedBy))
                return false;
            _lastAccessCodeOwner = matchedBy;
            return true;
        };

        // 2026-12-05 (просьба владельца): удаление из чека можно подтвердить и сканом бейджа администратора или владельца (настройка, по умолчанию выключена).
        if (action != NurMarketKassa.Services.EmployeeAccessGate.CartDelete || !NurMarketKassa.Services.OperationsGate.RemovalBadgeApproval)
            return await _prompts.ConfirmWithCodeAsync(title, message, validator).ConfigureAwait(false);

        var answer = await _prompts.ConfirmRemovalWithCodeAsync(title, message, validator).ConfigureAwait(false);
        if (answer.BadgeApprover is { } senior)
            _lastAccessCodeOwner = CartRemovalLogStore.BadgeConfirmation(senior);
        return answer.Granted;
    }

    /// <summary>2026-10-17, этап 4: последний подошедший код доступа (имя сотрудника или «код с сайта»).</summary>
    private string? _lastAccessCodeOwner;

    private void IncreaseManualQuantity()
    {
        if (!double.TryParse(ManualQuantity.Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var qty)
            || qty < 1)
            qty = 1;
        // Округляем до 3 знаков (как вес), а не до целого — иначе введённый вручную дробный вес
        // (например "0.750" для весового товара) после клика "+" превращался бы в целое число.
        ManualQuantity = Math.Round(qty + 1, 3).ToString("0.###", CultureInfo.InvariantCulture);
    }

    private void DecreaseManualQuantity()
    {
        if (!double.TryParse(ManualQuantity.Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var qty)
            || qty <= 1)
        {
            ManualQuantity = "1";
            return;
        }

        ManualQuantity = Math.Round(qty - 1, 3).ToString("0.###", CultureInfo.InvariantCulture);
    }

    private void RefreshReceiptTabs()
    {
        if (_suppressTabRebuild)
            return;

        PersistActiveSessionSnapshot();
        RebuildReceiptTabs();
    }

    private void RebuildReceiptTabs()
    {
        // Отложенный чек без товаров (например, после восстановления состояния) — обычная вкладка.
        // Активную вкладку не проверяем: отложенный чек перестаёт быть отложенным, когда его
        // открывают (SelectReceiptTab), а пока кассир переключает вкладки, строки ещё старые.
        var cleared = false;
        foreach (var session in _sessions.Where(s => s.DeferredAt != null && s.Id != _activeSessionId))
        {
            if (GetSessionSummary(session).Lines == 0)
            {
                session.DeferredAt = null;
                cleared = true;
            }
        }
        if (cleared)
            RenameReceiptSessions();

        // 2026-11-21 (жалоба «зависание при переключении вкладок»): набор вкладок тот же (только сумма/активность) — меняем подписи у уже созданных
        // плиток, а не очищаем список и не создаём заново: раньше каждое добавление товара пересоздавало все плитки вкладок во всех раскладках.
        var sameSet = ReceiptTabs.Count == _sessions.Count;
        for (var i = 0; sameSet && i < _sessions.Count; i++)
            sameSet = ReceiptTabs[i].Id == _sessions[i].Id;
        if (sameSet)
        {
            for (var i = 0; i < _sessions.Count; i++)
            {
                var session = _sessions[i];
                var isActive = session.Id == _activeSessionId;
                var (lines, total) = isActive ? (LineCount, Total) : GetSessionSummary(session);
                var tab = ReceiptTabs[i];
                tab.Title = FormatTabTitle(session.BaseName, lines, total);
                tab.IsActive = isActive;
            }
            (SelectReceiptTabCommand as RelayCommand<ReceiptTabVm>)?.RaiseCanExecuteChanged();
            return;
        }

        ReceiptTabs.Clear();
        foreach (var session in _sessions)
        {
            var isActive = session.Id == _activeSessionId;
            var (lines, total) = isActive
                ? (LineCount, Total)
                : GetSessionSummary(session);
            ReceiptTabs.Add(new ReceiptTabVm(
                session.Id,
                FormatTabTitle(session.BaseName, lines, total),
                isActive,
                SelectReceiptTabCommand));
        }

        (SelectReceiptTabCommand as RelayCommand<ReceiptTabVm>)?.RaiseCanExecuteChanged();
    }

    private void EnsurePrimarySession(bool resetCart = false)
    {
        if (_sessions.Count == 0)
        {
            var primary = new OpenReceiptSession
            {
                Id = Guid.NewGuid().ToString("N"),
                BaseName = Tr.T("Основной чек", "Негизги чек", "Main receipt", "Ana fiş", "Asosiy chek"),
                CartJson = "{}",
            };
            _sessions.Add(primary);
            _activeSessionId = primary.Id;
            ActiveReceiptTitle = primary.BaseName;
        }

        RenameReceiptSessions();

        if (resetCart)
        {
            _cart.ResetForNewReceipt();
            var active = GetActiveSession();
            if (active != null)
                active.CartJson = "{}";
        }
    }

    private OpenReceiptSession? GetActiveSession() =>
        _sessions.FirstOrDefault(s => s.Id == _activeSessionId) ?? _sessions.FirstOrDefault();

    private void PersistActiveSessionSnapshot()
    {
        var active = GetActiveSession();
        if (active is null)
            return;

        active.CartJson = OpenReceiptSnapshot.Capture(_cart).CartJson;
    }

    private void RenameReceiptSessions()
    {
        for (var index = 0; index < _sessions.Count; index++)
            _sessions[index].BaseName = _sessions[index].DeferredAt is { } heldAt
                ? Tr.T($"Отложен {heldAt:HH:mm}", $"Калтырылган {heldAt:HH:mm}", $"Held {heldAt:HH:mm}", $"Bekleyen {heldAt:HH:mm}", $"Kutishda {heldAt:HH:mm}")
                : index == 0
                    ? Tr.T("Основной чек", "Негизги чек", "Main receipt", "Ana fiş", "Asosiy chek")
                    : Tr.T($"Чек {index + 1}", $"Чек {index + 1}", $"Receipt {index + 1}", $"Fiş {index + 1}", $"Chek {index + 1}");

        var active = GetActiveSession();
        if (active != null)
            ActiveReceiptTitle = active.BaseName;
    }

    private void ApplySessionToCart(OpenReceiptSession session)
    {
        ApplyCartJson(session.CartJson);
        // 2026-11-06 (аудит Этапа 2, С-2): прокат этого чека отменили, пока была открыта другая вкладка — строку «Прокат №N» убираем сейчас.
        if (_cancelledRentalLines.Remove(session.Id, out var prefix))
            RemoveRentalLine(prefix);
        EnsureCouponsHydrated();
        StripLostCoupon(session.Id); // 2026-12-10 (аудит 10.12, дыра 2): потерянный после перезапуска купон — скидка снимается из чека
    }

    /// <summary>После успешной оплаты доп. вкладки ("Чек 2", "Чек 3"...) она свою роль
    /// выполнила — оставлять пустую вкладку висеть было неудобно. Возвращаемся на ТУ вкладку,
    /// с которой кассир переключился на оплаченную (а не всегда на "Негизги чек") — если он
    /// оплачивал Чек 2, придя туда с Чек 3, после оплаты должен снова оказаться на Чек 3.
    /// Если такой вкладки уже нет (тоже успели закрыть/оплатить) — откатываемся на первичную.
    /// Публичный: вызывается из MainWindow ПОСЛЕ проверки отложенных чеков
    /// (OpenNextDeferredCartIfAnyAsync) — если у кассира есть отложенный чек, восстановление
    /// отложенного в приоритете.
    ///
    /// Удаляет строго ID сессии, захваченный в PayAsync ДО сетевого запроса оплаты (см.
    /// _paidSessionId/_paidSessionPreviousId), а не "текущую активную сессию" на момент
    /// вызова — за время запроса (может занять больше секунды) кассир вполне мог успеть
    /// переключиться на другую вкладку, и тогда "текущая активная" была бы уже ЧУЖОЙ, ещё
    /// не оплаченной вкладкой с товарами. Если кассир к этому моменту уже смотрит на другую
    /// вкладку — просто убираем оплаченную пустую вкладку из списка, не трогая то, что у
    /// него сейчас открыто.</summary>
    public void ReturnToPrimaryReceiptIfSecondary()
    {
        var paidId = _paidSessionId;
        var previousId = _paidSessionPreviousId;
        _paidSessionId = null;
        _paidSessionPreviousId = null;
        if (string.IsNullOrEmpty(paidId))
            return;

        var index = _sessions.FindIndex(s => s.Id == paidId);
        if (index < 0)
            return;

        var wasStillActive = _activeSessionId == paidId;

        // 2026-09-27, «отложенный чек не удаляется после оплаты»: кнопка «Отложить чек» оставляет
        // отложенный чек вкладкой и открывает новую. Правила после оплаты:
        //  • отложенный чек касса сама не открывает — его покупатель ещё не вернулся;
        //  • две пустые вкладки ни к чему: если рядом есть пустая обычная вкладка, оплаченная
        //    убирается (так и для «Основного чека», который оплатили, вернувшись к отложенному);
        //  • если кроме оплаченной остались только отложенные — оплаченная (уже пустая) остаётся
        //    новым чеком для следующего покупателя.
        var emptyOther = _sessions.FirstOrDefault(s => s.Id != paidId && s.DeferredAt == null && IsEmptySession(s));
        // 2026-12-03 (отзыв клиента: «после другой продажи касса возвращается в отложенный чек, при спешке его продают вместе с новым»):
        // настройка «Отложенный чек остаётся отложенным» — касса сама не переходит ни в один чек с товарами, только в пустой.
        var keepHeld = NurMarketKassa.Services.UserPreferences.Instance.HeldReceiptStaysHeld;
        OpenReceiptSession? target;
        if (index == 0)
        {
            if (emptyOther is null || !wasStillActive)
                return;
            target = emptyOther;
        }
        else
        {
            target = (!string.IsNullOrEmpty(previousId) && previousId != paidId
                ? _sessions.FirstOrDefault(s => s.Id == previousId)
                : null) ?? _sessions[0];
            if (target.DeferredAt != null || (keepHeld && !IsEmptySession(target)))
            {
                target = emptyOther;
                if (target is null && wasStillActive)
                    return;
            }
        }

        _sessions.RemoveAt(index);
        RenameReceiptSessions();
        RebuildReceiptTabs();

        if (!wasStillActive || target is null)
            return;

        _activeSessionId = target.Id;
        ActiveReceiptTitle = target.BaseName;
        ApplySessionToCart(target);
        SyncLinesAndTotals();
        RaiseCartCommands();
    }

    /// <summary>2026-12-03: какой чек из очереди «Отложенные» касса открывает сама после оплаты — самый старый; null — никакой
    /// (очередь пуста или включено «Отложенный чек остаётся отложенным, пока не откроют сами»).</summary>
    public static NurMarketKassa.Services.DeferredCartEntry? NextDeferredAfterSale() =>
        NurMarketKassa.Services.UserPreferences.Instance.HeldReceiptStaysHeld
            ? null
            : NurMarketKassa.Services.DeferredCartsStore.LoadAll().OrderBy(x => x.SavedAt).FirstOrDefault();

    private bool IsEmptySession(OpenReceiptSession session) =>
        session.Id == _activeSessionId ? LineCount == 0 : GetSessionSummary(session).Lines == 0;

    private void ApplyCartJson(string? cartJson)
    {
        if (string.IsNullOrWhiteSpace(cartJson) || cartJson == "{}")
        {
            _cart.ResetForNewReceipt();
            return;
        }

        new OpenReceiptSnapshot { CartJson = cartJson }.ApplyTo(_cart);
        if (!_cart.HasCart)
            _cart.ResetForNewReceipt();
    }

    private bool TryEnsureReceiptSlotAvailable()
    {
        if (_sessions.Count < MaxOpenReceipts)
            return true;

        ShowReceiptLimitReached();
        return false;
    }

    private void ShowReceiptLimitReached()
    {
        var message = Tr.T(
            "Достигнут лимит открытых чеков (максимум 10). Завершите или удалите существующие чеки.",
            "Ачык чектердин саны чегине жетти (эң көбү 10). Учурдагы чектерди аяктаңыз же өчүрүңүз.", "Open receipt limit reached (maximum 10). Complete or delete existing receipts.", "Açık fiş sınırına ulaşıldı (en fazla 10). Mevcut fişleri tamamlayın veya silin.", "Ochiq cheklar chegarasiga yetildi (ko'pi bilan 10 ta). Mavjud cheklarni yakunlang yoki o'chiring.");
        _prompts.ShowWarning(message);
        _ = _dialogService.ShowInfoAsync(message);
    }

    private static string BuildHeldLabel(string prefix) =>
        $"{prefix} #{DeferredCartsStore.Count() + 1} ({DateTime.Now:HH:mm})";

    private void NotifyHeldReceiptsChanged()
    {
        OnPropertyChanged(nameof(HasHeldReceipts));
        OnPropertyChanged(nameof(CanHoldReceipt)); // 2026-12-11
        OnPropertyChanged(nameof(ShowDeferredList));
        (ReturnPreviousReceiptCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    /// <summary>2026-11-21 (жалоба «зависание при переключении вкладок», «оптимизация»): строки и итог неактивной вкладки считались заново — разбор JSON чека — для КАЖДОЙ
    /// вкладки на каждое добавление товара и каждое переключение. Снимок неактивного чека не меняется, пока не записан новый (новая строка CartJson),
    /// поэтому итог запоминается вместе со ссылкой на строку, из которой он посчитан.</summary>
    private static (int Lines, double Total) GetSessionSummary(OpenReceiptSession session)
    {
        var json = session.CartJson;
        if (session.SummaryJson is not null && ReferenceEquals(session.SummaryJson, json))
            return (session.SummaryLines, session.SummaryTotal);
        var summary = GetSessionSummary(json);
        session.SummaryJson = json;
        session.SummaryLines = summary.Lines;
        session.SummaryTotal = summary.Total;
        return summary;
    }

    private static (int Lines, double Total) GetSessionSummary(string cartJson)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(
                string.IsNullOrWhiteSpace(cartJson) ? "{}" : cartJson);
            var root = doc.RootElement;
            var lines = OpenReceiptSnapshot.CountLines(cartJson);
            var total = root.ValueKind == System.Text.Json.JsonValueKind.Object
                ? CartTotalsCalculator.Calculate(root).TotalDue
                : 0;
            return (lines, total);
        }
        catch
        {
            return (0, 0);
        }
    }

    // 2026-10-19, К1 (аудит 19.10, проблема 8: «Основной чек • 6 тов. • 1517....» обрезалось): вкладка — «Основной чек ·
    // 1 517,96» (MoneyText, без «сом» и без числа позиций — оно видно в самом чеке), чтобы сумма была видна целиком во
    // всех раскладках и на 1024. lineCount оставлен в подписи метода — его передают прежние вызовы.
    private static string FormatTabTitle(string baseName, int lineCount, double total) =>
        $"{baseName} · {MoneyText.Amount(total)}";

    private void EnsureCartInitialized()
    {
        if (_cart.HasCart)
            return;

        _cart.ResetForNewReceipt();
    }

    /// <summary>Единица штучной строки чека — из карточки товара. 2026-09-24: раньше всегда
    /// «шт», и кабель, проданный метрами, печатался как «1 шт».</summary>
    private string LineUnit(string? productId, string? barcode)
    {
        var tile = string.IsNullOrWhiteSpace(productId)
            ? null
            : LocalProductRepository.Instance.TryGetTileById(productId);
        if (tile is null && !string.IsNullOrWhiteSpace(barcode))
            tile = _catalogLookup?.Invoke(barcode);

        var unit = tile?.Unit?.Trim();
        // «шт» — служебное значение кассы (см. ProductUnitNormalizer), на экран — на языке интерфейса;
        // единицы с сервера («м», «л», «уп») показываются как есть.
        return string.IsNullOrEmpty(unit) || unit is "кг" or "kg" or "шт"
            ? Tr.T("шт", "даана", "pcs", "adet", "dona")
            : unit;
    }

    /// <summary>2026-10-20, живая проверка (большой чек медленный): строки и итог одним вызовом. Строки больше не
    /// сохраняют снимок, не перестраивают вкладки и не обновляют экран покупателя — сразу за ними это делает
    /// UpdateCartTotals уже с новым итогом (раньше всё делалось дважды, первый раз — со старым итогом).</summary>
    private void SyncLinesAndTotals()
    {
        _totalsFollowLines = true;
        try
        {
            SyncLinesFromCart();
        }
        finally
        {
            _totalsFollowLines = false;
        }
        UpdateCartTotals();
    }

    private bool _totalsFollowLines;

    private void SyncLinesFromCart()
    {
        ApplyBazaarVolumePrices(); // 2026-11-21 («Базар», цена по количеству): цены строк по ступеням — до сборки строк экрана
        _suppressTabRebuild = true;
        try
        {
            // 2026-10-20, живая проверка: строки стирались и создавались заново на каждый скан (при 275 строках —
            // сотни событий списка и пересоздание всех строк на экране, ~1 с до нового итога). Теперь новые строки
            // собираются отдельно, а в Lines меняется только то, что отличается (ObservableListPatch): содержимое
            // то же, что раньше. Лимиты остатка в пакете LookupBatch считаются один раз на товар.
            using var lookups = LookupBatch.Begin();
            var fresh = new List<CartLineItemVm>();
            var itemNumber = 1;
            // 2026-10-03: строки по оптовой цене (is_wholesale в строке чека).
            var wholesaleIds = new HashSet<string>(StringComparer.Ordinal);
            var volumeNotes = BazaarVolumeNotes(); // 2026-11-21 («Базар»): подпись «Опт от N — цена» под строкой
            // 2026-11-27 (акции v2): «Акция «2+1»: −123,00» под строкой — в той же подписи (после «Опт от N», если есть).
            foreach (var (noteId, promoNote) in PromoLineNotes())
                volumeNotes[noteId] = volumeNotes.TryGetValue(noteId, out var vn) && !string.IsNullOrWhiteSpace(vn) ? vn + " · " + promoNote : promoNote;
            var showHaggle = ShowHaggle;
            var manualIds = new HashSet<string>(StringComparer.Ordinal); // 2026-12-03: строки с ценой, введённой кассиром
            if (_cart.HasCart && _cart.Root.ValueKind == JsonValueKind.Object)
                foreach (var it in CartDisplayHelper.EnumerateItems(_cart.Root))
                {
                    if (it.TryGetProperty("is_wholesale", out var w) && w.ValueKind == JsonValueKind.True && CartDisplayHelper.TryItemId(it) is { } wid)
                        wholesaleIds.Add(wid);
                    if (ReceiptSnapshotCartEditor.ManualPriceWas(it) is { } was && CartDisplayHelper.TryItemId(it) is { } mid)
                    {
                        manualIds.Add(mid);
                        var note = ReceiptSnapshotCartEditor.ManualPriceNote(was);
                        volumeNotes[mid] = volumeNotes.TryGetValue(mid, out var other) && !string.IsNullOrWhiteSpace(other) ? note + " · " + other : note;
                    }
                }
            foreach (var item in _cart.Items)
            {
                // Insert at the top: the cashier scans items in sequence and wants the most
                // recently added one visible without scrolling, not buried at the bottom.
                // ItemNumber still follows scan order (#1 = first item), only the row position flips.
                fresh.Insert(0, new CartLineItemVm
                {
                    ItemNumber = Math.Min(itemNumber++, 99999),
                    ItemId = item.Id ?? "",
                    ProductId = item.ProductId ?? "",
                    Barcode = item.Barcode ?? "",
                    Code = string.IsNullOrWhiteSpace(item.Barcode)
                        ? ""
                        : _catalogLookup?.Invoke(item.Barcode)?.Article ?? "",
                    Title = item.Name,
                    Unit = item.MustWeigh ? Tr.T("кг", "кг", "kg", "kg", "kg") : LineUnit(item.ProductId, item.Barcode),
                    UnitPrice = (double)item.UnitPrice,
                    IsWeight = item.MustWeigh,
                    // 2026-10-26 (ХМ2): шаг дробной единицы «Хозтоваров» для кнопки «+» (null — как раньше, 1 или 0.1 кг).
                    FractionalStep = QuantityRules.Active && !item.MustWeigh && string.IsNullOrEmpty(item.SalePackageId)
                        ? (double?)QuantityRules.ForUnit(LineUnit(item.ProductId, item.Barcode))?.Step
                        : null,
                    SalePackageId = item.SalePackageId,
                    MaxStockQuantity = string.IsNullOrWhiteSpace(item.ProductId)
                        ? null
                        : _stockLimitLookup?.Invoke(item.ProductId, item.SalePackageId),
                    Quantity = item.Quantity,
                    LineTotal = (double)item.LineTotal,
                    DiscountAmount = (double)item.LineDiscount,
                    DiscountPercent = item.DiscountPercent is { } percent ? (double)percent : null,
                    FixedDiscountAmount = item.FixedDiscountAmount is { } fixedAmount ? (double)fixedAmount : null,
                    PromoBasePrice = item.PromoBasePrice,
                    IsWholesale = wholesaleIds.Contains(item.Id ?? ""),
                    IsManualPrice = manualIds.Contains(item.Id ?? ""),
                    WholesaleCommand = WholesaleLineCommand,
                    PriceNote = volumeNotes.TryGetValue(item.Id ?? "", out var volumeNote) ? volumeNote : "",
                    ShowHaggle = showHaggle,
                    HaggleCommand = showHaggle ? HaggleLineCommand : null,
                    RemoveCommand = RemoveLineCommand,
                    RemoveBusyNotice = NotifyRemoveLineBusy,
                    IncreaseCommand = IncreaseQuantityCommand,
                    DecreaseCommand = DecreaseQuantityCommand,
                    WeighCommand = WeighLineCommand,
                    VariantId = item.VariantId,
                    ChangeVariantCommand = ChangeVariantLineCommand,
                    DiscountCommand = LineDiscountCommand,
                    SetQuantityCommand = SetQuantityCommand,
                });
            }
            // 2026-12-13 (аудит 13.12, А-7): кассир набрал количество в поле строки, но ещё не нажал Enter — фоновая пересборка чека (акции, цены, скан другого товара)
            // создавала строку с «чистым» полем и затирала набранное; теперь набранный текст переносится на новую строку (если само количество не менялось),
            // а строка, у которой ничего кроме него не изменилось, остаётся прежним объектом.
            CarryTypedQuantity(fresh);
            ObservableListPatch.Apply(Lines, fresh, SameLine);
        }
        finally
        {
            _suppressTabRebuild = false;
        }

        UpdateLossMarks();
        ApplyWholesaleModeToNewLines();
        RaiseCartCommands();
        if (_totalsFollowLines)
            return;
        PersistActiveSessionSnapshot();
        RebuildReceiptTabs();
        PushCustomerDisplay();
    }

    /// <summary>2026-12-13 (аудит 13.12, А-7): недонабранное количество («1» на пути к «12») из старой строки переносится в новую строку той же позиции.
    /// Переносим только если количество самой позиции не поменялось: «+», «−» и ввод через Enter сбрасывают поле к новому количеству, как и раньше.</summary>
    private void CarryTypedQuantity(List<CartLineItemVm> fresh)
    {
        foreach (var old in Lines)
        {
            if (old.ItemId.Length == 0 || string.Equals(old.QuantityInput, old.QuantityDisplay, StringComparison.Ordinal))
                continue;
            var match = fresh.FirstOrDefault(f => string.Equals(f.ItemId, old.ItemId, StringComparison.Ordinal));
            if (match is not null && match.Quantity.Equals(old.Quantity))
                match.QuantityInput = old.QuantityInput;
        }
    }

    /// <summary>2026-10-20: строка чека не изменилась — все данные, из которых она собрана, те же (в списке остаётся
    /// старый объект). Убыток/опт строки пересчитывает UpdateLossMarks после каждой перестройки.</summary>
    private static bool SameLine(CartLineItemVm a, CartLineItemVm b) =>
        a.ItemNumber == b.ItemNumber
        && a.ItemId == b.ItemId
        && a.ProductId == b.ProductId
        && a.Barcode == b.Barcode
        && a.Code == b.Code
        && a.Title == b.Title
        && a.Unit == b.Unit
        && a.UnitPrice.Equals(b.UnitPrice)
        && a.IsWeight == b.IsWeight
        && a.SalePackageId == b.SalePackageId
        && Nullable.Equals(a.MaxStockQuantity, b.MaxStockQuantity)
        && a.Quantity.Equals(b.Quantity)
        && a.LineTotal.Equals(b.LineTotal)
        && a.DiscountAmount.Equals(b.DiscountAmount)
        && Nullable.Equals(a.DiscountPercent, b.DiscountPercent)
        && Nullable.Equals(a.FixedDiscountAmount, b.FixedDiscountAmount)
        && Nullable.Equals(a.PromoBasePrice, b.PromoBasePrice)
        && a.IsWholesale == b.IsWholesale
        && a.IsManualPrice == b.IsManualPrice
        && a.PriceNote == b.PriceNote
        && a.ShowHaggle == b.ShowHaggle
        && a.VariantId == b.VariantId
        && a.QuantityInput == b.QuantityInput;

    private void UpdateCartTotals()
    {
        if (!_cart.HasCart)
        {
            Subtotal = 0;
            Discount = 0;
            OrderDiscountAmount = 0;
            SetRounding(0m, false);
            Total = 0;
            LineCount = 0;
            TotalQuantity = 0;
            PersistActiveSessionSnapshot();
            RebuildReceiptTabs();
            PushCustomerDisplay();
            RefreshPromotionsUi(); // 2026-11-27: пустой чек — подсказки акций убрать
            return;
        }

        SyncOrderDiscountFromCart();
        UpdateLossMarks();
        var totals = CartTotalsCalculator.Calculate(_cart.Root);
        Subtotal = totals.Subtotal;
        Discount = totals.LineDiscounts + totals.OrderDiscount;
        OrderDiscountAmount = totals.OrderDiscount;
        OnPropertyChanged(nameof(OrderDiscountText)); // 2026-12-10: подпись зависит от купона вкладки (смена вкладки, снятие купона)
        SetRounding(totals.RoundingAdjustment, totals.HasWeighedLines);
        Total = totals.TotalDue;
        LineCount = totals.LineCount;
        TotalQuantity = _cart.TotalQuantity;
        PersistActiveSessionSnapshot();
        RebuildReceiptTabs();
        PushCustomerDisplay();
        RefreshPromotionsUi(); // 2026-11-27 (акции v2): подсказки над чеком и сверка итога с сервером (pos/quote/)
    }

    private void SyncOrderDiscountFromCart()
    {
        _orderDiscountPercent = "";
        _orderDiscountSum = "";
        if (!_cart.HasCart || _cart.Root.ValueKind != JsonValueKind.Object)
            return;

        if (_cart.Root.TryGetProperty("order_discount_percent", out var percent)
            && JsonNumericReader.TryToDouble(percent, out var percentValue)
            && percentValue > 0)
        {
            _orderDiscountPercent = percentValue.ToString("0.##", CultureInfo.InvariantCulture);
            return;
        }

        if (_cart.Root.TryGetProperty("order_discount_total", out var total)
            && JsonNumericReader.TryToDouble(total, out var totalValue)
            && totalValue > 0)
        {
            _orderDiscountSum = totalValue.ToString("0.00", CultureInfo.InvariantCulture);
        }
    }

    private void PushCustomerDisplay()
    {
        // 2026-10-26: итог оплаты теперь держится дольше (настройка «Очистить экран через»), а следующий покупатель может начать
        // сканировать раньше — как только в чеке появились товары, итог прошлой оплаты убираем сразу.
        if (_customerDisplayShowsPayment && Lines.Count > 0)
        {
            ForgetPaymentOnCustomerDisplay();
            _customerDisplay.SetPaymentStatus(CustomerDisplayPaymentStatus.Idle);
        }

        _customerDisplay.UpdateCart(new CustomerDisplayCartSnapshot
        {
            Lines = Lines.Select(line => new CustomerDisplayLine
            {
                Title = line.Title,
                Barcode = line.Barcode,
                ImageUrl = CustomerDisplayImageUrl(line.ProductId),
                Quantity = line.Quantity,
                Unit = line.Unit,
                LineTotal = line.LineTotal,
                LineDiscount = Math.Max(0, line.UnitPrice * line.Quantity - line.LineTotal), // 2026-10-27 (Н-1)
            }).ToList(),
            Subtotal = Subtotal,
            // 2026-10-27 (аудит кассы, В-2): пока открыто окно оплаты — скидка и «к оплате» из окна (скидка на чек, бонусы, безнал смешанной).
            Discount = _checkoutDisplayDiscount ?? Discount,
            Total = _checkoutDisplayDue ?? Total,
            CashReceived = _lastCashReceivedForDisplay,
            ChangeDue = _lastChangeDueForDisplay,
            PaidAmount = _lastPaidAmountForDisplay,
        });

        // Отдельный дисплей цены на COM-порту (2026-09-04, не второй монитор) — тот же хук,
        // что обновляет второй монитор покупателя, чтобы оба всегда показывали одну сумму.
        PoleDisplayService.Instance.ShowTotal(_checkoutDisplayDue ?? Total, Lines.Count);
    }

    // 2026-10-27 (аудит кассы, В-2): сумма и скидка из открытого окна оплаты для экрана покупателя / QR / дисплея цены.
    // Живёт от открытия окна до результата оплаты; всё — на UI-потоке. Деньги и запрос оплаты не затрагивает (только показ).
    private CheckoutViewModel? _checkoutDisplayVm;
    private double? _checkoutDisplayDue;
    private double? _checkoutDisplayDiscount;

    private void AttachCheckoutDisplay(CheckoutViewModel vm)
    {
        _checkoutDisplayVm = vm;
        vm.CustomerDisplayAmountChanged += () => _dispatcher.Post(() =>
        {
            if (!ReferenceEquals(_checkoutDisplayVm, vm))
                return;
            _checkoutDisplayDue = vm.CustomerDisplayAmountDue;
            _checkoutDisplayDiscount = vm.CustomerDisplayDiscount;
            PushCustomerDisplay();
        });
    }

    /// <summary>Окно оплаты закончилось (оплата, отмена, ошибка): экран покупателя снова показывает чек. Вызывать на UI-потоке.</summary>
    private void ClearCheckoutDisplay(bool push)
    {
        _checkoutDisplayVm = null;
        if (_checkoutDisplayDue is null && _checkoutDisplayDiscount is null)
            return;
        _checkoutDisplayDue = null;
        _checkoutDisplayDiscount = null;
        if (push)
            PushCustomerDisplay();
    }

    /// <summary>Фото позиции для экрана покупателя (2026-09-28, виды «Карточки» и «Профи» показывают
    /// позиции с фото): локальный файл, если каталог его уже скачал, иначе адрес картинки — экран
    /// сам найдёт её в кэше миниатюр. Ошибка здесь не должна мешать продаже — тогда просто без фото.</summary>
    private static string? CustomerDisplayImageUrl(string? productId)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return null;
        try
        {
            var tile = LocalProductRepository.Instance.TryGetTileById(productId);
            return string.IsNullOrWhiteSpace(tile?.ProductImagePath) ? tile?.ImageUrl : tile!.ProductImagePath;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>2026-11-01 (К-07): предел количества в одной строке чека; больше — почти наверняка штрихкод в поле количества.</summary>
    private const double MaxLineQuantity = 10000;

    /// <summary>2026-11-01 (живая регрессия Р-4): отказ по количеству — жёлтая плашка-предупреждение (зелёный CartMessage читается как успех);
    /// нет главного окна — старый путь через сообщение корзины.</summary>
    private void ShowQuantityWarning(string message)
    {
        if (!MainStatusViewModel.TryShowInfoToast(message, warning: true))
            CartMessage = message;
    }

    private static string QuantityTooLargeMessage() => Tr.T(
        "Количество больше 10 000 — похоже, в поле попал штрихкод. Введите количество вручную.",
        "Саны 10 000ден ашык — талаага штрихкод түшкөн окшойт. Санды кол менен киргизиңиз.",
        "The quantity is over 10,000 — a barcode probably got into the field. Enter the quantity by hand.",
        "Miktar 10.000'den fazla — alana muhtemelen bir barkod girdi. Miktarı elle girin.",
        "Miqdor 10 000 dan ko'p — maydonga shtrix-kod tushgan ko'rinadi. Miqdorni qo'lda kiriting.");

    /// <param name="rule">2026-10-26 (ХМ2): правило дробной единицы «Хозтоваров» (м, м², л) — шаг и минимум вместо целого; null — как раньше.</param>
    private static double ParseQuantity(string? raw, bool mustWeigh, QuantityRule? rule = null)
    {
        if (!double.TryParse(raw?.Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var qty)
            || qty <= 0)
            qty = 1;

        if (!mustWeigh && rule != null)
            return QuantityRules.Normalize(qty, rule);
        return mustWeigh ? Math.Round(qty, 3) : Math.Round(qty, 0, MidpointRounding.AwayFromZero);
    }

    /// <summary>2026-10-26 (ХМ2): правило дробного количества для строки чека; null — весовая, поштучная из упаковки,
    /// не «Хозтовары» или единица целая (всё как раньше).</summary>
    private static QuantityRule? FractionalRule(CartLineItemVm line) =>
        line.IsWeight || !string.IsNullOrEmpty(line.SalePackageId) ? null : QuantityRules.ForUnit(line.Unit);

    private void RaiseCartCommands()
    {
        NotifyLineState();
        (PayCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (DeferCartCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (OpenDeferredCartsCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (ApplyOrderDiscountCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (ReturnPreviousReceiptCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (DeleteReceiptCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (ClearCartCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (IncreaseQuantityCommand as RelayCommand<CartLineItemVm>)?.RaiseCanExecuteChanged();
        (DecreaseQuantityCommand as RelayCommand<CartLineItemVm>)?.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(CanDeleteActiveReceipt));
        OnPropertyChanged(nameof(IsAtReceiptLimit));
        OnPropertyChanged(nameof(HasHeldReceipts));
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task OpenDeferredCartsAsync()
    {
        if (BlockedInTraining())
            return;
        if (_openDeferredCarts is null)
            return;

        await RunOnUiThreadAsync(() => IsMoreActionsVisible = false).ConfigureAwait(false);
        await _openDeferredCarts().ConfigureAwait(true);
        await RunOnUiThreadAsync(() =>
        {
            RefreshFromCart();
            NotifyHeldReceiptsChanged();
            RaiseCartCommands();
        }).ConfigureAwait(false);
    }

    private async Task ApplyOrderDiscountAsync()
    {
        if (_applyOrderDiscount is null)
            return;
        if (!DemandPermission(PosPermissions.ApplyDiscount))
            return;

        await RunOnUiThreadAsync(() => IsMoreActionsVisible = false).ConfigureAwait(false);
        await _applyOrderDiscount().ConfigureAwait(true);
    }

    private async Task AddCustomItemAsync()
    {
        if (_addCustomItem is null)
            return;

        await RunOnUiThreadAsync(() => IsMoreActionsVisible = false).ConfigureAwait(false);
        await _addCustomItem().ConfigureAwait(true);
    }

    /// <summary>Строка «Доп. услуга» в чеке (2026-09-07, как на сайте): без товара, по названию и
    /// сумме. isExpense («Расход») кладёт строку с отрицательной ценой — она вычитается из чека;
    /// «Доход» (доставка, услуга) прибавляется. На сервер строка уходит при оплате
    /// (StagingCartService → PosAddCustomItemAsync).</summary>
    public bool AddCustomItem(string name, double price, double quantity, bool isExpense)
    {
        var title = (name ?? "").Trim();
        if (title.Length == 0 || !double.IsFinite(price) || price <= 0 || !double.IsFinite(quantity) || quantity <= 0)
            return false;

        try
        {
            EnsureCartInitialized();
            var before = SnapshotQuantities();
            _cart.AddCustomItem(title, isExpense ? -price : price, quantity);
            SyncLinesAndTotals();
            // 2026-12-04 (живая проверка «Простой кассы»): добавленная строка объявляется, как у товара, — иначе выделенной оставалась старая и «+», «−», «Удалить» действовали на неё.
            AfterProductAdded(before);
            CartMessage = isExpense
                ? Tr.T("Расход добавлен в чек.", "Чыгаша чекке кошулду.", "Expense added to the receipt.", "Gider fişe eklendi.", "Xarajat chekka qo'shildi.")
                : Tr.T("Услуга добавлена в чек.", "Кызмат чекке кошулду.", "Service added to the receipt.", "Hizmet fişe eklendi.", "Xizmat chekka qo'shildi.");
            return true;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CART custom item failed: {ex}", "CART");
            _prompts.ShowError(Tr.T("Не удалось добавить услугу в чек.", "Кызматты чекке кошуу мүмкүн болгон жок.", "Could not add the service to the receipt.", "Hizmet fişe eklenemedi.", "Xizmatni chekka qo'shib bo'lmadi."));
            return false;
        }
    }

    private Task RunOnUiThreadAsync(Action action) =>
        _dispatcher.InvokeAsync(action);

    // ── Умная допродажа (2026-10-01) ─────────────────────────────────────────────────────────
    // Одна подсказка над итогом чека: товар, который часто покупают вместе с товарами чека
    // (UpsellService, считает по истории чеков на этой кассе). «Добавить» идёт тем же путём, что
    // нажатие на товар в каталоге (размер/цвет, пачка/штука, весы, остаток). «Пропустить» — этот
    // товар в этом чеке больше не предлагается. Показы и ответы пишутся в UpsellEvents.

    private UpsellSuggestion? _upsell;
    private int _upsellVersion;
    private string _upsellCartKey = Guid.NewGuid().ToString("N");
    private readonly HashSet<string> _upsellSkipped = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _upsellShown = new(StringComparer.OrdinalIgnoreCase);

    public ICommand AcceptUpsellCommand { get; private set; } = null!;
    public ICommand SkipUpsellCommand { get; private set; } = null!;

    public bool HasUpsell => _upsell != null;

    /// <summary>2026-10-02, владелец: «прокат — в кассе тоже внутри добавь». Кнопка «Прокат» в меню
    /// «Ещё» у чека — в сферах «Одежда» и «Услуги».</summary>
    // 2026-10-20: прокат во всех сферах (было «Одежда»/«Услуги»); скрыт в «Показывать разделы» — пункта нет.
    public bool ShowRental => MarketSpheres.HasRentals && !SectionVisibility.IsHidden("kassa.rental");

    /// <summary>2026-10-02: «Оформить как прокат» из окна оплаты — главное окно открывает «Новый прокат» с
    /// вещами чека и клиентом; возвращает созданный прокат и стоимость проката (null — отменили).</summary>
    public Func<IReadOnlyList<RentalItem>, string?, string?, Task<(RentalDto Rental, double Total)?>>? RentalFromCart { get; set; }

    /// <summary>Вещи чека → «Новый прокат»; после оформления товары заменяются строкой
    /// «Прокат №N: вещи, до ДД.ММ, залог …» на стоимость проката и снова открывается оплата. На бумажном
    /// чеке — номер проката и сумма; по этому номеру прокат закрывают при возврате.</summary>
    private async Task ConvertCartToRentalAsync(string? clientId, string? clientName)
    {
        if (RentalFromCart is null)
            return;
        var items = new List<RentalItem>();
        var customs = new List<(string Name, double Price, double Qty)>();
        foreach (var it in CartDisplayHelper.EnumerateItems(_cart.Root))
        {
            var qty = CartDisplayHelper.LineQuantity(it);
            if (CartDisplayHelper.IsCustomLine(it))
            {
                customs.Add((CartDisplayHelper.ItemName(it), CartDisplayHelper.UnitPrice(it), qty));
                continue;
            }
            var productId = CartDisplayHelper.TryProductId(it);
            if (string.IsNullOrWhiteSpace(productId))
                continue;
            string? Field(string name) => it.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var title = CatalogCacheService.Products.FirstOrDefault(p => string.Equals(p.Id, productId, StringComparison.OrdinalIgnoreCase))?.Title
                        ?? CartDisplayHelper.ItemName(it);
            items.Add(new RentalItem(productId, CartDisplayHelper.ServerVariantId(it), title, Field("variant_size") ?? "", Field("variant_color") ?? "", qty));
        }
        if (items.Count == 0)
        {
            CartMessage = Tr.T("В чеке нет товаров для проката.", "Чекте прокат үчүн товар жок.", "No products in the receipt to rent.", "Fişte kiralanacak ürün yok.", "Chekda prokat uchun mahsulot yo'q.");
            return;
        }

        (RentalDto Rental, double Total)? result;
        try
        {
            result = await RentalFromCart(items, clientId, clientName).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Прокат из чека: окно не открылось ({ex.Message}).", "WARNING");
            return;
        }
        if (result is not { } done)
            return;

        var r = done.Rental;
        var deposit = r.IsDocumentDeposit
            ? Tr.T("залог: документ", "күрөө: документ", "deposit: document", "depozito: belge", "garov: hujjat")
            : r.DepositAmount > 0
                ? Tr.T($"залог {r.DepositAmount:0.##} сом", $"күрөө {r.DepositAmount:0.##} сом", $"deposit {r.DepositAmount:0.##} som", $"depozito {r.DepositAmount:0.##} som", $"garov {r.DepositAmount:0.##} so'm")
                : "";
        var line = $"Прокат №{r.Number}: {string.Join(", ", r.Items.Select(i => i.Label))}, до {r.DateTo:dd.MM}" + (deposit.Length > 0 ? ", " + deposit : "");

        // Товары уходят в прокат (склад списывает документ проката), а в чеке остаётся только стоимость проката.
        _cart.Clear();
        foreach (var c in customs)
            AddCustomItem(c.Name, Math.Abs(c.Price), c.Qty, c.Price < 0);
        if (done.Total > 0)
            AddCustomItem(line, done.Total, 1, false);
        SyncLinesAndTotals();
        PosLogger.Log($"Прокат №{r.Number} из чека: {items.Count} вещ., стоимость {done.Total:0.00}.", "RENTAL");
        CartMessage = Tr.T($"Прокат №{r.Number} оформлен. Номер — на чеке, по нему закроете прокат при возврате.",
            $"Прокат №{r.Number} түзүлдү. Номери — чекте, кайтарганда ушул номер боюнча жабасыз.",
            $"Rental #{r.Number} created. The number is on the receipt — use it to close the rental on return.",
            $"Kiralama №{r.Number} oluşturuldu. Numara fişte — iadede bununla kapatın.",
            $"Prokat №{r.Number} rasmiylashtirildi. Raqami chekda — qaytarishda shu raqam bilan yopasiz.");
        // 2026-11-06 (Л4-09): для «Отменить прокат», если оплату отменят. Аудит Этапа 2, С-2: привязка к ЧЕКУ (вкладке), а не ко всей кассе.
        if (!string.IsNullOrEmpty(_activeSessionId))
            _rentalsAwaitingPayment[_activeSessionId] = r;
        if (Lines.Count > 0 && PayCommand.CanExecute(null))
            PayCommand.Execute(null);
    }

    /// <summary>2026-10-02, владелец: «почему прокат не закрывается после оплаты». Оплата — это деньги за
    /// аренду; прокат закрывается при возврате вещи. После оплаты касса говорит это прямо.</summary>
    // 2026-11-06 (аудит Этапа 2, С-2): прокат, оформленный из чека и ещё не оплаченный, — по ИД чека (вкладки). Раньше было одно поле на всю кассу:
    // отмена оплаты ДРУГОГО чека предлагала отменить прокат, а строка «Прокат №N» оставалась в исходной вкладке и её можно было оплатить.
    private readonly Dictionary<string, RentalDto> _rentalsAwaitingPayment = new(StringComparer.Ordinal);
    // Прокат отменён, а чек, где осталась его строка, в тот момент не был активным: строка убирается, когда чек снова откроют.
    private readonly Dictionary<string, string> _cancelledRentalLines = new(StringComparer.Ordinal);

    /// <summary>Забыть привязки проката к чекам, которых больше нет (закрыли вкладку, оплатили и т. п.).</summary>
    private void PruneRentalBindings()
    {
        foreach (var id in _rentalsAwaitingPayment.Keys.Where(id => _sessions.All(s => s.Id != id)).ToList())
            _rentalsAwaitingPayment.Remove(id);
        foreach (var id in _cancelledRentalLines.Keys.Where(id => _sessions.All(s => s.Id != id)).ToList())
            _cancelledRentalLines.Remove(id);
    }

    private void RemoveRentalLine(string prefix)
    {
        foreach (var item in _cart.Items.Where(i => i.Name.StartsWith(prefix, StringComparison.Ordinal) && !string.IsNullOrEmpty(i.Id)).ToList())
            _cart.RemoveItem(item.Id!);
    }

    /// <summary>2026-11-06 (аудит №5, Л4-09): закрывает на сервере прокат (по id), оформленный из чека, но не оплаченный: вещи возвращаются на склад, залог возвращается
    /// (то же, что «Принять возврат» без штрафа). true — прокат закрыт. Задаёт главное окно; пусто — вопрос об отмене проката не задаётся.</summary>
    public Func<string, Task<bool>>? CancelUnpaidRental { get; set; }

    /// <summary>2026-11-06 (Л4-09): оплату чека с прокатом отменили. Спрашиваем: «Отменить прокат №N» (вещи вернутся, залог вернётся) или «Оставить» (чек с прокатом ждёт оплаты).
    /// Прокат не отменяется сам: решает кассир. Отменили — строка «Прокат №N…» убирается из чека.</summary>
    internal async Task OfferCancelUnpaidRentalAsync(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId) || CancelUnpaidRental is not { } cancelRental)
            return;
        // Всё про чеки и корзину читаем в потоке интерфейса. Спрашиваем только в чеке, где прокат оформлен и его строка ещё стоит; иначе (чек очистили, строку убрали) привязка просто забывается.
        RentalDto? found = null;
        await _dispatcher.InvokeAsync(() =>
        {
            PruneRentalBindings();
            if (!_rentalsAwaitingPayment.TryGetValue(sessionId, out var r) || !string.Equals(sessionId, _activeSessionId, StringComparison.Ordinal))
                return;
            var prefix = $"Прокат №{r.Number}:";
            if (_cart.Items.Any(i => i.Name.StartsWith(prefix, StringComparison.Ordinal)))
                found = r;
            else
                _rentalsAwaitingPayment.Remove(sessionId);
        }).ConfigureAwait(false);
        if (found is not { } rental)
            return;
        var number = rental.Number;
        var rentalId = rental.Id;
        var linePrefix = $"Прокат №{number}:";
        // 2026-11-06 (Б2-Л, живой тест Этапа 2): при залоге 0 и без документа в вопросе не пишем «залог принят» и «залог вернёте сами».
        var hasDeposit = rental.IsDocumentDeposit || rental.DepositAmount > 0;
        var cancel = await _prompts.ConfirmAsync(
            !hasDeposit
                ? Tr.T($"Прокат №{number} оформлен, но не оплачен: вещи списаны со склада. Отменить прокат? Вещи вернутся на склад.",
                    $"Прокат №{number} түзүлдү, бирок төлөнгөн жок: буюмдар складдан чыгарылды. Прокат жокко чыгарылсынбы? Буюмдар складга кайтат.",
                    $"Rental #{number} was created but not paid: the items are written off the stock. Cancel the rental? The items return to stock.",
                    $"Kiralama №{number} oluşturuldu ama ödenmedi: ürünler stoktan düşüldü. Kiralama iptal edilsin mi? Ürünler stoğa döner.",
                    $"Prokat №{number} rasmiylashtirildi, lekin to'lanmadi: buyumlar ombordan chiqarildi. Prokat bekor qilinsinmi? Buyumlar omborga qaytadi.")
                : Tr.T($"Прокат №{number} оформлен, но не оплачен: вещи списаны со склада, залог принят. Отменить прокат? Вещи вернутся на склад, а залог вы вернёте клиенту сами.",
                $"Прокат №{number} түзүлдү, бирок төлөнгөн жок: буюмдар складдан чыгарылды, күрөө алынды. Прокат жокко чыгарылсынбы? Буюмдар складга кайтат, күрөөнү кардарга өзүңүз кайтарасыз.",
                $"Rental #{number} was created but not paid: the items are written off the stock and the deposit is taken. Cancel the rental? The items return to stock and you give the deposit back to the client yourself.",
                $"Kiralama №{number} oluşturuldu ama ödenmedi: ürünler stoktan düşüldü, depozito alındı. Kiralama iptal edilsin mi? Ürünler stoğa döner, depozitoyu müşteriye siz iade edersiniz.",
                $"Prokat №{number} rasmiylashtirildi, lekin to'lanmadi: buyumlar ombordan chiqarildi, garov olindi. Prokat bekor qilinsinmi? Buyumlar omborga qaytadi, garovni mijozga o'zingiz qaytarasiz."),
            Tr.T("Отменить прокат", "Прокатты жокко чыгаруу", "Cancel rental", "Kiralamayı iptal et", "Prokatni bekor qilish"),
            Tr.T("Оставить", "Калтыруу", "Keep", "Bırak", "Qoldirish"),
            danger: true).ConfigureAwait(false);
        if (!cancel)
        {
            CartMessage = Tr.T($"Прокат №{number} ждёт оплаты — нажмите «Оплатить».", $"Прокат №{number} төлөмдү күтүп турат — «Төлөө» баскычын басыңыз.",
                $"Rental #{number} is waiting for payment — press “Pay”.", $"Kiralama №{number} ödeme bekliyor — «Öde»ye basın.", $"Prokat №{number} to'lovni kutmoqda — «To'lash»ni bosing.");
            return;
        }

        var closed = false;
        try
        {
            closed = await cancelRental(rentalId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Прокат №{number}: отмена не вышла ({ex.GetType().Name}: {ex.Message}).", "RENTAL");
        }

        if (!closed)
        {
            _prompts.ShowError(Tr.T($"Не удалось отменить прокат №{number}. Он остаётся в программе: закройте его вручную — «Прокат» → номер → «Принять возврат».",
                $"Прокат №{number} жокко чыгарылган жок. Ал программада калды: кол менен жабыңыз — «Прокат» → номер → «Кайтарууну кабыл алуу».",
                $"Could not cancel rental #{number}. It is still open: close it by hand — “Rentals” → number → “Take back”.",
                $"Kiralama №{number} iptal edilemedi. Açık kaldı: elle kapatın — «Kiralama» → numara → «İadeyi al».",
                $"Prokat №{number} bekor qilinmadi. U ochiq qoldi: qo'lda yoping — «Prokat» → raqam → «Qaytarishni qabul qilish»."));
            return;
        }

        // 2026-11-06 (С-2): остаток размеров в кеше растёт сразу (вещи вернулись на склад) — как при «Принять возврат» в окне проката.
        foreach (var item in rental.Items)
        {
            if (item.ProductId is not { Length: > 0 } pid)
                continue;
            if (item.VariantId is { Length: > 0 } vid)
                ProductVariantCache.Adjust(pid, vid, item.Qty);
            ProductVariantCache.MarkStale(pid);
        }
        // 2026-11-06 (С-2): залог кассир отдаёт сам — называем, что именно (деньги или документ), как в окне «Прокат».
        var depositText = rental.IsDocumentDeposit
            ? Tr.T("документ" + (string.IsNullOrWhiteSpace(rental.DepositDocument) ? "" : $" ({rental.DepositDocument.Trim()})"),
                "документ" + (string.IsNullOrWhiteSpace(rental.DepositDocument) ? "" : $" ({rental.DepositDocument.Trim()})"),
                "document" + (string.IsNullOrWhiteSpace(rental.DepositDocument) ? "" : $" ({rental.DepositDocument.Trim()})"),
                "belge" + (string.IsNullOrWhiteSpace(rental.DepositDocument) ? "" : $" ({rental.DepositDocument.Trim()})"),
                "hujjat" + (string.IsNullOrWhiteSpace(rental.DepositDocument) ? "" : $" ({rental.DepositDocument.Trim()})"))
            : rental.DepositAmount > 0
                ? Tr.T($"{rental.DepositAmount:0.##} сом", $"{rental.DepositAmount:0.##} сом", $"{rental.DepositAmount:0.##} som", $"{rental.DepositAmount:0.##} som", $"{rental.DepositAmount:0.##} so'm")
                : Tr.T("деньги/документ", "акча/документ", "money/document", "para/belge", "pul/hujjat");
        var doneText = !hasDeposit
            ? Tr.T($"Прокат №{number} отменён. Примите вещи.", $"Прокат №{number} жокко чыгарылды. Буюмдарды кабыл алыңыз.",
                $"Rental #{number} cancelled. Take the items back.", $"Kiralama №{number} iptal edildi. Ürünleri teslim alın.", $"Prokat №{number} bekor qilindi. Buyumlarni qabul qiling.")
            : Tr.T($"Прокат №{number} отменён. Верните клиенту залог ({depositText}) и примите вещи.",
            $"Прокат №{number} жокко чыгарылды. Кардарга күрөөнү ({depositText}) кайтарыңыз жана буюмдарды кабыл алыңыз.",
            $"Rental #{number} cancelled. Give the client the deposit back ({depositText}) and take the items back.",
            $"Kiralama №{number} iptal edildi. Müşteriye depozitoyu ({depositText}) iade edin ve ürünleri teslim alın.",
            $"Prokat №{number} bekor qilindi. Mijozga garovni ({depositText}) qaytaring va buyumlarni qabul qiling.");
        PosLogger.Log($"Прокат №{number}: оплату отменили — прокат закрыт кассиром без штрафа (вещи на склад, залог клиенту).", "RENTAL");
        await _dispatcher.InvokeAsync(() =>
        {
            // Строка «Прокат №N: …» (стоимость проката) больше не нужна; остальные строки чека остаются как были.
            // 2026-11-06 (С-2): убираем её из ТОГО чека, где прокат оформлен; если кассир успел уйти на другую вкладку — строка уйдёт при возврате на ту вкладку.
            _rentalsAwaitingPayment.Remove(sessionId);
            if (string.Equals(sessionId, _activeSessionId, StringComparison.Ordinal))
            {
                RemoveRentalLine(linePrefix);
                SyncLinesAndTotals();
            }
            else
                _cancelledRentalLines[sessionId] = linePrefix;
            CartMessage = doneText;
            _prompts.ShowWarning(doneText); // деньги/документ клиенту — не терять за исчезающей строкой состояния
        }).ConfigureAwait(false);
    }

    public string UpsellProductText => _upsell is null
        ? ""
        : $"{_upsell.Product.Title} — {_upsell.Price.ToString("0.##", CultureInfo.InvariantCulture)} {Tr.T("сом", "сом", "som", "som", "so'm")}";

    public string UpsellReasonText => _upsell is null
        ? ""
        : Tr.T($"Берут вместе с «{_upsell.TriggerTitle}» ({_upsell.Together} чек.)",
            $"«{_upsell.TriggerTitle}» менен бирге алышат ({_upsell.Together} чек)",
            $"Bought together with “{_upsell.TriggerTitle}” ({_upsell.Together} receipts)",
            $"«{_upsell.TriggerTitle}» ile birlikte alınıyor ({_upsell.Together} fiş)",
            $"«{_upsell.TriggerTitle}» bilan birga olinadi ({_upsell.Together} chek)");

    private void SetUpsell(UpsellSuggestion? suggestion)
    {
        if (suggestion != null && _upsellShown.Add(suggestion.Product.Id))
        {
            var key = _upsellCartKey;
            _ = Task.Run(() => UpsellService.Record("shown", suggestion, key));
        }

        _upsell = suggestion;
        OnPropertyChanged(nameof(HasUpsell));
        OnPropertyChanged(nameof(UpsellProductText));
        OnPropertyChanged(nameof(UpsellReasonText));
        (AcceptUpsellCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (SkipUpsellCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private async void ScheduleUpsell()
    {
        var version = Interlocked.Increment(ref _upsellVersion);
        try
        {
            // Строки чека перестраиваются пачкой событий (очистка + добавление заново), и на миг
            // чек выглядит пустым. Решаем только после паузы, иначе подсказка «начинала новый чек»
            // посреди текущего и снова предлагала пропущенный товар (найдено проверкой 01.10).
            await Task.Delay(300).ConfigureAwait(false);
            if (version != Volatile.Read(ref _upsellVersion))
                return;

            List<(string ProductId, string Title)>? cart = null;
            HashSet<string>? skipped = null;
            await _dispatcher.InvokeAsync(() =>
            {
                if (version != Volatile.Read(ref _upsellVersion))
                    return;
                if (Lines.Count == 0)
                {
                    // Чек оплачен или очищен — следующий чек начинается с чистого листа.
                    _upsellCartKey = Guid.NewGuid().ToString("N");
                    _upsellSkipped.Clear();
                    _upsellShown.Clear();
                    SetUpsell(null);
                    return;
                }

                if (!UpsellService.Enabled)
                {
                    SetUpsell(null);
                    return;
                }

                cart = Lines.Where(l => !string.IsNullOrWhiteSpace(l.ProductId))
                    .Select(l => (l.ProductId, l.Title)).ToList();
                skipped = new HashSet<string>(_upsellSkipped, StringComparer.OrdinalIgnoreCase);
            }).ConfigureAwait(false);
            if (cart is null || skipped is null)
                return;

            var suggestion = await Task.Run(() => UpsellService.Suggest(cart, skipped)).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() =>
            {
                if (version == Volatile.Read(ref _upsellVersion))
                    SetUpsell(suggestion);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Допродажа: подсказка не подобрана ({ex.Message}).", "WARNING");
        }
    }

    private async Task AcceptUpsellAsync()
    {
        var suggestion = _upsell;
        if (suggestion is null)
            return;
        var key = _upsellCartKey;
        _ = Task.Run(() => UpsellService.Record("accepted", suggestion, key));
        _upsellSkipped.Add(suggestion.Product.Id);   // удалят из чека — снова не предлагать
        SetUpsell(null);
        ManualQuantity = "1";
        await AddFoundCatalogProductAsync(suggestion.Product).ConfigureAwait(true);
    }

    private void SkipUpsell()
    {
        var suggestion = _upsell;
        if (suggestion is null)
            return;
        var key = _upsellCartKey;
        _ = Task.Run(() => UpsellService.Record("skipped", suggestion, key));
        _upsellSkipped.Add(suggestion.Product.Id);
        // Следующую подсказку покажем, когда кассир добавит ещё товар, — не навязываемся.
        SetUpsell(null);
    }

    private void NotifyLineState()
    {
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(HasLines));
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>Локальная сессия открытого чека (снимок корзины + имя вкладки).</summary>
    private sealed class OpenReceiptSession
    {
        public string Id { get; init; } = "";
        public string BaseName { get; set; } = Tr.T("Основной чек", "Негизги чек", "Main receipt", "Ana fiş", "Asosiy chek");
        public string CartJson { get; set; } = "{}";
        public DateTime? DeferredAt { get; set; }

        // 2026-11-21: запомненные строки/итог для CartJson (см. GetSessionSummary(OpenReceiptSession)); верны, пока SummaryJson — та же строка, что CartJson.
        public string? SummaryJson { get; set; }
        public int SummaryLines { get; set; }
        public double SummaryTotal { get; set; }

        /// <summary>2026-10-04: клиент, выбранный в этом чеке сканом QR клиента NurCRM (см.
        /// BasketPanelViewModel.ClientQr.cs). На диск не сохраняется — после перезапуска кассы QR
        /// сканируют заново.</summary>
        public ClientOption? Client { get; set; }
    }
}

/// <summary>
/// Вкладка открытого чека в панели корзины.
/// </summary>
public sealed class ReceiptTabVm : ViewModelBase
{
    private string _title;
    private bool _isActive;

    public ReceiptTabVm(string id, string title, bool isActive = false, ICommand? selectCommand = null)
    {
        Id = id;
        _title = title;
        _isActive = isActive;
        SelectCommand = selectCommand;
    }

    public string Id { get; }

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value ?? "");
    }

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    public ICommand? SelectCommand { get; }
}
