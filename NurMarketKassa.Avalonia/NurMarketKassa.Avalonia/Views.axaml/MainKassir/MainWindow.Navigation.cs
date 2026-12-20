// 2026-12-18 (волна 2 аудита): вынесено из MainWindow.axaml.cs без изменений — переходы в разделы (Navigate*), права, выход и смена пользователя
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

public partial class MainWindow
{
    internal void NavigateWarehouse()
    {
        // 2026-10-01: «Склад» — флаг «Склад» сайта (can_view_products), а не «Закупки».
        if (OwnerSectionAvailable() && Authorize(PosPermissions.ViewProducts))
            ShowModuleWindow<WarehouseWindow>();
    }

    /// <summary>2026-11-11 (доступы «с сайта»): профиль перечитан, и доступы другие — пункты меню по новым правам, плашка «Доступы обновлены с сайта».
    /// Приходит из фонового потока.</summary>
    private void OnAccessChangedFromSite() => Dispatcher.UIThread.Post(() =>
    {
        try
        {
            _viewModel.SideMenu.RefreshEntitlements();
            NurMarketKassa.AvaloniaHost.Services.AccessSyncNotice.Show();
            EnforceCashierInterfaceRight();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Права: меню кассы не обновлено после изменения доступов ({ex.Message}).", "WARNING");
        }
    });

    private bool _cashierRightLostWarned;

    /// <summary>2026-11-13 (живая проверка доступов, замечание про «Интерфейс кассира»): владелец отнял доступ, пока касса открыта — раньше он проверялся только при входе, и кассир продавал до перезапуска.
    /// Теперь: чек пуст и оплаты нет — объяснение и окно входа (сохранённый вход остаётся, как при входе без доступа); в чеке есть товары — кассира не обрываем: объяснение один раз, чек дорабатывается
    /// (скидки, удаление и оплата проверяются по актуальным правам), и после продажи касса закрывается так же.</summary>
    private void EnforceCashierInterfaceRight()
    {
        if (_permissions.HasPermission(PosPermissions.ViewCashier))
        {
            _cashierRightLostWarned = false;
            return;
        }
        var basket = _viewModel.Basket;
        if (basket.HasItems || basket.IsBusy)
        {
            if (_cashierRightLostWarned)
                return;
            _cashierRightLostWarned = true;
            PosLogger.Log("Права: «Интерфейс кассира» отнят при открытом чеке — касса закроется после этого чека.", "AUTH");
            _prompts.ShowWarning(PermissionService.CashierInterfaceRevokedWithCheckMessage());
            return;
        }
        _cashierRightLostWarned = false;
        PosLogger.Log("Права: «Интерфейс кассира» отнят на сервере — окно входа, сохранённый вход оставлен.", "AUTH");
        _prompts.ShowWarning(PermissionService.DeniedMessage(_permissions, PosPermissions.ViewCashier));
        _ = NavigateToLoginAsync(keepSavedLogin: true);
    }

    /// <summary>Раздел владельца из кассы (2026-09-26, разделение программ): при входе через NurCRM
    /// он в программе «NurMarket Владелец». Пункты меню скрыты, но в раздел ведут и другие пути
    /// (например, «Добавить товар» при пустом каталоге) — там кассир получает подсказку.</summary>
    private bool OwnerSectionAvailable()
    {
        if (NurMarketKassa.Services.AppMode.ShowOwnerSectionsInKassa)
            return true;

        _viewModel.CloseSideMenu();
        _prompts.ShowToast(Tr.T(
            "Этот раздел — в программе «NurCRM Владелец».",
            "Бул бөлүм «NurCRM Ээси» программасында.",
            "This section is in the “NurCRM Owner” program.",
            "Bu bölüm «NurCRM İşletme Sahibi» programında yer alır.",
            "Bu bo'lim «NurCRM Egasi» dasturida."));
        return false;
    }

    /// <summary>Открывает "Табель сотрудников" напрямую из главного меню (2026-09-05: раньше
    /// добраться можно было только через Маркетплейс → Доп. функции каждый раз заново, хотя
    /// доп. услуга уже куплена и активна) — пункт меню видим только когда
    /// UserPreferences.StaffTimesheetUnlocked (см. SideMenuViewModel.CanViewStaffTimesheet).</summary>
    internal void NavigateStaffTimesheet()
    {
        if (!EnsurePaidMenuTool(PaidTool.MenuTimesheet)) // 2026-12-11: платный пункт — замок и окно «подключите»
            return;
        _viewModel.CloseSideMenu();
        StaffTimesheetWindow.Open(this);
    }

    /// <summary>Маркетплейс раньше был виден только внутри Настроек — сначала вынесен
    /// отдельным пунктом в главное меню (2026-09-05), а затем и вовсе убран из Настроек
    /// (в тот же день, по повторной просьбе пользователя) и стал отдельным окном
    /// (см. MarketplaceWindow) — этот пункт меню теперь единственный путь туда.</summary>
    internal void NavigateMarketplace()
    {
        if (!Authorize(PosPermissions.ViewSettings))
            return;
        _viewModel.CloseSideMenu();
        MarketplaceWindow.Open(this);
    }

    internal void NavigateReturn() => NavigateReturn(false);

    // 2026-10-22 (аудит новой сборки, П1): перед возвратом — сверка смены с сервером; смену закрыл сервер — понятный текст,
    // окно возврата не открывается (чек в корзине остаётся).
    private void NavigateReturn(bool shiftChecked)
    {
        if (!Authorize(PosPermissions.EmployeeReturn))
            return;
        _viewModel.CloseSideMenu();
        if (!_session.IsShiftOpen && ServerShiftClosedState.Current is { } closedByServer)
        {
            _viewModel.Basket.CartMessage = ServerShiftTexts.Block(closedByServer);
            return;
        }
        if (_session.IsShiftOpen && !shiftChecked)
        {
            _ = ReturnAfterShiftCheckAsync();
            return;
        }
        // 2026-11-01 (М-1, контрольный аудит): онлайн-возврат без открытой смены писался с shift_id = null и не попадал ни в один Z — как при возврате без связи, сначала «откройте смену».
        if (!_session.IsShiftOpen && !OfflineModeHelper.SellLocally)
        {
            _viewModel.Basket.CartMessage = Tr.T("Откройте смену, чтобы оформить возврат.", "Кайтарууну жасоо үчүн сменаны ачыңыз.", "Open a shift to make a return.", "İade yapmak için vardiya açın.", "Qaytarishni rasmiylashtirish uchun smenani oching.");
            // 2026-11-11 (живой показ 1.17.85, Д-11: мелкую строку под чеком легко не заметить): причина — заметным предупреждением, с тем, что сделать.
            _ = NurMarketKassa.AvaloniaHost.Views.Dialogs.PosAlertDialog.ShowAsync(this, Tr.T("Возврат", "Кайтаруу", "Return", "İade", "Qaytarish"),
                Tr.T("Смена закрыта — возврат оформляется только в открытой смене (деньги возврата должны попасть в отчёт смены).\n\nОткройте смену: меню ☰ → «Открыть смену», затем снова «Возврат».",
                    "Смена жабык — кайтаруу ачык сменада гана жасалат (кайтаруунун акчасы сменанын отчетуна түшүшү керек).\n\nСменаны ачыңыз: меню ☰ → «Сменаны ачуу», андан кийин кайра «Кайтаруу».",
                    "The shift is closed — a return can only be made in an open shift (the refund must go into the shift report).\n\nOpen a shift: menu ☰ → “Open shift”, then “Return” again.",
                    "Vardiya kapalı — iade yalnızca açık vardiyada yapılır (iade parası vardiya raporuna girmelidir).\n\nVardiya açın: menü ☰ → «Vardiya aç», sonra yine «İade».",
                    "Smena yopiq — qaytarish faqat ochiq smenada rasmiylashtiriladi (qaytarish puli smena hisobotiga tushishi kerak).\n\nSmenani oching: menyu ☰ → «Smenani ochish», keyin yana «Qaytarish»."),
                NurMarketKassa.AvaloniaHost.Views.Dialogs.PosAlertKind.Warning);
            return;
        }
        // 2026-10-29: нет связи (авария сервера или вход без интернета) — возврат без связи по чекам, которые касса помнит (владелец разрешил).
        if (OfflineModeHelper.SellLocally)
        {
            PosLogger.Log("Возврат: сервер NurCRM не отвечает — открыто окно возврата без связи.", "OUTAGE");
            _ = OfflineOperationsWindow.OpenAsync(this, OfflineOperationsWindow.Mode.Return)
                .ContinueWith(_ => OnReturnFinished(), TaskScheduler.FromCurrentSynchronizationContext());
            return;
        }
        var dlg = App.GetRequiredService<ReturnSaleDialog>();
        // 2026-10-21 (пакет 6, п. 35): касса не на весь экран — окно возврата на её месте и её размера.
        dlg.FitToOwnerWindow(this);
#if NURANDROID
        // 2026-10-04, Android-касса: без вложенного цикла — остаток смены обновляем после закрытия окна возврата.
        _ = PosDialogHost.ShowAsync(dlg, this).ContinueWith(
            _ => OnReturnFinished(),
            TaskScheduler.FromCurrentSynchronizationContext());
#else
        PosDialogHost.Show(dlg, this);
        // Возврат меняет остаток смены так же, как продажа — подтягиваем его с сервера (2026-09-25:
        // после возврата в шапке оставалась сумма до возврата).
        OnReturnFinished();
#endif
    }

    private async Task ReturnAfterShiftCheckAsync()
    {
        await CheckShiftOnServerAsync(TimeSpan.FromSeconds(4)).ConfigureAwait(true);
        NavigateReturn(true);
    }

    /// <summary>«История чеков» (2026-09-27): чеки этой кассы и печать копии. Без проверки прав
    /// и тарифа — нужна любому кассиру; «Вернуть…» внутри окна проверяет право на возврат сам.</summary>
    internal async void NavigateReceiptHistory()
    {
        try
        {
            _viewModel.CloseSideMenu();
            // 2026-11-21: двойное нажатие «История чеков» (мышь, тач, Enter×2) — одно окно; замок держится, пока окно открыто.
            await PosDialogHost.RunExclusiveAsync("receipt-history", async () =>
            {
                var window = new ReceiptHistoryWindow();
                await PosDialogHost.ShowAsync(window, this).ConfigureAwait(true);

                // Возврат из истории меняет остаток смены так же, как из меню «Возврат».
                if (window.ReturnWasOpened)
                    OnReturnFinished();
            }).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"История чеков не открылась: {ex}", "WARNING");
            _prompts.ShowWarning(Tr.T("Не удалось открыть историю чеков: ", "Чектердин тарыхын ачуу мүмкүн болгон жок: ", "Could not open the receipt history: ", "Fiş geçmişi açılamadı: ", "Cheklar tarixini ochib bo'lmadi: ") + ServerOutageMonitor.UserText(ex)); // 2026-11-13 (Н-4): сырой текст — в журнал (строка выше)
        }
    }

    internal void NavigateFinance()
    {
        // 2026-10-01: «Финансы» — флаг «Аналитика» сайта (раньше без проверки).
        // 2026-10-18, решение владельца: пункт «Продажи и финансы» (вместо «Финансов» и «Продаж»). Части — по правам и
        // «Разделам меню», как было у каждого пункта: «Продажи» — право «Продажи», «Финансы» — «Аналитика». Обе — окно
        // «Финансов» с вкладкой «Чеки» из «Продаж» (FinanceWindow.Merged.cs); одна — её прежнее окно.
        if (!OwnerSectionAvailable())
            return;
        var sales = _permissions.HasPermission(PosPermissions.ViewSales) && !SectionVisibility.IsHidden("kassa.sales");
        var finance = _permissions.HasPermission(PosPermissions.ViewAnalytics) && !SectionVisibility.IsHidden("kassa.finance");
        if (sales && finance)
        {
            _viewModel.CloseSideMenu();
            App.GetRequiredService<FinanceWindow>().AsSalesAndFinance().Show(this);
        }
        else if (sales)
            ShowModuleWindow<SalesWindow>();
        else if (Authorize(PosPermissions.ViewAnalytics))
            ShowModuleWindow<FinanceWindow>();
    }

    internal void NavigateSalary()
    {
        if (!EnsurePaidMenuTool(PaidTool.MenuSalary))
            return;
        if (!OwnerSectionAvailable() || !Authorize(PosPermissions.ViewSettings))
            return;
        _viewModel.CloseSideMenu();
        SalaryWindow.Open(this);
    }

    internal void NavigateSales()
    {
        if (OwnerSectionAvailable() && Authorize(PosPermissions.ViewSales))
            ShowModuleWindow<SalesWindow>();
    }

    internal void NavigateAbc()
    {
        if (!EnsurePaidMenuTool(PaidTool.MenuAbc))
            return;
        if (OwnerSectionAvailable() && Authorize(PosPermissions.ViewAnalytics))
            ShowModuleWindow<AbcAnalysisWindow>();
    }

    internal void NavigateClients()
    {
        // 2026-12-19: «Клиенты» бесплатны на любом тарифе с 11.12 (решение владельца) — устаревшая проверка тарифа и текст «входит в тариф «Стандарт»» убраны.
        if (OwnerSectionAvailable() && Authorize(PosPermissions.ViewClients))
            ShowModuleWindow<ClientsWindow>();
    }

    internal void NavigatePayDebt()
    {
        // 2026-10-29: нет связи — оплата долга без связи по клиентам из памяти кассы (владелец разрешил); смена должна быть своя и открытая.
        if (OfflineModeHelper.SellLocally)
        {
            if (!Authorize(PosPermissions.ViewSales))
                return;
            _viewModel.CloseSideMenu();
            PosLogger.Log("Оплата долга: сервер NurCRM не отвечает — открыто окно оплаты долга без связи.", "OUTAGE");
            _ = OfflineOperationsWindow.OpenAsync(this, OfflineOperationsWindow.Mode.DebtPayment)
                .ContinueWith(_ => OnReturnFinished(), TaskScheduler.FromCurrentSynchronizationContext());
            return;
        }

        if (Authorize(PosPermissions.ViewSales))
            ShowModuleWindow<PayDebtDialog>();
    }

    internal void NavigateSettings()
    {
        if (Authorize(PosPermissions.ViewSettings))
            ShowModuleWindow<PosSettingsWindow>();
    }

    /// <summary>Клик по значку "доступно обновление" в шапке (2026-09-06) — открывает Настройки
    /// сразу на вкладке "Обновления", где уже есть кнопки проверки/скачивания через
    /// IAppUpdateService, вместо того чтобы открывать ссылку на сборку с GitHub прямо в
    /// системном браузере в обход этого экрана (см. MainToolbarViewModel.SetUpdateAvailable).</summary>
    internal void NavigateSettingsUpdates()
    {
        // 2026-12-16 (автообновление): значок без права на Настройки — обновление настроек не меняет: скачано → «Установить сейчас?», не скачано → качаем в фоне.
        // Право на Настройки нужно только для перехода в сами Настройки (запасной путь: Linux-архив, запуск из папки).
        if (AutoUpdateUi.HandleBadgeClick(this, version => _viewModel.Toolbar.SetUpdateReady(version)))
            return;
        if (!Authorize(PosPermissions.ViewSettings))
            return;
        _viewModel.CloseSideMenu();
        var window = App.GetRequiredService<PosSettingsWindow>();
        window.SelectUpdatesTab();
        window.Show(this);
    }

    internal void NavigateCrm()
    {
        if (OwnerSectionAvailable())
            ShowModuleWindow<CrmWebViewWindow>();
    }

    internal void NavigateDeferredReceipts() => ShowModuleWindow<IrregularReceiptsWindow>();

    /// <summary>2026-11-06: единое окно «Неотправленное» (чеки, возвраты, приходы, новые товары, закрытия смен, внесения/изъятия) с ручной отправкой.</summary>
    internal void NavigateOutbox()
    {
        _viewModel.CloseSideMenu();
        NurMarketKassa.AvaloniaHost.Views.OutboxWindow.ShowOrActivate(this);
    }

    /// <summary>2026-10-30: красная/жёлтая плашка в шапке («Не отправлено: N · Отклонено: M», «В очереди: N») ведёт в «Некорректные чеки» (2026-11-06: теперь в «Неотправленное»; «Некорректные чеки» — кнопкой в нём)
    /// (там же кнопки «Отправить» и «Закрыть без отправки»); если чеки в порядке, а не дошли операции без связи (возврат, оплата долга) — в их окно.</summary>
    /// <summary>2026-12-17 (жалоба владельца): нажатие на отсчёт «Касса закроется через …» сразу ведёт к оплате тарифа (кассиру без прав — «Попросите владельца оплатить тариф»).</summary>
    private void OnSubscriptionBadge_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        e.Handled = true;
        NurMarketKassa.AvaloniaHost.Services.SubscriptionPayment.Open(this);
    }

    private void OnQueueBadge_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        e.Handled = true;
        // 2026-11-06: плашка «Не отправлено / В очереди» открывает единое окно «Неотправленное» (там и чеки, и операции без связи, и приходы; «Некорректные чеки» — кнопкой в нём).
        try
        {
            NavigateOutbox();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Плашка очереди: «Неотправленное» не открылось, открываю «Некорректные чеки»: {ex.Message}", "WARNING");
            NavigateDeferredReceipts();
        }
    }

    // 2026-10-27, аудит С-17: «Логи и ошибки» — только с правом «Настройки» (кнопку в меню ☰ для остальных прячет SideMenuViewModel).
    internal void NavigateErrorLogs()
    {
        if (Authorize(PosPermissions.ViewSettings))
            ShowModuleWindow<LogsAndErrorsWindow>();
    }

    /// <summary>2026-10-27 (С-17): проверка права «Настройки» для окон, открываемых из меню ☰ (с понятным отказом).</summary>
    internal void NavigateRemoteSupport() => ShowModuleWindow<RemoteSupportWindow>();

    internal void NavigateRestock()
    {
        if (!EnsurePaidMenuTool(PaidTool.MenuRestock))
            return;
        if (OwnerSectionAvailable())
            ShowModuleWindow<RestockSuggestionsWindow>();
    }

    internal void NavigateKnowledgeBase() => ShowModuleWindow<KnowledgeBaseWindow>();

    private bool Authorize(string permission)
    {
        if (_permissions.HasPermission(permission))
            return true;
        PosLogger.Log($"Permission denied: {permission}", "WARNING");
        // 2026-11-13 (живая проверка доступов, замечание 5): отказ называет право («Настройки» и т. д.), а не общее «Недостаточно прав».
        _prompts.ShowWarning(PermissionService.DeniedMessage(_permissions, permission));
        return false;
    }

    /// <summary>Closes the app outright — no login-screen redirect. Reuses the same
    /// flag-based bypass the login window's own exit button relies on.</summary>
    internal void ExitApplication() => _ = ExitApplicationAsync();

    /// <summary>2026-11-06: вопрос про неотправленные приходы и новые товары задаётся ДО закрытия окна (раньше — из ShutdownRequested после закрытия: «Cannot show a window with a closed owner»).</summary>
    private async Task ExitApplicationAsync()
    {
        if (!await BackgroundReceiptsHost.ConfirmUnsentBeforeExitAsync(this).ConfigureAwait(true))
            return;
        App.ExitWithoutLoginRedirect = true;
        Close();
    }

    internal async Task LogoutAsync()
    {
        try
        {
            if (_session.IsShiftOpen)
            {
                var shiftResult = ShiftNotClosedDialog.Prompt(this);
                if (shiftResult == Views.Dialogs.ShiftNotClosedDialogResult.Cancel)
                    return;

                if (shiftResult == Views.Dialogs.ShiftNotClosedDialogResult.CloseShift)
                {
                    // 2026-10-18: без доступа «Смены» — смена остаётся открытой (сказано явно), чек не трогаем.
                    if (!WarnShiftLeftOpenIfDenied())
                    {
                        if (!await ConfirmDiscardUnfinishedReceiptAsync().ConfigureAwait(true))
                            return;

                        await CloseShiftAsync(confirmUnfinishedReceipt: false).ConfigureAwait(true);
                        // 2026-11-01 (К-13, контрольный аудит): «Отмена» в окне закрытия смены или отказ закрытия — смена осталась открытой, выход не продолжаем.
                        if (_session.IsShiftOpen)
                            return;
                    }
                }
                // LogoutOnly: смена намеренно остаётся открытой — например, кассир передаёт
                // кассу другому сотруднику посреди смены, не проводя закрытие/пересчёт кассы.
            }

            await NavigateToLoginAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            PosLogger.Log("Logout canceled.", "DEBUG");
        }
    }
}
