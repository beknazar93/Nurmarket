namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-23 (аудит №3 кассы, п. 1): «Подтвердить и добавить» (пополнение склада прямо при продаже, когда не хватает остатка) обходило правило «в минус только по PIN владельца»:
/// любой кассир проводил акт пополнения и продавал. Теперь: владелец/администратор или сотрудник с правом «Склад: редактирование» (can_edit_products) — подтверждение
/// (окно «Не хватает» + количество, как раньше); кассир без права — только по PIN владельца (та же проверка на сервере, что у старого чека и просрочки; PIN не хранится).
/// Кто разрешил — в журнал кассы и в запись «Некорректные чеки».
/// </summary>
public static class ReplenishOnSaleGate
{
    /// <summary>Кто разрешил пополнение (для журнала) или null — не разрешено. Сбой проверки PIN = отказ.</summary>
    /// <param name="seniorOrStockRight">Владелец/админ или есть право «Склад: редактирование».</param>
    /// <param name="cashier">Имя вошедшего (для журнала).</param>
    /// <param name="askOwnerPin">Вопрос PIN владельца; null — спросить нельзя (кассиру без права пополнять нельзя).</param>
    public static async Task<string?> AuthorizeAsync(bool seniorOrStockRight, string? cashier, string product, Func<Task<bool>>? askOwnerPin)
    {
        var who = string.IsNullOrWhiteSpace(cashier) ? "?" : cashier.Trim();
        if (seniorOrStockRight)
        {
            PosLogger.Log($"Пополнение при продаже «{product}»: подтвердил {who} (владелец/админ или право «Склад»).", "SECURITY");
            return who;
        }
        if (askOwnerPin is null)
        {
            PosLogger.Log($"Пополнение при продаже «{product}»: у кассира {who} нет права «Склад», PIN владельца спросить нельзя — отказ.", "SECURITY");
            return null;
        }
        var ok = false;
        try
        {
            ok = await askOwnerPin().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Пополнение при продаже «{product}»: проверка PIN владельца не удалась ({ex.GetType().Name}) — отказ.", "WARNING");
        }
        PosLogger.Log($"Пополнение при продаже «{product}»: кассир {who} без права «Склад» — PIN владельца {(ok ? "принят" : "не принят")}.", "SECURITY");
        return ok ? $"PIN владельца (кассир {who})" : null;
    }

    /// <summary>2026-12-23 (аудит №4 кассы, п. 1, Б-1): остаток товара с упаковкой хранится в ПАЧКАХ, а окно пополнения при поштучной продаже спрашивает ШТУКИ —
    /// в акт уходит штуки ÷ штук в пачке (5 шт из пачки 20 = 0,25 пачки; раньше +5 пачек = 100 шт). Без упаковки (<paramref name="piecesPerPackage"/> ≤ 0) — как есть.
    /// 3 знака — столько хранит сервер.</summary>
    public static double ToStockUnits(double quantity, double piecesPerPackage) =>
        piecesPerPackage > 0 ? Math.Round(quantity / piecesPerPackage, 3) : quantity;
}
