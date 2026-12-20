using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir;

/// <summary>
/// 2026-11-28, решение владельца («смена: если нет движения — не закрывай; в продуктовом закрытие по времени 23:59 по компьютеру, должна закрываться сама, если не закрыта,
/// но предупреждать — закрыть и переоткрыть за 2 минуты»). Решения — в чистом MidnightShiftRule (тесты), здесь исполнение: сторожевой таймер, плашка в шапке (та же, что у
/// «смена идёт N ч», ApplyShiftAgeUi), одно уведомление и звук, автозакрытие тем же путём, что кнопка «Закрыть смену» (ApplyShiftClosedAsync): ожидаемая сумма наличных
/// берётся как есть (расхождения нет), офлайн — штатная очередь закрытий, итог — окно Z и сводка в Telegram. Чек в корзине не стирается.
///
/// Что НЕ делаем: смену без движения не закрываем и о ней не предупреждаем; ручное закрытие кнопкой не трогаем; вне сферы «Продуктовый» и при выключенной настройке
/// (ShiftAutoCloseMidnight) молчим; смену с неизвестным временем открытия не датируем (серверная карточка смены ещё не пришла) — ждём; идущую оплату и открытые окна не прерываем
/// (ждём до 15 минут, потом закрываем). Часы — ПК (DateTime.Now), не серверные.
/// </summary>
public partial class MainWindow
{
    private DispatcherTimer? _midnightTimer;
    private int _midnightRunning;
    private int _midnightClosing;
    private string? _midnightShiftId;
    private DateTime _midnightSeenAt;
    private DateTime? _midnightWarnedAt;
    private bool _midnightToastShown;
    private DateTime? _midnightWaitSince;
    private DateTime _midnightMovementAt = DateTime.MinValue;
    private bool _midnightHasMovement;
    private int _midnightAttempts;
    private DateTime _midnightNextAttemptAt = DateTime.MinValue;

    // 2026-12-05: плашка «Смена закрыта автоматически» держится до открытия следующей смены (раньше висела и после того, как смену открывали и закрывали снова).
    private string? _midnightClosedNotice;
    private string? _midnightClosedShiftId;

    /// <summary>Текст предупреждения для плашки в шапке (ApplyShiftAgeUi подставляет его вместо строки про возраст смены); пусто — предупреждения нет.</summary>
    private string _midnightWarnLine = "";

    private static readonly TimeSpan MidnightBusyWait = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan MidnightRetryEvery = TimeSpan.FromMinutes(5);
    private const int MidnightMaxAttempts = 3;

    private void StartMidnightShiftWatch()
    {
        if (_midnightTimer is not null)
            return;
        _midnightTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _midnightTimer.Tick += (_, _) => _ = MidnightShiftTickAsync();
        _midnightTimer.Start();
    }

    private void StopMidnightShiftWatch()
    {
        _midnightTimer?.Stop();
        _midnightTimer = null;
    }

    private void SetMidnightInterval(int seconds)
    {
        if (_midnightTimer is { } t && (int)t.Interval.TotalSeconds != seconds)
            t.Interval = TimeSpan.FromSeconds(seconds);
    }

    private void ResetMidnightState(string? shiftId, DateTime now)
    {
        _midnightShiftId = shiftId;
        _midnightSeenAt = now;
        _midnightWarnedAt = null;
        _midnightToastShown = false;
        _midnightWaitSince = null;
        _midnightAttempts = 0;
        _midnightNextAttemptAt = DateTime.MinValue;
        _midnightMovementAt = DateTime.MinValue;
        _midnightHasMovement = false;
        ClearMidnightWarning();
    }

    private void ClearMidnightWarning()
    {
        SetMidnightInterval(5);
        if (_midnightWarnLine.Length == 0)
            return;
        _midnightWarnLine = "";
        ApplyShiftAgeUi();
    }

    private async Task MidnightShiftTickAsync()
    {
        if (_windowCts.IsCancellationRequested || Interlocked.Exchange(ref _midnightRunning, 1) != 0)
            return;
        try
        {
            var id = _session.ActiveShiftId;
            var now = MidnightShiftRule.Now();
            if (_session.IsShiftOpen && !string.Equals(id, _midnightClosedShiftId, StringComparison.OrdinalIgnoreCase))
                DismissMidnightClosedNotice(); // смену открыли не через кассу (сервер, восстановление)
            if (!_session.IsShiftOpen || string.IsNullOrEmpty(id))
            {
                if (_midnightShiftId is not null || _midnightWarnLine.Length > 0)
                    ResetMidnightState(null, now);
                return;
            }
            if (!string.Equals(_midnightShiftId, id, StringComparison.OrdinalIgnoreCase))
                ResetMidnightState(id, now);
            if (!OperationsGate.MidnightClose(UserPreferences.Instance.ShiftAutoCloseMidnight, MarketSpheres.IsGroceryShop)) // 2026-12-11: автозакрытие 23:59 — раздел «Операции» (платный)
            {
                ClearMidnightWarning();
                return;
            }

            // Время открытия — из карточки смены (ShiftAgeWarning). Не пришла две минуты (смена без связи, автономный вход) — считаем от момента, когда касса увидела смену.
            DateTime? opened = ShiftAgeWarning.Get(id);
            if (opened is null && now - _midnightSeenAt >= TimeSpan.FromMinutes(2))
                opened = _midnightSeenAt;
            if (opened is not { } openedAt)
                return;
            if (now < MidnightShiftRule.WarnFrom(openedAt))
            {
                ClearMidnightWarning();
                return;
            }

            var hasMovement = await MidnightHasMovementAsync(openedAt, force: false).ConfigureAwait(true);
            if (!_session.IsShiftOpen || !string.Equals(_session.ActiveShiftId, id, StringComparison.OrdinalIgnoreCase))
                return; // пока считали, смену закрыли
            var decision = MidnightShiftRule.Evaluate(now, openedAt, hasMovement, true, _midnightWarnedAt);
            switch (decision.Phase)
            {
                case MidnightShiftPhase.None:
                    ClearMidnightWarning();
                    break;
                case MidnightShiftPhase.Warn:
                    ShowMidnightWarning(now, openedAt, decision.TimeLeft);
                    break;
                case MidnightShiftPhase.Close:
                    if (_midnightAttempts >= MidnightMaxAttempts)
                    {
                        ClearMidnightWarning(); // попытки закончились — кассиру сказано закрыть вручную, плашку не держим
                        break;
                    }
                    ShowMidnightWarning(now, openedAt, TimeSpan.Zero);
                    _midnightWaitSince ??= now;
                    if (now < _midnightNextAttemptAt)
                        break;
                    // Идущую оплату не прерываем никогда; открытое окно — ждём до 15 минут (кассир мог оставить его на ночь).
                    if (_viewModel.Basket.IsBusy || (WorkTimeBusy() && now - _midnightWaitSince.Value < MidnightBusyWait))
                        break;
                    if (Interlocked.CompareExchange(ref _midnightClosing, 1, 0) == 0)
                        MidnightAutoCloseAsync(id, openedAt).FireAndForget("смена: автозакрытие в полночь");
                    break;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Автозакрытие смены: проверка не выполнена: {ex.GetType().Name}: {ex.Message}", "SHIFT");
        }
        finally
        {
            Volatile.Write(ref _midnightRunning, 0);
        }
    }

    /// <summary>Плашка в шапке с отсчётом (раз в секунду), одно уведомление и звук на смену.</summary>
    private void ShowMidnightWarning(DateTime now, DateTime openedAt, TimeSpan left)
    {
        _midnightWarnedAt ??= now;
        var line = MidnightShiftTexts.Warning(left, overdue: now >= MidnightShiftRule.CloseAt(openedAt));
        if (!string.Equals(line, _midnightWarnLine, StringComparison.Ordinal))
        {
            _midnightWarnLine = line;
            ApplyShiftAgeUi();
        }
        SetMidnightInterval(1);
        if (_midnightToastShown)
            return;
        _midnightToastShown = true;
        PosLogger.Log($"Автозакрытие смены: предупреждение (смена открыта {openedAt:dd.MM HH:mm}, закроется {MidnightShiftRule.CloseAt(openedAt):dd.MM HH:mm}, осталось {left.TotalSeconds:0} с).", "SHIFT");
        // 2026-12-04 (живая проверка): окно «Внимание» останавливало такт — отсчёт замирал и смена не закрывалась, пока не нажмут «ОК». Плашка не ждёт; отсчёт — в шапке.
        _prompts.ShowNotice(line);
        AlertSound.PlayChime();
    }

    /// <summary>Было ли в смене движение. Один раз «да» — остаётся «да» (суммы смены не исчезают); «нет» пересчитывается раз в 10 с. Чтение базы и файлов — вне UI-потока.</summary>
    private async Task<bool> MidnightHasMovementAsync(DateTime openedAt, bool force)
    {
        if (_midnightHasMovement && !force)
            return true;
        if (!force && DateTime.UtcNow - _midnightMovementAt < TimeSpan.FromSeconds(10))
            return _midnightHasMovement;
        var id = _session.ActiveShiftId;
        var totals = _shiftTotals;
        // Снимок итогов с сервера мог остаться от прошлой смены — берём его, только если время открытия совпадает.
        if (totals?.OpenedAt is { } totalsOpened && Math.Abs((totalsOpened - openedAt).TotalMinutes) > 5)
            totals = null;
        var result = await Task.Run(() => ComputeShiftMovement(id, openedAt, totals)).ConfigureAwait(true);
        _midnightMovementAt = DateTime.UtcNow;
        _midnightHasMovement = result;
        return result;
    }

    private static bool ComputeShiftMovement(string? shiftId, DateTime openedAt, ShiftBalanceHelper.ShiftTotals? totals)
    {
        try
        {
            var localSales = LocalShiftTotals.Compute(shiftId, openedAt)?.SalesCount ?? 0;
            var events = ShiftEventsStore.TotalsForShift(shiftId);
            var (deposits, withdrawals) = ShiftCashOperationsStore.SumsForShift(shiftId);
            var pending = OfflineOperationsStore.PendingCashDelta(shiftId);
            return ShiftMovement.HasMovement(totals?.SalesCount, totals?.TotalSales, totals?.OpeningCash, totals?.ExpectedCash,
                localSales, events, deposits, withdrawals, pending);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Не смогли узнать — не закрываем (владелец: «если нет движения — не закрывай»).
            PosLogger.Log($"Автозакрытие смены: движение смены не определено ({ex.GetType().Name}: {ex.Message}) — смену не закрываю.", "SHIFT");
            return false;
        }
    }

    /// <summary>Закрытие тем же путём, что кнопка «Закрыть смену», но без окна пересчёта: ожидаемая сумма наличных = «в ящике должно быть» (расхождения нет). Чек в корзине остаётся.</summary>
    private async Task MidnightAutoCloseAsync(string shiftId, DateTime openedAt)
    {
        try
        {
            _midnightAttempts++;
            _midnightNextAttemptAt = MidnightShiftRule.Now() + MidnightRetryEvery;
            PosLogger.Log($"Автозакрытие смены {shiftId} (конец суток по часам ПК; смена открыта {openedAt:dd.MM HH:mm}): попытка {_midnightAttempts} из {MidnightMaxAttempts}.", "SHIFT");

            // Та же подготовка, что делает окно «Закрыть смену» в фоне: хвосты внесений/изъятий на сервер, свежий остаток, сверка возвратов.
            try
            {
                await ShiftCashFlowSync.PushPendingAsync(shiftId).ConfigureAwait(true);
                await RefreshShiftStateAsync(CancellationToken.None, balanceTimeout: TimeSpan.FromSeconds(20)).ConfigureAwait(true);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await Task.Run(() => ReturnJournalSync.TickAsync(force: true, cts.Token), cts.Token).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Автозакрытие смены: подготовка не завершена ({ex.GetType().Name}) — закрываю по данным кассы.", "SHIFT");
            }

            if (!_session.IsShiftOpen || !string.Equals(_session.ActiveShiftId, shiftId, StringComparison.OrdinalIgnoreCase))
                return; // смену уже закрыл сервер или кассир
            if (!await MidnightHasMovementAsync(openedAt, force: true).ConfigureAwait(true))
            {
                PosLogger.Log("Автозакрытие смены: по свежим данным движения в смене нет — смену не закрываю.", "SHIFT");
                ClearMidnightWarning();
                return;
            }

            // 2026-12-05: объявляем сразу после закрытия — раньше время бралось после окна Z (закрыли в 08:14, в тексте было 08:16).
            var announced = false;
            await ApplyShiftClosedAsync(EffectiveShiftCashBalance, allowWithoutShiftsRight: true, keepCart: true,
                onClosed: () => { announced = true; AnnounceMidnightClosed(shiftId); }).ConfigureAwait(true);
            if (announced || !_session.IsShiftOpen)
            {
                if (!announced)
                    AnnounceMidnightClosed(shiftId); // смену успел закрыть сервер или другое окно
                if (_midnightClosedNotice is { } text)
                    _viewModel.Catalog.StatusText = text; // закрытие по пути пишет своё «Смена закрыта.»
                ClearMidnightWarning();
            }
            else if (_midnightAttempts >= MidnightMaxAttempts)
            {
                PosLogger.Log("Автозакрытие смены не удалось (смена осталась открытой), попытки закончились — закрыть вручную.", "SHIFT");
                ClearMidnightWarning();
                _prompts.ShowWarning(MidnightShiftTexts.Failed());
            }
            else
            {
                PosLogger.Log($"Автозакрытие смены не завершено (смена осталась открытой) — повтор через {MidnightRetryEvery.TotalMinutes:0} мин.", "SHIFT");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Автозакрытие смены: {ex.GetType().Name}: {ex.Message}", "SHIFT");
        }
        finally
        {
            Volatile.Write(ref _midnightClosing, 0);
        }
    }

    private void AnnounceMidnightClosed(string shiftId)
    {
        var cartKept = _viewModel.Basket.HasItems;
        var text = MidnightShiftTexts.Closed(MidnightShiftRule.Now(), cartKept);
        PosLogger.Log(cartKept ? "Автозакрытие смены: смена закрыта, чек в корзине сохранён." : "Автозакрытие смены: смена закрыта.", "SHIFT");
        DismissMidnightClosedNotice();
        _midnightClosedShiftId = shiftId;
        _midnightClosedNotice = text;
        _viewModel.Catalog.StatusText = text;
        _prompts.ShowNotice(text, keep: true); // 2026-12-04: ночью нажать некому — плашка ждёт утра, ничего не останавливая
    }

    /// <summary>2026-12-05: открыли следующую смену — уведомление об автозакрытии прежней убираем.</summary>
    private void DismissMidnightClosedNotice()
    {
        if (_midnightClosedNotice is not { } text)
            return;
        _midnightClosedNotice = null;
        _midnightClosedShiftId = null;
        _prompts.DismissNotice(text);
    }
}
