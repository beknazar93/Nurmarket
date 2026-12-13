using System.Text.Json;
using System.Text.Json.Nodes;

namespace NurMarketKassa.Services;

/// <summary>2026-11-28 (ответ бэкенда + «Да, делай» владельца): серверное автозакрытие смены NurCRM выключается для «Продуктового», где смену закрывает сама касса в 23:59
/// (<see cref="MidnightShiftRule"/>). Новое правило сервера (бой, все компании): в 23:59 по Бишкеку сервер закрывает смены, в которых с 23:29 НЕ БЫЛО действий (close_reason = auto_midnight),
/// а смены с действиями оставляет до следующей полуночи — это ПРОТИВОПОЛОЖНО желанию владельца («Продуктовый»: закрывать смену 23:59, если было движение; пустую не закрывать,
/// иначе «сумма не сходится»), поэтому для «Продуктового» серверное выключается, а закрывает касса. Если на сервере в ключе уже есть другие поля (mode, hours) — они сохраняются.
///
/// Что уходит на сервер: ТОЛЬКО ключ «ShiftAutoClose» общего документа настроек компании — PATCH api/main/app-settings/nurmarket-mobile/ с телом
/// {"ShiftAutoClose": {"enabled": false}} (если у ключа уже были другие поля, например «hours», они остаются). Это общий документ с мобилкой и документами клиентов,
/// сервер при PATCH сливает верхний уровень (проверено 05.10, см. SettingsCloudSync.PatchAsync), поэтому соседние ключи не затрагиваются. Всё равно: сначала GET,
/// после записи GET-проверка — ключ стоит, а все соседние ключи на месте; пропавшие (на случай сервера без слияния) возвращаются обратно своими значениями из первого GET.
///
/// Когда: только владелец или администратор (роль из профиля — ключ --owner прав сам не даёт), сфера строго «Продуктовый», автозакрытие 23:59 в кассе не выключено
/// (UserPreferences.ShiftAutoCloseMidnight; выключил владелец — серверную настройку НЕ трогаем и обратно не включаем). Идемпотентно: «enabled=false» уже стоит — ничего не пишем;
/// не чаще раза за запуск (после записи, после «уже выключено» и после 403 больше не пробуем; сбой связи — до трёх попыток за запуск, редко). Всё тихо: только строка в журнал
/// (без токенов и значений чужих ключей), без окон; запуск не задерживает (вызов — из периодического обновления компании AccessSync.CompanyRefresher).</summary>
public static class ServerShiftAutoClose
{
    public const string SettingsPath = "api/main/app-settings/nurmarket-mobile/";
    public const string Key = "ShiftAutoClose";
    private const int MaxFailedAttempts = 3;

    public enum Outcome
    {
        /// <summary>Условия не выполнены (не владелец/админ, не «Продуктовый», автозакрытие 23:59 выключено, уже обработано в этом запуске) — ничего не делали.</summary>
        NotApplicable,
        /// <summary>Нет связи, сервер занят, ответ не разобран — ничего не записано, повтор позже.</summary>
        Failed,
        /// <summary>«enabled=false» на сервере уже стоит — не писали.</summary>
        AlreadyOff,
        /// <summary>Записали и проверили чтением.</summary>
        Written,
        /// <summary>403 — у этого входа нет прав на общие настройки; больше не пробуем.</summary>
        Forbidden,
    }

    /// <summary>Только для тестов: подставной сервер документа (метод, тело → ответ). Без него — клиент NurCRM (SettingsCloudSync.ApiProvider).</summary>
    public static Func<HttpMethod, JsonObject?, Task<JsonElement>>? TransportOverride { get; set; }

    /// <summary>Только для тестов: условия «владелец/админ + Продуктовый + автозакрытие включено» одним значением вместо профиля и настроек.</summary>
    public static Func<bool>? ConditionsOverride { get; set; }

    private static int _done;
    private static int _failed;
    private static int _running;

    /// <summary>Чистое условие записи: владелец/админ, строго «Продуктовый», автозакрытие 23:59 в кассе не выключено (null = по умолчанию включено).</summary>
    public static bool ShouldDisable(bool isOwnerOrAdmin, bool isGroceryShop, bool? midnightPreference) =>
        isOwnerOrAdmin && MidnightShiftRule.IsEnabled(midnightPreference, isGroceryShop);

    public static void ResetForTests()
    {
        Volatile.Write(ref _done, 0);
        Volatile.Write(ref _failed, 0);
        Volatile.Write(ref _running, 0);
        TransportOverride = null;
        ConditionsOverride = null;
    }

    private static bool ConditionsMet() =>
        ConditionsOverride is { } over
            ? over()
            : OperationsGate.Active && ShouldDisable(EmployeeAccessGate.CurrentUserIsOwnerOrAdmin(), MarketSpheres.IsGroceryShop, UserPreferences.Instance.ShiftAutoCloseMidnight); // 2026-12-11: касса 23:59 не работает без «Операций» — серверное закрытие не отключаем

    private static NurMarketApiClient? Api()
    {
        if (ServerOutageMonitor.IsOutage || CompanyInfoService.LastCompany?.Id is not { Length: > 0 })
            return null;
        return SettingsCloudSync.ApiProvider?.Invoke() is { } api && !string.IsNullOrEmpty(api.AccessToken) ? api : null;
    }

    private static Task<JsonElement> Request(NurMarketApiClient? api, HttpMethod method, JsonObject? body, TimeSpan timeout, CancellationToken ct) =>
        TransportOverride is { } t ? t(method, body) : api!.RequestAsync(method, SettingsPath, body, null, ct, timeout);

    public static async Task<Outcome> EnsureAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _done) != 0 || Volatile.Read(ref _failed) >= MaxFailedAttempts || !ConditionsMet())
            return Outcome.NotApplicable;
        NurMarketApiClient? api = null;
        if (TransportOverride is null && (api = Api()) is null)
            return Outcome.NotApplicable; // нет входа/связи — вернёмся при следующем обновлении компании (раз в ~10 минут)
        if (Interlocked.Exchange(ref _running, 1) != 0)
            return Outcome.NotApplicable;
        try
        {
            // 1) свежий GET: что сейчас в документе
            var before = ReadSettings(await Request(api, HttpMethod.Get, null, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false));
            if (before is null)
            {
                PosLogger.Log("Серверное автозакрытие смен: ответ настроек компании не разобран — не пишу.", "SHIFT");
                return Failed();
            }
            if (!TryBuildValue(before, out var merged, out var alreadyOff, out var why))
            {
                PosLogger.Log($"Серверное автозакрытие смен: {why} — не пишу.", "SHIFT");
                Volatile.Write(ref _done, 1);
                return Outcome.NotApplicable;
            }
            if (alreadyOff)
            {
                PosLogger.Log("Серверное автозакрытие смен уже выключено (ShiftAutoClose.enabled=false) — не пишу.", "SHIFT");
                Volatile.Write(ref _done, 1);
                return Outcome.AlreadyOff;
            }

            // 2) PATCH только своего ключа
            await Request(api, new HttpMethod("PATCH"), new JsonObject { [Key] = merged }, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);

            // 3) GET-проверка: ключ стоит, соседние ключи на месте (пропавшие возвращаем)
            var after = ReadSettings(await Request(api, HttpMethod.Get, null, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false));
            if (after is null)
            {
                PosLogger.Log("Серверное автозакрытие смен: записано, но проверочное чтение не разобрано — повторю проверку позже.", "SHIFT");
                return Failed();
            }
            var lost = MissingKeys(before, after);
            if (lost.Count > 0)
            {
                PosLogger.Log($"Серверное автозакрытие смен: после записи на сервере пропали ключи настроек компании ({lost.Count}) — возвращаю их обратно.", "WARNING");
                // Пропавшие ключи + свой ключ ещё раз: сервер без слияния заменит документ телом целиком, и тогда свой ключ иначе пропал бы вместе с возвратом.
                var restore = new JsonObject();
                foreach (var k in lost)
                    restore[k] = before[k]?.DeepClone();
                restore[Key] = merged.DeepClone();
                await Request(api, new HttpMethod("PATCH"), restore, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
                after = ReadSettings(await Request(api, HttpMethod.Get, null, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false));
                if (after is null || MissingKeys(before, after).Count > 0)
                {
                    PosLogger.Log("Серверное автозакрытие смен: ключи вернуть не удалось — проверьте настройки компании вручную.", "WARNING");
                    Volatile.Write(ref _done, 1); // не писать повторно и не усугублять
                    return Outcome.Failed;
                }
            }
            if (!IsOff(after))
            {
                PosLogger.Log("Серверное автозакрытие смен: после записи ключ не выключен — повторю позже.", "SHIFT");
                return Failed();
            }
            PosLogger.Log($"Серверное автозакрытие смен выключено для «Продуктового» (ShiftAutoClose.enabled=false; ключей в документе: {after.Count}, соседние на месте).", "SHIFT");
            Volatile.Write(ref _done, 1);
            return Outcome.Written;
        }
        catch (ApiException ex) when (ex.StatusCode == 403)
        {
            PosLogger.Log("Серверное автозакрытие смен: нет прав менять общие настройки компании — не пишу.", "SHIFT");
            Volatile.Write(ref _done, 1);
            return Outcome.Forbidden;
        }
        catch (OperationCanceledException)
        {
            return Outcome.Failed;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Серверное автозакрытие смен: не записано ({ex.GetType().Name}) — повтор позже.", "SHIFT");
            return Failed();
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private static Outcome Failed()
    {
        Interlocked.Increment(ref _failed);
        return Outcome.Failed;
    }

    /// <summary>Ответ документа {"settings": {...}} → объект настроек; null и пустой документ — пустой объект; иное — null (не разобран, не пишем).</summary>
    internal static JsonObject? ReadSettings(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("settings", out var s))
            return null;
        if (s.ValueKind == JsonValueKind.Null)
            return new JsonObject();
        return s.ValueKind == JsonValueKind.Object ? JsonNode.Parse(s.GetRawText()) as JsonObject : null;
    }

    /// <summary>Значение ключа ShiftAutoClose для записи: объект (или JSON-строка с объектом), в нём enabled=false, остальные поля (hours…) сохраняются; нет ключа — {"enabled": false}.
    /// Неизвестный вид значения (число, массив) не перезаписываем — why объясняет.</summary>
    internal static bool TryBuildValue(JsonObject settings, out JsonObject value, out bool alreadyOff, out string why)
    {
        value = new JsonObject();
        alreadyOff = false;
        why = "";
        if (!settings.TryGetPropertyValue(Key, out var node) || node is null)
        {
            value["enabled"] = false;
            return true;
        }
        JsonObject? obj = null;
        if (node is JsonObject o)
            obj = o;
        else if (node is JsonValue v && v.TryGetValue<string>(out var text))
        {
            try { obj = JsonNode.Parse(text) as JsonObject; }
            catch (JsonException) { obj = null; }
        }
        if (obj is null)
        {
            why = "ключ ShiftAutoClose на сервере в незнакомом виде";
            return false;
        }
        if (obj["enabled"] is JsonValue e && e.TryGetValue<bool>(out var enabled) && !enabled)
        {
            alreadyOff = true;
            return true;
        }
        value = (JsonObject)obj.DeepClone();
        value["enabled"] = false;
        return true;
    }

    internal static bool IsOff(JsonObject settings)
    {
        if (!settings.TryGetPropertyValue(Key, out var node) || node is null)
            return false;
        if (node is JsonValue sv && sv.TryGetValue<string>(out var text))
        {
            try { node = JsonNode.Parse(text); }
            catch (JsonException) { return false; }
        }
        return node is JsonObject o && o["enabled"] is JsonValue e && e.TryGetValue<bool>(out var b) && !b;
    }

    /// <summary>Ключи, которые были до записи и пропали после (сам ShiftAutoClose не считается). Значения не сравниваем: их мог законно изменить другой экземпляр (мобилка) между двумя чтениями.</summary>
    internal static List<string> MissingKeys(JsonObject before, JsonObject after)
    {
        var lost = new List<string>();
        foreach (var (key, value) in before)
            if (!string.Equals(key, Key, StringComparison.Ordinal) && value is not null && !after.ContainsKey(key))
                lost.Add(key);
        return lost;
    }
}
