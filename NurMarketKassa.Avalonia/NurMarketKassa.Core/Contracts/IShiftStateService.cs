namespace NurMarketKassa.Core.Contracts;

public interface IShiftStateService
{
    event Action<ShiftStateSnapshot>? StateRefreshed;

    string? ActiveShiftId { get; }

    bool IsShiftOpen { get; }

    Task RefreshAsync(CancellationToken cancellationToken = default);

    /// <summary>2026-10-22 (аудит новой сборки, П1): сверка текущей смены с сервером. Сервер мог закрыть смену сам
    /// (автозакрытие в 23:00), а касса об этом не знала. Возвращает сведения о закрытой смене, если сервер её закрыл
    /// (подтверждено вторым запросом и карточкой смены); null — смена на месте, связи нет или проверять нечего.
    /// Сам ничего не меняет в состоянии кассы — это делает окно (см. MainWindow.ApplyShiftClosedByServer).</summary>
    Task<ShiftClosedByServer?> CheckServerClosedAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<ShiftClosedByServer?>(null);

    /// <summary>2026-10-22 (смена 23 ч): время открытия текущей смены (местное) и (2026-11-28) срок auto_close_at — для предупреждения «смена закроется в 23:59, если не будет действий».
    /// Берётся из карточки смены один раз на смену и хранится в памяти (ShiftAgeWarning); null — смены нет, она офлайн
    /// или сервер недоступен.</summary>
    Task<DateTime?> GetActiveShiftOpenedAtAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<DateTime?>(null);
}

public sealed class ShiftStateSnapshot
{
    public string? ActiveShiftId { get; init; }
    public decimal? CashBalance { get; init; }
}

/// <summary>2026-10-22 (П1): смена, закрытая сервером без участия кассы.</summary>
public sealed class ShiftClosedByServer
{
    public string ShiftId { get; init; } = "";
    /// <summary>Когда сервер закрыл смену (местное время); null — сервер время не прислал.</summary>
    public DateTime? ClosedAt { get; init; }
    public decimal? ExpectedCash { get; init; }
    public decimal? ClosingCash { get; init; }
    public decimal? TotalSales { get; init; }
    public int? SalesCount { get; init; }
}

/// <summary>2026-10-22 (П1): запомненное «смена закрыта сервером» до открытия новой смены — по нему шапка, меню и
/// окна оплаты/возврата/внесения показывают понятный текст. Только в памяти: локальные данные смены не трогаем.</summary>
public static class ServerShiftClosedState
{
    public static ShiftClosedByServer? Current { get; set; }

    public static void Clear() => Current = null;

    /// <summary>Время закрытия «ЧЧ:ММ»; без времени — пустая строка.</summary>
    public static string TimeText(ShiftClosedByServer? info) =>
        info?.ClosedAt is { } t ? t.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : "";

    /// <summary>Готовый текст для блокировки операций; по-русски (Core без переводов), окна кассы переводят сами.</summary>
    public static string BlockText(ShiftClosedByServer? info) =>
        TimeText(info) is { Length: > 0 } t
            ? $"Смена закрыта сервером в {t} — откройте новую смену."
            : "Смена закрыта сервером — откройте новую смену.";
}

/// <summary>2026-10-22 (смена 23 ч): уровень предупреждения о скором закрытии смены сервером. 2026-11-28: правило «24 ч от открытия» убрано — сервер закрывает смены без действий
/// в 23:59 (ответ бэкенда); ступени считаются от срока закрытия: за 30, 15 и 5 минут. Чистая логика без сети и денег.</summary>
public enum ShiftAgeLevel
{
    None = 0,
    /// <summary>За 30 минут до закрытия: мягкая жёлтая плашка в шапке и уведомление.</summary>
    Yellow = 1,
    /// <summary>За 15 минут: второе уведомление и строка под чеком при оплате.</summary>
    Late = 2,
    /// <summary>За 5 минут: плашка красная и последнее уведомление.</summary>
    Red = 3,
}

public static class ShiftAgeWarning
{
    /// <summary>Текущее время; в тесте подменяется. Для живой проверки без ожидания: переменная окружения
    /// NURMARKET_FAKE_SHIFT_AGE_HOURS=N добавляет N часов к текущему времени (только показ предупреждения, на сервер не влияет).</summary>
    public static Func<DateTime> NowProvider { get; set; } = () => DateTime.Now;

    public static DateTime Now()
    {
        var now = NowProvider();
        var fake = Environment.GetEnvironmentVariable("NURMARKET_FAKE_SHIFT_AGE_HOURS");
        if (!string.IsNullOrWhiteSpace(fake)
            && double.TryParse(fake, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var h))
            now = now.AddHours(h);
        return now;
    }

    private static string? _shiftId;
    private static DateTime? _openedAt;
    private static DateTime? _serverCloseAt;
    private static bool _serverCloseKnown;

    /// <param name="serverCloseAt">2026-11-28 (ответ бэкенда): поле auto_close_at карточки смены — когда сервер закроет смену сам (местное время).</param>
    /// <param name="serverCloseKnown">true — карточка содержала поле auto_close_at (значение или null = сервер эту смену закрывать не будет); false — поля в карточке нет,
    /// срок — сегодня 23:59 по часам ПК (<see cref="CloseAtFor"/>).</param>
    public static void Remember(string? shiftId, DateTime? openedAt, DateTime? serverCloseAt = null, bool serverCloseKnown = false)
    {
        _shiftId = shiftId;
        _openedAt = openedAt;
        _serverCloseAt = serverCloseAt;
        _serverCloseKnown = serverCloseKnown;
    }

    /// <summary>2026-11-28: сервер прислал срок своего автозакрытия (или то, что закрывать не будет) именно для этой смены.</summary>
    public static bool ServerCloseKnown(string? shiftId) =>
        !string.IsNullOrEmpty(shiftId) && string.Equals(shiftId, _shiftId, StringComparison.OrdinalIgnoreCase) && _serverCloseKnown;

    /// <summary>2026-11-28: когда сервер закроет смену по auto_close_at; null — не закроет (серверное автозакрытие компании выключено) или срок неизвестен (смотрите <see cref="ServerCloseKnown"/>).</summary>
    public static DateTime? ServerCloseTime(string? shiftId) =>
        ServerCloseKnown(shiftId) ? _serverCloseAt : null;

    // ── 2026-11-28 (новое правило сервера NurCRM, ответ бэкенда): правило «24 ч от открытия» убрано. Сервер шлёт уведомления в 23:29, 23:44, 23:54 по Бишкеку и в 23:59 закрывает ТОЛЬКО смены,
    // в которых с 23:29 не было действий (продажи, возврат, движение денег, правка корзины) или которые открыли после 23:29 (close_reason = auto_midnight); смены с действиями идут до следующей полуночи.
    // auto_close_at открытой смены = сегодня 23:59. Предупреждения кассы — по этому сроку (нет поля — сегодня 23:59 по часам ПК): за 30, 15 и 5 минут.

    /// <summary>Когда сервер закрывает смены без действий (время суток).</summary>
    public static readonly TimeSpan DayEnd = new(23, 59, 0);

    /// <summary>За сколько до закрытия: жёлтая плашка + уведомление.</summary>
    public static readonly TimeSpan WarnYellowLeft = TimeSpan.FromMinutes(30);
    /// <summary>За сколько до закрытия: второе уведомление и строка под чеком при оплате.</summary>
    public static readonly TimeSpan WarnLateLeft = TimeSpan.FromMinutes(15);
    /// <summary>За сколько до закрытия: красная плашка и последнее уведомление.</summary>
    public static readonly TimeSpan WarnRedLeft = TimeSpan.FromMinutes(5);

    /// <summary>Ближайшие 23:59 по часам ПК: сегодня, а если уже 23:59 и позже — завтра.</summary>
    public static DateTime DefaultCloseAt(DateTime now)
    {
        var today = now.Date + DayEnd;
        return now < today ? today : today.AddDays(1);
    }

    /// <summary>Срок, по которому предупреждаем: auto_close_at смены от сервера (если срок уже прошёл, а смена жива — она шла дальше до следующей полуночи, берём ближайшие 23:59);
    /// сервер сообщил «закрывать не будет» (auto_close_at = null) — null, предупреждения нет; поля в карточке нет — сегодня 23:59 по часам ПК.</summary>
    public static DateTime? CloseAtFor(string? shiftId, DateTime now)
    {
        if (!ServerCloseKnown(shiftId))
            return DefaultCloseAt(now);
        if (_serverCloseAt is not { } server)
            return null;
        return server > now ? server : DefaultCloseAt(now);
    }

    /// <summary>Уровень предупреждения за 30 / 15 / 5 минут до закрытия; после срока и раньше чем за 30 минут — None.</summary>
    public static ShiftAgeLevel LevelForClose(DateTime closeAt, DateTime now)
    {
        var left = closeAt - now;
        if (left <= TimeSpan.Zero) return ShiftAgeLevel.None;
        if (left <= WarnRedLeft) return ShiftAgeLevel.Red;
        if (left <= WarnLateLeft) return ShiftAgeLevel.Late;
        if (left <= WarnYellowLeft) return ShiftAgeLevel.Yellow;
        return ShiftAgeLevel.None;
    }

    /// <summary>Запомненное время открытия для этой смены; для другой смены — null.</summary>
    public static DateTime? Get(string? shiftId) =>
        !string.IsNullOrEmpty(shiftId) && string.Equals(shiftId, _shiftId, StringComparison.OrdinalIgnoreCase) ? _openedAt : null;

}
