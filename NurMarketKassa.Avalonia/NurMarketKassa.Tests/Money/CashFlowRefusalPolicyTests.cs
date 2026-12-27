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

    // 2026-12-28 (аудит денег/остатков, п. 6): 400 без кода со словами already/closed/«закрыт» раньше считался «смена закрыта» — вставали все операции смены.
    [Theory]
    [InlineData("""{"source_id":["cash flow with this source id already exists."]}""", "cash flow with this source id already exists.")]
    [InlineData("""{"source_id":["Движение денег с таким source id уже существует."]}""", "ошибка")]
    [InlineData(null, "Cash flow with this source id already exists.")]
    [InlineData("""{"code":"duplicate_source_id","detail":"x"}""", "x")]
    public void DuplicateSourceId_IsAlreadyRecorded_NotShiftClosed(string? json, string message)
    {
        CashFlowRefusalPolicy.Classify(Api(400, json, message)).Should().Be(CashFlowRefusal.AlreadyRecorded, "дубликат по source_id — операция уже записана");
        CashFlowRefusalPolicy.CodeOf(CashFlowRefusal.AlreadyRecorded).Should().BeNull("это не отказ — отметки отказа нет");
    }

    [Theory]
    [InlineData("Касса закрыта")]
    [InlineData("Cashbox is closed")]
    [InlineData("Period already exists")]
    [InlineData("Сумма закрытия смены указана неверно")]
    [InlineData("Смена: сумма закрытия неверна")]
    public void NoCode_UnrelatedClosedOrAlreadyWords_AreNotShiftClosed(string text)
    {
        CashFlowRefusalPolicy.Classify(Api(400, $$"""{"detail":"{{text}}"}""", text)).Should().Be(CashFlowRefusal.Rejected, $"«{text}» — не про закрытую смену");
    }

    [Theory]
    [InlineData("Смена уже закрыта.")]
    [InlineData("Смена закрыта")]
    [InlineData("Смена не открыта. Сначала откройте смену")]
    [InlineData("У вас нет открытой смены в этой кассе.")]
    [InlineData("Shift is closed")]
    [InlineData("Shift already closed")]
    [InlineData("Shift is not open")]
    [InlineData("No open shift for this cashbox")]
    public void NoCode_ExactShiftPhrases_AreShiftClosed(string text)
    {
        CashFlowRefusalPolicy.Classify(Api(400, $$"""{"detail":"{{text}}"}""", text)).Should().Be(CashFlowRefusal.ShiftClosed);
    }

    [Theory]
    [InlineData("shift_already_closed")]
    [InlineData("already_closed")]
    [InlineData("shift_is_closed")]
    [InlineData("closed")]
    [InlineData("shift_not_open")]
    public void ShiftClosedCodes_StillRecognized(string code)
    {
        CashFlowRefusalPolicy.Classify(Api(400, $$"""{"code":"{{code}}","detail":"Операция недоступна"}""")).Should().Be(CashFlowRefusal.ShiftClosed);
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
