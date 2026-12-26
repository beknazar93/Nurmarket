using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>Чем кончилось создание туши на сервере.</summary>
public enum MeatCarcassCreateResult
{
    /// <summary>Сервер создал тушу (номер — в <see cref="MeatCarcassCreateOutcome.Number"/>).</summary>
    Created,

    /// <summary>400 parts_exceed_weight: сумма весов частей больше веса туши.</summary>
    PartsExceedWeight,

    /// <summary>403 permission_denied: у пользователя нет права (владелец, админ или can_edit_purchase_documents).</summary>
    Denied,

    /// <summary>403 carcasses_disabled: модуль «Учёт мяса по тушам» не подключён.</summary>
    Disabled,

    /// <summary>Ответ не получен (обрыв, таймаут, 5xx) — туша могла создаться: повтор только с тем же Idempotency-Key.</summary>
    NoAnswer,

    /// <summary>Любой другой отказ сервера по существу (400/422, деловой 409; его текст — в <see cref="MeatCarcassCreateOutcome.Message"/>).</summary>
    Failed,

    /// <summary>2026-12-21: запрос не принят без делового отказа — нет входа/токена/связи (401, 403 без кода, нет api), прочий 4xx. Туша могла не создаться, но и отказом по существу это не считается:
    /// ключ попытки остаётся (<see cref="MeatCarcassCreate.Settle"/> его не стирает), иначе после повторного входа уйдёт новый ключ и выйдет вторая туша.</summary>
    NotAccepted,
}

/// <param name="Result">Что случилось.</param>
/// <param name="Message">Текст для человека на языке кассы (для Created — пусто).</param>
/// <param name="Number">Номер туши из ответа сервера («№ 12»); пусто — сервер его не прислал.</param>
/// <param name="CarcassId">id созданной туши из ответа (может быть пустым).</param>
/// <param name="SumWarning">2026-12-22 (ревью В-1): туша создана, но сумма закупки в ответе сервера не сошлась с введённой (или её нет при вводе по сумме) — текст для владельца; пусто — всё сошлось.</param>
public sealed record MeatCarcassCreateOutcome(MeatCarcassCreateResult Result, string Message, string Number = "", string CarcassId = "", string SumWarning = "")
{
    public bool Ok => Result == MeatCarcassCreateResult.Created;
}

/// <summary>Часть туши (товар каталога). <see cref="Qty"/> — вес части, кг; null — без количества (всё списывается с веса туши, решение владельца 20.12).</summary>
public sealed record MeatCarcassCreatePart(string ProductId, decimal? Qty = null);

/// <summary>Что отправить. <see cref="PaymentType"/>: cash | transfer | debt | prepayment. <see cref="PaidAmount"/> шлётся только при prepayment;
/// <see cref="FirstDueDate"/> — при debt и prepayment; <see cref="CashboxId"/> / <see cref="ShiftId"/> — когда деньги уходят сейчас (не debt).</summary>
public sealed record MeatCarcassCreateRequest(
    string SupplierId,
    string Title,
    decimal WeightKg,
    decimal PricePerKg,
    DateTime Date,
    IReadOnlyList<MeatCarcassCreatePart> Parts,
    string PaymentType,
    decimal PaidAmount = 0m,
    DateTime? FirstDueDate = null,
    string? CashboxId = null,
    string? ShiftId = null,
    string Comment = "",
    string SupplierName = "", // 2026-12-20: только для предупреждения «прошлая туша могла создаться»; на сервер и в подпись не идёт
    decimal? Total = null, // 2026-12-22 (владелец: «оба способа»): вписана сумма закупки — на сервер уходит total вместо price_per_kg (PricePerKg тогда только для показа, 4 знака)
    string? Mode = null, // 2026-12-23 (выкатка сервера 24.12): "shared" — туша «общий вес» (только когда у компании включено carcasses_shared); null — поле не шлётся, как раньше
    string? Kind = null) // 2026-12-23 (выкатка сервера 24.12): вид туши отдельным полем kind (вместе с mode=shared); null — вид только в title, как раньше
{
    /// <summary>2026-12-22: сумма закупки — вписанная (<see cref="Total"/>) или вес × цена за кг.</summary>
    public decimal PurchaseSum() => Total ?? CarcassCalc.PurchaseTotal(WeightKg, PricePerKg);
}

/// <summary>
/// 2026-12-20 (кусок B плана «Мясо по тушам», ответ Умара 17.12): создание туши — <c>POST api/main/carcasses/</c> с <c>Idempotency-Key</c>. Сервер сам проводит приход и расход/долг по <c>payment_type</c>,
/// поэтому касса отдельный приход НЕ проводит (иначе 409 receipt_is_carcass и двойное списание). Поля «вид животного» у сервера нет — вид кладётся в <c>title</c> («Бык — Чуйская»).
/// У частей количества нет (решение владельца): часть уходит как <c>{product}</c> без <c>qty</c>. Деньги и вес шлются строками с точкой («450.000», «520.00») — без потери точности.
/// PATCH у сервера нет: поправить созданную тушу нельзя. Права: владелец, админ или can_edit_purchase_documents (<see cref="CanManage"/>); окончательно решает сервер.
/// Ошибки разбирает <see cref="Classify"/> (parts_exceed_weight, permission_denied, carcasses_disabled → текст на 5 языков); живых запросов тесты не делают (<see cref="SendOverride"/>).
/// </summary>
public static class MeatCarcassCreate
{
    public const string PartsExceedWeightCode = "parts_exceed_weight";
    public const string PermissionDeniedCode = "permission_denied";
    /// <summary>2026-12-23 (выкатка сервера 24.12): 409 product_has_stock — у товара туши «общий вес» есть свой остаток (должен быть 0).</summary>
    public const string ProductHasStockCode = "product_has_stock";
    public const string IdempotencyHeader = "Idempotency-Key";

    /// <summary>Только для тестов: вместо запроса к серверу (метод, путь, тело, заголовки).</summary>
    internal static Func<HttpMethod, string, object?, IReadOnlyDictionary<string, string>?, CancellationToken, Task<JsonElement>>? SendOverride { get; set; }

    /// <summary>Может ли вошедший создавать туши: владелец, админ или флаг can_edit_purchase_documents (та же проверка, что у закрытия и накладных закупок).</summary>
    public static bool CanManage(JsonElement userPayload) => PermissionService.CanEditPurchaseDocuments(userPayload);

    /// <summary>Подпись намерения: то же содержимое — тот же ключ при повторе; другое — новая попытка.
    /// 2026-12-20: части отсортированы по товару (порядок выбора не важен), <c>shift</c> в подпись не входит (смена могла смениться, туша та же).</summary>
    public static string Signature(MeatCarcassCreateRequest r)
    {
        var body = Body(r with { Parts = r.Parts.OrderBy(p => p.ProductId.Trim(), StringComparer.Ordinal).ToList() });
        body.Remove("shift");
        return System.Text.Json.JsonSerializer.Serialize(body);
    }

    /// <summary>Тело запроса. Часть без количества — только <c>product</c>; пустые необязательные поля не шлются.</summary>
    public static Dictionary<string, object?> Body(MeatCarcassCreateRequest r)
    {
        static string Kg(decimal v) => v.ToString("0.000", CultureInfo.InvariantCulture);
        static string Money(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);
        var parts = new List<object>();
        foreach (var p in r.Parts)
        {
            var part = new Dictionary<string, object?> { ["product"] = p.ProductId.Trim() };
            if (p.Qty is { } qty && qty > 0)
                part["qty"] = Kg(qty);
            parts.Add(part);
        }
        var body = new Dictionary<string, object?>
        {
            ["supplier"] = r.SupplierId.Trim(),
            ["weight"] = Kg(r.WeightKg),
        };
        // 2026-12-22 (владелец: «оба способа»; форма API Умара 17.12: price_per_kg | total): вписана сумма — шлём total (долг/расход ровно на неё, цену за кг сервер делит сам), иначе price_per_kg.
        // Порядок ключей прежний (подпись = JSON тела): у старых попыток без ответа ключ Idempotency-Key тот же.
        if (r.Total is { } total)
            body["total"] = Money(total);
        else
            body["price_per_kg"] = r.PricePerKg.ToString("0.00##", CultureInfo.InvariantCulture); // 2026-12-22 (аудит, ответ Умара: цена до 4 знаков): 3–4 знака уходят как есть; до 2 знаков — прежний вид «400.00» (подпись тела и ключ старых попыток не меняются)
        body["parts"] = parts;
        body["payment_type"] = r.PaymentType;
        body["date"] = r.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(r.Title))
            body["title"] = r.Title.Trim();
        if (!string.IsNullOrWhiteSpace(r.Comment))
            body["comment"] = r.Comment.Trim();
        if (r.PaymentType == "prepayment")
            body["paid_amount"] = Money(r.PaidAmount);
        if (r.PaymentType is "debt" or "prepayment" && r.FirstDueDate is { } due)
            body["first_due_date"] = due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        // 2026-12-23 (выкатка сервера 24.12, туши «общий вес»): mode/kind — только когда заданы (иначе тело и подпись старых попыток прежние, ключ тот же)
        if (string.Equals(r.Mode, ServerCarcasses.SharedMode, StringComparison.Ordinal))
            body["mode"] = ServerCarcasses.SharedMode;
        if (!string.IsNullOrWhiteSpace(r.Mode) && !string.IsNullOrWhiteSpace(r.Kind))
            body["kind"] = r.Kind.Trim();
        if (r.PaymentType != "debt")
        {
            if (!string.IsNullOrWhiteSpace(r.CashboxId))
                body["cashbox_id"] = r.CashboxId.Trim();
            // 2026-12-20: смена без кассы не уходит (ящик смены без cashbox_id недоступен): shift шлётся только вместе с cashbox_id
            if (!string.IsNullOrWhiteSpace(r.ShiftId) && !string.IsNullOrWhiteSpace(r.CashboxId))
                body["shift"] = r.ShiftId.Trim();
        }
        return body;
    }

    // 2026-12-20 (проверка): ключ попытки хранится ВНЕ окна. Раньше после «нет ответа» окно можно было закрыть и открыть снова — уходил новый ключ, и сервер создавал вторую тушу
    // (двойной приход и расход). Теперь ключ без ответа запоминается по подписи запроса: то же содержимое — тот же ключ, пока сервер не ответит по существу.
    // 2026-12-21 (аудит): ещё и на диске (AppPaths.Local, как очереди касс), иначе после перезапуска кассы вторая туша. Запись снимается после ответа сервера и через 7 суток
    // (2026-12-21, ревью денег В-3: было 6 часов — утром касса забывала вечерний ключ, а сервер помнит Idempotency-Key 7 суток; повтор после 6 ч создавал вторую тушу),
    // при смене компании и выходе — очищается. Файл общий для кассы и программы владельца, поэтому каждая операция читает файл заново.
    private static readonly object PendingGate = new();
    private static readonly TimeSpan PendingLife = TimeSpan.FromDays(7); // 2026-12-21 (ревью денег В-3): как Idempotency-Key на сервере
    private static readonly System.Text.Json.JsonSerializerOptions PendingJson = new() { WriteIndented = true };

    /// <summary>Только для тестов: подмена часов (проверка срока 7 суток).</summary>
    internal static Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>Только для тестов: другой файл вместо <c>AppPaths.Local\NurMarketKassa\pending_carcass_creates.json</c>.</summary>
    internal static string? PendingFileOverride { get; set; }

    /// <summary>Только для тестов: текущая компания (по умолчанию — загруженная компания входа).</summary>
    internal static Func<string?> CompanyIdProbe { get; set; } = () => CompanyInfoService.LastCompany?.Id;

    internal static string PendingFile => PendingFileOverride ?? Path.Combine(AppPaths.Local, AppMode.DataFolderName, "pending_carcass_creates.json");

    public sealed class PendingEntry
    {
        public string Signature { get; set; } = "";
        public string Key { get; set; } = "";
        public DateTime AtUtc { get; set; }
        public string? CompanyId { get; set; }
        public MeatCarcassCreateRequest? Request { get; set; }
        /// <summary>2026-12-21 (приёмка 1.18.15, Н-1): с этим ключом уже была попытка БЕЗ ОТВЕТА (обрыв, таймаут, 5xx) — туша могла создаться. Пока это так, отказ «нет права» / «модуль выключен» на повторе ключ не снимает.</summary>
        public bool MaybeCreated { get; set; }
    }

    private static List<PendingEntry> LoadPending()
    {
        try
        {
            var path = PendingFile;
            if (!File.Exists(path) || AtomicFile.ReadAllText(path) is not { } text)
                return new List<PendingEntry>();
            var all = System.Text.Json.JsonSerializer.Deserialize<List<PendingEntry>>(text, PendingJson) ?? new List<PendingEntry>();
            var now = UtcNow();
            all.RemoveAll(e => e.Request is null || e.Key.Length == 0 || now - e.AtUtc > PendingLife); // старше 7 суток и битые — не храним
            return all;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Попытки создания туши без ответа не прочитаны: {ex.Message}", "WARNING");
            return new List<PendingEntry>();
        }
    }

    /// <summary>2026-12-21: true — записано (или удалено); false — не вышло (ошибка в журнале). Для <see cref="BeginAttempt"/> это запрет отправки.</summary>
    private static bool SavePending(List<PendingEntry> all)
    {
        try
        {
            var path = PendingFile;
            if (all.Count == 0)
            {
                if (File.Exists(path))
                    File.Delete(path);
                return true;
            }
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            AtomicFile.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(all, PendingJson));
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Попытки создания туши без ответа не записаны: {ex.Message}", "WARNING");
            return false;
        }
    }

    /// <summary>Только для тестов: имитация сбоя записи на диск (попытка не должна уйти на сервер).</summary>
    internal static bool FailSaveForTests { get; set; }

    // 2026-12-20: другая компания или выход — попытки прежней компании не должны попасть в чужую (подставились бы чужой поставщик и ключ).
    // 2026-12-21: событие смены приходит и при первой загрузке компании после запуска — тогда убираем только записи ДРУГОЙ компании, свои (после перезапуска) остаются.
    static MeatCarcassCreate()
    {
        CompanyInfoService.CompanyChanged += companyId =>
        {
            // 2026-12-21 (проверка 2): компания пришла пустой — ничего не делаем (иначе стёрли бы все попытки, включая свои)
            if (string.IsNullOrWhiteSpace(companyId))
                return;
            lock (PendingGate)
            {
                var all = LoadPending();
                // 2026-12-21 (проверка): запись без компании (касса стартовала при медленном сервере и компания ещё не пришла) не стирается, а получает текущую компанию
                var adopted = 0;
                foreach (var e in all.Where(e => string.IsNullOrEmpty(e.CompanyId)))
                {
                    e.CompanyId = companyId;
                    adopted++;
                }
                if (all.RemoveAll(e => !string.Equals(e.CompanyId, companyId, StringComparison.Ordinal)) > 0 || adopted > 0)
                    SavePending(all);
            }
        };
    }

    /// <summary>Забыть все попытки без ответа. 2026-12-21: выход кассира это больше НЕ вызывает (иначе другой кассир завёл бы ту же тушу с новым ключом); чужую компанию чистит CompanyChanged.</summary>
    public static void ClearPending()
    {
        lock (PendingGate)
            SavePending(new List<PendingEntry>());
    }

    /// <summary>2026-12-21 (проверка 2): попытка этой компании (запись без компании — тоже текущая; текущая компания неизвестна — тоже). Запись чужой компании ключ не отдаёт.</summary>
    private static bool IsCurrentCompany(PendingEntry e)
    {
        var current = CompanyIdProbe();
        return string.IsNullOrEmpty(e.CompanyId) || string.IsNullOrEmpty(current) || string.Equals(e.CompanyId, current, StringComparison.Ordinal);
    }

    /// <summary>Самая свежая попытка без ответа (туша могла создаться): запрос и его ключ; null — таких нет. Окно «Новая туша» показывает по ней предупреждение и «Повторить ту же».</summary>
    public static (MeatCarcassCreateRequest Request, string Key)? LastUnanswered()
    {
        lock (PendingGate)
        {
            var last = LoadPending().Where(IsCurrentCompany).OrderByDescending(v => v.AtUtc).FirstOrDefault();
            return last is null ? null : (last.Request!, last.Key);
        }
    }

    /// <summary>Ключ для этого запроса: прежний, если такая же попытка осталась без ответа; иначе новый.</summary>
    public static string AttemptKey(MeatCarcassCreateRequest request)
    {
        var signature = Signature(request);
        lock (PendingGate)
            return LoadPending().FirstOrDefault(e => e.Signature == signature && IsCurrentCompany(e))?.Key ?? Guid.NewGuid().ToString();
    }

    /// <summary>2026-12-21 (аудит, деньги): ключ попытки записывается на диск ДО отправки запроса. Прежний ключ (попытка без ответа с тем же содержимым) берётся из файла, иначе новый.
    /// Если кассу закрыли или убили посреди 40-секундного запроса, после запуска «Повторить ту же» уйдёт с тем же ключом — вторая туша и второй долг не создадутся.
    /// Запись снимает <see cref="Settle"/> (ответ или отказ сервера); «нет ответа» оставляет её для повтора.</summary>
    public static string? BeginAttempt(MeatCarcassCreateRequest request)
    {
        var signature = Signature(request);
        lock (PendingGate)
        {
            var all = LoadPending();
            var prior = all.FirstOrDefault(e => e.Signature == signature && IsCurrentCompany(e));
            var key = prior?.Key ?? Guid.NewGuid().ToString();
            all.RemoveAll(e => e.Signature == signature && IsCurrentCompany(e));
            // 2026-12-21 (ревью денег Н-7): на диск — «могла создаться» уже ДО отправки (кассу могут убить посреди запроса — после запуска отказ «нет права» ключ не снимет).
            // Прежнее значение помнит этот процесс: первый же отказ по существу в том же процессе, как и раньше, снимает ключ (Settle).
            // 2026-12-22 (аудит №2, Б-5): срок записи — от ПЕРВОЙ отправки этим ключом (сервер помнит ключ 7 суток от неё), повтор срок не продлевает:
            // иначе через 9 суток касса слала бы ключ, который сервер уже забыл, — вторая туша и второй приход.
            all.Add(new PendingEntry { Signature = signature, Key = key, AtUtc = prior?.AtUtc ?? UtcNow(), CompanyId = CompanyIdProbe(), Request = request, MaybeCreated = true });
            // 2026-12-21 (проверка): не записалось на диск — null, запрос НЕ отправляется (без записи после обрыва ключ потеряется и будет вторая туша)
            if (FailSaveForTests || !SavePending(all))
                return null;
            InFlightPriorMaybeCreated[key] = prior?.MaybeCreated ?? false;
            return key;
        }
    }

    /// <summary>Попытка без ответа с таким содержимым уже была (туша могла создаться) — окно предупреждает.</summary>
    public static bool HasUnanswered(MeatCarcassCreateRequest request)
    {
        var signature = Signature(request);
        lock (PendingGate)
            return LoadPending().Any(e => e.Signature == signature && IsCurrentCompany(e));
    }

    /// <summary>Итог попытки: без ответа — ключ запоминается (и на диске) для повтора; создано или отказ по существу — забывается.</summary>
    public static void Settle(MeatCarcassCreateRequest request, string key, MeatCarcassCreateOutcome outcome)
    {
        var signature = Signature(request);
        lock (PendingGate)
        {
            var all = LoadPending();
            // 2026-12-21 (ревью денег Н-7): попытку начал этот процесс — берётся значение до отправки; иначе — с диска (запись «в полёте» после перезапуска = могла создаться).
            var maybeCreated = InFlightPriorMaybeCreated.TryGetValue(key, out var priorMaybe)
                ? priorMaybe
                : all.FirstOrDefault(e => e.Signature == signature && IsCurrentCompany(e))?.MaybeCreated ?? false;
            InFlightPriorMaybeCreated.Remove(key);
            var firstSentAt = all.FirstOrDefault(e => e.Signature == signature && IsCurrentCompany(e))?.AtUtc ?? UtcNow(); // 2026-12-22 (аудит №2, Б-5): срок от первой отправки
            all.RemoveAll(e => e.Signature == signature && IsCurrentCompany(e));
            // 2026-12-21 (проверка 2): запись снимается только после Created и отказа по существу; нет ответа, нет входа/токена/связи (NotAccepted) — ключ остаётся
            // 2026-12-21 (приёмка 1.18.15, Н-1): если до этого была попытка БЕЗ ОТВЕТА (туша могла создаться), то «нет права» / «модуль выключен» на повторе от другого человека про ту попытку ничего не доказывает —
            // ключ остаётся (иначе следующая попытка с новым ключом создала бы вторую тушу). Без прежней попытки без ответа (первая отправка, либо до этого только «не принято») отказ окончательный — ключ снимается.
            // 2026-12-22 (аудит №2, Б-6): то же для ЛЮБОГО делового отказа (400/409/422, «части тяжелее туши») на повторе после попытки без ответа — первая попытка могла создать тушу,
            // а отказ на повтор про неё ничего не доказывает; с новым ключом следующая попытка создала бы вторую тушу. Ключ живёт до ответа «создано» или конца срока (7 суток от первой отправки).
            if (outcome.Result is MeatCarcassCreateResult.NoAnswer or MeatCarcassCreateResult.NotAccepted
                || (outcome.Result != MeatCarcassCreateResult.Created && maybeCreated))
                all.Add(new PendingEntry { Signature = signature, Key = key, AtUtc = firstSentAt, CompanyId = CompanyIdProbe(), Request = request, MaybeCreated = maybeCreated || outcome.Result == MeatCarcassCreateResult.NoAnswer });
            SavePending(all);
        }
    }

    /// <summary>2026-12-21 (ревью денег Н-7): ключ попытки, начатой этим процессом, → «могла создаться» ДО этой отправки. Только под <see cref="PendingGate"/>.</summary>
    private static readonly Dictionary<string, bool> InFlightPriorMaybeCreated = new(StringComparer.Ordinal);

    /// <summary>Только для тестов: «перезапуск» — процесс забыл начатые попытки, на диске они остались.</summary>
    internal static void ResetInFlightForTests()
    {
        lock (PendingGate)
            InFlightPriorMaybeCreated.Clear();
    }

    internal static void ResetPendingForTests()
    {
        lock (PendingGate)
            InFlightPriorMaybeCreated.Clear();
        UtcNow = () => DateTime.UtcNow;
        CompanyIdProbe = () => CompanyInfoService.LastCompany?.Id;
        FailSaveForTests = false;
        ClearPending();
    }

    /// <summary>Исход неизвестен: обрыв, таймаут, 5xx, 408/429. Деловой 409 с понятным кодом (не «запрос с этим ключом ещё выполняется») — отказ по существу, иначе окно блокировалось бы навсегда.</summary>
    public static bool IsUnknownOutcome(Exception ex)
    {
        if (!PendingIdempotencyKey.IsOutcomeUnknown(ex))
            return false;
        if (ex is ApiException { StatusCode: 409 } api && ServerErrorCodes.Code(api) is { Length: > 0 } code && !string.Equals(code, CheckoutIdempotency.InProgressCode, StringComparison.Ordinal))
            return false;
        return true;
    }

    /// <summary>Создать тушу. <paramref name="idempotencyKey"/> — один на попытку (<see cref="AttemptKey"/>); итог надо передать в <see cref="Settle"/>. Исключения сервера не выбрасывает: всё — в <see cref="MeatCarcassCreateOutcome"/>.</summary>
    public static async Task<MeatCarcassCreateOutcome> CreateAsync(MeatCarcassCreateRequest request, string idempotencyKey, CancellationToken ct = default)
    {
        var headers = new Dictionary<string, string> { [IdempotencyHeader] = idempotencyKey };
        try
        {
            JsonElement answer;
            if (SendOverride is { } send)
                answer = await send(HttpMethod.Post, ServerCarcasses.Path, Body(request), headers, ct).ConfigureAwait(false);
            else
            {
                var api = (ServerCarcasses.ApiProvider ?? CompanyModules.ApiProvider ?? ServerAddons.ApiProvider ?? ServerLoyalty.ApiProvider)?.Invoke();
                if (api is null || string.IsNullOrEmpty(api.AccessToken))
                    return new MeatCarcassCreateOutcome(MeatCarcassCreateResult.NotAccepted, MeatCarcassActions.NoLinkText()); // 2026-12-21: ключ попытки остаётся
                answer = await api.RequestAsync(HttpMethod.Post, ServerCarcasses.Path, Body(request), null, ct, TimeSpan.FromSeconds(40), headers).ConfigureAwait(false);
            }
            // Новая туша должна сразу появиться в списке выбора при продаже.
            ServerCarcasses.Invalidate();
            MeatCarcassSource.InvalidateList(); // 2026-12-23 (аудит владельца №8): и список туш «Мясного отдела»
            RefreshPartsLater(request);
            var number = Str(answer, "number", "batch_number", "label", "code");
            var id = Str(answer, "id", "uuid", "carcass_id");
            PosLogger.Log($"Туша создана на сервере: № {(number.Length > 0 ? number : "?")}.", "API");
            // 2026-12-22 (ревью В-1): PATCH у сервера нет — сразу сверяем сумму закупки из ответа с введённой; расхождение не ошибка (туша уже создана), а предупреждение владельцу
            var sumWarning = SumCheckWarning(request, answer);
            if (sumWarning.Length > 0)
                PosLogger.Log($"Туша № {(number.Length > 0 ? number : "?")}: сумма закупки в ответе сервера не сошлась с введённой ({request.PurchaseSum():0.00}).", "WARNING");
            return new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Created, "", number, id, sumWarning);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or IOException or TaskCanceledException or OperationCanceledException or JsonException)
        {
            var outcome = Classify(ex);
            if (outcome.Result == MeatCarcassCreateResult.NoAnswer)
                ServerCarcasses.Invalidate(); // туша могла создаться — список перечитается, и она появится
            // 2026-12-26 (живая проверка: в журнале было только «Failed (HTTP 400)»): код отказа и поля, которые отклонил сервер, — в журнал (без тела запроса, токенов и персональных данных).
            PosLogger.Log($"Туша не создана — {outcome.Result} ({(ex is ApiException a ? "HTTP " + a.StatusCode : ex.GetType().Name)}){RejectLogTail(ex)}.", "WARNING");
            return outcome;
        }
    }

    /// <summary>Ответ сервера или сбой связи → что случилось и что сказать человеку. Исход неизвестен (обрыв, 5xx, таймаут) — NoAnswer; иначе отказ по существу с текстом.</summary>
    public static MeatCarcassCreateOutcome Classify(Exception ex)
    {
        if (IsUnknownOutcome(ex))
            return new MeatCarcassCreateOutcome(MeatCarcassCreateResult.NoAnswer, NoAnswerText());
        var api = (ApiException)ex;
        var code = ServerErrorCodes.Code(api);
        if (code == PartsExceedWeightCode)
            return new MeatCarcassCreateOutcome(MeatCarcassCreateResult.PartsExceedWeight, PartsExceedWeightText());
        // 2026-12-23 (выкатка сервера 24.12): 409 product_has_stock — понятный текст вместо сырого ответа сервера (туша не создана, отказ по существу)
        if (code == ProductHasStockCode || (api.StatusCode == 409 && (api.Payload?.GetRawText() ?? api.Message ?? "").Contains(ProductHasStockCode, StringComparison.OrdinalIgnoreCase)))
            return new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Failed, ProductHasStockText());
        if (api.StatusCode == 403)
        {
            if (code == ServerCarcasses.DisabledCode)
                return new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Disabled, ModuleOffText());
            // 2026-12-21: «Нет права» — только с явным кодом сервера; 403 без кода (шлюз, истёкший вход) отказом по существу не считаем — ключ остаётся
            return code == PermissionDeniedCode
                ? new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Denied, DeniedText())
                : new MeatCarcassCreateOutcome(MeatCarcassCreateResult.NotAccepted, DeniedText());
        }
        if (api.StatusCode == 401)
            return new MeatCarcassCreateOutcome(MeatCarcassCreateResult.NotAccepted, SessionText());
        var text = string.IsNullOrWhiteSpace(api.Message) ? FailedText() : api.Message;
        // 2026-12-26 (живая проверка: HTTP 400 и только «Проверьте данные туши.»): поля, отклонённые сервером (fields / errors / поля тела) — по-человечески, с названием поля формы.
        //   Заменяем, только когда текст сервера — общая фраза (рядом есть detail) или сырой список «поле: …» из ApiErrorParser; свой понятный текст сервера оставляем как есть.
        if (api.Payload is { ValueKind: JsonValueKind.Object } payload && FieldErrorsText(payload) is { Length: > 0 } fieldsText
            && (payload.TryGetProperty("detail", out var summary) && summary.ValueKind == JsonValueKind.String || string.IsNullOrWhiteSpace(api.Message)
                || FieldErrors(payload).Any(e => e.Field.Length > 0 && api.Message.StartsWith(e.Field.Split('.')[0] + ":", StringComparison.Ordinal))))
            text = fieldsText;
        // 2026-12-21: отказ по существу — только 400/422 и деловой 409 (сюда 409 попадает уже без «ещё выполняется»); любой другой код (404, 410…) — запрос не принят, ключ остаётся
        if (api.StatusCode is 400 or 422 or 409)
            return new MeatCarcassCreateOutcome(MeatCarcassCreateResult.Failed, text); // текст сервера как есть: так владелец видит причину
        return new MeatCarcassCreateOutcome(MeatCarcassCreateResult.NotAccepted, text);
    }

    /// <summary>2026-12-20: приход туши меняет остатки частей — точечно перечитать эти товары в каталоге кассы (в фоне; только в программе, на стендах хоста нет).</summary>
    private static void RefreshPartsLater(MeatCarcassCreateRequest request)
    {
        if (CatalogCacheService.SharedRefreshProducts is null)
            return;
        var ids = request.Parts.Select(p => p.ProductId).ToList();
        Task.Run(async () =>
        {
            try { await CatalogCacheService.RefreshProductsAsync(ids).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { PosLogger.Log($"Туша: остатки частей не перечитаны: {ex.Message}", "WARNING"); }
        }).FireAndForget("туша: перечитать части");
    }

    /// <summary>2026-12-22 (ревью В-1): сумма закупки по ответу сервера. Терпимо к форме: purchase_total / purchase_sum / total, purchase.{total|sum|amount|cost} или purchase числом;
    /// нет суммы — цена за кг (price_per_kg, purchase.price_per_kg) × вес (из ответа, иначе отправленный). Ничего нет — null.</summary>
    public static (decimal? Sum, bool FromPrice) AnsweredPurchaseSum(JsonElement answer, decimal sentWeightKg)
    {
        if (answer.ValueKind != JsonValueKind.Object)
            return (null, false);
        var sum = MeatCarcassParser.Num(answer, "purchase_total", "purchase_sum", "total");
        var price = MeatCarcassParser.Num(answer, "price_per_kg", "purchase_price_per_kg");
        var weight = MeatCarcassParser.Num(answer, "weight", "weight_kg");
        if (answer.TryGetProperty("purchase", out var purchase))
        {
            if (purchase.ValueKind == JsonValueKind.Object)
            {
                sum ??= MeatCarcassParser.Num(purchase, "total", "sum", "amount", "cost");
                price ??= MeatCarcassParser.Num(purchase, "price_per_kg", "price", "per_kg");
                weight ??= MeatCarcassParser.Num(purchase, "kg", "weight", "weight_kg");
            }
            else
                sum ??= MeatCarcassParser.Num(answer, "purchase");
        }
        if (sum is { } s)
            return (s, false);
        if (price is { } p)
            return (CarcassCalc.PurchaseTotal(weight is > 0m ? weight.Value : sentWeightKg, p), true);
        return (null, false);
    }

    /// <summary>2026-12-22 (ревью В-1): предупреждение после «Создано». Сумма из ответа (purchase.total) отличается от введённой больше чем на 0,01 — «Сервер записал N вместо M»;
    /// при вводе по сумме ответ без суммы и цены — «сервер не сообщил сумму». Сумма, восстановленная из цены за кг, терпит округление цены до копеек (½ копейки × вес).
    /// При вводе по цене ответ без суммы — молча (сервер получил ту же цену). Пусто — всё сошлось.</summary>
    public static string SumCheckWarning(MeatCarcassCreateRequest request, JsonElement answer)
    {
        var expected = request.PurchaseSum();
        var (got, fromPrice) = AnsweredPurchaseSum(answer, request.WeightKg);
        if (got is null)
            return request.Total is null ? "" : SumUnknownText(expected);
        // 2026-12-22 (ответ бэкенда #0015a): сервер пишет приход и долг ровно на total (2 знака) и возвращает его в purchase.total — расхождение больше копейки уже ошибка;
        // сумма из цены за кг (4 знака) — терпим 1 сом (или ½ копейки цены × вес) на округление.
        var tolerance = fromPrice ? Math.Max(1m, request.WeightKg * 0.005m) : 0.01m;
        return Math.Abs(got.Value - expected) > tolerance ? SumMismatchText(got.Value, expected) : "";
    }

    private static string Str(JsonElement o, params string[] names)
    {
        if (o.ValueKind != JsonValueKind.Object)
            return "";
        foreach (var n in names)
            if (o.TryGetProperty(n, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number)
            {
                var text = v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText();
                if (!string.IsNullOrWhiteSpace(text))
                    return text.Trim();
            }
        return "";
    }

    // ------------------------------------------------------------------ тексты (5 языков)

    public static string PartsExceedWeightText() => Tr.T("Вес частей больше веса туши. Уберите лишние части или проверьте вес туши.",
        "Бөлүктөрдүн салмагы союштун салмагынан чоң. Ашыкча бөлүктөрдү алып салыңыз же союштун салмагын текшериңиз.",
        "The parts weigh more than the carcass. Remove extra parts or check the carcass weight.",
        "Parçaların ağırlığı karkasın ağırlığından fazla. Fazla parçaları çıkarın veya karkas ağırlığını kontrol edin.",
        "Qismlar vazni tusha vaznidan katta. Ortiqcha qismlarni olib tashlang yoki tusha vaznini tekshiring.");

    /// <summary>Вопрос при закрытии окна после «нет ответа»: туша могла создаться.</summary>
    public static string CloseAskText() => Tr.T("Туша могла создаться. Проверьте список туш перед повтором: если она есть, повторять не нужно. Закрыть окно?",
        "Союш түзүлүп калган болушу мүмкүн. Кайталоодон мурун союштардын тизмесин текшериңиз: бар болсо, кайталоонун кереги жок. Терезени жабасызбы?",
        "The carcass may have been created. Check the carcass list before retrying: if it is there, do not retry. Close the window?",
        "Karkas oluşmuş olabilir. Tekrar etmeden önce karkas listesini kontrol edin: varsa tekrar etmeyin. Pencere kapatılsın mı?",
        "Tusha yaratilgan bo'lishi mumkin. Qayta urinishdan oldin tushalar ro'yxatini tekshiring: bo'lsa, qayta urinmang. Oynani yopamizmi?");

    /// <summary>2026-12-23 (аудит владельца №8, п. 1): значение поля kind для сервера — устойчивый код вида (bull/cow/…), не подпись языка интерфейса;
    /// у «Другое» — свой текст владельца (обрезанный); пусто — пусто. Показ — через <see cref="CarcassTexts.KindLabel"/> на языке интерфейса.</summary>
    public static string KindCode(string? kind, string? kindText)
    {
        var code = (kind ?? "").Trim();
        if (code.Length == 0)
            return "";
        if (string.Equals(code, CarcassKinds.Other, StringComparison.Ordinal))
            return CarcassKinds.CleanName(kindText);
        return code;
    }

    /// <summary>2026-12-21: разбор названия «Бык — Чуйская» обратно на вид и название (для «Повторить ту же»). Вид из списка (на языке интерфейса) — его код; неизвестный текст до « — » — «Другое» со своим текстом;
    /// без « — » — только название.</summary>
    public static (string Kind, string KindText, string Name) ParseTitle(string? title)
    {
        var t = (title ?? "").Trim();
        var i = t.IndexOf(" — ", StringComparison.Ordinal);
        if (i <= 0)
            return ("", "", t);
        var label = t[..i].Trim();
        var name = t[(i + 3)..].Trim();
        foreach (var code in CarcassKinds.Codes)
            if (code != CarcassKinds.Other && string.Equals(CarcassTexts.KindLabel(code), label, StringComparison.OrdinalIgnoreCase))
                return (code, "", name);
        return (CarcassKinds.Other, label, name);
    }

    /// <summary>Предупреждение вверху окна «Новая туша»: прошлая попытка осталась без ответа (поставщик, вес).</summary>
    public static string PendingWarningText(MeatCarcassCreateRequest r)
    {
        var who = (r.SupplierName.Length > 0 ? r.SupplierName : r.Title).Trim();
        var kg = r.WeightKg.ToString("0.###", CultureInfo.CurrentCulture);
        return Tr.T($"Прошлая туша ({who}, {kg} кг) могла создаться — проверьте список туш. Если её нет, нажмите «Повторить ту же».",
            $"Мурунку союш ({who}, {kg} кг) түзүлүп калышы мүмкүн — союштардын тизмесин текшериңиз. Жок болсо, «Ошону кайталоо» баскычын басыңыз.",
            $"The previous carcass ({who}, {kg} kg) may have been created — check the carcass list. If it is not there, press “Retry the same”.",
            $"Önceki karkas ({who}, {kg} kg) oluşmuş olabilir — karkas listesini kontrol edin. Yoksa «Aynısını tekrarla»ya basın.",
            $"Oldingi tusha ({who}, {kg} kg) yaratilgan bo'lishi mumkin — tushalar ro'yxatini tekshiring. Yo'q bo'lsa, «Xuddi shuni takrorlash»ni bosing.");
    }

    /// <summary>Текст «модуль не подключён» (403 carcasses_disabled).</summary>
    public static string ModuleOffText() => ApiErrorParser.ModuleOffText(ModuleIds.Carcasses);

    /// <summary>2026-12-23 (выкатка сервера 24.12): 409 product_has_stock.</summary>
    public static string ProductHasStockText() => Tr.T(
        "Туша «общий вес» не создана: у выбранного товара уже есть свой остаток. Для таких туш товар продаётся в кг и его остаток должен быть 0 — спишите остаток товара или выберите другой товар.",
        "«Жалпы салмак» союшу түзүлгөн жок: тандалган товардын өз калдыгы бар. Мындай союштар үчүн товар кг менен сатылат жана калдыгы 0 болушу керек — товардын калдыгын чыгарып салыңыз же башка товар тандаңыз.",
        "The “shared weight” carcass was not created: the chosen product already has its own stock. For such carcasses the product is sold by kg and its stock must be 0 — write off the product's stock or choose another product.",
        "«Ortak ağırlık» karkası oluşturulmadı: seçilen ürünün kendi stoku var. Bu karkaslarda ürün kg ile satılır ve stoku 0 olmalıdır — ürünün stokunu düşün veya başka ürün seçin.",
        "«Umumiy vazn» tushasi yaratilmadi: tanlangan tovarning o'z qoldig'i bor. Bunday tushalarda tovar kg da sotiladi va qoldig'i 0 bo'lishi kerak — tovar qoldig'ini hisobdan chiqaring yoki boshqa tovar tanlang.");

    public static string DeniedText() => Tr.T("Нет права создавать туши. Это может владелец, администратор или сотрудник с правом «Редактор документов закупок».",
        "Союштарды түзүүгө укук жок. Муну ээси, администратор же «Сатып алуу документтеринин редактору» укугу бар кызматкер жасай алат.",
        "No right to create carcasses. The owner, an administrator or an employee with the “Purchase documents editor” right can do it.",
        "Karkas oluşturma yetkisi yok. Bunu sahip, yönetici veya «Alım belgeleri düzenleyicisi» yetkisi olan çalışan yapabilir.",
        "Tushalarni yaratish huquqi yo'q. Buni egasi, administrator yoki «Xarid hujjatlari muharriri» huquqi bor xodim qila oladi.");

    public static string NoAnswerText() => Tr.T("Ответ сервера не получен — туша могла создаться. Нажмите «Повторить» (второй приход и долг не создадутся) или проверьте список туш. Вручную не вводите.",
        "Сервердин жообу алынган жок — союш түзүлүп калган болушу мүмкүн. «Кайталоо» баскычын басыңыз (экинчи кирүү жана карыз түзүлбөйт) же союштардын тизмесин текшериңиз. Кол менен киргизбеңиз.",
        "No reply from the server — the carcass may have been created. Press “Retry” (no second delivery or debt will be created) or check the carcass list. Do not enter it manually.",
        "Sunucudan yanıt alınamadı — karkas oluşmuş olabilir. «Tekrar dene»ye basın (ikinci giriş ve borç oluşmaz) veya karkas listesini kontrol edin. Elle girmeyin.",
        "Serverdan javob olinmadi — tusha yaratilgan bo'lishi mumkin. «Qayta urinish»ni bosing (ikkinchi kirim va qarz yaratilmaydi) yoki tushalar ro'yxatini tekshiring. Qo'lda kiritmang.");

    /// <summary>2026-12-21 (проверка): ключ попытки не записался на диск — запрос не отправляется (иначе после обрыва вторая туша).</summary>
    public static string NotSavedText() => Tr.T("Не удалось сохранить запись о попытке на диск — туша НЕ отправлена. Проверьте свободное место и доступ к папке кассы и нажмите «Создать» ещё раз.",
        "Аракет жөнүндө жазууну дискке сактоо мүмкүн болгон жок — союш ЖӨНӨТҮЛГӨН ЖОК. Бош орунду жана кассанын папкасына жеткиликтүүлүктү текшерип, «Түзүү» баскычын кайра басыңыз.",
        "The attempt record could not be saved to disk — the carcass was NOT sent. Check free space and access to the till folder and press “Create” again.",
        "Deneme kaydı diske yazılamadı — karkas GÖNDERİLMEDİ. Boş alanı ve kasa klasörüne erişimi kontrol edip «Oluştur»a yeniden basın.",
        "Urinish yozuvi diskka saqlanmadi — tusha YUBORILMADI. Bo'sh joy va kassa papkasiga ruxsatni tekshirib, «Yaratish»ni yana bosing.");

    /// <summary>2026-12-21: 401 — вход устарел; ключ попытки сохранён, после входа «Повторить» уйдёт с ним же.</summary>
    public static string SessionText() => Tr.T("Вход устарел — войдите заново и нажмите «Повторить» (вторая туша не создастся).",
        "Кирүү мөөнөтү бүттү — кайра кирип, «Кайталоо» баскычын басыңыз (экинчи союш түзүлбөйт).",
        "The login has expired — sign in again and press “Retry” (no second carcass will be created).",
        "Oturum süresi doldu — yeniden giriş yapıp «Tekrar dene»ye basın (ikinci karkas oluşmaz).",
        "Kirish muddati tugagan — qayta kiring va «Qayta urinish»ni bosing (ikkinchi tusha yaratilmaydi).");

    /// <summary>2026-12-26: ошибки по полям из ответа сервера: <c>fields</c>/<c>errors</c>/<c>detail</c> объектом или поля прямо в корне тела (DRF: <c>{"first_due_date": ["…"]}</c>);
    /// вложенные (части: <c>parts: [{"product": ["…"]}]</c>) — «parts.product». Возвращает пары «поле сервера — текст сервера».</summary>
    public static IReadOnlyList<(string Field, string Message)> FieldErrors(JsonElement payload)
    {
        var list = new List<(string, string)>();
        if (payload.ValueKind != JsonValueKind.Object)
            return list;
        static string Msg(JsonElement v) => v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Array => string.Join("; ", v.EnumerateArray().Where(e => e.ValueKind is JsonValueKind.String or JsonValueKind.Number).Select(e => e.ToString())),
            JsonValueKind.Object when v.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String => m.GetString() ?? "",
            _ => "",
        };
        void Walk(string prefix, JsonElement obj, int depth) => WalkProps(prefix, obj.EnumerateObject(), depth);
        void WalkProps(string prefix, IEnumerable<JsonProperty> props, int depth)
        {
            foreach (var prop in props)
            {
                var name = prefix.Length > 0 ? prefix + "." + prop.Name : prop.Name;
                var v = prop.Value;
                if (v.ValueKind == JsonValueKind.Object && depth < 3 && Msg(v).Length == 0)
                    Walk(name, v, depth + 1);
                else if (v.ValueKind == JsonValueKind.Array && v.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.Object) && depth < 3)
                {
                    foreach (var item in v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
                        Walk(name, item, depth + 1);
                }
                else if (Msg(v) is { Length: > 0 } text)
                    list.Add((name, text.Trim()));
            }
        }
        foreach (var key in new[] { "fields", "errors", "field_errors" })
            if (payload.TryGetProperty(key, out var f) && f.ValueKind == JsonValueKind.Object)
                Walk("", f, 0);
        if (payload.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.Object)
            Walk("", d, 0);
        if (list.Count == 0)
        {
            // DRF: ошибки полей прямо в корне; служебные ключи пропускаем
            var service = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "detail", "code", "message", "status", "status_code", "error", "fields", "errors", "field_errors", "non_field_errors" };
            WalkProps("", payload.EnumerateObject().Where(p => !service.Contains(p.Name) && p.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object), 0);
        }
        if (payload.TryGetProperty("non_field_errors", out var nfe) && Msg(nfe) is { Length: > 0 } general)
            list.Add(("", general));
        return list;
    }

    /// <summary>2026-12-26: название поля формы «Новая туша» для поля сервера (5 языков); незнакомое — как прислал сервер.</summary>
    public static string FieldLabel(string field)
    {
        var root = field.Split('.')[0];
        var leaf = field.Contains('.') ? field[(field.LastIndexOf('.') + 1)..] : "";
        // 2026-12-26 (живая проверка: в окне «parts[0].product — …»): сервер шлёт части с номером — «Часть туши №1» (номер = строка в списке частей)
        var partNo = System.Text.RegularExpressions.Regex.Match(field, @"^parts(?:\[(\d+)\]|\.(\d+))");
        if (partNo.Success && int.TryParse(partNo.Groups[1].Success ? partNo.Groups[1].Value : partNo.Groups[2].Value, out var idx))
        {
            var no = " №" + (idx + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return leaf == "qty"
                ? Tr.T("Вес части туши", "Союш бөлүгүнүн салмагы", "Carcass part weight", "Karkas parçası ağırlığı", "Tusha qismi vazni") + no
                : Tr.T("Часть туши", "Союштун бөлүгү", "Carcass part", "Karkas parçası", "Tusha qismi") + no;
        }
        return root switch
        {
            "supplier" => Tr.T("Поставщик", "Жеткирүүчү", "Supplier", "Tedarikçi", "Yetkazib beruvchi"),
            "weight" => Tr.T("Вес туши", "Союштун салмагы", "Carcass weight", "Karkas ağırlığı", "Tusha vazni"),
            "price_per_kg" => Tr.T("Цена за 1 кг", "1 кг баасы", "Price per 1 kg", "1 kg fiyatı", "1 kg narxi"),
            "total" => Tr.T("Сумма закупки", "Сатып алуу суммасы", "Purchase total", "Alış tutarı", "Xarid summasi"),
            "parts" => leaf == "qty" ? Tr.T("Вес части туши", "Союш бөлүгүнүн салмагы", "Carcass part weight", "Karkas parçası ağırlığı", "Tusha qismi vazni")
                : Tr.T("Части туши", "Союштун бөлүктөрү", "Carcass parts", "Karkas parçaları", "Tusha qismlari"),
            "payment_type" => Tr.T("Оплата поставщику", "Жеткирүүчүгө төлөм", "Payment to the supplier", "Tedarikçiye ödeme", "Yetkazib beruvchiga to'lov"),
            "paid_amount" => Tr.T("Сколько заплатили сейчас", "Азыр канча төлөндү", "Paid now", "Şimdi ödenen", "Hozir to'langan"),
            "first_due_date" => Tr.T("Срок оплаты долга", "Карызды төлөө мөөнөтү", "Debt due date", "Borç vadesi", "Qarz to'lov muddati"),
            "date" => Tr.T("Дата поступления", "Келген күнү", "Arrival date", "Geliş tarihi", "Kelgan sana"),
            "title" => Tr.T("Название", "Аталышы", "Name", "Ad", "Nomi"),
            "kind" => Tr.T("Вид животного", "Жаныбардын түрү", "Animal kind", "Hayvan türü", "Hayvon turi"),
            "mode" => Tr.T("Общий вес туш", "Союштардын жалпы салмагы", "Shared carcass weight", "Ortak karkas ağırlığı", "Tushalarning umumiy vazni"),
            "comment" => Tr.T("Комментарий", "Комментарий", "Comment", "Yorum", "Izoh"),
            "cashbox" => Tr.T("Касса", "Касса", "Till", "Kasa", "Kassa"),
            "shift" => Tr.T("Смена", "Смена", "Shift", "Vardiya", "Smena"),
            "products" => Tr.T("Товары туши", "Союштун товарлары", "Carcass products", "Karkas ürünleri", "Tusha tovarlari"),
            _ => field,
        };
    }

    /// <summary>2026-12-26: «Сервер не создал тушу: Срок оплаты долга — Обязательное поле.» по полям ответа; полей нет — пусто (остаётся текст сервера).</summary>
    public static string FieldErrorsText(JsonElement payload)
    {
        var errors = FieldErrors(payload);
        if (errors.Count == 0)
            return "";
        var lines = errors.Take(5).Select(f => f.Field.Length == 0 ? f.Message : FieldLabel(f.Field) + " — " + f.Message); // 2026-12-26: f — ошибка поля сервера (не исключение)
        return Tr.T("Сервер не создал тушу: ", "Сервер союшту түзгөн жок: ", "The server did not create the carcass: ", "Sunucu karkası oluşturmadı: ", "Server tushani yaratmadi: ")
            + string.Join("; ", lines);
    }

    /// <summary>2026-12-26: хвост строки журнала об отказе — код ошибки и имена отклонённых полей с текстом сервера (обрезано до 300 знаков).</summary>
    internal static string RejectLogTail(Exception ex)
    {
        if (ex is not ApiException { Payload: { } payload } api)
            return "";
        var code = ServerErrorCodes.Code(api);
        var fields = FieldErrors(payload).Select(f => (f.Field.Length > 0 ? f.Field : "general") + ": " + f.Message);
        var tail = (code is { Length: > 0 } ? ", код " + code : "") + (FieldErrors(payload).Count > 0 ? ", поля: " + string.Join("; ", fields) : "");
        if (tail.Length == 0 && payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String)
            tail = ", detail: " + d.GetString();
        return tail.Length > 300 ? tail[..300] + "…" : tail;
    }

    public static string FailedText() => Tr.T("Сервер не создал тушу. Проверьте поля и повторите.", "Сервер союшту түзгөн жок. Талааларды текшерип, кайра аракет кылыңыз.",
        "The server did not create the carcass. Check the fields and try again.", "Sunucu karkası oluşturmadı. Alanları kontrol edip tekrar deneyin.", "Server tushani yaratmadi. Maydonlarni tekshirib, qayta urining.");

    /// <summary>2026-12-22 (ревью В-1): сервер записал закупку не на ту сумму.</summary>
    public static string SumMismatchText(decimal got, decimal expected)
    {
        var n = MoneyText.Som(got);
        var m = MoneyText.Som(expected);
        return Tr.T($"Сервер записал закупку {n} вместо {m} — проверьте тушу в вебе (поправить её в кассе нельзя).",
            $"Сервер сатып алууну {m} ордуна {n} деп жазды — союшту веб-версиядан текшериңиз (кассада оңдоо мүмкүн эмес).",
            $"The server recorded the purchase as {n} instead of {m} — check the carcass on the web (it cannot be corrected in the till).",
            $"Sunucu alımı {m} yerine {n} olarak kaydetti — karkası web sürümünde kontrol edin (kasada düzeltilemez).",
            $"Server xaridni {m} o'rniga {n} deb yozdi — tushani veb-versiyada tekshiring (kassada tuzatib bo'lmaydi).");
    }

    /// <summary>2026-12-22 (ревью В-1): при вводе по сумме сервер не прислал ни суммы, ни цены за кг — проверить нельзя.</summary>
    public static string SumUnknownText(decimal expected)
    {
        var m = MoneyText.Som(expected);
        return Tr.T($"Сервер не сообщил сумму закупки — проверьте тушу в вебе: должно быть {m}.",
            $"Сервер сатып алуунун суммасын билдирген жок — союшту веб-версиядан текшериңиз: {m} болушу керек.",
            $"The server did not report the purchase sum — check the carcass on the web: it should be {m}.",
            $"Sunucu alım tutarını bildirmedi — karkası web sürümünde kontrol edin: {m} olmalı.",
            $"Server xarid summasini bildirmadi — tushani veb-versiyada tekshiring: {m} bo'lishi kerak.");
    }

    /// <summary>«Туша №12 создана» — после успеха; номер из ответа сервера (пусто — «Туша создана»).</summary>
    public static string CreatedText(string number) => string.IsNullOrWhiteSpace(number)
        ? Tr.T("Туша создана", "Союш түзүлдү", "Carcass created", "Karkas oluşturuldu", "Tusha yaratildi")
        : Tr.T($"Туша №{number} создана", $"Союш №{number} түзүлдү", $"Carcass №{number} created", $"Karkas №{number} oluşturuldu", $"Tusha №{number} yaratildi");
}
