using FluentAssertions;
using NurMarketKassa.Services;
using Xunit;

namespace NurMarketKassa.Tests.Lifecycle;

/// <summary>2026-12-11 (аудит Android 11.12, п. 4.1, 5.4, 7.2): оплата дожидается фоновых проверок запуска (вход при быстром автовходе, сверка смены);
/// отказ сервера во входе останавливает оплату; опрос ленты при открытом чеке реже на слабом Android.</summary>
[Collection("SessionExpiry")]
public sealed class PaymentStartupGateTests : IDisposable
{
    public PaymentStartupGateTests()
    {
        SessionExpiryMonitor.ResetForTests();
        PaymentStartupGate.ResetForTests();
    }

    public void Dispose()
    {
        SessionExpiryMonitor.ResetForTests();
        PaymentStartupGate.ResetForTests();
    }

    [Fact]
    public async Task Payment_waits_for_the_running_session_check_when_online()
    {
        var check = new TaskCompletionSource();
        PaymentStartupGate.TrackSessionValidation(check.Task);

        var pay = PaymentStartupGate.BeforePaymentAsync(online: true);
        await Task.Delay(300);
        pay.IsCompleted.Should().BeFalse("пока сервер проверяет вход, оплата ждёт");

        check.SetResult();
        (await pay.WaitAsync(TimeSpan.FromSeconds(2))).Should().BeNull("вход подтверждён — оплата идёт");
    }

    [Fact]
    public async Task Payment_does_not_wait_for_the_session_check_without_network()
    {
        PaymentStartupGate.TrackSessionValidation(new TaskCompletionSource().Task);
        var pay = PaymentStartupGate.BeforePaymentAsync(online: false);
        (await pay.WaitAsync(TimeSpan.FromSeconds(1))).Should().BeNull("без связи проверка не завершится по существу — офлайн-продажа как раньше");
    }

    [Fact]
    public async Task Payment_waits_no_longer_than_the_limit()
    {
        PaymentStartupGate.SessionWaitLimit = TimeSpan.FromMilliseconds(200);
        PaymentStartupGate.TrackSessionValidation(new TaskCompletionSource().Task);
        var started = DateTime.UtcNow;
        (await PaymentStartupGate.BeforePaymentAsync(online: true)).Should().BeNull();
        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Rejected_session_stops_the_payment_until_login_again()
    {
        var check = new TaskCompletionSource();
        PaymentStartupGate.TrackSessionValidation(check.Task);
        var pay = PaymentStartupGate.BeforePaymentAsync(online: true);
        SessionExpiryMonitor.Report("тест: сервер отклонил вход");
        PaymentStartupGate.MarkSessionRejected();
        check.SetResult();

        (await pay).Should().NotBeNullOrWhiteSpace("заблокированный на сервере кассир не проводит чек");

        SessionExpiryMonitor.Reset(); // кассир вошёл заново
        (await PaymentStartupGate.BeforePaymentAsync(online: true)).Should().BeNull();
    }

    [Fact]
    public async Task Payment_waits_for_the_background_shift_refresh()
    {
        var refresh = new TaskCompletionSource();
        PaymentStartupGate.TrackShiftRefresh(refresh.Task);
        var pay = PaymentStartupGate.BeforePaymentAsync(online: true);
        await Task.Delay(300);
        pay.IsCompleted.Should().BeFalse("окно открыто по сохранённой смене — оплата ждёт итог сверки");
        refresh.SetResult();
        (await pay.WaitAsync(TimeSpan.FromSeconds(2))).Should().BeNull();
    }

    [Theory]
    [InlineData(0L, false, 3)]                       // Windows/Linux — память не известна: как было
    [InlineData(8L * 1024, false, 3)]                // 8 ГБ — как было
    [InlineData(2900L, false, 10)]                   // < 3 ГБ — 10 с
    [InlineData(2048L, false, 10)]                   // 2 ГБ без «Слабого устройства» — 10 с
    [InlineData(2048L, true, 15)]                    // 2 ГБ, «Слабое устройство» — 15 с
    [InlineData(1024L, true, 15)]                    // Sunmi T2 Mini 1 ГБ — 15 с
    public void Open_check_feed_interval_by_device_memory(long ramMb, bool lowPerf, int seconds) =>
        SyncCenter.OpenCheckFeedInterval(ramMb * 1024 * 1024, lowPerf).Should().Be(TimeSpan.FromSeconds(seconds));
}
