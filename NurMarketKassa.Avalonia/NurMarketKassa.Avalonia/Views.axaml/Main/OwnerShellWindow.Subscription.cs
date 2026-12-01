using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-11-30 (задача H): монитор срока подписки программы владельца — как у кассы (MainWindow.MonitorSubscriptionAsync).
/// Раньше у владельца его не было: подписка могла истечь посреди работы, и человек узнавал об этом только при следующем запуске
/// (окно-«ошибка» и закрытие программы). Теперь срок истёк — перед выходом сверяемся с сервером (не выкидываем по старой дате,
/// если уже оплатили) и возвращаем на экран входа БЕЗ стирания сохранённого входа, с текстом «Срок подписки истёк …».</summary>
public partial class OwnerShellWindow
{
    /// <summary>Как у кассы (SubscriptionCheckInterval): сверка срока по сохранённой дате — локальная, без запроса к серверу.</summary>
    internal static TimeSpan SubscriptionCheckInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Если человек ответил «Остаться» на вопрос о несохранённых правках — повторно спрашиваем не сразу, а через это время.</summary>
    private static readonly TimeSpan SubscriptionStayRetry = TimeSpan.FromMinutes(5);

    private bool _subscriptionMonitorStarted;

    /// <summary>Запускает монитор (один раз на окно); останавливается вместе с окном (_cts).</summary>
    public void StartSubscriptionMonitor()
    {
        if (_subscriptionMonitorStarted)
            return;
        _subscriptionMonitorStarted = true;
        _ = MonitorSubscriptionAsync(_cts.Token);
    }

    private async Task MonitorSubscriptionAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(SubscriptionCheckInterval);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(true))
            {
                if (_loggingOut)
                    return;
                if (await CheckSubscriptionOnceAsync(ct).ConfigureAwait(true))
                    return;
            }
        }
        catch (OperationCanceledException)
        {
            // окно закрылось
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Owner app: монитор подписки остановлен ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    /// <summary>Одна проверка. True — подписка истекла (по свежему ответу сервера, а без связи — по сохранённой дате) и окно ушло на экран входа.</summary>
    public async Task<bool> CheckSubscriptionOnceAsync(CancellationToken ct)
    {
        var expired = await SubscriptionLoginGate.ExpiredAfterServerCheckAsync(App.AuthApi, ct).ConfigureAwait(true);
        if (expired is null)
            return false;

        PosLogger.Log($"Owner app: подписка истекла во время работы (end_date={expired.EndDate:yyyy-MM-dd}) — возвращаем на экран входа, сохранённый вход не стираем.", "WARNING");
        await SignOutKeepLoginAsync(SubscriptionLoginGate.Text(expired.EndDate)).ConfigureAwait(true);
        if (_loggingOut)
            return true;

        // «Остаться» в вопросе о несохранённых правках — вернёмся к этому позже, не заваливая вопросом каждые 15 секунд.
        try
        {
            await Task.Delay(SubscriptionStayRetry, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // окно закрылось
        }

        return false;
    }

    /// <summary>2026-11-30 (задача H): InitializeApplicationAsync вернул false (подписка истекла) — окно не показано; закрываем тихо, без вопросов о несохранённом и неотправленных приходах.</summary>
    public void AbandonBeforeShow()
    {
        _exitConfirmed = true;
        _loggingOut = true;
        Close();
    }
}
