using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Tariff;

/// <summary>2026-12-11 (ответ Умара 11.12): на «Старте» сервер отвечает employee_limit_reached с полем role = admin | cashier (создание, смена роли, возврат уволенного).</summary>
[Collection("ServerFeatures")]
public sealed class EmployeeLimitServerTests : IDisposable
{
    private readonly AppLanguage _savedLanguage = UserPreferences.Instance.Language;

    public EmployeeLimitServerTests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose() => UserPreferences.Instance.Language = _savedLanguage;

    private static ApiException Refusal(int status, string body) => new("srv", status, JsonDocument.Parse(body).RootElement.Clone());

    [Theory]
    [InlineData(400, """{"code":"employee_limit_reached","role":"admin","detail":"limit"}""", "admin")]
    [InlineData(403, """{"code":"employee_limit_reached","role":"cashier"}""", "cashier")]
    [InlineData(409, """{"error":{"code":"employee_limit_reached","role":"cashier"}}""", "cashier")]
    [InlineData(400, """{"code":"employee_limit_reached"}""", null)]
    public void ServerLimit_IsRecognized_WithRole(int status, string body, string? role)
    {
        var ex = Refusal(status, body);
        StartStaffLimit.IsServerLimit(ex, out var gotRole).Should().BeTrue();
        gotRole.Should().Be(role);
        EmployeeApiMessages.Describe(ex).Should().Be(StartStaffLimit.ServerLimitText());
        StartStaffLimit.ServerLimitText().Should().Contain("1 администратора").And.Contain("1 кассира").And.Contain("Стандарт").And.NotContain("Сотрудники и доступы"); // 2026-12-11: модуль лимит не снимает
    }

    [Fact]
    public void OtherRefusals_AreNotTheLimit()
    {
        StartStaffLimit.IsServerLimit(Refusal(409, """{"code":"last_admin"}"""), out _).Should().BeFalse();
        StartStaffLimit.IsServerLimit(new InvalidOperationException("x"), out _).Should().BeFalse();
        EmployeeApiMessages.Describe(Refusal(409, """{"code":"last_admin"}""")).Should().NotBe(StartStaffLimit.ServerLimitText());
    }

    [Fact]
    public void ServerLimitText_IsTranslated()
    {
        var ru = StartStaffLimit.ServerLimitText();
        foreach (var lang in new[] { AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UserPreferences.Instance.Language = lang;
            StartStaffLimit.ServerLimitText().Should().NotBe(ru, lang.ToString());
        }
    }
}
