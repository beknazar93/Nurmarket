// 2026-12-18 (волна 2 аудита): вынесено из MainWindow.axaml.cs без изменений — отчёты смены, проверка цены, X-отчёт, сводка в Telegram, рассинхрон смены, вход заново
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
    /// <summary>2026-09-14, по просьбе пользователя ("нужен подробный отчёт при закрытии
    /// смены, как на вебке") — раньше после закрытия смены кассир видел только короткий тост
    /// ("Смена закрыта."), без единой цифры по чекам/наличным/безналичным.
    ///
    /// 2026-09-15, живой баг ("система не считает наличную и безналичную"): раньше здесь
    /// использовался ТОЛЬКО totalsBeforeClose — снимок _shiftTotals, подтянутый в фоне ЕЩЁ ДО
    /// закрытия (пока был открыт CloseShiftDialog); если кассир закрывал смену вскоре после
    /// последней продажи, снимок мог не успеть её учесть, и разбивка наличные/безналичные
    /// путалась. fresh — гарантированно свежие данные из ОТВЕТА САМОГО закрытия
    /// (CashShiftService.CloseShiftAsync), берём поле оттуда, только если оно не пустое; иначе
    /// откатываемся на снимок "до закрытия" — так отчёт не покажет пустоту, если сервер в ответе
    /// на закрытие разбивку не прислал.</summary>
    private void ShowShiftClosedReport(
        string? shiftId, ShiftBalanceHelper.ShiftTotals? before, CashShiftClosingTotals? fresh, decimal actualClosingCash, decimal? expectedBeforeClose = null,
        ServerShiftReport? reportBeforeClose = null)
    {
        try
        {
            // 2026-10-30 (приёмка кассы 1.17.65, «Важно» 1): смена закрыта без связи — ответа сервера на закрытие нет, а снимок «до закрытия» пуст или стар,
            // и Z показывал выручку 0 и пустые продажи. Тогда итоги — по данным кассы (журнал оплат и очередь без связи, LocalShiftTotals), с пометкой в окне.
            // 2026-11-27 (живой проход, A): но если итоги сервера ДО закрытия есть (окно «Закрыть смену» их получило), они полнее журнала кассы — берём их
            // (ShiftClosedReportBuilder), а журнал кассы — только когда с сервера нет ничего.
            var openedAtKnown = before?.OpenedAt ?? ShiftAgeWarning.Get(shiftId);
            // code-review 27.11: только отчёт сервера ЭТОЙ смены (снимок списка смен мог устареть, пока не было связи — тогда данные кассы).
            if (reportBeforeClose is { ShiftId.Length: > 0 } && !string.Equals(reportBeforeClose.ShiftId, shiftId, StringComparison.OrdinalIgnoreCase))
                reportBeforeClose = null;
            var serverBefore = ShiftClosedReportBuilder.IsServerShift(shiftId) && reportBeforeClose is not null;
            var local = fresh is null && !serverBefore ? LocalShiftTotals.Compute(shiftId, openedAtKnown) : null;
            decimal? localOpening = null;
            if (local is not null && fresh?.OpeningCash is null && before?.OpeningCash is null && expectedBeforeClose is { } expectedLocal && !string.IsNullOrEmpty(shiftId))
            {
                // Начальную сумму без сервера берём обратным счётом от «в ящике должно быть» из окна закрытия — по той же формуле (ShiftDrawerMath.Expected).
                var debtPaidLocal = (decimal)ShiftEventsStore.TotalsForShift(shiftId).GetValueOrDefault(ShiftEventsStore.KindDebtPayment);
                var (depositsLocal, withdrawalsLocal) = ShiftCashOperationsStore.SumsForShift(shiftId);
                var cashReturnsLocal = ShiftEventsStore.ListForShift(shiftId, ShiftEventsStore.KindReturn)
                    .Sum(e => (decimal)(CloseShiftDialog.ParseNote(e.Note, "cash") ?? e.Amount));
                var derived = expectedLocal - (local.CashSales + debtPaidLocal + depositsLocal - withdrawalsLocal - cashReturnsLocal);
                if (derived >= 0m)
                    localOpening = derived;
            }
            var localDebtPaid = local is null || string.IsNullOrEmpty(shiftId) ? 0m
                : (decimal)(ShiftEventsStore.TotalsForShift(shiftId).GetValueOrDefault(ShiftEventsStore.KindDebtPayment)
                            + ShiftEventsStore.TotalsForShift(shiftId).GetValueOrDefault(ShiftEventsStore.KindDebtPaymentNonCash));
            // Ожидаемый остаток и расхождение НЕ берём из снимка «до закрытия»: они посчитаны до того, как кассир ввёл фактическую сумму.
            // 2026-10-27 (С-7): но сама ожидаемая сумма (от пересчёта не зависит) — та, что показало окно закрытия; отчёт сервера закрытой смены заменит её своей.
            // 2026-11-01 (Д-1): сумма окна закрытия уже с поправками (NetForShift), а ShiftDetailsDialog.ServerExpectedWithFix прибавляет их сам — здесь они вычитаются.
            var built = ShiftClosedReportBuilder.Build(shiftId, before, fresh, reportBeforeClose, local, openedAtKnown, DateTime.Now,
                NurMarketKassa.PosApp.CurrentUserDisplayName ?? "—", actualClosingCash,
                expectedBeforeClose is { } expectedWithFix ? expectedWithFix - ExchangeCashCorrections.ForShift(shiftId) : null,
                localOpening, localDebtPaid);
            var shift = built.Shift;
            if (built.Provisional)
                PosLogger.Log($"Z после закрытия смены {shiftId}: ответа сервера на закрытие нет — отчёт предварительный ({(built.PreCloseReport is not null ? "по отчёту сервера до закрытия" : built.LocalReport ? "по данным кассы" : "по итогам сервера до закрытия")}), обновится по серверу.", "SHIFT");
            // Отчёт собран из ответа самого закрытия — сверять его с сервером незачем.
            var dialog = new ShiftDetailsDialog(shift)
            {
                RefreshFromServer = false, LocalReport = built.LocalReport, Provisional = built.Provisional, PreCloseReport = built.PreCloseReport,
            };
            if (fresh?.PendingDebtSales is { } pendingDebt)
            {
                // 2026-09-27: отчёт больше не ждёт расчёта долга — открывается сразу, долг
                // подставляется, когда посчитается (итог тот же: посчитанный, иначе из снимка
                // «до закрытия»). Сводка в Telegram уходит после этого — с долгом, как раньше.
                var debtApplied = dialog.ApplyDebtWhenResolvedAsync(pendingDebt, before?.DebtSales);
                SendShiftSummaryWhenDebtKnownAsync(debtApplied, shift, shiftId).FireAndForget("смена: итоги в уведомления");
            }
            else
            {
                SendShiftSummaryToTelegram(shift, shiftId);
            }
            PosDialogHost.Show(dialog, this);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"ShowShiftClosedReport failed: {ex.Message}", "SHIFT");
        }
    }

    private bool _xReportOpening;

    /// <summary>2026-10-20 (живой аудит кассы, К16): «X-отчёт» из меню ☰ — текущие цифры открытой смены без её закрытия (то же
    /// окно «Просмотр смены», что после закрытия: продажи, наличные/безнал, возвраты, оплаты долга, внесения/изъятия).</summary>
    private bool _priceCheckOpen;

    /// <summary>2026-12-03: «Проверка цены» из меню ☰ — цена товара без добавления в чек.</summary>
    internal async void ShowPriceCheck()
    {
        if (_priceCheckOpen)
            return;
        _priceCheckOpen = true;
        _viewModel.CloseSideMenu();
        try
        {
            if (!NurMarketKassa.AvaloniaHost.Services.FuncRightGate.Allow(this, NurMarketKassa.Services.FuncRights.UsePriceCheck)) // 2026-12-07
                return;
            // 2026-12-11 (решение владельца): «Проверка цены» на «Старте» — платная (модуль «Касса Плюс»).
            if (!NurMarketKassa.AvaloniaHost.Services.PaidToolGate.Ensure(NurMarketKassa.Services.PaidTool.PriceCheck, this))
                return;
            await new Dialogs.PriceCheckDialog().ShowDialog(this);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Окно «Проверка цены» не открылось: {ex.Message}", "WARNING");
        }
        finally
        {
            _priceCheckOpen = false;
            RestoreScannerFocus();
        }
    }

    internal async void ShowXReport()
    {
        if (_xReportOpening)
            return;
        // 2026-12-12 (решение владельца, аудит 12.12): обычный X-отчёт бесплатен на всех тарифах; платной остаётся только расширенная аналитика смены внутри окна (TariffGate.CanUseShiftAnalytics).
        _viewModel.CloseSideMenu();
        var shiftId = _session.ActiveShiftId;
        if (!_session.IsShiftOpen || string.IsNullOrWhiteSpace(shiftId))
        {
            _prompts.ShowToast(Tr.T("Смена не открыта — X-отчёта нет.", "Смена ачылган эмес — X-отчёт жок.", "The shift is not open — no X-report.",
                "Vardiya açık değil — X raporu yok.", "Smena ochilmagan — X-hisobot yo'q."));
            return;
        }

        _xReportOpening = true;
        try
        {
            ShiftModel? shift = null;
            if (!ServerOutageMonitor.IsOutage && !shiftId.StartsWith("offline-", StringComparison.OrdinalIgnoreCase)
                && !App.GetRequiredService<IAutonomousAuthService>().IsCurrentSessionAutonomous) // 2026-12-05: автономной смены на сервере нет
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(_windowCts.Token);
                cts.CancelAfter(TimeSpan.FromSeconds(8));
                try
                {
                    if (await ShiftHistoryService.LoadOneAsync(shiftId, cts.Token).ConfigureAwait(true) is { } entry)
                        shift = ShiftModel.FromEntry(entry);
                }
                catch (Exception ex) when (!_windowCts.IsCancellationRequested)
                {
                    PosLogger.Log($"X-отчёт: смена с сервера не получена, показываю цифры кассы: {ex.Message}", "SHIFT");
                }
            }

            // 2026-12-05: без ответа сервера (автономный режим, обрыв, таймаут) — цифры по данным кассы; раньше был только снимок _shiftTotals, и выручка выходила 0.
            var fromTill = shift is null;
            if (shift is null)
            {
                var totals = _shiftTotals;
                var openedAt = totals?.OpenedAt ?? ShiftAgeWarning.Get(shiftId);
                shift = ShiftClosedReportBuilder.BuildOpen(shiftId, totals, LocalShiftTotals.Compute(shiftId, openedAt), openedAt,
                    NurMarketKassa.PosApp.CurrentUserDisplayName ?? "—", EffectiveShiftCashBalance);
            }
            var dialog = new ShiftDetailsDialog(shift)
            {
                Title = Tr.T("X-отчёт (смена не закрывается)", "X-отчёт (смена жабылбайт)", "X-report (the shift stays open)",
                    "X raporu (vardiya kapanmaz)", "X-hisobot (smena yopilmaydi)"),
                LocalReport = fromTill, // 2026-12-05: сервер не ответил — окно его не подгружает и не пишет «Ещё не на сервере»
            };
            PosLogger.Log($"X-отчёт открыт: смена {shiftId}.", "SHIFT");
            await PosDialogHost.ShowAsync(dialog, this).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"X-отчёт не открылся: {ex}", "WARNING");
        }
        finally
        {
            _xReportOpening = false;
            RestoreScannerFocus();
        }
    }

    private static async Task SendShiftSummaryWhenDebtKnownAsync(Task debtApplied, ShiftModel shift, string? shiftId)
    {
        try
        {
            await debtApplied.ConfigureAwait(true);
            SendShiftSummaryToTelegram(shift, shiftId);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Сводка смены в Telegram не отправлена: {ex.Message}", "SHIFT");
        }
    }

    /// <summary>Отправляет владельцу сводку по закрытой смене в Telegram — то, ради чего
    /// функция и делалась: владелец видит итог дня, не приезжая в магазин.
    ///
    /// Намеренно НЕ ждём ответа и не показываем ошибку кассиру: Telegram недоступен — это
    /// проблема владельца, а не кассира, который сейчас закрывает смену. Всё уходит в лог.</summary>
    private static void SendShiftSummaryToTelegram(ShiftModel shift, string? shiftId)
    {
        var prefs = UserPreferences.Instance;
        // 2026-11-05 (волна 2-Б, функция 2): недостача при закрытии смены — в журнал «Подозрительных операций» (сама проверяет, включено ли).
        var (fraudDeposits, fraudWithdrawals) = string.IsNullOrEmpty(shiftId) ? (0m, 0m) : ShiftCashOperationsStore.SumsForShift(shiftId);
        FraudMonitor.OnShiftClosed(shift, fraudDeposits, fraudWithdrawals);
        // 2026-11-05 (волна 2-А, функция 5): «Сообщать в Telegram, если недостача при закрытии смены больше N» — отдельно от сводки смены (свой тумблер и порог).
        if (TelegramBotService.IsConfigured && TariffGate.CanUseTelegramBot && ShopAutomationSettings.Current.Alerts is { Enabled: true, ShiftShortage: true })
        {
            var (alertDeposits, alertWithdrawals) = string.IsNullOrEmpty(shiftId) ? (0m, 0m) : ShiftCashOperationsStore.SumsForShift(shiftId);
            ShopAlerts.OnShiftClosedAsync(shift, alertDeposits, alertWithdrawals).FireAndForget("смена: уведомления о закрытии");
        }
        if (!prefs.TelegramShiftSummaryEnabled || !TelegramBotService.IsConfigured || !TariffGate.CanUseTelegramBot)
            return;

        // Внесения и изъятия берём по тому же ключу смены, что и печатный отчёт, — иначе
        // цифра в телефоне разошлась бы с бумажкой в руках кассира.
        var (deposits, withdrawals) = string.IsNullOrEmpty(shiftId)
            ? (0m, 0m)
            : ShiftCashOperationsStore.SumsForShift(shiftId);

        _ = Task.Run(async () =>
        {
            // 2026-09-28 (BE-10): цифры сводки — из отчёта смены сервера (смешанная раздельно в
            // наличных/безнале, внесения и изъятия с любого компьютера). Нет сервера — как раньше.
            var summaryShift = shift;
            var (summaryDeposits, summaryWithdrawals) = (deposits, withdrawals);
            try
            {
                if (await NurMarketKassa.Services.Api.NurCrmReportsApi.GetShiftReportAsync(shiftId).ConfigureAwait(false) is { } report)
                {
                    summaryShift = report.ApplyTo(shift);
                    (summaryDeposits, summaryWithdrawals) = (report.Deposits, report.Withdrawals);
                }
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Сводка смены: отчёт сервера не получен: {ex.Message}", "TELEGRAM");
            }

            // 2026-10-01, ТЗ часть 5: бот на сервере NurCRM сам шлёт сводку по закрытию смены —
            // касса не дублирует (иначе владелец получал бы две).
            if (NurMarketKassa.Services.Api.ServerTelegramBotApi.LastKnownServerMode == true)
            {
                PosLogger.Log("Сводка смены: её отправляет бот на сервере NurCRM.", "TELEGRAM");
                return;
            }

            var text = TelegramBotService.BuildShiftSummary(summaryShift, summaryDeposits, summaryWithdrawals, prefs.StoreName);
            var error = await TelegramBotService.SendAsync(text).ConfigureAwait(false);
            PosLogger.Log(
                error is null ? "Сводка по смене отправлена владельцу в Telegram." : $"Сводка в Telegram не ушла: {error}",
                error is null ? "TELEGRAM" : "WARNING");
        });
    }

    /// <summary>Оплата отклонена сервером как "смена не открыта", хотя локальный ID смены
    /// всё ещё был установлен (открыта офлайн и сервер о ней не знает, либо закрыта где-то
    /// ещё — например, в NurCRM). Ту же серверную операцию закрытия здесь не зовём: сервер
    /// уже и так считает её закрытой, нужно только привести локальное состояние/тулбар в
    /// соответствие, а корзину не трогать — набранный чек остаётся, оплатить его можно будет
    /// сразу после того, как кассир заново откроет смену.</summary>
    private void OnShiftDesyncDetected(object? sender, EventArgs e)
    {
        // Событие приходит из потока оплаты, а ниже — окно и тулбар.
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnShiftDesyncDetected(sender, e));
            return;
        }

        if (!_session.IsShiftOpen)
            return;

        PosLogger.Log("Shift desync detected after failed payment — resetting local shift state.", "PAYMENT");

        var rejectedShiftId = NurMarketKassa.PosApp.ActiveShiftId;
        NurMarketKassa.PosApp.ActiveShiftId = null;
        ShiftService.IsShiftOpen = false;
        NurMarketKassa.App.SyncToSession(_session);
        // 2026-09-26: и на диске — иначе при медленном ответе сервера ShiftStateService.RefreshAsync
        // откатывается на сохранённое состояние и возвращает ту же закрытую смену.
        OfflinePosStateStore.SaveFromApp(OfflinePosStateStore.ReadShiftCashBalance());

        _shiftCashBalance = 0m;
        UpdateShiftBalanceUi();
        _viewModel.Toolbar.NotifyShiftStateChanged();
        _viewModel.Catalog.StatusText = Tr.T("Смена закрыта на сервере — откройте смену заново.", "Смена серверде жабылган — сменаны кайра ачыңыз.", "The shift was closed on the server — open the shift again.", "Vardiya sunucuda kapatıldı — vardiyayı yeniden açın.", "Smena serverda yopilgan — smenani qaytadan oching.");
        _customerDisplay.CloseForSession();

        ResyncShiftAfterDesyncAsync(rejectedShiftId).FireAndForget("смена: пересинхронизация после расхождения");
    }

    /// <summary>2026-12-26 (логи сервера, п. 2): внесение/изъятие не записано — сервер отказал (403 нет права «Менять: кассы», shift_closed). Заметное сообщение, которое кассир
    /// закрывает сам (не окно поверх оплаты); один раз на новую отметку отказа. Операция остаётся в «Неотправленном» с той же причиной.</summary>
    private void OnCashFlowRefused(string text) =>
        Dispatcher.UIThread.Post(() =>
        {
            try { _prompts.ShowNotice(text, keep: true); }
            catch (Exception ex) { PosLogger.Log($"Внесение/изъятие: сообщение об отказе сервера не показано: {ex.Message}", "WARNING"); }
        });

    /// <summary>2026-12-17 («Нур маркет»: сервер всю ночь и день отвечал фоновой отправке «shift_closed», кассир продавал и не знал): очередь чеков получила от сервера «смена закрыта / не открыта».
    /// Смена на кассе помечается закрытой (как после отказа оплаты — OnShiftDesyncDetected: без смены новый чек не начать, «Открыть смену» откроется при первом товаре), кассир видит заметное сообщение
    /// с причиной и временем (last_shift) и кнопкой «Открыть смену»; чеки в очереди не теряются и уходят сразу после открытия. Раз за «эпизод» (ShiftQueueGate); без связи не вызывается — только по ответу сервера.</summary>
    private void OnQueueShiftClosedByServer(LastShiftInfo? last, int queued) =>
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                // Смену, открытую без связи («offline-…»), не сбрасываем: её сама передаёт серверу сверка смены (ShiftStateService), тут — только сообщение.
                var wasOpen = _session.IsShiftOpen && NurMarketKassa.PosApp.ActiveShiftId?.StartsWith("offline-", StringComparison.OrdinalIgnoreCase) != true;
                PosLogger.Log($"Очередь чеков: сервер ответил «смена закрыта/не открыта» (чеков в очереди {queued}, смена на кассе: {(_session.IsShiftOpen ? NurMarketKassa.PosApp.ActiveShiftId : "не открыта")}){(wasOpen ? " — касса переведена в «смена не открыта»" : "")}.", "SHIFT");
                if (wasOpen)
                    OnShiftDesyncDetected(this, EventArgs.Empty);
                var text = ShiftRefusal.OpenShiftPrompt(last, queued);
                // Кассир посреди оплаты — не перебиваем окном, только заметное сообщение; смена уже не «открыта», дальше всё как при её отсутствии.
                if (!wasOpen || _viewModel.Basket.IsBusy)
                {
                    _prompts.ShowNotice(text, keep: true);
                    return;
                }

                if (await _prompts.ConfirmAsync(text, ShiftRefusal.OpenShiftButton, ShiftRefusal.LaterButton).ConfigureAwait(true) && !_session.IsShiftOpen)
                    await OpenShiftAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Очередь чеков: оповещение «смена закрыта» не показано: {ex.Message}", "SHIFT");
            }
        });

    /// <summary>Сразу после отказа сервера сверяемся с ним: касса могла держать устаревший номер,
    /// а своя смена открыта — тогда следующее «Оплатить» пройдёт. Если своей смены нет, её
    /// предложит открыть EnsureShiftBeforePaymentAsync.</summary>
    private async Task ResyncShiftAfterDesyncAsync(string? rejectedShiftId)
    {
        try
        {
            await RefreshShiftStateAsync(_windowCts.Token).ConfigureAwait(true);
            if (!_session.IsShiftOpen)
                PosLogger.Log("Сверка после отказа: своей открытой смены на сервере нет — при оплате касса предложит открыть смену.", "SHIFT");
            else if (string.Equals(_session.ActiveShiftId, rejectedShiftId, StringComparison.OrdinalIgnoreCase))
                PosLogger.Log($"Сверка после отказа: сервер отказал в продаже по смене {rejectedShiftId}, но в списке смен она открыта (касса {App.PosCashboxId}).", "SHIFT");
            else
                PosLogger.Log($"Сверка после отказа: найдена своя открытая смена {_session.ActiveShiftId} — касса перешла на неё.", "SHIFT");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Сверка смены после отказа сервера не удалась: {ex.Message}", "SHIFT");
        }
    }

    /// <summary>См. BasketPanelViewModel.EnsureShiftBeforePayment: без смены сначала сверка с
    /// сервером (своя смена могла открыться на сайте или остаться с прошлого запуска), а если
    /// своей смены нет — окно «Открыть смену», как при добавлении первого товара.</summary>
    private async Task<bool> EnsureShiftBeforePaymentAsync()
    {
        // 2026-11-20 (живая проверка «Автозапчастей»): после выбора клиента «СТО / мастер» в окне оплаты чек пересчитывается и PayCoreAsync вызывается заново из фонового потока
        // (ConfigureAwait(false)) — быстрая сверка смены возвращалась сразу, ApplyShiftAgeUi() трогал пилюлю смены не из UI-потока: «Call from invalid thread», оплата не открывалась.
        if (!Dispatcher.UIThread.CheckAccess())
            return await Dispatcher.UIThread.InvokeAsync(EnsureShiftBeforePaymentAsync);
        // 2026-12-11 (аудит Android 11.12, п. 4.1 и 7.2): проверка входа (быстрый автовход) и сверка смены на запуске теперь идут в фоне, чтобы окно
        // открывалось быстрее, — оплата их дожидается (вход — до 3,5 с при связи, смена — до 8 с). Сервер отклонил вход — оплату не проводим, чек остаётся.
        var startupBlock = await PaymentStartupGate.BeforePaymentAsync(
            !ServerOutageMonitor.IsOutage && !App.GetRequiredService<IAutonomousAuthService>().IsCurrentSessionAutonomous, _windowCts.Token).ConfigureAwait(true);
        if (startupBlock is not null)
        {
            _viewModel.Basket.CartMessage = startupBlock;
            SessionExpiryMonitor.RemindIfDue(fromAction: true);
            return false;
        }
        // 2026-10-22 (аудит новой сборки, П1): смена «открыта», но сервер мог закрыть её сам — быстрая сверка (до 4 с,
        // не чаще раза в 15 с) перед оплатой; чек в корзине при этом не трогаем.
        // 2026-12-03 (оплата не ждёт сервер): ждём сверку не больше 1 с (было 4 с) — дальше оплата идёт, а сверка дорабатывает в фоне (до тех же 4 с) и, если сервер закрыл смену,
        // применит «закрыта сервером» (ApplyShiftClosedByServer) как и сторож смены раз в 90 с; сервер сам откажет продаже в закрытой смене. Если закрытие УЖЕ известно, смена не «открыта» и ветка ниже блокирует оплату.
        if (_session.IsShiftOpen)
            await Task.WhenAny(CheckShiftOnServerAsync(TimeSpan.FromSeconds(4)), Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(true);
        if (_session.IsShiftOpen)
        {
            // 2026-10-22 (смена 23 ч): 23 ч и больше — строка под чеком при каждой оплате (оплату не блокирует).
            ApplyShiftAgeUi();
            if (_shiftAgeLevel >= ShiftAgeLevel.Late && _shiftAgeLine.Length > 0)
                _viewModel.Basket.CartMessage = _shiftAgeLine;
            return true;
        }
        if (ServerShiftClosedState.Current is { } closedByServer)
            _viewModel.Basket.CartMessage = ServerShiftTexts.Block(closedByServer);

        PosLogger.Log("PAY: смена не открыта — сверка с сервером перед оплатой.", "SHIFT");
        try
        {
            await RefreshShiftStateAsync(_windowCts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        if (_session.IsShiftOpen)
            return true;

        await OpenShiftAsync().ConfigureAwait(true);
        return _session.IsShiftOpen;
    }

    /// <summary>2026-11-01 (живая проверка 1.17.72): после возврата долгового чека «Касса:» держала 983 до F5. Поправка ящика (ExchangeCashCorrections) записывается в фоне,
    /// когда сверка с сервером уже закончена — позже обычного обновления шапки после возврата — и поднимает только PosDataEvents.SalesChanged, на который шапка не подписывалась.
    /// Теперь любое такое оповещение пересчитывает шапку локально (без запроса к серверу: остаток сервера из кэша + поправки + внесения/изъятия); подряд идущие оповещения
    /// склеиваются в один пересчёт. Событие приходит и из фоновых потоков — пересчёт в потоке интерфейса.</summary>
    private int _balanceUiRecalcQueued;

    private void OnPosDataChangedShiftBalance()
    {
        if (Interlocked.Exchange(ref _balanceUiRecalcQueued, 1) == 1)
            return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            Volatile.Write(ref _balanceUiRecalcQueued, 0);
            if (_session.IsShiftOpen)
                UpdateShiftBalanceUi();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>2026-11-01 (Д-4, живая проверка NBS): шапка «Касса: X сом» оставалась на языке прошлого шага до следующего обновления остатка.
    /// Пересчёт — после смены словаря (Post), чтобы Tr.T уже видел новый язык.</summary>
    private void OnLanguageChangedShiftBalance() =>
        Avalonia.Threading.Dispatcher.UIThread.Post(UpdateShiftBalanceUi, Avalonia.Threading.DispatcherPriority.Background);

    /// <summary>2026-11-29 (решение владельца «сумма кассы видна только в отчётах Z и X»): строки «Касса: N сом» в шапке, строке состояния и меню больше нет.
    /// Сумма по-прежнему считается (EffectiveShiftCashBalance — для Z/X, закрытия смены, защиты изъятия, автозакрытия), а метод обновляет остальное: меню (кассир, смена), плашку возраста смены.</summary>
    private void UpdateShiftBalanceUi()
    {
        // 2026-10-22 (аудит новой сборки, П1): открыта смена — «закрыта сервером» больше не актуально.
        if (_session.IsShiftOpen)
            ServerShiftClosedState.Clear();
        _viewModel.SideMenu.RefreshSessionInfo();
        UpdateHeaderCash(); // 2026-12-07: «Касса: N сом» наверху, если функция включена

        // 2026-10-22 (смена 23 ч): смена закрыта/другая — плашку убрать; открыта и время известно — показать по возрасту.
        ApplyShiftAgeUi();
        ShiftAgeCloseButton.Content = ServerShiftTexts.CloseShiftButton();
    }

    /// <summary>2026-11-06: «Неотправленное» → «Войти» при недействительной сессии (тот же переход на экран входа, что у вопроса «Сессия истекла»).</summary>
    internal Task SignInAgainAsync() => NavigateToLoginAsync();

    /// <param name="keepSavedLogin">2026-10-18, ревью безопасности: true — отказ по доступу «Интерфейс кассира»:
    /// сохранённый вход (auth.dat) НЕ стирается, чтобы после включения доступа на сайте войти снова (и без связи).</param>
    private async Task NavigateToLoginAsync(bool keepSavedLogin = false)
    {
        try
        {
            if (!_windowCts.IsCancellationRequested)
                SaveApplicationState();
            _windowCts.Cancel();
        }
        catch (ObjectDisposedException ex)
        {
            PosLogger.Log($"Window already closing: {ex.GetType().Name}", "DEBUG");
        }

        // 2026-10-18, ревью безопасности (П4): выход — облачные настройки следующего входа получаются заново, отложенная
        // отправка этого пользователя не уйдёт под чужим входом.
        SettingsCloudSync.OnUserChanged(null);
        App.AuthApi.ClearSession();
        // Logout is explicit: remove the DPAPI session as well as in-memory tokens.
        if (!keepSavedLogin)
        {
            await App.GetRequiredService<NurMarketKassa.Core.Contracts.IAuthSessionManager>()
                .ClearSessionAsync()
                .ConfigureAwait(true);
            OfflineAuthSessionStore.Clear();
        }
        App.PosCashboxId = null;
        // App.PosCashboxId (NurMarketKassa.AvaloniaHost.App) и PosApp.PosCashboxId
        // (Infrastructure) — два НЕЗАВИСИМЫХ статических поля, несмотря на похожие имена;
        // NurMarketKassa.App.PosCashboxId — тонкий мост поверх второго. Открытие смены
        // (CashShiftService.EnsurePosCashboxIdAsync) читает именно PosApp.PosCashboxId —
        // без этой строчки при выходе он оставался от ПРЕДЫДУЩЕГО аккаунта, и при входе
        // в другую компанию касса пыталась открыть смену с чужим/несуществующим ID кассы
        // (сервер отвечал "cashbox: Обязательное поле").
        PosApp.PosCashboxId = null;
        _session.ActiveShiftId = null;
        _session.ActiveTerminal = null;
        _session.PosCashboxDisplayName = null;
        _session.IsOfflineBootstrap = false;
        _session.OfflineBootstrapMessage = null;
        App.IsOfflineBootstrap = false;
        App.OfflineBootstrapMessage = null;

        Hide();

        var login = App.GetRequiredService<LoginWindow>();
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = login;

        login.Show();

        _allowMainWindowClose = true;
        try
        {
            Close();
        }
        finally
        {
            _allowMainWindowClose = false;
        }
    }

    private void ApplyFullscreenPreference()
    {
        if (!UserPreferences.Instance.Fullscreen)
            return;

        CanResize = false;
        FullscreenHelper.ApplyToMainWindow(this);
    }
}
