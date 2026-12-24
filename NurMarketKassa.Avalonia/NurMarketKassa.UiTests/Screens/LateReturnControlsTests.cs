using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-22 (аудит №2, Б-7): возврат, подтверждённый после таймаута, уменьшает шапку «Касса:» сразу (как обычный возврат), а не ждёт следующего чтения остатка.</summary>
public sealed class LateReturnControlsTests
{
    [Fact]
    public void LateConfirmedReturn_NotesCashForHeader_LikeANormalReturn()
    {
        var shift = "late-ret-" + Guid.NewGuid().ToString("N");
        ExchangeCashCorrections.PendingServerCash(shift).Should().Be(0m);

        ReturnSaleDialog.ApplyLateConfirmedReturnControls("sale-1", "00042", amount: 300m, cash: 250m, serverCashOut: null, debtSale: false, shiftId: shift);

        ExchangeCashCorrections.PendingServerCash(shift).Should().Be(250m, "выданные наличные сервер уже вычел — шапка «Касса:» уменьшается сразу");
    }

    [Fact]
    public void LateConfirmedReturn_TakesTheSmallerServerCashOut_AndNothingForNoCash()
    {
        var shift = "late-ret-" + Guid.NewGuid().ToString("N");
        ReturnSaleDialog.ApplyLateConfirmedReturnControls("sale-2", null, amount: 300m, cash: 300m, serverCashOut: 120m, debtSale: false, shiftId: shift);
        ExchangeCashCorrections.PendingServerCash(shift).Should().Be(120m, "сервер записал выдачу меньше — вычитаем то, что он вычел");

        var other = "late-ret-" + Guid.NewGuid().ToString("N");
        ReturnSaleDialog.ApplyLateConfirmedReturnControls("sale-3", null, amount: 300m, cash: 0m, serverCashOut: null, debtSale: false, shiftId: other);
        ExchangeCashCorrections.PendingServerCash(other).Should().Be(0m, "возврат на карту — наличные не уходили");
    }
}
