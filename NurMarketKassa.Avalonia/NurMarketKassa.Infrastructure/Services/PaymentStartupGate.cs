namespace NurMarketKassa.Services;

/// <summary>2026-12-11 (аудит Android 11.12, п. 4.1 и 7.2): проверки запуска, которые теперь идут В ФОНЕ, чтобы окно кассира открывалось быстрее, —
/// но оплата их дожидается, и деньги не уходят «вслепую».
/// • Проверка сохранённой сессии сервером при быстром автовходе (OnlineOfflineAuthenticationService.AutoLoginFastAsync): оплата ждёт её до
///   <see cref="SessionWaitLimit"/>, если связь есть; сервер отказал во входе (кассира заблокировали, вход отозван) — оплата не проводится,
///   кассир видит «Сессия истекла. Войдите снова» (как прежний автовход, который в этом случае открывал окно входа).
/// • Сверка смены с сервером на запуске (MainWindow.RefreshShiftStateAtStartupAsync, Android — сразу в фоне): оплата ждёт её до
///   <see cref="ShiftWaitLimit"/>; дальше — прежняя проверка смены перед оплатой (EnsureShiftBeforePaymentAsync).
/// Нет фоновых проверок (Windows, Linux, обычный вход) — оплата ничего не ждёт.</summary>
public static class PaymentStartupGate
{
    private static Task _session = Task.CompletedTask;
    private static Task _shift = Task.CompletedTask;
    private static int _sessionRejected;

    /// <summary>Сколько оплата ждёт фоновую проверку сессии (сама проверка ограничена 3 с на шаг).</summary>
    public static TimeSpan SessionWaitLimit { get; set; } = TimeSpan.FromSeconds(3.5);

    /// <summary>Сколько оплата ждёт фоновую сверку смены (список касс, смены и остаток — до 6 с каждый, обычно ~1 с).</summary>
    public static TimeSpan ShiftWaitLimit { get; set; } = TimeSpan.FromSeconds(8);

    /// <summary>Фоновая проверка сохранённой сессии началась.</summary>
    public static void TrackSessionValidation(Task validation)
    {
        Volatile.Write(ref _sessionRejected, 0);
        Volatile.Write(ref _session, validation ?? Task.CompletedTask);
    }

    /// <summary>Сервер отказал сохранённому входу в фоновой проверке.</summary>
    public static void MarkSessionRejected() => Volatile.Write(ref _sessionRejected, 1);

    /// <summary>Фоновая сверка смены на запуске началась.</summary>
    public static void TrackShiftRefresh(Task refresh) => Volatile.Write(ref _shift, refresh ?? Task.CompletedTask);

    public static bool SessionValidationPending => !Volatile.Read(ref _session).IsCompleted;

    public static bool ShiftRefreshPending => !Volatile.Read(ref _shift).IsCompleted;

    /// <summary>Вход отклонён сервером при фоновой проверке и кассир ещё не вошёл заново.</summary>
    public static bool SessionRejected => Volatile.Read(ref _sessionRejected) != 0 && SessionExpiryMonitor.IsExpired;

    /// <summary>Перед оплатой: дождаться фоновых проверок запуска. null — можно платить; текст — оплату остановить (показать кассиру).
    /// <paramref name="online"/> — связь с сервером есть (без связи проверка сессии всё равно не завершится по существу — её не ждём).</summary>
    public static async Task<string?> BeforePaymentAsync(bool online, CancellationToken cancellationToken = default)
    {
        var session = Volatile.Read(ref _session);
        if (!session.IsCompleted && online)
        {
            PosLogger.Log("PAY: ждём фоновую проверку входа (быстрый автовход) перед оплатой.", "PAYMENT");
            await WaitAsync(session, SessionWaitLimit, cancellationToken).ConfigureAwait(false);
            PosLogger.Log(session.IsCompleted ? "PAY: проверка входа завершена." : $"PAY: проверка входа не уложилась в {SessionWaitLimit.TotalSeconds:0.#} с — оплата идёт.", "PAYMENT");
        }
        if (SessionRejected)
        {
            PosLogger.Log("PAY: остановлена — сервер отклонил сохранённый вход (фоновая проверка автовхода).", "PAYMENT");
            return SessionRejectedText();
        }

        var shift = Volatile.Read(ref _shift);
        if (!shift.IsCompleted)
        {
            PosLogger.Log("PAY: ждём фоновую сверку смены с сервером перед оплатой.", "PAYMENT");
            await WaitAsync(shift, ShiftWaitLimit, cancellationToken).ConfigureAwait(false);
            PosLogger.Log(shift.IsCompleted ? "PAY: сверка смены завершена." : $"PAY: сверка смены не уложилась в {ShiftWaitLimit.TotalSeconds:0} с — дальше обычная проверка смены.", "PAYMENT");
        }
        return null;
    }

    private static async Task WaitAsync(Task task, TimeSpan limit, CancellationToken cancellationToken)
    {
        try
        {
            await Task.WhenAny(task, Task.Delay(limit, cancellationToken)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // программа закрывается
        }
    }

    public static string SessionRejectedText() => Tr.T(
        "Сессия истекла — сервер не подтвердил вход. Войдите снова, затем повторите оплату. Чек сохранён.",
        "Сессиянын мөөнөтү бүттү — сервер кирүүнү ырастаган жок. Кайра кириңиз, андан кийин төлөмдү кайталаңыз. Чек сакталды.",
        "Session expired — the server did not confirm the sign-in. Sign in again, then repeat the payment. The receipt is kept.",
        "Oturumun süresi doldu — sunucu girişi onaylamadı. Tekrar giriş yapın, ardından ödemeyi tekrarlayın. Fiş saklandı.",
        "Sessiya muddati tugadi — server kirishni tasdiqlamadi. Qaytadan kiring, so'ng to'lovni takrorlang. Chek saqlandi.");

    /// <summary>Только для тестов.</summary>
    internal static void ResetForTests()
    {
        Volatile.Write(ref _session, Task.CompletedTask);
        Volatile.Write(ref _shift, Task.CompletedTask);
        Volatile.Write(ref _sessionRejected, 0);
        SessionWaitLimit = TimeSpan.FromSeconds(3.5);
        ShiftWaitLimit = TimeSpan.FromSeconds(8);
    }
}
