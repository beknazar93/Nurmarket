using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services.Billing;

namespace NurMarketKassa.Tests.Billing;

/// <summary>2026-12-10 (ТЗ бэкенда 10.12: оплата подписки через ELQR в бою): разбор статусов счёта (опрос GET billing/invoices/{id}/ раз в 3 с) и даты valid_until, по которой экран «Оплачено»
/// пишет «Подписка продлена до ДД.ММ.ГГГГ». Чистая логика, сервер не нужен. Запускать только через tools/qa/test-safe.ps1.</summary>
public sealed class BillingPaidParseTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Theory]
    [InlineData("pending", BillingStatus.Pending, false)]
    [InlineData("processing", BillingStatus.Processing, false)]
    [InlineData("paid", BillingStatus.Paid, true)]
    [InlineData("PAID", BillingStatus.Paid, true)]
    [InlineData(" paid ", BillingStatus.Paid, true)]
    [InlineData("success", BillingStatus.Paid, true)]
    [InlineData("expired", BillingStatus.Expired, true)]
    [InlineData("cancelled", BillingStatus.Cancelled, true)]
    [InlineData("canceled", BillingStatus.Cancelled, true)]
    [InlineData("error", BillingStatus.Error, true)]
    [InlineData("failed", BillingStatus.Error, true)]
    [InlineData("", BillingStatus.Unknown, false)]
    [InlineData("что-то новое", BillingStatus.Unknown, false)]
    public void Status_IsParsed_AndOnlyFinalOnesStopPolling(string raw, BillingStatus expected, bool final)
    {
        var invoice = BillingParser.ParseInvoice(J("{\"invoice_id\":\"i1\",\"status\":\"" + raw + "\"}"));
        invoice.Status.Should().Be(expected);
        invoice.IsFinal.Should().Be(final, "опрос останавливается только на paid / expired / cancelled / error");
    }

    [Fact]
    public void Paid_ValidUntil_PlainDate_IsShownAsDayMonthYear()
    {
        var invoice = BillingParser.ParseInvoice(J("{\"invoice_id\":\"i1\",\"status\":\"paid\",\"valid_until\":\"2027-03-19\",\"paid_at\":\"2026-12-10T12:00:00+06:00\"}"));
        invoice.Status.Should().Be(BillingStatus.Paid);
        invoice.ValidUntil.Should().NotBeNull();
        BillingAccess.Day(invoice.ValidUntil!.Value).Should().Be("19.03.2027");
        invoice.PaidAt.Should().NotBeNull();
    }

    [Fact]
    public void Paid_ValidUntil_DateTime_KeepsTheCalendarDay()
    {
        // дата с временем без часового пояса — местное время, число не сдвигается
        var invoice = BillingParser.ParseInvoice(J("{\"invoice_id\":\"i1\",\"status\":\"paid\",\"valid_until\":\"2027-01-05T12:00:00\"}"));
        BillingAccess.Day(invoice.ValidUntil!.Value).Should().Be("05.01.2027");
    }

    [Theory]
    [InlineData("{\"invoice_id\":\"i1\",\"status\":\"paid\"}")]
    [InlineData("{\"invoice_id\":\"i1\",\"status\":\"paid\",\"valid_until\":null}")]
    [InlineData("{\"invoice_id\":\"i1\",\"status\":\"paid\",\"valid_until\":\"\"}")]
    [InlineData("{\"invoice_id\":\"i1\",\"status\":\"paid\",\"valid_until\":\"не дата\"}")]
    public void Paid_WithoutUsableValidUntil_IsNull_SoTheScreenRereadsConfig(string json)
    {
        BillingParser.ParseInvoice(J(json)).ValidUntil.Should().BeNull();
    }

    [Fact]
    public void Config_LiveAndAvailable_AllowsPayment_WithoutTestMode()
    {
        var config = BillingParser.ParseConfig(J("{\"available\":true,\"mode\":\"live\",\"bank_fee\":\"30.00\",\"valid_until\":\"2026-12-19\"}"));
        config.Available.Should().BeTrue();
        config.IsTest.Should().BeFalse();
        BillingAccess.CanPay(true, config).Should().BeTrue("сервер сказал available=true — касса показывает оплату");
        BillingAccess.CanTestPay(config, true).Should().BeFalse("в боевом режиме учебной оплаты нет");
        BillingAccess.CanPay(false, config).Should().BeFalse("без признака billing_elqr окно не открывается");
        BillingAccess.Day(config.ValidUntil!.Value).Should().Be("19.12.2026");
    }

    [Fact]
    public void AsExpired_KeepsTheInvoice_ButMarksItFinal()
    {
        var pending = BillingParser.ParseInvoice(J("{\"invoice_id\":\"i9\",\"status\":\"pending\",\"amount\":\"100.00\"}"));
        var expired = pending.AsExpired();
        expired.InvoiceId.Should().Be("i9");
        expired.Status.Should().Be(BillingStatus.Expired);
        expired.IsFinal.Should().BeTrue();
    }
}
