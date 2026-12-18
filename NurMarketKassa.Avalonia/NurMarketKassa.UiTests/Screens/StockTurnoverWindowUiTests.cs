using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-17: окно «Отчёт по ТМЗ» (оборотная ведомость) на заглушке сервера. (1) Раскладка на 1024×640 и 1366×768 в ru, ky, uz: поля не налезают друг на друга, текст не обрезан
/// (FormFieldsOverlapUiTests.FindViolations и TextClipChecker) — и с данными, и в состоянии «сервер ещё не отдаёт отчёт». (2) Без признака сервера цифр нет, сказано честно.
/// (3) С данными видны итог и товары; отбор по поиску пересчитывает итог по показанным строкам. (4) Карточка Маркетплейса «Отчёт по ТМЗ» имеет значок и описание.</summary>
[Collection("UiScenarios")]
public sealed class StockTurnoverWindowUiTests
{
    private static readonly UiSize[] Sizes = [new(1024, 640), new(1366, 768)];

    public static IEnumerable<object[]> Matrix() =>
        new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek }.SelectMany(l => new[] { "data", "nocost", "hidden", "unsupported" }.Select(s => new object[] { s, l }));

    private static string Code(AppLanguage lang) => lang switch { AppLanguage.Kyrgyz => "ky", AppLanguage.Uzbek => "uz", AppLanguage.English => "en", AppLanguage.Turkish => "tr", _ => "ru" };

    private static StockTurnoverReport Report()
    {
        var rows = new List<StockTurnoverRow>
        {
            new("p1", "Чайник электрический Bosch TWK 3A011 серебристый, 1,7 л, длинное название для проверки обрезки", "4600001", "шт", "Бытовая техника", new TurnoverSums(12, 6000.5m, 40, 20000, 34, 17000, 18, 9000.5m),
                [new TurnoverKind("receipt", 38, 19000), new TurnoverKind("customer_return", 2, 1000)], [new TurnoverKind("sale", 31, 15500), new TurnoverKind("writeoff", 3, 1500)]),
            new("p2", "Утюг Philips", "4600002", "шт", "Бытовая техника", new TurnoverSums(0, 0, 5, 2500, 0, 0, 5, 2500, 0), [], [], NoCost: true),
            new("p3", "Мука пшеничная", "", "кг", "Продукты", new TurnoverSums(100.5m, 5025, 0, 0, 20.25m, 1012.5m, 80.25m, 4012.5m, 0), [], [new TurnoverKind("sale", 20.25m, 1012.5m), new TurnoverKind("manual", 1, 50), new TurnoverKind("other", 2, 90)], Negative: true),
        };
        // переоценка, пометки no_cost / negative и удалённые товары — как в окончательной форме ответа
        return new StockTurnoverReport(rows, new TurnoverSums(112.5m, 11025.5m, 45, 22500, 54.25m, 18012.5m, 103.25m, 15515.5m, 8.5m), true, "2026-11-14", false, 4);
    }

    /// <summary>Настоящая форма ответа сервера (17.12): только количество, без сумм и итогов; период раньше журнала — complete=false.</summary>
    private static StockTurnoverReport NoCostReport() => new(
    [
        new("p1", "Чайник электрический Bosch TWK 3A011 серебристый, 1,7 л, длинное название для проверки обрезки", "4600001", "шт", "Бытовая техника", new TurnoverSums(12, null, 40, null, 34, null, 18, null), [], []),
        new("p2", "Утюг Philips", "4600002", "шт", "Бытовая техника", new TurnoverSums(0, null, 5, null, 0, null, 5, null), [], []),
        new("p3", "p3", "", "", "", new TurnoverSums(100.5m, null, 0, null, 20.25m, null, 80.25m, null), [], []),
    ], null, false, "2026-03-01");

    /// <summary>Нет права видеть закупку (costs_hidden): все суммы null.</summary>
    private static StockTurnoverReport HiddenReport() => new(NoCostReport().Rows, null, true, "2026-11-14", true, null);

    /// <summary>2026-12-18: много товаров (как у клиента с 15 587) — появляется вертикальная полоса прокрутки; остатки с единицей «112 шт» в последней колонке.</summary>
    private static StockTurnoverReport ManyReport() => new(Enumerable.Range(1, 120).Select(i =>
        new StockTurnoverRow("m" + i, "Товар номер " + i, "46000" + i, "шт", "Бытовая техника", new TurnoverSums(12, null, 40, null, 34, null, 112 + i, null), [], [])).ToList(), null, true, "2026-01-01");

    private static readonly IReadOnlyList<PromotionRef> Categories = [new("c1", "Бытовая техника"), new("c2", "Продукты")];

    private static StockTurnoverWindow Create(string state, List<TurnoverQuery>? queries = null)
    {
        Task<IReadOnlyList<PromotionRef>> Cats(CancellationToken _) => Task.FromResult(Categories);
        Task<StockTurnoverReport?> Reply(StockTurnoverReport? r, TurnoverQuery q) { queries?.Add(q); return Task.FromResult(r); }
        return state switch
        {
            "data" => new StockTurnoverWindow((q, _) => Reply(Report(), q), Cats),
            "nocost" => new StockTurnoverWindow((q, _) => Reply(NoCostReport(), q), Cats),
            "hidden" => new StockTurnoverWindow((q, _) => Reply(HiddenReport(), q), Cats),
            "many" => new StockTurnoverWindow((q, _) => Reply(ManyReport(), q), Cats),
            _ => new StockTurnoverWindow((q, _) => Reply(null, q), Cats), // сервер ответил 404/405/501
        };
    }

    [AvaloniaTheory]
    [MemberData(nameof(Matrix))]
    public void Window_FitsWithoutOverlapOrClipping(string state, AppLanguage lang)
    {
        TestHost.Ensure();
        UiShot.Setup(UiTheme.Light, lang);
        ServerCapabilities.SetFeaturesForTests(); // признак не нужен: отчёт запрашивается всегда
        var found = new List<string>();
        try
        {
            foreach (var size in Sizes)
            {
                var window = Create(state);
                try
                {
                    using (UiShot.Render(window, size)) { }
                    UiShot.Settle(6);
                    var scope = $"turnover-{state}|{size.Width}x{size.Height}";
                    found.AddRange(FormFieldsOverlapUiTests.FindViolations(window, scope).Select(v => v.Detail));
                    found.AddRange(TextClipChecker.Find(window, scope, Code(lang)).Select(v => v.Detail));
                }
                finally
                {
                    window.Close();
                    UiShot.Pump();
                }
            }
        }
        finally
        {
            ServerCapabilities.ResetMemoryForTests();
        }
        found.Should().BeEmpty("поля и подписи не налезают, текст не обрезан (" + state + ", " + Code(lang) + "):\n" + string.Join("\n", found.Take(20)));
    }

    /// <summary>2026-12-18 (живая проверка, 15 587 товаров): последняя колонка «Остаток на конец» не должна заезжать под вертикальную полосу прокрутки («112 ш|»).
    /// Правый край текста каждой показанной ячейки последней колонки не правее левого края полосы.</summary>
    [AvaloniaTheory]
    [InlineData(1024, 640, AppLanguage.Russian)]
    [InlineData(1100, 680, AppLanguage.Russian)]
    [InlineData(1366, 768, AppLanguage.Russian)]
    [InlineData(1024, 640, AppLanguage.Kyrgyz)]
    [InlineData(1100, 680, AppLanguage.Kyrgyz)]
    [InlineData(1366, 768, AppLanguage.Kyrgyz)]
    [InlineData(1024, 640, AppLanguage.Uzbek)]
    [InlineData(1100, 680, AppLanguage.Uzbek)]
    [InlineData(1366, 768, AppLanguage.Uzbek)]
    public void Last_column_text_is_not_clipped_by_the_vertical_scrollbar(int w, int h, AppLanguage lang)
    {
        TestHost.Ensure();
        UiShot.Setup(UiTheme.Light, lang);
        ServerCapabilities.SetFeaturesForTests();
        var window = Create("many");
        try
        {
            using (UiShot.Render(window, new UiSize(w, h))) { }
            UiShot.Settle(8);
            var grid = window.GetVisualDescendants().OfType<DataGrid>().Single();
            var bar = grid.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>().FirstOrDefault(b => b.Orientation == Avalonia.Layout.Orientation.Vertical && b.IsVisible && b.Bounds.Width > 0);
            bar.Should().NotBeNull("товаров много — вертикальная полоса есть");
            var barLeft = bar!.TranslatePoint(new Point(0, 0), window)!.Value.X;
            // последняя показанная ячейка каждой строки (колонка «Переоценка» без сумм скрыта)
            var cells = grid.GetVisualDescendants().OfType<DataGridRow>().Select(r => r.GetVisualDescendants().OfType<DataGridCell>().LastOrDefault(c => c.IsVisible && c.Bounds.Width > 0)).OfType<DataGridCell>().ToList();
            cells.Should().NotBeEmpty();
            var bad = new List<string>();
            foreach (var cell in cells)
                foreach (var tb in cell.GetVisualDescendants().OfType<TextBlock>().Where(t => !string.IsNullOrEmpty(t.Text)))
                {
                    var right = tb.TranslatePoint(new Point(tb.Bounds.Width, 0), window)!.Value.X;
                    if (right > barLeft + 0.5)
                        bad.Add($"«{tb.Text}» правый край {right:0.#} > левый край полосы {barLeft:0.#}");
                }
            bad.Should().BeEmpty("текст последней колонки не под полосой прокрутки (" + w + "x" + h + ", " + Code(lang) + "):\n" + string.Join("\n", bad.Take(10)));
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    /// <summary>2026-12-18: пока грузятся страницы, в статусе «Загружаем отчёт… N из M товаров», потом — итог загрузки.</summary>
    [AvaloniaFact]
    public void Loading_shows_progress_loaded_of_total()
    {
        TestHost.Ensure();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        ServerCapabilities.SetFeaturesForTests();
        var gate = new TaskCompletionSource<StockTurnoverReport?>();
        var window = new StockTurnoverWindow(async (q, _) =>
        {
            q.Progress!(500, 1500);
            return await gate.Task;
        }, _ => Task.FromResult(Categories));
        try
        {
            using (UiShot.Render(window, Sizes[0])) { }
            UiShot.Settle(10);
            UiDrive.AllText(window).Should().Contain("Загружаем отчёт… 500 из " + 1500.ToString("N0") + " товаров");
            gate.SetResult(Report());
            UiShot.Settle(10);
            UiDrive.AllText(window).Should().NotContain("Загружаем отчёт").And.Contain("Товаров: 3");
        }
        finally
        {
            gate.TrySetResult(null);
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.Russian, "Загружаем отчёт…")]
    [InlineData(AppLanguage.Kyrgyz, "Отчёт жүктөлүүдө…")]
    [InlineData(AppLanguage.English, "Loading the report…")]
    [InlineData(AppLanguage.Turkish, "Rapor yükleniyor…")]
    [InlineData(AppLanguage.Uzbek, "Hisobot yuklanmoqda…")]
    public void ProgressText_is_localized_and_falls_back_without_total(AppLanguage lang, string head)
    {
        TestHost.Ensure();
        UiShot.Setup(UiTheme.Light, lang);
        StockTurnoverWindow.ProgressText(0, null).Should().Be(head);
        var noTotal = StockTurnoverWindow.ProgressText(500, null);
        noTotal.Should().StartWith(head + " ").And.Contain("500").And.NotContain("/").And.NotContain(" из ");
        StockTurnoverWindow.ProgressText(500, 15587).Should().StartWith(head + " ").And.Contain(15587.ToString("N0"));
    }

    [AvaloniaFact]
    public void When_server_does_not_know_the_report_says_so_and_shows_no_numbers()
    {
        TestHost.Ensure();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        ServerCapabilities.SetFeaturesForTests(); // без признака окно всё равно запрашивает отчёт
        var window = Create("unsupported");
        try
        {
            using (UiShot.Render(window, Sizes[0])) { }
            UiShot.Settle(4);
            var text = UiDrive.AllText(window);
            text.Should().Contain("Сервер ещё не отдаёт отчёт по ТМЗ — появится после обновления сервера");
            text.Should().NotContain("Утюг").And.NotContain("Итого");
            window.GetVisualDescendants().OfType<DataGrid>().Single().IsEffectivelyVisible.Should().BeFalse("таблицу не показываем — данных нет");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void With_data_shows_totals_and_search_recalculates_them_from_shown_rows()
    {
        TestHost.Ensure();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        ServerCapabilities.SetFeaturesForTests();
        var window = Create("data");
        try
        {
            using (UiShot.Render(window, Sizes[0])) { }
            UiShot.Settle(6);
            var text = UiDrive.AllText(window);
            text.Should().Contain("Товаров: 3").And.Contain("как его посчитал сервер", "итог без отбора — серверный");
            text.Should().Contain(MoneyText.Som(15515.5m), "остаток на конец по итогу сервера");

            UiDrive.Type(window, window.GetVisualDescendants().OfType<TextBox>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Поиск"), "Мука");
            UiShot.Settle(40);
            var filtered = UiDrive.AllText(window);
            filtered.Should().Contain("Товаров: 1").And.Contain("сумма показанных строк");
            filtered.Should().Contain(MoneyText.Som(4012.5m));
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Real_server_shape_shows_dashes_for_sums_quantity_only_tiles_and_incomplete_banner()
    {
        TestHost.Ensure();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        ServerCapabilities.SetFeaturesForTests();
        var window = Create("nocost");
        try
        {
            using (UiShot.Render(window, Sizes[0])) { }
            UiShot.Settle(6);
            var text = UiDrive.AllText(window);
            text.Should().Contain("Журнал движений на сервере ведётся с 01.03.2026. Остаток на начало периода до этой даты может быть неточным.");
            text.Should().Contain("—", "суммы сервер не дал");
            text.Should().NotContain(" сом", "денег нигде нет — только количество");
            text.Should().Contain("Товаров: 3");
            text.Should().Contain("Итог — сумма показанных строк", "итог — сложение серверных количеств");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Final_shape_shows_revaluation_deleted_note_and_marks()
    {
        TestHost.Ensure();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        ServerCapabilities.SetFeaturesForTests();
        var window = Create("data");
        try
        {
            using (UiShot.Render(window, Sizes[0])) { }
            UiShot.Settle(6);
            var text = UiDrive.AllText(window);
            text.Should().Contain("Переоценка", "без неё суммы не сходятся");
            text.Should().Contain("Ещё 4 удалённых товаров с движением в отчёт не вошли");
            text.Should().Contain("нет закупочной цены");
            text.Should().Contain("Журнал движений на сервере ведётся с 14.11.2026", "даже при complete=true период с 01.01 раньше журнала — плашка нужна");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void Hidden_costs_show_dashes_and_the_no_permission_note()
    {
        TestHost.Ensure();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        ServerCapabilities.SetFeaturesForTests();
        var window = Create("hidden");
        try
        {
            using (UiShot.Render(window, Sizes[0])) { }
            UiShot.Settle(6);
            var text = UiDrive.AllText(window);
            text.Should().Contain("Нет права видеть закупочные цены");
            text.Should().Contain("—");
            text.Should().NotContain(" сом");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public void With_server_flag_filters_go_to_the_server_and_totals_stay_server_side()
    {
        TestHost.Ensure();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        ServerCapabilities.SetFeaturesForTests(ServerCapabilities.StockTurnover);
        var queries = new List<TurnoverQuery>();
        var window = Create("data", queries);
        try
        {
            using (UiShot.Render(window, Sizes[0])) { }
            UiShot.Settle(8);
            queries.Should().NotBeEmpty();
            queries[0].Search.Should().BeNull();
            queries[0].OnlyMoved.Should().BeFalse();

            UiDrive.Type(window, window.GetVisualDescendants().OfType<TextBox>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Поиск"), "Мука");
            LayoutStabilityProbe.RunLoopFor(1200); // 2026-12-17: таймер задержки поиска в Headless идёт только внутри цикла диспетчера
            UiShot.Settle(10);
            queries.Last().Search.Should().Be("Мука", "поиск уходит на сервер, чтобы итог был серверным");
            UiDrive.AllText(window).Should().Contain("как его посчитал сервер", "касса строки не отсеивала — итог серверный");
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            ServerCapabilities.ResetMemoryForTests();
        }
    }

    [AvaloniaFact]
    public void Marketplace_card_has_own_icon_and_description()
    {
        TestHost.Ensure();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var card = new LocalMarketplaceCatalogSource(_ => { }).GetItems().Single(i => i.Id == "module:" + MarketplaceFeatureCards.StockTurnover);
        card.IconKey.Should().Be("chart-line").And.NotBe("puzzle-outline");
        card.Title.Should().Contain("ТМЗ");
        card.ShortDescription.Should().NotBeNullOrWhiteSpace();
        card.LongDescription.Length.Should().BeGreaterThan(80);
        card.HowTo.Should().HaveCountGreaterThanOrEqualTo(2);
        card.Primary.Should().NotBeNull();
        card.Price.Should().BeNull();
    }
}
