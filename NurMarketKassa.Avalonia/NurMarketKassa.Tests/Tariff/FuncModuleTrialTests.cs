using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Tariff;

/// <summary>2026-12-11 (ответ Умара 11.12): в users/func-modules/ поля trial_used и trial_until; min_app_version — строка из 2–4 чисел или null.</summary>
[Collection("ServerFeatures")]
public sealed class FuncModuleTrialTests : IDisposable
{
    private readonly AppLanguage _savedLanguage = UserPreferences.Instance.Language;

    public FuncModuleTrialTests() => UserPreferences.Instance.Language = AppLanguage.Russian;

    public void Dispose() => UserPreferences.Instance.Language = _savedLanguage;

    private static FuncModule Module(string fields)
    {
        using var doc = JsonDocument.Parse("{\"items\":[{\"id\":\"ai_nur\",\"enabled\":false,\"source\":\"off\"" + fields + "}]}");
        return FuncModulesSnapshot.Parse(doc.RootElement)!.Items.Single();
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.FromHours(6));

    [Fact]
    public void TrialUntilInFuture_ShowsTrialText_DdMm()
    {
        var m = Module(",\"trial_used\":true,\"trial_until\":\"2026-12-18T12:00:00+06:00\"");
        m.InTrial(Now).Should().BeTrue();
        m.TrialUsed.Should().BeTrue();
        m.TrialText(Now).Should().Be("Пробный период до " + new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.FromHours(6)).ToLocalTime().ToString("dd.MM"));
    }

    [Fact]
    public void TrialUntilInPast_OrMissing_NoTrialText_OldServerIsUnchanged()
    {
        var past = Module(",\"trial_used\":true,\"trial_until\":\"2026-12-01\"");
        past.InTrial(Now).Should().BeFalse();
        past.TrialText(Now).Should().BeNull();
        past.TrialUsed.Should().BeTrue("пробного больше нет");

        var old = Module("");
        old.TrialUsed.Should().BeFalse("старый сервер полей не шлёт");
        old.TrialUntil.Should().BeNull();
        old.TrialText(Now).Should().BeNull();

        var nulls = Module(",\"trial_used\":false,\"trial_until\":null");
        nulls.TrialUsed.Should().BeFalse();
        nulls.TrialUntil.Should().BeNull();
    }

    [Fact]
    public void TrialTexts_AreTranslated()
    {
        var until = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        var ru = FuncModule.TrialUntilText(until);
        var used = FuncModule.TrialUsedText();
        foreach (var lang in new[] { AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
        {
            UserPreferences.Instance.Language = lang;
            FuncModule.TrialUntilText(until).Should().NotBe(ru, lang.ToString());
            FuncModule.TrialUsedText().Should().NotBe(used, lang.ToString());
        }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("1.18", true)]
    [InlineData("1.19", false)]
    [InlineData("1.18.6", true)]
    [InlineData("1.18.7", false)]
    [InlineData("1.18.6.0", true)]
    [InlineData("1.17.99.5", true)]
    [InlineData("2.0.0.0", false)]
    public void MinAppVersion_TwoToFourNumbers_OrNull(string? min, bool meets)
    {
        var m = Module(min is null ? ",\"min_app_version\":null" : ",\"min_app_version\":\"" + min + "\"");
        m.MeetsMinAppVersion(new Version(1, 18, 6)).Should().Be(meets);
    }
}
