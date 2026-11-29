namespace NurMarketKassa.Services;

/// <summary>2026-11-28: что делает касса с открытой сменой в конце суток. Решение владельца («в продуктовом закрытие по времени 23:59 по компьютеру,
/// должна закрываться сама, если не закрыта, но предупреждать — закрыть и переоткрыть за 2 минуты; если нет движения — не закрывать, а то сумма не сходится»).
/// Чистая логика без окон и сети: время приходит параметром, «сейчас» подменяется (<see cref="NowProvider"/>). Исполнение — MainWindow.MidnightShift.cs.
///
/// Правило: смена, открытая в сутках D, закрывается сама в D 23:59:00 по часам ПК; предупреждение — за две минуты (с 23:57:00): плашка в шапке,
/// одно уведомление и звук. Смена, открытая в последние две минуты (с 23:57:00, то есть уже после начала предупреждения — кассир закрыл и открыл заново, как просили),
/// считается сменой СЛЕДУЮЩИХ суток и закрывается в 23:59 уже следующего дня. Движения нет (ни продаж, ни возвратов, ни внесений/изъятий, ни оплат долга) —
/// смена не закрывается и ничего не предупреждает. Ручное закрытие кнопкой работает всегда. Выключено или сфера не «Продуктовый» — правило молчит.
/// Касса была выключена в 23:59 (смена с движением осталась с прошлых суток): предупреждение с отсчётом две минуты от момента, когда это обнаружено, затем закрытие.</summary>
public static class MidnightShiftRule
{
    /// <summary>Во сколько закрывается смена (время суток, часы ПК).</summary>
    public static readonly TimeSpan CloseTimeOfDay = new(23, 59, 0);

    /// <summary>За сколько до закрытия предупреждать.</summary>
    public static readonly TimeSpan WarnLead = TimeSpan.FromMinutes(2);

    private static readonly System.Diagnostics.Stopwatch Sw = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>Текущее время ПК; в тесте подменяется. Для живой проверки без ожидания полуночи: переменная окружения NURMARKET_FAKE_DAYEND_CLOCK=«2026-11-28 23:56:30»
    /// заводит часы ЭТОГО правила с указанного момента (идут как обычные); на остальную кассу и на сервер не влияет.</summary>
    public static Func<DateTime> NowProvider { get; set; } = DefaultNow;

    public static DateTime Now() => NowProvider();

    private static DateTime DefaultNow()
    {
        var fake = Environment.GetEnvironmentVariable("NURMARKET_FAKE_DAYEND_CLOCK");
        if (!string.IsNullOrWhiteSpace(fake)
            && DateTime.TryParse(fake, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var start))
            return start + Sw.Elapsed;
        return DateTime.Now;
    }

    /// <summary>Правило включено: сфера строго «Продуктовый» и настройка не выключена (null = по умолчанию включено).</summary>
    public static bool IsEnabled(bool? preference, bool isGroceryShop) => isGroceryShop && (preference ?? true);

    /// <summary>Когда закроется смена, открытая в <paramref name="openedAt"/>: ближайшие 23:59 после открытия; открытая с 23:57 — 23:59 следующего дня.</summary>
    public static DateTime CloseAt(DateTime openedAt)
    {
        var day = openedAt.Date;
        if (openedAt.TimeOfDay >= CloseTimeOfDay - WarnLead)
            day = day.AddDays(1);
        return day + CloseTimeOfDay;
    }

    /// <summary>С какого момента предупреждать об этой смене.</summary>
    public static DateTime WarnFrom(DateTime openedAt) => CloseAt(openedAt) - WarnLead;

    /// <summary>Сколько осталось до закрытия; отрицательное — время уже прошло.</summary>
    public static TimeSpan TimeLeft(DateTime now, DateTime openedAt) => CloseAt(openedAt) - now;

    /// <summary>Решение на этот момент. <paramref name="warnedAt"/> — когда касса показала предупреждение по этой смене (null — ещё не показывала): если оно было до
    /// 23:59, закрытие идёт сразу в 23:59; если нет (касса была выключена или движение появилось после 23:59) — две минуты отсчёта от первого показа.</summary>
    public static MidnightShiftDecision Evaluate(DateTime now, DateTime openedAt, bool hasMovement, bool enabled, DateTime? warnedAt = null)
    {
        if (!enabled || !hasMovement)
            return new MidnightShiftDecision(MidnightShiftPhase.None, TimeSpan.Zero);
        var closeAt = CloseAt(openedAt);
        if (now < closeAt - WarnLead)
            return new MidnightShiftDecision(MidnightShiftPhase.None, TimeSpan.Zero);
        if (now < closeAt)
            return new MidnightShiftDecision(MidnightShiftPhase.Warn, closeAt - now);
        if (warnedAt is { } warned && warned < closeAt)
            return new MidnightShiftDecision(MidnightShiftPhase.Close, TimeSpan.Zero);
        var graceEnd = (warnedAt ?? now) + WarnLead;
        return now >= graceEnd
            ? new MidnightShiftDecision(MidnightShiftPhase.Close, TimeSpan.Zero)
            : new MidnightShiftDecision(MidnightShiftPhase.Warn, graceEnd - now);
    }

    public static bool ShouldWarn(DateTime now, DateTime openedAt, bool hasMovement, bool enabled, DateTime? warnedAt = null) =>
        Evaluate(now, openedAt, hasMovement, enabled, warnedAt).Phase == MidnightShiftPhase.Warn;

    public static bool ShouldAutoClose(DateTime now, bool hasMovement, DateTime openedAt, bool enabled, DateTime? warnedAt = null) =>
        Evaluate(now, openedAt, hasMovement, enabled, warnedAt).Phase == MidnightShiftPhase.Close;
}

public enum MidnightShiftPhase
{
    /// <summary>Ничего не делать.</summary>
    None = 0,
    /// <summary>Показывать предупреждение с отсчётом (<see cref="MidnightShiftDecision.TimeLeft"/>).</summary>
    Warn = 1,
    /// <summary>Закрыть смену сейчас.</summary>
    Close = 2,
}

public readonly record struct MidnightShiftDecision(MidnightShiftPhase Phase, TimeSpan TimeLeft);

/// <summary>2026-11-28: было ли в смене движение (ради правила «нет движения — не закрывай»). Чистое решение по уже собранным числам; сбор чисел — в окне кассы.
/// Движение — продажи (на сервере или в журнале/очереди кассы), возвраты, внесения и изъятия, оплаты долга. Списание товара со склада деньги ящика не двигает — не считается.</summary>
public static class ShiftMovement
{
    public static bool HasMovement(
        int? serverSalesCount, decimal? serverTotalSales, decimal? serverOpeningCash, decimal? serverExpectedCash,
        int localSalesCount, IReadOnlyDictionary<string, double>? eventTotals, decimal deposits, decimal withdrawals, decimal pendingCashDelta = 0m)
    {
        if (serverSalesCount is > 0 || serverTotalSales is { } total && total != 0m)
            return true;
        if (localSalesCount > 0)
            return true;
        if (serverOpeningCash is { } opening && serverExpectedCash is { } expected && Math.Abs(expected - opening) > 0.004m)
            return true; // сервер знает о деньгах, которых касса не видела (внесение у владельца, продажа с другого устройства)
        if (deposits != 0m || withdrawals != 0m || pendingCashDelta != 0m)
            return true;
        if (eventTotals is not null)
        {
            foreach (var (kind, amount) in eventTotals)
            {
                if (kind == ShiftEventsStore.KindWriteOff || Math.Abs(amount) < 1e-9)
                    continue;
                return true;
            }
        }
        return false;
    }
}
