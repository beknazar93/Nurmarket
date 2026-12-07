using System.Reflection;
using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-06 (ТЗ «Склад лучше UMAG», волна 1 «слепая ревизия»; решение владельца): правила «кто что видит» (RevisionBlindRules), подтверждение старшего в движке ревизии
/// (кто открыл расхождения, что пересчитано после показа), настройка «Ревизия вслепую» (по умолчанию выключена, общая для касс). Запускать только tools/qa/test-safe.ps1.</summary>
public sealed class RevisionBlindRulesTests
{
    // роль × настройка → видимость

    [Theory]
    [InlineData(false, false, false)] // настройка выключена — никто не слеп
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]   // кассир при включённой настройке — слеп
    [InlineData(true, true, false)]   // владелец / администратор — видят всё
    public void IsBlindFor_SettingAndRole(bool setting, bool senior, bool blind) =>
        RevisionBlindRules.IsBlindFor(setting, senior).Should().Be(blind);

    [Theory]
    [InlineData(true, false, false, false)] // слепой кассир, старший не подтверждал — учёта нет
    [InlineData(true, false, true, true)]   // после PIN / бейджа — есть
    [InlineData(true, true, false, true)]   // старший — всегда
    [InlineData(false, false, false, true)] // настройка выключена — как раньше
    public void ShowBook_HiddenOnlyForBlindCashierUntilSeniorConfirms(bool setting, bool senior, bool revealed, bool shown) =>
        RevisionBlindRules.ShowBook(setting, senior, revealed).Should().Be(shown);

    [Theory]
    [InlineData(true, false, true, true)]   // слепой кассир, ревизия идёт — остатки на «Складе» скрыты
    [InlineData(true, false, false, false)] // ревизии нет — остатки на месте
    [InlineData(true, true, true, false)]   // старший остатки видит
    [InlineData(false, false, true, false)] // настройка выключена — не скрываем
    public void HideWarehouseStock_OnlyWhileBlindCashierHasRevision(bool setting, bool senior, bool active, bool hidden) =>
        RevisionBlindRules.HideWarehouseStock(setting, senior, active).Should().Be(hidden);

    [Theory]
    [InlineData(true, false, true)]   // старший — сразу
    [InlineData(false, true, true)]   // подтвердил PIN / бейдж — можно
    [InlineData(false, false, false)] // кассир без подтверждения — нельзя
    public void MayRevealDifferences_OnlySeniorOrAfterConfirmation(bool senior, bool confirmed, bool may) =>
        RevisionBlindRules.MayRevealDifferences(senior, confirmed).Should().Be(may);

    [Fact]
    public void MayExportDraft_BlindCashierCannotExportBookAndDifferenceColumns()
    {
        RevisionBlindRules.MayExportDraft(true, false, false).Should().BeFalse("в выгрузке есть учёт и разница");
        RevisionBlindRules.MayExportDraft(true, false, true).Should().BeTrue("после подтверждения старшего");
        RevisionBlindRules.MayExportDraft(true, true, false).Should().BeTrue();
        RevisionBlindRules.MayExportDraft(false, false, false).Should().BeTrue();
    }

    [Fact]
    public void NoteSuffix_NamesApproverAndRecount_AndIsEmptyWithoutApproval()
    {
        RevisionBlindRules.NoteSuffix(null, 3).Should().BeEmpty();
        RevisionBlindRules.NoteSuffix("  ", 0).Should().BeEmpty();
        var ru = RevisionBlindRules.NoteSuffix("Айгуль", 0);
        ru.Should().Contain("Айгуль").And.NotContain("пересчитано");
        RevisionBlindRules.NoteSuffix("Айгуль", 2).Should().Contain("пересчитано после показа: 2");
        RevisionBlindRules.NoteSuffix(new string('я', 80), 0).Length.Should().BeLessThan(90, "примечание акта короткое");
    }

    // подтверждение старшего в движке

    private static RevisionSession NewSession() => RevisionSession.Start(
        Enumerable.Range(1, 5).Select(i => new CatalogProductTileVm("p" + i, "Товар " + i, "10,00 сом", false, null) { Quantity = 10, Barcode = "46000" + i.ToString("000") }).ToList(),
        new RevisionOptions { PersistDraft = false });

    [Fact]
    public void Session_NotRevealedByDefault_AndRecountIsZero()
    {
        var s = NewSession();
        s.BlindApprovedBy.Should().BeNull("пока старший не подтвердил — расхождения скрыты");
        s.SetFact(s.Rows[0], 7);
        s.RecountedAfterReveal().Should().Be(0);
    }

    [Fact]
    public void Session_Reveal_RemembersApprover_AndCountsOnlyChangesAfterIt()
    {
        var s = NewSession();
        s.SetFact(s.Rows[0], 7);
        s.SetFact(s.Rows[1], 10);
        s.MarkDifferencesRevealed("  Бейдж: Айгуль ");
        s.BlindApprovedBy.Should().Be("Бейдж: Айгуль");
        s.RecountedAfterReveal().Should().Be(0, "после показа ещё ничего не меняли");

        s.SetFact(s.Rows[0], 10);   // исправили факт после показа расхождения
        s.SetFact(s.Rows[2], 4);    // посчитали впервые уже после показа
        s.RecountedAfterReveal().Should().Be(2);

        s.MarkDifferencesRevealed("Другой");
        s.BlindApprovedBy.Should().Be("Бейдж: Айгуль", "повторное подтверждение ничего не меняет");
        s.RecountedAfterReveal().Should().Be(2);
    }

    // настройка

    [Fact]
    public void Setting_IsOffByDefault_AndIsASharedCompanyRule()
    {
        new UserPreferences().RevisionBlind.Should().BeFalse("по умолчанию — прежний вид ревизии");
        var cloud = typeof(SettingsCloudSync);
        var company = (string[])cloud.GetField("CompanyKeys", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        company.Should().Contain("RevisionBlind", "правило магазина одинаково на всех кассах, как «слепой пересчёт наличных»");
        var noAutoFill = (HashSet<string>)cloud.GetField("NoAutoFillKeys", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        noAutoFill.Should().Contain("RevisionBlind", "обновление само не должно включать правило в облаке");
    }
}
