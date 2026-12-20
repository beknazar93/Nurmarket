using System.Globalization;
using System.Text.Json;
using NurMarketKassa.Models;

namespace NurMarketKassa.Services;

// 2026-11-05 (волна 2-Б, функция 2): живая часть «Подозрительных операций». Окна кассы сообщают сюда действия (возврат, скидка, удаление строки, убыток,
// закрытие смены с недостачей, PIN старшего); монитор по правилам решает, подозрительно ли это, пишет событие в журнал (FraudEventStore) и шлёт владельцу в Telegram.
// Всё — в фоне и без исключений наружу: подозрительность не должна мешать продаже. Выключено (FraudRules.Enabled = false) — монитор молчит, журнал не пухнет.
// Тихие часы: сообщения в это время не уходят сразу, а копятся в журнале и одним письмом уходят утром (FlushUnsentAsync — запускает дежурный программы владельца).

public static class FraudMonitor
{
    private static readonly object NotifyGate = new();
    private static readonly SemaphoreSlim FlushLock = new(1, 1);
    private static Timer? _digestTimer;

    private static string NotifiedFile => Path.Combine(AntiFraudSettingsStore.Folder, "fraud-notified.json");

    // 2026-11-06: В3 Л5-22 — замок на время «проверил, что не отправляли → отправил → отметил» общий для кассы и программы владельца на этом ПК (раньше lock был только внутри процесса:
    // обе программы могли одновременно прочитать «не отправляли» и отправить одно сообщение дважды).
    private static string SendLockPath => Path.Combine(AntiFraudSettingsStore.Folder, "fraud-send.lock");
    private static readonly TimeSpan SendLockWait = TimeSpan.FromSeconds(20);

    // ───────── что сообщают окна кассы ─────────

    /// <summary>Возврат подтверждён кассиром и уходит на сервер.</summary>
    public static void OnReturn(string? saleId, string? receiptNumber, double amount, bool hasReceipt = true)
    {
        try // 2026-11-05 (ревью волн 0–3, п. 14): как остальные методы — сбой монитора не должен мешать возврату
        {
            var r = AntiFraudSettingsStore.Current.Fraud;
            if (!AiCashControlFeature.ControlActive(r) || !FraudAnalyzer.IsReturnSuspicious(amount, hasReceipt, r)) // 2026-12-18: контроль работает и при подключённом модуле
                return;
            Report(NewEvent(!hasReceipt && r.ReturnNoReceipt ? FraudKinds.ReturnNoReceipt : FraudKinds.Return, amount, subject: ReceiptSubject(receiptNumber), saleId: saleId));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Антифрод: возврат не записан ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    /// <summary>Скидка применена (percent — процент, amount — сумма скидки в сомах, если известна).</summary>
    public static void OnDiscount(double percent, double amount, string? subject)
    {
        try // 2026-11-05 (ревью волн 0–3, п. 14): сбой монитора не должен мешать скидке
        {
            var r = AntiFraudSettingsStore.Current.Fraud;
            if (!AiCashControlFeature.ControlActive(r) || !FraudAnalyzer.IsDiscountSuspicious(percent, r))
                return;
            var e = NewEvent(FraudKinds.Discount, amount, subject: subject);
            e.Value = Math.Round(percent, 1);
            Report(e);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Антифрод: скидка не записана ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    /// <summary>2026-12-03: кассир изменил цену товара в чеке. Журнал пишется всегда (кто, когда, было, стало); в Telegram — если мониторинг включён.</summary>
    public static void OnPriceChange(string product, double oldPrice, double newPrice, bool byPin)
    {
        try
        {
            var e = NewEvent(FraudKinds.PriceChange, Math.Round(newPrice, 2), subject: product);
            e.Value = Math.Round(oldPrice, 2);
            e.Note = byPin ? Tr.T("разрешил старший по PIN", "улуу PIN менен уруксат берди", "allowed by a senior's PIN", "yetkili PIN ile izin verdi", "katta xodim PIN bilan ruxsat berdi") : null;
            PosLogger.Log($"ФРОД: {FraudText.Describe(e)}", "SECURITY");
            FraudEventStore.Append(e);
            CheckManualPriceOften(e); // 2026-12-18: «много ручных цен за смену» (модуль «ИИ-контроль кассы»)
            if (AntiFraudSettingsStore.Current.Fraud is { Enabled: true, Telegram: true })
                NotifyAsync(new[] { e }).FireAndForget("антифрод: Telegram"); // 2026-12-17
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Антифрод: изменение цены не записано ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    /// <summary>Строки убраны из чека (после записи в журнал удалений): крупные — сразу, «много за смену» — когда счётчик смены перешёл порог.</summary>
    public static void OnRemovals(IReadOnlyList<CartRemovalRecord> records)
    {
        var r = AntiFraudSettingsStore.Current.Fraud;
        if (!AiCashControlFeature.ControlActive(r) || records.Count == 0)
            return;
        var batch = records.ToList();
        _ = Task.Run(async () =>
        {
            try
            {
                var events = FraudAnalyzer.FromRemovals(batch, r).Where(e => e.Kind == FraudKinds.Removal).ToList();
                if (r.RemovalMany && batch[0].ShiftId is { Length: > 0 } shiftId)
                {
                    // Журнал удалений пишется в очереди: дождаться, чтобы счётчик смены включал и эти записи.
                    await CartRemovalLogStore.FlushAsync().ConfigureAwait(false);
                    var inShift = CartRemovalLogStore.ReadAll().Count(x => x.ShiftId == shiftId && x.Kind != CartRemovalLogStore.KindShiftClose);
                    var before = inShift - batch.Count(x => x.Kind != CartRemovalLogStore.KindShiftClose);
                    // Сообщаем один раз — в момент, когда счётчик смены перешёл порог.
                    if (before <= r.RemovalPerShift && inShift > r.RemovalPerShift)
                        events.Add(new FraudEvent
                        {
                            Id = "many|" + shiftId, At = DateTimeOffset.Now, Kind = FraudKinds.RemovalMany, Cashier = batch[0].Cashier,
                            CompanyId = batch[0].CompanyId, ShiftId = shiftId, Value = inShift,
                        });
                }
                foreach (var e in events)
                    Report(e);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Антифрод: удаление из чека не проверено ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            }
        });
    }

    /// <summary>Оплаченный чек с ценой ниже закупки (запись «Продажи в убыток»).</summary>
    public static void OnLossSale(LossSaleRecord record)
    {
        try
        {
            var r = AntiFraudSettingsStore.Current.Fraud;
            if (!AiCashControlFeature.ControlActive(r))
                return;
            foreach (var e in FraudAnalyzer.FromLoss(new[] { record }, r))
                Report(e);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Антифрод: продажа в убыток не проверена ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    /// <summary>Смена закрыта: недостача от порога — событие (формула разницы та же, что у оповещений и сводки смены).</summary>
    public static void OnShiftClosed(ShiftModel shift, decimal deposits, decimal withdrawals)
    {
        try
        {
            var r = AntiFraudSettingsStore.Current.Fraud;
            var rawDiff = ShopAlerts.ShiftDifference(shift, deposits, withdrawals);
            NoteCashMismatch(shift, rawDiff, r); // 2026-12-18: серия «наличные не сходятся» (модуль «ИИ-контроль кассы»)
            if (!AiCashControlFeature.ControlActive(r) || rawDiff is not { } diff || diff >= 0)
                return;
            var shortage = (double)(-diff);
            if (!FraudAnalyzer.IsShortageSuspicious(shortage, r))
                return;
            var e = NewEvent(FraudKinds.Shortage, shortage);
            e.Id = "short|" + shift.Id;
            e.ShiftId = shift.Id;
            if (!string.IsNullOrWhiteSpace(shift.Cashier))
                e.Cashier = shift.Cashier!;
            Report(e);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Антифрод: недостача смены не проверена ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    /// <summary>Старший ввёл PIN (ok) или не ввёл/ошибся (denied). Пишется в журнал всегда, когда включены права по действиям, — «каждое подтверждение».</summary>
    public static void OnPin(GuardAction action, double amount, bool granted, string? subject = null)
    {
        try
        {
            var e = NewEvent(granted ? FraudKinds.PinOk : FraudKinds.PinDenied, action == GuardAction.Discount ? 0 : amount, subject: action.ToString());
            if (action == GuardAction.Discount)
                e.Value = Math.Round(amount, 1); // у скидки значение — процент, а не сомы
            e.Note = subject;
            PosLogger.Log($"ФРОД: {FraudText.Describe(e)}", "SECURITY");
            FraudEventStore.Append(e);
            // В Telegram — только если включён мониторинг и отказ (подтверждение старшего — тихая запись в журнал).
            if (!granted && AntiFraudSettingsStore.Current.Fraud is { Enabled: true, Telegram: true })
                NotifyAsync(new[] { e }).FireAndForget("антифрод: Telegram"); // 2026-12-17
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Антифрод: PIN не записан ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    /// <summary>Значения <see cref="FraudEvent.Subject"/> события «защита выключена».</summary>
    public const string ProtectionGuard = "guard";
    public const string ProtectionFraud = "fraud";

    /// <summary>2026-11-06: В3 (хвост, ФМ) — защиту (PIN старшего по действиям, журнал подозрительных операций) выключили: в журнал антифрода пишется, КТО и что выключил
    /// (раньше выключатель менял файл настроек молча). В Telegram уходит, если мониторинг ещё включён (иначе — только запись в журнал).</summary>
    public static void OnProtectionOff(string protection)
    {
        try
        {
            var e = NewEvent(FraudKinds.ProtectionOff, 0, subject: protection);
            Report(e);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Антифрод: выключение защиты не записано ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    /// <summary>2026-11-05 (ревью волн 0–3, С13): смена с недостачей закрыта без PIN старшего, потому что нет связи с сервером — запись для владельца.</summary>
    public static void OnShortagePinSkipped(double shortage)
    {
        var e = NewEvent(FraudKinds.Shortage, shortage);
        e.Note = "PIN старшего не проверен — нет связи; подтвердить позже";
        Report(e);
    }

    /// <summary>2026-11-06: В12 (Л5-06, хвост) — ревизия с недостачей выше порога проведена без PIN владельца, потому что нет связи с сервером: запись в журнал антифрода
    /// (и в Telegram, если включён) — владелец увидит и проверит акт. Если связь есть и PIN отвергнут, сюда не попадаем — ревизия не проводится.</summary>
    public static void OnRevisionPinSkipped(double shortage)
    {
        try
        {
            var e = NewEvent(FraudKinds.RevisionNoPin, shortage);
            e.Note = "PIN владельца не проверен — нет связи; проверить акт ревизии";
            Report(e);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Антифрод: ревизия без PIN не записана ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    // ───────── 2026-12-18: модуль «ИИ-контроль кассы» (ТЗ 18.12, п. 3.1) ─────────
    // Пишется только при подключённом модуле (AiCashControlFeature). Событие собирается в потоке вызова (несколько присваиваний, без диска), а запись в журнал, счётчики и чтение файлов — в фоне:
    // продажа не ждёт и не замедляется. Любая ошибка — в журнал программы, наружу не уходит.

    private static string CurrentCashier() => !string.IsNullOrWhiteSpace(PosApp.CurrentUserDisplayName) ? PosApp.CurrentUserDisplayName! : PosApp.CurrentUserId ?? "";

    private static readonly object DrawerLock = new();
    private static readonly Dictionary<string, int> DrawerCounts = new();

    /// <summary>Оплата прошла (чек проведён или поставлен в очередь): счётчик чеков и выручки для нормы кассира, «продажа вне рабочего времени», «скидки одному клиенту».
    /// <paramref name="discount"/> — скидка на чек и списанные бонусы в сомах (0 — не было).</summary>
    public static void OnSaleCompleted(string? saleId, string? receipt, double total, string? clientId, double discount)
    {
        try
        {
            var r = AntiFraudSettingsStore.Current.Fraud;
            if (!AiCashControlFeature.ControlActive(r))
                return;
            var module = AiCashControlFeature.IsAvailable;
            var cashier = CurrentCashier();
            var at = DateTimeOffset.Now;
            var shift = PosApp.ActiveShiftId;
            var company = CompanyInfoService.LastCompany?.Id;
            FraudEvent? offHours = null;
            if (module && r.OffHoursSale && CashControlRules.IsOffHours(at.LocalDateTime, r.WorkFromHour, r.WorkToHour))
            {
                offHours = NewEvent(FraudKinds.OffHoursSale, total, saleId: saleId);
                offHours.Receipt = ReceiptSubject(receipt);
            }
            _ = Task.Run(() =>
            {
                try
                {
                    CashierTally.Record(cashier, total, at);
                    if (offHours is not null)
                        Report(offHours);
                    if (module && r.SameClientDiscount && !string.IsNullOrWhiteSpace(clientId) && discount > 0.005
                        && ClientDiscountWatch.Note(cashier, clientId!, saleId, discount, at, r.SameClientPerWeek) is { } e)
                    {
                        e.ShiftId = shift;
                        e.CompanyId = company;
                        Report(e);
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    PosLogger.Log($"ИИ-контроль кассы: продажа не учтена ({ex.GetType().Name}: {ex.Message}).", "WARNING");
                }
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"ИИ-контроль кассы: продажа не учтена ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    /// <summary>Возврат проведён: «возврат сразу после продажи» и «возврат наличными по чеку с оплатой картой». <paramref name="cashRefund"/> — сколько выдано наличными.</summary>
    public static void OnReturnChecks(string? saleId, string? receiptNumber, double amount, double cashRefund)
    {
        try
        {
            var r = AntiFraudSettingsStore.Current.Fraud;
            if (!AiCashControlFeature.IsAvailable || !AiCashControlFeature.ControlActive(r) || string.IsNullOrWhiteSpace(saleId) || (!r.ReturnSoon && !r.ReturnCashForCard))
                return;
            var now = DateTimeOffset.Now;
            var template = NewEvent(FraudKinds.ReturnSoon, amount, subject: ReceiptSubject(receiptNumber), saleId: saleId);
            _ = Task.Run(() =>
            {
                try
                {
                    var ledger = SaleReturnLedger.Get(saleId);
                    if (ledger is null)
                        return;
                    var soldAt = ledger.SoldAt ?? ledger.RecordedAt;
                    var minutes = (now - soldAt).TotalMinutes;
                    if (r.ReturnSoon && minutes >= 0 && minutes <= r.ReturnSoonMinutes)
                    {
                        template.Value = Math.Round(minutes);
                        template.Receipt = template.Subject;
                        Report(template);
                    }
                    var cardPaid = string.Equals(ledger.Method, "transfer", StringComparison.OrdinalIgnoreCase) || ledger.PaidNonCash > 0m && ledger.PaidCash <= 0m;
                    if (r.ReturnCashForCard && cardPaid && cashRefund > 0.005)
                    {
                        var e = NewEvent(FraudKinds.ReturnCashForCard, Math.Round(cashRefund, 2), subject: ReceiptSubject(receiptNumber), saleId: saleId);
                        e.Id = "rcc|" + saleId + "|" + now.UtcTicks.ToString(CultureInfo.InvariantCulture);
                        e.Receipt = e.Subject;
                        e.Cashier = template.Cashier;
                        Report(e);
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    PosLogger.Log($"ИИ-контроль кассы: возврат не проверен ({ex.GetType().Name}: {ex.Message}).", "WARNING");
                }
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"ИИ-контроль кассы: возврат не проверен ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    /// <summary>Оплаченный чек отменён: закрыт без отправки на сервер («Очистить неотправленные», «Некорректные чеки»). Деньги по нему уже взяты, продажи нет.</summary>
    public static void OnVoidAfterPay(string? queueId, string? reason)
    {
        try
        {
            var r = AntiFraudSettingsStore.Current.Fraud;
            if (!AiCashControlFeature.IsAvailable || !AiCashControlFeature.ControlActive(r) || !r.VoidAfterPay)
                return;
            var e = NewEvent(FraudKinds.VoidAfterPay, 0, subject: reason);
            e.Id = "void|" + queueId;
            e.Note = reason;
            _ = Task.Run(() => Report(e));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"ИИ-контроль кассы: отмена после оплаты не записана ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    /// <summary>Ящик открыт не продажей (кнопка открытия ящика). Событие — когда за смену их стало больше порога; счётчик в памяти, с началом новой смены — заново.</summary>
    public static void OnDrawerNoSale()
    {
        try
        {
            var r = AntiFraudSettingsStore.Current.Fraud;
            if (!AiCashControlFeature.IsAvailable || !AiCashControlFeature.ControlActive(r) || !r.DrawerNoSale)
                return;
            var scope = PosApp.ActiveShiftId ?? DateTime.Today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            int n;
            lock (DrawerLock)
            {
                if (DrawerCounts.Count > 20)
                    DrawerCounts.Clear();
                DrawerCounts.TryGetValue(scope, out n);
                DrawerCounts[scope] = ++n;
            }
            if (n <= r.DrawerPerShift)
                return;
            var e = NewEvent(FraudKinds.DrawerNoSale, 0);
            e.Id = "drawer|" + scope;
            e.Value = n;
            _ = Task.Run(() => Report(e));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"ИИ-контроль кассы: открытие ящика не учтено ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    /// <summary>После записи изменения цены: за эту смену ручных цен стало больше порога — одно событие на смену (счёт по журналу, в фоне).</summary>
    private static void CheckManualPriceOften(FraudEvent last)
    {
        var r = AntiFraudSettingsStore.Current.Fraud;
        if (!AiCashControlFeature.IsAvailable || !AiCashControlFeature.ControlActive(r) || !r.ManualPriceOften)
            return;
        _ = Task.Run(() =>
        {
            try
            {
                var scope = last.ShiftId ?? last.At.LocalDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                var mine = FraudEventStore.ReadAll().Where(x => x.Kind == FraudKinds.PriceChange && FraudAnalyzer.SameCashier(x.Cashier, last.Cashier)
                    && (last.ShiftId is not null ? x.ShiftId == last.ShiftId : x.At.LocalDateTime.Date == last.At.LocalDateTime.Date)).ToList();
                if (mine.Count <= r.ManualPricePerShift)
                    return;
                var e = new FraudEvent
                {
                    Id = "mpo|" + scope + "|" + FraudAnalyzer.CashierKey(last.Cashier).ToUpperInvariant(), At = last.At, Kind = FraudKinds.ManualPriceOften, Cashier = last.Cashier,
                    CompanyId = last.CompanyId, ShiftId = last.ShiftId, Value = mine.Count,
                };
                Report(e);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"ИИ-контроль кассы: ручные цены не посчитаны ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            }
        });
    }

    /// <summary>Смена закрыта: расхождение наличных (по модулю) не меньше порога — серия; при серии из N смен подряд — тревога «наличные не сходятся».</summary>
    private static void NoteCashMismatch(ShiftModel shift, decimal? diff, FraudRules r)
    {
        try
        {
            if (!AiCashControlFeature.IsAvailable || !AiCashControlFeature.ControlActive(r) || !r.CashMismatch || diff is not { } d || string.IsNullOrWhiteSpace(shift.Id))
                return;
            var gap = Math.Abs((double)d);
            var streak = CashMismatchStreak.Note(shift.Id, gap >= r.CashMismatchAmount && gap > 0);
            if (streak < r.CashMismatchSeries)
                return;
            var e = NewEvent(FraudKinds.CashMismatch, Math.Round(gap, 2));
            e.Id = "cmm|" + shift.Id;
            e.ShiftId = shift.Id;
            e.Value = streak;
            if (!string.IsNullOrWhiteSpace(shift.Cashier))
                e.Cashier = shift.Cashier!;
            Report(e);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"ИИ-контроль кассы: серия расхождений не проверена ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    /// <summary>«Важное» для мгновенного сообщения в мягком режиме (решение владельца 18.12): недостача, расхождение наличных серией, возврат без чека от порога возврата.</summary>
    internal static bool IsCritical(FraudEvent e, FraudRules r) =>
        e.Kind is FraudKinds.Shortage or FraudKinds.CashMismatch || e.Kind == FraudKinds.ReturnNoReceipt && e.Amount >= r.ReturnAmount;

    private static string DigestFile => Path.Combine(AntiFraudSettingsStore.Folder, "fraud-digest.json");

    /// <summary>Утренняя сводка владельцу: одно сообщение в день после тихих часов. С модулем «ИИ-контроль кассы» — «вчера всё спокойно» или 1–3 пункта с нормой кассира (шаблон, без ИИ);
    /// без модуля — накопленное за сутки неважное одним списком (только в мягком режиме) и только если оно есть.</summary>
    private static async Task SendMorningDigestAsync(FraudRules r, DateTime at)
    {
        try
        {
            var module = AiCashControlFeature.IsAvailable;
            if (!(r.InstantCriticalOnly || module) || at.Hour < r.QuietToHour)
                return;
            var today = at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (File.Exists(DigestFile) && (AtomicFile.ReadAllText(DigestFile) ?? "").Contains(today, StringComparison.Ordinal))
                return;
            using var crossLock = await CrossProcessLock.TryAcquireAsync(SendLockPath, SendLockWait).ConfigureAwait(false);
            if (crossLock is null)
                return;
            if (File.Exists(DigestFile) && (AtomicFile.ReadAllText(DigestFile) ?? "").Contains(today, StringComparison.Ordinal))
                return; // пока ждали замок, другая программа уже отправила
            string message;
            List<string>? ids = null;
            if (module)
            {
                var summary = CashControlSummary.Build(CashControlData.Load(r), new DateTimeOffset(at));
                message = TelegramBotService.BuildAlert(Tr.T("Контроль кассы: сводка за вчера", "Кассаны көзөмөлдөө: кечээки жыйынтык", "Till control: yesterday's summary", "Kasa kontrolü: dünün özeti", "Kassa nazorati: kechagi xulosa"), summary.Text);
            }
            else
            {
                var since = DateTimeOffset.Now.AddHours(-24);
                var list = FraudEventStore.ReadAll().Where(e => e.At >= since && FraudKinds.Weight(e.Kind) > 0 && !WasNotified(e.Id)).OrderBy(e => e.At).ToList();
                if (list.Count == 0)
                    return;
                message = BuildMessage(list);
                ids = list.Select(e => e.Id).ToList();
            }
            var error = await TelegramBotService.SendAsync(message).ConfigureAwait(false);
            if (error is not null)
            {
                PosLogger.Log($"Антифрод: утренняя сводка не ушла в Telegram ({error}).", "WARNING");
                return;
            }
            if (ids is not null)
                MarkNotified(ids);
            Directory.CreateDirectory(Path.GetDirectoryName(DigestFile)!);
            AtomicFile.WriteAllText(DigestFile, JsonSerializer.Serialize(new { Date = today }));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Антифрод: утренняя сводка не отправлена ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    // ───────── журнал и Telegram ─────────

    internal static void Report(FraudEvent e)
    {
        try
        {
            PosLogger.Log($"ФРОД: {FraudText.Describe(e)}", "SECURITY");
            FraudEventStore.Append(e);
            if (AntiFraudSettingsStore.Current.Fraud.Telegram)
                NotifyAsync(new[] { e }).FireAndForget("антифрод: Telegram"); // 2026-12-17
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Антифрод: событие не записано ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    private static FraudEvent NewEvent(string kind, double amount, string? subject = null, string? saleId = null) => new()
    {
        Kind = kind,
        Amount = amount,
        Subject = subject,
        SaleId = saleId,
        ShiftId = PosApp.ActiveShiftId,
        CompanyId = CompanyInfoService.LastCompany?.Id,
        Cashier = !string.IsNullOrWhiteSpace(PosApp.CurrentUserDisplayName) ? PosApp.CurrentUserDisplayName! : PosApp.CurrentUserId ?? "",
    };

    private static string? ReceiptSubject(string? number) => string.IsNullOrWhiteSpace(number) ? null : "№" + number.Trim().TrimStart('№');

    /// <summary>Тихие часы по настройке антифрода (через полночь тоже).</summary>
    public static bool InQuietHours(FraudRules r, DateTime now) =>
        ShopAlerts.InQuietHours(new ShopAlertRules { QuietFromHour = r.QuietFromHour, QuietToHour = r.QuietToHour }, now);

    /// <summary>Сообщение владельцу о событиях. Тихие часы, выключенный бот или Telegram — событие остаётся «не отправленным» и уйдёт позже (FlushUnsentAsync).</summary>
    private static async Task NotifyAsync(IReadOnlyList<FraudEvent> events)
    {
        try
        {
            var r = AntiFraudSettingsStore.Current.Fraud;
            if (!AiCashControlFeature.ControlActive(r) || !r.Telegram || !TelegramBotService.IsConfigured || !TariffGate.CanUseTelegramBot || InQuietHours(r, DateTime.Now))
                return;
            var fresh = events.Where(e => FraudKinds.Weight(e.Kind) > 0 && (!r.InstantCriticalOnly || IsCritical(e, r)) && !WasNotified(e.Id)).ToList(); // 2026-12-18: мягкий режим — сразу только важное
            if (fresh.Count == 0)
                return;
            using var crossLock = await CrossProcessLock.TryAcquireAsync(SendLockPath, SendLockWait).ConfigureAwait(false);
            if (crossLock is null)
                return; // другая программа сейчас отправляет — событие осталось «не сообщённым» и уйдёт позже (FlushUnsentAsync)
            fresh = fresh.Where(e => !WasNotified(e.Id)).ToList(); // пока ждали замок, другая программа могла уже отправить
            if (fresh.Count == 0)
                return;
            var error = await TelegramBotService.SendAsync(BuildMessage(fresh)).ConfigureAwait(false);
            if (error is null)
                MarkNotified(fresh.Select(e => e.Id));
            else
                PosLogger.Log($"Антифрод: сообщение в Telegram не ушло ({error}).", "WARNING");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Антифрод: сообщение в Telegram не отправлено ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    /// <summary>Текст сообщения (HTML для Telegram): заголовок и до 10 строк.</summary>
    public static string BuildMessage(IReadOnlyList<FraudEvent> events)
    {
        var title = events.Count == 1
            ? FraudText.Title(events[0].Kind)
            : Tr.T($"Подозрительные операции: {events.Count}", $"Шектүү операциялар: {events.Count}", $"Suspicious operations: {events.Count}", $"Şüpheli işlemler: {events.Count}", $"Shubhali amallar: {events.Count}");
        var lines = events.Take(10).Select(e => (events.Count == 1 ? "" : "• ") + FraudText.Describe(e));
        var tail = events.Count > 10 ? "\n…" : "";
        return TelegramBotService.BuildAlert(title, string.Join("\n", lines) + tail);
    }

    /// <summary>Отправить накопленные (за тихие часы или при обрыве связи) события за последние сутки одним сообщением. Вызывает дежурный программы владельца.</summary>
    public static async Task FlushUnsentAsync(DateTime? now = null)
    {
        if (!await FlushLock.WaitAsync(0).ConfigureAwait(false))
            return;
        try
        {
            var at = now ?? DateTime.Now;
            var r = AntiFraudSettingsStore.Current.Fraud;
            if (!AiCashControlFeature.ControlActive(r) || !r.Telegram || !TelegramBotService.IsConfigured || !TariffGate.CanUseTelegramBot || InQuietHours(r, at))
                return;
            var since = DateTimeOffset.Now.AddHours(-24);
            var list = FraudEventStore.ReadAll().Where(e => e.At >= since && FraudKinds.Weight(e.Kind) > 0 && (!r.InstantCriticalOnly || IsCritical(e, r)) && !WasNotified(e.Id)).OrderBy(e => e.At).ToList();
            await SendMorningDigestAsync(r, at).ConfigureAwait(false); // 2026-12-18: утренняя сводка — раз в день, независимо от «важных»
            if (list.Count == 0)
                return;
            using var crossLock = await CrossProcessLock.TryAcquireAsync(SendLockPath, SendLockWait).ConfigureAwait(false); // 2026-11-06: В3 Л5-22
            if (crossLock is null)
                return;
            list = list.Where(e => !WasNotified(e.Id)).ToList();
            if (list.Count == 0)
                return;
            var error = await TelegramBotService.SendAsync(BuildMessage(list)).ConfigureAwait(false);
            if (error is null)
                MarkNotified(list.Select(e => e.Id));
            else
                PosLogger.Log($"Антифрод: накопленные события не ушли в Telegram ({error}).", "WARNING");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Антифрод: накопленные события не отправлены ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
        finally
        {
            FlushLock.Release();
        }
    }

    /// <summary>Раз в 10 минут досылать накопленное (запускается из дежурного программы владельца; повторный вызов ничего не делает).</summary>
    public static void StartDigest()
    {
        lock (NotifyGate)
            _digestTimer ??= new Timer(_ => _ = FlushUnsentAsync(), null, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(10));
    }

    // ───────── «уже сообщали» (общий файл кассы и владельца) ─────────

    private static bool WasNotified(string id)
    {
        lock (NotifyGate)
            return ReadNotified().Contains(id);
    }

    private static void MarkNotified(IEnumerable<string> ids)
    {
        lock (NotifyGate)
        {
            // 2026-11-05 (Н7): порядок HashSet не гарантирован — хранится список в порядке добавления, обрезается с начала (самые старые).
            var set = ReadNotified();
            var keep = ReadNotifiedList();
            foreach (var id in ids)
                if (set.Add(id))
                    keep.Add(id);
            // Хранится не больше 2000 последних: старые события всё равно старше суток и во «Flush» не попадают.
            if (keep.Count > 2000)
                keep.RemoveRange(0, keep.Count - 2000);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(NotifiedFile)!);
                AtomicFile.WriteAllText(NotifiedFile, JsonSerializer.Serialize(keep));
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Антифрод: отметки «уже сообщили» не записаны ({ex.GetType().Name}).", "WARNING");
            }
        }
    }

    private static HashSet<string> ReadNotified() => new(ReadNotifiedList(), StringComparer.Ordinal);

    private static List<string> ReadNotifiedList()
    {
        try
        {
            if (File.Exists(NotifiedFile) && JsonSerializer.Deserialize<List<string>>(AtomicFile.ReadAllText(NotifiedFile) ?? "[]") is { } list)
                return list;
        }
        catch (Exception)
        {
            // испорченный файл — начинаем с пустого: худшее, что будет, — одно повторное сообщение
        }
        return new List<string>();
    }
}
