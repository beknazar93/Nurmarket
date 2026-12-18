using NurMarketKassa.Core.Contracts;

namespace NurMarketKassa.Services;

/// <summary>2026-12-17 (жалоба «Нур маркет»: сервер всю ночь и день отвечал фоновой отправке 400 shift_closed, касса повторяла «checkout + sales/start» каждые ~90 с, а кассир об этом не знал).
/// Общая пауза очереди чеков: как только сервер ответил «нет открытой смены» (shift_closed / shift_not_open / shift_required), чеки, зависящие от смены, ждут ВСЕ вместе — не по одному
/// (раньше пауза была у каждого чека своя, а проход очереди пробовал по одному чеку: при десятках чеков запрос шёл на каждом проходе). Повтор — не раньше чем через <see cref="Pause"/>
/// или сразу после открытия смены (id активной смены кассы изменился на непустой / вызван <see cref="Clear"/>). Чеки НЕ удаляются и не помечаются ошибкой.
/// Первое срабатывание за «эпизод» (до открытия смены) поднимает <see cref="ClosedByServer"/>: окно кассы показывает «Смена закрыта … Откройте смену» и помечает смену закрытой.</summary>
public static class ShiftQueueGate
{
    /// <summary>Не чаще раза в 15 минут, пока смена не открыта (владелец/Умар 17.12).</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromMinutes(15);

    /// <summary>Подмена часов (тесты).</summary>
    internal static Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    private sealed record State(DateTime UntilUtc, string? ActiveAtRefusal, string? EntryShiftId);

    private static readonly object Sync = new();
    private static State? _state;

    /// <summary>Сервер сказал «смена закрыта»: данные <c>last_shift</c> (если прислал) и сколько чеков ждут в очереди. Один раз за эпизод; приходит с потока синхронизации.</summary>
    public static event Action<LastShiftInfo?, int>? ClosedByServer;

    /// <summary>Идёт ли сейчас ожидание открытия смены (для журнала и тестов).</summary>
    public static bool IsActive
    {
        get
        {
            lock (Sync)
                return _state is not null && UtcNow() < _state.UntilUtc;
        }
    }

    /// <summary>Записать отказ «нет открытой смены». <paramref name="entryShiftId"/> — смена чека, получившего отказ (до снятия привязки); <paramref name="activeShiftId"/> — смена кассы сейчас;
    /// <paramref name="queued"/> — сколько чеков в очереди. Возвращает время следующей попытки (UTC).</summary>
    public static DateTime Record(string? entryShiftId, string? activeShiftId, LastShiftInfo? last, int queued)
    {
        bool first;
        DateTime until;
        lock (Sync)
        {
            until = UtcNow() + Pause;
            first = _state is null;
            _state = new State(until, activeShiftId, entryShiftId);
        }

        if (first)
        {
            try { ClosedByServer?.Invoke(last, queued); }
            catch (Exception ex) { PosLogger.Log($"Очередь: оповещение «смена закрыта» не показано: {ex.Message}", "WARNING"); }
        }

        return until;
    }

    /// <summary>Чек пока ждёт: пауза не вышла, смена не открыта, и чек зависит от смены (без привязки, «offline-…» или та же смена, что получила отказ). Чеки открытой сейчас смены другого кассира идут как обычно.</summary>
    public static bool IsHeld(OfflineSaleEntry entry, string? activeShiftId)
    {
        lock (Sync)
        {
            if (_state is not { } s)
                return false;
            if (UtcNow() >= s.UntilUtc)
                return false; // срок вышел — одна пробная отправка; следующий отказ снова поставит паузу (без нового оповещения)
            if (!string.IsNullOrEmpty(activeShiftId) && !string.Equals(activeShiftId, s.ActiveAtRefusal, StringComparison.Ordinal))
            {
                _state = null; // кассир открыл смену — ждать больше не нужно
                return false;
            }

            var shift = entry.ShiftId;
            return string.IsNullOrWhiteSpace(shift)
                   || shift.StartsWith("offline-", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(shift, s.EntryShiftId, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Ручная отправка («Обновить», «Отправить сейчас»): пауза снимается, чеки пробуются сразу; эпизод тот же — повторный отказ ставит паузу снова, но кассира второй раз не оповещает.</summary>
    public static void ReleaseHold()
    {
        lock (Sync)
            if (_state is { } s)
                _state = s with { UntilUtc = DateTime.MinValue };
    }

    /// <summary>Смена открыта: эпизод окончен — чеки уходят сразу, а следующий отказ снова оповестит кассира.</summary>
    public static void Clear()
    {
        lock (Sync)
            _state = null;
    }
}

/// <summary>2026-12-17 (жалоба «Нур маркет»: касса не заметила автозакрытие смены ночью): сторож смены раз в 30 с не замечал, что ПК спал или наступила новая дата — сверку с сервером нужно сделать
/// сразу при выходе из сна и при переходе через полночь, до первой продажи. Чистая логика: платформа не важна (SystemEvents на Android нет).</summary>
public static class ShiftWatchWake
{
    /// <summary>Пропущено больше этого времени между тактами сторожа (такт — 30 с) — касса «спала».</summary>
    public static readonly TimeSpan SleepGap = TimeSpan.FromMinutes(3);

    /// <summary>true — надо сверить смену с сервером принудительно (не ждать обычного такта и 15-секундной паузы): был сон или сменилась дата.</summary>
    public static bool ShouldForceCheck(DateTime? previousTickUtc, DateTime nowUtc, DateTime previousLocalDate, DateTime nowLocalDate) =>
        previousTickUtc is { } prev && (nowUtc - prev > SleepGap || nowLocalDate.Date != previousLocalDate.Date);
}
