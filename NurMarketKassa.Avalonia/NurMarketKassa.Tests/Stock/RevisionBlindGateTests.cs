using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Stock;

/// <summary>2026-12-07 (аудит 07.12, дыра №8): слепая ревизия обходилась — остаток был виден на плитках и в списке главного экрана. RevisionBlindGate — общее состояние «ревизия идёт»:
/// слепому кассиру остаток на главном экране скрывается, пока подсчёт открыт или остался черновик; старшему и при выключенной настройке — не скрывается. Запускать только tools/qa/test-safe.ps1.</summary>
[Collection("RevisionDraftFile")] // та же коллекция, что у тестов черновика: Save/Delete черновика меняют общее состояние RevisionBlindGate
public sealed class RevisionBlindGateTests : IDisposable
{
    public RevisionBlindGateTests()
    {
        RevisionBlindGate.ResetForTests();
        RevisionBlindGate.NoteDraft(false); // настоящий файл черновика на этом ПК в тесте не читаем
    }

    public void Dispose() => RevisionBlindGate.ResetForTests();

    [Fact]
    public void NoRevision_NothingIsHidden()
    {
        RevisionBlindGate.HideStockOnMainScreen(settingOn: true, isSenior: false).Should().BeFalse("ревизии нет — остатки на месте");
    }

    [Fact]
    public void SessionOpen_HidesStockFromBlindCashier_ButNotFromSeniorOrWhenSettingIsOff()
    {
        RevisionBlindGate.SetSessionOpen(true);

        RevisionBlindGate.HideStockOnMainScreen(true, false).Should().BeTrue("кассир при включённой настройке, подсчёт открыт — остаток скрыт");
        RevisionBlindGate.HideStockOnMainScreen(true, true).Should().BeFalse("владелец и администратор видят всё");
        RevisionBlindGate.HideStockOnMainScreen(false, false).Should().BeFalse("настройка выключена — как раньше");

        RevisionBlindGate.SetSessionOpen(false);
        RevisionBlindGate.HideStockOnMainScreen(true, false).Should().BeFalse("подсчёт закрыт, черновика нет — остаток снова виден");
    }

    [Fact]
    public void DraftLeftBehind_KeepsStockHidden_UntilDraftIsDeleted()
    {
        RevisionBlindGate.NoteDraft(true);
        RevisionBlindGate.HideStockOnMainScreen(true, false).Should().BeTrue("подсчёт закрыт, но черновик не проведён — ревизия не закончена");

        RevisionBlindGate.NoteDraft(false);
        RevisionBlindGate.HideStockOnMainScreen(true, false).Should().BeFalse();
    }

    [Fact]
    public void Changed_IsRaised_OnlyWhenStateReallyChanges_AndOnRefresh()
    {
        var calls = 0;
        void Handler() => calls++;
        RevisionBlindGate.Changed += Handler;
        try
        {
            RevisionBlindGate.SetSessionOpen(true);
            RevisionBlindGate.SetSessionOpen(true); // то же состояние — события нет
            calls.Should().Be(1);
            RevisionBlindGate.NoteDraft(true);
            RevisionBlindGate.NoteDraft(true);
            calls.Should().Be(2);
            RevisionBlindGate.Refresh();
            calls.Should().Be(3, "после смены настройки или входа другого сотрудника каталог перечитывает состояние");
            RevisionBlindGate.SetSessionOpen(false);
            calls.Should().Be(4);
        }
        finally
        {
            RevisionBlindGate.Changed -= Handler;
        }
    }

    [Fact]
    public void FaultyHandler_DoesNotBreakTheRevision()
    {
        static void Bad() => throw new InvalidOperationException("тест");
        RevisionBlindGate.Changed += Bad;
        try
        {
            var act = () => RevisionBlindGate.SetSessionOpen(true);
            act.Should().NotThrow();
        }
        finally
        {
            RevisionBlindGate.Changed -= Bad;
        }
    }

    [Fact]
    public void CatalogStockLabels_AreMarkedForHiding_InMarkup()
    {
        // главный экран: плитка, шапка колонки и строка списка получают класс rev-stock, а стиль rev-blind делает его прозрачным
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "NurMarketKassa.Avalonia", "Views.axaml")))
            dir = dir.Parent;
        if (dir is null)
            return; // исходников рядом нет — проверка только в репозитории
        var xaml = File.ReadAllText(Path.Combine(dir.FullName, "NurMarketKassa.Avalonia", "Views.axaml", "Controls", "CatalogPanelView.axaml"));
        xaml.Should().Contain("rev-blind");
        System.Text.RegularExpressions.Regex.Matches(xaml, @"rev-stock").Count.Should().BeGreaterThanOrEqualTo(4, "стиль + плитка + шапка колонки + строка списка");
    }
}
