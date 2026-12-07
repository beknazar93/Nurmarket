using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-06 (владелец: «по поводу списаний добавь рядом поле итог на какую сумму было списание и создание отчётов, сверху фильтр и чекбокс спереди, чтобы можно было
/// выделить и экспортировать в Excel или в Word»): окно «История списаний» — итог по закупочной цене («—», а не 0, если цены нет), фильтр (поиск, причина, даты), флажки у строк и «выбрать все»,
/// что уйдёт в Excel/Word (отмеченные, а без отметок — все по фильтру), кнопки на месте; на 1366×768 и 1024×600, ru и ky — поля и подписи не налезают, текст не обрезан.</summary>
[Collection("UiScenarios")]
public sealed class WriteOffReportUiTests
{
    private const string Tag = "Тест1206";

    private static void Seed()
    {
        TestHost.Ensure();
        if (WriteOffHistoryStore.LoadReport(5000).Count(r => r.ProductName.StartsWith(Tag)) >= 3)
            return; // журнал общий для прогонов в одном процессе — не дублируем
        WriteOffHistoryStore.Append("rep-1", Tag + " Молоко", 2, "Подарок — к празднику", "Айгуль", 60, notify: false);
        WriteOffHistoryStore.Append("rep-2", Tag + " Хлеб", 3, "Порча — зацвёл", "Бакыт", 25, notify: false);
        WriteOffHistoryStore.Append("rep-3", Tag + " Конфеты без цены", 1.5, "Подарок", "Айгуль", null, notify: false);
    }

    private static List<CheckBox> RowChecks(Window w) =>
        w.GetVisualDescendants().OfType<CheckBox>().Where(c => Equals(c.Tag, "writeoff-row-check")).ToList();

    public static IEnumerable<object[]> Sizes() =>
        from s in new UiSize[] { new(1366, 768), new(1024, 600) }
        from l in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz }
        select new object[] { s.Width, s.Height, UiTheme.Light, l };

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task Window_FitsAndNothingOverlaps_WithFilterAndCheckboxes(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        Seed();
        await NewWindowCheck.Check(() => new WriteOffHistoryWindow(), "writeoff-report", theme, lang, new UiSize(w, h), x =>
        {
            UiDrive.Find<TextBox>(x, "SearchBox").Text = Tag; // только свои записи: журнал общий для тестов
            UiShot.Settle(6);
            RowChecks(x).Should().HaveCount(3);
            UiDrive.Click(x, UiDrive.Find<CheckBox>(x, "SelectAllBox")); // с отметками тоже ничего не налезает
            RowChecks(x).Should().OnlyContain(c => c.IsChecked == true);
            UiShot.Settle(4);
            // 2026-12-06 (живая проверка): «04.12.2026 02:36» обрезалось — дата и время в колонке видны целиком (ширина текста <= ширины, которую ему дала ячейка)
            var dateBlocks = x.GetVisualDescendants().OfType<DataGridCell>().Where(c => System.Text.RegularExpressions.Regex.IsMatch(UiDrive.TextOf(c) ?? "", @"^\d\d\.\d\d\.\d{4} \d\d:\d\d$"))
                .Select(c => c.GetVisualDescendants().OfType<TextBlock>().First()).ToList();
            dateBlocks.Should().HaveCount(3);
            foreach (var block in dateBlocks)
            {
                var probe = new TextBlock { Text = block.Text, FontSize = block.FontSize, FontFamily = block.FontFamily, FontWeight = block.FontWeight };
                probe.Measure(Avalonia.Size.Infinity);
                block.Bounds.Width.Should().BeGreaterOrEqualTo(probe.DesiredSize.Width - 0.5, $"дата «{block.Text}» целиком");
                // запас на отступы ячейки (по 12 px) и шрифт Segoe UI на настоящем ПК, где текст шире, чем в Headless
                UiDrive.Find<DataGrid>(x, "HistoryGrid").Columns[1].ActualWidth.Should().BeGreaterOrEqualTo(probe.DesiredSize.Width + 36, "колонка даты с запасом");
            }
            UiDrive.Find<Button>(x, "ExcelButton").IsEffectivelyVisible.Should().BeTrue();
            UiDrive.Find<Button>(x, "WordButton").IsEffectivelyVisible.Should().BeTrue();
            return Task.CompletedTask;
        }, sized: true);
    }

    /// <summary>2026-12-06 (живая проверка): после «Сегодня» / «7 дней» / «Этот месяц» / «Прошлый месяц» кнопка периода не оставалась выбранной — подстановка дат в поля
    /// считалась ручным вводом и снимала флажки. Теперь подстановка программой кнопку не снимает, а ручной ввод даты — снимает.</summary>
    [AvaloniaFact]
    public async Task PeriodButton_StaysSelected_AfterPick_AndManualDateReleasesIt()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Seed();
        var window = new WriteOffHistoryWindow();
        try
        {
            ServiceFormsFitUiTests.ApplyKassaScreenLimits(window, new UiSize(1366, 768));
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiShot.Settle(6);
            List<RadioButton> Chips() => window.GetVisualDescendants().OfType<RadioButton>().Where(r => Equals(r.Tag, "writeoff-period")).ToList();
            Chips().Should().HaveCount(5);
            for (var i = 1; i <= 4; i++)
            {
                UiDrive.Click(window, Chips()[i]);
                UiShot.Settle(8); // события полей дат могут прийти позже подстановки
                Chips().Select(c => c.IsChecked == true).Should().Equal(Enumerable.Range(0, 5).Select(k => k == i),
                    $"после кнопки периода {i} выбранной остаётся именно она");
            }

            // ручной ввод даты — кнопки отпускаются, фильтр по датам
            UiDrive.Find<CalendarDatePicker>(window, "DateFromPicker").SelectedDate = DateTime.Today.AddDays(-30);
            UiShot.Settle(8);
            Chips().Should().OnlyContain(c => c.IsChecked != true);

            // и снова кнопка — она выбирается, даты подставлены
            UiDrive.Click(window, Chips()[1]);
            UiShot.Settle(8);
            Chips()[1].IsChecked.Should().BeTrue();
            UiDrive.Find<CalendarDatePicker>(window, "DateFromPicker").SelectedDate.Should().Be(DateTime.Today);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task Total_FilterAndCheckboxes_DecideWhatIsExported()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        Seed();
        var window = new WriteOffHistoryWindow();
        try
        {
            ServiceFormsFitUiTests.ApplyKassaScreenLimits(window, new UiSize(1366, 768));
            using var _ = UiShot.Render(window, new UiSize(1366, 768));
            UiDrive.Find<TextBox>(window, "SearchBox").Text = Tag;
            UiShot.Settle(6);

            // итог: 2 × 60 + 3 × 25 = 195; у конфет цены нет — в итог не входят, и об этом сказано; цена названа
            var total = UiDrive.Find<TextBlock>(window, "TotalText").Text!;
            total.Should().Contain("195,00").And.Contain("закупочной цене").And.Contain("без цены: 1");
            window.ExportRows().Should().HaveCount(3, "ничего не отмечено — в файл все строки по фильтру");

            // строка без цены показывает «—», а не 0
            var rows = window.GetVisualDescendants().OfType<DataGridCell>().Select(c => UiDrive.TextOf(c)).ToList();
            rows.Should().Contain("120,00").And.Contain("75,00");
            rows.Count(t => t == "—").Should().BeGreaterOrEqualTo(2, "у строки без цены «—» и в цене, и в сумме");

            // флажок у одной строки: в файл только она; в сводке — сколько отмечено и на какую сумму
            var checks = RowChecks(window);
            checks.Should().HaveCount(3);
            UiDrive.Click(window, checks[0]);
            UiShot.Settle(4);
            window.ExportRows().Should().ContainSingle();
            UiDrive.Find<TextBlock>(window, "SummaryText").Text.Should().Contain("отмеченные (1)");
            UiDrive.Find<CheckBox>(window, "SelectAllBox").IsChecked.Should().NotBe(true);

            // «выбрать все» и снятие
            var all = UiDrive.Find<CheckBox>(window, "SelectAllBox");
            UiDrive.Click(window, all);
            UiShot.Settle(4);
            RowChecks(window).Select(c => c.IsChecked).Should().OnlyContain(c => c == true, "all=" + all.IsChecked + " enabled=" + all.IsEnabled + " vis=" + all.IsEffectivelyVisible + " bounds=" + all.Bounds);
            window.ExportRows().Should().HaveCount(3);
            UiDrive.Find<TextBlock>(window, "SummaryText").Text.Should().Contain("отмеченные (3)").And.Contain("195,00");
            UiDrive.Click(window, all);
            UiShot.Settle(4);
            RowChecks(window).Should().OnlyContain(c => c.IsChecked != true);
            UiDrive.Find<TextBlock>(window, "SummaryText").Text.Should().Contain("все по фильтру (3)");

            // причина: «Подарок» — молоко и конфеты (комментарий причины не мешает)
            var reasons = UiDrive.Find<ComboBox>(window, "ReasonBox");
            reasons.Items.Cast<object>().Select(o => o.ToString()).Should().Contain(new[] { "Подарок", "Порча" });
            reasons.SelectedItem = "Подарок";
            UiShot.Settle(4);
            window.ExportRows().Should().HaveCount(2);
            UiDrive.Find<TextBlock>(window, "TotalText").Text.Should().Contain("120,00");
            // 2026-12-06: в шапку файла идут выбранные фильтры — причина, поиск и «все по фильтру (2)»
            window.FilterLine().Should().Contain("Подарок").And.Contain("«" + Tag + "»").And.Contain("все по фильтру (2)");
            reasons.SelectedIndex = 0;
            UiShot.Settle(4);
            window.ExportRows().Should().HaveCount(3);

            // поиск: отмеченная скрытая строка в файл не идёт
            UiDrive.Click(window, RowChecks(window).First());
            UiDrive.Find<TextBox>(window, "SearchBox").Text = Tag + " Хлеб";
            UiShot.Settle(6);
            window.ExportRows().Should().HaveCount(1);
            UiDrive.Find<TextBox>(window, "SearchBox").Text = Tag;
            UiShot.Settle(6);
            RowChecks(window).ToList().ForEach(c => c.IsChecked = false); // отметка запомнена по строке — снимаем, дальше проверяем даты на всех строках
            UiShot.Settle(4);
            window.ExportRows().Should().HaveCount(3);

            // даты «с — по»: вчера и раньше записей нет; кнопки периода сбрасываются; «Всё время» возвращает всё
            var yesterday = DateTime.Today.AddDays(-1);
            UiDrive.Find<CalendarDatePicker>(window, "DateToPicker").SelectedDate = yesterday;
            UiShot.Settle(4);
            window.ExportRows().Should().BeEmpty();
            UiDrive.Find<TextBlock>(window, "EmptyText").IsVisible.Should().BeTrue();
            UiDrive.Find<TextBlock>(window, "TotalText").Text.Should().Contain("—", "список пуст — итог «—», не 0");
            window.GetVisualDescendants().OfType<RadioButton>().Where(r => Equals(r.Tag, "writeoff-period")).Should().OnlyContain(r => r.IsChecked != true);
            UiDrive.Find<CalendarDatePicker>(window, "DateToPicker").SelectedDate = DateTime.Today;
            UiDrive.Find<CalendarDatePicker>(window, "DateFromPicker").SelectedDate = DateTime.Today;
            UiShot.Settle(4);
            window.ExportRows().Should().HaveCount(3);
            window.GetVisualDescendants().OfType<RadioButton>().First(r => Equals(r.Tag, "writeoff-period")).IsChecked = true;
            UiShot.Settle(4);
            UiDrive.Find<CalendarDatePicker>(window, "DateFromPicker").SelectedDate.Should().BeNull();
            window.ExportRows().Should().HaveCount(3);
        }
        finally
        {
            window.Close();
            UiShot.Pump();
        }
    }
}
