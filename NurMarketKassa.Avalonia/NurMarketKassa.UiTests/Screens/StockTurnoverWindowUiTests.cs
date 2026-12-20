using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using SkiaSharp;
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

    /// <summary>2026-12-18: много товаров с суммами и переоценкой (шесть колонок, пять плиток); у первого товара есть разбивка по видам — для проверки малого окна.</summary>
    private static StockTurnoverReport FullReport() => new(Enumerable.Range(1, 120).Select(i =>
        new StockTurnoverRow("f" + i, "Товар номер " + i + (i == 1 ? " длинное название для проверки обрезки в таблице" : ""), "46000" + i, "шт", "Бытовая техника",
            new TurnoverSums(12, 6000.5m, 40, 20000, 34, 17000, 1112 + i, 9000.5m, 3),
            i == 1 ? [new TurnoverKind("receipt", 38, 19000), new TurnoverKind("customer_return", 2, 1000), new TurnoverKind("manual", 1, 50)] : [],
            i == 1 ? [new TurnoverKind("sale", 31, 15500), new TurnoverKind("writeoff", 3, 1500), new TurnoverKind("other", 2, 90)] : [])).ToList(),
        new TurnoverSums(1234567.5m, 20943555.5m, 45000, 22500000, 54000.25m, 18012000.5m, 1103.25m, 15515000.5m, 8.5m), true, "2026-03-01", false, 4);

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
            "full" => new StockTurnoverWindow((q, _) => Reply(FullReport(), q), Cats),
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


    private static readonly UiSize[] SmallSizes = [new(800, 560), new(900, 700), new(1024, 640), new(1100, 680), new(1366, 768)];

    public static IEnumerable<object[]> SmallMatrix() =>
        new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.Uzbek }.SelectMany(l => SmallSizes.Select(z => new object[] { z.Width, z.Height, l }));

    private static Rect InWindow(Control c, Visual root)
    {
        var tl = c.TranslatePoint(new Point(0, 0), root)!.Value;
        var br = c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), root)!.Value;
        return new Rect(tl, br);
    }

    private static double TextWidth(TextBlock t) =>
        new Avalonia.Media.FormattedText(t.Text ?? "", System.Globalization.CultureInfo.CurrentUICulture, t.FlowDirection,
            new Avalonia.Media.Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch), t.FontSize, null).Width;

    /// <summary>2026-12-18 (баг владельца: на малом окне часть скрыта): на 800×560 … 1366×768 в ru/ky/uz при многих строках и выбранной строке с разбивкой —
    /// (1) текст каждой плитки целиком внутри плитки, плитки в пределах ширины окна; (2) таблица показывает не меньше 5 строк целиком;
    /// (3) заголовок и значения последней колонки видны целиком (на узком окне — после прокрутки таблицы вбок), цифры не обрезаны «…»;
    /// (4) разбивка выбранной строки не заходит на строки таблицы.</summary>
    [AvaloniaTheory]
    [MemberData(nameof(SmallMatrix))]
    public void Small_window_hides_nothing(int w, int h, AppLanguage lang)
    {
        TestHost.Ensure();
        UiShot.Setup(UiTheme.Light, lang);
        ServerCapabilities.SetFeaturesForTests();
        var window = Create("full");
        var bad = new List<string>();
        try
        {
            var size = new UiSize(w, h);
            using (UiShot.Render(window, size)) { }
            UiShot.Settle(8);
            var grid = window.GetVisualDescendants().OfType<DataGrid>().Single();
            grid.SelectedIndex = 0; // строка с разбивкой по видам
            UiShot.Settle(8);
            var shotDir = Environment.GetEnvironmentVariable("NURMARKET_TMZ_SHOTS");
            if (!string.IsNullOrEmpty(shotDir) && ((w, h, lang) == (900, 700, AppLanguage.Russian) || (w, h, lang) == (800, 560, AppLanguage.Kyrgyz) || (w, h, lang) == (1100, 680, AppLanguage.Russian)))
            {
                using var bmp = UiShot.Render(window, size);
                using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(System.IO.Path.Combine(shotDir, $"tmz-{w}x{h}-{Code(lang)}.png"), data.ToArray());
            }
            var winRect = new Rect(0, 0, window.Bounds.Width, window.Bounds.Height);

            // (1) плитки
            var tiles = window.GetVisualDescendants().OfType<NurMarketKassa.AvaloniaHost.Views.Controls.KpiTileGrid>().Single().Children.OfType<Border>().ToList();
            tiles.Should().HaveCount(5);
            foreach (var tile in tiles)
            {
                var tr = InWindow(tile, window);
                if (tr.Right > winRect.Right + 0.5)
                    bad.Add($"плитка выходит за окно: правый край {tr.Right:0.#} > {winRect.Right:0.#}");
                foreach (var tb in tile.GetVisualDescendants().OfType<TextBlock>().Where(t => !string.IsNullOrEmpty(t.Text) && t.IsEffectivelyVisible))
                {
                    var r = InWindow(tb, window);
                    if (r.Left < tr.Left - 1 || r.Right > tr.Right + 1 || r.Top < tr.Top - 1 || r.Bottom > tr.Bottom + 1)
                        bad.Add($"плитка: строка «{tb.Text}» {r} вне плитки {tr}");
                    if (tb.TextTrimming != Avalonia.Media.TextTrimming.None && TextWidth(tb) > tb.Bounds.Width + 1)
                        bad.Add($"плитка: «{tb.Text}» обрезана многоточием");
                }
            }

            // (2) таблица: не меньше 5 строк целиком в области строк
            var presenter = (Control)grid.GetVisualDescendants().First(v => v.GetType().Name == "DataGridRowsPresenter");
            var pr = InWindow(presenter, window);
            var fullRows = grid.GetVisualDescendants().OfType<DataGridRow>().Where(r => r.IsVisible && r.Bounds.Height > 0).Select(r => InWindow(r, window))
                .Count(r => r.Top >= pr.Top - 1 && r.Bottom <= pr.Bottom + 1);
            fullRows.Should().BeGreaterThanOrEqualTo(5, $"таблица показывает ≥5 строк (область {pr.Height:0} px)");

            // (4) разбивка не заходит на строки таблицы
            var gr = InWindow(grid, window);
            var details = ((Grid)grid.Parent!).Children.OfType<Border>().Single();
            details.IsVisible.Should().BeTrue("у выбранной строки есть разбивка");
            var dr = InWindow(details, window);
            if (dr.Top < gr.Bottom - 0.5)
                bad.Add($"разбивка {dr} заходит на таблицу {gr}");
            if (dr.Intersects(pr))
                bad.Add($"разбивка {dr} пересекает строки таблицы {pr}");
            details.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text is { } x && x.Contains("Чайник") == false && x.StartsWith("Товар номер 1")).Should().BeTrue("в разбивке название товара");

            // (3) последняя колонка: при нехватке ширины таблица листается вбок
            var lastCol = grid.Columns.Last(c => c.IsVisible);
            var hBar = grid.GetVisualDescendants().OfType<ScrollBar>().FirstOrDefault(b => b.Orientation == Avalonia.Layout.Orientation.Horizontal && b.IsVisible && b.Bounds.Width > 0);
            if (hBar is not null)
            {
                grid.ScrollIntoView(((System.Collections.IList)grid.ItemsSource!)[0], lastCol);
                UiShot.Settle(6);
            }
            var vBar = grid.GetVisualDescendants().OfType<ScrollBar>().First(b => b.Orientation == Avalonia.Layout.Orientation.Vertical && b.IsVisible && b.Bounds.Width > 0);
            var visibleRight = InWindow(vBar, window).Left;
            var header = grid.GetVisualDescendants().OfType<DataGridColumnHeader>().Where(x => x.IsVisible && x.Bounds.Width > 0).OrderBy(x => InWindow(x, window).Left).Last();
            foreach (var tb in header.GetVisualDescendants().OfType<TextBlock>().Where(t => !string.IsNullOrEmpty(t.Text) && t.IsEffectivelyVisible))
            {
                var r = InWindow(tb, window);
                if (r.Right > visibleRight + 1 || TextWidth(tb) > tb.Bounds.Width + 2 && tb.TextWrapping == Avalonia.Media.TextWrapping.NoWrap)
                    bad.Add($"заголовок «{tb.Text}»: текст {TextWidth(tb):0.#} px в поле {tb.Bounds.Width:0.#} px, правый край {r.Right:0.#} > {visibleRight:0.#}");
            }
            // все числа показанных строк (не колонка «Товар»): не за полосой, не под многоточием
            foreach (var row in grid.GetVisualDescendants().OfType<DataGridRow>().Where(r => r.IsVisible && r.Bounds.Height > 0))
            {
                var cells = row.GetVisualDescendants().OfType<DataGridCell>().Where(c => c.IsVisible && c.Bounds.Width > 0).ToList();
                var lastCell = cells.LastOrDefault();
                foreach (var cell in cells.Skip(1)) // первая — «Товар» (длинное название честно сокращается, полное — в подсказке)
                {
                    var cr = InWindow(cell, window);
                    if (cr.Left < gr.Left - 1 || cr.Left > visibleRight)
                        continue; // ячейка не в видимой части — до неё доезжает прокрутка вбок
                    foreach (var tb in cell.GetVisualDescendants().OfType<TextBlock>().Where(t => !string.IsNullOrEmpty(t.Text)))
                    {
                        var r = InWindow(tb, window);
                        if (cell == lastCell && r.Right > visibleRight + 0.5)
                            bad.Add($"последняя колонка: «{tb.Text}» правый край {r.Right:0.#} > {visibleRight:0.#}");
                        if (TextWidth(tb) > tb.Bounds.Width + 1)
                            bad.Add($"ячейка «{tb.Text}» обрезана: нужно {TextWidth(tb):0.#} px, есть {tb.Bounds.Width:0.#} px");
                    }
                }
            }
            // последняя колонка досягаема: правый край колонок = конец прокручиваемой области
            var cols = grid.Columns.Where(c => c.IsVisible).Sum(c => c.ActualWidth);
            if (hBar is null && cols > gr.Width + 1)
                bad.Add($"колонки шире таблицы ({cols:0} > {gr.Width:0}), а горизонтальной полосы нет");

            // общие проверки текста окна (не налезает, не обрезан) — как на 1024/1366
            var scope = $"turnover-small|{w}x{h}";
            bad.AddRange(TextClipChecker.Find(window, scope, Code(lang)).Select(v => v.Detail));
        }
        finally
        {
            window.Close();
            UiShot.Pump();
            ServerCapabilities.ResetMemoryForTests();
        }
        bad.Should().BeEmpty($"ничего не скрыто на {w}x{h} ({Code(lang)}):\n" + string.Join("\n", bad.Take(25)));
    }

    /// <summary>2026-12-18: «×» в разбивке выбранной строки закрывает панель и снимает выбор.</summary>
    [AvaloniaFact]
    public void Details_panel_closes_with_the_cross()
    {
        TestHost.Ensure();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        ServerCapabilities.SetFeaturesForTests();
        var window = Create("full");
        try
        {
            using (UiShot.Render(window, new UiSize(1100, 680))) { }
            UiShot.Settle(8);
            var grid = window.GetVisualDescendants().OfType<DataGrid>().Single();
            var details = ((Grid)grid.Parent!).Children.OfType<Border>().Single();
            details.IsVisible.Should().BeFalse("закрыта, пока строку не выбрали");
            grid.SelectedIndex = 0;
            UiShot.Settle(6);
            details.IsVisible.Should().BeTrue();
            var close = details.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Закрыть");
            close.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            UiShot.Settle(6);
            details.IsVisible.Should().BeFalse();
            grid.SelectedItem.Should().BeNull();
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
