using System.Net.Http;
using System.Text.RegularExpressions;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services.Devices;

/// <summary>
/// 2026-12-25 (ответ бэкенда #0027a, владелец: «да делай список касс и heartbeat»): касса раз в 60 с сообщает серверу, что она на связи —
/// POST api/users/company/devices/heartbeat/ {device_key, kind:"kassa", name, app_version, cashbox, can_print}. Владелец видит это в окне «Кассы магазина»
/// (версия и связь каждой кассы, как у UMAG). Сервер считает кассу «на связи», если сигнал был не позже 120 с назад.
/// Правила: все поля каждый раз (чего нет в запросе — сервер очистит; cashbox без известной кассы не шлём — «можно не слать»); только касса (не --owner),
/// только после входа в NurCRM и при связи; фоновая полоса запросов, во время оплаты и «сервер занят» — пропуск; ошибка — тихо в журнал и следующий раз по расписанию
/// (без повторов); 404/403 — выключено до перезапуска или смены аккаунта (одна запись в журнал). 400 cashbox_not_found (касса чужая или удалена) — сразу повтор без cashbox,
/// дальше без него до смены кассы или аккаунта (уточнение бэкенда #0028a). pending_sales/last_sync_at/platform сервер пока не хранит — не шлём.
/// device_key — тот же постоянный ключ установки, что уже уходит при входе и в pos/checkout (<see cref="DeviceIdentity.Key"/>, файл device-key.txt в общей папке KassaLocal).
/// </summary>
public static class DeviceHeartbeat
{
    public const string Path = "api/users/company/devices/heartbeat/";
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly Regex KeyRule = new("^[A-Za-z0-9_-]{8,64}$", RegexOptions.Compiled);
    private static readonly Regex CashboxRule = new("^[A-Za-z0-9-]{1,64}$", RegexOptions.Compiled);

    /// <summary>API клиента кассы; задаётся при запуске (App).</summary>
    public static Func<NurMarketApiClient?>? ApiProvider { get; set; }

    /// <summary>Можно ли слать сейчас (вход, связь, не идёт оплата). Подменяется в тестах.</summary>
    internal static Func<bool> Ready { get; set; } = DefaultReady;

    /// <summary>Аккаунт (компания + пользователь): после 404/403 отправка выключена только для него. Подменяется в тестах.</summary>
    internal static Func<string> AccountProvider { get; set; } = () => (PosApp.CurrentUserId ?? "") + "|" + UserPreferences.Instance.LastDataAccountKey;

    /// <summary>Отправка тела; по умолчанию — RequestAsync клиента кассы. Подменяется в тестах.</summary>
    internal static Func<IReadOnlyDictionary<string, object?>, CancellationToken, Task>? Sender { get; set; }

    /// <summary>Касса ли это (программа владельца сигнал как касса не шлёт). Подменяется в тестах.</summary>
    internal static Func<bool> IsKassa { get; set; } = () => !AppMode.IsOwner;

    internal static Func<string?> CashboxProvider { get; set; } = () => PosApp.PosCashboxId;
    internal static Func<bool> CanPrintProvider { get; set; } = () => UserPreferences.Instance is { ReceiptEnabled: true } p && !string.IsNullOrWhiteSpace(p.ReceiptDevicePath);

    private static readonly object Sync = new();
    private static Timer? _timer;
    private static int _running;
    private static string? _disabledFor;
    private static bool _lastFailed;
    /// <summary>2026-12-25 (уточнение бэкенда #0028a): касса, которую сервер не нашёл (400 cashbox_not_found), — «аккаунт|id». Пока аккаунт и касса те же, сигнал идёт без cashbox.</summary>
    private static string? _badCashbox;

    /// <summary>Результат такта — для журнала и проверок.</summary>
    internal enum TickResult { Sent, Skipped, Disabled, Failed }

    /// <summary>Запустить сигнал раз в 60 с (повторный вызов ничего не делает). Программа владельца — не запускает.</summary>
    public static void Start()
    {
        if (!IsKassa())
            return;
        lock (Sync)
        {
            _timer ??= new Timer(_ => OnTimer(), null, FirstDelay, Interval);
        }
    }

    private static void OnTimer()
    {
        // Такт в пуле потоков; предыдущий ещё идёт (медленная сеть) — этот пропускаем, лавины не будет.
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            return;
        _ = Task.Run(async () =>
        {
            try { await TickAsync().ConfigureAwait(false); }
            catch (Exception ex) { PosLogger.Log($"Сигнал кассы: такт упал ({ex.GetType().Name}).", "DEBUG"); }
            finally { Volatile.Write(ref _running, 0); }
        });
    }

    private static bool DefaultReady()
    {
        if (ApiProvider?.Invoke() is not { } api || string.IsNullOrEmpty(api.AccessToken))
            return false; // не вошли в NurCRM
        if (PosApp.IsOfflineBootstrap || ServerOutageMonitor.IsOutage || SessionExpiryMonitor.IsExpired)
            return false; // автономный режим, авария сервера, вход истёк
        if (ApiThrottle.CriticalInFlight || ApiThrottle.IsBusy)
            return false; // идёт оплата или сервер просил подождать — сигнал подождёт до следующего такта
        return true;
    }

    /// <summary>Тело сигнала: все поля каждый раз. cashbox — только известный id кассы (иначе поле не шлём: сервер его очистит, это и нужно).</summary>
    public static Dictionary<string, object?> BuildBody() => BuildBody(null);

    private static Dictionary<string, object?> BuildBody(string? account)
    {
        var body = new Dictionary<string, object?>
        {
            ["device_key"] = DeviceIdentity.Key,
            ["kind"] = "kassa",
            ["name"] = DeviceIdentity.Name is { Length: > 0 } name ? name : "Kassa",
            ["app_version"] = AppVersionInfo.CurrentVersionLabel,
            ["can_print"] = SafeBool(CanPrintProvider),
        };
        string? cashbox = null;
        try { cashbox = CashboxProvider()?.Trim(); } catch { /* сессия недоступна — без кассы */ }
        if (!string.IsNullOrEmpty(cashbox) && CashboxRule.IsMatch(cashbox) && !IsBadCashbox(account, cashbox))
            body["cashbox"] = cashbox;
        return body;
    }

    private static bool IsBadCashbox(string? account, string cashbox)
    {
        lock (Sync)
            return _badCashbox is { } bad && string.Equals(bad, (account ?? AccountProvider()) + "|" + cashbox, StringComparison.Ordinal);
    }

    /// <summary>400 с кодом cashbox_not_found (в тексте ошибки или в теле ответа): касса чужая или удалена.</summary>
    internal static bool IsCashboxNotFound(ApiException ex)
    {
        if (ex.StatusCode != 400)
            return false;
        if (ex.Message.Contains("cashbox_not_found", StringComparison.OrdinalIgnoreCase))
            return true;
        try
        {
            return ex.Payload is { } p && p.GetRawText().Contains("cashbox_not_found", StringComparison.OrdinalIgnoreCase);
        }
        catch (InvalidOperationException) { return false; }
    }

    private static bool SafeBool(Func<bool> f)
    {
        try { return f(); } catch { return false; }
    }

    /// <summary>Один такт: проверки, отправка, разбор ошибки. Исключений наружу не бросает.</summary>
    internal static async Task<TickResult> TickAsync(CancellationToken ct = default)
    {
        if (!IsKassa())
            return TickResult.Skipped;
        bool ready;
        try { ready = Ready(); } catch { ready = false; }
        if (!ready)
            return TickResult.Skipped;

        var account = AccountProvider() ?? "";
        lock (Sync)
        {
            if (_disabledFor is not null)
            {
                if (string.Equals(_disabledFor, account, StringComparison.Ordinal))
                    return TickResult.Disabled;
                _disabledFor = null; // другой аккаунт — пробуем снова
            }
        }

        var body = BuildBody(account);
        if (body["device_key"] is not string key || !KeyRule.IsMatch(key))
        {
            PosLogger.Log("Сигнал кассы: ключ устройства не подходит серверу — не отправлен.", "WARNING");
            return TickResult.Failed;
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(RequestTimeout);
            try
            {
                await SendAsync(body, cts.Token).ConfigureAwait(false);
            }
            catch (ApiException ex) when (body.TryGetValue("cashbox", out var bad) && bad is string badId && IsCashboxNotFound(ex))
            {
                // 2026-12-25 (уточнение бэкенда #0028a): чужая или удалённая касса — 400 cashbox_not_found, связь не отмечена. Сразу тот же сигнал без cashbox;
                // дальше — без него, пока не сменятся касса или аккаунт. Сигнал целиком не выключаем (в отличие от 404/403).
                lock (Sync)
                    _badCashbox = account + "|" + badId;
                PosLogger.Log("Сигнал кассы: сервер не нашёл эту кассу (cashbox_not_found) — сигнал идёт без кассы, пока касса или аккаунт не сменятся.", "SYNC");
                body.Remove("cashbox");
                await SendAsync(body, cts.Token).ConfigureAwait(false);
            }
            if (_lastFailed)
                PosLogger.Log("Сигнал кассы: снова доходит до сервера.", "SYNC");
            _lastFailed = false;
            return TickResult.Sent;
        }
        catch (ApiException ex) when (ex.StatusCode is 404 or 403)
        {
            lock (Sync)
                _disabledFor = account;
            PosLogger.Log(ex.StatusCode == 404
                ? "Сигнал кассы: у сервера нет адреса company/devices/heartbeat/ (404) — выключен до перезапуска или смены аккаунта."
                : "Сигнал кассы: сервер не разрешает этому пользователю (403) — выключен до перезапуска или смены аккаунта.", "SYNC");
            return TickResult.Disabled;
        }
        catch (Exception ex)
        {
            // Нет связи, таймаут, 5xx, 400 — молча; следующий раз по расписанию. В журнал — только первая ошибка подряд.
            if (!_lastFailed)
                PosLogger.Log($"Сигнал кассы не отправлен ({(ex as ApiException)?.StatusCode?.ToString() ?? ex.GetType().Name}) — повтор по расписанию.", "DEBUG");
            _lastFailed = true;
            return TickResult.Failed;
        }
    }

    private static Task SendAsync(IReadOnlyDictionary<string, object?> body, CancellationToken ct)
    {
        if (Sender is { } send)
            return send(body, ct);
        if (ApiProvider?.Invoke() is not { } api)
            throw new InvalidOperationException("API кассы не задан.");
        // Без NurMarketApiClient.Foreground(): запрос идёт фоновой полосой и не занимает места действий кассира (оплата, смена).
        return api.RequestAsync(HttpMethod.Post, Path, body, null, ct, RequestTimeout);
    }

    /// <summary>Только для тестов: забыть выключение и состояние ошибок, вернуть зависимости по умолчанию.</summary>
    internal static void ResetForTests()
    {
        lock (Sync)
        {
            _disabledFor = null;
            _lastFailed = false;
            _badCashbox = null;
        }
        Ready = DefaultReady;
        AccountProvider = () => (PosApp.CurrentUserId ?? "") + "|" + UserPreferences.Instance.LastDataAccountKey;
        Sender = null;
        IsKassa = () => !AppMode.IsOwner;
        CashboxProvider = () => PosApp.PosCashboxId;
        CanPrintProvider = () => UserPreferences.Instance is { ReceiptEnabled: true } p && !string.IsNullOrWhiteSpace(p.ReceiptDevicePath);
    }

    internal static bool IsTimerStarted
    {
        get { lock (Sync) return _timer is not null; }
    }
}
