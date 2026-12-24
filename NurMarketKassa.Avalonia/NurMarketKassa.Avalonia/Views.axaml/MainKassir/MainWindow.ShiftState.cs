// 2026-12-18 (волна 2 аудита): вынесено из MainWindow.axaml.cs без изменений — синхронизация состояния смены с сервером, применение открытия и закрытия смены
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
    private async Task RefreshShiftStateAsync(CancellationToken cancellationToken, TimeSpan? balanceTimeout = null)
    {
        using var critical = ApiThrottle.BeginCritical(); // 2026-10-30: сверка смены (запуск, «Оплатить») — критичный запрос, при 429 выходит первым после паузы
        try
        {
            // 2026-09-10: автономный (офлайн) режим — реальных касс/смен на сервере не
            // существует, ConstructionCashboxesListAsync/ConstructionShiftsListAsync ниже — оба
            // реальный HTTP к NurCRM, которого в этом режиме нет вообще. Раньше уходили в сеть
            // при КАЖДОМ запуске (ловились внешним catch, не роняли кассу, но добавляли задержку
            // на заведомо обречённый запрос — то самое "почему долгий вход", только для
            // автономного режима). Кассе тут достаточно любого стабильного локального ID.
            // 2026-09-12: IsCurrentSessionAutonomous, не OfflineModeHelper.UseLocalOperations —
            // тот остаётся true до конца сессии, даже если интернет потом появился, и тогда
            // обычный (не автономный) аккаунт навсегда застревал бы с фиктивным ID кассы вместо
            // настоящего с сервера.
            if (App.GetRequiredService<IAutonomousAuthService>().IsCurrentSessionAutonomous)
            {
                // Автономная сессия с уже выставленным локальным ID (продолжение предыдущего
                // запуска) — трогать нечего, и уж точно не ходить в сеть за списком касс (см.
                // комментарий 2026-09-10 ниже) — только реальный первый вход в этой сессии.
                if (string.IsNullOrWhiteSpace(App.PosCashboxId))
                {
                    const string localCashboxId = "offline-cashbox";
                    App.PosCashboxId = localCashboxId;
                    NurMarketKassa.App.PosCashboxId = localCashboxId;
                    _session.ActiveTerminal = localCashboxId;
                    _session.PosCashboxDisplayName = Tr.T("Локальная касса", "Жергиликтүү касса", "Local till", "Yerel kasa", "Mahalliy kassa");
                    NurMarketKassa.App.PosCashboxDisplayName = _session.PosCashboxDisplayName;
                }
            }
            else
            {
                // 2026-09-14, живой баг: "Оплата не прошла — cashbox_id: Касса не найдена или не
                // принадлежит этому филиалу". Раньше весь список касс запрашивался и сверялся
                // ТОЛЬКО когда App.PosCashboxId был пуст — если он уже был заполнен (восстановлен
                // из прошлой сессии через PosAppBridge.SyncFromSession/session.ActiveTerminal),
                // блок ниже целиком пропускался. Если админ на сервере переназначил кассира на
                // другой филиал или переместил/удалил кассу, старый ID так и оставался в
                // App.PosCashboxId навсегда — каждая попытка оплаты падала с этой ошибкой, и
                // кассир не мог понять, откуда она берётся (сама касса открывалась нормально).
                // Теперь уже выбранная касса тоже сверяется со свежим списком с сервера; если её
                // там больше нет — выбор происходит заново, тем же путём, что при первом входе
                // (PreferredCashboxId, иначе первая активная), вместо того чтобы зависать на
                // мёртвом ID до следующей переустановки/сброса кассы.
                //
                // 2026-09-12: короткий явный таймаут — на машине с протухшей NurCRM-сессией этот
                // запрос не отвечает ошибкой мгновенно, а висит до дефолтного таймаута HttpClient
                // (десятки секунд), из-за чего сам вход в кассу выглядел как "очень долгий".
                // Таймаут ловим ЛОКАЛЬНО (когда сработал именно он, а не настоящая внешняя
                // отмена cancellationToken) — иначе он попал бы под catch(OperationCanceledException)
                // {throw;} ниже, который предназначен для настоящей отмены (закрытие кассы), и
                // вместо мягкого "кассу не выбрали, попробуем в другой раз" уронил бы весь вход.
                JsonElement? rawListOrNull = null;
                // 2026-10-04, стенд «сбои сервера»: сервер не отвечает (ServerOutageMonitor) — касса
                // остаётся на своей кассе без запроса списка. Раньше этот запрос (до 6 с) и остаток смены
                // ниже (до 6 с) шли и в аварии: запуск кассы и «Оплатить» без открытой смены ждали сеть
                // до 12 с на каждый раз.
                // 2026-11-06 (шаг 11): список открытых смен запрашивается сразу, параллельно со списком касс; ShiftStateService.RefreshAsync заберёт этот же запрос.
                if (!ServerOutageMonitor.IsOutage)
                    ShiftStateService.PrefetchOpenShifts(App.ShiftApi, cancellationToken);
                if (!ServerOutageMonitor.IsOutage)
                try
                {
                    // 2026-10-30 (приёмка 1.17.65, «Важно» 2): 429 — «Сервер занят»: до трёх попыток с паузой Retry-After (каждой — 6 с + остаток паузы).
                    rawListOrNull = await ApiThrottle.RunWithRetryAsync(async () =>
                    {
                        using var cashboxTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        cashboxTimeoutCts.CancelAfter(TimeSpan.FromSeconds(6) + ApiThrottle.RemainingBlock);
                        return await App.ShiftApi.ConstructionCashboxesListAsync(cashboxTimeoutCts.Token).ConfigureAwait(true);
                    }, 3, null, cancellationToken).ConfigureAwait(true);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    PosLogger.Log("Список касс не получен за 6с (протухшая сессия/нет сети) — пробуем позже.", "SHIFT");
                }
                catch (Exception ex) when (ApiThrottle.IsThrottled(ex) && !cancellationToken.IsCancellationRequested)
                {
                    // Не «SHIFT refresh failed» с пропуском всего остального (смена выглядела закрытой, касса 0,00): идём дальше на последнем известном состоянии.
                    PosLogger.Log("Список касс не получен: сервер занят (429) — смена и касса остаются по последнему известному состоянию, повтор позже.", "SHIFT");
                    ScheduleShiftRefreshAfterBusy();
                }

                if (rawListOrNull is { } rawList)
                {
                var cashboxes = CartDisplayHelper.ListCashboxes(rawList);
                // 2026-09-14: сверяем именно PosApp.PosCashboxId, а не App.PosCashboxId — это
                // РАЗНЫЕ статические поля (см. комментарий в NavigateToLoginAsync ниже), и именно PosApp.
                // PosCashboxId реально уходит в тело запроса оплаты (PosCheckoutService.
                // BuildCheckoutRequestBody). App.PosCashboxId — UI-слойное зеркало, синхронизация
                // с PosApp одностороння (PosAppBridge.SyncToSession читает ИЗ PosApp, не пишет
                // в него), поэтому проверка и запись здесь должны идти именно через PosApp,
                // иначе кассир видит "касса выбрана" в интерфейсе, а сервер всё равно получает
                // старый мёртвый ID при оплате.
                // 2026-09-14: PosApp.RejectedCashboxIds — кассы, которые сервер уже реально
                // отверг ("не принадлежит этому филиалу") за эту сессию, см. PosCheckoutService/
                // CashShiftService.TryReassignCashboxAsync — список от сервера сам по себе не
                // фильтруется по филиалу, поэтому "есть в списке" одно не гарантирует, что она
                // подходит; известно отвергнутую точно не выбираем заново при входе.
                var currentStillValid = !string.IsNullOrWhiteSpace(PosApp.PosCashboxId)
                    && !PosApp.RejectedCashboxIds.Contains(PosApp.PosCashboxId)
                    && cashboxes.Any(c => c.Id == PosApp.PosCashboxId);

                if (!currentStillValid)
                {
                var preferredId = UserPreferences.Instance.PreferredCashboxId;
                // 2026-09-07: сохранённый PreferredCashboxId может принадлежать ДРУГОЙ компании
                // (кассир сменился на аккаунт другой компании через «Сменить кассира» или релогин) —
                // сервер отвечал "cashbox: Обязательное поле" при открытии смены с чужим ID кассы.
                // Поэтому доверяем ему только если он реально есть в списке касс ТЕКУЩЕЙ компании
                // и сервер её ещё не отвергал за эту сессию (см. PosApp.RejectedCashboxIds).
                var preferredMatch = string.IsNullOrWhiteSpace(preferredId) || PosApp.RejectedCashboxIds.Contains(preferredId)
                    ? default
                    : cashboxes.FirstOrDefault(c => c.Id == preferredId);

                if (preferredMatch.Id != null)
                {
                    // Кассир вручную выбрал кассу в настройках — она перекрывает автовыбор
                    // (тот берёт первую активную и может ошибиться филиалом).
                    App.PosCashboxId = preferredMatch.Id;
                    NurMarketKassa.App.PosCashboxId = preferredMatch.Id;
                    PosApp.PosCashboxId = preferredMatch.Id;
                    _session.ActiveTerminal = preferredMatch.Id;
                    _session.PosCashboxDisplayName = preferredMatch.DisplayName;
                    NurMarketKassa.App.PosCashboxDisplayName = preferredMatch.DisplayName;
                    PosApp.PosCashboxDisplayName = preferredMatch.DisplayName;
                }
                else
                {
                    // 2026-09-14: тот же список cashboxes, что и выше (не TryFirstCashbox с нуля) —
                    // тот не знает про PosApp.RejectedCashboxIds и мог бы вернуть уже отвергнутую
                    // сервером кассу заново.
                    // 2026-09-17: раньше здесь была своя копия "первая активная по порядку ответа
                    // сервера" без учёта имени кассы — из-за этого касса при перезапуске могла
                    // выбрать не "Основную"/"Главную", даже когда она есть в списке (см.
                    // CartDisplayHelper.PreferMainCashbox — та же логика, что и TryFirstCashbox).
                    var unrejected = cashboxes.Where(c => !PosApp.RejectedCashboxIds.Contains(c.Id)).ToList();
                    var fallback = CartDisplayHelper.PreferMainCashbox(unrejected) ?? default;

                    if (fallback.Id != null)
                    {
                        App.PosCashboxId = fallback.Id;
                        NurMarketKassa.App.PosCashboxId = fallback.Id;
                        PosApp.PosCashboxId = fallback.Id;
                        _session.ActiveTerminal = fallback.Id;
                        _session.PosCashboxDisplayName = fallback.DisplayName;
                        NurMarketKassa.App.PosCashboxDisplayName = fallback.DisplayName;
                        PosApp.PosCashboxDisplayName = fallback.DisplayName;
                    }
                }
                }
                }
            }

            await _shiftStateService.RefreshAsync(cancellationToken).ConfigureAwait(true);
            NurMarketKassa.App.SyncToSession(_session);
            // Обновление смены могло перевести кассу на кассу найденной смены кассира (см.
            // ShiftStateService.RefreshAsync) — итоги ниже должны смотреть туда же.
            App.PosCashboxId = NurMarketKassa.App.PosCashboxId;

            // 2026-09-12: тот же баг, что уже поправлен в ShiftStateService.RefreshAsync (см. её
            // комментарий) — здесь была ВТОРАЯ, отдельная копия того же неверного условия,
            // которая тут же затирала уже корректно посчитанный ShiftStateService баланс своим
            // собственным, застревающим на 0.00 для обычного (не автономного) аккаунта, который
            // просто открыл смену без сети в моменте.
            if (_session.IsShiftOpen)
            {
                // 2026-10-04: чеки офлайн-очереди, которых нет в остатке, — снимок ДО запроса остатка
                // (см. OfflineQueueCash и EffectiveShiftCashBalance).
                _queueCashAtBalance = OfflineQueueCash.Snapshot(_session.ActiveShiftId);
                if (App.GetRequiredService<IAutonomousAuthService>().IsCurrentSessionAutonomous)
                {
                    _shiftCashBalance = OfflinePosStateStore.ReadShiftCashBalance();
                    // Автономный режим не ходит на сервер — разбивки продаж (как в вебе) взять
                    // неоткуда, диалог закрытия смены покажет только "Остаток по системе".
                    _shiftTotals = null;
                }
                else if (ServerOutageMonitor.IsOutage)
                {
                    // 2026-10-04: сервер не отвечает — остаток по кассе, без ожидания (см. выше);
                    // разбивка остаётся последней полученной.
                    _shiftCashBalance = OfflinePosStateStore.ReadShiftCashBalance();
                }
                else
                {
                    using var balanceTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    var effectiveBalanceTimeout = balanceTimeout ?? TimeSpan.FromSeconds(6);
                    balanceTimeoutCts.CancelAfter(effectiveBalanceTimeout);
                    try
                    {
                        // 2026-09-12: один и тот же ответ используется и для баланса, и для
                        // разбивки (Начальная сумма/Продажи/Наличными/Безналичными как в вебе) —
                        // не делаем второй сетевой запрос ради второго набора чисел.
                        var shiftsList = await App.ShiftApi.ConstructionShiftsListAsync(openOnly: true, ct: balanceTimeoutCts.Token).ConfigureAwait(true);
                        _shiftCashBalance = ShiftBalanceHelper.FindOpenShiftBalance(shiftsList, App.PosCashboxId)
                            ?? OfflinePosStateStore.ReadShiftCashBalance();
                        _shiftTotals = ShiftBalanceHelper.FindOpenShiftTotals(shiftsList, App.PosCashboxId);
                        WarnIfShiftOfOtherCashier(shiftsList);
                        // 2026-09-12, временная диагностика по жалобе "не отображаешь подробно" —
                        // снять после подтверждения, что разбивка реально доходит до диалога.
                        PosLogger.Log(
                            $"totals fetch: cashboxId={App.PosCashboxId}, balance={_shiftCashBalance}, found={_shiftTotals is not null}, " +
                            $"opening={_shiftTotals?.OpeningCash?.ToString() ?? "null"}, " +
                            $"totalSales={_shiftTotals?.TotalSales?.ToString() ?? "null"}, " +
                            $"cash={_shiftTotals?.CashSales?.ToString() ?? "null"}, " +
                            $"nonCash={_shiftTotals?.NonCashSales?.ToString() ?? "null"}, " +
                            $"rawKind={shiftsList.ValueKind}",
                            "SHIFT");
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        // Сработал НАШ таймаут, а не настоящая отмена извне (закрытие
                        // кассы) — откатываемся на локальный остаток, а не прокидываем
                        // исключение дальше в catch(OperationCanceledException){throw;} ниже,
                        // который предназначен именно для настоящей внешней отмены.
                        // 2026-09-12: живой случай — этот конкретный сервер/сессия молча не
                        // укладывались в 6с (тот же "протухший" эффект, что чинили для входа),
                        // из-за чего разбивка в закрытии смены никогда не успевала дойти.
                        PosLogger.Log($"totals/balance fetch TIMED OUT after {effectiveBalanceTimeout.TotalSeconds:0}s — используем локальный кэш.", "SHIFT");
                        _shiftCashBalance = OfflinePosStateStore.ReadShiftCashBalance();
                        _shiftTotals = null;
                    }
                    catch (Exception ex) when (ApiThrottle.IsThrottled(ex) && !cancellationToken.IsCancellationRequested)
                    {
                        // 2026-10-30 (приёмка 1.17.65, «Важно» 2): сервер занят — остаток и разбивка остаются прежними (не 0,00), повтор после паузы.
                        PosLogger.Log("totals/balance fetch: сервер занят (429) — оставляю последний известный остаток кассы.", "SHIFT");
                        _shiftCashBalance = _shiftCashBalance ?? OfflinePosStateStore.ReadShiftCashBalance();
                        ScheduleShiftRefreshAfterBusy();
                    }
                }
            }

            if (!_session.IsShiftOpen)
                _shiftTotals = null; // 2026-12-05: смену закрыли (в том числе не отсюда)

            _viewModel.Toolbar.RefreshUserTitle();
            _viewModel.Toolbar.Status.RefreshFromSession();
            UpdateShiftBalanceUi();
            _viewModel.Toolbar.NotifyShiftStateChanged();

            if (_session.IsShiftOpen)
                _viewModel.Catalog.SetRoutineStatus(Tr.T("Смена открыта", "Смена ачык", "Shift open", "Vardiya açık", "Smena ochiq")); // 2026-11-06 (Д4-07): служебная строка

            // Остались внесения/изъятия, не дошедшие до сервера в прошлый раз (касса была без
            // сети или её закрыли раньше) — дошлём в фоне.
            if (_session.IsShiftOpen && ShiftCashOperationsStore.PendingForShift(_session.ActiveShiftId).Count > 0)
                RefreshShiftBalanceQuietAsync().FireAndForget("смена: обновление баланса");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"SHIFT refresh failed: {ex.Message}", "SHIFT");
            if (ApiThrottle.IsThrottled(ex))
            {
                // 2026-10-30 (приёмка 1.17.65, «Важно» 2): 429 при запуске оставлял смену закрытой («Открыть смену», «Касса: 0,00») — берём последнее
                // известное состояние смены и кассы и повторяем сверку после паузы сервера.
                try
                {
                    OfflinePosStateStore.RestoreToApp();
                    NurMarketKassa.App.SyncToSession(_session);
                    if (_session.IsShiftOpen)
                        _shiftCashBalance ??= OfflinePosStateStore.ReadShiftCashBalance();
                }
                catch (Exception restoreEx)
                {
                    PosLogger.Log($"SHIFT: последнее известное состояние не восстановлено: {restoreEx.Message}", "SHIFT");
                }

                ScheduleShiftRefreshAfterBusy();
            }

            UpdateShiftBalanceUi();
            _viewModel.Toolbar.NotifyShiftStateChanged();
        }
    }

    private async Task ApplyShiftOpenedAsync(decimal openingCash)
    {
        // 2026-10-18: и из окна «Операции с кассой» — тоже только с доступом «Смены».
        if (!AuthorizeShifts())
            return;
        if (!AuthorizeWorkTimeForShift()) // 2026-11-08: рабочее время ограниченного кассира
            return;
        NurMarketKassa.App.SyncFromSession(_session);
        var result = await _cashShiftService.OpenShiftAsync(openingCash, _windowCts.Token).ConfigureAwait(true);
        if (!result.IsSuccess)
        {
            _prompts.ShowError(result.ErrorMessage ?? Tr.T("Не удалось открыть смену.", "Сменаны ачуу мүмкүн болгон жок.", "Could not open the shift.", "Vardiya açılamadı.", "Smenani ochib bo'lmadi."));
            return;
        }

        if (!string.IsNullOrWhiteSpace(result.InfoMessage) && !result.Resumed)
        {
            // 2026-10-27 (ревью, См-2): предупреждение о потерянном пересчёте ящика прошлой смены — окном, а не тостом, который пропустят.
            // 2026-11-02 (приёмка 1.17.73, п. 1): «Смена открыта без связи (причина)…» — тоже окном: причина и дальнейшие шаги не должны гаснуть.
            if (result.InfoIsWarning || result.IsOffline)
                _prompts.ShowWarning(result.InfoMessage);
            else
                _prompts.ShowToast(result.InfoMessage);
        }

        // 2026-11-01 (жалоба клиента «сумма не меняется»): суммы открытия — в журнал (что ввёл кассир, что у смены на самом деле).
        PosLogger.Log($"Открытие смены (окно кассы): введено {openingCash:0.00}, итог в кассе {(result.Balance ?? openingCash):0.00}, смена {NurMarketKassa.PosApp.ActiveShiftId}, " +
                      $"{(result.IsOffline ? "без связи (будет передана серверу)" : result.Resumed ? "продолжена уже открытая" : "открыта новая")}.", "SHIFT");

        NurMarketKassa.App.SyncToSession(_session);
        App.PosCashboxId = NurMarketKassa.App.PosCashboxId;
        DismissMidnightClosedNotice(); // 2026-12-05
        // 2026-11-08: автоотметка прихода в табеле (если включена в настройках; по умолчанию выкл) — к деньгам смены отношения не имеет.
        StaffAutoMark.OnShiftOpened();
        SyncService.Current?.SendQueueAfterShiftOpened(); // 2026-12-17: чеки, ждавшие смену («смена закрыта» от сервера), уходят сразу, а не на следующем такте

        _shiftCashBalance = result.Balance ?? openingCash;
        UpdateShiftBalanceUi();
        _viewModel.Toolbar.NotifyShiftStateChanged();
        // 2026-10-17: текст меню уже поставил UpdateShiftBalanceUi (он же скрывает сумму при слепом пересчёте).
        // 2026-10-20 (живой аудит кассы, К18): «Остаток: 0,00» под поиском не менялся после продаж и путал с «Касса» в шапке —
        // теперь это явно начальная сумма и время открытия (текущая сумма — в шапке).
        // 2026-10-27 (аудит кассы, С-11): сервер вернул УЖЕ открытую смену — начальная сумма и время у неё свои (result.Balance и
        // ResumedOpenedAt), а не введённые кассиром; текущий остаток шапки тут же подтягиваем с сервера.
        var openedText = (result.Resumed ? result.ResumedOpenedAt : null)?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)
            ?? DateTime.Now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        var openingText = MoneyText.Som(result.Resumed ? result.Balance ?? openingCash : openingCash);
        _viewModel.Catalog.StatusText = result.Resumed
            ? Tr.T($"Смена продолжена с {openedText}, начальная сумма {openingText}.", $"Смена {openedText} баштап улантылды, баштапкы сумма {openingText}.",
                $"Shift continued since {openedText}, opening cash {openingText}.", $"Vardiya {openedText} itibarıyla devam ediyor, başlangıç tutarı {openingText}.",
                $"Smena {openedText} dan davom etdi, boshlang'ich summa {openingText}.")
            : Tr.T($"Смена открыта в {openedText}, начальная сумма {openingText}.", $"Смена {openedText} ачылды, баштапкы сумма {openingText}.",
            $"Shift opened at {openedText}, opening cash {openingText}.", $"Vardiya {openedText} açıldı, başlangıç tutarı {openingText}.",
            $"Smena {openedText} da ochildi, boshlang'ich summa {openingText}.");
        if (result.Resumed)
            RefreshShiftBalanceQuietAsync().FireAndForget("смена: обновление баланса");
        if (result.IsOffline && !result.Resumed)
            _viewModel.Catalog.StatusText = Tr.T($"Смена открыта без связи в {openedText}, начальная сумма {openingText}. Будет передана на сервер, когда появится связь.",
                $"Смена {openedText} байланышсыз ачылды, баштапкы сумма {openingText}. Байланыш пайда болгондо серверге өткөрүлөт.",
                $"Shift opened without a connection at {openedText}, opening cash {openingText}. It will be handed to the server once there is a connection.",
                $"Vardiya {openedText} bağlantısız açıldı, başlangıç tutarı {openingText}. Bağlantı gelince sunucuya aktarılacak.",
                $"Smena {openedText} da aloqasiz ochildi, boshlang'ich summa {openingText}. Aloqa paydo bo'lganda serverga o'tkaziladi.");
        if (CustomerDisplayGate.Active) // 2026-12-11: не куплен «Касса Плюс» — окно не открывается (значение настройки не трогаем)
        {
            var displayResult = _customerDisplay.OpenForSession(this, "открытие смены");
            if (displayResult.IsSuccess)
                Dispatcher.UIThread.Post(Activate, DispatcherPriority.Background);
        }

        // 2026-11-01 (жалоба клиента «при открытии сумма не меняется»): сервер вернул УЖЕ открытую смену — введённая сумма не применена. Раньше — только тост, который пропускали.
        // Теперь вопрос: «Продолжить смену» (по умолчанию, Esc) или «Закрыть и открыть заново» (закрытие — по обычным правилам: пересчёт, досылка хвостов, с пометкой при необходимости).
        if (result.Resumed && result.ServerRefusedPreviousClose)
        {
            // 2026-11-01 (К2-22, контрольный аудит): сервер только что не закрыл прошлую смену — «Закрыть и открыть заново» привело бы по кругу к тому же. Объясняем и продолжаем.
            PosLogger.Log("Открытие смены: сервер не принял закрытие прошлой смены — кассир уведомлён, смена продолжена (без вопроса «закрыть и открыть заново»).", "SHIFT");
            _prompts.ShowWarning(Tr.T("Сервер не закрыл прошлую смену, поэтому касса продолжает её. Закрыть и открыть заново сейчас не получится — попробуйте позже, когда сервер примет закрытие.\n\n" + result.InfoMessage,
                "Сервер мурунку сменаны жапкан жок, ошондуктан касса аны улантат. Азыр жаап, кайра ачуу мүмкүн эмес — сервер жабууну кабыл алганда кайра аракет кылыңыз.\n\n" + result.InfoMessage,
                "The server did not close the previous shift, so the till continues it. Closing and reopening is not possible right now — try later, when the server accepts the closing.\n\n" + result.InfoMessage,
                "Sunucu önceki vardiyayı kapatmadı, bu yüzden kasa ona devam ediyor. Şu an kapatıp yeniden açmak mümkün değil — sunucu kapanışı kabul edince tekrar deneyin.\n\n" + result.InfoMessage,
                "Server oldingi smenani yopmadi, shuning uchun kassa uni davom ettiradi. Hozir yopib qayta ochib bo'lmaydi — server yopishni qabul qilganda qayta urinib ko'ring.\n\n" + result.InfoMessage));
        }
        else if (result.Resumed)
        {
            var serverOpening = result.Balance ?? openingCash;
            var by = string.IsNullOrWhiteSpace(result.ResumedBy) ? "" : Tr.T($" Открыл: {result.ResumedBy}.", $" Ачкан: {result.ResumedBy}.", $" Opened by: {result.ResumedBy}.", $" Açan: {result.ResumedBy}.", $" Ochgan: {result.ResumedBy}.");
            var when = result.ResumedOpenedAt?.ToString("dd.MM HH:mm", System.Globalization.CultureInfo.InvariantCulture) ?? "—";
            var notApplied = Math.Abs(serverOpening - openingCash) > 0.01m;
            var hint = string.IsNullOrWhiteSpace(result.ResumedHint) ? "" : "\n\n" + result.ResumedHint;
            var question = Tr.T($"Смена уже открыта (с {when}, сумма открытия на сервере {MoneyText.Som(serverOpening)}).{by} {(notApplied ? $"Введённая вами сумма {MoneyText.Som(openingCash)} не применена." : "Введённая сумма совпадает.")} Продолжить эту смену или закрыть её и открыть заново?{hint}",
                $"Смена мурунтан эле ачык ({when} тартып, серверде ачылыш суммасы {MoneyText.Som(serverOpening)}).{by} {(notApplied ? $"Сиз киргизген сумма {MoneyText.Som(openingCash)} колдонулган жок." : "Киргизилген сумма дал келет.")} Бул сменаны улантабызбы же жаап, кайра ачабызбы?{hint}",
                $"The shift is already open (since {when}, opening amount on the server {MoneyText.Som(serverOpening)}).{by} {(notApplied ? $"The amount you entered, {MoneyText.Som(openingCash)}, was not applied." : "The amount you entered matches.")} Continue this shift or close it and open a new one?{hint}",
                $"Vardiya zaten açık ({when} itibarıyla, sunucudaki açılış tutarı {MoneyText.Som(serverOpening)}).{by} {(notApplied ? $"Girdiğiniz {MoneyText.Som(openingCash)} tutarı uygulanmadı." : "Girdiğiniz tutar aynı.")} Bu vardiya devam etsin mi, yoksa kapatıp yeniden mi açalım?{hint}",
                $"Smena allaqachon ochiq ({when} dan, serverdagi ochilish summasi {MoneyText.Som(serverOpening)}).{by} {(notApplied ? $"Siz kiritgan {MoneyText.Som(openingCash)} summa qo'llanmadi." : "Kiritilgan summa mos keladi.")} Bu smenani davom ettiramizmi yoki yopib qaytadan ochamizmi?{hint}");
            var closeAndReopen = await _prompts.ConfirmAsync(question,
                Tr.T("Закрыть и открыть заново", "Жаап, кайра ачуу", "Close and open anew", "Kapat ve yeniden aç", "Yopib qayta ochish"),
                Tr.T("Продолжить смену", "Сменаны улантуу", "Continue the shift", "Vardiyaya devam", "Smenani davom ettirish"),
                danger: true).ConfigureAwait(true);
            PosLogger.Log($"Открытие смены: сервер вернул уже открытую смену (с {when}, у сервера {serverOpening:0.00}, введено {openingCash:0.00}) — кассир выбрал «{(closeAndReopen ? "Закрыть и открыть заново" : "Продолжить смену")}».", "SHIFT");
            if (closeAndReopen)
            {
                await CloseShiftAsync().ConfigureAwait(true);
                if (!_session.IsShiftOpen)
                    await OpenShiftAsync().ConfigureAwait(true);
            }
        }
    }

    // 2026-10-27 (аудит кассы, С-10): закрытие смены идёт не мгновенно (досылка хвостов и очереди, запрос к серверу, до ~20 с).
    // Раньше всё это время касса принимала товары и оплату (набранный чек потом стирался молча), а второй «Закрыть» делал второй Z.
    private int _shiftClosing;

    /// <param name="keepCart">2026-11-28: true — автозакрытие в 23:59 (MainWindow.MidnightShift.cs): чек в корзине не стирается, кассир продолжит его после открытия новой смены.</param>
    /// <param name="onClosed">2026-12-05: смена только что закрыта (до окон и отчёта Z) — автозакрытие берёт отсюда время.</param>
    private async Task ApplyShiftClosedAsync(decimal? closingCash, bool allowWithoutShiftsRight = false,
        ServerShiftReport? reportBeforeClose = null, ShiftBalanceHelper.ShiftTotals? totalsFromCloseDialog = null, bool keepCart = false, Action? onClosed = null)
    {
        if (!_session.IsShiftOpen || (!allowWithoutShiftsRight && !AuthorizeShifts()))
            return;
        if (Interlocked.Exchange(ref _shiftClosing, 1) == 1)
        {
            PosLogger.Log("Закрытие смены уже идёт — повторное нажатие пропущено.", "SHIFT");
            return;
        }

        _viewModel.Basket.SetShiftClosing(true);
        // 2026-11-27 (живой проход, A): ответ сервера на закрытие ждём до 10 с — кассир видит, что касса не зависла.
        var statusBeforeClose = _viewModel.Catalog.StatusText;
        var closingStatus = Tr.T("Закрываю смену, жду ответ сервера…", "Сменаны жабуудамын, сервердин жообун күтөм…", "Closing the shift, waiting for the server…",
            "Vardiya kapatılıyor, sunucu yanıtı bekleniyor…", "Smenani yopyapman, server javobini kutyapman…");
        _viewModel.Catalog.StatusText = closingStatus;
        try
        {
            await ApplyShiftClosedCoreAsync(closingCash, allowWithoutShiftsRight, reportBeforeClose, totalsFromCloseDialog, keepCart, onClosed).ConfigureAwait(true);
        }
        finally
        {
            // Закрытие отменено/не удалось — прежняя строка; смену закрыли в другом месте, пока досылали очередь, — «Смена закрыта.».
            if (_viewModel.Catalog.StatusText == closingStatus)
                _viewModel.Catalog.StatusText = _session.IsShiftOpen ? statusBeforeClose
                    : Tr.T("Смена закрыта.", "Смена жабылды.", "Shift closed.", "Vardiya kapatıldı.", "Smena yopildi.");
            _viewModel.Basket.SetShiftClosing(false);
            Interlocked.Exchange(ref _shiftClosing, 0);
        }
    }

    /// <summary>2026-10-27 (аудит кассы, В-5, В-6): перед закрытием на сервере — (1) внесения/изъятия, не дошедшие до сервера, и
    /// (2) чеки этой смены из офлайн-очереди. Иначе сервер закрывает смену без них: Z занижен, чеки уходят в СЛЕДУЮЩУЮ смену
    /// (SyncService переносит их при отказе «смена закрыта»), а недоставленное изъятие вылезает недостачей на сайте.
    /// false — кассир отказался закрывать, пока не ушло (смена остаётся открытой).</summary>
    /// <param name="unattended">2026-12-06: автозакрытие 23:59 — вопрос «Закрыть всё равно?» не задаётся (ночью некому нажать, смена висела бы открытой): неушедшее остаётся в очереди,
    /// кассиру — плашка до утра.</param>
    private async Task<bool> FlushBeforeShiftCloseAsync(string? shiftId, bool unattended = false)
    {
        if (string.IsNullOrWhiteSpace(shiftId) || shiftId.StartsWith("offline-", StringComparison.OrdinalIgnoreCase)
            || ServerOutageMonitor.IsOutage || App.GetRequiredService<IAutonomousAuthService>().IsCurrentSessionAutonomous)
        {
            // нет сервера / офлайн-смена: хвосты и очередь уйдут сами, закрытие встанет в очередь за ними. 2026-12-06: отклонённые сервером чеки — известны и без связи, о них говорим
            var rejectedOffline = RejectedReceiptsSummary.ForShift(shiftId);
            return !rejectedOffline.Any || await ConfirmCloseWithUnsentAsync(RejectedReceiptsSummary.Phrase(rejectedOffline), unattended).ConfigureAwait(true);
        }

        // 2026-11-03 (С-10, аудит «зависание при медленном сервере»; ревью С-3): на досылку внесений и очереди чеков — 8 с С ПОСЛЕДНЕГО ОТВЕТА сервера (каждый ответ сдвигает срок),
        // общий потолок 30 с. Было: 8 с на всё сразу — на медленном, но живом сервере (3–4 с на запрос) уходили 1–2 операции и вопрос «Закрыть всё равно?» появлялся зря.
        // Не успели — закрытие «с пометкой» (вопрос ниже), досылка продолжится фоном по существующей очереди.
        using var flushCap = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var flushWait = CancellationTokenSource.CreateLinkedTokenSource(_windowCts.Token, flushCap.Token);
        flushWait.CancelAfter(ServerAnswerWait.ForegroundBudget);
        var flushWatch = ServerOutageMonitor.BeginResponseWatch(
            () => { try { flushWait.CancelAfter(ServerAnswerWait.ForegroundBudget); } catch (ObjectDisposedException) { } },
            wait => { try { flushWait.CancelAfter(ServerAnswerWait.ForegroundBudget + wait); } catch (ObjectDisposedException) { } });
        try
        {
        await ShiftCashFlowSync.PushPendingAsync(shiftId, null, flushWait.Token).ConfigureAwait(true);
        var tailOps = ShiftCashOperationsStore.PendingForShift(shiftId);

        var queued = QueuedSalesOfShift(shiftId);
        // 2026-12-22 (аудит №2, Б-2): и возвраты/оплаты долга без связи этой смены (OfflineOperationsStore) — досылаются тем же проходом, иначе смена закрывалась молча.
        var queuedOps = OfflineOperationsStore.PendingCountForShift(shiftId);
        if (queued > 0 || queuedOps > 0)
        {
            PosLogger.Log($"Закрытие смены: в очереди {queued} чек(ов) и {queuedOps} возврат(ов)/оплат(ы) долга этой смены — досылаю до закрытия.", "SHIFT");
            try
            {
                var sync = App.GetRequiredService<SyncService>();
                var cts = flushWait;
                for (var attempt = 0; attempt < 5 && QueuedOfShift(shiftId) > 0 && !cts.IsCancellationRequested; attempt++)
                {
                    await sync.ProbeNowAsync(cts.Token).ConfigureAwait(true);
                    await sync.TriggerSyncNowAsync(cts.Token).ConfigureAwait(true);
                    if (QueuedOfShift(shiftId) > 0)
                        await Task.Delay(1500, cts.Token).ConfigureAwait(true);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Закрытие смены: досылка очереди не завершена: {ex.Message}", "SHIFT");
            }

            queued = QueuedSalesOfShift(shiftId);
            queuedOps = OfflineOperationsStore.PendingCountForShift(shiftId);
        }

        // 2026-12-06 (аудит 06.12, дыра №1): чеки, которые сервер уже ОТКЛОНИЛ (деньги взяты) — в очереди их нет, раньше смена закрывалась молча
        var rejected = RejectedReceiptsSummary.ForShift(shiftId);
        if (tailOps.Count == 0 && queued == 0 && queuedOps == 0 && !rejected.Any)
            return true;

        var parts = new List<string>();
        if (tailOps.Count > 0)
            parts.Add(Tr.T($"внесений/изъятий не записано на сервер: {tailOps.Count}", $"серверге жазылбаган киргизүү/алуулар: {tailOps.Count}",
                $"deposits/withdrawals not yet on the server: {tailOps.Count}", $"sunucuya yazılmamış para giriş/çıkışı: {tailOps.Count}",
                $"serverga yozilmagan kiritish/olishlar: {tailOps.Count}"));
        if (queued > 0)
            parts.Add(Tr.T($"чеков этой смены не отправлено: {queued}", $"ушул сменанын жөнөтүлбөгөн чектери: {queued}",
                $"receipts of this shift not sent: {queued}", $"bu vardiyanın gönderilmemiş fişleri: {queued}", $"shu smenaning yuborilmagan cheklari: {queued}"));
        if (queuedOps > 0)
            parts.Add(Tr.T($"возвратов и оплат долга не отправлено: {queuedOps}", $"жөнөтүлбөгөн кайтаруулар жана карыз төлөмдөрү: {queuedOps}",
                $"refunds and debt payments not sent: {queuedOps}", $"gönderilmemiş iade ve borç ödemeleri: {queuedOps}", $"yuborilmagan qaytarishlar va qarz to'lovlari: {queuedOps}"));
        if (rejected.Any)
            parts.Add(RejectedReceiptsSummary.Phrase(rejected));
        var what = string.Join("; ", parts);
        if (unattended || (tailOps.Count == 0 && queued == 0 && queuedOps == 0))
            return await ConfirmCloseWithUnsentAsync(what, unattended).ConfigureAwait(true);
        return await _prompts.ConfirmAsync(
            Tr.T($"Пока не всё ушло на сервер — {what}. Если закрыть смену сейчас, отчёт сервера (Z) будет без них, а чеки попадут в следующую смену. Закрыть всё равно?",
                $"Азырынча баары серверге жөнөтүлгөн жок — {what}. Сменаны азыр жапсаңыз, сервердин отчёту (Z) аларсыз болот, чектер кийинки сменага түшөт. Баары бир жабасызбы?",
                $"Not everything has reached the server yet — {what}. If you close the shift now, the server report (Z) will not include them, and the receipts will land in the next shift. Close anyway?",
                $"Henüz her şey sunucuya ulaşmadı — {what}. Vardiyayı şimdi kapatırsanız sunucu raporu (Z) bunlar olmadan olur, fişler sonraki vardiyaya düşer. Yine de kapatılsın mı?",
                $"Hali hammasi serverga yetib bormadi — {what}. Smenani hozir yopsangiz, server hisoboti (Z) ularsiz bo'ladi, cheklar keyingi smenaga tushadi. Baribir yopilsinmi?"),
            Tr.T("Закрыть смену", "Сменаны жабуу", "Close shift", "Vardiyayı kapat", "Smenani yopish"),
            Tr.T("Подождать", "Күтүү", "Wait", "Bekle", "Kutish"),
            danger: true).ConfigureAwait(true);
        }
        finally
        {
            flushWatch.Stop();
        }
    }

    /// <summary>2026-12-06: предупреждение при закрытии смены об отклонённых сервером чеках и, при автозакрытии (unattended), — общая запись «закрываю с пометкой» без вопроса:
    /// плашка до утра, сами чеки/операции остаются в очереди и в «Некорректных чеках» (с причиной сервера и кнопками «Повторить отправку» / «Закрыть без отправки»).</summary>
    private async Task<bool> ConfirmCloseWithUnsentAsync(string what, bool unattended)
    {
        if (unattended)
        {
            PosLogger.Log($"Автозакрытие смены: {what} — закрываю с пометкой без вопроса, всё остаётся в очереди/«Некорректных чеках».", "SHIFT");
            _prompts.ShowNotice(Tr.T($"Смена закрыта автоматически, но не всё ушло на сервер — {what}. Это осталось в очереди и в «Некорректных чеках»: проверьте утром.",
                $"Смена автоматтык жабылды, бирок баары серверге жөнөтүлгөн жок — {what}. Бул кезекте жана «Туура эмес чектерде» калды: эртең менен текшериңиз.",
                $"The shift was closed automatically, but not everything reached the server — {what}. It stays in the queue and in “Irregular receipts”: check in the morning.",
                $"Vardiya otomatik kapatıldı ama her şey sunucuya ulaşmadı — {what}. Bunlar kuyrukta ve «Hatalı fişler»de kaldı: sabah kontrol edin.",
                $"Smena avtomatik yopildi, lekin hammasi serverga yetib bormadi — {what}. Bular navbatda va «Noto'g'ri cheklar»da qoldi: ertalab tekshiring."), keep: true);
            return true;
        }
        return await _prompts.ConfirmAsync(
            Tr.T($"Внимание — {what}. Откройте меню ☰ → «Некорректные чеки»: «Повторить отправку» или «Закрыть без отправки». Закрыть смену всё равно?",
                $"Көңүл буруңуз — {what}. ☰ менюсу → «Туура эмес чектер»: «Жөнөтүүнү кайталоо» же «Жөнөтпөй жабуу». Баары бир жабасызбы?",
                $"Attention — {what}. Open menu ☰ → “Irregular receipts”: “Retry sending” or “Close without sending”. Close the shift anyway?",
                $"Dikkat — {what}. Menü ☰ → «Hatalı fişler»: «Göndermeyi tekrarla» veya «Göndermeden kapat». Vardiya yine de kapatılsın mı?",
                $"Diqqat — {what}. ☰ menyu → «Noto'g'ri cheklar»: «Yuborishni takrorlash» yoki «Yubormasdan yopish». Smena baribir yopilsinmi?"),
            Tr.T("Закрыть смену", "Сменаны жабуу", "Close shift", "Vardiyayı kapat", "Smenani yopish"),
            Tr.T("Подождать", "Күтүү", "Wait", "Bekle", "Kutish"),
            danger: true).ConfigureAwait(true);
    }

    private static int QueuedSalesOfShift(string shiftId) =>
        OfflinePendingSalesStore.LoadPendingForSync().Count(e => string.Equals(e.ShiftId, shiftId, StringComparison.OrdinalIgnoreCase));

    /// <summary>2026-12-22 (аудит №2, Б-2): чеки очереди + возвраты/оплаты долга без связи этой смены.</summary>
    private static int QueuedOfShift(string shiftId) => QueuedSalesOfShift(shiftId) + OfflineOperationsStore.PendingCountForShift(shiftId);

    private async Task ApplyShiftClosedCoreAsync(decimal? closingCash, bool allowWithoutShiftsRight,
        ServerShiftReport? reportBeforeClose = null, ShiftBalanceHelper.ShiftTotals? totalsFromCloseDialog = null, bool keepCart = false, Action? onClosed = null)
    {
        NurMarketKassa.App.SyncFromSession(_session);
        // Захватываем ДО закрытия — CloseShiftAsync при успехе обнуляет ActiveShiftId, а
        // _shiftTotals понадобится ниже для отчёта (см. ShowShiftClosedReport).
        var shiftIdBeforeClose = NurMarketKassa.PosApp.ActiveShiftId;
        var totalsBeforeClose = totalsFromCloseDialog ?? _shiftTotals; // 2026-11-27 (A): то, что видел кассир в окне закрытия
        // 2026-10-27 (С-7): «в ящике должно быть» из окна закрытия (то, с чем кассир сверял пересчёт) — запасное ожидаемое для Z,
        // если отчёт сервера не придёт (нет связи): формула Z без внесений, оплат долгов и возвратов расходилась с окном.
        var expectedBeforeClose = EffectiveShiftCashBalance;
        // 2026-11-27 (A, code-review): отчёт сервера окно закрытия получило ДО досылки очереди — если досылать было что (чеки, внесения/изъятия),
        // он неполный, и для Z без ответа сервера он не годится (тогда данные кассы, как раньше).
        if (reportBeforeClose is not null && !string.IsNullOrEmpty(shiftIdBeforeClose))
        {
            var (pendingIn, pendingOut) = ShiftCashOperationsStore.PendingSumsForShift(shiftIdBeforeClose);
            if (QueuedSalesOfShift(shiftIdBeforeClose) > 0 || pendingIn != 0m || pendingOut != 0m)
                reportBeforeClose = null;
        }
        // 2026-12-06: keepCart = автозакрытие в 23:59 — ночью нажать «Закрыть всё равно?» некому, поэтому оно не спрашивает, а закрывает с пометкой (см. FlushBeforeShiftCloseAsync).
        if (!await FlushBeforeShiftCloseAsync(shiftIdBeforeClose, unattended: keepCart).ConfigureAwait(true))
            return;
        if (!_session.IsShiftOpen || !string.Equals(_session.ActiveShiftId, shiftIdBeforeClose, StringComparison.OrdinalIgnoreCase))
            return; // пока ждали, смену закрыл сервер/другое окно
        var result = await _cashShiftService.CloseShiftAsync(closingCash, _windowCts.Token).ConfigureAwait(true);
        var closedWithNote = false;
        // 2026-11-01 (решение владельца «да»): внесения/изъятия смены не успели уйти на сервер — вместо тупика окно «Закрыть смену с пометкой?».
        // Согласие: смена закрывается, расхождение — в журнал смены, «Нестандартные чеки» и владельцу (CashShiftService); операции остаются в очереди
        // и уходят привязанными к ЭТОЙ смене. «Отмена» — смена остаётся открытой.
        if (!result.IsSuccess && result.NeedsUnsentCashConfirm)
        {
            var details = string.IsNullOrWhiteSpace(result.UnsentCashOpsDetails) ? "" : "\n\n" + result.UnsentCashOpsDetails;
            var sum = result.UnsentCashOpsSum.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            var n = result.UnsentCashOpsCount;
            // 2026-12-06: автозакрытие (keepCart) не ждёт «Закрыть с пометкой?» — ночью нажать некому, смена висела бы открытой; операции остаются в очереди с пометкой.
            if (keepCart)
                PosLogger.Log($"Автозакрытие смены: внесения/изъятия не ушли на сервер ({n}, на сумму {sum}) — закрываю с пометкой без вопроса, операции остаются в очереди.", "SHIFT");
            var accepted = keepCart || await _prompts.ConfirmAsync(
                Tr.T($"Не все внесения и изъятия отправлены на сервер ({n}, на сумму {sum}). Закрыть смену с пометкой? Расхождение попадёт в журнал смены и отчёт владельцу.{details}",
                    $"Бардык киргизүүлөр жана алуулар серверге жөнөтүлгөн жок ({n}, суммасы {sum}). Сменаны белги менен жабабызбы? Айырма смена журналына жана ээсинин отчётуна түшөт.{details}",
                    $"Not all deposits and withdrawals have been sent to the server ({n}, total {sum}). Close the shift with a note? The discrepancy goes to the shift log and the owner's report.{details}",
                    $"Tüm para giriş ve çıkışları sunucuya gönderilmedi ({n}, toplam {sum}). Vardiya notla kapatılsın mı? Fark vardiya günlüğüne ve sahibin raporuna işlenir.{details}",
                    $"Barcha kiritish va olishlar serverga yuborilmadi ({n} ta, jami {sum}). Smena izoh bilan yopilsinmi? Farq smena jurnaliga va egasining hisobotiga tushadi.{details}"),
                Tr.T("Закрыть с пометкой", "Белги менен жабуу", "Close with a note", "Notla kapat", "Izoh bilan yopish"),
                Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"),
                danger: true).ConfigureAwait(true);
            if (!accepted)
            {
                PosLogger.Log("Закрытие смены: кассир отказался закрывать с пометкой — внесения/изъятия ещё не ушли, смена остаётся открытой.", "SHIFT");
                return;
            }

            closedWithNote = true;
            result = await _cashShiftService.CloseShiftAsync(closingCash, _windowCts.Token, acceptUnsentCashOps: true).ConfigureAwait(true);
        }

        if (!result.IsSuccess)
        {
            _prompts.ShowError(result.ErrorMessage ?? Tr.T("Не удалось закрыть смену.", "Сменаны жабуу мүмкүн болгон жок.", "Could not close the shift.", "Vardiya kapatılamadı.", "Smenani yopib bo'lmadi."));
            return;
        }

        onClosed?.Invoke(); // 2026-12-05
        _shiftTotals = null; // 2026-12-05: итоги закрытой смены не должны попасть в X следующей
        // 2026-11-02 (приёмка 1.17.73, п. 1): «Смена закрыта офлайн… не отправлено N» и любые предупреждения при закрытии — окном (плашка
        // гасла через несколько секунд, а там числа и что делать дальше); обычное «смена закрыта» — плашка.
        if (!string.IsNullOrWhiteSpace(result.InfoMessage))
        {
            if (keepCart && (result.IsOffline || result.InfoIsWarning))
                _prompts.ShowNotice(result.InfoMessage, keep: true); // 2026-12-06: автозакрытие — окно «Внимание» остановило бы показ Z и сводку; плашка ждёт утра
            else if (result.IsOffline || result.InfoIsWarning)
                _prompts.ShowWarning(result.InfoMessage);
            else
                _prompts.ShowToast(result.InfoMessage);
        }
        // 2026-11-01 (жалоба клиента): суммы закрытия — в журнал (ожидалось в ящике по системе, пересчитано кассиром, разница), без персональных данных.
        PosLogger.Log($"Закрытие смены (окно кассы): смена {shiftIdBeforeClose}, ожидалось в ящике {(expectedBeforeClose is { } exp ? exp.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "—")}, " +
                      $"пересчитано {(closingCash is { } counted ? counted.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "—")}, " +
                      $"разница {(expectedBeforeClose is { } e2 && closingCash is { } c2 ? (c2 - e2).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "—")}, {(result.IsOffline ? "без связи" : "связь есть")}.", "SHIFT");
        // 2026-11-08: автоотметка ухода в табеле — дописывает часы в отметку, поставленную автоматически (если включено в настройках).
        StaffAutoMark.OnShiftClosed();
        if (closedWithNote)
        {
            var noteText = Tr.T("Смена закрыта с пометкой: неотправленные внесения/изъятия записаны в журнал, владельцу сообщено.",
                "Смена белги менен жабылды: жөнөтүлбөгөн киргизүүлөр/алуулар журналга жазылды, ээсине билдирилди.",
                "Shift closed with a note: unsent deposits/withdrawals are logged, the owner is notified.",
                "Vardiya notla kapatıldı: gönderilmeyen para giriş/çıkışları günlüğe yazıldı, sahibine bildirildi.",
                "Smena izoh bilan yopildi: yuborilmagan kiritish/olishlar jurnalga yozildi, egasiga xabar berildi.");
            if (keepCart)
            {
                // 2026-12-06: автозакрытие — без окна (ночью его некому закрыть); плашка ждёт кассира до утра, операции остались в очереди и уйдут сами
                var tail = Tr.T(" Неушедшее осталось в очереди и отправится само — проверьте «Некорректные чеки».",
                    " Жөнөтүлбөгөнү кезекте калды, өзү жөнөтүлөт — «Туура эмес чектер» бөлүмүн текшериңиз.",
                    " What was not sent stays in the queue and will go out by itself — check “Irregular receipts”.",
                    " Gönderilmeyenler kuyrukta kaldı ve kendiliğinden gidecek — «Hatalı fişler» bölümüne bakın.",
                    " Yuborilmaganlar navbatda qoldi va o'zi yuboriladi — «Noto'g'ri cheklar» bo'limini tekshiring.");
                _prompts.ShowNotice(noteText + tail, keep: true);
            }
            else
                _prompts.ShowWarning(noteText);
        }

        if (!keepCart)
            _viewModel.Basket.ClearAfterShiftClose(shiftIdBeforeClose); // 2026-10-17, этап 4: смена — для журнала удалений
        else if (_viewModel.Basket.HasItems)
            PosLogger.Log("Закрытие смены: чек в корзине сохранён (автозакрытие).", "SHIFT"); // 2026-11-28
        NurMarketKassa.App.SyncToSession(_session);

        _shiftCashBalance = result.Balance ?? closingCash ?? 0m;
        UpdateShiftBalanceUi();
        _viewModel.Toolbar.NotifyShiftStateChanged();
        _viewModel.Catalog.StatusText = Tr.T("Смена закрыта.","Смена жабылды.", "Shift closed.", "Vardiya kapatıldı.", "Smena yopildi.");
        _customerDisplay.CloseForSession();

        ShowShiftClosedReport(shiftIdBeforeClose, totalsBeforeClose, result.Totals, _shiftCashBalance ?? 0m, expectedBeforeClose, reportBeforeClose);
    }
}
