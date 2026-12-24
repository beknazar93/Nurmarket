using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows.Input;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Ui.Shared;

namespace NurMarketKassa.ViewModels.Main;

/// <summary>
/// Каталог кассира: Offline-First (SQLite → UI), затем фоновая синхронизация с API.
/// </summary>
public sealed partial class CatalogPanelViewModel : ViewModelBase, IDisposable
{
    /// <summary>2026-10-05, владелец (Android): «при смене страницы каталога жёстко тормозит» — на телефоне
    /// видно ~6 плиток, а при смене страницы создавались все 50. Телефон ставит меньше (PageSizeOverride).</summary>
    private static int PageSize => PageSizeOverride > 0 ? PageSizeOverride : 50;

    /// <summary>2026-10-05: товаров на страницу каталога; 0 — как было (50). Ставит Android-телефон.</summary>
    public static int PageSizeOverride { get; set; }
    /// <summary>Вкладка «Услуги» в <see cref="Tabs"/>.</summary>
    public const int ServicesTabIndex = 5;
    private const int MaxVisiblePagerButtons = 9;

    private readonly ICatalogCacheService _catalogCache;
    private readonly IDispatcher _dispatcher;
    private readonly IConnectivityService _connectivity;
    private readonly Action<CatalogProductTileVm>? _onProductSelected;
    private readonly ICatalogApiService? _catalogApi;
    private readonly MySqlAuditService? _auditDb;
    private readonly IUserPrompts? _prompts;
    private readonly IAutonomousAuthService? _autonomous;

    private int _selectedTabIndex;
    private string _searchText = "";
    private bool _isLoading;
    private bool _isOfflineBannerVisible;
    private string _statusText = Tr.T("Загрузка каталога…", "Каталог жүктөлүүдө…", "Loading catalog…", "Katalog yükleniyor…", "Katalog yuklanmoqda…");
    private string _productCountText = "";
    private List<CatalogProductTileVm> _allProducts = [];
    private int _currentPage = 1;
    private int _totalPages = 1;
    private int _filteredProductCount;
    private readonly int[] _tabPages = [1, 1, 1, 1, 1, 1];
    private CatalogFilterCriteria? _advancedFilter;
    private CatalogViewMode _viewMode = UserPreferences.Instance.CatalogViewMode;
    private string? _hotkeyGroupFilter;

    public CatalogPanelViewModel(
        ICatalogCacheService catalogCache,
        IDispatcher dispatcher,
        IConnectivityService connectivity,
        Action<CatalogProductTileVm>? onProductSelected = null,
        ICatalogApiService? catalogApi = null,
        MySqlAuditService? auditDb = null,
        IUserPrompts? prompts = null,
        IAutonomousAuthService? autonomous = null)
    {
        _catalogCache = catalogCache;
        _dispatcher = dispatcher;
        _connectivity = connectivity;
        _onProductSelected = onProductSelected;
        _catalogApi = catalogApi;
        _auditDb = auditDb;
        _autonomous = autonomous;
        _prompts = prompts;

        ClearSearchCommand = new RelayCommand(ClearSearch, () => !string.IsNullOrWhiteSpace(SearchText));
        RefreshCatalogCommand = new AsyncRelayCommand(RefreshCatalogAsync, () => !IsLoading);
        SelectProductCommand = new RelayCommand<CatalogProductTileVm>(SelectProduct);
        ToggleFavoriteCommand = new RelayCommand<CatalogProductTileVm>(vm => _ = ToggleFavoriteAsync(vm));
        OpenFilterCommand = new RelayCommand(() => { /* модуль «Фильтр» */ });
        OpenWarehouseCommand = new RelayCommand(() => { /* модуль «Склад» */ });
        PreviousPageCommand = new RelayCommand(() => GoToPage(CurrentPage - 1), () => CanGoToPreviousPage);
        NextPageCommand = new RelayCommand(() => GoToPage(CurrentPage + 1), () => CanGoToNextPage);
        GoToPageCommand = new RelayCommand<int?>(GoToPage);
        ClearHotkeyGroupFilterCommand = new RelayCommand(() => SetHotkeyGroupFilter(null), () => HasHotkeyGroupFilter);

        // Фоновый sync и правки в Складе теперь доходят до плиток (2026-09-07, см. RepublishFromLocalAsync).
        CatalogCacheService.CatalogChanged += OnCatalogChangedExternally;
        DemoStoreCatalog.Changed += OnCatalogChangedExternally; // 2026-11-13 (Л-10): демо-магазин включили/выключили — плитки перечитать
        CatalogCacheService.ServerAnswered += ClearOfflineBannerIfServerAnswered; // 2026-11-07 (Б-B1): плашка «автономный режим» гаснет после первого ответа сервера
        ServerOutageMonitor.StateChanged += OnServerLinkChanged;

        // 2026-10-01, владелец: «в режиме магазина одежды и другое в каталоге должна быть кнопка
        // "Подробнее" с описанием товара от продавца». Видна в сферах «Одежда» и «Услуги».
        // 2026-10-27, аудит С-24: подписки на статические события — именованные, снимаются в Dispose (иначе при каждой смене кассира
        // или выходе на экран входа прежняя модель каталога оставалась жить и реагировала на события).
        _marketSpheresChanged = () => _dispatcher.Post(() => OnPropertyChanged(nameof(ShowProductDetails)));
        MarketSpheres.Changed += _marketSpheresChanged;

        // Смена языка (2026-09-07): плашки «Штучный/Весовой» и подписи считаются конвертером/кодом,
        // перерисовываем текущую страницу и статус, иначе они остаются на прежнем языке.
        _languageChanged = () => _dispatcher.InvokeAsync(() =>
        {
            // 2026-11-01 (Д-5, живая проверка NBS): остаток на плитках («36 шт.») считается при загрузке и оставался на прежнем языке.
            foreach (var tile in _allProducts)
                ProductUnitNormalizer.ApplyToTile(tile);
            ApplyFilter();
            SetRoutineStatus(Tr.T($"Товаров: {_allProducts.Count}", $"Товарлар: {_allProducts.Count}", $"Products: {_allProducts.Count}", $"Ürün: {_allProducts.Count}", $"Mahsulotlar: {_allProducts.Count}"));
            OnPropertyChanged(nameof(PageStatusText));
            OnPropertyChanged(nameof(HotkeyGroupFilterLabel));
            OnPropertyChanged(nameof(GroupByCategoryLabel));
            OnPropertyChanged(nameof(GroupByCategoryTip));
        });
        Tr.LanguageChanged += _languageChanged;

        // 2026-11-21: переключатель «Сначала товары без штрихкода» — порядок каталога и избранного пересобирается сразу, страница остаётся прежней.
        _noBarcodeFirstChanged = () => _dispatcher.InvokeAsync(() => { ApplyFilter(); RefreshFavorites(); });
        _cloudApplied = () =>
        {
            if (NoFactoryBarcodes.Refresh())
                _noBarcodeFirstChanged();
            // 2026-11-27: из облака пришло другое значение «Разделять каталог по категориям» — пересобрать (события SetCatalogGroupByCategory при этом нет).
            if (UserPreferences.Instance.CatalogGroupByCategory != _groupedPrefSeen)
                _groupByCategoryChanged();
        };
        UserPreferences.CatalogNoBarcodeFirstChanged += _noBarcodeFirstChanged;
        // 2026-11-27: переключатель «Разделять каталог по категориям» — порядок и страницы пересобираются сразу, с первой страницы (состав страниц меняется целиком).
        // 2026-12-11: пункт «По категориям» в меню вида каталога — отметка читает ту же настройку, поэтому после смены (из меню, Настроек или облака) обновляем и её.
        _groupByCategoryChanged = () => _dispatcher.InvokeAsync(() => { OnPropertyChanged(nameof(GroupByCategoryOn)); ResetCurrentPage(); ApplyFilter(); });
        UserPreferences.CatalogGroupByCategoryChanged += _groupByCategoryChanged;
        // 2026-11-21: отметки «Без заводского штрихкода» поменялись (карточка, склад, генератор, облако) — порядок пересобирается.
        NoFactoryBarcodes.Changed += _noBarcodeFirstChanged;
        SettingsCloudSync.Applied += _cloudApplied;

        Products.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasProducts));
            OnPropertyChanged(nameof(IsCatalogEmpty));
        };
    }

    private readonly Action _marketSpheresChanged;
    private readonly Action _languageChanged;
    private readonly Action _noBarcodeFirstChanged;
    private readonly Action _groupByCategoryChanged;
    private Action _cloudApplied = null!;
    private int _disposed;

    /// <summary>2026-10-27 (С-24): отписка от статических событий — модель каталога больше не нужна (смена кассира, выход на вход).</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        CatalogCacheService.CatalogChanged -= OnCatalogChangedExternally;
        DemoStoreCatalog.Changed -= OnCatalogChangedExternally;
        CatalogCacheService.ServerAnswered -= ClearOfflineBannerIfServerAnswered;
        ServerOutageMonitor.StateChanged -= OnServerLinkChanged;
        MarketSpheres.Changed -= _marketSpheresChanged;
        Tr.LanguageChanged -= _languageChanged;
        UserPreferences.CatalogNoBarcodeFirstChanged -= _noBarcodeFirstChanged;
        UserPreferences.CatalogGroupByCategoryChanged -= _groupByCategoryChanged;
        NoFactoryBarcodes.Changed -= _noBarcodeFirstChanged;
        SettingsCloudSync.Applied -= _cloudApplied;
    }

    public ObservableCollection<CatalogTabVm> Tabs { get; } =
    [
        new CatalogTabVm("Все товары","\uE8B7"),
        new CatalogTabVm("Весовые", "\uE9D9"),
        new CatalogTabVm("Штучные","\uE7B8"),
        new CatalogTabVm("Поштучно", ""),
        new CatalogTabVm("Комплекты", ""),
        // Отдельная кнопка для услуг (2026-09-24): «Аренда», «Распил», «Доставка» терялись среди
        // штучного товара, хотя продаются иначе — без остатка.
        new CatalogTabVm("Услуги", ""),
    ];

    public event EventHandler? StateChanged;

    public ObservableCollection<CatalogProductTileVm> Products { get; } = new();
    public ObservableCollection<CatalogPagerEntry> PagerEntries { get; } = new();

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set
        {
            if (!SetProperty(ref _selectedTabIndex, value))
                return;
            // A category switch is a new catalogue context.  Always start it
            // from its first page, rather than leaving the user on page N.
            CurrentPage = 1;
            // 2026-11-21 (жалоба владельца «зависание при переключении вкладок»): отбор и порядок 15 000 товаров (десять ключей сортировки) считался здесь
            // на потоке интерфейса — вкладка «подвисала». Большой каталог считается в фоне (как поиск), маленький — сразу, как раньше.
            ApplyFilterInBackground(resetPage: false);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!SetProperty(ref _searchText, value ?? ""))
                return;
            OnPropertyChanged(nameof(IsSearchActive));
            OnPropertyChanged(nameof(HasSearchText));
            (ClearSearchCommand as RelayCommand)?.RaiseCanExecuteChanged();
            _filterPending = true; // 2026-11-21: до готового отбора пустое окно говорит «Ищем…», а не «ничего не найдено» про ещё не проверенный запрос
            RaiseEmptyState();
            ScheduleFilterAfterSearchDebounce();
        }
    }

    /// <summary>2026-10-27, аудит Н-4: идёт поиск (2+ символа) — он ищет по всему каталогу, вкладка не действует; вкладки тускнеют.</summary>
    public bool IsSearchActive => _searchText.Trim().Length >= 2;

    /// <summary>2026-10-29 (аудит поисков): в поле поиска есть текст — показываем крестик «очистить».</summary>
    public bool HasSearchText => _searchText.Length > 0;

    private CancellationTokenSource? _searchDebounceCts;

    /// <summary>Полная перефильтрация каталога (LINQ по всем товарам + перестройка страницы)
    /// на каждое нажатие клавиши заметно тормозила при вводе на реальном каталоге в тысячи
    /// позиций — на маленьком тестовом каталоге в ~30 товаров, которым проверялось раньше,
    /// это было незаметно. Кассир видел зависания/потерю символов при быстром наборе. Пауза
    /// в 220мс после последнего нажатия убирает лишнюю работу, пока человек ещё печатает.</summary>
    private void ScheduleFilterAfterSearchDebounce()
    {
        var cts = new CancellationTokenSource();
        _searchDebounceCts?.Cancel();
        _searchDebounceCts = cts;
        _ = RunDebouncedFilterAsync(cts);
    }

    private async Task RunDebouncedFilterAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(220, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _dispatcher.Post(() =>
        {
            if (cts.IsCancellationRequested)
                return;
            // 2026-11-06 (шаг 8, скорость): на большом каталоге отбор (15 000 товаров: Where + сортировка) считается в фоне, на экран результат ложится на UI-потоке.
            ApplyFilterInBackground(resetPage: true);
        });
    }

    /// <summary>2026-12-03 (живая проверка 1.18.2, «цена-б» и Enter раньше 220 мс: товар не добавлялся, а второй Enter открывал оплату): набранный поиск ещё не применён —
    /// применить его сейчас, на UI-потоке (и на большом каталоге: Enter должен выбрать из того, что набрано, а не из прежнего списка).
    /// true — отбор до этого не был показан (кассир новый список ещё не видел).</summary>
    public bool ApplyPendingSearch()
    {
        if (!_filterPending)
            return false;
        _searchDebounceCts?.Cancel();
        // 2026-12-18 (аудит оптимизации): если фоновый отбор для ЭТОГО ЖЕ запроса и этого же каталога уже идёт — ждём его готовый результат (остаток расчёта в пуле потоков), а не считаем всё заново на UI-потоке.
        if (_bgFilter is { } bg && bg.Generation == Volatile.Read(ref _filterGeneration) && ReferenceEquals(bg.All, _allProducts)
            && string.Equals(bg.Query, _searchText, StringComparison.Ordinal) && bg.Compute.IsCompletedSuccessfully) // 2026-12-22 (аудит №2, О-2): только готовый результат — UI-поток не ждёт (ждёт ApplyPendingSearchAsync, без блокировки)
        {
            var ready = bg.Compute.GetAwaiter().GetResult();
            _bgFilter = null;
            if (ready is not null)
            {
                Interlocked.Increment(ref _filterGeneration); // готовый фоновый результат уже взят здесь — его Post в очереди диспетчера отбрасывается
                ResetCurrentPage();
                PublishFiltered(ready);
                StateChanged?.Invoke(this, EventArgs.Empty);
                return true;
            }
        }
        ResetCurrentPage();
        ApplyFilter();
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>2026-12-22 (аудит №2, О-2): Enter в поиске — фоновый отбор этого же запроса ещё считается (15 тыс. товаров, слабый ПК) — ждём его без блокировки UI-потока,
    /// потом берём готовый результат (<see cref="ApplyPendingSearch"/>). true — кассир этот список ещё не видел.</summary>
    public async Task<bool> ApplyPendingSearchAsync()
    {
        if (!_filterPending)
            return false;
        // 2026-12-24 (аудит кассы №12, быстродействие): Enter раньше паузы поиска (220 мс) на большом каталоге — фонового отбора ещё нет, и ApplyPendingSearch считал
        // все 15 тыс. товаров на UI-потоке. Теперь отбор запускается в фоне сразу и ждётся без блокировки; прежний список стоит на экране до готового (без мигания пустым).
        if (_allProducts.Count >= BackgroundFilterThreshold && !HasBackgroundFilterFor(_searchText))
        {
            _searchDebounceCts?.Cancel();
            ApplyFilterInBackground(resetPage: true);
        }
        if (_bgFilter is { } bg && !bg.Compute.IsCompleted && bg.Generation == Volatile.Read(ref _filterGeneration)
            && string.Equals(bg.Query, _searchText, StringComparison.Ordinal))
        {
            _searchDebounceCts?.Cancel();
            try { await bg.Compute.ConfigureAwait(true); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* отбор не удался — посчитаем ниже обычным путём */ }
            // Пока ждали, готовый результат мог уже лечь на экран своим Post — список всё равно новый для кассира.
            if (!_filterPending)
                return true;
        }
        return ApplyPendingSearch();
    }

    /// <summary>2026-12-24: фоновый отбор этого запроса по текущему каталогу уже запущен (идёт или готов) и не устарел.</summary>
    private bool HasBackgroundFilterFor(string query) =>
        _bgFilter is { } bg && bg.Generation == Volatile.Read(ref _filterGeneration) && ReferenceEquals(bg.All, _allProducts)
        && string.Equals(bg.Query, query, StringComparison.Ordinal) && !(bg.Compute.IsCompleted && !bg.Compute.IsCompletedSuccessfully);

    private sealed record BackgroundFilter(int Generation, string Query, List<CatalogProductTileVm> All, Task<List<CatalogProductTileVm>?> Compute);

    private BackgroundFilter? _bgFilter; // 2026-12-18: последний запущенный фоновый отбор (см. ApplyPendingSearch)

    /// <summary>2026-11-06 (шаг 8): с каталога такого размера отбор по тексту считаем не на UI-потоке (на слабом ПК 15 000 товаров — десятки миллисекунд зависания окна на каждое слово).
    /// Меньше — как раньше, сразу (никакой разницы кассиру и тестам).</summary>
    public const int BackgroundFilterThreshold = 2000;

    // Поколение отбора: любой более новый отбор (в том числе обычный ApplyFilter на UI) делает готовый фоновый результат устаревшим — он не показывается.
    private int _filterGeneration;

    private void ApplyFilterInBackground(bool resetPage)
    {
        var all = _allProducts;
        if (all.Count < BackgroundFilterThreshold)
        {
            if (resetPage)
                ResetCurrentPage();
            ApplyFilter();
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var generation = Interlocked.Increment(ref _filterGeneration);
        var query = _searchText;
        var stamp = CatalogProductTileVm.FilterStateStamp; // 2026-12-24 (аудит №9, О-1)
        var compute = Task.Run(() =>
        {
            try
            {
                return ComputeFiltered(all, query);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"CATALOG filter in background failed: {ex.GetType().Name}: {ex.Message}", "CATALOG");
                return null;
            }
        });
        _bgFilter = new BackgroundFilter(generation, query, all, compute);
        _ = compute.ContinueWith(t =>
        {
            if (t.Result is not { } filtered)
            {
                // Фоновый отбор не удался — считаем так же, как раньше, на UI-потоке.
                _dispatcher.Post(() =>
                {
                    if (generation != Volatile.Read(ref _filterGeneration))
                        return;
                    if (resetPage)
                        ResetCurrentPage();
                    ApplyFilter();
                    StateChanged?.Invoke(this, EventArgs.Empty);
                });
                return;
            }

            _dispatcher.Post(() =>
            {
                if (generation != Volatile.Read(ref _filterGeneration) || !ReferenceEquals(all, _allProducts))
                    return; // за это время ввели ещё букву, сменили вкладку или каталог обновился — актуальный отбор покажет тот запрос
                if (resetPage)
                    ResetCurrentPage();
                // 2026-12-24 (аудит кассы №9, О-1): плитки (остаток, избранное) поменялись на UI-потоке за время фонового отбора — считаем заново по текущему состоянию
                if (stamp != CatalogProductTileVm.FilterStateStamp)
                    ApplyFilter();
                else
                    PublishFiltered(filtered);
                StateChanged?.Invoke(this, EventArgs.Empty);
            });
        }, TaskScheduler.Default);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (!SetProperty(ref _isLoading, value))
                return;
            OnPropertyChanged(nameof(IsCatalogEmpty));
            RaiseEmptyState();
            (RefreshCatalogCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Плашка «работа из локальной БД / автономный режим».</summary>
    public bool IsOfflineBannerVisible
    {
        get => _isOfflineBannerVisible;
        private set => SetProperty(ref _isOfflineBannerVisible, value);
    }

    public string StatusText
    {
        get => _statusText;
        set
        {
            _statusIsRoutine = false; // 2026-11-06 (Д4-07): обычная запись — предупреждение/ошибка/ход загрузки; служебные строки пишет SetRoutineStatus
            _statusIsOffline = _offlineStatusNext; // 2026-11-07: строка про автономный режим/сбой синхронизации — снимется, когда сервер снова ответит
            _offlineStatusNext = false;
            SetProperty(ref _statusText, value ?? "");
            RaiseStatusSplit();
        }
    }

    // ── 2026-11-06 (Д4-07, хвост): служебные строки («Каталог обновлён. Товаров: N.», «Товаров: N», «Смена открыта») не должны занимать место над каталогом ──────────────────
    // Вид (CatalogPanelView, волна В7) показывает VisibleStatusText (пусто у служебных строк) и кладёт ServiceStatusText в подсказку значка «Онлайн». Сам StatusText не меняется.

    private bool _statusIsRoutine;
    private bool _statusIsOffline;
    private bool _offlineStatusNext;

    /// <summary>2026-11-07 (живой тест, Б-B1): после возврата связи плашка «Работа в автономном режиме (из локальной БД)» висела 30+ минут: гасил её только следующий полный проход RefreshCatalogAsync,
    /// а лента каталога (ответы сервера каждые ~8 с) его не запускает. Теперь первый же ответ сервера (лента/сверка, возврат связи в ServerOutageMonitor) снимает плашку и строку про автономный
    /// режим — за один такт ленты (≤ 10 с). Связи по-прежнему нет (SellLocally) — ничего не меняется.</summary>
    public void ClearOfflineBannerIfServerAnswered()
    {
        if (OfflineModeHelper.SellLocally || (!_isOfflineBannerVisible && !_statusIsOffline))
            return;
        _dispatcher.Post(() =>
        {
            if (OfflineModeHelper.SellLocally)
                return;
            IsOfflineBannerVisible = false;
            if (_statusIsOffline)
                SetRoutineStatus(Tr.T($"Товаров: {_allProducts.Count}", $"Товарлар: {_allProducts.Count}", $"Products: {_allProducts.Count}", $"Ürün: {_allProducts.Count}", $"Mahsulotlar: {_allProducts.Count}"));
        });
    }

    private void OnServerLinkChanged(ServerLinkState from, ServerLinkState to)
    {
        if (to == ServerLinkState.Online)
            ClearOfflineBannerIfServerAnswered();
    }

    /// <summary>Служебная строка: всё в порядке, ничего делать не нужно (счётчик товаров, «Каталог обновлён», «Смена открыта»).</summary>
    public bool IsStatusRoutine => _statusIsRoutine;

    /// <summary>Текст строки статуса, который нужно показать на экране: пусто для служебных строк.</summary>
    public string VisibleStatusText => _statusIsRoutine ? "" : _statusText;

    public bool HasVisibleStatus => VisibleStatusText.Length > 0;

    /// <summary>Служебная строка для подсказки значка «Онлайн».</summary>
    public string ServiceStatusText => _statusIsRoutine ? _statusText : "";

    /// <summary>Записывает служебную строку (см. <see cref="IsStatusRoutine"/>).</summary>
    public void SetRoutineStatus(string text)
    {
        _statusIsOffline = false;
        _statusText = text ?? "";
        _statusIsRoutine = _statusText.Length > 0;
        OnPropertyChanged(nameof(StatusText));
        RaiseStatusSplit();
    }

    private void RaiseStatusSplit()
    {
        OnPropertyChanged(nameof(IsStatusRoutine));
        OnPropertyChanged(nameof(VisibleStatusText));
        OnPropertyChanged(nameof(HasVisibleStatus));
        OnPropertyChanged(nameof(ServiceStatusText));
    }

    public string ProductCountText
    {
        get => _productCountText;
        set => SetProperty(ref _productCountText, value ?? "");
    }

    public bool HasProducts => Products.Count > 0;

    public bool IsCatalogEmpty => !HasProducts;

    /// <summary>2026-10-20 (живой аудит кассы, К9): каталог загружен, но на этой странице ничего нет (поиск без результата,
    /// пустая вкладка, фильтр) — это не «проверьте подключение». Кнопка «Обновить каталог» — только при пустом каталоге.</summary>
    public bool IsNothingFound => !IsLoading && !HasProducts && _allProducts.Count > 0;

    public bool IsCatalogTrulyEmpty => !IsLoading && _allProducts.Count == 0;

    /// <summary>2026-10-20 (К9): текст пустого каталога — по причине: загрузка, пустой каталог, «ничего не найдено по …»,
    /// «Комплектов пока нет…», фильтр, пустая вкладка.</summary>
    public string EmptyStateText
    {
        get
        {
            if (IsLoading)
                return Tr.T("Тут пока пусто.\nИдёт загрузка каталога из базы данных или с сервера…",
                    "Азырынча бош.\nКаталог базадан же серверден жүктөлүүдө…",
                    "Nothing here yet.\nLoading the catalog from the database or server…",
                    "Burası henüz boş.\nKatalog veritabanından veya sunucudan yükleniyor…",
                    "Bu yerda hali bo'sh.\nKatalog bazadan yoki serverdan yuklanmoqda…");
            if (_allProducts.Count == 0)
                return Tr.T("Тут пока пусто.\nПроверьте подключение и обновите каталог.",
                    "Азырынча бош.\nБайланышты текшерип, каталогду жаңылаңыз.",
                    "Nothing here yet.\nCheck your connection and refresh the catalog.",
                    "Burası henüz boş.\nBağlantıyı kontrol edin ve kataloğu yenileyin.",
                    "Bu yerda hali bo'sh.\nUlanishni tekshiring va katalogni yangilang.");
            var query = _searchText.Trim();
            // 2026-11-21: пока идёт серверный поиск — «Ищем…», а не «ничего не найдено»; «нет такого товара» — только когда проверены и касса, и сервер.
            // 2026-11-21: поиск набран, а отбор ещё считается (пауза набора 220 мс + фон на большом каталоге) — на экране прежний список; «ничего не найдено» про этот запрос говорить рано.
            if (query.Length > 0 && (_filterPending || (_serverSearching && string.Equals(_serverSearchedQuery, query, StringComparison.OrdinalIgnoreCase))))
                return Tr.T($"Ищем «{query}» на сервере…", $"«{query}» серверден изделүүдө…", $"Searching the server for “{query}”…",
                    $"«{query}» sunucuda aranıyor…", $"«{query}» serverda qidirilmoqda…");
            if (query.Length > 0)
            {
                var tail = !string.Equals(_serverSearchedQuery, query, StringComparison.OrdinalIgnoreCase) || OfflineModeHelper.UseLocalOperations ? ""
                    : _serverSearchUnreachable
                        ? "\n" + Tr.T("Сервер не ответил — товар мог не загрузиться. Проверьте связь и нажмите «Обновить».", "Сервер жооп берген жок — товар жүктөлбөй калышы мүмкүн. Байланышты текшерип, «Жаңылоо» баскычын басыңыз.",
                            "The server did not answer — the product may not have loaded. Check the connection and press “Refresh”.", "Sunucu yanıt vermedi — ürün yüklenmemiş olabilir. Bağlantıyı kontrol edip «Yenile»ye basın.",
                            "Server javob bermadi — mahsulot yuklanmagan bo'lishi mumkin. Aloqani tekshirib, «Yangilash»ni bosing.")
                        : "\n" + Tr.T("Проверили и на сервере.", "Серверден да текшердик.", "Checked the server too.", "Sunucuda da kontrol edildi.", "Serverda ham tekshirildi.");
                return Tr.T($"Ничего не найдено по «{query}».", $"«{query}» боюнча эч нерсе табылган жок.", $"Nothing found for “{query}”.",
                    $"«{query}» için sonuç bulunamadı.", $"«{query}» bo'yicha hech narsa topilmadi.") + tail;
            }
            if (HasActiveFilter || HasHotkeyGroupFilter)
                return Tr.T("Нет товаров по выбранному фильтру.", "Тандалган чыпка боюнча товар жок.", "No products match the filter.",
                    "Filtreye uyan ürün yok.", "Tanlangan filtr bo'yicha mahsulot yo'q.");
            if (IsServicesTab) // 2026-12-04 (проверка сфер, баг 4): пустая вкладка «Услуги» говорит об услугах, а не о товарах
                return Tr.T("Услуг пока нет — добавьте их в карточке товара с видом «Услуга».", "Кызматтар азырынча жок — аларды товар карточкасында «Кызмат» түрү менен кошуңуз.",
                    "No services yet — add them as a product card of the “Service” type.", "Henüz hizmet yok — «Hizmet» türünde ürün kartı olarak ekleyin.",
                    "Hozircha xizmatlar yo'q — ularni «Xizmat» turidagi mahsulot kartochkasi sifatida qo'shing.");
            if (_selectedTabIndex == 4)
                return Tr.T("Комплектов пока нет — создайте их в программе владельца.", "Комплекттер азырынча жок — аларды ээсинин программасында түзүңүз.",
                    "No bundles yet — create them in the owner program.", "Henüz set yok — sahip programında oluşturun.",
                    "Hozircha to'plamlar yo'q — ularni egasi dasturida yarating.");
            return Tr.T("В этой вкладке пока нет товаров.", "Бул өтмөктө азырынча товар жок.", "No products in this tab yet.",
                "Bu sekmede henüz ürün yok.", "Bu bo'limda hozircha mahsulot yo'q.");
        }
    }

    /// <summary>2026-12-04: открыта вкладка «Услуги» — в пустом каталоге кнопка «+ Добавить услугу».</summary>
    public bool IsServicesTab => _selectedTabIndex == 5;

    private void RaiseEmptyState()
    {
        OnPropertyChanged(nameof(IsServicesTab));
        OnPropertyChanged(nameof(IsNothingFound));
        OnPropertyChanged(nameof(IsCatalogTrulyEmpty));
        OnPropertyChanged(nameof(EmptyStateText));
    }

    // ── 2026-11-21 (жалоба магазина «существующие товары не находит, через время находит»): поиск по названию, не нашедший ничего в каталоге кассы, спрашивает сервер ──
    private string _serverSearchedQuery = "";
    private bool _filterPending;
    private bool _serverSearching;
    private bool _serverSearchUnreachable;

    /// <summary>Серверный поиск по названию (по умолчанию — <see cref="ProductCodeLookup.StoreTextSearchHitsAsync"/>: найденный товар записывается в базу и каталог, окно перечитывается само).
    /// Возвращает (сколько товаров добавлено, ответил ли сервер). Тесты подменяют.</summary>
    public Func<string, CancellationToken, Task<(int Added, bool Reachable)>>? ServerTextSearch { get; set; } = (q, ct) => ProductCodeLookup.StoreTextSearchHitsAsync(q, ct);

    /// <summary>Локальный отбор по тексту пуст (от 3 символов) — один раз на запрос спросить сервер. Вызывается после каждого отбора на потоке интерфейса.</summary>
    private void MaybeSearchOnServer()
    {
        var query = _searchText.Trim();
        if (_filteredProductCount > 0 || query.Length < 3 || IsLoading || ServerTextSearch is not { } search)
            return;
        if (string.Equals(_serverSearchedQuery, query, StringComparison.OrdinalIgnoreCase))
            return; // этот запрос сервер уже проверял — повторный отбор после его ответа не зацикливает
        _serverSearchedQuery = query;
        _serverSearching = true;
        _serverSearchUnreachable = false;
        RaiseEmptyState();
        _ = RunServerSearchAsync(query, search);
    }

    private async Task RunServerSearchAsync(string query, Func<string, CancellationToken, Task<(int Added, bool Reachable)>> search)
    {
        var reachable = true;
        try
        {
            (_, reachable) = await search(query, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            reachable = false;
            PosLogger.Log($"CATALOG: серверный поиск «{query}» не удался: {ex.GetType().Name}: {ex.Message}", "CATALOG");
        }

        _dispatcher.Post(() =>
        {
            if (!string.Equals(_serverSearchedQuery, query, StringComparison.OrdinalIgnoreCase))
                return; // за это время поиск уже сменился
            _serverSearching = false;
            _serverSearchUnreachable = !reachable;
            RaiseEmptyState();
        });
    }

    public CatalogViewMode ViewMode
    {
        get => _viewMode;
        private set
        {
            if (!SetProperty(ref _viewMode, value))
                return;
            OnPropertyChanged(nameof(IsCardView));
            OnPropertyChanged(nameof(IsTableView));
        }
    }

    /// <summary>Кнопка «Подробнее» (описание товара от продавца) — в сферах «Одежда» и «Услуги»;
    /// в продуктовом магазине её нет: там описания почти не заполняют, а кассе важна скорость.</summary>
    // 2026-11-12 (ХМ5, ТЗ хозмаг): + профиль сферы (hardware: «i» и «Сколько нужно?» у любого товара, не только с описанием).
    public bool ShowProductDetails => MarketSpheres.IsClothing || MarketSpheres.IsServices || MarketSpheres.Profile.ShowProductDetails;

    public bool IsCardView => ViewMode == CatalogViewMode.Cards;
    public bool IsTableView => ViewMode == CatalogViewMode.Table;

    public void SetViewMode(CatalogViewMode mode)
    {
        ViewMode = mode;
        UserPreferences.Instance.CatalogViewMode = mode;
        UserPreferences.Instance.SaveToDisk();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<string> AvailableCategories => _allProducts
        .Select(product => product.Category)
        .Where(category => !string.IsNullOrWhiteSpace(category))
        .Cast<string>()
        .Distinct(StringComparer.CurrentCultureIgnoreCase)
        .OrderBy(category => category, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    public CatalogFilterViewModel CreateFilterViewModel() =>
        new(_allProducts, _advancedFilter); // 2026-11-21: свой поиск из окна «Фильтр» убран — поиск один, в каталоге

    /// <summary>2026-10-20: текущий фильтр окна «Фильтр» (без поиска) — чтобы чипы категорий раскладки «Карточки» не стирали
    /// бренд/цену/«в наличии» и подсвечивали категорию, выбранную в окне.</summary>
    public CatalogFilterCriteria? AdvancedFilter => _advancedFilter;

    /// <summary>2026-10-20, проверка фильтров (владелец: «фильтры не работают» — включённый фильтр не было видно): сколько условий
    /// окна «Фильтр» (и чипа категории «Карточек») сейчас сужают каталог — число на кнопке «Фильтр» во всех раскладках.</summary>
    public int ActiveFilterCount
    {
        get
        {
            if (_advancedFilter is not { } f)
                return 0;
            var n = 0;
            if (!string.IsNullOrWhiteSpace(f.Kind) && f.Kind != CatalogFilterViewModel.AllProducts)
                n++;
            if (!string.IsNullOrWhiteSpace(f.Category))
                n++;
            if (!string.IsNullOrWhiteSpace(f.Brand))
                n++;
            if (f.PriceMin.HasValue || f.PriceMax.HasValue)
                n++;
            if (f.OnlyInStock)
                n++;
            return n;
        }
    }

    public bool HasActiveFilter => ActiveFilterCount > 0;

    /// <summary>Подсказка кнопки «Фильтр»: что включено («Категория: Напитки · Только в наличии») или что делает кнопка.</summary>
    public string ActiveFilterTip
    {
        get
        {
            if (_advancedFilter is not { } f || ActiveFilterCount == 0)
                return Tr.T("Фильтр товаров: вид, категория, бренд, цена, наличие", "Товар чыпкасы: түрү, категория, бренд, баа, бар-жогу",
                    "Product filter: type, category, brand, price, stock", "Ürün filtresi: tür, kategori, marka, fiyat, stok",
                    "Mahsulot filtri: turi, toifa, brend, narx, mavjudlik");
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(f.Kind) && f.Kind != CatalogFilterViewModel.AllProducts)
                parts.Add(f.Kind switch
                {
                    CatalogFilterViewModel.WeightedProducts => Tr.T("Весовые", "Салмактуу", "Weighted", "Tartılı", "Tortiladigan") /* 2026-11-13 (Д-5): в ky одно слово «Салмактуу» — как вкладка каталога и карточка товара */,
                    CatalogFilterViewModel.PieceProducts => Tr.T("Штучные", "Даналык", "Per piece", "Adetli", "Donali"),
                    CatalogFilterViewModel.FavoriteProducts => Tr.T("Избранные", "Тандалгандар", "Favourites", "Favoriler", "Saralanganlar"),
                    _ => f.Kind,
                });
            if (!string.IsNullOrWhiteSpace(f.Category))
                parts.Add(Tr.T("Категория: ", "Категория: ", "Category: ", "Kategori: ", "Toifa: ") + f.Category);
            if (!string.IsNullOrWhiteSpace(f.Brand))
                parts.Add(Tr.T("Бренд: ", "Бренд: ", "Brand: ", "Marka: ", "Brend: ") + f.Brand);
            if (f.PriceMin.HasValue || f.PriceMax.HasValue)
                parts.Add(Tr.T("Цена: ", "Баа: ", "Price: ", "Fiyat: ", "Narx: ")
                          + (f.PriceMin?.ToString("0.##", CultureInfo.InvariantCulture) ?? "…") + "–" + (f.PriceMax?.ToString("0.##", CultureInfo.InvariantCulture) ?? "…"));
            if (f.OnlyInStock)
                parts.Add(Tr.T("Только в наличии", "Бар болгондор гана", "In stock only", "Yalnızca stokta olanlar", "Faqat mavjudlari"));
            return Tr.T("Фильтр включён: ", "Чыпка күйүк: ", "Filter is on: ", "Filtre açık: ", "Filtr yoqilgan: ") + string.Join(" · ", parts);
        }
    }

    public string ResetFilterTip => Tr.T("Сбросить фильтр", "Чыпканы тазалоо", "Reset the filter", "Filtreyi sıfırla", "Filtrni tozalash");

    /// <summary>«Сбросить фильтр» рядом с кнопкой «Фильтр»: условия окна снимаются, поиск остаётся.</summary>
    public void ResetAdvancedFilter()
    {
        if (_advancedFilter is null)
            return;
        _advancedFilter = null;
        ResetCurrentPage();
        ApplyFilter();
        RaiseFilterState();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RaiseFilterState()
    {
        OnPropertyChanged(nameof(ActiveFilterCount));
        OnPropertyChanged(nameof(HasActiveFilter));
        OnPropertyChanged(nameof(ActiveFilterTip));
    }

    private static bool IsDefaultCriteria(CatalogFilterCriteria c) =>
        (string.IsNullOrWhiteSpace(c.Kind) || c.Kind == CatalogFilterViewModel.AllProducts)
        && string.IsNullOrWhiteSpace(c.Category) && string.IsNullOrWhiteSpace(c.Brand)
        && !c.PriceMin.HasValue && !c.PriceMax.HasValue && !c.OnlyInStock;

    public void ApplyAdvancedFilter(CatalogFilterCriteria criteria)
    {
        // 2026-11-21: фильтр не трогает строку поиска каталога (раньше окно «Фильтр» имело своё поле и перезаписывало поиск):
        // условия окна работают вместе с поиском каталога. Те же условия повторно — без лишней перерисовки списка.
        var next = criteria with { SearchText = "" };
        if (_advancedFilter is null ? IsDefaultCriteria(next) : next == _advancedFilter)
            return;
        _advancedFilter = next;
        ResetCurrentPage();
        ApplyFilter();
        RaiseFilterState();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public int CurrentPage
    {
        get => _currentPage;
        private set
        {
            var normalized = Math.Max(1, value);
            if (!SetProperty(ref _currentPage, normalized))
                return;

            SetTabPage(_selectedTabIndex, normalized);
            OnPropertyChanged(nameof(CanGoToPreviousPage));
            OnPropertyChanged(nameof(CanGoToNextPage));
            OnPropertyChanged(nameof(PageStatusText));
            RaisePagerCommandState();
        }
    }

    public int TotalPages
    {
        get => _totalPages;
        private set
        {
            if (!SetProperty(ref _totalPages, Math.Max(1, value)))
                return;

            OnPropertyChanged(nameof(CanGoToPreviousPage));
            OnPropertyChanged(nameof(CanGoToNextPage));
            OnPropertyChanged(nameof(ShowPager));
            OnPropertyChanged(nameof(PageStatusText));
            RaisePagerCommandState();
        }
    }

    public bool CanGoToPreviousPage => CurrentPage > 1;
    public bool CanGoToNextPage => CurrentPage < TotalPages;
    // 2026-11-05 (аудит №4, Д4-07): «‹ Назад · 1 · Страница 1 из 1 · Вперёд ›» на одной странице не нужна — 60 px под плитки.
    public bool ShowPager => _filteredProductCount > 0 && _totalPages > 1 && !ShowCategoryTiles; // 2026-11-21 («Базар»): на плитках категорий страниц товаров нет
    public string PageStatusText => Tr.T($"Страница {CurrentPage} из {TotalPages}", $"Барак {CurrentPage} / {TotalPages}",
        $"Page {CurrentPage} of {TotalPages}", $"Sayfa {CurrentPage} / {TotalPages}", $"Sahifa {CurrentPage} / {TotalPages}");

    private CatalogProductTileVm? _selectedProduct;

    /// <summary>Товар под клавиатурным "курсором" — двигается стрелками (см.
    /// CatalogPanelView.ProductsList_ArrowKeyTunnel), Enter добавляет его в чек так же, как клик мышью.</summary>
    public CatalogProductTileVm? SelectedProduct
    {
        get => _selectedProduct;
        set => SetProperty(ref _selectedProduct, value);
    }

    public ICommand ClearSearchCommand { get; }
    public ICommand RefreshCatalogCommand { get; }
    public ICommand SelectProductCommand { get; }
    public ICommand ToggleFavoriteCommand { get; }
    public ICommand OpenFilterCommand { get; }
    public ICommand OpenWarehouseCommand { get; }
    public ICommand PreviousPageCommand { get; }
    public ICommand NextPageCommand { get; }
    public ICommand GoToPageCommand { get; }
    public ICommand ClearHotkeyGroupFilterCommand { get; }

    public string? HotkeyGroupFilter => _hotkeyGroupFilter;
    public bool HasHotkeyGroupFilter => !string.IsNullOrEmpty(_hotkeyGroupFilter);
    public string HotkeyGroupFilterLabel =>
        string.IsNullOrEmpty(_hotkeyGroupFilter)
            ? ""
            : Tr.T($"Группа {_hotkeyGroupFilter}", $"Топ {_hotkeyGroupFilter}", $"Group {_hotkeyGroupFilter}",
                $"Grup {_hotkeyGroupFilter}", $"Guruh {_hotkeyGroupFilter}");

    /// <summary>Нажатие F1-F12 переключает фильтр по группе товара (повторное нажатие — снимает).</summary>
    public void ToggleHotkeyGroupFilter(string group) =>
        SetHotkeyGroupFilter(string.Equals(_hotkeyGroupFilter, group, StringComparison.OrdinalIgnoreCase) ? null : group);

    private void SetHotkeyGroupFilter(string? group)
    {
        if (string.Equals(_hotkeyGroupFilter, group, StringComparison.OrdinalIgnoreCase))
            return;

        _hotkeyGroupFilter = group;
        OnPropertyChanged(nameof(HotkeyGroupFilter));
        OnPropertyChanged(nameof(HasHotkeyGroupFilter));
        OnPropertyChanged(nameof(HotkeyGroupFilterLabel));
        (ClearHotkeyGroupFilterCommand as RelayCommand)?.RaiseCanExecuteChanged();
        ResetCurrentPage();
        ApplyFilter();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }


    public CatalogPanelState CaptureState() =>
        new()
        {
            SelectedTabIndex = SelectedTabIndex,
            SearchText = SearchText,
            TabPages = [.. _tabPages],
        };

    public void RestoreState(CatalogPanelState? state)
    {
        if (state is null)
            return;

        for (var index = 0; index < _tabPages.Length && index < state.TabPages.Length; index++)
            _tabPages[index] = Math.Max(1, state.TabPages[index]);

        _selectedTabIndex = Math.Clamp(state.SelectedTabIndex, 0, _tabPages.Length - 1);
        _searchText = state.SearchText ?? "";
        _currentPage = GetTabPage(_selectedTabIndex);
        OnPropertyChanged(nameof(SelectedTabIndex));
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(HasSearchText));
        (ClearSearchCommand as RelayCommand)?.RaiseCanExecuteChanged();
        ApplyFilter();
    }
    private void ClearSearch() => SearchText = "";

    /// <summary>2026-12-03: товар выбран, а запрос поиска оставлен в поле («Запомнить последний поиск»).</summary>
    public event EventHandler? SearchKept;

    private void SelectProduct(CatalogProductTileVm? product)
    {
        if (product is null)
            return;

        // Товар мог найтись поиском по всему каталогу, а не только на текущей вкладке —
        // после выбора переключаем вкладку на "родную" для товара, чтобы дальше он был
        // виден в привычном списке, а не терялся, стоит только очистить поиск.
        var wasSearching = _searchText.Trim().Length >= 2;

        _onProductSelected?.Invoke(product);

        // 2026-12-03 (просьба владельца «Запомнить последний поиск»): набранное остаётся в поле; окно выделяет его целиком, чтобы следующий ввод заменил, а не дописался.
        if (UserPreferences.Instance.RememberLastSearch)
        {
            if (_searchText.Length > 0)
                SearchKept?.Invoke(this, EventArgs.Empty);
        }
        else if (wasSearching)
        {
            SearchText = "";
            // 2026-10-22 (аудит 1.17.59, Б14): вкладку каталога после поиска не переключаем — кассир сам выбрал её, а касса
            // перекидывала на «Штучные» и не возвращала. Поиск идёт по всему каталогу, товар найдётся и с этой вкладки.
        }
    }

    private static int TabIndexFor(CatalogProductTileVm product)
    {
        if (product.IsService) return ServicesTabIndex;
        if (product.IsBundle) return 4;
        if (product.HasPieceOption) return 3;
        if (product.MustWeigh) return 1;
        return 2;
    }

    private async Task ToggleFavoriteAsync(CatalogProductTileVm? product)
    {
        if (product is null)
            return;

        var newState = !product.IsFavorite;
        product.IsFavorite = newState;
        CatalogCacheService.SetFavorite(product.Id, newState);
        ApplyFilter();
        RefreshFavorites();

        if (_catalogApi is null)
        {
            _prompts?.ShowToast(
                newState
                    ? Tr.T("Добавлено в избранное (локально)", "Тандалмаларга кошулду (ушул кассада)",
                        "Added to favorites (locally)", "Favorilere eklendi (yerel olarak)", "Sevimlilarga qo'shildi (mahalliy)")
                    : Tr.T("Убрано из избранного (локально)", "Тандалмалардан алынды (ушул кассада)",
                        "Removed from favorites (locally)", "Favorilerden çıkarıldı (yerel olarak)", "Sevimlilardan olib tashlandi (mahalliy)"));
            return;
        }

        try
        {
            var synced = await _catalogApi
                .SetProductFavoriteAsync(product.Id, newState)
                .ConfigureAwait(true);
            if (synced)
            {
                _auditDb?.LogFavorite(product.Id, newState);
                _prompts?.ShowToast(
                    newState
                        ? Tr.T("Добавлено в избранное на сайте", "Сайттагы тандалмаларга кошулду",
                            "Added to favorites on the website", "Web sitesindeki favorilere eklendi", "Saytdagi sevimlilarga qo'shildi")
                        : Tr.T("Убрано из избранного на сайте", "Сайттагы тандалмалардан алынды",
                            "Removed from favorites on the website", "Web sitesindeki favorilerden çıkarıldı", "Saytdagi sevimlilardan olib tashlandi"));
            }
            else
            {
                _prompts?.ShowToast(Tr.T("Избранное сохранено локально (сайт не ответил)",
                    "Тандалмалар ушул кассада сакталды (сайт жооп берген жок)",
                    "Favorites saved locally (the website didn't respond)",
                    "Favoriler yerel olarak kaydedildi (web sitesi yanıt vermedi)",
                    "Sevimlilar mahalliy saqlandi (sayt javob bermadi)"), isWarning: true);
            }
        }
        catch (ApiException ex)
        {
            _prompts?.ShowToast(Tr.T($"Синхронизация избранного: {ServerOutageMonitor.UserText(ex)}", $"Тандалмаларды шайкештирүү: {ServerOutageMonitor.UserText(ex)}",
                $"Favorites sync: {ServerOutageMonitor.UserText(ex)}", $"Favori senkronizasyonu: {ServerOutageMonitor.UserText(ex)}", $"Sevimlilarni sinxronlash: {ServerOutageMonitor.UserText(ex)}"), isWarning: true);
        }
        catch (HttpRequestException)
        {
            _prompts?.ShowToast(Tr.T("Избранное сохранено локально (нет сети)",
                "Тандалмалар ушул кассада сакталды (тармак жок)",
                "Favorites saved locally (no network)",
                "Favoriler yerel olarak kaydedildi (ağ yok)",
                "Sevimlilar mahalliy saqlandi (tarmoq yo'q)"), isWarning: true);
        }
    }

    // 2026-10-28: итог последней синхронизации (true — данные свежие с сервера или аккаунт автономный) — читает ForceRefreshAsync.
    private volatile bool _lastSyncOk;

    /// <summary>Итог кнопки «Обновить»: Online — сервер ответил (данные свежие), Total — товаров в каталоге, Changed — у скольких
    /// изменилась цена/остаток или товар появился/исчез.</summary>
    public readonly record struct RefreshResult(bool Online, int Total, int Changed);

    /// <summary>2026-10-28, просьба владельца «кнопка "Обновить" во всех видах кассы»: та же полная синхронизация каталога, что у
    /// <see cref="RefreshCatalogCommand"/>, но с итогом (сколько товаров, что изменилось). Корзина и цены строк чека не трогаются —
    /// обновляются только плитки каталога.</summary>
    public async Task<RefreshResult> ForceRefreshAsync()
    {
        var before = new Dictionary<string, (string Price, double Qty)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in _allProducts)
            before.TryAdd(p.Id ?? "", (p.PriceLine ?? "", p.Quantity));

        _lastSyncOk = false;
        await RefreshCatalogAsync(); // без ConfigureAwait(false): продолжение — снова в UI-потоке

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changed = 0;
        foreach (var p in _allProducts)
        {
            var id = p.Id ?? "";
            if (!seen.Add(id))
                continue;
            if (!before.TryGetValue(id, out var old) || old.Price != (p.PriceLine ?? "") || Math.Abs(old.Qty - p.Quantity) > 0.0005)
                changed++;
        }
        changed += before.Keys.Count(k => !seen.Contains(k));
        return new RefreshResult(_lastSyncOk, _allProducts.Count, changed);
    }

    /// <summary>2026-11-07 (живой тест, Б-П2): «Обновить каталог сейчас» — быстро, без полной загрузки: лента изменений + сверка последних изменённых товаров (секунды вместо ~80 с).
    /// null — быстрый путь невозможен (нет связи, ленты нет, идёт полная загрузка) — тогда нужно обычное <see cref="ForceRefreshAsync"/>. Total — товаров в каталоге, Changed — исправлено.</summary>
    public async Task<RefreshResult?> QuickRefreshAsync()
    {
        var result = await _catalogCache.QuickRefreshAsync().ConfigureAwait(false);
        if (result is not { Success: true })
            return null;
        return new RefreshResult(true, _allProducts.Count, result.Added + result.Changed + result.Deleted);
    }

    /// <summary>2026-10-28: есть ли товар с горячей клавишей группы (F1–F12) — F5 «Обновить» не должна отнимать клавишу у группы товаров.</summary>
    public bool HasProductsInHotkeyGroup(string group) =>
        _allProducts.Any(p => string.Equals(p.HotkeyGroup ?? "", group, StringComparison.OrdinalIgnoreCase));

    private static int _activeLoads;

    /// <summary>2026-11-21: сколько фоновых загрузок/перечитываний каталога сейчас идёт (по всем окнам кассы). Нужно сквозным тестам окон: закрытое окно кассы ещё долго
    /// догружает каталог и переписывает общий список товаров — следующему тесту надо дождаться нуля, прежде чем класть туда свои товары (в программе не используется).</summary>
    public static int ActiveLoads => Volatile.Read(ref _activeLoads);

    private async Task RefreshCatalogAsync()
    {
        Interlocked.Increment(ref _activeLoads);
        try
        {
            await RefreshCatalogCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _activeLoads);
        }
    }

    private async Task RefreshCatalogCoreAsync()
    {
        await _dispatcher.InvokeAsync(() => IsLoading = true).ConfigureAwait(false);

        try
        {
            // 1) Мгновенно показываем SQLite.
            // 2026-09-14, живой баг "очень долгая загрузка кассы, каталог товаров" — на большом
            // каталоге (десятки тысяч товаров) первый прогрев in-memory кэша из SQLite — это
            // полный SELECT таблицы + конструирование тайлов, реально несколько секунд (см.
            // LocalProductRepository.EnsureCacheReady). TryLoadFromDatabase раньше вызывался
            // здесь СИНХРОННО, до первого настоящего await с ConfigureAwait(false) — на старте
            // кассы (RefreshCatalogCommand.Execute вызывается напрямую, не через await, из
            // MainWindowViewModel.InitializeAsync) это означало, что несколько секунд блокирующей
            // работы с SQLite могли выполниться прямо в UI-потоке, подвешивая окно кассы вместо
            // того, чтобы просто показать индикатор загрузки. Task.Run гарантирует, что эта
            // работа всегда идёт в фоне, независимо от того, откуда вызван этот метод.
            var loadedFromDb = await Task.Run(() => _catalogCache.TryLoadFromDatabase()).ConfigureAwait(false);
            var localProducts = _catalogCache.GetProducts().ToList();

            // 2026-09-12: автономный (офлайн, без NurCRM) режим никогда не обращается в сеть —
            // ни сама проверка "онлайн ли мы" (IsOnlineAsync — реальный сетевой запрос), ни
            // попытка синхронизации не должны выполняться. Раньше эта проверка иногда всё
            // равно отвечала "да, есть интернет" (на ПК физически есть сеть, автономный режим
            // просто её не использует), из-за чего касса шла дальше в SyncCatalogFullAsync,
            // та неизбежно проваливалась, и кассир видел вводящее в заблуждение "Сервер
            // недоступен… Нет подключения" под уже показанным баннером "Автономный режим".
            if (OfflineModeHelper.UseLocalOperations)
            {
                // 2026-09-12: жёлтый ПРЕДУПРЕЖДАЮЩИЙ баннер уместен для обычного (временно
                // недоступного NurCRM) офлайна — там кассиру важно видеть, что что-то не так.
                // Для настоящего автономного аккаунта (IsCurrentSessionAutonomous) это не
                // авария, а штатный, единственно возможный режим работы — кассир прямо попросил
                // не показывать предупреждение вовсе, каталог должен выглядеть как обычно.
                var isTrueAutonomous = _autonomous?.IsCurrentSessionAutonomous == true;
                _lastSyncOk = isTrueAutonomous; // 2026-10-28: для кнопки «Обновить» — автономный аккаунт штатно без сети, это не «нет связи»
                await _dispatcher.InvokeAsync(() =>
                {
                    PublishProducts(localProducts);
                    IsOfflineBannerVisible = !isTrueAutonomous && !SessionExpiryMonitor.IsExpired; // 2026-11-06 (В-9): сессия потеряна — одна плашка «Войдите снова» в строке состояния
                    StatusText = localProducts.Count == 0
                        ? Tr.T("Каталог пуст. Добавьте товар в Складе.", "Каталог бош. «Кампа» бөлүмүндө товар кошуңуз.",
                            "The catalog is empty. Add products in the “Warehouse” section.", "Katalog boş. Depo bölümünden ürün ekleyin.",
                            "Katalog bo'sh. Mahsulotni «Ombor» bo'limida qo'shing.")
                        : isTrueAutonomous
                            ? Tr.T($"Товаров: {localProducts.Count}", $"Товарлар: {localProducts.Count}", $"Products: {localProducts.Count}", $"Ürün: {localProducts.Count}", $"Mahsulotlar: {localProducts.Count}")
                            : "";
                }).ConfigureAwait(false);
                return;
            }

            await _dispatcher.InvokeAsync(() =>
            {
                PublishProducts(localProducts);
                if (localProducts.Count > 0)
                {
                    StatusText = Tr.T($"Каталог из локальной БД ({localProducts.Count}). Проверка обновлений…",
                        $"Каталог локалдык базадан ({localProducts.Count}). Жаңыртуулар текшерилүүдө…",
                        $"Catalog from the local database ({localProducts.Count}). Checking for updates…",
                        $"Katalog yerel veritabanından ({localProducts.Count}). Güncellemeler kontrol ediliyor…",
                        $"Katalog mahalliy bazadan ({localProducts.Count}). Yangilanishlar tekshirilmoqda…");
                    IsOfflineBannerVisible = false;
                }
                else
                {
                    StatusText = Tr.T("Локальный каталог пуст. Загрузка с сервера…", "Локалдык каталог бош. Серверден жүктөлүүдө…",
                        "The local catalog is empty. Loading from the server…", "Yerel katalog boş. Sunucudan yükleniyor…",
                        "Mahalliy katalog bo'sh. Serverdan yuklanmoqda…");
                }
            }).ConfigureAwait(false);

            var online = await IsOnlineAsync().ConfigureAwait(false);
            if (!online)
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    IsOfflineBannerVisible = !SessionExpiryMonitor.IsExpired; // 2026-11-06 (В-9)
                    _offlineStatusNext = true;
                    StatusText = localProducts.Count > 0
                        ? Tr.T($"Работа в автономном режиме (из локальной БД). Товаров: {localProducts.Count}.",
                            $"Офлайн режимде иштөө (локалдык базадан). Товарлар: {localProducts.Count}.",
                            $"Working offline (from local database). Products: {localProducts.Count}.",
                            $"Çevrimdışı çalışılıyor (yerel veritabanından). Ürün: {localProducts.Count}.",
                            $"Oflayn rejimda ishlash (mahalliy bazadan). Mahsulotlar: {localProducts.Count}.")
                        : Tr.T("Нет подключения и локальный каталог пуст. Проверьте сеть и нажмите «Обновить».",
                            "Байланыш жок жана локалдык каталог бош. Тармакты текшерип, «Жаңылоо» баскычын басыңыз.",
                            "No connection and the local catalog is empty. Check the network and click “Refresh”.",
                            "Bağlantı yok ve yerel katalog boş. Ağı kontrol edip «Yenile» düğmesine tıklayın.",
                            "Aloqa yo'q va mahalliy katalog bo'sh. Tarmoqni tekshiring va «Yangilash» tugmasini bosing.");
                }).ConfigureAwait(false);
                return;
            }

            // 2) Сеть доступна — синхронизация с API + upsert в SQLite.
            await _dispatcher.InvokeAsync(() =>
                StatusText = localProducts.Count > 0
                    ? Tr.T("Синхронизация каталога с сервером…", "Каталог сервер менен шайкештирилүүдө…",
                        "Syncing the catalog with the server…", "Katalog sunucuyla senkronize ediliyor…",
                        "Katalog server bilan sinxronlanmoqda…")
                    : Tr.T("Загрузка каталога с сервера…", "Каталог серверден жүктөлүүдө…",
                        "Loading the catalog from the server…", "Katalog sunucudan yükleniyor…",
                        "Katalog serverdan yuklanmoqda…")).ConfigureAwait(false);

            // 2026-10-30 (холодный старт на 16 тыс.): каталог пуст — «Загружаем каталог: 4 200 из 16 000 · ~1 мин»; загруженная часть уже
            // на плитках, в поиске и скане (AvaloniaCatalogCacheService.ColdStartPageHandler).
            Action<int, int?>? coldProgress = null;
            if (localProducts.Count == 0)
            {
                var started = DateTime.UtcNow;
                coldProgress = (loaded, total) => _dispatcher.Post(() =>
                {
                    var eta = "";
                    var elapsed = (DateTime.UtcNow - started).TotalSeconds;
                    if (total is > 0 && loaded > 0 && loaded < total && elapsed > 1)
                    {
                        var left = (total.Value - loaded) * elapsed / loaded;
                        eta = left < 60 ? $" · ~{Math.Max(5, (int)Math.Ceiling(left / 5) * 5)} " + Tr.T("с", "сек", "s", "sn", "s")
                            : $" · ~{(int)Math.Ceiling(left / 60)} " + Tr.T("мин", "мүн", "min", "dk", "daq");
                    }

                    StatusText = total is > 0
                        ? Tr.T($"Загружаем каталог: {loaded:N0} из {total:N0}{eta}. Можно продавать по скану.", $"Каталог жүктөлүүдө: {total:N0} ичинен {loaded:N0}{eta}. Скан менен сатууга болот.",
                            $"Loading the catalog: {loaded:N0} of {total:N0}{eta}. You can already sell by scanning.", $"Katalog yükleniyor: {loaded:N0} / {total:N0}{eta}. Tarayarak satış yapılabilir.",
                            $"Katalog yuklanmoqda: {total:N0} tadan {loaded:N0}{eta}. Skaner bilan sotish mumkin.")
                        : Tr.T($"Загружаем каталог: {loaded:N0}…", $"Каталог жүктөлүүдө: {loaded:N0}…", $"Loading the catalog: {loaded:N0}…", $"Katalog yükleniyor: {loaded:N0}…", $"Katalog yuklanmoqda: {loaded:N0}…");
                });
                CatalogApiService.FullLoadProgress += coldProgress;
            }

            CatalogSyncResult syncResult;
            var refreshStartedUtc = DateTime.UtcNow;
            try
            {
                syncResult = await _catalogCache.SyncCatalogFullAsync().ConfigureAwait(false);
            }
            finally
            {
                if (coldProgress is not null)
                    CatalogApiService.FullLoadProgress -= coldProgress;
            }

            _lastSyncOk = syncResult.Success; // 2026-10-28: итог для кнопки «Обновить» (ForceRefreshAsync)
            _catalogCache.TryLoadFromDatabase();
            var products = _catalogCache.GetProducts().ToList();

            await _dispatcher.InvokeAsync(() =>
            {
                PublishProducts(products);

                if (syncResult.Success)
                {
                    IsOfflineBannerVisible = false;
                    // 2026-11-06 (Д4-07): «Каталог обновлён» — служебная строка (в подсказку значка «Онлайн»), «Каталог пуст» — обычная (её видно).
                    // 2026-11-21 (жалоба магазина «синхронизация склада не загружает все товары»): сервер сообщил «всего M», а пришло меньше — это не «каталог обновлён»,
                    // а видимое предупреждение «Загружено N из M» (кнопка «Обновить» качает каталог заново). Докачка с середины и свежесть отчёта проверяются.
                    if (products.Count > 0 && CatalogApiService.LastFullLoadReport is { Resumed: false, Total: > 0 } rep
                        && rep.AtUtc >= refreshStartedUtc && rep.Seen < rep.Total)
                        StatusText = Tr.T($"Загружено {rep.Seen:N0} из {rep.Total:N0} товаров — часть товаров не пришла с сервера. Нажмите «Обновить каталог».",
                            $"{rep.Total:N0} товардун {rep.Seen:N0} жүктөлдү — бир бөлүгү серверден келген жок. «Каталогду жаңылоо» баскычын басыңыз.",
                            $"Loaded {rep.Seen:N0} of {rep.Total:N0} products — some did not arrive from the server. Press “Refresh catalog”.",
                            $"{rep.Total:N0} üründen {rep.Seen:N0} yüklendi — bir kısmı sunucudan gelmedi. «Kataloğu yenile»ye basın.",
                            $"{rep.Total:N0} mahsulotdan {rep.Seen:N0} yuklandi — bir qismi serverdan kelmadi. «Katalogni yangilash»ni bosing.");
                    else if (products.Count > 0)
                        SetRoutineStatus(Tr.T($"Каталог обновлён. Товаров: {products.Count}.", $"Каталог жаңыртылды. Товарлар: {products.Count}.", $"Catalog updated. Products: {products.Count}.", $"Katalog güncellendi. Ürün: {products.Count}.", $"Katalog yangilandi. Mahsulotlar: {products.Count}."));
                    else
                        StatusText = Tr.T("Каталог пуст. Добавьте товар в свой каталог.", "Каталог бош. Каталогуңузга товар кошуңуз.", "The catalog is empty. Add products to your catalog.", "Katalog boş. Kataloğunuza ürün ekleyin.", "Katalog bo'sh. Katalogingizga mahsulot qo'shing.");
                }
                else
                {
                    IsOfflineBannerVisible = products.Count > 0;
                    _offlineStatusNext = true;
                    StatusText = products.Count > 0
                        ? Tr.T($"Сервер недоступен — показан локальный каталог ({products.Count}). {syncResult.ErrorMessage}",
                            $"Сервер жеткиликсиз — локалдык каталог көрсөтүлдү ({products.Count}). {syncResult.ErrorMessage}",
                            $"Server unavailable — showing the local catalog ({products.Count}). {syncResult.ErrorMessage}",
                            $"Sunucuya ulaşılamıyor — yerel katalog gösteriliyor ({products.Count}). {syncResult.ErrorMessage}",
                            $"Server mavjud emas — mahalliy katalog ko'rsatilmoqda ({products.Count}). {syncResult.ErrorMessage}")
                        : syncResult.ErrorMessage ?? Tr.T("Не удалось загрузить каталог.", "Каталогду жүктөө мүмкүн болгон жок.",
                            "Could not load the catalog.", "Katalog yüklenemedi.", "Katalogni yuklab bo'lmadi.");
                }
            }).ConfigureAwait(false);

            PosLogger.Log(
                $"CATALOG refresh done: localWas={loadedFromDb}, online={online}, " +
                $"success={syncResult.Success}, count={products.Count}",
                "CATALOG");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CATALOG refresh failed: {ex}", "CATALOG");
            await _dispatcher.InvokeAsync(() =>
            {
                IsOfflineBannerVisible = _allProducts.Count > 0;
                _offlineStatusNext = true;
                StatusText = _allProducts.Count > 0
                    ? Tr.T($"Ошибка синхронизации — показан локальный каталог ({_allProducts.Count}).",
                        $"Шайкештирүү катасы — локалдык каталог көрсөтүлдү ({_allProducts.Count}).",
                        $"Sync error — showing the local catalog ({_allProducts.Count}).",
                        $"Senkronizasyon hatası — yerel katalog gösteriliyor ({_allProducts.Count}).",
                        $"Sinxronlash xatosi — mahalliy katalog ko'rsatilmoqda ({_allProducts.Count}).")
                    : Tr.T("Ошибка загрузки каталога.", "Каталогду жүктөөдө ката кетти.",
                        "Error loading the catalog.", "Katalog yüklenirken hata oluştu.", "Katalogni yuklashda xato.");
            }).ConfigureAwait(false);
        }
        finally
        {
            await _dispatcher.InvokeAsync(() => IsLoading = false).ConfigureAwait(false);
        }
    }

    /// <summary>Избранные товары для быстрого добавления в раскладке «1С» (2026-09-07): в ней нет
    /// каталога плитками (товар добавляется сканером), поэтому избранное — единственный способ
    /// пробить товар без штрих-кода (весовые, штучные без кода). Пересобирается при каждой
    /// публикации каталога и при переключении звёздочки.</summary>
    public ObservableCollection<CatalogProductTileVm> FavoriteProducts { get; } = new();

    public bool HasFavorites => FavoriteProducts.Count > 0;

    private void RefreshFavorites()
    {
        _lastFiltered = null; // 2026-11-21: избранные идут первыми в порядке отбора — запомненный порядок страниц устарел
        FavoriteProducts.Clear();
        var noBarcodeFirst = UserPreferences.Instance.CatalogNoBarcodeFirst; // 2026-11-21: в «1С» избранное — единственный способ пробить хлеб без кода, он стоит первым
        foreach (var product in _allProducts
                     .Where(p => p.IsFavorite)
                     .OrderBy(p => noBarcodeFirst && p.HasNoFactoryBarcode ? 0 : 1)
                     .ThenBy(p => p.Title, StringComparer.CurrentCultureIgnoreCase)
                     .Take(30))
        {
            FavoriteProducts.Add(product);
        }

        OnPropertyChanged(nameof(HasFavorites));
    }

    private bool _republishing;

    /// <summary>Перечитать каталог из SQLite и перепубликовать плитки БЕЗ обращения к серверу
    /// (2026-09-07, оптимизация для слабых ПК): после каждой продажи касса делала полную
    /// синхронизацию с сервером (RefreshCatalogCommand) — скачивала весь каталог и пересоздавала
    /// все плитки; на больших каталогах это и было «подвисание после оплаты». Проданный остаток
    /// к этому моменту уже списан локально и записан в SQLite (StockSyncService.DecrementLocalStock),
    /// а изменения с сервера приходят фоновым sync'ом (SyncService → CatalogCacheService.CatalogChanged
    /// → OnCatalogChangedExternally → сюда же).</summary>
    public Task RepublishFromLocalAsync() => RepublishFromLocalAsync(keepPage: false);

    /// <param name="keepPage">2026-10-04, отчёт о производительности (п. 15): фоновая синхронизация
    /// каталога не сбрасывает кассира на первую страницу каталога — он мог листать третью.</param>
    private async Task RepublishFromLocalAsync(bool keepPage)
    {
        if (_republishing)
            return;

        _republishing = true;
        Interlocked.Increment(ref _activeLoads); // 2026-11-21: см. ActiveLoads
        try
        {
            // 2026-10-27, аудит С-25: чтение каталога из SQLite (после каждой продажи и фоновой синхронизации) шло на UI-потоке —
            // кассир видел подвисание после оплаты. Читаем в фоне, на UI-поток отдаём готовый список.
            // 2026-10-30 (оптимизация кассы, Б-дельта): после оплаты плитки в кэше — те же объекты (остаток правится на месте): копию списка
            // не делаем (LOH 117 КБ на 15 000), только пересчитываем отбор (остаток мог поменять фильтр «в наличии»).
            var known = _allProducts;
            var products = await Task.Run(() =>
            {
                _catalogCache.TryLoadFromDatabase();
                var current = _catalogCache.GetProducts();
                return SameTilesAs(known, current) ? null : current.ToList();
            }).ConfigureAwait(false);
            if (products is null)
            {
                // 2026-12-23 (аудит №3 кассы, п. 6, О-1): после каждой продажи и такта ленты полный отбор (15 тыс.: Where + сортировка, 40–250 мс) шёл на потоке интерфейса —
                // рывок сразу после оплаты. Теперь отбор считается в фоне, на поток интерфейса — только применение готового списка. Если за это время начался более новый
                // отбор (буква в поиске, вкладка) или сменился каталог — готовый результат не показываем: покажет тот, новый.
                var generation = Volatile.Read(ref _filterGeneration);
                var query = _searchText;
                var stamp = CatalogProductTileVm.FilterStateStamp; // 2026-12-24 (аудит №9, О-1)
                var filtered = known.Count < BackgroundFilterThreshold ? null : await Task.Run(() =>
                {
                    try
                    {
                        return ComputeFiltered(known, query);
                    }
                    catch (Exception ex)
                    {
                        PosLogger.Log($"CATALOG republish filter in background failed: {ex.GetType().Name}: {ex.Message}", "CATALOG");
                        return null;
                    }
                }).ConfigureAwait(false);
                await _dispatcher.InvokeAsync(() =>
                {
                    // 2026-12-24 (аудит кассы №9, О-1): пока отбор считался в фоне, UI-поток поменял остаток/избранное плиток — результат мог взять наполовину старое
                    // состояние (товар с остатком 0 при «только в наличии»). Тогда пересчитываем здесь же по текущему состоянию (ветка «как раньше» ниже).
                    if (filtered is not null && stamp != CatalogProductTileVm.FilterStateStamp)
                        filtered = null;
                    if (filtered is not null)
                    {
                        if (generation != Volatile.Read(ref _filterGeneration) || !ReferenceEquals(known, _allProducts)
                            || !string.Equals(query, _searchText, StringComparison.Ordinal))
                        {
                            RefreshFavorites();
                            return; // новее отбор уже идёт или каталог сменился — он и покажет
                        }
                        Interlocked.Increment(ref _filterGeneration); // устаревшие фоновые результаты в очереди отбрасываются
                        if (!keepPage)
                            ResetCurrentPage();
                        PublishFiltered(filtered);
                    }
                    else
                    {
                        // Маленький каталог (меньше порога) или фоновый отбор не удался — как раньше, сразу.
                        if (!keepPage)
                            ResetCurrentPage();
                        ApplyFilter();
                    }
                    RefreshFavorites();
                }).ConfigureAwait(false);
            }
            else
                await _dispatcher.InvokeAsync(() => PublishProducts(products, keepPage)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"CATALOG local republish failed: {ex}", "CATALOG");
        }
        finally
        {
            _republishing = false;
            Interlocked.Decrement(ref _activeLoads);
        }
    }

    private static bool SameTilesAs(IReadOnlyList<CatalogProductTileVm> a, IReadOnlyList<CatalogProductTileVm> b)
    {
        if (a.Count != b.Count)
            return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (!ReferenceEquals(a[i], b[i]))
                return false;
        }

        return true;
    }

    private void OnCatalogChangedExternally() => _ = RepublishFromLocalAsync(keepPage: true);

    private void PublishProducts(List<CatalogProductTileVm> products, bool keepPage = false)
    {
        // 2026-11-13 (Л-10): учебные товары демо-магазина (Id «demo-N», только в памяти) — только пока включён и демо-набор, и учебный режим:
        // вне учебного режима продажа такого товара ушла бы на сервер, поэтому «демо без учебного режима» плиток не показывает.
        if (DemoStoreCatalog.IsVisible)
            products = products.Concat(DemoStoreCatalog.BuildTiles()).ToList();
        _allProducts = products;
        if (!keepPage)
            ResetCurrentPage();
        ApplyFilter();
        ProductCountText = Tr.T($"Товаров: {_allProducts.Count}", $"Товарлар: {_allProducts.Count}", $"Products: {_allProducts.Count}", $"Ürün: {_allProducts.Count}", $"Mahsulotlar: {_allProducts.Count}");
        RefreshFavorites();
    }

    private async Task<bool> IsOnlineAsync()
    {
        try
        {
            return await _connectivity.IsOnlineAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Connectivity check failed: {ex}", "NETWORK");
            return false;
        }
    }

    private void ApplyFilter()
    {
        Interlocked.Increment(ref _filterGeneration); // 2026-11-06 (шаг 8): готовые фоновые результаты прежнего отбора больше не показываем
        PublishFiltered(ComputeFiltered(_allProducts, _searchText));
    }

    /// <summary>Отбор и порядок плиток по тексту поиска, вкладке и фильтрам. Ничего не меняет в окне — можно считать в фоне (2026-11-06, шаг 8).</summary>
    private List<CatalogProductTileVm> ComputeFiltered(List<CatalogProductTileVm> allProducts, string searchText)
    {
        var query = searchText.Trim();
        // Активный поиск (2+ символа) ищет по всему каталогу независимо от выбранной вкладки
        // (Весовые/Штучные/...) — кассиру не нужно гадать, в какой вкладке искать товар.
        var isActiveSearch = query.Length >= 2;
        // 2026-10-06, владелец: «касса не видит товары на складе — при сканере говорит нет». Скан этикетки размера
        // в поле поиска находил пустоту: искался только штрихкод самого товара. Штрихкод размера — товар этого размера
        // (окно добавления сразу возьмёт этот размер, см. MainWindow.AddProductFromCatalogAsync).
        // В «Продуктах» не ищем (владелец: «не трогай продуктовый»).
        var variantProductId = query.Length >= 4 && MarketSpheres.IsClothing ? VariantBarcodeIndex.ProductIdFor(query) : null;
        // 2026-10-29: единый поиск SearchMatch — слова в любом порядке, ё=е; если как набрано ничего нет — «Asu»↔«Асу»↔«фыг» (раскладка/транслит).
        var sq = SearchMatch.Prepare(query);
        var partQuery = isActiveSearch ? PartQuery(query) : ""; // 2026-11-20 (АЗ3): только сфера «Автозапчасти» и запрос, похожий на номер
        // 2026-11-21 (просьба владельца): без поиска товары без заводского штрихкода (хлеб и т. п.) стоят первыми; при поиске порядок — по совпадению, правило не действует.
        NoFactoryBarcodes.Refresh(); // отметки из облака / настроек
        NoFactoryBarcodes.ResolvePending(allProducts); // товары с кодом нашего генератора получают отметку
        var noBarcodeFirst = !isActiveSearch && UserPreferences.Instance.CatalogNoBarcodeFirst;
        // 2026-11-28 (модуль «PLU весовых товаров в каталоге»): включён, и в поиск введено число до 5 цифр — весовой товар с таким PLU находится (в том числе «05» → PLU 5) и стоит первым.
        // Выключен или запрос не число (штрихкод из 8+ цифр, название, артикул) — pluQuery = null, поиск и порядок ровно прежние.
        var pluQuery = isActiveSearch && PluCatalogFeature.IsAvailable ? PluCatalogRules.ParseQuery(query) : null;
        // 2026-11-27 (владелец: «добавь линии, разделение по категориям»): без поиска товары идут группами по категориям («Без категории» — последней),
        // внутри группы — прежний порядок. При поиске, в «Избранных» и внутри одной категории группировки нет (см. GroupingWanted).
        var grouped = GroupingWanted(allProducts, searchText);
        List<CatalogProductTileVm> Build(bool fuzzy) => allProducts
            .Where(p => isActiveSearch || MatchesTab(p))
            .Where(p => MatchesSearch(p, query, sq, fuzzy, partQuery)
                        || (variantProductId != null && string.Equals(p.Id, variantProductId, StringComparison.OrdinalIgnoreCase))
                        || (pluQuery is { } pluFind && PluCatalogRules.MatchesExact(p, pluFind)))
            // 2026-11-27 (владелец: «если в фильтре в каталоге… при поиске находить товар независимо от фильтра»): как вкладки и категория «Базара», фильтр окна «Фильтр» и группа быстрых клавиш при поиске (2+ символа) не действуют.
            .Where(p => isActiveSearch || MatchesAdvancedFilter(p))
            .Where(p => isActiveSearch || MatchesHotkeyGroup(p))
            .Where(p => isActiveSearch || MatchesBazaarCategory(p)) // 2026-11-21 («Базар», плитки категорий): открытая категория; поиск идёт по всему каталогу
            // 2026-11-20 (АЗ3): точный номер — в начало, потом начало номера и вхождение; при равенстве — в наличии, оригинал → аналог → Б/У. Без номера порядок прежний (ключ 0).
            .OrderBy(p => grouped ? CatalogCategoryGrouping.GroupRank(p) : 0)
            .ThenBy(p => grouped ? CatalogCategoryGrouping.KeyOf(p) : "", StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => pluQuery is { } pluFirst && PluCatalogRules.MatchesExact(p, pluFirst) ? 0 : 1) // 2026-11-28: точный PLU весового товара — первым (без модуля всегда 1)
            .ThenBy(p => partQuery.Length > 0 ? PartRank(p, partQuery) : 0)
            .ThenBy(p => partQuery.Length > 0 && p.Quantity <= 0 ? 1 : 0)
            .ThenBy(p => partQuery.Length > 0 ? PartStateOrder(p) : 0)
            .ThenBy(p => noBarcodeFirst && p.HasNoFactoryBarcode ? 0 : 1) // 2026-11-21: внутри группы — прежний порядок (избранные → название)
            // 2026-10-29 (приёмка 1.17.64, В-4): при поиске сначала названия, где слово запроса — начало слова («Asu» → «Асу…»), потом где внутри, потом остальные.
            .ThenBy(p => isActiveSearch && !sq.IsEmpty ? sq.TitleRank(p.Title) : 0)
            .ThenByDescending(p => p.IsFavorite)
            // 2026-10-30 (оптимизация кассы, Б6): сортировка по названию через OrdinalIgnoreCase — на 15 000 товаров 16 мс вместо 52 (CurrentCultureIgnoreCase), без
            // выделений на сравнение. Порядок «избранные → название» тот же; отличие только у редких «Ё…» и знаков препинания в начале названия.
            .ThenBy(p => p.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var filtered = Build(false);
        if (filtered.Count == 0 && isActiveSearch && !sq.IsEmpty)
            filtered = Build(true);
        return filtered;
    }

    private void PublishFiltered(List<CatalogProductTileVm> filtered)
    {
        _filterPending = false; // 2026-11-21: отбор по текущему запросу готов
        _lastFiltered = filtered;
        _lastFilteredAll = _allProducts;
        _lastFilteredGeneration = Volatile.Read(ref _filterGeneration);
        _filteredProductCount = filtered.Count;
        OnPropertyChanged(nameof(ShowPager));
        // 2026-11-27: страницы с учётом заголовков категорий (CatalogCategoryGrouping.PageStarts) — считаются один раз на отбор, смена страницы берёт готовые.
        var grouped = GroupingWanted(_allProducts, _searchText);
        if (!ReferenceEquals(_pagedFor, filtered) || _pagedGrouped != grouped || _pagedSize != PageSize)
        {
            _pageStarts = CatalogCategoryGrouping.PageStarts(filtered, PageSize, grouped);
            _groupCounts = grouped ? CatalogCategoryGrouping.CountByGroup(filtered) : null;
            _pagedFor = filtered;
            _pagedGrouped = grouped;
            _pagedSize = PageSize;
        }
        _groupedPrefSeen = UserPreferences.Instance.CatalogGroupByCategory;
        TotalPages = Math.Max(1, _pageStarts.Count);
        if (CurrentPage > TotalPages)
            CurrentPage = TotalPages;

        // 2026-10-04, отчёт о производительности (п. 15): видимые плитки правим на месте — меняются только
        // те, что стали другими объектами (изменённые товары после синхронизации); остальные не
        // перерисовываются. Раньше страница каждый раз очищалась и строилась заново.
        var pageStart = Math.Min(_pageStarts[Math.Min(CurrentPage, _pageStarts.Count) - 1], filtered.Count);
        var pageEnd = CurrentPage < _pageStarts.Count ? _pageStarts[CurrentPage] : filtered.Count;
        var pageItems = filtered.GetRange(pageStart, Math.Max(0, pageEnd - pageStart));
        // 2026-12-03 (жалоба «микрофризы при поиске»): и когда товаров на странице стало больше или меньше, общие места правим заменой, а лишние снимаем или
        // добавляем с конца — список кассы переиспользует готовые плитки (RecyclingListBox). Раньше при другом числе товаров страница очищалась и строилась заново.
        var common = Math.Min(Products.Count, pageItems.Count);
        for (var i = 0; i < common; i++)
        {
            if (!ReferenceEquals(Products[i], pageItems[i]))
                Products[i] = pageItems[i];
        }
        while (Products.Count > pageItems.Count)
            Products.RemoveAt(Products.Count - 1);
        for (var i = Products.Count; i < pageItems.Count; i++)
            Products.Add(pageItems[i]);

        ProductCountText = _filteredProductCount == _allProducts.Count
            ? Tr.T($"Товаров: {_allProducts.Count}", $"Товарлар: {_allProducts.Count}", $"Products: {_allProducts.Count}", $"Ürün: {_allProducts.Count}", $"Mahsulotlar: {_allProducts.Count}")
            : Tr.T($"Показано: {_filteredProductCount} из {_allProducts.Count}", $"Көрсөтүлдү: {_filteredProductCount} / {_allProducts.Count}",
                $"Showing {_filteredProductCount} of {_allProducts.Count}", $"Gösterilen: {_filteredProductCount} / {_allProducts.Count}",
                $"Ko'rsatilgan: {_filteredProductCount} / {_allProducts.Count}");

        RebuildPagerEntries();
        IsGroupedByCategory = grouped;
        CategoryGroupsVersion++; // 2026-11-27: панель плиток перерисовывает заголовки (счётчики, язык «Без категории»)
        // 2026-10-20 (К9): текст пустого каталога зависит от поиска/вкладки/фильтра — после каждого отбора.
        RaiseEmptyState();
        RebuildBazaarCategoryTiles(); // 2026-11-21 («Базар», плитки категорий): плитки и что показывать — после каждого отбора
        MaybeSearchOnServer(); // 2026-11-21: ничего не нашли у себя — спросить сервер
    }

    // ── 2026-11-27: разделение каталога по категориям ─────────────────────────────────────────────────────────────
    private List<int> _pageStarts = [0];
    private Dictionary<string, int>? _groupCounts;
    private List<CatalogProductTileVm>? _pagedFor;
    private bool _pagedGrouped;
    private int _pagedSize;
    private bool _groupedPrefSeen = UserPreferences.Instance.CatalogGroupByCategory;
    private bool _isGroupedByCategory;
    private int _categoryGroupsVersion;

    private sealed record CategoriesProbe(List<CatalogProductTileVm> For, bool Several);
    private volatile CategoriesProbe? _categoriesProbe;

    /// <summary>Каталог показан группами по категориям (над группой — линия и заголовок). Читает панель плиток (CatalogGroupedPanel).</summary>
    public bool IsGroupedByCategory
    {
        get => _isGroupedByCategory;
        private set => SetProperty(ref _isGroupedByCategory, value);
    }

    /// <summary>Растёт после каждого отбора — панель плиток перерисовывает заголовки (счётчики групп, язык).</summary>
    public int CategoryGroupsVersion
    {
        get => _categoryGroupsVersion;
        private set => SetProperty(ref _categoryGroupsVersion, value);
    }

    /// <summary>2026-12-11 (просьба владельца «в каталоге сделай возможным отключение показа по категориям»): та же настройка, что «Настройки → Экран → Разделять каталог по категориям».
    /// Отметка пункта «По категориям» в меню вида каталога.</summary>
    public bool GroupByCategoryOn => UserPreferences.Instance.CatalogGroupByCategory;

    public string GroupByCategoryLabel => Tr.T("По категориям", "Категориялар боюнча", "By category", "Kategoriye göre", "Kategoriyalar bo'yicha");

    public string GroupByCategoryTip => Tr.T("Показывать товары группами по категориям (с заголовками) или одним списком",
        "Товарларды категориялар боюнча топтоп (аталыштары менен) же бир тизме катары көрсөтүү",
        "Show products in category groups (with headings) or as one list",
        "Ürünleri kategori gruplarıyla (başlıklarla) veya tek liste olarak göster",
        "Mahsulotlarni kategoriyalar bo'yicha guruhlab (sarlavhalar bilan) yoki bitta ro'yxat qilib ko'rsatish");

    /// <summary>2026-12-11: переключатель из меню вида — меняет и сохраняет настройку; каталог пересобирает событие CatalogGroupByCategoryChanged (как в «Настройки → Экран»).</summary>
    public void ToggleGroupByCategory() => UserPreferences.SetCatalogGroupByCategory(!UserPreferences.Instance.CatalogGroupByCategory);

    /// <summary>Начала страниц в текущем отборе (для тестов и отладки).</summary>
    public IReadOnlyList<int> PageStartIndexes => _pageStarts;

    /// <summary>Заголовок группы: название (или «Без категории») и сколько товаров этой категории в текущем отборе (на всех страницах).</summary>
    public (string Title, int Count) CategoryHeader(string? key)
    {
        var k = (key ?? "").Trim();
        var count = _groupCounts is { } counts && counts.TryGetValue(k, out var n) ? n : 0;
        return (CatalogCategoryGrouping.TitleOf(k), count);
    }

    /// <summary>Группировать ли отбор по категориям. Логика по умолчанию (2026-11-27):
    /// включено настройкой «Разделять каталог по категориям» (по умолчанию да) И в каталоге есть хотя бы две разные категории (у магазина без категорий — как раньше)
    /// И нет поиска по тексту (2+ символа: там порядок по совпадению важнее) И не выбрана одна категория (фильтр, плитки категорий «Базара»)
    /// И не включён вид «Избранные» в фильтре. Вкладки типа товара («Весовые», «Штучные»…) группируются внутри себя.</summary>
    private bool GroupingWanted(List<CatalogProductTileVm> allProducts, string searchText)
    {
        if (!UserPreferences.Instance.CatalogGroupByCategory || searchText.Trim().Length >= 2)
            return false;
        if (_advancedFilter is { } f && (!string.IsNullOrWhiteSpace(f.Category) || f.Kind == CatalogFilterViewModel.FavoriteProducts))
            return false;
        if (CategoryTilesMode && _bazaarCategory is not null)
            return false;
        var probe = _categoriesProbe;
        if (probe is null || !ReferenceEquals(probe.For, allProducts))
        {
            probe = new CategoriesProbe(allProducts, CatalogCategoryGrouping.HasSeveralCategories(allProducts));
            _categoriesProbe = probe;
        }

        return probe.Several;
    }

    private void GoToPage(int? page)
    {
        if (page is not int target || target < 1 || target > TotalPages || target == CurrentPage)
            return;

        CurrentPage = target;
        // 2026-11-21 (жалоба «зависание», оптимизация): смена страницы не меняет отбор — раньше каждый клик по странице заново отбирал и сортировал весь каталог
        // (на 15 000 товаров ~100+ мс на слабом ПК). Готовый отбор запоминается (PublishFiltered) и действует, пока отбор не пересчитан или избранное не менялось.
        if (_lastFiltered is { } cached && ReferenceEquals(_lastFilteredAll, _allProducts) && _lastFilteredGeneration == Volatile.Read(ref _filterGeneration))
            PublishFiltered(cached);
        else
            ApplyFilterInBackground(resetPage: false);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    // 2026-11-21: последний показанный отбор (весь список, не страница) — для смены страницы без нового отбора.
    private List<CatalogProductTileVm>? _lastFiltered;
    private List<CatalogProductTileVm>? _lastFilteredAll;
    private int _lastFilteredGeneration;

    private void ResetCurrentPage() => CurrentPage = 1;

    private int GetTabPage(int tabIndex) =>
        tabIndex >= 0 && tabIndex < _tabPages.Length ? _tabPages[tabIndex] : 1;

    private void SetTabPage(int tabIndex, int page)
    {
        if (tabIndex >= 0 && tabIndex < _tabPages.Length)
            _tabPages[tabIndex] = Math.Max(1, page);
    }

    private void RebuildPagerEntries()
    {
        PagerEntries.Clear();
        foreach (var entry in BuildPagerEntries(CurrentPage, TotalPages))
            PagerEntries.Add(entry);
    }

    private static IEnumerable<CatalogPagerEntry> BuildPagerEntries(int current, int total)
    {
        if (total <= MaxVisiblePagerButtons)
        {
            for (var page = 1; page <= total; page++)
                yield return CatalogPagerEntry.Page(page, page == current);
            yield break;
        }

        var pages = new SortedSet<int> { 1, total };
        for (var page = Math.Max(2, current - 2); page <= Math.Min(total - 1, current + 2); page++)
            pages.Add(page);

        var previous = 0;
        foreach (var page in pages)
        {
            if (previous > 0 && page - previous > 1)
                yield return CatalogPagerEntry.Ellipsis();

            yield return CatalogPagerEntry.Page(page, page == current);
            previous = page;
        }
    }

    private void RaisePagerCommandState()
    {
        (PreviousPageCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (NextPageCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (GoToPageCommand as RelayCommand<int?>)?.RaiseCanExecuteChanged();
    }

    private bool MatchesHotkeyGroup(CatalogProductTileVm product) =>
        string.IsNullOrEmpty(_hotkeyGroupFilter) ||
        string.Equals(product.HotkeyGroup ?? "", _hotkeyGroupFilter, StringComparison.OrdinalIgnoreCase);

    private bool MatchesTab(CatalogProductTileVm product) => _selectedTabIndex switch
    {
        1 => product.MustWeigh,
        2 => !product.MustWeigh,
        3 => product.HasPieceOption,
        4 => product.IsBundle,
        5 => product.IsService,
        _ => true,
    };

    private bool MatchesAdvancedFilter(CatalogProductTileVm product)
    {
        if (_advancedFilter is null)
            return true;

        var filter = _advancedFilter;
        if (!string.IsNullOrWhiteSpace(filter.SearchText) && !MatchesSearch(product, filter.SearchText))
            return false;
        if (filter.Kind == "Весовые" && !product.MustWeigh || filter.Kind == "Штучные" && product.MustWeigh)
            return false;
        if (filter.Kind == "Избранные" && !product.IsFavorite)
            return false;
        if (!string.IsNullOrWhiteSpace(filter.Category) &&
            !string.Equals(product.Category, filter.Category, StringComparison.CurrentCultureIgnoreCase))
            return false;
        if (!string.IsNullOrWhiteSpace(filter.Brand) &&
            !string.Equals(product.Brand, filter.Brand, StringComparison.CurrentCultureIgnoreCase))
            return false;
        var price = ParseProductPrice(product.PriceLine);
        if (filter.PriceMin.HasValue && price < filter.PriceMin.Value)
            return false;
        if (filter.PriceMax.HasValue && price > filter.PriceMax.Value)
            return false;
        return !filter.OnlyInStock || product.Quantity > 0;
    }

    private static double ParseProductPrice(string? value)
    {
        var match = Regex.Match(value ?? "", @"\d+(?:[\.,]\d+)?");
        return match.Success && double.TryParse(
            match.Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var price)
            ? price
            : 0;
    }

    // 2026-11-20 (ТЗ «Автозапчасти», АЗ3): у «Автозапчастей» база тоже grocery, но поиск по доп. штрихкодам нужен им (номера аналогов) — признак профиля, а не базы.
    private static bool IsGrocerySphere => !MarketSpheres.IsClothing && !MarketSpheres.IsServices && !MarketSpheres.IsAutoParts && !MarketSpheres.IsBazaar && !MarketSpheres.IsPharmacy; // 2026-11-20: «Базар» тоже на базе grocery, но «продуктовым» не считается; 2026-12-17: и «Аптека» (доп. штрихкоды упаковок производителей)

    /// <summary>2026-11-20 (АЗ3): нормализованный запрос-номер для сферы «Автозапчасти» («0 986-452 041» → «0986452041»); пусто — не номер или другая сфера.</summary>
    private static string PartQuery(string query)
    {
        if (!MarketSpheres.IsAutoParts)
            return "";
        // 2026-11-20 (живая проверка «Автозапчастей»): «Mann W 811/80», «Bosch 0 451 103 092» — клиент называет бренд и номер; слово-бренд (латиницей) отбрасываем,
        // раньше такой запрос не находил ни кросс-номер, ни артикул («Ничего не найдено»). Название по-русски («фильтр 123») номером не считается.
        var q = query;
        if (!NurMarketKassa.Core.Application.PartNumbers.LooksLikePart(q))
        {
            var stripped = NurMarketKassa.Core.Application.PartNumbers.StripBrand(q);
            var firstSpace = q.Trim().IndexOf(' ');
            if (stripped != q.Trim() && firstSpace > 0 && q.Trim()[..firstSpace].All(c => c < 128 && char.IsLetter(c)))
                q = stripped;
        }
        return NurMarketKassa.Core.Application.PartNumbers.LooksLikePart(q) ? NurMarketKassa.Core.Application.PartNumbers.Norm(q) : "";
    }

    /// <summary>Рейтинг товара по номеру: 0 — номер совпал целиком (артикул, каталожный, OEM, кросс), 1 — начало, 2 — внутри, 3 — не совпал.</summary>
    private static int PartRank(CatalogProductTileVm p, string partQuery) => p.PartRank(partQuery);

    /// <summary>Порядок в выдаче по номеру: в наличии выше, оригинал / OES выше аналога выше Б/У.</summary>
    private static int PartStateOrder(CatalogProductTileVm p) => (p.Part?.State) switch
    {
        "original" => 0, "oes" => 1, "aftermarket" => 2, "refurb" => 3, "used" => 4, _ => 5,
    };

    private static bool MatchesSearch(CatalogProductTileVm product, string query) =>
        MatchesSearch(product, query, SearchMatch.Prepare(query), false, PartQuery(query));

    private static bool MatchesSearch(CatalogProductTileVm product, string query, SearchQuery sq, bool fuzzy, string partQuery = "")
    {
        if (query.Length < 2)
            return true;

        var q = query.ToLowerInvariant();
        return (fuzzy ? sq.MatchesFuzzy(product.SearchKey) : sq.Matches(product.SearchKey))
               // 2026-11-20 (АЗ3): «Автозапчасти» — номер в любом написании (пробелы, дефисы, кириллица вместо латиницы) находит артикул, OEM и кросс-номера.
               || (partQuery.Length > 0 && PartRank(product, partQuery) < NurMarketKassa.Core.Application.PartNumbers.NoMatch)
               // 2026-12-17 (сфера «Аптека»): поиск по МНН — «парацетамол» находит все препараты с этим действующим веществом, как бы они ни назывались (вне «Аптеки» Drug = null).
               || (q.Length >= 2 && PharmacyRules.MatchesInn(product.Drug, q))
               // 2026-10-06: и доп. штрихкоды товара — скан упаковки с другим штрихкодом в поле поиска тоже находит товар.
               // (не в «Продуктах» — владелец: «главное не трогай продуктовый»)
               || (q.Length >= 4 && !IsGrocerySphere && (product.AlternateBarcodesRaw?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
               || product.Id.Contains(q, StringComparison.OrdinalIgnoreCase)
               || (product.Article?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
               || (product.Category?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
    }
}

/// <summary>
/// Вкладка фильтра каталога (все / весовые / штучные).
/// </summary>
public sealed class CatalogTabVm
{
    public CatalogTabVm(string title, string iconGlyph)
    {
        Title = title;
        IconGlyph = iconGlyph;
    }

    public string Title { get; }
    public string IconGlyph { get; }
}

public sealed class CatalogPagerEntry
{
    public CatalogPagerEntryKind Kind { get; init; }
    public int? PageNumber { get; init; }
    public bool IsCurrent { get; init; }
    public bool IsPage => Kind == CatalogPagerEntryKind.Page;
    public bool IsEllipsis => Kind == CatalogPagerEntryKind.Ellipsis;
    public string Display => IsEllipsis ? "…" : PageNumber?.ToString() ?? "";

    public static CatalogPagerEntry Page(int pageNumber, bool isCurrent) =>
        new() { Kind = CatalogPagerEntryKind.Page, PageNumber = pageNumber, IsCurrent = isCurrent };

    public static CatalogPagerEntry Ellipsis() =>
        new() { Kind = CatalogPagerEntryKind.Ellipsis };
}

public enum CatalogPagerEntryKind
{
    Page,
    Ellipsis,
}
