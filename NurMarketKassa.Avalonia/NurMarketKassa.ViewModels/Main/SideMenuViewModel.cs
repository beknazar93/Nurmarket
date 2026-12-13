using System.Windows.Input;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.Ui.Shared;

namespace NurMarketKassa.ViewModels.Main;

/// <summary>Боковое меню (hamburger).</summary>
public sealed class SideMenuViewModel : ViewModelBase
{
    private readonly IAppSession _session;
    private readonly IPermissionService? _permissions;
    private bool _canViewStaffTimesheet;
    private bool _canViewReturn = true;
    private bool _canViewDeferredReceipts = true;
    private bool _canViewRestock = true;
    private bool _canViewFinance = true;
    private bool _canViewSales = true;
    private bool _canViewClients = true;
    private bool _canViewSalary = true;
    private bool _canViewPayDebt = true;
    private bool _canViewCrm = true;
    private bool _canViewErrorLogs = true;
    private bool _canViewRemoteSupport = true;
    private bool _canViewKnowledgeBase = true;
    private bool _canViewMarketplace = true;
    // 2026-10-19, К1 (аудит 19.10, проблема 6: группы свёрнуты — лишний щелчок): «Работа» открыта сразу.
    private bool _isWorkSectionExpanded = true;
    private bool _isInfoSectionExpanded;
    private bool _isSystemSectionExpanded;

    public SideMenuViewModel(
        IAppSession session,
        Action closeMenu,
        Action? navigateWarehouse = null,
        Action? navigateStaffTimesheet = null,
        Action? navigateReturn = null,
        Action? navigateDeferredReceipts = null,
        Action? navigateFinance = null,
        Action? navigateSales = null,
        Action? navigateClients = null,
        Action? navigateAbc = null,
        Action? navigatePayDebt = null,
        Action? navigateSettings = null,
        Action? navigateMarketplace = null,
        Action? navigateCrm = null,
        Action? navigateErrorLogs = null,
        Action? navigateRemoteSupport = null,
        Action? navigateKnowledgeBase = null,
        Action? navigateRestock = null,
        Func<Task>? switchCashier = null,
        Func<Task>? logout = null,
        Action? exitApplication = null,
        IPermissionService? permissions = null,
        Action? navigateSalary = null,
        Func<Task>? openCashOperation = null,
        Action? navigateReceiptHistory = null,
        Action? navigatePurchases = null,
        Action? navigateOutbox = null)
    {
        _session = session;
        _permissions = permissions;
        RefreshEntitlements();
        CloseMenuCommand = new RelayCommand(closeMenu);
        NavigateWarehouseCommand = new RelayCommand(() => { navigateWarehouse?.Invoke(); closeMenu(); });
        // 2026-10-22 (закупки как в вебе): «Закупки» — приход от поставщика с оплатой, заказы, рекомендуемый заказ (PurchasesWindow).
        NavigatePurchasesCommand = new RelayCommand(() => { navigatePurchases?.Invoke(); closeMenu(); });
        NavigateStaffTimesheetCommand = new RelayCommand(() => { navigateStaffTimesheet?.Invoke(); closeMenu(); });
        NavigateMarketplaceCommand = new RelayCommand(() => { navigateMarketplace?.Invoke(); closeMenu(); });
        NavigateReturnCommand = new RelayCommand(() => { navigateReturn?.Invoke(); closeMenu(); });
        NavigateDeferredReceiptsCommand = new RelayCommand(() => { navigateDeferredReceipts?.Invoke(); closeMenu(); });
        NavigateOutboxCommand = new RelayCommand(() => { navigateOutbox?.Invoke(); closeMenu(); }); // 2026-11-06: «Неотправленное»
        NavigateReceiptHistoryCommand = new RelayCommand(() => { navigateReceiptHistory?.Invoke(); closeMenu(); });
        NavigateFinanceCommand = new RelayCommand(() => { navigateFinance?.Invoke(); closeMenu(); });
        NavigateSalaryCommand = new RelayCommand(() => { navigateSalary?.Invoke(); closeMenu(); });
        OpenCashOperationCommand = new AsyncRelayCommand(async () =>
        {
            closeMenu();
            if (openCashOperation != null)
                await openCashOperation().ConfigureAwait(true);
        });
        NavigateSalesCommand = new RelayCommand(() => { navigateSales?.Invoke(); closeMenu(); });
        NavigateClientsCommand = new RelayCommand(() => { navigateClients?.Invoke(); closeMenu(); });
        NavigateAbcCommand = new RelayCommand(() => { navigateAbc?.Invoke(); closeMenu(); });
        NavigatePayDebtCommand = new RelayCommand(() => { navigatePayDebt?.Invoke(); closeMenu(); });
        NavigateSettingsCommand = new RelayCommand(() => { navigateSettings?.Invoke(); closeMenu(); });
        NavigateCrmCommand = new RelayCommand(() => { navigateCrm?.Invoke(); closeMenu(); });
        NavigateErrorLogsCommand = new RelayCommand(() => { navigateErrorLogs?.Invoke(); closeMenu(); });
        NavigateRemoteSupportCommand = new RelayCommand(() => { navigateRemoteSupport?.Invoke(); closeMenu(); });
        NavigateKnowledgeBaseCommand = new RelayCommand(() => { navigateKnowledgeBase?.Invoke(); closeMenu(); });
        NavigateRestockCommand = new RelayCommand(() => { navigateRestock?.Invoke(); closeMenu(); });
        ToggleWorkSectionCommand = new RelayCommand(() => IsWorkSectionExpanded = !IsWorkSectionExpanded);
        ToggleInfoSectionCommand = new RelayCommand(() => IsInfoSectionExpanded = !IsInfoSectionExpanded);
        ToggleSystemSectionCommand = new RelayCommand(() => IsSystemSectionExpanded = !IsSystemSectionExpanded);
        SwitchCashierCommand = new AsyncRelayCommand(async () =>
        {
            closeMenu();
            if (switchCashier != null)
                await switchCashier().ConfigureAwait(true);
        });
        LogoutCommand = new AsyncRelayCommand(async () =>
        {
            if (logout != null)
                await logout().ConfigureAwait(true);
            else
                closeMenu();
        });
        ExitApplicationCommand = new RelayCommand(() =>
        {
            if (exitApplication != null)
                exitApplication();
            else
                closeMenu();
        });
    }

    // 2026-11-29: ShiftBalanceText («В кассе N сом») убран из меню по решению владельца — сумма кассы видна только в отчётах Z и X.

    /// <summary>Кто сейчас за кассой. В шапке главного окна этого нет вовсе, а при пересменке
    /// это первое, что нужно проверить: чек уйдёт на сервер от того, кто здесь записан.</summary>
    public string CashierName =>
        !string.IsNullOrWhiteSpace(_session.CurrentUserDisplayName) ? _session.CurrentUserDisplayName!
        : !string.IsNullOrWhiteSpace(PosApp.CurrentUserDisplayName) ? PosApp.CurrentUserDisplayName!
        : "—";

    public bool IsShiftOpen => _session.IsShiftOpen;

    public string ShiftStateText => _session.IsShiftOpen
        ? Tr.T("Смена открыта", "Смена ачык", "Shift open", "Vardiya açık", "Smena ochiq")
        : Tr.T("Смена закрыта", "Смена жабык", "Shift closed", "Vardiya kapalı", "Smena yopiq");

    public string CashierLabel =>
        Tr.T("Кассир", "Кассир", "Cashier", "Kasiyer", "Kassir");

    /// <summary>2026-11-11 (живой показ 1.17.85, Д-11: при закрытой смене плитка «Возврат» выглядела активной, а причина — мелкой строкой под чеком):
    /// возврат сейчас недоступен без открытой смены (в режиме «продажа без связи» возврат идёт по чекам кассы — тогда плитка обычная).</summary>
    public bool ReturnNeedsShift => !_session.IsShiftOpen && !OfflineModeHelper.SellLocally;

    public string ReturnNeedsShiftText =>
        Tr.T("нужна открытая смена", "ачык смена керек", "open a shift first", "önce vardiya açın", "ochiq smena kerak");

    /// <summary>Сессия — обычный объект без уведомлений, поэтому карточку в шапке меню
    /// обновляет тот же код, что пересчитывает остаток в кассе (MainWindow.UpdateShiftBalanceUi):
    /// смена открылась, закрылась или кассир сменился — три момента, когда это меняется.</summary>
    public void RefreshSessionInfo()
    {
        OnPropertyChanged(nameof(CashierName));
        OnPropertyChanged(nameof(IsShiftOpen));
        OnPropertyChanged(nameof(ShiftStateText));
        OnPropertyChanged(nameof(CashierLabel));
        OnPropertyChanged(nameof(CashboxTitle));
        OnPropertyChanged(nameof(ReturnNeedsShift)); // 2026-11-11 (Д-11)
        OnPropertyChanged(nameof(ShowXReport)); // 2026-12-11: X-отчёт и внесение/изъятие — по смене и покупке
        OnPropertyChanged(nameof(ShowCashOps));
    }

    public string CashboxTitle =>
        string.IsNullOrWhiteSpace(_session.PosCashboxDisplayName)
            ? "NurCrm Market"
            : _session.PosCashboxDisplayName!;

    /// <summary>
    /// Visibility mirrors the permission each Navigate* handler already enforces in
    /// MainWindow — hiding the item is a UX improvement on top of that enforcement,
    /// not a replacement for it. Склад и Настройки НЕ ограничиваются тарифом Старт (2026-09-07,
    /// явное указание пользователя: "убери в старте всё кроме настройки и склада") — единственные
    /// два пункта меню, которые остаются доступны на любом тарифе.
    /// </summary>
    public bool CanViewWarehouse => (_permissions?.HasPermission(PosPermissions.ViewProducts) ?? true)
                                    && NurMarketKassa.Services.AppMode.ShowOwnerSectionsInKassa
                                    && !NurMarketKassa.Services.SectionVisibility.IsHidden("kassa.warehouse");
    /// <summary>2026-10-22 (закупки как в вебе): «Закупки» — права и режим как у «Склада», но не на «Старте» (на сайте закупки на
    /// «Старте» скрыты — платная услуга), скрывается в «Показывать разделы» (kassa.purchases).</summary>
    public bool CanViewPurchases => CanViewWarehouse && !NurMarketKassa.Services.TariffGate.PaidOnlyIfBought // 2026-12-04: и на «Мини», «Своё»
                                    // 2026-12-04 (этап 1): склад «Мини» и «Своё» пришёл в кассу — закупок там нет и без связи
                                    && (NurMarketKassa.Services.AppMode.OwnerSectionsInKassa || !NurMarketKassa.Services.TariffGate.IsMiniOrCustomPlan)
                                    && !NurMarketKassa.Services.SectionVisibility.IsHidden("kassa.purchases");
    public bool CanViewSettings => _permissions?.HasPermission(PosPermissions.ViewSettings) ?? true;

    /// <summary>2026-09-07: остальные пункты меню (кроме Склада/Настроек — см. CanViewWarehouse
    /// выше) на тарифе Старт скрываются полностью, независимо от прав кассира — по прямому
    /// указанию пользователя. Все свойства ниже — сохраняемые (SetProperty), а не вычисляемые
    /// геттеры, по той же причине, что и CanViewClients: TariffGate.IsStartTariff зависит от
    /// CompanyInfoService.LastCompany, который подгружается асинхронно ПОСЛЕ первого построения
    /// меню (и может смениться посреди сессии при смене кассира на другую компанию) — обычный
    /// геттер прочитался бы один раз и навсегда, а тариф после этого мог бы поменяться.
    /// Перечитываются в RefreshEntitlements() при каждом открытии меню.</summary>
    public bool CanViewReturn
    {
        get => _canViewReturn;
        private set => SetProperty(ref _canViewReturn, value);
    }

    public bool CanViewDeferredReceipts
    {
        get => _canViewDeferredReceipts;
        private set => SetProperty(ref _canViewDeferredReceipts, value);
    }

    public bool CanViewRestock
    {
        get => _canViewRestock;
        private set => SetProperty(ref _canViewRestock, value);
    }

    // 2026-12-11 (решение владельца): платные пункты меню на «Старте», «Мини», «Своё» — не скрываются, а видны с замком; нажатие открывает окно «подключите» (PaidToolGate).
    // CanView* — можно пользоваться; Locked* — виден с замком; Show* — пункт в меню есть (то и другое).
    public bool CanViewAbc { get; private set; }
    public bool LockedRestock { get; private set; }
    public bool LockedSalary { get; private set; }
    public bool LockedAbc { get; private set; }
    public bool LockedTimesheet { get; private set; }
    // 2026-12-11 (новое решение владельца по снимку меню: «убери вообще из меню, если не куплено!»): на «Старте», «Мини», «Своё» платное, что не куплено, в меню НЕ показывается
    // (ни с замком, ни без); подключается только в Маркетплейсе, после покупки пункт появляется. Locked* — «закрыто», в меню больше не выводится.
    public bool LockedRemovals => !NurMarketKassa.Services.PaidTools.CardOpen("cart_removals");
    public bool ShowRestock => CanViewRestock && !LockedRestock;
    public bool ShowSalary => CanViewSalary && !LockedSalary;
    public bool ShowAbc => CanViewAbc && !LockedAbc;
    public bool ShowTimesheet => CanViewStaffTimesheet && !LockedTimesheet;
    public bool ShowPriceCheck => !NurMarketKassa.Services.PaidTools.IsLocked(NurMarketKassa.Services.PaidTool.PriceCheck);
    public bool ShowCustomerDisplay => NurMarketKassa.Services.CustomerDisplayGate.Available; // 2026-12-11: экран покупателя — модуль «Касса Плюс»; 2026-12-12: уже настроенный до платности экран остаётся (CustomerDisplayGate)
    // 2026-12-12 (решение владельца, аудит 12.12): X-отчёт и «Внесение / изъятие» бесплатны на всех тарифах — зависят только от открытой смены.
    public bool ShowXReport => IsShiftOpen;
    public bool ShowCashOps => IsShiftOpen;

    public bool CanViewFinance
    {
        get => _canViewFinance;
        private set => SetProperty(ref _canViewFinance, value);
    }

    /// <summary>«Зарплата» (2026-09-25): суммы начислений всех сотрудников — только тем, кому
    /// открыты настройки (владелец/администратор), и не на тарифе Старт, как «Финансы».</summary>
    public bool CanViewSalary
    {
        get => _canViewSalary;
        private set => SetProperty(ref _canViewSalary, value);
    }

    public bool CanViewSales
    {
        get => _canViewSales;
        private set => SetProperty(ref _canViewSales, value);
    }

    public bool CanViewPayDebt
    {
        get => _canViewPayDebt;
        private set => SetProperty(ref _canViewPayDebt, value);
    }

    public bool CanViewCrm
    {
        get => _canViewCrm;
        private set => SetProperty(ref _canViewCrm, value);
    }

    public bool CanViewErrorLogs
    {
        get => _canViewErrorLogs;
        private set => SetProperty(ref _canViewErrorLogs, value);
    }

    public bool CanViewRemoteSupport
    {
        get => _canViewRemoteSupport;
        private set => SetProperty(ref _canViewRemoteSupport, value);
    }

    public bool CanViewKnowledgeBase
    {
        get => _canViewKnowledgeBase;
        private set => SetProperty(ref _canViewKnowledgeBase, value);
    }

    /// <summary>2026-09-07: Маркетплейс НЕ ограничивается тарифом Старт (в отличие от остальных
    /// CanView* выше) — пользователь явно попросил оставить доступ к покупке/установке доп.
    /// функций на любом тарифе, иначе владелец Старта не смог бы вообще ничего докупить.
    /// Гейтится только правом доступа к настройкам, как и раньше.</summary>
    public bool CanViewMarketplace
    {
        get => _canViewMarketplace;
        private set => SetProperty(ref _canViewMarketplace, value);
    }

    /// <summary>Unlike the permission-based CanView* above, this depends on a purchasable
    /// doprop flag (UserPreferences.StaffTimesheetUnlocked) that can flip mid-session — right
    /// after buying it in the Marketplace, without restarting the app. UserPreferences has no
    /// change-notification event, so this is re-read explicitly via RefreshEntitlements()
    /// (called on every side-menu open, see MainWindowViewModel.ToggleSideMenu) rather than
    /// bound live. 2026-09-07: НЕ гейтится тарифом Старт — доп. функция, купленная через
    /// Маркетплейс, должна работать независимо от базового тарифа NurCRM (иначе покупка
    /// на Старте была бы бессмысленной).</summary>
    public bool CanViewStaffTimesheet
    {
        get => _canViewStaffTimesheet;
        private set => SetProperty(ref _canViewStaffTimesheet, value);
    }

    /// <summary>2026-09-07, реальный баг ("тариф Старт не работает" — пункт «Клиенты» оставался
    /// виден в меню даже на тарифе Старт): раньше это было такое же вычисляемое свойство-геттер,
    /// как CanViewWarehouse выше — единственный раз читалось при построении меню, ДО того как
    /// CompanyInfoService.LastCompany успевал загрузиться с сервера (компания подгружается
    /// асинхронно уже после того, как окно и меню построены — см. лог: "Company loaded"
    /// приходит примерно через секунду после запуска). TariffGate.IsStartTariff в этот момент
    /// всегда false (компания ещё не известна), поэтому "Клиенты" показывался и оставался
    /// показанным навсегда — сам клик по нему НЕ пускал (NavigateClients перечитывает
    /// TariffGate.IsStartTariff заново и показывает тост), но кнопка обманывала. Тот же приём,
    /// что уже применён для CanViewStaffTimesheet — сохраняемое значение, перечитывается в
    /// RefreshEntitlements() при каждом открытии меню.</summary>
    public bool CanViewClients
    {
        get => _canViewClients;
        private set => SetProperty(ref _canViewClients, value);
    }

    /// <summary>2026-10-02, владелец: «реализуй аренду для услуг и для магазина одежды — прокат».
    /// Пункт «Прокат» — в сферах «Одежда» и «Услуги»; действие задаёт главное окно кассы.</summary>
    public Action? NavigateRentalAction
    {
        get => _navigateRentalAction;
        set
        {
            _navigateRentalAction = value;
            OnPropertyChanged(nameof(ShowRental));
        }
    }

    private Action? _navigateRentalAction;
    private ICommand? _navigateRentalCommand;

    public ICommand NavigateRentalCommand => _navigateRentalCommand ??= new RelayCommand(() =>
    {
        _navigateRentalAction?.Invoke();
        CloseMenuCommand.Execute(null);
    });

    /// <summary>2026-10-17, редизайн (этап 4, «Контроль удалений»): пункт «Удалено из чека» (☰ → Система) — журнал
    /// строк, убранных из чека на этой кассе. Видят владелец и администратор (право ViewSettings, как «Настройки»);
    /// окно открывает главное окно кассы.</summary>
    public Action? NavigateCartRemovalsAction { get; set; }

    private ICommand? _navigateCartRemovalsCommand;

    /// <summary>2026-12-04 (этап 1 «касса и программа владельца вместе»): пункт «Доп. функции» — «Старт», «Мини», «Своё», только владелец и администратор
    /// (OwnerExtras.MenuAvailable); окно открывает главное окно кассы.</summary>
    public Action? NavigateExtrasAction { get; set; }

    private ICommand? _navigateExtrasCommand;

    public ICommand NavigateExtrasCommand => _navigateExtrasCommand ??= new RelayCommand(() =>
    {
        CloseMenuCommand.Execute(null);
        NavigateExtrasAction?.Invoke();
    });

    public bool CanViewExtras => NurMarketKassa.Services.OwnerExtras.MenuAvailable;

    /// <summary>2026-12-04: «Удалено из чека» в основном меню; у кого есть «Доп. функции» — пункт переехал туда.</summary>
    public bool ShowCartRemovalsItem => CanViewSettings && !CanViewExtras && !LockedRemovals; // 2026-12-11: не куплено — пункта нет

    public ICommand NavigateCartRemovalsCommand => _navigateCartRemovalsCommand ??= new RelayCommand(() =>
    {
        CloseMenuCommand.Execute(null);
        NavigateCartRemovalsAction?.Invoke();
    });

    /// <summary>2026-11-13 (решение владельца: «Ремонт и trade-in — доп. услуги в Маркетплейсе»): пункты «Ремонт и сервис» и «Trade-in / скупка» видны, только если функция подключена
    /// (ключ или сервер) и пункт не скрыт в «Разделах меню»; окна открывает главное окно кассы.</summary>
    public Action? NavigateRepairAction { get; set; }

    public Action? NavigateTradeInAction { get; set; }

    /// <summary>2026-11-19 («Смета», ТЗ 19.11.2026): пункт «Смета» в меню ☰ и в «Ещё» — только когда модуль доступен (сфера «Хозтовары и стройматериалы» или включён в Маркетплейсе).</summary>
    public Action? NavigateEstimateAction { get; set; }

    private ICommand? _navigateRepairCommand;
    private ICommand? _navigateTradeInCommand;
    private ICommand? _navigateEstimateCommand;

    public ICommand NavigateRepairCommand => _navigateRepairCommand ??= new RelayCommand(() =>
    {
        CloseMenuCommand.Execute(null);
        NavigateRepairAction?.Invoke();
    });

    public ICommand NavigateTradeInCommand => _navigateTradeInCommand ??= new RelayCommand(() =>
    {
        CloseMenuCommand.Execute(null);
        NavigateTradeInAction?.Invoke();
    });

    /// <summary>2026-11-13 (Н-1, «Первый час»): «Мастер первого запуска» и «Учебная продажа» в группе «Помощь»; окна открывает главное окно кассы.</summary>
    public Action? NavigateFirstRunWizardAction { get; set; }

    public Action? NavigateTrainingSaleAction { get; set; }

    private ICommand? _navigateFirstRunWizardCommand;
    private ICommand? _navigateTrainingSaleCommand;

    public ICommand NavigateFirstRunWizardCommand => _navigateFirstRunWizardCommand ??= new RelayCommand(() =>
    {
        CloseMenuCommand.Execute(null);
        NavigateFirstRunWizardAction?.Invoke();
    });

    public ICommand NavigateTrainingSaleCommand => _navigateTrainingSaleCommand ??= new RelayCommand(() =>
    {
        CloseMenuCommand.Execute(null);
        NavigateTrainingSaleAction?.Invoke();
    });

    public ICommand NavigateEstimateCommand => _navigateEstimateCommand ??= new RelayCommand(() =>
    {
        CloseMenuCommand.Execute(null);
        NavigateEstimateAction?.Invoke();
    });

    /// <summary>2026-11-20 (сфера «Автозапчасти», часть Б): пункт «Заказы под клиента» в меню ☰ — только в сфере «Автозапчасти».</summary>
    public Action? NavigatePartsOrdersAction { get; set; }

    private ICommand? _navigatePartsOrdersCommand;

    public ICommand NavigatePartsOrdersCommand => _navigatePartsOrdersCommand ??= new RelayCommand(() =>
    {
        CloseMenuCommand.Execute(null);
        NavigatePartsOrdersAction?.Invoke();
    });

    public bool ShowPartsOrders => NavigatePartsOrdersAction != null && NurMarketKassa.Services.AutoPartsRules.Active;

    public bool ShowEstimate => NavigateEstimateAction != null
                                && NurMarketKassa.Services.EstimateFeature.IsAvailable
                                && !NurMarketKassa.Services.SectionVisibility.IsHidden("kassa.estimate");

    public bool ShowRepair => NavigateRepairAction != null
                              && NurMarketKassa.Services.UserPreferences.Instance.RepairUnlocked
                              && !NurMarketKassa.Services.SectionVisibility.IsHidden("kassa.repair");

    public bool ShowTradeIn => NavigateTradeInAction != null
                               && NurMarketKassa.Services.UserPreferences.Instance.TradeInUnlocked
                               && !NurMarketKassa.Services.SectionVisibility.IsHidden("kassa.tradein");

    public bool ShowRental => _navigateRentalAction != null
                              && NurMarketKassa.Services.MarketSpheres.HasRentals // 2026-10-20: во всех сферах
                              && !NurMarketKassa.Services.SectionVisibility.IsHidden("kassa.rental");

    public void RefreshEntitlements()
    {
        OnPropertyChanged(nameof(ShowRental));
        OnPropertyChanged(nameof(ShowRepair));  // 2026-11-13
        OnPropertyChanged(nameof(ShowTradeIn)); // 2026-11-13
        OnPropertyChanged(nameof(ShowEstimate)); // 2026-11-19
        OnPropertyChanged(nameof(ShowPartsOrders)); // 2026-11-20
        // 2026-11-13 (живая проверка доступов, ошибка 1): «Настройки» и «Удалено из чека» (CanViewSettings — вычисляемое свойство) не обновлялись на лету, пока право не менялось
        // перезаходом. Все вычисляемые права меню уведомляются при каждом пересчёте (остальные — сохраняемые, ниже).
        OnPropertyChanged(nameof(CanViewSettings));
        OnPropertyChanged(nameof(CanViewExtras));        // 2026-12-04
        OnPropertyChanged(nameof(ShowCartRemovalsItem)); // 2026-12-04
        // 2026-09-26, разделение программ: склад, продажи, финансы, зарплата, ABC, клиенты, CRM и
        // пополнение — в программе владельца. В кассе они остаются только в автономном режиме
        // (см. AppMode.OwnerSectionsInKassa).
        var owner = NurMarketKassa.Services.AppMode.ShowOwnerSectionsInKassa;
        OnPropertyChanged(nameof(CanViewWarehouse));
        OnPropertyChanged(nameof(CanViewPurchases));
        CanViewStaffTimesheet = NurMarketKassa.Services.UserPreferences.Instance.StaffTimesheetUnlocked;
        // 2026-10-05, владелец: «невозможно оформить возврат в тарифе Старт, а на сайте для Старта есть» —
        // возврат на любом тарифе, нужно только право сотрудника.
        CanViewReturn = _permissions?.HasPermission(PosPermissions.EmployeeReturn) ?? true;
        // 2026-10-05, владелец: на «Старте» функции «Стандарта» подключаются пакетами (TariffGate.Packs).
        CanViewDeferredReceipts = NurMarketKassa.Services.TariffGate.CanUseDebts;
        // 2026-12-04 (этап 1): разделы владельца в кассе на «Мини» и «Своё» — только купленные (HasPackForKassaSection); остальные тарифы — как раньше.
        static bool Pack(string slug) => NurMarketKassa.Services.TariffGate.HasPackForKassaSection(slug);
        CanViewRestock = Pack(NurMarketKassa.Services.TariffGate.Packs.Restock) && owner;
        // 2026-12-11 (решение владельца): «Продажи и финансы» и «Клиенты» — бесплатно на «Старте», «Мини» и «Своё» (TariffGate.CanOpenSalesFinance / CanOpenClients); ABC, «Зарплата», «Пополнение», «Табель» — платные, видны с замком.
        CanViewFinance = (_permissions?.HasPermission(PosPermissions.ViewAnalytics) ?? true) && NurMarketKassa.Services.TariffGate.CanOpenSalesFinance && owner;
        CanViewSalary = (_permissions?.HasPermission(PosPermissions.ViewSettings) ?? true) && Pack(NurMarketKassa.Services.TariffGate.Packs.Salary) && owner;
        CanViewSales = (_permissions?.HasPermission(PosPermissions.ViewSales) ?? true) && NurMarketKassa.Services.TariffGate.CanOpenSalesFinance && owner;
        CanViewClients = (_permissions?.HasPermission(PosPermissions.ViewClients) ?? true) && NurMarketKassa.Services.TariffGate.CanOpenClients && owner;
        // ABC — отдельно от «Продаж»: видна по праву «Продажи», открыта только купленная (пакет или модуль); иначе пункт с замком.
        var abcShown = (_permissions?.HasPermission(PosPermissions.ViewSales) ?? true) && owner;
        CanViewAbc = abcShown && Pack(NurMarketKassa.Services.TariffGate.Packs.SalesAnalytics);
        LockedRestock = owner && NurMarketKassa.Services.PaidTools.IsLocked(NurMarketKassa.Services.PaidTool.MenuRestock);
        LockedSalary = (_permissions?.HasPermission(PosPermissions.ViewSettings) ?? true) && owner && NurMarketKassa.Services.PaidTools.IsLocked(NurMarketKassa.Services.PaidTool.MenuSalary);
        LockedAbc = abcShown && NurMarketKassa.Services.PaidTools.IsLocked(NurMarketKassa.Services.PaidTool.MenuAbc);
        LockedTimesheet = owner && NurMarketKassa.Services.PaidTools.IsLocked(NurMarketKassa.Services.PaidTool.MenuTimesheet);
        // 2026-11-13 (живая проверка доступов, замечание 7): «Оплата долга» — как «Клиенты и долги» на сайте: скрыта, когда выключены и «Клиенты», и «Долги».
        CanViewPayDebt = (_permissions?.HasPermission(PosPermissions.ViewSales) ?? true)
                         && ((_permissions?.HasPermission(PosPermissions.ViewClients) ?? true) || (_permissions?.HasPermission(PosPermissions.ViewDebts) ?? true))
                         && NurMarketKassa.Services.TariffGate.CanUseDebtBasics; // 2026-12-03: оплата долга — и на «Старте» без пакета (2026-12-11: решение подтверждено)
        CanViewCrm = Pack(NurMarketKassa.Services.TariffGate.Packs.Service) && owner;
        // 2026-10-27, аудит С-17: «Логи и ошибки» — только с правом «Настройки» (владелец/админ).
        CanViewErrorLogs = NurMarketKassa.Services.TariffGate.CanUseService && (_permissions?.HasPermission(PosPermissions.ViewSettings) ?? true);
        CanViewRemoteSupport = NurMarketKassa.Services.TariffGate.CanUseService;
        CanViewKnowledgeBase = NurMarketKassa.Services.TariffGate.CanUseService;
        CanViewMarketplace = _permissions?.HasPermission(PosPermissions.ViewSettings) ?? true;

        // 2026-10-05, владелец: «скрытие вкладок в настройках» — пункты, скрытые в Настройки → Экран → «Разделы меню».
        static bool Hidden(string key) => NurMarketKassa.Services.SectionVisibility.IsHidden(key);
        CanViewStaffTimesheet &= !Hidden("kassa.timesheet");
        CanViewReturn &= !Hidden("kassa.return");
        CanViewDeferredReceipts &= !Hidden("kassa.deferred");
        CanViewRestock &= !Hidden("kassa.restock");
        CanViewAbc &= !Hidden("kassa.sales");
        LockedRestock &= !Hidden("kassa.restock");
        LockedSalary &= !Hidden("kassa.salary");
        LockedAbc &= !Hidden("kassa.sales");
        LockedTimesheet &= !Hidden("kassa.timesheet");
        CanViewFinance &= !Hidden("kassa.finance");
        CanViewSalary &= !Hidden("kassa.salary");
        CanViewSales &= !Hidden("kassa.sales");
        CanViewClients &= !Hidden("kassa.clients");
        CanViewPayDebt &= !Hidden("kassa.paydebt");
        CanViewCrm &= !Hidden("kassa.crm");
        CanViewErrorLogs &= !Hidden("kassa.logs");
        CanViewRemoteSupport &= !Hidden("kassa.support");
        CanViewKnowledgeBase &= !Hidden("kassa.kb");
        CanViewMarketplace &= !Hidden("kassa.marketplace");
        // 2026-10-18: «Продажи» и «Финансы» — один пункт «Продажи и финансы» (виден, если доступна хотя бы одна часть).
        OnPropertyChanged(nameof(CanViewSalesFinance));
        OnPropertyChanged(nameof(ShowRestock));
        OnPropertyChanged(nameof(ShowSalary));
        OnPropertyChanged(nameof(ShowAbc));
        OnPropertyChanged(nameof(ShowTimesheet));
        // 2026-12-11: живая проверка «Старта» — замки Locked* считались, но интерфейс о них не узнавал (замок в меню не появлялся).
        OnPropertyChanged(nameof(LockedRestock));
        OnPropertyChanged(nameof(LockedSalary));
        OnPropertyChanged(nameof(LockedAbc));
        OnPropertyChanged(nameof(LockedTimesheet));
        OnPropertyChanged(nameof(CanViewAbc));
        OnPropertyChanged(nameof(LockedRemovals));
        OnPropertyChanged(nameof(ShowPriceCheck));
        OnPropertyChanged(nameof(ShowCustomerDisplay));
        OnPropertyChanged(nameof(ShowXReport));
        OnPropertyChanged(nameof(ShowCashOps));
        OnPropertyChanged(nameof(ShowCartRemovalsItem));
        OnPropertyChanged(nameof(SalesFinanceShowsBoth));
        OnPropertyChanged(nameof(SalesFinanceShowsSalesOnly));
        OnPropertyChanged(nameof(SalesFinanceShowsFinanceOnly));
    }

    // 2026-10-18, ревью: название пункта — по доступным частям, как в программе владельца:
    // «Продажи и финансы» / «Продажи» / «Финансы» (строки — csh.menu.salesFinance / sales / finance, 5 языков).
    public bool SalesFinanceShowsBoth => CanViewFinance && CanViewSales;
    public bool SalesFinanceShowsSalesOnly => CanViewSales && !CanViewFinance;
    public bool SalesFinanceShowsFinanceOnly => CanViewFinance && !CanViewSales;

    /// <summary>2026-10-18, решение владельца: пункт «Продажи и финансы» вместо «Финансов» и «Продаж»; что откроется —
    /// решает MainWindow.NavigateFinance по правам и «Разделам меню» каждой части.</summary>
    public bool CanViewSalesFinance => CanViewFinance || CanViewSales;

    /// <summary>Три раздела меню сворачиваются по клику на заголовок (2026-09-05, по просьбе
    /// пользователя: "приведи в порядок бургер меню, главное что бы там не было так много") —
    /// все три свёрнуты по умолчанию, так что при открытии меню видно только заголовки разделов
    /// плюс всегда открытые Настройки/Сменить кассира/Выход внизу, а не полтора десятка пунктов
    /// сразу. Ничего не удалено — каждый пункт по-прежнему доступен, но на один клик дальше.</summary>
    public bool IsWorkSectionExpanded
    {
        get => _isWorkSectionExpanded;
        set => SetProperty(ref _isWorkSectionExpanded, value);
    }

    public bool IsInfoSectionExpanded
    {
        get => _isInfoSectionExpanded;
        set => SetProperty(ref _isInfoSectionExpanded, value);
    }

    public bool IsSystemSectionExpanded
    {
        get => _isSystemSectionExpanded;
        set => SetProperty(ref _isSystemSectionExpanded, value);
    }

    public ICommand CloseMenuCommand { get; }
    public ICommand NavigateWarehouseCommand { get; }
    public ICommand NavigatePurchasesCommand { get; }
    public ICommand NavigateStaffTimesheetCommand { get; }
    public ICommand NavigateMarketplaceCommand { get; }
    public ICommand NavigateReturnCommand { get; }
    public ICommand NavigateDeferredReceiptsCommand { get; }
    public ICommand NavigateOutboxCommand { get; }

    /// <summary>«История чеков» (2026-09-27): чеки кассы и печать копии. Виден всегда — на любом
    /// тарифе и любому кассиру: повторная печать нужна у кассы каждый день, а раздел владельца
    /// «Продажи» кассиру на тарифе «Стандарт» и выше недоступен.</summary>
    public ICommand NavigateReceiptHistoryCommand { get; }
    public ICommand NavigateFinanceCommand { get; }
    public ICommand NavigateSalaryCommand { get; }

    /// <summary>«Внесение / изъятие» — под карточкой смены, видно только при открытой смене.</summary>
    public ICommand OpenCashOperationCommand { get; }
    public ICommand NavigateSalesCommand { get; }

    /// <summary>Раздел ABC-анализа. Видимость привязана к тому же праву, что и «Продажи»:
    /// это та же информация о выручке, только в другом разрезе.</summary>
    public ICommand NavigateAbcCommand { get; }
    public ICommand NavigateClientsCommand { get; }
    public ICommand NavigatePayDebtCommand { get; }
    public ICommand NavigateSettingsCommand { get; }
    public ICommand NavigateCrmCommand { get; }
    public ICommand NavigateErrorLogsCommand { get; }
    public ICommand NavigateRemoteSupportCommand { get; }
    public ICommand NavigateKnowledgeBaseCommand { get; }
    public ICommand NavigateRestockCommand { get; }
    public ICommand ToggleWorkSectionCommand { get; }
    public ICommand ToggleInfoSectionCommand { get; }
    public ICommand ToggleSystemSectionCommand { get; }
    public ICommand SwitchCashierCommand { get; }
    public ICommand LogoutCommand { get; }
    public ICommand ExitApplicationCommand { get; }
}
