using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using NurMarketKassa.Models;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>Внесения и изъятия кассы — на сервер, в движения денег смены
/// (api/construction/cashflows/ с полем shift). 2026-09-25.
///
/// Раньше они жили только в cash_history.json этой кассы: сайт их не видел, а изъятие не
/// попадало в расход и ожидаемый остаток смены на сервере — при закрытии смены сайт и Z-отчёт
/// (он берёт расход с сервера) показывали недостачу ровно на вынутую сумму.
///
/// Как сервер их учитывает (проверено на живой смене тестового аккаунта): изъятие
/// (source_kind «shift_drawer_outflow», наличные) входит в expense_total и уменьшает
/// expected_cash; внесение (ручной приход) идёт в баланс кассы, но в expected_cash смены не
/// входит. Поэтому ShiftCashOperationsStore.NetForShift после записи на сервер перестаёт
/// вычитать изъятие сам, а внесение прибавляет по-прежнему.
///
/// 2026-09-28: NurCRM добавил вид «shift_drawer_inflow» (BE-06) — внесение теперь тоже входит в
/// expected_cash смены, и NetForShift перестаёт прибавлять его после записи на сервер.
///
/// Не ушло (нет сети, сервер недоступен) — операция остаётся в очереди и уходит при следующей
/// операции или при обновлении остатка смены. Основной путь — в открытую смену: в закрытую смену сервер
/// уже посчитал итоги. 2026-10-27 (В-5): хвосты ЗАКРЫТЫХ смен всё же досылаются (PushPendingForOtherShiftsAsync, до трёх
/// попыток за запуск), а перед закрытием смены касса сначала досылает хвосты и, если не вышло, спрашивает кассира (MainWindow.ApplyShiftClosedAsync).</summary>
public static class ShiftCashFlowSync
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    /// <summary>2026-10-22 (статьи изъятия): сервер отказал (400) в category вместе со сменой — до перезапуска не шлём.</summary>
    private static volatile bool _categoryRejected;

    /// <summary>2026-10-27 (аудит кассы, В-5): сколько раз подряд не удалось дослать хвосты закрытой смены (смена → попытки). Закрытую
    /// смену сервер мог не принять — после трёх неудач за запуск тихо ждём следующего запуска кассы, чтобы не молотить сервер.</summary>
    private static readonly Dictionary<string, int> ClosedShiftFailures = new(StringComparer.OrdinalIgnoreCase);
    private const int ClosedShiftMaxAttempts = 3;

    /// <summary>2026-12-26 (логи сервера, п. 2): сервер впервые отказал операции (403 «нет права», shift_closed, другой 4xx) — текст для кассира. Подписчик — окно кассы;
    /// приходит с потока пула, один раз на новую отметку отказа (повторы по паузе молчат).</summary>
    public static event Action<string>? RefusalNotice;

    private static void RaiseRefusalNotice(string text)
    {
        try { RefusalNotice?.Invoke(text); }
        catch (Exception ex) { PosLogger.Log($"Внесение/изъятие: сообщение об отказе сервера не показано: {ex.Message}", "WARNING"); }
    }

    /// <summary>2026-10-27 (аудит кассы, В-5): внесения/изъятия, не дошедшие до сервера, раньше уходили только в ТЕКУЩУЮ смену. Если
    /// смену закрыли (кассир без связи, сервер сам в 01:00), хвосты оставались в cash_history.json навсегда, а Z на сайте показывал
    /// недостачу, которой нет. Теперь досылаем и для остальных смен с хвостами. Возвращает число смен, по которым ещё остались хвосты.</summary>
    public static async Task<int> PushPendingForOtherShiftsAsync(string? activeShiftId)
    {
        if (ServerOutageMonitor.IsOutage)
            return 0;
        var left = 0;
        foreach (var other in ShiftCashOperationsStore.PendingShiftIds())
        {
            if (string.Equals(other, activeShiftId, StringComparison.OrdinalIgnoreCase)
                || other.StartsWith("offline-", StringComparison.OrdinalIgnoreCase)
                || !Guid.TryParse(other, out _))
                continue;
            lock (ClosedShiftFailures)
            {
                if (ClosedShiftFailures.GetValueOrDefault(other) >= ClosedShiftMaxAttempts)
                    continue;
            }

            await PushPendingAsync(other).ConfigureAwait(false);
            if (ShiftCashOperationsStore.PendingForShift(other).Count == 0)
            {
                lock (ClosedShiftFailures) ClosedShiftFailures.Remove(other);
                PosLogger.Log($"Хвосты внесений/изъятий закрытой смены {other[..8]} досланы на сервер.", "SHIFT");
                continue;
            }

            left++;
            int attempts;
            lock (ClosedShiftFailures)
                attempts = ClosedShiftFailures[other] = ClosedShiftFailures.GetValueOrDefault(other) + 1;
            PosLogger.Log($"Хвосты внесений/изъятий закрытой смены {other[..8]} не ушли на сервер (попытка {attempts} из {ClosedShiftMaxAttempts}).", "WARNING");
        }

        return left;
    }

    /// <summary>2026-11-01 (К-03, приёмка): перед закрытием смены, которая была офлайн-сменой: хвосты офлайн-смены привязываются к серверной смене и отправляются.
    /// Возвращает число операций смены, которые НЕ ушли (0 — всё на сервере). Задаётся в CashShiftService.CashOperationsFlusher.</summary>
    public static async Task<UnsentCashOps> FlushForCloseAsync(string realShiftId)
    {
        await PushPendingAsync(realShiftId).ConfigureAwait(false);
        var left = ShiftCashOperationsStore.PendingDetailsForShift(realShiftId);
        if (left.Count == 0)
            return new UnsentCashOps(0, 0m, "");

        // 2026-11-01: детали для окна «Закрыть с пометкой» и журнала — время, вид, сумма (до 8 строк; остальное «и ещё N»).
        var lines = left.Take(8).Select(x =>
        {
            var withdrawal = CashOperationModel.ResolveKind(x.Type) == CashOperationKind.Withdrawal;
            var kind = withdrawal
                ? Tr.T("изъятие", "алуу", "withdrawal", "çıkış", "olish")
                : Tr.T("внесение", "киргизүү", "deposit", "giriş", "kiritish");
            return $"{x.At:HH:mm} {kind} {x.Amount.ToString("0.00", CultureInfo.InvariantCulture)}";
        }).ToList();
        if (left.Count > lines.Count)
            lines.Add(Tr.T($"… и ещё {left.Count - lines.Count}", $"… дагы {left.Count - lines.Count}", $"… and {left.Count - lines.Count} more", $"… ve {left.Count - lines.Count} tane daha", $"… yana {left.Count - lines.Count} ta"));
        return new UnsentCashOps(left.Count, left.Sum(x => x.Amount), string.Join("\n", lines));
    }

    /// <param name="external">2026-11-03 (ревью С-3): внешний токен с «скользящим» сроком (закрытие смены: 8 с с последнего ответа сервера) — тогда общий срок budget не ставится.</param>
    /// <param name="manual">2026-12-26: «Отправить» в «Неотправленном» — паузы после отказа сервера (403, shift_closed) не ждём.</param>
    public static async Task PushPendingAsync(string? shiftId, TimeSpan? budget = null, CancellationToken external = default, bool manual = false)
    {
        if (string.IsNullOrWhiteSpace(shiftId) || !Guid.TryParse(shiftId, out _))
            return;
        // 2026-10-29 (аварийный аудит, п. 5): активна настоящая серверная смена — внесения/изъятия офлайн-смены («offline-shift-…», которую
        // сервер не знает и которые раньше не уходили никогда) привязываются к ней: туда же сервер кладёт чеки офлайн-смены при выгрузке.
        ShiftCashOperationsStore.RebindOfflineShifts(shiftId);
        // 2026-09-29: сервер не отвечает (ServerOutageMonitor) — операции ждут в кассе, уйдут
        // по восстановлении связи (MainWindow.OnServerRecovered), без ожидания таймаутов сейчас.
        if (ServerOutageMonitor.IsOutage)
            return;
        var cashboxId = PosApp.PosCashboxId;
        if (string.IsNullOrWhiteSpace(cashboxId) || ShiftCashOperationsStore.PendingForShift(shiftId).Count == 0)
            return;

        // 2026-11-03 (С-10, аудит «зависание при медленном сервере»): замок ждём не дольше 3 с — раньше бессрочно, и «Закрыть смену» стояла за чужой медленной досылкой
        // до ~50 с. Не дождались: досылка уже идёт в другом потоке, закрытие продолжится «с пометкой» (хвосты уйдут сами).
        if (!await Gate.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false))
        {
            PosLogger.Log("Досылка внесений/изъятий: замок занят другой досылкой дольше 3 с — не ждём.", "SHIFT");
            return;
        }

        try
        {
            var pending = ShiftCashOperationsStore.PendingForShift(shiftId);
            if (pending.Count == 0)
                return;

            // 2026-11-03 (С-10): при закрытии смены общий срок — 8 с (budget), в остальных случаях прежние 15 с.
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(external);
            if (!external.CanBeCanceled)
                cts.CancelAfter(budget ?? TimeSpan.FromSeconds(15));

            // Ответ на прошлую попытку мог потеряться уже после записи на сервере — сверяемся с
            // движениями по source_id (= ID операции на кассе), чтобы не записать дважды.
            // 2026-09-28: сервер научился фильтру ?source_id= (BE-06) — спрашиваем по каждой
            // операции одним коротким запросом вместо чтения всех движений смены (у большого
            // магазина это десятки страниц). Фильтр не ответил — как раньше, по всей смене.
            Dictionary<string, (string Id, string? Kind)>? existing = null;
            // 2026-12-26 (логи сервера, п. 2): операции с отметкой отказа (403 / shift_closed / другой 4xx) шлём только по паузе CashFlowRefusalPolicy, не каждую минуту.
            var refusals = ShiftCashOperationsStore.RefusalStates();
            var currentUser = PosApp.CurrentUserId;

            foreach (var op in pending)
            {
                if (refusals.TryGetValue(op.Id, out var refused)
                    && !CashFlowRefusalPolicy.ShouldTry(refused.Code, refused.Attempts, refused.RefusedAtUtc, refused.UserId, currentUser, DateTime.UtcNow, manual))
                    continue;

                var known = await NurCrmReportsApi.CashFlowsBySourceIdAsync(op.Id, cts.Token).ConfigureAwait(false);
                if (known is null)
                {
                    existing ??= await ExistingFlowsAsync(shiftId, cts.Token).ConfigureAwait(false);
                    if (existing.TryGetValue(op.Id, out var fromShift))
                        known = new[] { fromShift };
                }

                if (known is { Count: > 0 })
                {
                    ShiftCashOperationsStore.MarkSynced(op.Id, known[0].Id, known[0].SourceKind);
                    continue;
                }

                var withdrawal = CashOperationModel.ResolveKind(op.Type) == CashOperationKind.Withdrawal;
                // 2026-09-28, BE-06: внесение — парный к изъятию вид «shift_drawer_inflow». Раньше
                // уходило как «manual» и в ожидаемый остаток смены на сервере не входило: после
                // закрытия смены сайт показывал баланс меньше ровно на сумму внесений. Проверено на
                // тестовой смене: внесение 10 сом → expected_cash 905 → 915, изъятие 10 → 905.
                var sourceKind = withdrawal ? "shift_drawer_outflow" : ShiftCashOperationsStore.ShiftDrawerInflowKind;
                // 2026-10-22 (статьи изъятия): статья — в category (справочник NurCRM, как выбирает веб) и в названии
                // («Изъятие: Аренда — за октябрь»): сервер, не принявший category вместе со сменой, всё равно покажет статью.
                var hasArticle = !string.IsNullOrWhiteSpace(op.ArticleKey);
                var body = new Dictionary<string, string>
                {
                    ["cashbox"] = cashboxId,
                    ["shift"] = shiftId,
                    ["type"] = withdrawal ? "expense" : "income",
                    ["name"] = hasArticle ? CashArticles.FlowName(op.Type, op.ArticleRu, op.ArticleComment) : FlowName(op.Type, op.Comment),
                    ["amount"] = op.Amount.ToString("0.00", CultureInfo.InvariantCulture),
                    ["source_kind"] = sourceKind,
                    ["source_id"] = op.Id,
                    ["payment_method"] = "cash",
                };
                if (hasArticle && !_categoryRejected)
                {
                    string? categoryId = null;
                    try
                    {
                        using var catCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                        catCts.CancelAfter(TimeSpan.FromSeconds(5));
                        categoryId = await CashArticles.ServerCategoryIdAsync(withdrawal, op.ArticleKey, op.ArticleRu, catCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cts.IsCancellationRequested)
                    {
                        PosLogger.Log($"Статья «{op.ArticleRu}»: справочник NurCRM не ответил за 5 с — {op.Type} без category, статья в названии.", "WARNING");
                    }
                    if (!string.IsNullOrEmpty(categoryId))
                        body["category"] = categoryId;
                }

                JsonElement created;
                try
                {
                    try
                    {
                        created = await PosApp.ShiftApi.ConstructionCashFlowCreateAsync(body, cts.Token).ConfigureAwait(false);
                    }
                    catch (ApiException ex) when (ex.StatusCode == 400 && body.ContainsKey("category")
                                                  && (ex.Message.Contains("category", StringComparison.OrdinalIgnoreCase)
                                                      || ex.Payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty("category", out _)))
                    {
                        // Отказ 400 по category — движение не записано: повторяем без неё (статья остаётся в названии).
                        // Сервер не принимает category вместе со сменой — больше не шлём до перезапуска (ТЗ ч. 24.4).
                        _categoryRejected = true;
                        PosLogger.Log($"{op.Type}: сервер отверг category статьи «{op.ArticleRu}» ({ex.Message}) — без неё, статья в названии.", "WARNING");
                        body.Remove("category");
                        created = await PosApp.ShiftApi.ConstructionCashFlowCreateAsync(body, cts.Token).ConfigureAwait(false);
                    }
                }
                catch (ApiException ex) when (CashFlowRefusalPolicy.Classify(ex) == CashFlowRefusal.AlreadyRecorded)
                {
                    // 2026-12-28 (аудит денег/остатков, п. 6): «движение с этим source_id уже есть» — операция УЖЕ записана (ответ на прошлую попытку потерялся
                    //   или параллельная отправка успела раньше). Это успех: отмечаем записанной (id движения — сверкой по source_id), второго движения нет.
                    //   Раньше слово «already» в тексте считалось «смена закрыта» — и вставали все операции смены.
                    IReadOnlyList<(string Id, string? SourceKind)>? again = null;
                    try { again = await NurCrmReportsApi.CashFlowsBySourceIdAsync(op.Id, cts.Token).ConfigureAwait(false); }
                    catch (Exception lookup) when (lookup is not OperationCanceledException) { /* id движения не узнали — отметим без него */ }
                    (string Id, string? SourceKind) row = again is { Count: > 0 } ? again[0] : ("?", sourceKind);
                    ShiftCashOperationsStore.MarkSynced(op.Id, string.IsNullOrEmpty(row.Id) ? "?" : row.Id, string.IsNullOrEmpty(row.SourceKind) ? sourceKind : row.SourceKind);
                    PosLogger.Log($"{op.Type} {op.Amount:0.00}: сервер ответил, что движение с этим source_id уже есть ({ex.StatusCode}: {ex.Message}) — операция уже записана, второй раз не отправляется.", "SHIFT");
                    continue;
                }
                catch (ApiException ex) when (CashFlowRefusalPolicy.Classify(ex) is var refusal and not CashFlowRefusal.None)
                {
                    // 2026-12-26 (логи сервера, п. 2): постоянный отказ — операцию не удаляем, ставим отметку и паузу; 403 (нет права «Менять: кассы») и
                    // shift_closed касаются всех операций этой смены — отмечаем их все сразу, остальные запросы не шлём.
                    var code = CashFlowRefusalPolicy.CodeOf(refusal)!;
                    var ids = refusal is CashFlowRefusal.Forbidden or CashFlowRefusal.ShiftClosed
                        ? pending.Select(x => x.Id).ToList()
                        : new List<string> { op.Id };
                    var fresh = ShiftCashOperationsStore.MarkRefused(ids, code, currentUser, ex.Message);
                    var attempts = ShiftCashOperationsStore.RefusalStates().TryGetValue(op.Id, out var st) ? st.Attempts : 1;
                    var next = refusal == CashFlowRefusal.ShiftClosed
                        ? "сама больше не отправляется — нужно решение владельца"
                        : $"следующая попытка не раньше чем через {CashFlowRefusalPolicy.PauseAfter(attempts).TotalMinutes:0} мин";
                    PosLogger.Log($"{op.Type} {op.Amount:0.00}: сервер отказал ({ex.StatusCode}, {code}: {ex.Message}) — операция сохранена на кассе, {next} (отмечено операций: {ids.Count}).", "WARNING");
                    if (fresh.Count > 0 && CashFlowRefusalPolicy.ReasonText(code) is { } reason)
                        RaiseRefusalNotice(reason);
                    if (refusal is CashFlowRefusal.Forbidden or CashFlowRefusal.ShiftClosed)
                        break;
                    continue;
                }
                var flowId = Str(created, "id");
                // Вид берём из ответа: старый сервер без «shift_drawer_inflow» мог записать другой.
                var savedKind = Str(created, "source_kind");
                ShiftCashOperationsStore.MarkSynced(
                    op.Id,
                    string.IsNullOrEmpty(flowId) ? "?" : flowId,
                    string.IsNullOrEmpty(savedKind) ? sourceKind : savedKind);
                var status = Str(created, "status");
                var savedCategory = Str(created, "category_title") is { Length: > 0 } catTitle ? catTitle : body.GetValueOrDefault("category") ?? "—";
                PosLogger.Log(
                    $"{op.Type} {op.Amount:0.00} записано на сервер (смена {shiftId[..8]}, движение {flowId}, статус {status}"
                    + (hasArticle ? $", статья «{op.ArticleRu}», category {savedCategory}" : "")
                    + ").",
                    string.IsNullOrEmpty(status) || status == "approved" ? "SHIFT" : "WARNING");
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Внесение/изъятие не записано на сервер, повторим позже: {ex.Message}", "WARNING");
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<Dictionary<string, (string Id, string? Kind)>> ExistingFlowsAsync(string shiftId, CancellationToken ct)
    {
        var map = new Dictionary<string, (string Id, string? Kind)>(StringComparer.OrdinalIgnoreCase);
        // Каждая продажа — тоже движение смены, у большого магазина их за смену тысячи.
        for (var page = 1; page <= 40; page++)
        {
            var root = await PosApp.ShiftApi.ConstructionCashFlowsForShiftAsync(shiftId, page, ct).ConfigureAwait(false);
            var rows = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("results", out var r) ? r : root;
            if (rows.ValueKind != JsonValueKind.Array)
                break;

            foreach (var row in rows.EnumerateArray())
            {
                var sourceId = Str(row, "source_id");
                var id = Str(row, "id");
                if (!string.IsNullOrEmpty(sourceId) && !string.IsNullOrEmpty(id))
                    map[sourceId] = (id, Str(row, "source_kind"));
            }

            var hasNext = root.ValueKind == JsonValueKind.Object
                          && root.TryGetProperty("next", out var next)
                          && next.ValueKind == JsonValueKind.String;
            if (!hasNext)
                break;
        }
        return map;
    }

    /// <summary>Название движения на сайте: «Изъятие: инкассация». Без причины — просто тип.</summary>
    private static string FlowName(string type, string? comment)
    {
        var name = string.IsNullOrWhiteSpace(comment) ? type : $"{type}: {comment.Trim()}";
        return name.Length > 255 ? name[..255] : name;
    }

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : "";
}
