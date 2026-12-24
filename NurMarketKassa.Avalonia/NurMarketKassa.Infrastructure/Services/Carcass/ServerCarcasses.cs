using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>Туша с сервера (GET api/main/carcasses/): id, номер/партия, дата поступления, остаток веса (кг; null — сервер не прислал) и товары (части), которые с неё списываются.</summary>
/// <remarks>2026-12-20: <c>Label</c> — вид и название туши («Бык — Алмаз», поле label или title), <c>InitialKg</c> — первоначальный вес (weight или purchase.kg); null — сервер не прислал, колонку не показываем.</remarks>
public sealed record ServerCarcass(string Id, string Number, DateTime? Date, decimal? RemainingKg, IReadOnlyList<string> ProductIds, bool IsOpen, string? Label = null, decimal? InitialKg = null,
    // 2026-12-23 (выкатка сервера 24.12, туши «общий вес»): mode туши (shared — общий вес группы товаров) и вид (kind); у старого сервера полей нет — null.
    string? Mode = null, string? Kind = null)
{
    /// <summary>2026-12-23: туша «общий вес» (mode=shared): остаток только у туши, товары группы показывают её общий остаток, carcass_id в продаже не шлётся.</summary>
    public bool IsShared => string.Equals(Mode?.Trim(), ServerCarcasses.SharedMode, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 2026-12-19 (ответ Умара 18–19.12, модуль Маркетплейса «Учёт мяса по тушам», код <c>carcasses</c>): список туш компании для выбора туши в строке чека.
/// В строке pos/checkout можно передать <c>carcass_id</c>: сервер списывает сначала с этой туши, нехватка — по FIFO (в ответе warnings[carcass_fallback]).
/// По умолчанию (кассир ничего не выбрал) поле не шлётся — сервер сам списывает по FIFO. Кнопка «Туша…» есть только при включённом модуле и если у товара есть открытые туши.
/// Список кэшируется (не дёргаем сервер на каждую строку); 403 carcasses_disabled — модуль выключен: кнопки нет, ошибок кассиру нет, повторный запрос не раньше чем через 30 минут.
/// Точная форма ответа GET carcasses/ у Умара ещё не получена (вопросы отправлены 18.12) — разбор терпим: список или {results|data|items}, поля по нескольким вероятным именам.
/// Деньги не трогаем: carcass_id не влияет на цену и итог строки.
/// </summary>
public static class ServerCarcasses
{
    public const string Path = "api/main/carcasses/";
    public const string DisabledCode = "carcasses_disabled";
    public const string NotFoundCode = "carcass_not_found";
    public const string ConflictCode = "carcass_conflict";
    /// <summary>2026-12-23 (выкатка сервера 24.12): режим туши «общий вес» — POST carcasses/ с mode=shared; включает владелец (settings/stock/ carcasses_shared).</summary>
    public const string SharedMode = "shared";

    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan DisabledFor = TimeSpan.FromMinutes(30);

    private static readonly object Gate = new();
    private static readonly SemaphoreSlim Loading = new(1, 1);
    private static IReadOnlyList<ServerCarcass> _items = Array.Empty<ServerCarcass>();
    private static string _account = "";
    private static DateTime _loadedAtUtc = DateTime.MinValue;
    private static DateTime _disabledUntilUtc = DateTime.MinValue;

    /// <summary>Клиент API; не задан — тот же, что у платных функций и бонусов.</summary>
    public static Func<NurMarketApiClient?>? ApiProvider { get; set; }

    /// <summary>Только для тестов: вместо запроса к серверу.</summary>
    internal static Func<CancellationToken, Task<JsonElement>>? LoadOverride { get; set; }

    /// <summary>Только для тестов: подмена «модуль включён» (null — решает CompanyModules).</summary>
    internal static bool? ModuleOverrideForTests { get; set; }

    private static NurMarketApiClient? Api =>
        (ApiProvider ?? CompanyModules.ApiProvider ?? ServerAddons.ApiProvider ?? ServerLoyalty.ApiProvider)?.Invoke() is { } api && !string.IsNullOrEmpty(api.AccessToken) ? api : null;

    private static bool ModuleOn => ModuleOverrideForTests ?? CompanyModules.IsOn(ModuleIds.Carcasses, profileDefault: false);

    /// <summary>Сервер уже ответил 403 carcasses_disabled (или реестр модулей знает, что «Учёт мяса по тушам» выключен) — туши не спрашиваем и в чек не шлём.</summary>
    public static bool KnownOff
    {
        get
        {
            if (DateTime.UtcNow < _disabledUntilUtc)
                return true;
            return ModuleOverrideForTests is { } forced ? !forced : CompanyModules.IsKnown && !CompanyModules.IsOn(ModuleIds.Carcasses, profileDefault: false);
        }
    }

    /// <summary>Модуль включён и сервер туши не отключал: выбор туши в чеке доступен.</summary>
    public static bool IsAvailable => ModuleOn && DateTime.UtcNow >= _disabledUntilUtc;

    /// <summary>Открытые туши, с которых списывается товар; от самой старой (порядок FIFO). Нет модуля / нет туш — пусто. Только из памяти, без запросов.</summary>
    public static IReadOnlyList<ServerCarcass> ForProduct(string? productId)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(productId))
            return Array.Empty<ServerCarcass>();
        var items = Snapshot();
        return items.Where(c => c.IsOpen && c.ProductIds.Any(p => string.Equals(p, productId, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    public static bool HasFor(string? productId) => ForProduct(productId).Count > 0;

    /// <summary>2026-12-23 (аудит №7, п. 4): туши, которые кассир может выбрать вручную. Товар «общего веса» (mode=shared) списывается сервером строго по очереди туш,
    /// carcass_id у него не шлётся (QuickCheckoutBody) — выбор туши ему не показываем совсем, чтобы кассир не «выбирал» впустую.</summary>
    public static IReadOnlyList<ServerCarcass> PickableFor(string? productId) =>
        IsSharedProduct(productId) ? Array.Empty<ServerCarcass>() : ForProduct(productId).Where(c => !c.IsShared).ToList();

    public static bool CanPickFor(string? productId) => PickableFor(productId).Count > 0;

    /// <summary>2026-12-23 (выкатка сервера 24.12, туши «общий вес»): товар списывается с туш «общего веса» — сервер сам ведёт очередь туш, carcass_id в продаже НЕ шлём.
    /// Признак — товар входит в тушу mode=shared из списка (кэш, без запросов). Без признаков — false (как раньше).</summary>
    // 2026-12-23 (аудит №7, п. 3): раньше включённый у компании carcasses_shared делал «общим» ЛЮБОЙ товар — у старых туш «по туше» выбор туши молча терялся.
    // Флаг компании только разрешает создавать такие туши; режим товара определяет его туша.
    public static bool IsSharedProduct(string? productId)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return false;
        var id = productId.Trim();
        return Snapshot().Any(c => c.IsShared && c.ProductIds.Any(p => string.Equals(p, id, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>2026-12-23 (туши «общий вес»): товары одной группы — все товары открытых туш mode=shared, связанных с этим товаром (сам товар — первым).
    /// У сервера quantity каждого товара группы = общий остаток туш группы, поэтому продажа одного товара уменьшает остаток всех. Не shared — только сам товар.</summary>
    // 2026-12-23 (аудит №7, п. 3): группа транзитивная — А с Б в туше 1, Б с В в туше 2 → {А, Б, В} для любого из трёх (раньше у А выходило {А, Б}).
    // Карта «товар → группа» строится один раз на снимок списка туш (вызывается в цикле по товарам).
    public static IReadOnlyList<string> SharedGroupOf(string? productId)
    {
        if (string.IsNullOrWhiteSpace(productId))
            return Array.Empty<string>();
        var id = productId.Trim();
        var map = GroupMap();
        if (!map.TryGetValue(id, out var members))
            return new[] { id };
        var group = new List<string>(members.Count) { id };
        foreach (var p in members)
            if (!string.Equals(p, id, StringComparison.OrdinalIgnoreCase))
                group.Add(p);
        return group;
    }

    private static IReadOnlyList<ServerCarcass>? _groupSource;
    private static Dictionary<string, IReadOnlyList<string>> _groupMap = new(StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, IReadOnlyList<string>> GroupMap()
    {
        var items = Snapshot();
        lock (Gate)
        {
            if (ReferenceEquals(_groupSource, items))
                return _groupMap;
        }
        // объединение групп (поиск в ширину по общим товарам открытых shared-туш)
        var shared = items.Where(c => c.IsShared && c.IsOpen && c.ProductIds.Count > 0).ToList();
        var byProduct = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < shared.Count; i++)
            foreach (var p in shared[i].ProductIds)
            {
                if (!byProduct.TryGetValue(p, out var list))
                    byProduct[p] = list = new List<int>();
                list.Add(i);
            }
        var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var seen = new bool[shared.Count];
        for (var start = 0; start < shared.Count; start++)
        {
            if (seen[start])
                continue;
            var members = new List<string>();
            var queue = new Queue<int>();
            queue.Enqueue(start);
            seen[start] = true;
            while (queue.Count > 0)
            {
                var c = shared[queue.Dequeue()];
                foreach (var p in c.ProductIds)
                {
                    if (members.Contains(p, StringComparer.OrdinalIgnoreCase))
                        continue;
                    members.Add(p);
                    foreach (var next in byProduct[p])
                        if (!seen[next])
                        {
                            seen[next] = true;
                            queue.Enqueue(next);
                        }
                }
            }
            foreach (var p in members)
                map[p] = members;
        }
        lock (Gate)
        {
            _groupSource = items;
            _groupMap = map;
        }
        return map;
    }

    /// <summary>Номер туши по id (для сообщений); нет в кэше — сам id.</summary>
    public static string NumberOf(string? carcassId)
    {
        if (string.IsNullOrWhiteSpace(carcassId))
            return "?";
        var found = Snapshot().FirstOrDefault(c => string.Equals(c.Id, carcassId, StringComparison.OrdinalIgnoreCase));
        return found?.Number is { Length: > 0 } n ? n : carcassId.Trim();
    }

    private static IReadOnlyList<ServerCarcass> Snapshot()
    {
        lock (Gate)
            return string.Equals(_account, ServerCapabilities.AccountKey(), StringComparison.Ordinal) ? _items : Array.Empty<ServerCarcass>();
    }

    /// <summary>Список устарел (или другой аккаунт) и его пора перечитать. Модуль выключен — false.</summary>
    public static bool NeedsRefresh
    {
        get
        {
            if (!IsAvailable)
                return false;
            lock (Gate)
                return !string.Equals(_account, ServerCapabilities.AccountKey(), StringComparison.Ordinal) || DateTime.UtcNow - _loadedAtUtc > Ttl;
        }
    }

    /// <summary>2026-12-24 (аудит №10, П3): список загружен для текущего аккаунта (после смены аккаунта — false, перечитать сразу).</summary>
    public static bool LoadedForCurrentAccount
    {
        get
        {
            lock (Gate)
                return string.Equals(_account, ServerCapabilities.AccountKey(), StringComparison.Ordinal);
        }
    }

    /// <summary>Сколько прошло с последней загрузки списка (2026-12-21: окно выбора туши в чеке перечитывает список, если он старше 30 секунд). Не загружался — очень много.</summary>
    public static TimeSpan Age
    {
        get
        {
            lock (Gate)
                return DateTime.UtcNow - _loadedAtUtc;
        }
    }

    /// <summary>Сбросить кэш (сервер отказал carcass_not_found / carcass_conflict — список туш устарел): следующий вызов перечитает.</summary>
    public static void Invalidate()
    {
        lock (Gate)
            _loadedAtUtc = DateTime.MinValue;
    }

    /// <summary>Отказ сервера про выбранную тушу (туши уже нет / закрыта / не подходит товару).</summary>
    public static bool IsRefusal(Exception? ex) =>
        ex is ApiException && (ServerErrorCodes.Is(ex, NotFoundCode) || ServerErrorCodes.Is(ex, ConflictCode));

    /// <summary>2026-12-19: то же по телу ответа без исключения (строка результата пакетной досылки pos/checkout/batch/): код carcass_not_found / carcass_conflict в code/error или в тексте ответа.</summary>
    public static bool IsRefusalPayload(JsonElement payload)
    {
        if (ServerErrorCodes.Code(payload) is { } code && (code == NotFoundCode || code == ConflictCode))
            return true;
        if (payload.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
            return false;
        var raw = payload.GetRawText();
        return raw.Contains(NotFoundCode, StringComparison.OrdinalIgnoreCase) || raw.Contains(ConflictCode, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>2026-12-19: тост кассиру, когда выбранной туши на сервере уже нет / она занята, а чек проведён по порядку (FIFO) без неё.</summary>
    // 2026-12-22 (аудит, удобство): вместо «FIFO» — «по очереди прихода»
    public static string FallbackToast() => Tr.T(
        "Туша не найдена — продано по очереди прихода.",
        "Союш табылган жок — келген кезек боюнча сатылды.",
        "Carcass not found — sold in delivery order.",
        "Karkas bulunamadı — giriş sırasıyla satıldı.",
        "Tusha topilmadi — kirim navbati bo'yicha sotildi.");

    /// <summary>Перечитать список туш (GET carcasses/). true — список изменился. Модуль выключен / кэш свежий (без force) / идёт загрузка — false, без запроса.
    /// 403 carcasses_disabled — «модуль выключен» запоминается на 30 минут; остальные ошибки — тихо, в журнал, повтор по сроку кэша.</summary>
    public static async Task<bool> RefreshAsync(bool force = false, CancellationToken ct = default)
    {
        if (!IsAvailable || (!force && !NeedsRefresh))
            return false;
        if (!await Loading.WaitAsync(0, ct).ConfigureAwait(false))
            return false;
        try
        {
            var account = ServerCapabilities.AccountKey();
            JsonElement response;
            try
            {
                if (LoadOverride is { } load)
                    response = await load(ct).ConfigureAwait(false);
                else if (Api is { } api)
                    response = await api.RequestAsync(HttpMethod.Get, Path, null, null, ct, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                else
                    return false;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (ApiException ex) when (ex.StatusCode == 403 && IsDisabled(ex))
            {
                lock (Gate)
                {
                    _disabledUntilUtc = DateTime.UtcNow + DisabledFor;
                    _items = Array.Empty<ServerCarcass>();
                    _account = account;
                    _loadedAtUtc = DateTime.UtcNow;
                }
                PosLogger.Log("Туши: сервер ответил 403 carcasses_disabled — модуль «Учёт мяса по тушам» выключен, кнопка «Туша…» скрыта.", "API");
                return true;
            }
            catch (ApiException ex) when (ex.StatusCode == 403)
            {
                // 2026-12-19 (ответ Умара 19.12): кассир без права видеть закупку получает 403 permission_denied на список туш — выбор туши ему недоступен:
                // кнопки «Туша…» нет, ошибок нет, продажа идёт без carcass_id (сервер списывает по FIFO). Повтор — по сроку кэша (старый список не оставляем).
                bool hadItems;
                lock (Gate)
                {
                    hadItems = _items.Count > 0;
                    _items = Array.Empty<ServerCarcass>();
                    _account = account;
                    _loadedAtUtc = DateTime.UtcNow;
                }
                PosLogger.Log("Туши: сервер ответил 403 — у этого пользователя нет права видеть закупки, кнопка «Туша…» скрыта (продажа по FIFO).", "API");
                return hadItems;
            }
            catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException or OperationCanceledException or IOException)
            {
                lock (Gate)
                {
                    if (!string.Equals(_account, account, StringComparison.Ordinal))
                        _items = Array.Empty<ServerCarcass>(); // чужой аккаунт: старый список не показываем
                    _account = account;
                    _loadedAtUtc = DateTime.UtcNow; // не долбим сервер: повтор через срок кэша
                }
                PosLogger.Log($"Туши: список не загружен ({(ex is ApiException a ? "HTTP " + a.StatusCode : ex.GetType().Name)}) — выбор туши недоступен.", "WARNING");
                return false;
            }

            var parsed = Parse(response);
            // 2026-12-23 (выкатка 24.12): модуль туш включён — в фоне читаем settings/stock/ (carcasses_shared), не чаще раза в 5 минут; только чтение
            if (LoadOverride is null)
                ServerStock.RefreshPoliciesInBackground();
            bool changed;
            lock (Gate)
            {
                changed = !string.Equals(_account, account, StringComparison.Ordinal) || !SameList(_items, parsed);
                _items = parsed;
                _account = account;
                _loadedAtUtc = DateTime.UtcNow;
                _disabledUntilUtc = DateTime.MinValue;
            }
            return changed;
        }
        finally
        {
            Loading.Release();
        }
    }

    /// <summary>403 с кодом carcasses_disabled (или самим текстом кода в теле).</summary>
    private static bool IsDisabled(ApiException ex) =>
        ServerErrorCodes.Is(ex, DisabledCode) || (ex.Payload?.GetRawText() ?? ex.Message).Contains(DisabledCode, StringComparison.OrdinalIgnoreCase);

    /// <summary>Только для тестов: подставить список туш (без запроса).</summary>
    internal static void SetForTests(IEnumerable<ServerCarcass>? items)
    {
        lock (Gate)
        {
            _items = items?.ToList() ?? new List<ServerCarcass>();
            _account = ServerCapabilities.AccountKey();
            _loadedAtUtc = DateTime.UtcNow;
            _disabledUntilUtc = DateTime.MinValue;
        }
    }

    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _items = Array.Empty<ServerCarcass>();
            _account = "";
            _loadedAtUtc = DateTime.MinValue;
            _disabledUntilUtc = DateTime.MinValue;
        }
        LoadOverride = null;
        ModuleOverrideForTests = null;
    }

    private static bool SameList(IReadOnlyList<ServerCarcass> a, IReadOnlyList<ServerCarcass> b) =>
        a.Count == b.Count && a.Zip(b).All(z => z.First.Id == z.Second.Id && z.First.Number == z.Second.Number && z.First.RemainingKg == z.Second.RemainingKg
                                                && z.First.IsOpen == z.Second.IsOpen && z.First.ProductIds.SequenceEqual(z.Second.ProductIds)
                                                && z.First.Mode == z.Second.Mode && z.First.Kind == z.Second.Kind); // 2026-12-23: режим и вид туши

    // ───────────────────────────── разбор ответа ─────────────────────────────

    /// <summary>Разбор ответа GET carcasses/: массив или объект с массивом в results / data / items; лишние и неизвестные поля пропускаются, туша без id — тоже. Порядок — от старой к новой.</summary>
    public static IReadOnlyList<ServerCarcass> Parse(JsonElement root)
    {
        var array = root;
        if (root.ValueKind == JsonValueKind.Object)
        {
            array = default;
            foreach (var name in new[] { "results", "data", "items", "carcasses" })
                if (root.TryGetProperty(name, out var inner) && inner.ValueKind == JsonValueKind.Array)
                {
                    array = inner;
                    break;
                }
        }
        if (array.ValueKind != JsonValueKind.Array)
            return Array.Empty<ServerCarcass>();

        var list = new List<ServerCarcass>();
        foreach (var el in array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
        {
            var id = Str(el, "id", "uuid", "carcass_id");
            if (id is null)
                continue;
            var products = new List<string>();
            AddProduct(products, el, "product", "product_id");
            foreach (var listName in new[] { "product_ids", "products", "parts", "items" })
                if (el.TryGetProperty(listName, out var many) && many.ValueKind == JsonValueKind.Array)
                    foreach (var p in many.EnumerateArray())
                    {
                        if (p.ValueKind == JsonValueKind.String || p.ValueKind == JsonValueKind.Number)
                            AddId(products, p.ValueKind == JsonValueKind.String ? p.GetString() : p.GetRawText());
                        else if (p.ValueKind == JsonValueKind.Object)
                            AddProduct(products, p, "product", "product_id", "id");
                    }
            var closed = Flag(el, "closed") || Flag(el, "is_closed") || (el.TryGetProperty("closed_at", out var closedAt) && closedAt.ValueKind is JsonValueKind.String)
                         || (Str(el, "status") is { } st && st.ToLowerInvariant() is "closed" or "done" or "finished" or "written_off" or "sold");
            var remaining = Dec(el, "remaining_weight", "remaining", "weight_left", "rest_weight", "left_kg", "balance", "stock");
            // 2026-12-20: в ответе сервера остаток — поле left (число или {kg}); ниже запасные имена выше не нашлись
            if (remaining is null && el.TryGetProperty("left", out var leftEl))
                remaining = leftEl.ValueKind == JsonValueKind.Object ? Dec(leftEl, "kg", "weight", "qty") : Dec(el, "left");
            // 2026-12-20: первоначальный вес — weight или purchase.kg; вид и название — label или title («Бык — название»)
            var initial = Dec(el, "weight", "weight_kg", "initial_weight", "start_weight", "total_weight");
            if (initial is null && el.TryGetProperty("purchase", out var purchaseEl) && purchaseEl.ValueKind == JsonValueKind.Object)
                initial = Dec(purchaseEl, "kg", "weight", "weight_kg");
            var label = Str(el, "label", "title");
            var open = !closed && (remaining is null || remaining > 0m);
            list.Add(new ServerCarcass(id, Str(el, "number", "batch_number", "lot_number", "lot", "code", "doc_number", "name") ?? id,
                Date(el, "arrived_at", "received_at", "date", "created_at"), remaining, products, open, label, initial,
                Str(el, "mode"), Str(el, "kind"))); // 2026-12-23 (выкатка 24.12): mode=shared и вид туши
        }
        return list.OrderBy(c => c.Date ?? DateTime.MaxValue).ThenBy(c => c.Number, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static void AddProduct(List<string> into, JsonElement o, params string[] names)
    {
        foreach (var n in names)
            if (o.TryGetProperty(n, out var v))
            {
                if (v.ValueKind == JsonValueKind.Object)
                    AddId(into, Str(v, "id", "uuid"));
                else if (v.ValueKind == JsonValueKind.String)
                    AddId(into, v.GetString());
                else if (v.ValueKind == JsonValueKind.Number)
                    AddId(into, v.GetRawText());
            }
    }

    private static void AddId(List<string> into, string? id)
    {
        if (!string.IsNullOrWhiteSpace(id) && !into.Contains(id.Trim(), StringComparer.OrdinalIgnoreCase))
            into.Add(id.Trim());
    }

    private static string? Str(JsonElement o, params string[] names)
    {
        foreach (var n in names)
            if (o.TryGetProperty(n, out var v))
            {
                var text = v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null };
                if (!string.IsNullOrWhiteSpace(text))
                    return text.Trim();
            }
        return null;
    }

    private static decimal? Dec(JsonElement o, params string[] names)
    {
        foreach (var n in names)
            if (ServerErrorCodes.Number(o, n) is { } d)
                return d;
        return null;
    }

    private static bool Flag(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static DateTime? Date(JsonElement o, params string[] names)
    {
        foreach (var n in names)
            if (Str(o, n) is { } text && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d))
                return d.ToLocalTime();
        return null;
    }
}
