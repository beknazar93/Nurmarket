using System.Globalization;

namespace NurMarketKassa.Services.Billing;

/// <summary>2026-12-19 (аудит тарифов 19.12): срок подписки — чистые правила без окон (проверяются юнит-тестами).
/// (а) end_date без времени («2026-12-19») действует ДО КОНЦА этого дня включительно по Бишкеку (UTC+6), а не до 00:00;
/// (б) «сейчас» не меньше последнего известного серверного времени (заголовок Date успешных ответов, <see cref="NoteServerTime"/>): перевод часов назад срок не продлевает;
/// (в) льгота после окончания — <see cref="GraceDays"/> дня (решение владельца 19.12): работа продолжается с предупреждением, потом вход закрывается.</summary>
public static class SubscriptionTerm
{
    /// <summary>Часовой пояс Бишкека (UTC+6, без перехода на летнее время).</summary>
    public static readonly TimeSpan Bishkek = TimeSpan.FromHours(6);

    /// <summary>Сколько дней после окончания касса ещё работает (до конца 3-го дня по Бишкеку).</summary>
    public const int GraceDays = 3;

    /// <summary>Подмена «сейчас» для тестов.</summary>
    internal static Func<DateTimeOffset>? NowOverride { get; set; }

    /// <summary>Разбор end_date: дата без времени → конец этого дня по Бишкеку; иначе как есть. null — не разобрано.</summary>
    public static DateTimeOffset? ParseEnd(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var s = raw.Trim();
        if (s.Length == 10 && DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return new DateTimeOffset(day.Date.AddDays(1).AddTicks(-1), Bishkek);
        return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var end) ? end : null;
    }

    /// <summary>Конец льготы: конец 3-го дня после дня окончания (по Бишкеку).</summary>
    public static DateTimeOffset GraceEnd(DateTimeOffset end) =>
        new(end.ToOffset(Bishkek).Date.AddDays(GraceDays + 1).AddTicks(-1), Bishkek);

    /// <summary>Сколько дней льготы осталось, считая сегодняшний (в последний день — 1); 0 — льгота кончилась.</summary>
    public static int GraceDaysLeft(DateTimeOffset end, DateTimeOffset now)
    {
        var left = (GraceEnd(end).Date - now.ToOffset(Bishkek).Date).Days + 1;
        return Math.Max(0, left);
    }

    /// <summary>«Сейчас» для срока: часы с поправкой по серверу, но не раньше последнего известного серверного времени.</summary>
    public static DateTimeOffset Now()
    {
        if (NowOverride is { } over)
            return over();
        return EffectiveNow(ServerClock.Now, LastServerTime());
    }

    /// <summary>Чистое правило: «сейчас» не меньше последнего серверного времени (часы назад не продлевают подписку).</summary>
    public static DateTimeOffset EffectiveNow(DateTimeOffset deviceNow, DateTimeOffset? lastServerTime) =>
        lastServerTime is { } last && last > deviceNow ? last : deviceNow;

    private static DateTimeOffset? LastServerTime() =>
        DateTimeOffset.TryParse(UserPreferences.Instance.LastServerTimeUtc, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    /// <summary>Запоминает наибольшее серверное время (вызывается из ServerClock.Observe на каждом успешном ответе). Запись на диск — при ближайшем SaveToDisk.</summary>
    public static void NoteServerTime(DateTimeOffset serverDate)
    {
        var known = LastServerTime();
        if (known is { } k && serverDate <= k)
            return;
        UserPreferences.Instance.LastServerTimeUtc = serverDate.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
    }

    /// <summary>Статус срока на момент <paramref name="now"/>. IsExpired — льгота тоже кончилась (вход закрыт); во время льготы IsExpired=false, InGrace=true.
    /// IsNearExpiry — по одному правилу напоминаний <see cref="BillingAccess.ReminderStep"/> (7/3/1 день).</summary>
    public static SubscriptionStatus Compute(DateTimeOffset end, DateTimeOffset now)
    {
        var remaining = end - now;
        var pastEnd = remaining <= TimeSpan.Zero;
        var graceLeft = pastEnd ? GraceDaysLeft(end, now) : 0;
        var inGrace = pastEnd && graceLeft > 0;
        return new SubscriptionStatus(
            IsExpired: pastEnd && !inGrace,
            IsNearExpiry: !pastEnd && BillingAccess.ReminderStep(end, now) is > 0,
            DaysRemaining: (int)Math.Ceiling(remaining.TotalDays),
            EndDate: end,
            InGrace: inGrace,
            GraceDaysLeft: graceLeft);
    }
}
