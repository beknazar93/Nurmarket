using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.ViewModels;
using CashOp = NurMarketKassa.Models.CashOperationModel;

namespace NurMarketKassa.AvaloniaHost.ViewModels;

public sealed class ShiftHistoryViewModel : INotifyPropertyChanged
{
    private const int ShiftPageSize = 10;
    private const int SummaryPageSize = 12;

    private readonly Window _owner;
    private bool _isLoading;
    private ShiftPage _activePage = ShiftPage.History;
    private ShiftModel? _selectedShift;
    private int _currentPage = 1;
    private int _summaryCurrentPage = 1;
    private DateTimeOffset? _filterDateFrom;
    private DateTimeOffset? _filterDateTo;
    private string _filterCashier = "Все кассиры";
    private string _filterOperationType = "Все типы";
    private List<CashOperationModel> _allFilteredOperations = new();

    public ShiftHistoryViewModel(Window owner)
    {
        _owner = owner;

        MinimizeCommand = new RelayCommand(() => _owner.WindowState = Avalonia.Controls.WindowState.Minimized);
        CloseCommand = new RelayCommand(() => _owner.Close());
        ShowHistoryCommand = new RelayCommand(() => ActivePage = ShiftPage.History);
        ShowSummaryCommand = new RelayCommand(() => ActivePage = ShiftPage.Summary);
        RefreshCommand = new AsyncRelayCommand(LoadAsync);
        NewOperationCommand = new RelayCommand(OpenNewOperation);
        ExportSummaryCommand = new RelayCommand(ExportSummary);
        OpenShiftActionsCommand = new AsyncRelayCommand<ShiftModel>(OpenShiftActionsAsync);
        GoToPageCommand = new RelayCommand<int?>(GoToPage);
        PreviousPageCommand = new RelayCommand(() => GoToPage(CurrentPage - 1), () => CanGoToPreviousPage);
        NextPageCommand = new RelayCommand(() => GoToPage(CurrentPage + 1), () => CanGoToNextPage);
        GoToSummaryPageCommand = new RelayCommand<int?>(GoToSummaryPage);
        SummaryPreviousPageCommand = new RelayCommand(() => GoToSummaryPage(SummaryCurrentPage - 1), () => CanGoToPreviousSummaryPage);
        SummaryNextPageCommand = new RelayCommand(() => GoToSummaryPage(SummaryCurrentPage + 1), () => CanGoToNextSummaryPage);

        _ = LoadAsync();
    }

    public ObservableCollection<ShiftModel> AllShifts { get; } = new();
    public ObservableCollection<ShiftModel> PagedShifts { get; } = new();
    public ObservableCollection<CashOperationModel> RecentOperations { get; } = new();
    public ObservableCollection<CashOperationModel> PagedFilteredOperations { get; } = new();
    public ObservableCollection<PagerEntry> ShiftPagerEntries { get; } = new();
    public ObservableCollection<PagerEntry> SummaryPagerEntries { get; } = new();

    public ICommand MinimizeCommand { get; }
    public ICommand CloseCommand { get; }
    public ICommand ShowHistoryCommand { get; }
    public ICommand ShowSummaryCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand NewOperationCommand { get; }
    public ICommand ExportSummaryCommand { get; }
    public ICommand OpenShiftActionsCommand { get; }
    public ICommand GoToPageCommand { get; }
    public ICommand PreviousPageCommand { get; }
    public ICommand NextPageCommand { get; }
    public ICommand GoToSummaryPageCommand { get; }
    public ICommand SummaryPreviousPageCommand { get; }
    public ICommand SummaryNextPageCommand { get; }

    public bool IsLoading
    {
        get => _isLoading;
        private set { _isLoading = value; OnPropertyChanged(); OnPropertyChanged(nameof(ShowEmptyShifts)); }
    }

    /// <summary>2026-11-12 (Д-4): список смен пуст, сервер ответил и загрузка закончилась — показать пояснение вместо пустой таблицы.</summary>
    public bool ShowEmptyShifts => !IsLoading && !ServerOffline && PagedShifts.Count == 0;

    /// <summary>2026-11-12 (Д-4): у карточки «Последние операции» нет записей — пояснение по центру.</summary>
    public bool ShowNoRecentOperations => RecentOperations.Count == 0;

    /// <summary>2026-10-31 (стресс-тест 1.17.68, п. 9): сервер не ответил — над таблицей «Нет связи с сервером» и «Повторить» (RefreshCommand).</summary>
    public bool ServerOffline
    {
        get => _serverOffline;
        private set { _serverOffline = value; OnPropertyChanged(); OnPropertyChanged(nameof(ShowEmptyShifts)); }
    }

    private bool _serverOffline;

    public string ServerOfflineText => Tr.T("Сервер NurCRM недоступен — данные не получены.", "NurCRM сервери жеткиликсиз — маалымат алынган жок.", "The NurCRM server is unavailable — data was not received.", // 2026-11-01 (В-08): единая фраза о сбое сервера
        "NurCRM sunucusu kullanılamıyor — veri alınamadı.", "NurCRM serveri mavjud emas — ma'lumot olinmadi.");

    public string RetryText => Tr.T("Повторить", "Кайталоо", "Retry", "Tekrar dene", "Qayta urinish");

    public ShiftPage ActivePage
    {
        get => _activePage;
        set
        {
            if (_activePage == value) return;
            _activePage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsHistoryPage));
            OnPropertyChanged(nameof(IsSummaryPage));
            if (value == ShiftPage.Summary)
            {
                ApplySummaryFilters();
                RecalculateSummaryFromOperations(_allFilteredOperations, openingBalance: SumOpeningCashForFilteredShifts());
            }
            else
                RecalculateSummary();
        }
    }

    public bool IsHistoryPage => ActivePage == ShiftPage.History;
    public bool IsSummaryPage => ActivePage == ShiftPage.Summary;

    public ShiftModel? SelectedShift
    {
        get => _selectedShift;
        set
        {
            if (_selectedShift == value) return;
            _selectedShift = value;
            OnPropertyChanged();
            RecalculateSummary();
        }
    }

    public int CurrentPage
    {
        get => _currentPage;
        private set
        {
            _currentPage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanGoToPreviousPage));
            OnPropertyChanged(nameof(CanGoToNextPage));
            (PreviousPageCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (NextPageCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    public int SummaryCurrentPage
    {
        get => _summaryCurrentPage;
        private set
        {
            _summaryCurrentPage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanGoToPreviousSummaryPage));
            OnPropertyChanged(nameof(CanGoToNextSummaryPage));
            (SummaryPreviousPageCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (SummaryNextPageCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    public int TotalPages { get; private set; } = 1;
    public int SummaryTotalPages { get; private set; } = 1;
    public bool CanGoToPreviousPage => CurrentPage > 1;
    public bool CanGoToNextPage => CurrentPage < TotalPages;
    public bool CanGoToPreviousSummaryPage => SummaryCurrentPage > 1;
    public bool CanGoToNextSummaryPage => SummaryCurrentPage < SummaryTotalPages;

    public DateTimeOffset? FilterDateFrom
    {
        get => _filterDateFrom;
        set { _filterDateFrom = value; OnPropertyChanged(); ApplySummaryFilters(); }
    }

    public DateTimeOffset? FilterDateTo
    {
        get => _filterDateTo;
        set { _filterDateTo = value; OnPropertyChanged(); ApplySummaryFilters(); }
    }

    public string FilterCashier
    {
        get => _filterCashier;
        set { _filterCashier = value ?? "Все кассиры"; OnPropertyChanged(); ApplySummaryFilters(); }
    }

    public string FilterOperationType
    {
        get => _filterOperationType;
        set { _filterOperationType = value ?? "Все типы"; OnPropertyChanged(); ApplySummaryFilters(); }
    }

    public ObservableCollection<string> CashierFilterOptions { get; } = new() { "Все кассиры" };
    public ObservableCollection<string> OperationTypeFilterOptions { get; } = new()
    {
        "Все типы", "Внесение", "Изъятие", "Открытие смены", "Закрытие смены",
    };

    public decimal OpeningBalance { get; private set; }
    public decimal DepositedTotal { get; private set; }
    public decimal WithdrawnTotal { get; private set; }
    public decimal ExpectedBalance { get; private set; }
    /// <summary>Фактически пересчитанная касса при закрытии смены. null — смена ещё не закрыта.</summary>
    public decimal? ActualBalance { get; private set; }
    public decimal? Difference { get; private set; }
    public decimal RevenueTotal { get; private set; }
    public bool HasActualBalance => ActualBalance.HasValue;

    public string OpeningBalanceText => FormatMoney(OpeningBalance);
    public string DepositedTotalText => $"+{FormatMoney(DepositedTotal)}";
    public string WithdrawnTotalText => $"-{FormatMoney(WithdrawnTotal)}";
    public string ExpectedBalanceText => FormatMoney(ExpectedBalance);
    public string ActualBalanceText => ActualBalance is { } actual ? FormatMoney(actual) : "—";
    public string DifferenceText => Difference is { } diff ? FormatSignedMoney(diff) : "—";
    public string RevenueTotalText => FormatMoney(RevenueTotal);
    public bool HasFilteredOperations => _allFilteredOperations.Count > 0;
    public bool ShowSummaryPager => SummaryTotalPages > 1;

    public async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            var shifts = await ShiftHistoryService.LoadAsync(fresh: true).ConfigureAwait(true);
            ServerOffline = ShiftHistoryService.LastLoadFailed && shifts.Count == 0;
            AllShifts.Clear();
            foreach (var shift in shifts.Select(ShiftModel.FromEntry))
                AllShifts.Add(shift);

            if (SelectedShift == null && AllShifts.Count > 0)
                SelectedShift = AllShifts[0];
            else if (SelectedShift != null)
                SelectedShift = AllShifts.FirstOrDefault(s => s.Id == SelectedShift.Id) ?? AllShifts.FirstOrDefault();

            ReloadOperations();
            await RefreshLostRecountAsync().ConfigureAwait(true);
            RebuildShiftPagination();
            RecalculateSummary();
            ApplySummaryFilters();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"ShiftHistory LoadAsync failed: {ex}", "SHIFTS");
            PosMessageBox.Show(_owner,
                Tr.T($"Не удалось загрузить данные: {NurMarketKassa.Services.ServerOutageMonitor.UserText(ex)}", $"Маалыматтарды жүктөө мүмкүн болгон жок: {NurMarketKassa.Services.ServerOutageMonitor.UserText(ex)}", $"Could not load data: {NurMarketKassa.Services.ServerOutageMonitor.UserText(ex)}", $"Veriler yüklenemedi: {NurMarketKassa.Services.ServerOutageMonitor.UserText(ex)}", $"Ma'lumotlarni yuklab bo'lmadi: {NurMarketKassa.Services.ServerOutageMonitor.UserText(ex)}"),
                Tr.T("История смен", "Сменалардын тарыхы", "Shift history", "Vardiya geçmişi", "Smenalar tarixi"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private string? _lostRecountText;

    /// <summary>2026-12-11 (аудит 11.12, блокер 4): строки «смена закрыта сервером сама, пересчёт кассира не попал на сервер» по сменам списка (журнал событий смены).</summary>
    public string? LostRecountText
    {
        get => _lostRecountText;
        private set { _lostRecountText = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasLostRecount)); }
    }

    public bool HasLostRecount => !string.IsNullOrEmpty(LostRecountText);

    private async Task RefreshLostRecountAsync()
    {
        var shifts = AllShifts.Take(60).Select(s => (s.Id, s.ShiftNumber)).ToList();
        LostRecountText = await Task.Run(() =>
        {
            var lines = shifts.Select(s => ShiftEventsStore.ClosingRecountLostText(s.Id, s.ShiftNumber)).Where(t => t is not null).ToList();
            return lines.Count == 0 ? null : string.Join("\n", lines);
        }).ConfigureAwait(true);
    }

    private void ReloadOperations()
    {
        var ops = ShiftCashOperationsStore.LoadAll();
        RecentOperations.Clear();
        foreach (var op in ops.Take(6))
            RecentOperations.Add(op);
        OnPropertyChanged(nameof(ShowNoRecentOperations));

        CashierFilterOptions.Clear();
        CashierFilterOptions.Add("Все кассиры");
        foreach (var cashier in ops.Select(o => o.Cashier).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase))
            CashierFilterOptions.Add(cashier);
    }

    private void RebuildShiftPagination()
    {
        TotalPages = Math.Max(1, (int)Math.Ceiling(AllShifts.Count / (double)ShiftPageSize));
        if (CurrentPage > TotalPages) CurrentPage = TotalPages;
        UpdatePagerEntries(ShiftPagerEntries, CurrentPage, TotalPages);
        PagedShifts.Clear();
        foreach (var shift in AllShifts.Skip((CurrentPage - 1) * ShiftPageSize).Take(ShiftPageSize))
            PagedShifts.Add(shift);
        OnPropertyChanged(nameof(TotalPages));
        OnPropertyChanged(nameof(ShowEmptyShifts));
    }

    private void RebuildSummaryPagination()
    {
        SummaryTotalPages = Math.Max(1, (int)Math.Ceiling(_allFilteredOperations.Count / (double)SummaryPageSize));
        if (SummaryCurrentPage > SummaryTotalPages) SummaryCurrentPage = SummaryTotalPages;
        UpdatePagerEntries(SummaryPagerEntries, SummaryCurrentPage, SummaryTotalPages);
        PagedFilteredOperations.Clear();
        foreach (var op in _allFilteredOperations.Skip((SummaryCurrentPage - 1) * SummaryPageSize).Take(SummaryPageSize))
            PagedFilteredOperations.Add(op);
        OnPropertyChanged(nameof(SummaryTotalPages));
        OnPropertyChanged(nameof(ShowSummaryPager));
    }

    private static void UpdatePagerEntries(ObservableCollection<PagerEntry> target, int current, int total)
    {
        target.Clear();
        foreach (var entry in BuildPagerEntries(current, total))
            target.Add(entry);
    }

    private static IEnumerable<PagerEntry> BuildPagerEntries(int current, int total)
    {
        if (total <= 0) yield break;
        if (total == 1)
        {
            yield return new PagerEntry { Kind = PagerEntryKind.Page, PageNumber = 1, IsCurrent = true };
            yield break;
        }

        var pages = new SortedSet<int> { 1, total, current };
        for (var i = current - 1; i <= current + 1; i++)
            if (i >= 1 && i <= total) pages.Add(i);
        if (current <= 3)
            for (var i = 2; i <= Math.Min(5, total - 1); i++) pages.Add(i);
        if (current >= total - 2)
            for (var i = Math.Max(2, total - 4); i <= total - 1; i++) pages.Add(i);

        int? previous = null;
        foreach (var page in pages)
        {
            if (previous is { } prev && page - prev > 1)
                yield return new PagerEntry { Kind = PagerEntryKind.Ellipsis };
            yield return new PagerEntry { Kind = PagerEntryKind.Page, PageNumber = page, IsCurrent = page == current };
            previous = page;
        }
    }

    private void GoToPage(int? page)
    {
        if (page is not int target || target < 1 || target > TotalPages) return;
        CurrentPage = target;
        RebuildShiftPagination();
    }

    private void GoToSummaryPage(int? page)
    {
        if (page is not int target || target < 1 || target > SummaryTotalPages) return;
        SummaryCurrentPage = target;
        RebuildSummaryPagination();
    }

    private void RecalculateSummary()
    {
        if (ActivePage == ShiftPage.Summary)
        {
            RecalculateSummaryFromOperations(_allFilteredOperations);
            return;
        }

        var shift = SelectedShift;
        RevenueTotal = shift?.Revenue ?? 0m;
        var ops = ShiftCashOperationsStore.LoadAll();
        if (shift?.OpenedAt is { } opened)
        {
            var closed = shift.ClosedAt ?? DateTime.Now;
            ops = ops.Where(o => o.CreatedAt >= opened && o.CreatedAt <= closed).ToList();
        }
        RecalculateSummaryFromOperations(
            ops, shiftRevenue: RevenueTotal, actualBalance: shift?.ClosingCash, openingBalance: shift?.OpeningCash);
    }

    private void RecalculateSummaryFromOperations(
        IEnumerable<CashOperationModel> ops,
        decimal? shiftRevenue = null,
        decimal? actualBalance = null,
        decimal? openingBalance = null)
    {
        var list = ops as IList<CashOperationModel> ?? ops.ToList();
        RevenueTotal = shiftRevenue ?? list.Where(o => o.Kind == CashOperationKind.ShiftClose).Sum(o => o.Amount);
        // 2026-09-13, живой баг: раньше начальная сумма считалась из локальных операций с типом
        // OpeningBalance, которые нигде в коде не создаются (реальная стартовая сумма смены
        // пишется только на сервер, см. ShiftModel.OpeningCash) — "Начальная сумма" всегда
        // показывала 0, занижая "Ожидаемую сумму" ровно на стартовую наличность каждой смены.
        // Вызывающий код теперь передаёт настоящую сумму с сервера явным параметром; фоллбэк на
        // операции оставлен как безопасный no-op на случай, если он когда-нибудь понадобится.
        OpeningBalance = openingBalance ?? list.Where(o => o.Kind == CashOperationKind.OpeningBalance).Sum(o => o.Amount);
        DepositedTotal = list.Where(o => o.Kind == CashOperationKind.Deposit).Sum(o => o.Amount);
        WithdrawnTotal = list.Where(o => o.Kind == CashOperationKind.Withdrawal).Sum(o => o.Amount);
        ExpectedBalance = OpeningBalance + DepositedTotal - WithdrawnTotal + RevenueTotal;
        // Фактический остаток — это ТОЛЬКО пересчитанная кассиром сумма в ящике при закрытии смены.
        // Пересчёт его из тех же операций, что и ожидаемый баланс, давал бы Difference == -RevenueTotal всегда.
        ActualBalance = actualBalance;
        Difference = ActualBalance is { } actual ? actual - ExpectedBalance : null;
        NotifySummaryProperties();
    }

    private void NotifySummaryProperties()
    {
        OnPropertyChanged(nameof(OpeningBalanceText));
        OnPropertyChanged(nameof(DepositedTotalText));
        OnPropertyChanged(nameof(WithdrawnTotalText));
        OnPropertyChanged(nameof(ExpectedBalanceText));
        OnPropertyChanged(nameof(ActualBalanceText));
        OnPropertyChanged(nameof(DifferenceText));
        OnPropertyChanged(nameof(RevenueTotalText));
        OnPropertyChanged(nameof(HasActualBalance));
    }

    /// <summary>Сумма стартовых сумм всех смен, попадающих под те же фильтры даты/кассира, что
    /// и _allFilteredOperations ниже — для карточки "Общий план" на несколько смен сразу (см.
    /// комментарий у OpeningBalance в RecalculateSummaryFromOperations).</summary>
    private decimal SumOpeningCashForFilteredShifts()
    {
        var query = AllShifts.AsEnumerable();
        if (FilterDateFrom is { } from) query = query.Where(s => (s.OpenedAt ?? DateTime.MinValue).Date >= from.Date);
        if (FilterDateTo is { } to) query = query.Where(s => (s.OpenedAt ?? DateTime.MinValue).Date <= to.Date);
        if (!string.IsNullOrWhiteSpace(FilterCashier) && FilterCashier != "Все кассиры")
            query = query.Where(s => string.Equals(s.Cashier, FilterCashier, StringComparison.OrdinalIgnoreCase));
        return query.Sum(s => s.OpeningCash ?? 0m);
    }

    private void ApplySummaryFilters()
    {
        var query = ShiftCashOperationsStore.LoadAll().AsEnumerable();
        if (FilterDateFrom is { } from) query = query.Where(o => o.CreatedAt.Date >= from.Date);
        if (FilterDateTo is { } to) query = query.Where(o => o.CreatedAt.Date <= to.Date);
        if (!string.IsNullOrWhiteSpace(FilterCashier) && FilterCashier != "Все кассиры")
            query = query.Where(o => string.Equals(o.Cashier, FilterCashier, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(FilterOperationType) && FilterOperationType != "Все типы")
            query = query.Where(o => (o.Type ?? "").Contains(FilterOperationType, StringComparison.OrdinalIgnoreCase));

        _allFilteredOperations = query.OrderByDescending(o => o.CreatedAt).ToList();
        SummaryCurrentPage = 1;
        RebuildSummaryPagination();
        if (ActivePage == ShiftPage.Summary)
            RecalculateSummaryFromOperations(_allFilteredOperations, openingBalance: SumOpeningCashForFilteredShifts());
        OnPropertyChanged(nameof(HasFilteredOperations));
    }

    private void OpenNewOperation()
    {
        var dialog = new NewOperationDialog();
        if (PosDialogHost.Show(dialog, _owner) == true && dialog.ResultOperation is { } op)
        {
            try { ShiftCashOperationsStore.Append(op); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) // 2026-10-30 (приёмка 1.17.65, блокер 3): файл истории занят — не записали, не затираем
            {
                PosMessageBox.Show(_owner, ShiftCashOperationsStore.BusyText(), Tr.T("Внесение / изъятие", "Акча салуу / алып коюу", "Cash in / out", "Para girişi / çıkışı", "Kirim / chiqim"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 2026-11-26: изъятие — расход смены, внесение — своё событие (см. ShiftEventsStore.RecordDrawerOperation). Раньше стояло «Amount < 0», а сумма операции
            // всегда положительная (вид — в Type), поэтому не писалось ничего, ни изъятие, ни внесение.
            ShiftEventsStore.RecordDrawerOperation(
                op.Kind == CashOperationKind.Withdrawal, PosApp.ActiveShiftId, op.Id, (double)op.Amount, op.Comment);
            ReloadOperations();
            RecalculateSummary();
            ApplySummaryFilters();
        }
    }

    private async Task OpenShiftActionsAsync(ShiftModel? shift)
    {
        if (shift == null) return;
        SelectedShift = shift;
        var menu = new ShiftActionsMenu();
        if (PosDialogHost.Show(menu, _owner) != true || menu.SelectedAction is not { } action)
            return;

        switch (action)
        {
            case ShiftMenuAction.View:
                await ShowShiftDetailsWithResolvedDebtAsync(shift).ConfigureAwait(true);
                break;
            case ShiftMenuAction.Print:
                // 2026-09-14, по просьбе пользователя ("нужен подробный отчёт... как на
                // вебке") — раньше здесь была заглушка "будет доступно в следующем
                // обновлении". ShiftDetailsDialog теперь сам умеет печатать (см. её
                // Print_Click), поэтому просто переиспользуем тот же диалог, что и "Просмотр".
                await ShowShiftDetailsWithResolvedDebtAsync(shift).ConfigureAwait(true);
                break;
            case ShiftMenuAction.Deposit:
            case ShiftMenuAction.Withdraw:
                // 2026-09-13, живой баг: Внесение/Изъятие отсюда всегда писались в ТЕКУЩУЮ
                // открытую смену (ShiftCashOperationsStore.Append берёт PosApp.ActiveShiftId,
                // а не смену, на чьей строке нажали в Истории) — операция по старой закрытой
                // смене задваивала баланс текущей открытой, а если открытой смены не было
                // вообще, сумма пропадала бесследно (NetForShift игнорирует ShiftId=null).
                // Эти операции физически имеют смысл только для смены, которая прямо сейчас
                // открыта — для любой другой блокируем с понятным объяснением вместо тихой
                // порчи чужого баланса.
                if (!shift.IsActive)
                {
                    PosMessageBox.Show(_owner,
                        Tr.T("Внесение/изъятие можно оформить только для текущей открытой смены — эта смена уже закрыта.",
                            "Акча салуу/алуу учурдагы ачык сменада гана жүргүзүлөт — бул смена жабылып калган.",
                            "Cash in / cash out can only be recorded for the currently open shift — this shift is already closed.",
                            "Para girişi/çıkışı yalnızca şu an açık olan vardiya için yapılabilir — bu vardiya zaten kapalı.",
                            "Kirim/chiqimni faqat hozir ochiq smena uchun rasmiylashtirish mumkin — bu smena allaqachon yopilgan."),
                        Tr.T("Смена закрыта", "Смена жабык", "Shift closed", "Vardiya kapalı", "Smena yopiq"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    break;
                }
                OpenTypedOperation(isDeposit: action == ShiftMenuAction.Deposit);
                break;
            case ShiftMenuAction.Export:
                PosMessageBox.Show(_owner,
                    Tr.T($"X-отчёт по смене {shift.ShiftNumber} будет доступен в следующем обновлении.",
                        $"Смена {shift.ShiftNumber} боюнча X-отчёт кийинки жаңыртууда жеткиликтүү болот.",
                        $"The X-report for shift {shift.ShiftNumber} will be available in the next update.",
                        $"Vardiya {shift.ShiftNumber} için X raporu bir sonraki güncellemede kullanılabilir olacak.",
                        $"Smena {shift.ShiftNumber} bo'yicha X-hisobot keyingi yangilanishda mavjud bo'ladi."),
                    Tr.T("X-отчёт", "X-отчёт", "X-report", "X raporu", "X-hisobot"), MessageBoxButton.OK, MessageBoxImage.Information);
                break;
            case ShiftMenuAction.Delete:
                if (PosMessageBox.Show(_owner,
                        Tr.T($"Удалить смену {shift.ShiftNumber} из локального списка?",
                            $"Смена {shift.ShiftNumber} жергиликтүү тизмеден өчүрүлсүнбү?",
                            $"Remove shift {shift.ShiftNumber} from the local list?",
                            $"Vardiya {shift.ShiftNumber} yerel listeden silinsin mi?",
                            $"Smena {shift.ShiftNumber} mahalliy ro'yxatdan o'chirilsinmi?"),
                        Tr.T("Удаление", "Өчүрүү", "Delete", "Silme", "O'chirish"), MessageBoxButton.YesNo, MessageBoxImage.Warning,
                        // 2026-10-22 (модалки, пакет 2): глагол вместо «Да/Нет», красная кнопка — смена исчезает из списка.
                        confirmText: Tr.T("Убрать смену", "Сменаны алып салуу", "Remove shift", "Vardiyayı kaldır", "Smenani olib tashlash"),
                        danger: true) == MessageBoxResult.Yes)
                {
                    AllShifts.Remove(shift);
                    SelectedShift = AllShifts.FirstOrDefault();
                    RebuildShiftPagination();
                }
                break;
        }
    }

    /// <summary>2026-09-15, живой баг ("Долг для уже закрытых смен в Истории смен показывает
    /// не то") — shift.DebtSales здесь пришёл из непроверенного поля списка смен сервера (см.
    /// ShiftHistoryService.Parse), а не из того же надёжного расчёта, что уже работает сразу
    /// после закрытия смены. Показываем диалог сразу со старым значением (не блокируем клик),
    /// затем уточняем долг тем же способом, что и CashShiftService, и обновляем диалог, если
    /// он ещё открыт.</summary>
    private async Task ShowShiftDetailsWithResolvedDebtAsync(ShiftModel shift)
    {
        var dialog = new ShiftDetailsDialog(shift);
        var dialogTask = PosDialogHost.ShowAsync(dialog, _owner);

        try
        {
            var cashShift = App.GetRequiredService<ICashShiftService>();
            var resolvedDebt = await cashShift
                .ResolveShiftDebtTotalAsync(shift.Id, shift.SalesCount)
                .ConfigureAwait(true);
            if (resolvedDebt is { } debt && dialog.IsVisible)
            {
                shift.DebtSales = debt;
                dialog.RefreshDebtDisplay(debt);
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"ShiftHistory: resolve shift debt failed for {shift.Id}: {ex.GetType().Name}", "SHIFTS");
        }

        await dialogTask.ConfigureAwait(true);
    }

    private void OpenTypedOperation(bool isDeposit)
    {
        var dialog = new NewOperationDialog(isDeposit);
        if (PosDialogHost.Show(dialog, _owner) == true && dialog.ResultOperation is { } op)
        {
            try { ShiftCashOperationsStore.Append(op); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) // 2026-10-30 (приёмка 1.17.65, блокер 3): файл истории занят — не записали, не затираем
            {
                PosMessageBox.Show(_owner, ShiftCashOperationsStore.BusyText(), Tr.T("Внесение / изъятие", "Акча салуу / алып коюу", "Cash in / out", "Para girişi / çıkışı", "Kirim / chiqim"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 2026-11-26: см. комментарий в OpenNewOperation — вид операции, а не знак суммы.
            ShiftEventsStore.RecordDrawerOperation(
                op.Kind == CashOperationKind.Withdrawal, PosApp.ActiveShiftId, op.Id, (double)op.Amount, op.Comment);
            ReloadOperations();
            RecalculateSummary();
            ApplySummaryFilters();
        }
    }

    private void ExportSummary() =>
        PosMessageBox.Show(_owner,
            Tr.T("Экспорт общего плана будет доступен в следующем обновлении.",
                "Жалпы көрүнүштү экспорттоо кийинки жаңыртууда жеткиликтүү болот.",
                "Exporting the overview will be available in the next update.",
                "Genel bakışı dışa aktarma bir sonraki güncellemede kullanılabilir olacak.",
                "Umumiy ko'rinishni eksport qilish keyingi yangilanishda mavjud bo'ladi."),
            Tr.T("Экспорт", "Экспорт", "Export", "Dışa aktar", "Eksport"), MessageBoxButton.OK, MessageBoxImage.Information);

    private static string Som => Tr.T("сом", "сом", "som", "som", "so'm");
    private static string FormatMoney(decimal value) => $"{value:N2} {Som}";
    private static string FormatSignedMoney(decimal value) =>
        value >= 0 ? $"+{value:N2} {Som}" : $"{value.ToString("N2", CultureInfo.InvariantCulture)} {Som}";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
