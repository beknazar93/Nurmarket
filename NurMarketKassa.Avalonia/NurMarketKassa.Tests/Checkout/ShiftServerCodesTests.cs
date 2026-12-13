using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;
using Xunit;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-10 (ответ Умара, уже в бою): точные ответы сервера — закрытие закрытой смены 400 code "shift_already_closed",
/// нет открытой смены 400 code "shift_closed". Касса опирается на code, а не на текст.</summary>
public sealed class ShiftServerCodesTests
{
    private static ApiException Ex(string json) =>
        new(JsonDocument.Parse(json).RootElement.GetProperty("detail").GetString()!, 400, JsonDocument.Parse(json).RootElement.Clone());

    [Fact]
    public void AlreadyClosed_ByCode()
    {
        var ex = Ex("""{"detail":"Смена уже закрыта.","code":"shift_already_closed","data":{"closed_at":"2026-12-10T10:33:53+00:00","close_reason":"auto_midnight"},"non_field_errors":["Смена уже закрыта."]}""");
        ShiftCloseRetry.ServerCode(ex).Should().Be("shift_already_closed");
        ShiftCloseRetry.HasClosedMarker(ex).Should().BeTrue();
    }

    [Fact]
    public void NoOpenShift_ByCode()
    {
        var ex = Ex("""{"detail":"У вас нет открытой смены в этой кассе. Откройте смену перед продажей.","code":"shift_closed","errors":["x"]}""");
        ShiftCloseRetry.HasClosedMarker(ex).Should().BeTrue();
    }

    [Fact]
    public void OtherCode_WithWordClosing_IsNotClosed()
    {
        // текст содержит «закрыт…», но код другой — закрытие из очереди не выкидываем
        var ex = Ex("""{"detail":"Сумма закрытия указана неверно.","code":"validation_error"}""");
        ShiftCloseRetry.HasClosedMarker(ex).Should().BeFalse();
    }

    [Fact]
    public void NoCode_FallsBackToText()
    {
        var ex = Ex("""{"detail":"Смена уже закрыта."}""");
        ShiftCloseRetry.ServerCode(ex).Should().BeNull();
        ShiftCloseRetry.HasClosedMarker(ex).Should().BeTrue();
    }
}
