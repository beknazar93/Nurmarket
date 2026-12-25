using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NurMarketKassa.Interfaces;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-12-25 (ответ бэкенда #0027a/#0028a, решение владельца «делай deleted_items в кассе»): строки, убранные из чека до оплаты, уходят и в СЕРВЕРНЫЙ журнал
/// pos/cart-item-deletions/ (раньше — только местный журнал этой кассы, <see cref="CartRemovalLogStore"/>).
/// • Чек оплачивается — список едет в теле быстрого чека (POST pos/checkout/ "deleted_items"). Хранится он в снимке чека (корень, поле <see cref="SnapshotField"/>),
///   поэтому переживает отложенный чек, вкладки, перезапуск и офлайн-очередь: досылка тем же ключом шлёт тот же список, повтор ключа журнал на сервере не задваивает.
/// • Чек так и не оплатили (очистили, удалили вкладку, закрыли смену, убрали последнюю строку) — один POST pos/cart-item-deletions/ в фоне. У этого адреса защиты
///   от повтора нет, поэтому после обрыва/таймаута НЕ повторяем: лучше потерять строку серверного журнала, чем задвоить (местный журнал остаётся).
/// • Ошибка в списке отменяет ВЕСЬ чек (400 validation_error) — поэтому каждая строка проверяется до отправки (<see cref="SanitizeLine"/>), плохие отбрасываются с записью
///   в журнал кассы. Если 400 по deleted_items всё же пришёл (<see cref="IsBodyError(Exception)"/>) — чек повторяется ТЕМ ЖЕ ключом без списка, а список уходит отдельно.
/// Кто удалил — сервер берёт пользователя запроса; время удаления сервер не принимает (у офлайн-чека будет время досылки).</summary>
public static class CartDeletions
{
    /// <summary>Поле снимка чека кассы (корень JSON) — строки уже в формате сервера.</summary>
    public const string SnapshotField = "deleted_items";

    /// <summary>Поле тела pos/checkout/.</summary>
    public const string BodyField = "deleted_items";

    public const int MaxLines = 500;
    public const int MaxReason = 255;
    public const int MaxName = 255;

    /// <summary>Строка журнала удалений в формате сервера: {product, name, qty, price, reason, approved_by}. null — строка негодная (причина в <paramref name="problem"/>).
    /// qty &gt; 0 до 3 знаков (0,0004 → 0 → строка не идёт); product и approved_by — только правильный uuid, иначе null; без товара обязательно name;
    /// price — число ≥ 0 или null; reason — до 255 символов (пустая — подпись по умолчанию, чтобы не зависеть от того, пускает ли сервер пустую строку).</summary>
    public static JsonObject? SanitizeLine(JsonNode? node, out string? problem)
    {
        problem = null;
        if (node is not JsonObject o)
        {
            problem = "строка не объект";
            return null;
        }

        var product = Uuid(Text(o["product"]));
        var name = Text(o["name"])?.Trim();
        if (name is { Length: > MaxName })
            name = name[..MaxName];
        if (product is null && string.IsNullOrEmpty(name))
        {
            problem = "нет ни товара (uuid), ни названия";
            return null;
        }

        if (Number(o["qty"]) is not { } rawQty)
        {
            problem = "количество не число";
            return null;
        }

        var qty = Math.Round(rawQty, 3, MidpointRounding.AwayFromZero);
        if (qty <= 0m)
        {
            problem = $"количество {rawQty.ToString(CultureInfo.InvariantCulture)} после округления до 3 знаков не больше нуля";
            return null;
        }

        decimal? price = Number(o["price"]) is { } p && p >= 0m ? Math.Round(p, 2, MidpointRounding.AwayFromZero) : null;
        var reason = Text(o["reason"])?.Trim();
        if (string.IsNullOrEmpty(reason))
            reason = DefaultReason();
        if (reason.Length > MaxReason)
            reason = reason[..MaxReason];

        return new JsonObject
        {
            ["product"] = product,
            ["name"] = string.IsNullOrEmpty(name) ? null : name,
            ["qty"] = qty,
            ["price"] = price,
            ["reason"] = reason,
            ["approved_by"] = Uuid(Text(o["approved_by"])),
        };
    }

    /// <summary>Годные строки (не больше <see cref="MaxLines"/>); отброшенные — в журнал кассы с причиной. Пустой список — поля в теле не будет.</summary>
    public static JsonArray Sanitize(IEnumerable<JsonNode?> lines, string context)
    {
        var result = new JsonArray();
        var dropped = 0;
        var overflow = 0;
        foreach (var node in lines)
        {
            var line = SanitizeLine(node, out var problem);
            if (line is null)
            {
                dropped++;
                PosLogger.Log($"DELETED_ITEMS ({context}): строка не отправлена — {problem}.", "WARNING");
                continue;
            }

            if (result.Count >= MaxLines)
            {
                overflow++;
                continue;
            }

            result.Add(line);
        }

        if (overflow > 0)
            PosLogger.Log($"DELETED_ITEMS ({context}): строк больше {MaxLines} — лишние {overflow} не отправлены (остались в местном журнале).", "WARNING");
        if (dropped > 0)
            PosLogger.Log($"DELETED_ITEMS ({context}): отброшено негодных строк: {dropped}.", "WARNING");
        return result;
    }

    /// <summary>Строки снимка чека (поле <see cref="SnapshotField"/>), уже проверенные. Нет поля — пустой список.</summary>
    public static JsonArray FromSnapshot(JsonElement root, string context)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(SnapshotField, out var raw) || raw.ValueKind != JsonValueKind.Array)
            return new JsonArray();
        JsonArray? nodes;
        try
        {
            nodes = JsonNode.Parse(raw.GetRawText()) as JsonArray;
        }
        catch (JsonException)
        {
            nodes = null;
        }

        return nodes is null ? new JsonArray() : Sanitize(nodes.ToList(), context);
    }

    /// <summary>Строка журнала из записи местного журнала: цена — цена строки чека за единицу; approved_by — null (местный журнал хранит имя/«код с сайта», не id сотрудника).</summary>
    public static JsonObject FromRecord(CartRemovalRecord r) => new()
    {
        ["product"] = r.ProductId,
        ["name"] = r.Title,
        ["qty"] = r.Quantity,
        ["price"] = r.UnitPrice,
        ["reason"] = ReasonText(r),
        ["approved_by"] = null,
    };

    /// <summary>Причина для сервера: причина из окна «Убрать из чека?» и заметка; без них — по виду удаления; плюс кто подтвердил (имя), если подтверждали.</summary>
    public static string ReasonText(CartRemovalRecord r)
    {
        var parts = new List<string>();
        var title = r.Reason switch
        {
            "changed_mind" => Tr.T("Покупатель передумал", "Сатып алуучу оюн өзгөрттү", "Customer changed mind", "Müşteri vazgeçti", "Xaridor fikridan qaytdi"),
            "cashier_error" => Tr.T("Ошибка кассира / скана", "Кассирдин / скандын катасы", "Cashier / scan error", "Kasiyer / okutma hatası", "Kassir / skaner xatosi"),
            "defect" => Tr.T("Брак или нет в наличии", "Бузук же жок", "Defective or out of stock", "Kusurlu veya stokta yok", "Nuqsonli yoki mavjud emas"),
            "other" => Tr.T("Другое", "Башка", "Other", "Diğer", "Boshqa"),
            _ => null,
        };
        if (title is not null)
            parts.Add(title);
        if (!string.IsNullOrWhiteSpace(r.Note))
            parts.Add(r.Note.Trim());
        if (parts.Count == 0)
            parts.Add(r.Kind switch
            {
                CartRemovalLogStore.KindClear => Tr.T("Очистка чека", "Чекти тазалоо", "Receipt cleared", "Fiş temizlendi", "Chek tozalandi"),
                CartRemovalLogStore.KindReceipt => Tr.T("Удалена вкладка чека", "Чектин өтмөгү өчүрүлдү", "Receipt tab deleted", "Fiş sekmesi silindi", "Chek varag'i o'chirildi"),
                CartRemovalLogStore.KindShiftClose => Tr.T("Неоплаченный чек при закрытии смены", "Смена жабылганда төлөнбөгөн чек", "Unpaid receipt at shift close", "Vardiya kapanışında ödenmemiş fiş", "Smena yopilganda to'lanmagan chek"),
                _ => DefaultReason(),
            });

        var who = CartRemovalLogStore.Confirmations(r.ConfirmedBy)
            .Select(c => !c.Badge && c.Who == CartRemovalLogStore.ConfirmedBySiteCode
                ? Tr.T("код с сайта", "сайттагы код", "website code", "site kodu", "saytdagi kod")
                : c.Who)
            .Where(w => !string.IsNullOrWhiteSpace(w))
            .ToList();
        if (who.Count > 0)
            parts.Add(Tr.T("подтвердил: ", "ырастады: ", "confirmed by: ", "onaylayan: ", "tasdiqladi: ") + string.Join(", ", who));
        return string.Join(" · ", parts);
    }

    private static string DefaultReason() => Tr.T("Удалено из чека", "Чектен өчүрүлдү", "Removed from receipt", "Fişten çıkarıldı", "Chekdan olib tashlandi");

    /// <summary>Дописывает строки в снимок текущего чека (удаление строки / «только 1 шт.» до оплаты).</summary>
    public static void AppendToCart(ICartService cart, IEnumerable<JsonObject> lines)
    {
        if (!cart.HasCart)
            return;
        var add = Sanitize(lines, "в чек");
        if (add.Count == 0)
            return;
        var current = FromSnapshot(cart.Root, "в чек");
        foreach (var line in add.ToList())
        {
            add.Remove(line);
            current.Add(line);
        }

        ReceiptSnapshotCartEditor.PatchDeletedItems(cart, current);
    }

    /// <summary>Снимок чека без поля <see cref="SnapshotField"/> (null — поля не было или JSON не читается).</summary>
    public static string? StripFromCartJson(string? cartJson)
    {
        if (string.IsNullOrWhiteSpace(cartJson) || !cartJson.Contains(SnapshotField, StringComparison.Ordinal))
            return null;
        try
        {
            if (JsonNode.Parse(cartJson) is JsonObject o && o.Remove(SnapshotField))
                return o.ToJsonString();
        }
        catch (JsonException) { /* нечитаемый снимок — не трогаем */ }
        return null;
    }

    /// <summary>Строки из снимка (текст JSON), уже проверенные.</summary>
    public static JsonArray FromCartJson(string? cartJson, string context)
    {
        if (string.IsNullOrWhiteSpace(cartJson) || !cartJson.Contains(SnapshotField, StringComparison.Ordinal))
            return new JsonArray();
        try
        {
            using var doc = JsonDocument.Parse(cartJson);
            return FromSnapshot(doc.RootElement, context);
        }
        catch (JsonException)
        {
            return new JsonArray();
        }
    }

    /// <summary>400 из-за списка удалений: в fields (или в тексте ответа) есть ключ deleted_items / deleted_items[N]….</summary>
    public static bool IsBodyError(Exception? ex) =>
        ex is ApiException { StatusCode: 400 } api && (api.Payload is { } p ? IsBodyErrorPayload(p) : api.Message.Contains(BodyField, StringComparison.Ordinal));

    /// <summary>То же по телу ответа (одиночный ответ или строка results[] пакета).</summary>
    public static bool IsBodyErrorPayload(JsonElement payload)
    {
        try
        {
            if (payload.ValueKind != JsonValueKind.Object)
                return payload.ValueKind == JsonValueKind.String && (payload.GetString() ?? "").Contains(BodyField, StringComparison.Ordinal);
            var code = ServerErrorCodes.Code(payload);
            if (code is not null && code != ServerErrorCodes.ValidationError)
                return false;
            foreach (var holder in new[] { payload, payload.TryGetProperty("detail", out var d) ? d : default })
                if (holder.ValueKind == JsonValueKind.Object && holder.TryGetProperty("fields", out var f) && f.ValueKind == JsonValueKind.Object)
                    foreach (var field in f.EnumerateObject())
                        if (field.Name.StartsWith(BodyField, StringComparison.Ordinal))
                            return true;
            return payload.GetRawText().Contains("\"" + BodyField, StringComparison.Ordinal);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static readonly AsyncLocal<IPosCartDeletionsApi?> TestApi = new();

    /// <summary>Подмена адреса в тестах — только для своего потока выполнения (AsyncLocal), параллельные тесты её не видят.</summary>
    internal static IPosCartDeletionsApi? ApiForTests
    {
        get => TestApi.Value;
        set => TestApi.Value = value;
    }

    /// <summary>Адрес журнала удалений этой кассы (null — недоступен).</summary>
    public static IPosCartDeletionsApi? DefaultApi => TestApi.Value ?? PosApp.SalesApi as IPosCartDeletionsApi;

    /// <summary>Таймаут отдельного POST pos/cart-item-deletions/.</summary>
    internal static TimeSpan StandaloneTimeout = TimeSpan.FromSeconds(20);

    /// <summary>Отдельный POST pos/cart-item-deletions/ {"items": [...], "shift"?}. Один раз, без повтора (у адреса нет защиты от повтора). Ошибки — только в журнал кассы.
    /// true — сервер принял. Вызывать в фоне (<see cref="SendInBackground"/>): продажу и кассира не задерживает.
    /// 2026-12-26 (аудит кассы, п.2): запрос ТОЧНО не ушёл (нет сети, DNS, отказ соединения) — пачка ложится в очередь на диске (<see cref="PendingStandalone"/>)
    /// и досылается проходом синхронизации (<see cref="FlushPendingAsync"/>). При неясном исходе (таймаут, обрыв после отправки) по-прежнему без повтора.</summary>
    public static async Task<bool> SendStandaloneAsync(IPosCartDeletionsApi? api, JsonArray items, string? shiftId, string context)
    {
        var (ok, notSent) = await PostOnceAsync(api, items, shiftId, context).ConfigureAwait(false);
        if (!ok && notSent)
            PendingStandalone.Enqueue(items, shiftId, context);
        return ok;
    }

    /// <summary>2026-12-26: одна попытка POST. notSent — запрос точно не ушёл (можно досылать без риска задвоить).</summary>
    private static async Task<(bool Ok, bool NotSent)> PostOnceAsync(IPosCartDeletionsApi? api, JsonArray items, string? shiftId, string context)
    {
        if (items.Count == 0)
            return (false, false);
        if (api is null)
        {
            PosLogger.Log($"DELETED_ITEMS ({context}): отправка недоступна — {items.Count} строк(и) только в местном журнале.", "WARNING");
            return (false, false);
        }

        var body = new JsonObject { ["items"] = items };
        if (Guid.TryParse(shiftId, out _))
            body["shift"] = shiftId!.Trim();
        try
        {
            await api.PostCartItemDeletionsAsync(body, StandaloneTimeout, CancellationToken.None).ConfigureAwait(false);
            PosLogger.Log($"DELETED_ITEMS ({context}): на сервер ушло строк: {items.Count}.", "CART");
            return (true, false);
        }
        catch (Exception ex)
        {
            if (PosCheckoutService.DefinitelyNotSent(ex))
            {
                PosLogger.Log($"DELETED_ITEMS ({context}): запрос не ушёл (нет связи) — {items.Count} строк(и) в очередь досылки: {ex.Message}", "WARNING");
                return (false, true);
            }

            // Без повтора: после таймаута/обрыва запрос мог дойти — повтор задвоил бы журнал на сервере.
            PosLogger.Log($"DELETED_ITEMS ({context}): сервер не принял {items.Count} строк(и), повтор не делаем (местный журнал остаётся): {ex.Message}", "WARNING");
            return (false, false);
        }
    }

    private static readonly SemaphoreSlim FlushGate = new(1, 1);

    /// <summary>2026-12-26 (аудит кассы, п.2): досылка пачек, которые точно не ушли (нет связи). Вызывается проходом синхронизации (SyncService), когда связь есть.
    /// Пачки чужой компании не трогаем. Снова «не ушло» — остановка до следующего прохода; принято или неясный исход/отказ сервера — пачка убирается (без повтора, как и раньше).</summary>
    public static async Task FlushPendingAsync(IPosCartDeletionsApi? api, CancellationToken ct)
    {
        if (api is null || !await FlushGate.WaitAsync(0, ct).ConfigureAwait(false))
            return;
        try
        {
            var company = CompanyInfoService.LastCompany?.Id;
            foreach (var entry in PendingStandalone.LoadAll())
            {
                if (ct.IsCancellationRequested)
                    return;
                if (!string.IsNullOrEmpty(entry.CompanyId) && !string.IsNullOrEmpty(company)
                    && !string.Equals(entry.CompanyId, company, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (JsonNode.Parse(entry.ItemsJson) is not JsonArray items || items.Count == 0)
                {
                    PendingStandalone.Remove(entry.Id);
                    continue;
                }

                var (ok, notSent) = await PostOnceAsync(api, items, entry.ShiftId, (entry.Context ?? "") + ", досылка").ConfigureAwait(false);
                if (!ok && notSent)
                    return; // связи снова нет — остальное в следующий проход
                PendingStandalone.Remove(entry.Id);
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"DELETED_ITEMS: досылка очереди не удалась: {ex.Message}", "WARNING");
        }
        finally
        {
            FlushGate.Release();
        }
    }

    /// <summary>2026-12-26 (аудит кассы, п.2): очередь пачек журнала удалений, которые точно не ушли (файл pending_cart_deletions.json в папке данных кассы).</summary>
    public static class PendingStandalone
    {
        private const int MaxEntries = 300;
        private static readonly object Gate = new();

        public sealed class Entry
        {
            public string Id { get; set; } = Guid.NewGuid().ToString("N");
            public string ItemsJson { get; set; } = "[]";
            public string? ShiftId { get; set; }
            public string? Context { get; set; }
            public string? CompanyId { get; set; }
            public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
        }

        private static string FilePath => Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "pending_cart_deletions.json");

        public static List<Entry> LoadAll()
        {
            lock (Gate)
            {
                try
                {
                    var text = AtomicFile.ReadAllText(FilePath);
                    return string.IsNullOrWhiteSpace(text) ? new List<Entry>() : JsonSerializer.Deserialize<List<Entry>>(text) ?? new List<Entry>();
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"DELETED_ITEMS: очередь досылки не прочитана: {ex.Message}", "WARNING");
                    return new List<Entry>();
                }
            }
        }

        public static void Enqueue(JsonArray items, string? shiftId, string? context)
        {
            lock (Gate)
            {
                try
                {
                    var all = LoadAll();
                    all.Add(new Entry
                    {
                        ItemsJson = items.ToJsonString(),
                        ShiftId = Guid.TryParse(shiftId, out _) ? shiftId!.Trim() : null,
                        Context = context,
                        CompanyId = CompanyInfoService.LastCompany?.Id,
                    });
                    if (all.Count > MaxEntries)
                        all.RemoveRange(0, all.Count - MaxEntries); // переполнение — теряем самые старые (местный журнал их хранит)
                    Save(all);
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"DELETED_ITEMS: пачка не поставлена в очередь досылки (останется в местном журнале): {ex.Message}", "WARNING");
                }
            }
        }

        public static void Remove(string id)
        {
            lock (Gate)
            {
                try
                {
                    var all = LoadAll();
                    if (all.RemoveAll(e => e.Id == id) > 0)
                        Save(all);
                }
                catch (Exception ex)
                {
                    PosLogger.Log($"DELETED_ITEMS: пачка не убрана из очереди досылки: {ex.Message}", "WARNING");
                }
            }
        }

        private static void Save(List<Entry> all)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(all));
        }
    }

    /// <summary>То же в фоне (кассир и продажа не ждут); сбой задачи — только в журнал кассы.</summary>
    public static void SendInBackground(IPosCartDeletionsApi? api, JsonArray items, string? shiftId, string context) =>
        SendStandaloneAsync(api, items, shiftId, context).ContinueWith(
            t => PosLogger.Log($"DELETED_ITEMS ({context}): сбой фоновой отправки: {t.Exception?.GetBaseException().Message}", "WARNING"),
            TaskContinuationOptions.OnlyOnFaulted);

    private static string? Text(JsonNode? node) =>
        node is JsonValue v ? v.TryGetValue<string>(out var s) ? s : v.ToJsonString() : null;

    private static string? Uuid(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) && Guid.TryParse(raw.Trim(), out var g) ? g.ToString("D") : null;

    private static decimal? Number(JsonNode? node)
    {
        if (node is not JsonValue v)
            return null;
        if (v.TryGetValue<decimal>(out var d))
            return d;
        if (v.TryGetValue<long>(out var l))
            return l;
        if (v.TryGetValue<int>(out var i))
            return i;
        if (v.TryGetValue<double>(out var f))
            return double.IsFinite(f) && Math.Abs(f) < 1e12 ? (decimal)f : null;
        if (v.TryGetValue<string>(out var s)
            && decimal.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return null;
    }
}
