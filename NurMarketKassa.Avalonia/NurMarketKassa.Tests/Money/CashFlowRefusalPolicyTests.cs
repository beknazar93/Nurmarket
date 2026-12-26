using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Money;

/// <summary>2026-12-26 (логи сервера, жалоба бэкенда п. 2): POST construction/cashflows/ отвечал 403 (у кассира выключено «Менять: кассы»), касса повторяла раз в минуту,
/// ~30 операций висели с 12.12. Проверяем: 403 и другие постоянные 4xx — пауза 15 мин → 1 ч → 3 ч → 6 ч (не чаще), другой сотрудник — сразу; shift_closed — сам не повторяется;
/// сеть/5xx/401/429 — как раньше; ручная отправка — всегда.</summary>
public sealed class CashFlowRefusalPolicyTests
{
    private static ApiException Api(int status, string? json = null, string message = "ошибка") =>
        new(message, status, json is null ? null : JsonDocument.Parse(json).RootElement.Clone());

    [Fact]
    public void Classify_ByStatusAndCode()
    {
        CashFlowRefusalPolicy.Classify(Api(403, """{"detail":"У вас недостаточно прав"}""")).Should().Be(CashFlowRefusal.Forbidden);
        CashFlowRefusalPolicy.Classify(Api(400, """{"code":"shift_closed","detail":"Смена закрыта"}""")).Should().Be(CashFlowRefusal.ShiftClosed);
        CashFlowRefusalPolicy.Classify(Api(400, """{"shift":["shift_closed"]}""")).Should().Be(CashFlowRefusal.ShiftClosed);
        CashFlowRefusalPolicy.Classify(Api(400, """{"code":"validation_error","amount":["bad"]}""")).Should().Be(CashFlowRefusal.Rejected);
        CashFlowRefusalPolicy.Classify(Api(404)).Should().Be(CashFlowRefusal.Rejected);
        CashFlowRefusalPolicy.Classify(Api(401)).Should().Be(CashFlowRefusal.None, "сессия — своя обработка входа");
        CashFlowRefusalPolicy.Classify(Api(429)).Should().Be(CashFlowRefusal.None);
        CashFlowRefusalPolicy.Classify(Api(502)).Should().Be(CashFlowRefusal.None);
        CashFlowRefusalPolicy.Classify(new HttpRequestException("сеть")).Should().Be(CashFlowRefusal.None);
    }

    [Fact]
    public void Forbidden_BacksOffToSixHours_NotEveryMinute()
    {
        var t0 = new DateTime(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);
        const string code = CashFlowRefusalPolicy.ForbiddenCode;

        CashFlowRefusalPolicy.ShouldTry(code, 1, t0, "u1", "u1", t0.AddMinutes(1)).Should().BeFalse("раньше повтор шёл каждую минуту");
        CashFlowRefusalPolicy.ShouldTry(code, 1, t0, "u1", "u1", t0.AddMinutes(15)).Should().BeTrue();
        CashFlowRefusalPolicy.ShouldTry(code, 2, t0, "u1", "u1", t0.AddMinutes(59)).Should().BeFalse();
        CashFlowRefusalPolicy.ShouldTry(code, 3, t0, "u1", "u1", t0.AddHours(3)).Should().BeTrue();
        CashFlowRefusalPolicy.ShouldTry(code, 30, t0, "u1", "u1", t0.AddHours(5)).Should().BeFalse("потолок — раз в 6 часов");
        CashFlowRefusalPolicy.ShouldTry(code, 30, t0, "u1", "u1", t0.AddHours(6)).Should().BeTrue();
        CashFlowRefusalPolicy.PauseAfter(100).Should().Be(TimeSpan.FromHours(6));

        CashFlowRefusalPolicy.ShouldTry(code, 5, t0, "u1", "owner", t0.AddMinutes(1)).Should().BeTrue("вошёл другой сотрудник — у него может быть право");
        CashFlowRefusalPolicy.ShouldTry(code, 5, t0, "u1", "u1", t0.AddMinutes(1), manual: true).Should().BeTrue("«Отправить» вручную паузу не ждёт");
    }

    [Fact]
    public void ShiftClosed_NeverRetriedAutomatically_OnlyByHand()
    {
        var t0 = new DateTime(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);
        const string code = CashFlowRefusalPolicy.ShiftClosedCode;
        CashFlowRefusalPolicy.ShouldTry(code, 1, t0, "u1", "u1", t0.AddDays(30)).Should().BeFalse();
        CashFlowRefusalPolicy.ShouldTry(code, 1, t0, "u1", "owner", t0.AddDays(1)).Should().BeFalse("другой вход не помогает: смена закрыта");
        CashFlowRefusalPolicy.ShouldTry(code, 1, t0, "u1", "u1", t0, manual: true).Should().BeTrue();
    }

    [Fact]
    public void NoRefusal_AlwaysTried()
    {
        CashFlowRefusalPolicy.ShouldTry(null, 0, null, null, "u1", DateTime.UtcNow).Should().BeTrue();
    }

    [Fact]
    public void Texts_NameTheMissingRight_AndSayKept()
    {
        CashFlowRefusalPolicy.ReasonText(CashFlowRefusalPolicy.ForbiddenCode).Should().NotBeNullOrWhiteSpace();
        CashFlowRefusalPolicy.ReasonText(CashFlowRefusalPolicy.ShiftClosedCode).Should().NotBeNullOrWhiteSpace();
        CashFlowRefusalPolicy.ReasonText(CashFlowRefusalPolicy.RejectedCode).Should().NotBeNullOrWhiteSpace();
        CashFlowRefusalPolicy.ReasonText(null).Should().BeNull();
        CashFlowRefusalPolicy.CodeOf(CashFlowRefusal.None).Should().BeNull();
    }
}
