using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-11-28: итог загрузки списка поставщиков. <see cref="FromCache"/> — сервер не ответил, список взят из сохранённой копии (<see cref="Snapshot"/>: время и сводки долгов).</summary>
public sealed record SuppliersLoad(List<SupplierInfo> Items, bool FromCache, SuppliersSnapshot? Snapshot)
{
    /// <summary>Когда копия получена с сервера (только если список из копии).</summary>
    public DateTimeOffset? CachedAt => FromCache ? Snapshot?.SavedAt : null;
}

/// <summary>2026-11-28 (владелец: «если интернет пропал, поставщики не грузятся»): ЕДИНАЯ политика загрузки списка поставщиков для всех окон. Список с сервера сохраняется в копию
/// (<see cref="SuppliersSnapshotStore"/>). При ЛЮБОМ сбое — нет сети, DNS/TLS, таймаут, 5xx, 408/429, 401/403, «предохранитель» чтения, сессия недействительна — если копия
/// есть, список берётся из неё сразу; ждать сеть дольше <see cref="ServerAnswerWait.ForegroundBudget"/> (8 с, «быстрая полоса» переднего плана) не нужно. Копии нет — прежнее
/// поведение: ошибка (окно показывает пустое состояние с «Повторить»), но не дольше <see cref="NoCacheBudget"/>. Отмена вызывающим (закрыли окно) копию не подставляет.</summary>
public static class SuppliersLoadPolicy
{
    /// <summary>Сколько ждём сервер, когда копии нет (первый запуск без кэша): дольше, чем при наличии копии, — на медленной связи список всё же должен загрузиться.</summary>
    public static readonly TimeSpan NoCacheBudget = TimeSpan.FromSeconds(25);

    /// <param name="fetch">Запрос списка с сервера (SupplierApiService.ListAsync и т. п.).</param>
    /// <param name="budgetForTests">Только для проверок: свой срок ожидания вместо 8 с / 25 с (null — настоящие).</param>
    public static async Task<SuppliersLoad> LoadAsync(Func<CancellationToken, Task<List<SupplierInfo>>> fetch, CancellationToken ct = default, TimeSpan? budgetForTests = null)
    {
        var snapshot = SuppliersSnapshotStore.Load();
        using var own = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            List<SupplierInfo> fresh;
            if (snapshot is null || budgetForTests is not null)
            {
                own.CancelAfter(budgetForTests ?? NoCacheBudget);
                fresh = await fetch(own.Token).ConfigureAwait(false);
            }
            else
                fresh = await ServerAnswerWait.ForegroundAsync("suppliers/list", fetch, ct).ConfigureAwait(false);
            SuppliersSnapshotStore.SaveList(fresh);
            return new SuppliersLoad(fresh, false, null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            if (snapshot is not null)
            {
                PosLogger.Log($"Поставщики: сервер не ответил ({ex.GetType().Name}) — взят сохранённый список ({snapshot.Items.Count}, от {snapshot.SavedAt:dd.MM.yyyy HH:mm}).", "WARNING");
                return new SuppliersLoad(snapshot.Items.ToList(), true, snapshot);
            }
            // Копии нет: срок вышел — понятное «сервер не ответил» (а не «Операция прервана»), остальное — как было.
            if (ex is OperationCanceledException && own.IsCancellationRequested)
                throw new TimeoutException(Tr.T("Сервер не ответил вовремя", "Сервер убагында жооп берген жок", "The server did not answer in time", "Sunucu zamanında yanıt vermedi",
                    "Server o'z vaqtida javob bermadi"), ex);
            throw;
        }
    }
}
