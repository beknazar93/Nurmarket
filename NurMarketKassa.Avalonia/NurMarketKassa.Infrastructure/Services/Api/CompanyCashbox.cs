using System.Net.Http;
using System.Text.Json;

namespace NurMarketKassa.Services.Api;

// 2026-12-07: сервер выбирает кассу расхода по порядку: cashbox → касса роли debt → касса переданной shift → касса открытой смены → роль expense_variable.
// Чтобы оплата поставщику «из кассы компании» не ушла в чей-то ящик смены, касса называет кассу сама: роли debt, иначе «Основная», иначе pos_main —
// туда же сервер писал такие расходы и раньше. Список касс не получен — ничего не добавляем (прежнее поведение).
public static class CompanyCashbox
{
    private sealed record Cached(NurMarketApiClient Api, string Token, string? Id, DateTime At);

    private static Cached? _cached;

    public static async Task<string?> IdAsync(NurMarketApiClient api, CancellationToken ct = default)
    {
        var token = api.AccessToken ?? "";
        if (_cached is { } c && ReferenceEquals(c.Api, api) && c.Token == token && DateTime.UtcNow - c.At < TimeSpan.FromMinutes(10))
            return c.Id;
        try
        {
            var data = await api.RequestAsync(HttpMethod.Get, "api/construction/cashboxes/", null, null, ct, TimeSpan.FromSeconds(12)).ConfigureAwait(false);
            var id = Pick(NurMarketApiClient.UnwrapList(data).ToList());
            _cached = new Cached(api, token, id, DateTime.UtcNow);
            return id;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            PosLogger.Log($"Кассы компании не получены ({ex.GetType().Name}) — кассу расхода выберет сервер.", "WARNING");
            return null;
        }
    }

    /// <summary>Нужна ли в приходе названная касса: «оплачено сразу», а ни кассы, ни смены в теле нет.</summary>
    internal static bool Needed(IDictionary<string, object?> body) =>
        body.TryGetValue("payment_type", out var pay) && pay is "cash" && !body.ContainsKey("cashbox") && !body.ContainsKey("shift");

    /// <summary>Касса расхода по входу, с которым работает касса сейчас; нет входа — null.</summary>
    internal static async Task<string?> CurrentIdAsync(CancellationToken ct) =>
        ServerLoyalty.ApiProvider?.Invoke() is { } api && !string.IsNullOrEmpty(api.AccessToken) ? await IdAsync(api, ct).ConfigureAwait(false) : null;

    internal static string? Pick(IReadOnlyList<JsonElement> rows)
    {
        static bool Role(JsonElement x, string role) =>
            string.Equals(SupplierApiService.Str(x, "role"), role, StringComparison.OrdinalIgnoreCase)
            || string.Equals(SupplierApiService.Str(x, "cashbox_role"), role, StringComparison.OrdinalIgnoreCase);

        var found = rows.Where(x => Role(x, "debt"))
            .Concat(rows.Where(x => SupplierApiService.Str(x, "name").Contains("Основн", StringComparison.OrdinalIgnoreCase)))
            .Concat(rows.Where(x => Role(x, "pos_main")))
            .Select(x => SupplierApiService.Str(x, "id"))
            .FirstOrDefault(id => id.Length > 0);
        return found;
    }
}
