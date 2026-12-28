using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services.Billing;

/// <summary>2026-12-28 (бэкенд): цена ТЕКУЩЕГО тарифа именно этого магазина — GET users/billing/config/ → plans[].price_month. public/tariffs/ и
/// subscription_plan.price всегда отдают базовую цену (у «Старт Обычный» — 1 300 вместо 1 600). Нет доступа (кассир), связи или поля — null:
/// вызывающий показывает цену как раньше. Кэш 10 минут, привязан к компании.</summary>
public static class CurrentPlanPrice
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);
    private static readonly object Sync = new();
    private static (string Company, string Code, decimal Price, DateTime AtUtc)? _cached;

    private static string Company => CompanyInfoService.LastCompany is { } c ? c.Id ?? c.Name ?? "" : "";

    /// <summary>Цена из последнего ответа сервера, если она про тариф <paramref name="planCode"/> (null — про какой бы ни был текущий); иначе null.</summary>
    public static decimal? For(string? planCode)
    {
        lock (Sync)
            return _cached is { } c && c.Company == Company
                   && (string.IsNullOrWhiteSpace(planCode) || string.Equals(c.Code, planCode, StringComparison.OrdinalIgnoreCase))
                ? c.Price
                : null;
    }

    /// <summary>Перечитывает цену (не чаще раза в 10 минут без <paramref name="force"/>). Ошибки не бросает.</summary>
    public static async Task RefreshAsync(IBillingApi api, bool force = false)
    {
        var company = Company;
        lock (Sync)
            if (!force && _cached is { } c && c.Company == company && DateTime.UtcNow - c.AtUtc < CacheTtl)
                return;
        try
        {
            var config = await api.GetConfigAsync().ConfigureAwait(false);
            var plan = config.Plans.FirstOrDefault(p => string.Equals(p.Code, config.CurrentPlan, StringComparison.OrdinalIgnoreCase));
            lock (Sync)
                _cached = plan is { PriceMonth: > 0 } ? (company, plan.Code, plan.PriceMonth, DateTime.UtcNow) : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Цена текущего тарифа из billing/config не получена: {ex.Message}", "DEBUG");
        }
    }

    internal static void ResetForTests()
    {
        lock (Sync)
            _cached = null;
    }
}
