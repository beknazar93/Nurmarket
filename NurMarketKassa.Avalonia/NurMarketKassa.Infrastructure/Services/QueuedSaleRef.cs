namespace NurMarketKassa.Services;

/// <summary>2026-12-03 (живая проверка 1.18.2): у чека в очереди (фоновая отправка при оплате или продажа без связи) номера продажи в момент оплаты ещё нет, и всё, что
/// касса привязывает к номеру, терялось: скидка не попадала в «Скидки» отчёта смены, строки истории продаж писались без номера, баллы нельзя было отменить возвратом,
/// подсказка допродажи и «Продажи в убыток» оставались без чека. Теперь такие записи пишутся сразу под временной ссылкой «queue:&lt;id записи очереди&gt;», а когда
/// сервер принял чек — переносятся на номер продажи (<see cref="Relink"/>). Всё лежит в тех же таблицах и файлах (схема не меняется), поэтому переживает перезапуск;
/// повторный перенос ничего не задваивает.</summary>
public static class QueuedSaleRef
{
    public const string Prefix = "queue:";

    public static string Of(string entryId) => Prefix + entryId.Trim();

    public static bool IsPlaceholder(string? saleId) => saleId is not null && saleId.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    private static string EntryIdOf(string placeholder) => placeholder[Prefix.Length..];

    /// <summary>Что делать с операцией, ждущей номер продажи: wait — чек ещё в очереди; иначе saleId — номер продажи (null — номера не будет: чек закрыт без отправки
    /// или сервер номер не вернул).</summary>
    public static (bool Wait, string? SaleId) Resolve(string placeholder)
    {
        var entryId = EntryIdOf(placeholder);
        var server = OfflineOperationsStore.ServerIdOf(entryId);
        if (server is not null)
            return (false, server.Length > 0 ? server : null);
        var entry = OfflinePendingSalesStore.TryGetById(entryId);
        return (entry is { ClosedWithoutSendAt: null }, null);
    }

    /// <summary>2026-12-06 (аудит 06.12, дыра №1: бонусы отклонённого чека): чек очереди закрыт вручную БЕЗ отправки — продажи на сервере нет и не будет, поэтому начисление баллов по нему
    /// сервер получать не должен (раньше «ждущая номера» операция после закрытия уходила без чека и баллы начислялись за несуществующую продажу).</summary>
    public static bool IsDiscarded(string placeholder)
    {
        var entryId = EntryIdOf(placeholder);
        if (OfflineOperationsStore.ServerIdOf(entryId) is not null)
            return false;
        return OfflinePendingSalesStore.TryGetById(entryId) is { ClosedWithoutSendAt: not null };
    }

    /// <summary>2026-12-06: чек очереди закрыт без отправки — локально снимаем начисленные по нему баллы (запасной баланс кассы), серверные операции начисления снимает очередь бонусов
    /// (<see cref="IsDiscarded"/>). Списанные покупателем баллы не трогаем: скидка бонусами уже выдана.</summary>
    public static void Discard(string entryId)
    {
        if (string.IsNullOrWhiteSpace(entryId))
            return;
        var from = Of(entryId);
        Try("баллы закрытого чека", () =>
        {
            if (ClientLoyaltyStore.RemainingForSale(from) > 0)
                ClientLoyaltyStore.ReverseRemainingForSale(from);
        });
        Try("скидочные купоны", () => CouponUseJournal.Default.ReleaseForSale(from)); // 2026-12-10: продажи не будет — применение купона возвращается
        Task.Run(() => ServerLoyalty.FlushQueueAsync()).FireAndForget("баллы: отправка очереди"); // 2026-12-17
    }

    /// <summary>Чек очереди принят сервером — переносим всё, записанное под временной ссылкой, на номер продажи.</summary>
    public static void Relink(string entryId, string serverSaleId)
    {
        if (string.IsNullOrWhiteSpace(entryId) || string.IsNullOrWhiteSpace(serverSaleId) || IsPlaceholder(serverSaleId))
            return;
        var from = Of(entryId);
        var to = serverSaleId.Trim();
        Try("локальная база", () =>
        {
            var (soldRows, upsellCarts) = DatabaseService.Instance.RelinkQueuedSaleRef(from, to);
            foreach (var cart in upsellCarts)
                UpsellServerSync.LinkSaleLater(cart, to);
            if (soldRows > 0)
                PosDataEvents.RaiseSalesChanged();
        });
        Try("«Продажи в убыток»", () => LossSalesStore.Relink(from, to));
        Try("скидочные купоны", () => CouponUseJournal.Default.Relink(from, to)); // 2026-12-10: применение купона переезжает на номер продажи
        // серийники чека очереди записаны под самим id записи (PosCheckoutService, офлайн-чек)
        Try("журнал серийников", () => SerialJournal.Relink(entryId.Trim(), to));
        // баллы, ждущие номер продажи, теперь можно отправить
        Task.Run(() => ServerLoyalty.FlushQueueAsync()).FireAndForget("баллы: отправка очереди"); // 2026-12-17
    }

    /// <summary>Касса записала привязки уже после того, как фоновая отправка успела пройти, — переносим сразу.</summary>
    public static void RelinkIfSynced(string entryId)
    {
        if (OfflineOperationsStore.ServerIdOf(entryId) is { Length: > 0 } server)
            Relink(entryId, server);
    }

    /// <summary>При запуске: программу закрыли между отправкой чека и переносом привязок.</summary>
    public static void Reconcile()
    {
        Try("сверка при запуске", () =>
        {
            foreach (var placeholder in DatabaseService.Instance.LoadQueuedSaleRefs())
                RelinkIfSynced(EntryIdOf(placeholder));
        });
    }

    private static void Try(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) { PosLogger.Log($"Привязки чека очереди не перенесены на номер продажи ({what}): {ex.Message}", "WARNING"); }
    }
}
