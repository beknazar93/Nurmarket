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

    /// <summary>2026-12-26 (аудит кассы, п.4): запреты продажи («по часам», «18+») по строкам чека перед оплатой (на UI-потоке); false — платить нельзя.</summary>
    public Func<Task<bool>>? ConfirmRestrictionsBeforePayment { get; set; }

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

    /// <summary>2026-12-17 («Аптека»): идёт обработка отсканированного штрихкода — товар добавляется без вопросов кассиру (окно выбора единицы продажи только для нажатия на плитку).</summary>
    public bool ScanInProgress { get; private set; }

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

    // 2026-12-22 (аудит В-6): количество товаров в других открытых чеках — один разбор JSON на версию чека (кэш по ссылке на строку снимка), а не на каждую строку и скан.
    // Штуки из пачки считаются долей пачки (как остаток), раньше — сырыми штуками.
    private readonly Dictionary<string, (string Json, Dictionary<string, double> ByProduct)> _otherReceiptQty = new(StringComparer.Ordinal);

    public double GetQuantityInOtherOpenReceipts(string productId)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return 0;
        lock (_otherReceiptQty)
        {
            if (_otherReceiptQty.Count > _sessions.Count + 8)
                foreach (var gone in _otherReceiptQty.Keys.Where(k => _sessions.All(s => s.Id != k)).ToList())
                    _otherReceiptQty.Remove(gone); // закрытые чеки
            double sum = 0;
            foreach (var session in _sessions)
            {
                if (session.Id == _activeSessionId)
                    continue;
                var json = session.CartJson ?? "";
                if (!_otherReceiptQty.TryGetValue(session.Id, out var cached) || !ReferenceEquals(cached.Json, json))
                    _otherReceiptQty[session.Id] = cached = (json, OpenReceiptSnapshot.QuantitiesByProduct(json));
                if (cached.ByProduct.TryGetValue(productId, out var qty))
                    sum += qty;
            }
            return sum;
        }
    }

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

    private string _wholesaleModeSessionId = "";
    private readonly HashSet<string> _wholesaleModeSeenLines = new(StringComparer.Ordinal);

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

    /// <summary>2026-12-05: сколько оплата ждёт перечитывание профиля перед отказом «ниже закупки».</summary>
    private static readonly TimeSpan BelowCostRecheckWait = TimeSpan.FromSeconds(1.5);
    /// <summary>Сколько после очистки доступно «Вернуть» (в тестах можно сократить).</summary>
    public static TimeSpan ClearUndoWindow { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>2026-10-04, ТЗ 1.17.48 P0-1/P0-5: вопрос «пополнить склад?» по строке уже открыт (ключ — id строки).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _stockOffersOpen = new(StringComparer.Ordinal);

    private string _upsellCartKey = Guid.NewGuid().ToString("N");
    private readonly HashSet<string> _upsellSkipped = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _upsellShown = new(StringComparer.OrdinalIgnoreCase);
    public ICommand AcceptUpsellCommand { get; private set; } = null!;
    public ICommand SkipUpsellCommand { get; private set; } = null!;
    /// <summary>2026-10-02, владелец: «почему прокат не закрывается после оплаты». Оплата — это деньги за
    /// аренду; прокат закрывается при возврате вещи. После оплаты касса говорит это прямо.</summary>
    // 2026-11-06 (аудит Этапа 2, С-2): прокат, оформленный из чека и ещё не оплаченный, — по ИД чека (вкладки). Раньше было одно поле на всю кассу:
    // отмена оплаты ДРУГОГО чека предлагала отменить прокат, а строка «Прокат №N» оставалась в исходной вкладке и её можно было оплатить.
    private readonly Dictionary<string, RentalDto> _rentalsAwaitingPayment = new(StringComparer.Ordinal);
    // Прокат отменён, а чек, где осталась его строка, в тот момент не был активным: строка убирается, когда чек снова откроют.
    private readonly Dictionary<string, string> _cancelledRentalLines = new(StringComparer.Ordinal);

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
