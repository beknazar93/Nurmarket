using System.Text.Json;
using NurMarketKassa.Models;

namespace NurMarketKassa.Services;

public static class ShiftCashOperationsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    // Отметку о записи на сервер ставит фоновая задача — чтение-изменение-запись файла
    // не должно пересечься с новой операцией, добавляемой в этот момент с экрана.
    private static readonly object FileLock = new();

    private static string HistoryFilePath => Path.Combine(
        NurMarketKassa.Services.AppPaths.Roaming,
        NurMarketKassa.Services.AppMode.DataFolderName,
        "cash_history.json");

    public static IReadOnlyList<CashOperationModel> LoadAll()
    {
        try
        {
            if (!File.Exists(HistoryFilePath))
                return Array.Empty<CashOperationModel>();

            var raw = JsonSerializer.Deserialize<List<StoredCashOperation>>(File.ReadAllText(HistoryFilePath), JsonOpts)
                      ?? new List<StoredCashOperation>();

            return raw
                .OrderByDescending(x => x.CreatedAt)
                .Select(Map)
                .ToList();
        }
        catch
        {
            return Array.Empty<CashOperationModel>();
        }
    }

    /// <summary>2026-12-05 (карточка смены, вкладка «Деньги»): внесения и изъятия одной смены по журналу ЭТОЙ кассы, по времени, — запасом, когда движений с сервера нет.</summary>
    public static IReadOnlyList<CashOperationModel> ListForShift(string? shiftId) =>
        string.IsNullOrWhiteSpace(shiftId)
            ? Array.Empty<CashOperationModel>()
            : LoadStored()
                .Where(x => string.Equals(x.ShiftId, shiftId, StringComparison.OrdinalIgnoreCase))
                .Select(Map)
                .Where(o => o.Kind is CashOperationKind.Deposit or CashOperationKind.Withdrawal)
                .OrderBy(o => o.CreatedAt)
                .ToList();

    public static void Append(CashOperationModel operation) => Append(operation, null, null);

    /// <summary>2026-12-28 (аудит денег/остатков, п. 2): запись, УЖЕ учтённая сервером (перевод денег), — одной записью файла сразу с отметкой ServerFlowId.
    /// Раньше было Append (неотправленная) + MarkSynced: между ними фоновый ShiftCashFlowSync.PushPendingAsync мог взять её из PendingAll
    /// и отправить на сервер вторым движением денег. Файл занят — исключение, ничего не записано (лучше без строки в журнале, чем двойное движение).</summary>
    public static void AppendSynced(CashOperationModel operation, string serverFlowId, string? serverSourceKind)
    {
        if (string.IsNullOrWhiteSpace(serverFlowId))
            throw new ArgumentException("serverFlowId", nameof(serverFlowId));
        Append(operation, serverFlowId, serverSourceKind);
    }

    private static void Append(CashOperationModel operation, string? serverFlowId, string? serverSourceKind)
    {
        lock (FileLock)
        {
            var list = LoadStored(forWrite: true);
            list.Insert(0, new StoredCashOperation
            {
                ServerFlowId = serverFlowId,
                ServerSourceKind = serverSourceKind,
                Id = operation.Id,
                CreatedAt = operation.CreatedAt,
                Type = operation.Type,
                Amount = operation.Amount,
                Comment = operation.Note,
                UserId = operation.Cashier,
                ShiftId = NurMarketKassa.PosApp.ActiveShiftId,
                ArticleKey = operation.ArticleKey,
                ArticleRu = operation.ArticleRu,
                ArticleComment = operation.ArticleComment,
            });
            SaveStored(list);
        }
        // Деньги в ящике изменились — отчёт по смене пересчитываем.
        PosDataEvents.RaiseSalesChanged();
    }

    /// <summary>
    /// Итог внесений минус изъятия по конкретной смене. Прибавляется к балансу
    /// с сервера/офлайн-состояния, чтобы касса в шапке и в X/Z-отчёте учитывала эти операции.
    ///
    /// 2026-09-25: изъятие, уже записанное на сервер (ServerFlowId), сервер сам вычитает из
    /// ожидаемого остатка смены — здесь его не считаем, иначе оно вычлось бы дважды. Внесение
    /// сервер в ожидаемый остаток смены не включает (проверено на живой смене), поэтому оно
    /// прибавляется всегда.
    ///
    /// 2026-09-28, доработка NurCRM (BE-06): внесение теперь уходит на сервер как
    /// «shift_drawer_inflow» и входит в expected_cash смены (проверено: внесение 10 сом подняло
    /// ожидаемый остаток тестовой смены с 905 до 915). Такое внесение здесь больше не прибавляем —
    /// иначе оно считалось бы дважды. Прибавляем только ещё не записанные на сервер и старые,
    /// записанные до этой версии как «manual» (ServerSourceKind пустой): их сервер по-прежнему
    /// в ожидаемый остаток не включает.
    /// </summary>
    public static decimal NetForShift(string? shiftId)
    {
        if (string.IsNullOrWhiteSpace(shiftId))
            return 0m;

        return LoadStored()
            .Where(x => string.Equals(x.ShiftId, shiftId, StringComparison.OrdinalIgnoreCase))
            .Aggregate(0m, (sum, x) => CashOperationModel.ResolveKind(x.Type) switch
            {
                CashOperationKind.Deposit when !IsServerDrawerInflow(x) => sum + x.Amount,
                // 2026-12-28 (повторный аудит кассы): «внесена вручную» на сайте — в ожидаемый остаток смены сервер её не включил, как и внесение выше: считаем одинаково
                CashOperationKind.Withdrawal when string.IsNullOrEmpty(x.ServerFlowId) || x.ServerFlowId == EnteredManuallyFlowId => sum - x.Amount,
                _ => sum,
            })
            // 2026-10-06: поправка на ошибку сервера после обмена (завышает остаток на сумму возвращённого) —
            // см. ExchangeCashCorrections; после исправления сервера поправки не пишутся.
            + ExchangeCashCorrections.ForShift(shiftId);
    }

    /// <summary>Внесение записано на сервер как движение ящика смены — сервер сам включил его
    /// в expected_cash (см. NetForShift).</summary>
    private static bool IsServerDrawerInflow(StoredCashOperation x) =>
        !string.IsNullOrEmpty(x.ServerFlowId)
        && string.Equals(x.ServerSourceKind, ShiftDrawerInflowKind, StringComparison.OrdinalIgnoreCase);

    /// <summary>source_kind внесения в ящик смены на сервере NurCRM (с 2026-09-28).</summary>
    public const string ShiftDrawerInflowKind = "shift_drawer_inflow";

    /// <summary>2026-11-01: время, вид и сумма внесений/изъятий смены, ещё не записанных на сервер (для окна «Закрыть с пометкой» и журнала).</summary>
    public static IReadOnlyList<(DateTime At, string Type, decimal Amount)> PendingDetailsForShift(string? shiftId)
    {
        if (string.IsNullOrWhiteSpace(shiftId))
            return Array.Empty<(DateTime, string, decimal)>();

        return LoadStored()
            .Where(x => string.Equals(x.ShiftId, shiftId, StringComparison.OrdinalIgnoreCase)
                        && string.IsNullOrEmpty(x.ServerFlowId)
                        && !string.IsNullOrEmpty(x.Id)
                        && CashOperationModel.ResolveKind(x.Type) is CashOperationKind.Deposit or CashOperationKind.Withdrawal)
            .OrderBy(x => x.CreatedAt)
            .Select(x => (x.CreatedAt, x.Type ?? "", x.Amount))
            .ToList();
    }

    /// <summary>2026-11-06: все внесения/изъятия всех смен, ещё не записанные на сервер (окно «Неотправленное»; только чтение).</summary>
    public static IReadOnlyList<(string Id, DateTime At, string Type, decimal Amount, string Comment, string? ShiftId, string UserId)> PendingAll() =>
        LoadStored()
            .Where(x => string.IsNullOrEmpty(x.ServerFlowId)
                        && !string.IsNullOrEmpty(x.Id)
                        && CashOperationModel.ResolveKind(x.Type) is CashOperationKind.Deposit or CashOperationKind.Withdrawal)
            .OrderBy(x => x.CreatedAt)
            .Select(x => (x.Id!, x.CreatedAt, x.Type ?? "", x.Amount, x.Comment, x.ShiftId, x.UserId))
            .ToList();

    /// <summary>Внесения и изъятия смены, которые ещё не записаны на сервер.</summary>
    /// <remarks>2026-10-22 (статьи изъятия): и статья операции (ключ, русское название, комментарий отдельно) — на сервер
    /// уходит её category и название «Изъятие: Аренда — …» (ShiftCashFlowSync).</remarks>
    public static IReadOnlyList<(string Id, string Type, decimal Amount, string Comment, string? ArticleKey, string? ArticleRu, string? ArticleComment)> PendingForShift(string? shiftId)
    {
        if (string.IsNullOrWhiteSpace(shiftId))
            return Array.Empty<(string, string, decimal, string, string?, string?, string?)>();

        return LoadStored()
            .Where(x => string.Equals(x.ShiftId, shiftId, StringComparison.OrdinalIgnoreCase)
                        && string.IsNullOrEmpty(x.ServerFlowId)
                        && !string.IsNullOrEmpty(x.Id)
                        && CashOperationModel.ResolveKind(x.Type) is CashOperationKind.Deposit or CashOperationKind.Withdrawal)
            .OrderBy(x => x.CreatedAt)
            .Select(x => (x.Id!, x.Type ?? "", x.Amount, x.Comment, x.ArticleKey, x.ArticleRu, x.ArticleComment))
            .ToList();
    }

    /// <summary>2026-10-29 (аварийный аудит, п. 5): внесения/изъятия, сделанные в смене, открытой без связи («offline-shift-…»), раньше висели на
    /// ней вечно: сервер такого id не знает, ShiftCashFlowSync их пропускал, а «Касса» в шапке новой смены их не считала. Чеки той смены
    /// сервер кладёт в смену, открытую в момент выгрузки (SyncService), — внесения/изъятия привязываем к ней же, к фактической серверной смене.
    /// Прежний id сохраняется в OfflineShiftId. Возвращает число перепривязанных операций.</summary>
    public static int RebindOfflineShifts(string? realShiftId)
    {
        if (string.IsNullOrWhiteSpace(realShiftId) || !Guid.TryParse(realShiftId, out _))
            return 0;
        // 2026-10-29 (приёмка 1.17.65, В-3): привязываем ТОЛЬКО к фактической текущей (открытой сейчас) смене. Раньше PushPendingForOtherShiftsAsync
        // вызывал это для старой закрытой смены с хвостами — и внесения/изъятия офлайн-смены прилипали к ней, а не к текущей.
        if (!string.Equals(realShiftId, NurMarketKassa.PosApp.ActiveShiftId, StringComparison.OrdinalIgnoreCase))
            return 0;

        var moved = 0;
        lock (FileLock)
        {
            List<StoredCashOperation> list;
            try { list = LoadStored(forWrite: true); }
            catch (IOException) { return 0; } // 2026-10-30: файл занят — привяжем при следующем проходе, историю не трогаем
            catch (UnauthorizedAccessException) { return 0; }
            foreach (var x in list)
            {
                if (string.IsNullOrEmpty(x.ShiftId) || !x.ShiftId.StartsWith("offline-", StringComparison.OrdinalIgnoreCase))
                    continue;
                x.OfflineShiftId ??= x.ShiftId;
                x.ShiftId = realShiftId;
                moved++;
            }

            if (moved > 0)
                SaveStored(list);
        }

        if (moved > 0)
        {
            PosLogger.Log($"Внесения/изъятия офлайн-смены ({moved}) привязаны к серверной смене {realShiftId[..8]} — уйдут на сервер.", "SHIFT");
            PosDataEvents.RaiseSalesChanged();
        }

        return moved;
    }

    /// <summary>2026-10-27 (аудит кассы, В-5): смены, по которым есть внесения/изъятия, ещё не записанные на сервер. Нужны, чтобы
    /// после закрытия смены (кассиром или сервером в 01:00) хвосты не оставались неотправленными навсегда.</summary>
    public static IReadOnlyList<string> PendingShiftIds()
    {
        return LoadStored()
            .Where(x => !string.IsNullOrWhiteSpace(x.ShiftId)
                        && string.IsNullOrEmpty(x.ServerFlowId)
                        && !string.IsNullOrEmpty(x.Id)
                        && CashOperationModel.ResolveKind(x.Type) is CashOperationKind.Deposit or CashOperationKind.Withdrawal)
            .Select(x => x.ShiftId!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>2026-10-27 (аудит кассы, С-9): суммы внесений и изъятий смены, ещё не записанных на сервер (отчёт сервера
    /// их не знает, «Касса: N» в шапке — знает).</summary>
    public static (decimal Deposits, decimal Withdrawals) PendingSumsForShift(string? shiftId)
    {
        var deposits = 0m;
        var withdrawals = 0m;
        foreach (var op in PendingForShift(shiftId))
        {
            if (CashOperationModel.ResolveKind(op.Type) == CashOperationKind.Deposit)
                deposits += op.Amount;
            else
                withdrawals += op.Amount;
        }

        return (deposits, withdrawals);
    }

    /// <summary>2026-10-22 (статьи изъятия): суммы смены по статьям (окно закрытия смены): «Аренда 5 000 · Инкассация 20 000».
    /// Операции без статьи — одной строкой «без статьи».</summary>
    public static IReadOnlyList<(string Title, decimal Amount, bool IsCollection)> ArticleSumsForShift(string? shiftId, bool withdrawal)
    {
        if (string.IsNullOrWhiteSpace(shiftId))
            return Array.Empty<(string, decimal, bool)>();

        var want = withdrawal ? CashOperationKind.Withdrawal : CashOperationKind.Deposit;
        return LoadStored()
            .Where(x => string.Equals(x.ShiftId, shiftId, StringComparison.OrdinalIgnoreCase)
                        && CashOperationModel.ResolveKind(x.Type) == want)
            .GroupBy(x => string.IsNullOrWhiteSpace(x.ArticleKey) ? "" : x.ArticleKey!)
            .Select(g => (
                Title: g.Key.Length == 0
                    ? Tr.T("без статьи", "беренесиз", "no category", "kalemsiz", "moddasiz")
                    : CashArticles.TitleFor(withdrawal, g.Key, g.First().ArticleRu),
                Amount: g.Sum(x => x.Amount),
                IsCollection: g.Key == CashArticles.CollectionKey))
            .OrderByDescending(r => r.Amount)
            .ToList();
    }

    /// <summary>Операция записана на сервер: запоминаем ID движения, чтобы не отправить её
    /// повторно и не вычесть изъятие из остатка второй раз (см. NetForShift).</summary>
    /// <param name="serverSourceKind">source_kind, под которым движение записано на сервере
    /// (2026-09-28): по нему NetForShift понимает, вошло ли внесение в expected_cash смены.</param>
    public static void MarkSynced(string id, string serverFlowId, string? serverSourceKind = null)
    {
        lock (FileLock)
        {
            List<StoredCashOperation> list;
            try { list = LoadStored(forWrite: true); }
            catch (IOException) { return; } // 2026-10-30: файл занят — отметим при следующей отправке (сервер дубль по source_id не примет)
            catch (UnauthorizedAccessException) { return; }
            var entry = list.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
            if (entry is null || !string.IsNullOrEmpty(entry.ServerFlowId))
                return;
            entry.ServerFlowId = serverFlowId;
            entry.ServerSourceKind = serverSourceKind;
            entry.RefusalCode = null; // 2026-12-26: записано — отметка об отказе больше не нужна
            SaveStored(list);
        }
        PosDataEvents.RaiseSalesChanged();
    }

    /// <summary>2026-12-28 (аудит денег/остатков, п. 4): отметка «внесена на сайте вручную» для операции, которую сервер отклонил «смена закрыта» (только её).
    /// Запись остаётся в журнале смены (история), но уходит из неотправленных: ServerFlowId = <see cref="EnteredManuallyFlowId"/>, повторно не отправляется.
    /// true — отмечено; false — записи нет, она не с отказом «смена закрыта» или файл занят.</summary>
    public static bool MarkEnteredManually(string id)
    {
        lock (FileLock)
        {
            List<StoredCashOperation> list;
            try { list = LoadStored(forWrite: true); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            var entry = list.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
            if (entry is null || !string.IsNullOrEmpty(entry.ServerFlowId) || !string.Equals(entry.RefusalCode, CashFlowRefusalPolicy.ShiftClosedCode, StringComparison.Ordinal))
                return false;
            entry.ServerFlowId = EnteredManuallyFlowId;
            entry.ServerSourceKind = EnteredManuallyFlowId;
            entry.RefusalCode = null;
            try { SaveStored(list); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
        PosDataEvents.RaiseSalesChanged();
        return true;
    }

    /// <summary>2026-12-28: метка вместо id движения сервера — операция внесена владельцем на сайте вручную (см. <see cref="MarkEnteredManually"/>).</summary>
    public const string EnteredManuallyFlowId = "entered_manually";

    /// <summary>2026-12-26 (логи сервера, п. 2): отметка отказа сервера по операции (код <see cref="CashFlowRefusalPolicy"/>, когда, сколько раз подряд, для кого).</summary>
    public sealed record RefusalState(string? Code, int Attempts, DateTime? RefusedAtUtc, string? UserId, string? ServerText);

    /// <summary>2026-12-26: отметки отказов неотправленных операций (id → состояние); операций без отметки в словаре нет.</summary>
    public static IReadOnlyDictionary<string, RefusalState> RefusalStates() =>
        LoadStored()
            .Where(x => !string.IsNullOrEmpty(x.Id) && string.IsNullOrEmpty(x.ServerFlowId) && !string.IsNullOrEmpty(x.RefusalCode))
            .GroupBy(x => x.Id!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => { var x = g.First(); return new RefusalState(x.RefusalCode, x.RefusalAttempts, x.RefusedAtUtc, x.RefusedForUser, x.RefusalText); },
                StringComparer.OrdinalIgnoreCase);

    /// <summary>2026-12-26 (логи сервера: 403 на construction/cashflows/ раз в минуту с 12.12): сервер отказал — операцию НЕ удаляем, ставим отметку отказа (код, время,
    /// счётчик подряд, сотрудник). Возвращает id операций, у которых отметка новая (раньше не было или был другой код) — о них кассиру говорим один раз.</summary>
    public static IReadOnlyList<string> MarkRefused(IEnumerable<string> ids, string code, string? userId, string? serverText)
    {
        var wanted = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
        var fresh = new List<string>();
        if (wanted.Count == 0)
            return fresh;
        lock (FileLock)
        {
            List<StoredCashOperation> list;
            try { list = LoadStored(forWrite: true); }
            catch (IOException) { return fresh; } // файл занят — отметим при следующей попытке
            catch (UnauthorizedAccessException) { return fresh; }
            foreach (var x in list)
            {
                if (string.IsNullOrEmpty(x.Id) || !wanted.Contains(x.Id) || !string.IsNullOrEmpty(x.ServerFlowId))
                    continue;
                if (!string.Equals(x.RefusalCode, code, StringComparison.Ordinal))
                {
                    fresh.Add(x.Id);
                    x.RefusalAttempts = 0;
                }
                x.RefusalCode = code;
                x.RefusalAttempts++;
                x.RefusedAtUtc = DateTime.UtcNow;
                x.RefusedForUser = userId;
                x.RefusalText = serverText is { Length: > 300 } ? serverText[..300] : serverText;
            }
            SaveStored(list);
        }
        PosDataEvents.RaiseSalesChanged();
        return fresh;
    }

    /// <summary>Внесения и изъятия по смене ОТДЕЛЬНО. NetForShift даёт только их разность, а в
    /// отчёте по смене нужно показать изъятия самостоятельной строкой — кассир должен видеть,
    /// сколько денег из ящика вынули, а не только итог.</summary>
    public static (decimal Deposits, decimal Withdrawals) SumsForShift(string? shiftId)
    {
        if (string.IsNullOrWhiteSpace(shiftId))
            return (0m, 0m);

        var deposits = 0m;
        var withdrawals = 0m;
        foreach (var op in LoadStored())
        {
            if (!string.Equals(op.ShiftId, shiftId, StringComparison.OrdinalIgnoreCase))
                continue;

            switch (CashOperationModel.ResolveKind(op.Type))
            {
                case CashOperationKind.Deposit:
                    deposits += op.Amount;
                    break;
                case CashOperationKind.Withdrawal:
                    withdrawals += op.Amount;
                    break;
            }
        }

        return (deposits, withdrawals);
    }

    public static void Remove(string id)
    {
        lock (FileLock)
        {
            var list = LoadStored(forWrite: true);
            list.RemoveAll(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
            SaveStored(list);
        }
    }

    /// <summary>2026-10-30 (приёмка 1.17.65, блокер 3): <paramref name="forWrite"/> — читаем, чтобы потом записать. «Файл занят» (IOException после
    /// повторов 3×50 мс в AtomicFile) тогда НЕ превращается в «пусто» — пробрасывается, запись не выполняется и история не затирается.
    /// Для показа (forWrite=false) по-прежнему пусто, чтобы окно не падало.</summary>
    private static List<StoredCashOperation> LoadStored(bool forWrite = false)
    {
        try
        {
            // 2026-10-29 (аварийный аудит, п. 7): битый файл — из копии .bak (AtomicFile), а не «пусто» (иначе следующая запись затирала историю).
            var text = AtomicFile.ReadAllText(HistoryFilePath);
            if (text is null)
                return new List<StoredCashOperation>();

            return JsonSerializer.Deserialize<List<StoredCashOperation>>(text, JsonOpts)
                   ?? new List<StoredCashOperation>();
        }
        catch (Exception ex) when (forWrite && ex is IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Внесения/изъятия: файл истории занят, запись отложена, историю не трогаем ({ex.Message}).", "WARNING");
            throw;
        }
        catch
        {
            return new List<StoredCashOperation>();
        }
    }

    /// <summary>2026-10-30: текст кассиру, если внесение/изъятие не записалось из-за занятого файла.</summary>
    public static string BusyText() => Tr.T(
        "Файл истории внесений и изъятий занят (антивирус?). Операция НЕ записана — повторите через несколько секунд.",
        "Акча салуулар жана алып коюулар тарыхынын файлы бош эмес (антивирус?). Операция жазылган жок — бир нече секунддан кийин кайталаңыз.",
        "The cash in/out history file is busy (antivirus?). The operation was NOT recorded — try again in a few seconds.",
        "Para giriş/çıkış geçmişi dosyası meşgul (antivirüs?). İşlem KAYDEDİLMEDİ — birkaç saniye sonra tekrar deneyin.",
        "Kirim va chiqimlar tarixi fayli band (antivirus?). Amal YOZILMADI — bir necha soniyadan keyin qayta urinib ko'ring.");

    private static void SaveStored(List<StoredCashOperation> entries)
    {
        var path = HistoryFilePath;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        // Атомарная запись: сбой питания посреди WriteAllText обрезал бы файл и терял всю историю.
        // 2026-10-29: теперь с Flush на диск и копией .bak (AtomicFile).
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(entries, JsonOpts));
    }

    private static CashOperationModel Map(StoredCashOperation entry)
    {
        var kind = CashOperationModel.ResolveKind(entry.Type);
        return new CashOperationModel
        {
            Id = entry.Id ?? Guid.NewGuid().ToString("N"),
            CreatedAt = entry.CreatedAt,
            Type = entry.Type ?? "",
            Kind = kind,
            Amount = entry.Amount,
            Cashier = string.IsNullOrWhiteSpace(entry.UserId)
                ? (NurMarketKassa.AvaloniaHost.App.CurrentUserId ?? "—")
                : entry.UserId,
            Comment = entry.Comment,
            ArticleKey = entry.ArticleKey,
            ArticleRu = entry.ArticleRu,
            ArticleComment = entry.ArticleComment,
        };
    }

    private sealed class StoredCashOperation
    {
        public string? Id { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public string? Type { get; set; }
        public decimal Amount { get; set; }
        public string Comment { get; set; } = "";
        public string UserId { get; set; } = "";
        /// <summary>Смена, в которой выполнена операция (нужна для расчёта баланса кассы).</summary>
        public string? ShiftId { get; set; }
        /// <summary>2026-10-29: прежний id смены, открытой без связи («offline-shift-…»), если операция перепривязана к серверной смене.</summary>
        public string? OfflineShiftId { get; set; }
        /// <summary>ID движения денег на сервере (api/construction/cashflows/); пусто — ещё не записана.</summary>
        public string? ServerFlowId { get; set; }
        /// <summary>source_kind движения на сервере (2026-09-28): «shift_drawer_inflow» —
        /// внесение вошло в expected_cash смены; пусто — записано раньше как «manual».</summary>
        public string? ServerSourceKind { get; set; }
        /// <summary>2026-10-22 (статьи изъятия): ключ статьи (CashArticles), её русское название и комментарий кассира.
        /// Comment по-прежнему — полная строка «Аренда — комментарий» (для старых мест, где показывается причина).</summary>
        public string? ArticleKey { get; set; }
        public string? ArticleRu { get; set; }
        public string? ArticleComment { get; set; }
        /// <summary>2026-12-26 (логи сервера, п. 2): отказ сервера — код (forbidden / shift_closed / rejected, см. CashFlowRefusalPolicy), сколько раз подряд,
        /// когда последний раз (UTC), кто был в кассе и текст сервера. Пусто — отказа не было. Операция при отказе не удаляется.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? RefusalCode { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int RefusalAttempts { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public DateTime? RefusedAtUtc { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? RefusedForUser { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? RefusalText { get; set; }
    }
}
