using System.Net.Http;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>Чем кончилось закрытие или удаление туши.</summary>
public enum MeatCarcassResult
{
    /// <summary>Сервер сделал (список надо перечитать).</summary>
    Done,

    /// <summary>409 carcass_not_empty: мясо осталось, а <c>write_off_rest</c> не передан — нужен вопрос «списать остаток?».</summary>
    NotEmpty,

    /// <summary>409 stock_mismatch: остаток товара на складе меньше остатка туши — сначала ревизия.</summary>
    StockMismatch,

    /// <summary>403: у пользователя нет права (сервер: владелец, админ или can_edit_purchase_documents).</summary>
    Denied,

    /// <summary>404 / carcass_not_found: туши уже нет на сервере.</summary>
    NotFound,

    /// <summary>409 carcass_in_use: тушу уже продавали — удалить нельзя, только закрыть.</summary>
    InUse,

    /// <summary>Ответ не получен (нет связи, таймаут) — исход неизвестен, список надо перечитать.</summary>
    NoAnswer,

    /// <summary>Любая другая ошибка сервера (текст — в <see cref="MeatCarcassOutcome.Message"/>).</summary>
    Failed,
}

/// <summary>Остаток туши по части (из ответа 409 carcass_not_empty).</summary>
public sealed record MeatCarcassLeftPart(string Name, decimal? Kg);

/// <param name="Result">Что случилось.</param>
/// <param name="Message">Текст для человека на языке кассы (для Done — пусто).</param>
/// <param name="LeftKg">Сколько мяса осталось (left_kg), если сервер сказал.</param>
/// <param name="Parts">Остаток по частям (parts[]), если сервер прислал.</param>
/// <param name="OutcomeUnknown">2026-12-22 (аудит 22.12): сервер ответил 5xx — сделал ли он дело, неизвестно (как при обрыве связи); ключ повтора не забывается.</param>
public sealed record MeatCarcassOutcome(MeatCarcassResult Result, string Message, decimal? LeftKg = null, IReadOnlyList<MeatCarcassLeftPart>? Parts = null, bool OutcomeUnknown = false)
{
    public static readonly MeatCarcassOutcome Success = new(MeatCarcassResult.Done, "");

    public bool Ok => Result == MeatCarcassResult.Done;
}

/// <summary>
/// 2026-12-20 (ответ Умара 19.12, «Мясной отдел»): закрытие и удаление туши из окна владельца.
/// Закрыть — <c>POST api/main/carcasses/{id}/close/</c> с телом <c>{write_off_rest: bool}</c> и Idempotency-Key; удалить — <c>DELETE api/main/carcasses/{id}/</c> (в теле причина: так в плане).
/// Закрывать и удалять может владелец, админ или сотрудник с правом can_edit_purchase_documents; остальным сервер отвечает 403 permission_denied.
/// 409 carcass_not_empty (в ответе left_kg и parts[]) — мясо ещё осталось, а write_off_rest:true не передан; 409 stock_mismatch — остатка товара на складе меньше, чем остаток туши: сначала ревизия.
/// Деньги здесь не считаются: списание остатка делает сервер. Ошибки разбирает <see cref="Classify"/> (коды сервера → причина + текст на 5 языках), живых запросов тесты не делают (<see cref="SendOverride"/>).
/// </summary>
public static class MeatCarcassActions
{
    public const string NotEmptyCode = "carcass_not_empty";
    public const string StockMismatchCode = "stock_mismatch";
    public const string InUseCode = "carcass_in_use";

    /// <summary>Только для тестов: вместо запроса к серверу (метод, путь, тело, заголовки).</summary>
    internal static Func<HttpMethod, string, object?, IReadOnlyDictionary<string, string>?, CancellationToken, Task<JsonElement>>? SendOverride { get; set; }

    /// <summary>Есть ли у вошедшего право закрывать и удалять туши: владелец, админ или флаг can_edit_purchase_documents в профиле (та же проверка, что у накладных закупок). Окончательно решает сервер.</summary>
    public static bool CanManage(JsonElement userPayload) => PermissionService.CanEditPurchaseDocuments(userPayload);

    /// <summary>Закрыть тушу. <paramref name="writeOffRest"/> — списать остаток (после вопроса «Осталось N кг»). Исключения сервера не выбрасывает: всё — в <see cref="MeatCarcassOutcome"/>.</summary>
    public static async Task<MeatCarcassOutcome> CloseAsync(string carcassId, bool writeOffRest, CancellationToken ct = default)
    {
        // 2026-12-20 (проверка Codex): при сбое связи исход неизвестен — повтор закрытия той же туши идёт с ТЕМ ЖЕ Idempotency-Key,
        // чтобы сервер не списал остаток второй раз. Ключ забываем, только когда сервер ответил (сделано или отказал).
        // 2026-12-22 (аудит программы владельца 22.12): ключ — на диске (как у создания туши, 7 суток), иначе после перезапуска программы повтор закрытия со списанием
        // ушёл бы с новым ключом и сервер мог списать остаток второй раз. Ответ 5xx — исход тоже неизвестен: ключ не стираем.
        var slot = MeatCounterSettings.CurrentCompany() + "|" + carcassId.Trim() + "|" + (writeOffRest ? "1" : "0");
        var key = PendingCloseKeys.GetOrAdd(slot);
        var outcome = await SendAsync(HttpMethod.Post, Url(carcassId, "close/"), new Dictionary<string, object?> { ["write_off_rest"] = writeOffRest },
            new Dictionary<string, string> { ["Idempotency-Key"] = key }, close: true, ct).ConfigureAwait(false);
        if (outcome.Result != MeatCarcassResult.NoAnswer && !outcome.OutcomeUnknown)
            PendingCloseKeys.Remove(slot);
        if (outcome.Result != MeatCarcassResult.Failed || outcome.OutcomeUnknown)
            MeatCarcassSource.InvalidateDetail(carcassId); // 2026-12-22: цифры туши могли измениться — «По тушам» перечитает детали
        return outcome;
    }

    /// <summary>2026-12-20: ключи незавершённых (без ответа сервера) закрытий: «компания|туша|списать» → Idempotency-Key.
    /// 2026-12-22 (аудит 22.12): хранятся в файле <c>AppPaths.Local\…\pending_carcass_closes.json</c> 7 суток (как сервер помнит Idempotency-Key); каждая операция читает файл заново
    /// (файл общий для кассы и программы владельца). Сбой чтения/записи не мешает закрытию — ключ тогда живёт в памяти, как раньше.</summary>
    internal static class PendingCloseKeys
    {
        private static readonly object Gate = new();
        private static readonly TimeSpan Life = TimeSpan.FromDays(7);
        private static readonly Dictionary<string, (string Key, DateTime AtUtc)> Memory = new(StringComparer.Ordinal);

        /// <summary>Только для тестов: другой файл.</summary>
        internal static string? FileOverride { get; set; }

        /// <summary>Только для тестов: подмена часов (срок 7 суток).</summary>
        internal static Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

        internal static string FilePath => FileOverride ?? Path.Combine(AppPaths.Local, AppMode.DataFolderName, "pending_carcass_closes.json");

        public sealed class Entry
        {
            public string Slot { get; set; } = "";
            public string Key { get; set; } = "";
            public DateTime AtUtc { get; set; }
        }

        private static Dictionary<string, (string Key, DateTime AtUtc)> Load()
        {
            var all = new Dictionary<string, (string Key, DateTime AtUtc)>(Memory, StringComparer.Ordinal);
            try
            {
                var path = FilePath;
                if (File.Exists(path) && AtomicFile.ReadAllText(path) is { } text)
                    foreach (var e in System.Text.Json.JsonSerializer.Deserialize<List<Entry>>(text) ?? [])
                        if (e.Slot.Length > 0 && e.Key.Length > 0)
                            all[e.Slot] = (e.Key, e.AtUtc);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"«Мясной отдел»: ключи закрытия туш не прочитаны: {ex.Message}", "WARNING");
            }
            var now = UtcNow();
            foreach (var old in all.Where(kv => now - kv.Value.AtUtc > Life).Select(kv => kv.Key).ToList())
                all.Remove(old);
            return all;
        }

        private static void Save(Dictionary<string, (string Key, DateTime AtUtc)> all)
        {
            Memory.Clear();
            foreach (var kv in all)
                Memory[kv.Key] = kv.Value;
            try
            {
                var path = FilePath;
                if (all.Count == 0)
                {
                    if (File.Exists(path))
                        File.Delete(path);
                    return;
                }
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                AtomicFile.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(all.Select(kv => new Entry { Slot = kv.Key, Key = kv.Value.Key, AtUtc = kv.Value.AtUtc }).ToList()));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"«Мясной отдел»: ключи закрытия туш не записаны (живут до перезапуска): {ex.Message}", "WARNING");
            }
        }

        public static string GetOrAdd(string slot)
        {
            lock (Gate)
            {
                var all = Load();
                if (all.TryGetValue(slot, out var hit))
                    return hit.Key;
                var key = Guid.NewGuid().ToString();
                all[slot] = (key, UtcNow());
                Save(all);
                return key;
            }
        }

        public static void Remove(string slot)
        {
            lock (Gate)
            {
                var all = Load();
                if (all.Remove(slot))
                    Save(all);
            }
        }

        public static void Clear()
        {
            lock (Gate)
                Save(new Dictionary<string, (string Key, DateTime AtUtc)>(StringComparer.Ordinal));
        }

        /// <summary>Только для тестов: «перезапуск программы» — память забыта, файл остался.</summary>
        internal static void ForgetMemoryForTests()
        {
            lock (Gate)
                Memory.Clear();
        }

        public static int Count
        {
            get
            {
                lock (Gate)
                    return Load().Count;
            }
        }
    }

    /// <summary>Удалить тушу (необратимо). Тушу, с которой уже продавали, сервер не удалит (409 carcass_in_use) — её можно только закрыть.</summary>
    public static async Task<MeatCarcassOutcome> DeleteAsync(string carcassId, CancellationToken ct = default)
    {
        var outcome = await SendAsync(HttpMethod.Delete, Url(carcassId, ""), new Dictionary<string, object?> { ["reason"] = "Удалена в окне владельца «Мясной отдел»" }, null, close: false, ct).ConfigureAwait(false);
        MeatCarcassSource.InvalidateDetail(carcassId); // 2026-12-22: удалённая туша не должна жить в кэше деталей
        return outcome;
    }

    private static string Url(string id, string tail) => ServerCarcasses.Path + Uri.EscapeDataString(id.Trim()) + "/" + tail;

    private static async Task<MeatCarcassOutcome> SendAsync(HttpMethod method, string path, object? body, IReadOnlyDictionary<string, string>? headers, bool close, CancellationToken ct)
    {
        try
        {
            if (SendOverride is { } send)
                await send(method, path, body, headers, ct).ConfigureAwait(false);
            else
            {
                var api = (ServerCarcasses.ApiProvider ?? CompanyModules.ApiProvider ?? ServerAddons.ApiProvider ?? ServerLoyalty.ApiProvider)?.Invoke();
                if (api is null || string.IsNullOrEmpty(api.AccessToken))
                    return new MeatCarcassOutcome(MeatCarcassResult.NoAnswer, NoLinkText());
                await api.RequestAsync(method, path, body, null, ct, TimeSpan.FromSeconds(30), headers).ConfigureAwait(false);
            }
            PosLogger.Log($"«Мясной отдел»: туша {(close ? "закрыта" : "удалена")} ({path}).", "API");
            return MeatCarcassOutcome.Success;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or IOException or TaskCanceledException or OperationCanceledException or JsonException)
        {
            var outcome = Classify(ex, close);
            PosLogger.Log($"«Мясной отдел»: туша не {(close ? "закрыта" : "удалена")} — {outcome.Result} ({(ex is ApiException a ? "HTTP " + a.StatusCode : ex.GetType().Name)}).", "WARNING");
            return outcome;
        }
    }

    /// <summary>Ответ сервера или сбой связи → что случилось и что сказать человеку. 403 — «нет права»; 409 carcass_not_empty (left_kg, parts[]), stock_mismatch, carcass_in_use; 404 / carcass_not_found; нет ответа — исход неизвестен.</summary>
    public static MeatCarcassOutcome Classify(Exception ex, bool close = true)
    {
        if (ex is not ApiException api)
            return new MeatCarcassOutcome(MeatCarcassResult.NoAnswer, NoAnswerText());

        var code = ServerErrorCodes.Code(api);
        if (api.StatusCode == 403)
            return code == ServerCarcasses.DisabledCode
                ? new MeatCarcassOutcome(MeatCarcassResult.Denied, ApiErrorParser.ModuleOffText(ModuleIds.Carcasses))
                : new MeatCarcassOutcome(MeatCarcassResult.Denied, DeniedText(close));
        if (code == NotEmptyCode)
        {
            decimal? left = null;
            IReadOnlyList<MeatCarcassLeftPart> parts = Array.Empty<MeatCarcassLeftPart>();
            if (api.Payload is { } payload)
            {
                left = ServerErrorCodes.Number(payload, "left_kg") ?? ServerErrorCodes.Number(payload, "left");
                parts = ParseParts(payload);
            }
            return new MeatCarcassOutcome(MeatCarcassResult.NotEmpty, NotEmptyText(left, parts), left, parts);
        }
        if (code == StockMismatchCode)
            return new MeatCarcassOutcome(MeatCarcassResult.StockMismatch, StockMismatchText());
        if (code == InUseCode)
            return new MeatCarcassOutcome(MeatCarcassResult.InUse, InUseText());
        if (api.StatusCode == 404 || code == ServerCarcasses.NotFoundCode)
            return new MeatCarcassOutcome(MeatCarcassResult.NotFound, NotFoundText());
        // 2026-12-22 (аудит 22.12): 5xx — сервер мог сделать дело и упасть на ответе: исход неизвестен, ключ повтора сохраняется
        return new MeatCarcassOutcome(MeatCarcassResult.Failed, string.IsNullOrWhiteSpace(api.Message) ? NoAnswerText() : api.Message, OutcomeUnknown: api.StatusCode >= 500);
    }

    /// <summary>parts[] из ответа 409: название (name / title / product_name / product.name) и вес (left_kg / left / kg / qty / weight / remaining); лишнее и неизвестное пропускается.</summary>
    public static IReadOnlyList<MeatCarcassLeftPart> ParseParts(JsonElement payload)
    {
        var list = new List<MeatCarcassLeftPart>();
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("parts", out var array) || array.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var p in array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
        {
            string? name = StrOf(p, "name", "title", "product_name");
            if (name is null && p.TryGetProperty("product", out var product))
                name = product.ValueKind == JsonValueKind.Object ? StrOf(product, "name", "title") : StrOf(p, "product");
            decimal? kg = null;
            foreach (var key in new[] { "left_kg", "left", "remaining", "kg", "qty", "weight", "quantity" })
                if (ServerErrorCodes.Number(p, key) is { } n)
                {
                    kg = n;
                    break;
                }
            list.Add(new MeatCarcassLeftPart(name ?? "?", kg));
        }
        return list;
    }

    private static string? StrOf(JsonElement o, params string[] names)
    {
        foreach (var n in names)
            if (o.TryGetProperty(n, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number)
            {
                var text = v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText();
                if (!string.IsNullOrWhiteSpace(text))
                    return text.Trim();
            }
        return null;
    }

    // ------------------------------------------------------------------ тексты (5 языков)

    private static string Kg(decimal v) => MoneyText.Qty(v) + " " + Tr.T("кг", "кг", "kg", "kg", "kg");

    public static string DeniedText(bool close) => close
        ? Tr.T("Нет права закрывать туши. Это может владелец, администратор или сотрудник с правом «Редактор документов закупок».",
            "Союштарды жабууга укук жок. Муну ээси, администратор же «Сатып алуу документтеринин редактору» укугу бар кызматкер жасай алат.",
            "No right to close carcasses. The owner, an administrator or an employee with the “Purchase documents editor” right can do it.",
            "Karkasları kapatma yetkisi yok. Bunu sahip, yönetici veya «Alım belgeleri düzenleyicisi» yetkisi olan çalışan yapabilir.",
            "Tushalarni yopish huquqi yo'q. Buni egasi, administrator yoki «Xarid hujjatlari muharriri» huquqi bor xodim qila oladi.")
        : Tr.T("Нет права удалять туши. Это может владелец, администратор или сотрудник с правом «Редактор документов закупок».",
            "Союштарды өчүрүүгө укук жок. Муну ээси, администратор же «Сатып алуу документтеринин редактору» укугу бар кызматкер жасай алат.",
            "No right to delete carcasses. The owner, an administrator or an employee with the “Purchase documents editor” right can do it.",
            "Karkasları silme yetkisi yok. Bunu sahip, yönetici veya «Alım belgeleri düzenleyicisi» yetkisi olan çalışan yapabilir.",
            "Tushalarni o'chirish huquqi yo'q. Buni egasi, administrator yoki «Xarid hujjatlari muharriri» huquqi bor xodim qila oladi.");

    /// <summary>«Осталось N кг: части…» — вопрос перед списанием остатка. Сервер частей не прислал — только общий вес; веса не прислал — просто «осталось мясо».</summary>
    public static string NotEmptyText(decimal? leftKg, IReadOnlyList<MeatCarcassLeftPart> parts)
    {
        var head = leftKg is { } l
            ? Tr.T($"Осталось {Kg(l)}", $"Калды {Kg(l)}", $"{Kg(l)} left", $"Kalan {Kg(l)}", $"Qoldi {Kg(l)}")
            : Tr.T("Мясо ещё осталось", "Эт дагы калды", "There is still meat left", "Hâlâ et kaldı", "Go'sht hali qoldi");
        var list = string.Join(", ", parts.Select(p => p.Kg is { } k ? $"{p.Name} — {Kg(k)}" : p.Name));
        var tail = Tr.T("Списать остаток и закрыть тушу? Списанное мясо вернуть нельзя.",
            "Калганын чегерип, союшту жабасызбы? Чегерилген этти кайтарууга болбойт.",
            "Write off the rest and close the carcass? Written-off meat cannot be restored.",
            "Kalanı silip karkası kapatalım mı? Silinen et geri alınamaz.",
            "Qoldiqni hisobdan chiqarib, tushani yopamizmi? Hisobdan chiqarilgan go'shtni qaytarib bo'lmaydi.");
        return head + (list.Length > 0 ? ": " + list + "." : ".") + "\n\n" + tail;
    }

    public static string StockMismatchText() => Tr.T("Остаток на складе меньше, чем в туше — сначала проведите ревизию.",
        "Кампадагы калдык союштагыдан аз — адегенде ревизия жүргүзүңүз.",
        "The stock in the warehouse is smaller than in the carcass — run a stock count first.",
        "Depodaki stok karkastakinden az — önce sayım yapın.",
        "Ombordagi qoldiq tushadagidan kam — avval taftish (reviziya) o'tkazing.");

    public static string InUseText() => Tr.T("С этой туши уже продавали — удалить её нельзя, её можно только закрыть.",
        "Бул союштан сатуу болгон — аны өчүрүүгө болбойт, жабууга гана болот.",
        "This carcass has already been sold from — it cannot be deleted, only closed.",
        "Bu karkastan satış yapılmış — silinemez, yalnızca kapatılabilir.",
        "Bu tushadan sotuv bo'lgan — uni o'chirib bo'lmaydi, faqat yopish mumkin.");

    public static string NotFoundText() => Tr.T("Такой туши на сервере уже нет — список обновлён.",
        "Серверде мындай союш жок — тизме жаңыртылды.",
        "There is no such carcass on the server any more — the list was refreshed.",
        "Sunucuda böyle bir karkas artık yok — liste yenilendi.",
        "Serverda bunday tusha endi yo'q — ro'yxat yangilandi.");

    public static string NoAnswerText() => Tr.T("Ответ сервера не получен. Проверьте связь и список туш: действие могло не выполниться.",
        "Сервердин жообу алынган жок. Байланышты жана союштардын тизмесин текшериңиз: аракет аткарылбай калышы мүмкүн.",
        "No reply from the server. Check the connection and the carcass list: the action may not have been done.",
        "Sunucudan yanıt alınamadı. Bağlantıyı ve karkas listesini kontrol edin: işlem yapılmamış olabilir.",
        "Serverdan javob olinmadi. Aloqa va tushalar ro'yxatini tekshiring: amal bajarilmagan bo'lishi mumkin.");

    public static string NoLinkText() => Tr.T("Нужна связь с сервером.", "Серверге байланыш керек.", "A connection to the server is needed.", "Sunucuyla bağlantı gerekli.", "Server bilan aloqa kerak.");
}
