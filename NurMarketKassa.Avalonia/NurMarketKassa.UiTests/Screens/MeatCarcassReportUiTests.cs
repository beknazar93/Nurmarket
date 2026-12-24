using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-22 (ТЗ «Туши по описанию владельца», п. 9): вкладка «По тушам» окна «Мясной отдел» на подставных данных. (1) Раскладка на 1024×600 и 1366×768 в пяти языках —
/// с данными и «по дням», без права на закупку, без модуля туш, «сервер не отдаёт по дням»: поля и подписи не налезают и не обрезаны. (2) Без права нет себестоимости и прибыли.
/// (3) Без allocations — «по дням: сервер пока не отдаёт».</summary>
[Collection("UiScenarios")]
public sealed class MeatCarcassReportUiTests
{
    private static readonly UiSize[] Sizes = [new(1024, 600), new(1366, 768)];
    private static readonly DateTime Today = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Local);
    private const int CarcassTab = 3;

    public MeatCarcassReportUiTests() => TestHost.Ensure();

    public static IEnumerable<object[]> Matrix() =>
        new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek }
            .SelectMany(l => new[] { "data", "nopurchase", "off", "nodays", "partial" }.Select(s => new object[] { s, l })); // 2026-12-22 (ревью Н-27…Н-29): «partial» — детали туши не загрузились, туша без себестоимости, не загружены чеки

    private static string Code(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", AppLanguage.English => "en", AppLanguage.Turkish => "tr", _ => "ru" };

    private static MeatCarcassDetail Carcass(string id, string number, int day, decimal price, bool open) => new(
        new MeatCarcassFigures(id, number, "Говядина — Чуйская долина, длинное название туши для проверки переноса", new DateTime(2026, 12, day), open, 212.5m, null, null, null, null, null, null, null, null, null, [], null, price),
        [
            new("p1", "Вырезка говяжья высшего сорта охлаждённая", 20m, 12.345m, 7.655m, 11_110.50m, 900m, 0m, 0.5m, 0m, 0m),
            new("p2", "Мясо на кости", 120m, 85m, 33.5m, 51_000m, 600m, 1.5m, 0m, 2m, 0m),
            new("p3", "Фарш", 40m, 38.25m, 1.75m, 19_125m, 500m, 0m, 0m, 0m, 1m),
        ]);

    private static MeatCarcassDays Days(bool seen) => seen
        ? new([
            new(new DateTime(2026, 12, 21), "ТУША-5", "Вырезка говяжья высшего сорта охлаждённая", 2.5m, 2_250m, 1_000m),
            new(new DateTime(2026, 12, 21), "ТУША-6", "Мясо на кости", 10m, 6_000m, 4_150m),
            new(new DateTime(2026, 12, 20), "ТУША-5", "Фарш", 4m, 2_000m, null),
        ], true, 14, true)
        : new([], false, 14, false);

    private static MeatCounterWindow Create(string state)
    {
        var settings = new MemoryMeatSettings();
        settings.Save(["Мясо"], MeatPresetsText.DefaultSums, MeatPresetsText.DefaultWeights);
        var canSee = state != "nopurchase";
        var input = state switch
        {
            "off" => new MeatCarcassReportInput(null),
            "partial" => new MeatCarcassReportInput([Carcass("c5", "ТУША-5", 10, 400m, true), PartsNotLoaded()]),
            "fail" => null,
            _ => new MeatCarcassReportInput([Carcass("c5", "ТУША-5", 10, 400m, true), Carcass("c6", "ТУША-6", 14, 415.5m, false)]),
        };
        var days = state == "partial" ? Days(true) with { Failed = 3 } : Days(state != "nodays");
        return new MeatCounterWindow(new MeatCounterOptions(() => true, () => canSee, settings, () => [],
            (_, _) => Task.FromResult(new MeatReportInput([], [], 0, ["Мясо"], null, canSee)), () => Today, _ => { }, null, null,
            (_, _, _) => input is null ? throw new HttpRequestException("нет связи") : Task.FromResult(input),
            (_, _, _, _, _, _) => Task.FromResult(days)));
    }

    /// <summary>2026-12-22 (ревью Н-27/Н-28): туша, чьи детали не загрузились (шапка из списка), без цены за кг и без себестоимости сервера.</summary>
    private static MeatCarcassDetail PartsNotLoaded() => MeatCarcassDetailParser.FromHead(
        new MeatCarcassFigures("c6", "ТУША-6", "Говядина — Чуйская долина, длинное название туши для проверки переноса", new DateTime(2026, 12, 14), true, 212.5m, null, 30m, 18_000m, null, 182.5m, null, null, null, null,
            [new("Вырезка говяжья высшего сорта охлаждённая", 20m, MeatZone.Pulp), new("Мясо на кости", 120m, MeatZone.Pulp)]));

    private static void Open(MeatCounterWindow window)
    {
        window.SelectedTab = CarcassTab;
        UiShot.Settle(4);
        window.LoadCarcassReportForTestsAsync().GetAwaiter().GetResult();
        window.LoadCarcassDaysForTestsAsync().GetAwaiter().GetResult();
        UiShot.Settle(6);
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public void CarcassTab_FitsWithoutOverlapOrClipping(string state, AppLanguage lang)
    {
        UiShot.Setup(UiTheme.Light, lang);
        var found = new List<string>();
        foreach (var size in Sizes)
        {
            var window = Create(state);
            try
            {
                using (UiShot.Render(window, size)) { }
                UiShot.Settle(6);
                Open(window);
                var scope = $"meat-carcass-{state}|{size.Width}x{size.Height}";
                found.AddRange(FormFieldsOverlapUiTests.FindViolations(window, scope).Select(v => v.Detail));
                found.AddRange(TextClipChecker.Find(window, scope, Code(lang)).Select(v => v.Detail));
            }
            finally
            {
                window.Close();
                UiShot.Pump();
            }
        }
        found.Should().BeEmpty("поля и подписи не налезают, текст не обрезан (" + state + ", " + Code(lang) + "):\n" + string.Join("\n", found.Take(20)));
    }

    private static List<string> Texts(Window w) => w.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();

    private static T? ByName<T>(Window w, string name) where T : Control => w.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);

    [AvaloniaFact]
    public void Shows_cost_of_each_carcass_by_its_own_price_and_days()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = Create("data");
        try
        {
            using (UiShot.Render(window, new UiSize(1366, 768))) { }
            Open(window);
            var r = window.CarcassReportForTests!;
            r.Rows.Should().HaveCount(2);
            r.Rows.Single(x => x.Head.Id == "c5").Parts.Single(p => p.Name == "Фарш").Cost.Should().Be(15_300m, "38,25 × 400");
            r.Rows.Single(x => x.Head.Id == "c6").Parts.Single(p => p.Name == "Фарш").Cost.Should().Be(15_892.88m, "38,25 × 415,5 — своя цена второй туши");
            var texts = Texts(window);
            texts.Should().Contain("Прибыль"); // 2026-12-22 (аудит 22.12, п. 1): одна прибыль туши — серверная, без «валовой»
            texts.Should().Contain(t => t.StartsWith("21.12.2026"), "день в блоке «По дням»");
            texts.Should().Contain(t => t.Contains("Туш за месяц"));
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Without_purchase_right_cost_and_profit_are_hidden_and_without_allocations_days_say_so()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = Create("nopurchase");
        try
        {
            using (UiShot.Render(window, new UiSize(1366, 768))) { }
            Open(window);
            var texts = Texts(window);
            texts.Should().NotContain("Прибыль");
            texts.Should().NotContain("Себестоимость");
            texts.Should().NotContain(t => t.Contains("себестоимость "), "ни в строках туш, ни в днях");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }

        var noDays = Create("nodays");
        try
        {
            using (UiShot.Render(noDays, new UiSize(1366, 768))) { }
            Open(noDays);
            ByName<TextBlock>(noDays, "CarcassDaysNoServer").Should().NotBeNull("allocations нет — «сервер пока не отдаёт», цифр не выдумываем");
        }
        finally
        {
            noDays.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-22 (ревью Н-27…Н-29): детали туши не загрузились — пометка вместо «0 кг»; туша без себестоимости — «≈ без N туш»; пропущенные чеки — «не загружено N чеков».</summary>
    [AvaloniaFact]
    public void Partial_data_is_marked_not_shown_as_zeros()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = Create("partial");
        try
        {
            using (UiShot.Render(window, new UiSize(1024, 600))) { }
            Open(window);
            ByName<TextBlock>(window, "CarcassPartsUnknown").Should().NotBeNull();
            ByName<TextBlock>(window, "CarcassReportWithoutCost")!.Text.Should().Contain("без 1 туш");
            ByName<TextBlock>(window, "CarcassDaysFailed")!.Text.Should().Contain("3");
            window.CarcassReportForTests!.WithoutCost.Should().Be(1);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
    /// <summary>2026-12-22 (аудит 22.12, п. 7): сбой загрузки — «Не удалось загрузить · Повторить» вместо прежних цифр, на 1024×600 без наложений; выгрузка выключена.</summary>
    [AvaloniaFact]
    public void Load_failure_shows_retry_instead_of_old_figures()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = Create("fail");
        try
        {
            using (UiShot.Render(window, new UiSize(1024, 600))) { }
            Open(window);
            ByName<Control>(window, "CarcassReportFailure").Should().NotBeNull();
            window.CarcassReportForTests.Should().BeNull();
            ByName<Button>(window, "CarcassReportExport")!.IsEnabled.Should().BeFalse();
            Texts(window).Should().NotContain(t => t.Contains("сом"), "старых сумм на экране нет");
            FormFieldsOverlapUiTests.FindViolations(window, "meat-carcass-fail|1024x600").Should().BeEmpty();
            TextClipChecker.Find(window, "meat-carcass-fail|1024x600", "ru").Should().BeEmpty();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-22 (аудит 22.12, п. 1 и 7): выгрузка «По тушам» — те же цифры, что на плитках; разбивка по товарам + строка разницы = прибыль туш.</summary>
    [AvaloniaFact]
    public void Export_has_the_same_figures_as_the_tiles()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var window = Create("data");
        try
        {
            using (UiShot.Render(window, new UiSize(1024, 600))) { }
            Open(window);
            ByName<Button>(window, "CarcassReportExport")!.IsEnabled.Should().BeTrue();
            var r = window.CarcassReportForTests!;
            var tables = window.CarcassExportTablesForTests;
            // 2026-12-23 (аудит владельца №4, п. 6): третий лист — «По дням» (загружены на вкладке), как на экране
            tables.Should().HaveCount(3);
            tables[2].Columns.First().Title.Should().Be("День");
            var main = tables[0];
            var rev = main.Columns.ToList().FindIndex(c => c.Title.StartsWith("Выручка", StringComparison.Ordinal));
            main.Rows.Sum(x => (decimal)x[rev]!).Should().Be(r.Revenue);
            var parts = tables[1];
            var pc = parts.Columns.ToList().FindIndex(c => c.Title.StartsWith("Прибыль", StringComparison.Ordinal));
            parts.Rows.Sum(x => x[pc] is decimal d ? d : 0m).Should().Be(r.Profit!.Value);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-22 (аудит 22.12, п. 7): вкладка «Отчёт» — сбой загрузки показывает «Повторить», а не цифры прошлого периода.</summary>
    [AvaloniaFact]
    public void Meat_report_failure_shows_retry()
    {
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var settings = new MemoryMeatSettings();
        settings.Save(["Мясо"], MeatPresetsText.DefaultSums, MeatPresetsText.DefaultWeights);
        var window = new MeatCounterWindow(new MeatCounterOptions(() => true, () => true, settings, () => [],
            (_, _) => throw new HttpRequestException("нет связи"), () => Today, _ => { }, null, null, null, null));
        try
        {
            using (UiShot.Render(window, new UiSize(1024, 600))) { }
            window.LoadReportForTestsAsync().GetAwaiter().GetResult();
            UiShot.Settle(6);
            ByName<Control>(window, "MeatReportFailure").Should().NotBeNull();
            ByName<Button>(window, "MeatReportExport")!.IsEnabled.Should().BeFalse();
            FormFieldsOverlapUiTests.FindViolations(window, "meat-report-fail|1024x600").Should().BeEmpty();
            TextClipChecker.Find(window, "meat-report-fail|1024x600", "ru").Should().BeEmpty();
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
