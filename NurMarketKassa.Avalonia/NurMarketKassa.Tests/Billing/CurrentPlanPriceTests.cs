using NurMarketKassa.Services;
using FluentAssertions;
using NurMarketKassa.Services.Billing;
using Xunit;

namespace NurMarketKassa.Tests.Billing;

/// <summary>2026-12-28 (бэкенд): цена тарифа этого магазина — billing/config plans[].price_month («Старт Обычный» 1 600), а не базовая из public/tariffs.</summary>
public sealed class CurrentPlanPriceTests : IDisposable
{
    public CurrentPlanPriceTests() => CurrentPlanPrice.ResetForTests();

    public void Dispose() => CurrentPlanPrice.ResetForTests();

    private sealed class Api(Func<BillingConfig> answer) : IBillingApi
    {
        public Task<BillingConfig> GetConfigAsync(CancellationToken ct = default) => Task.FromResult(answer());
        public Task<BillingInvoice> CreateInvoiceAsync(int months, string? planCode, string idempotencyKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<BillingInvoice> GetInvoiceAsync(string invoiceId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<BillingInvoice>> ListInvoicesAsync(string? status = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<BillingInvoice?> CancelInvoiceAsync(string invoiceId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<BillingInvoice?> TestPayAsync(string invoiceId, string result, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static BillingConfig Config() => BillingParser.ParseConfig(System.Text.Json.JsonDocument.Parse(
        """{"available":true,"current_plan":"start","plans":[{"code":"start","price_month":"1600.00"},{"code":"standard","price_month":"3600.00"}]}""").RootElement);

    [Fact]
    public async Task Price_of_current_plan_only()
    {
        CurrentPlanPrice.For("start").Should().BeNull();
        await CurrentPlanPrice.RefreshAsync(new Api(Config));
        CurrentPlanPrice.For("start").Should().Be(1600m);
        CurrentPlanPrice.For(null).Should().Be(1600m);
        CurrentPlanPrice.For("standard").Should().BeNull("тариф сменился — цена берётся как раньше");
    }

    [Fact]
    public async Task No_rights_or_no_network_leaves_old_price()
    {
        await CurrentPlanPrice.RefreshAsync(new Api(() => throw new ApiException("нет прав", 403)), force: true);
        CurrentPlanPrice.For(null).Should().BeNull();
    }
}
