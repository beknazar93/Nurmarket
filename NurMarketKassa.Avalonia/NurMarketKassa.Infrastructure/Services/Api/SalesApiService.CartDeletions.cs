using System.Net.Http;
using System.Text.Json.Nodes;

namespace NurMarketKassa.Services.Api;

/// <summary>2026-12-25 (ответ бэкенда #0028a): серверный журнал удалений из чека — POST api/main/pos/cart-item-deletions/ {"items": [...], "shift"?}.
/// Для удалений без чека (корзину очистили/удалили) и для списка, из-за которого сервер отказал чеку (см. <see cref="CartDeletions"/>).
/// Защиты от повтора у адреса нет — вызывающий не повторяет. Отдельный интерфейс, как IPosQuickCheckoutApi: заглушки не обязаны его знать.</summary>
public interface IPosCartDeletionsApi
{
    Task PostCartItemDeletionsAsync(JsonObject body, TimeSpan timeout, CancellationToken ct = default);
}

public sealed partial class SalesApiService : IPosCartDeletionsApi
{
    public Task PostCartItemDeletionsAsync(JsonObject body, TimeSpan timeout, CancellationToken ct = default) =>
        _client.RequestAsync(HttpMethod.Post, "api/main/pos/cart-item-deletions/", body, null, ct, timeout);
}
