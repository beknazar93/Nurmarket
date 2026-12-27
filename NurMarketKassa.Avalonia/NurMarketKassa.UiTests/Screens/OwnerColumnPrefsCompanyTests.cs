using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-28: выбор колонок владельца — по компаниям; прежний общий файл один раз переносится первой.</summary>
[Xunit.Collection("UiScenarios")]
public sealed class OwnerColumnPrefsCompanyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nm-columns-" + Guid.NewGuid().ToString("N"));
    private readonly string? _account = UserPreferences.Instance.LastDataAccountKey;

    public void Dispose()
    {
        UserPreferences.Instance.LastDataAccountKey = _account!;
        OwnerColumnPrefs.FileOverride = null;
        OwnerColumnPrefs.ResetForTests();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void Shared_file_moves_to_first_company_and_companies_are_separate()
    {
        Directory.CreateDirectory(_dir);
        var shared = Path.Combine(_dir, "owner-columns.json");
        File.WriteAllText(shared, """{"clients.list":["phone"]}""");
        OwnerColumnPrefs.FileOverride = shared;
        OwnerColumnPrefs.ResetForTests();

        UserPreferences.Instance.LastDataAccountKey = "c:first";
        OwnerColumnPrefs.IsHidden("clients.list", "phone").Should().BeTrue("старый выбор перенесён");
        File.Exists(shared).Should().BeFalse("переносится один раз");

        UserPreferences.Instance.LastDataAccountKey = "c:second";
        OwnerColumnPrefs.IsHidden("clients.list", "phone").Should().BeFalse("у другой компании свой выбор");
        OwnerColumnPrefs.SetHidden("clients.list", "bonus", true);

        UserPreferences.Instance.LastDataAccountKey = "c:first";
        OwnerColumnPrefs.IsHidden("clients.list", "phone").Should().BeTrue();
        OwnerColumnPrefs.IsHidden("clients.list", "bonus").Should().BeFalse();
    }
}
