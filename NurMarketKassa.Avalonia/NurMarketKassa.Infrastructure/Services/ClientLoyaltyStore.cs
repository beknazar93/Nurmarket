namespace NurMarketKassa.Services;

/// <summary>Фасад над <see cref="DatabaseService"/> для бонусной программы (AI-фичи 2026-09-04) —
/// баланс хранится ЛОКАЛЬНО на этой кассе, ключ — id клиента из NurCRM (`ClientOption.Id`), так
/// что при появлении серверного поля для баллов перенос данных будет прямолинейным (тот же ключ).</summary>
public static class ClientLoyaltyStore
{
    private static DatabaseService Db => DatabaseService.Instance;

    public static double GetBalance(string clientId) =>
        string.IsNullOrWhiteSpace(clientId) ? 0 : Db.GetClientLoyaltyBalance(clientId);

    /// <summary>delta &gt; 0 — начисление, delta &lt; 0 — списание.</summary>
    public static void AdjustBalance(string clientId, double delta)
    {
        if (string.IsNullOrWhiteSpace(clientId) || System.Math.Abs(delta) < 1e-9)
            return;

        Db.AdjustClientLoyaltyBalance(clientId, delta);
    }

    /// <summary>Запоминает чистое изменение баллов конкретной продажи, чтобы полный возврат этой
    /// продажи мог его найти и отменить (см. ReverseRemainingForSale). Вызывать сразу после
    /// AdjustBalance с тем же delta — если для продажи запись уже есть, no-op.</summary>
    public static void RecordTransaction(string saleId, string clientId, double delta)
    {
        if (string.IsNullOrWhiteSpace(saleId) || string.IsNullOrWhiteSpace(clientId) || System.Math.Abs(delta) < 1e-9)
            return;

        Db.RecordClientLoyaltyTransaction(saleId, clientId, delta);
    }

    /// <summary>Скидка чека и оплаченная бонусами часть — для отчётов смены. Вызывается
    /// после успешной оплаты; повтор для того же чека ничего не меняет.</summary>
    public static void RecordSaleAdjustment(string saleId, string? shiftId, double discountTotal, double pointsRedeemed) =>
        Db.RecordShiftSaleAdjustment(saleId, shiftId, discountTotal, pointsRedeemed);

    /// <summary>2026-12-22 (аудит №2, У-1): скидка на чек (с оплатой бонусами) по каждой из продаж — для выручки отчёта «Мясо» по истории кассы.</summary>
    public static IReadOnlyDictionary<string, double> DiscountsForSales(IReadOnlyCollection<string> saleIds) =>
        Db.GetSaleDiscounts(saleIds);

    /// <summary>Итоги по скидкам и бонусам за период (UTC).</summary>
    public static (double Discounts, double PointsRedeemed, int Receipts) AdjustmentsBetween(
        System.DateTime fromUtc, System.DateTime toUtc) =>
        Db.GetShiftAdjustmentsBetween(fromUtc, toUtc);

    /// <summary>Итоги по скидкам и бонусам конкретной смены.</summary>
    public static (double Discounts, double PointsRedeemed, int Receipts) AdjustmentsForShift(string? shiftId) =>
        Db.GetShiftAdjustmentsForShift(shiftId);

    /// <summary>2026-11-01 (Ж-08): сколько баллов по этой продаже ещё не отменено (чистое изменение): &gt; 0 — начислено и будет снято при полном возврате,
    /// &lt; 0 — списано на оплату и будет возвращено; 0 — нет записи. Только чтение (для строки «ожидаемо» в подтверждении возврата).</summary>
    public static double RemainingForSale(string saleId) =>
        string.IsNullOrWhiteSpace(saleId) ? 0 : Db.GetRemainingClientLoyaltyForSale(saleId)?.Remaining ?? 0;

    /// <summary>Отменяет весь ещё не отменённый остаток баллов, начисленных/списанных при
    /// продаже — используется при полном возврате чека. Безопасно вызывать даже если для
    /// продажи не было транзакции (лояльность была выключена, продажа без клиента) — тогда
    /// просто ничего не делает.
    /// 2026-11-29 (ответ Умара 29.11): баллы при возврате сервер считает сам — списанные при покупке возвращает клиенту (ret_redeem), начисленные за чек снимает
    /// (ret_earn), пропорционально возврату, последний возврат забирает остаток. Раньше здесь же уходила серверная операция «manual» «Возврат чека» — теперь это было бы
    /// двойное движение, поэтому на сервер отсюда больше ничего не уходит. Остаётся только ЛОКАЛЬНАЯ запись (запасной баланс без связи, строка «Бонусы клиента»
    /// в подтверждении возврата).</summary>
    public static void ReverseRemainingForSale(string saleId)
    {
        if (string.IsNullOrWhiteSpace(saleId))
            return;

        Db.ReverseRemainingClientLoyaltyForSale(saleId);
        // 2026-12-10: этот метод зовут все места полного возврата чека (онлайн, без связи, после неотвеченного ответа) — применение скидочного купона по чеку тоже возвращается. Частичный возврат сюда не доходит.
        try { CouponUseJournal.Default.ReleaseForSale(saleId); }
        catch (Exception ex) { PosLogger.Log($"Купон при полном возврате не возвращён: {ex.Message}", "WARNING"); }
    }
}
