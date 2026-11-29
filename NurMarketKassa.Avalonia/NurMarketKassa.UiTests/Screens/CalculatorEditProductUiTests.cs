using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-27 (просьба владельца: «в калькуляции сразу редактировать товары при нажатии»): «Калькуляция → Проверка цен» — клик или Enter по строке товара
/// открывает редактор товара (карточку «Склада») с нужным id; после сохранения строка и итоги склада пересчитываются; без права «Склад: редактирование» редактор не открывается.
/// Сам диалог карточки подменён (ProductEditorOverride), товары лежат во временной базе теста.</summary>
[Collection("UiScenarios")]
public sealed class CalculatorEditProductUiTests : IDisposable
{
    private const string Id = "calc-edit-1";
    private const string Name = "Калькуляция-тест товар";

    public CalculatorEditProductUiTests()
    {
        TestHost.Ensure();
        UiFake.Reset();
        Seed(price: 100, cost: 50, qty: 2);
    }

    public void Dispose() => LocalProductRepository.Instance.DeleteProduct(Id);

    private static void Seed(double price, double cost, double qty) =>
        LocalProductRepository.Instance.UpsertFromTiles([new CatalogProductTileVm(Id, Name, price.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " сом", false)
        {
            Barcode = "4600000077001", Unit = "шт", Quantity = qty, PurchasePrice = cost,
        }]);

    // Полная загрузка каталога в WarmAsync заменяет товары базы серверными — свой товар кладём после неё.
    private static async Task Prepare()
    {
        await TestHost.WarmAsync();
        Seed(price: 100, cost: 50, qty: 2);
    }

    private static (CalculatorWindow Window, DataGrid Grid) OpenAudit(int w = 1024, int h = 768)
    {
        var calc = new CalculatorWindow { Width = w, Height = h };
        calc.Show();
        UiShot.Settle(4, 20);
        UiDrive.Click(calc, UiDrive.Find<Button>(calc, "TabAuditButton"));
        UiDrive.Find<TextBox>(calc, "AuditSearchBox").Text = Name; // только наш товар
        UiShot.Settle(4, 20);
        return (calc, UiDrive.Find<DataGrid>(calc, "AuditGrid"));
    }

    private static DataGridRow RowOf(DataGrid grid) =>
        grid.GetVisualDescendants().OfType<DataGridRow>().FirstOrDefault(r => r.DataContext is CalculatorWindow.AuditRow { ProductId: Id })
        ?? throw new InvalidOperationException("Строка товара в «Проверке цен» не найдена");

    [AvaloniaFact]
    public async Task Click_on_row_opens_product_editor_with_the_row_product_id_and_save_recalculates()
    {
        await Prepare();
        var (calc, grid) = OpenAudit();
        try
        {
            var opened = new List<string>();
            calc.ProductEditorOverride = p =>
            {
                opened.Add(p.Id);
                Seed(price: 150, cost: 60, qty: 2); // «владелец изменил цену и закупку и сохранил»
                return Task.FromResult<string?>(p.Id);
            };
            var before = UiDrive.Find<TextBlock>(calc, "StockRetailValue").Text;
            ((CalculatorWindow.AuditRow)RowOf(grid).DataContext!).PriceText.Should().Contain("100");

            UiDrive.Click(calc, RowOf(grid));
            UiRobot.WaitFor(() => opened.Count > 0 && RowOf(grid).DataContext is CalculatorWindow.AuditRow { Price: 150 }, 6000);

            opened.Should().Equal(Id); // редактор открыт один раз и именно для этого товара
            var row = (CalculatorWindow.AuditRow)RowOf(grid).DataContext!;
            row.Price.Should().Be(150, "после сохранения строка показывает новую цену");
            row.Cost.Should().Be(60);
            row.Markup.Should().BeApproximately(150.0, 0.01);
            UiDrive.Find<TextBlock>(calc, "StockRetailValue").Text.Should().NotBe(before, "итоги склада пересчитаны");
        }
        finally { calc.Close(); }
    }

    [AvaloniaFact]
    public async Task Enter_on_selected_row_opens_product_editor()
    {
        await Prepare();
        var (calc, grid) = OpenAudit();
        try
        {
            var opened = new List<string>();
            calc.ProductEditorOverride = p => { opened.Add(p.Id); return Task.FromResult<string?>(null); };
            grid.SelectedItem = RowOf(grid).DataContext;
            grid.Focus();
            UiShot.Pump();
            calc.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            UiRobot.WaitFor(() => opened.Count > 0, 4000);
            opened.Should().Equal(Id);
        }
        finally { calc.Close(); }
    }

    [AvaloniaFact]
    public async Task Without_edit_right_row_does_not_open_editor_and_has_no_edit_hint()
    {
        await Prepare();
        var (calc, grid) = OpenAudit();
        try
        {
            var opened = 0;
            calc.CanEditProductsOverride = () => false;
            calc.ProductEditorOverride = p => { opened++; return Task.FromResult<string?>(p.Id); };
            UiDrive.Find<TextBox>(calc, "AuditSearchBox").Text = Name + " "; // перечитать строки уже без права — подсказка строки ставится при их создании
            UiShot.Settle(4, 20);
            UiDrive.Click(calc, RowOf(grid));
            UiShot.Settle(4, 20);
            opened.Should().Be(0, "без права «Склад: редактирование» — только просмотр");
            ToolTip.GetTip(RowOf(grid))?.ToString().Should().NotContain("изменить товар").And.NotContain("Click to edit");
        }
        finally { calc.Close(); }
    }

    [AvaloniaFact]
    public async Task Row_with_right_has_hand_cursor_and_edit_hint_in_all_languages()
    {
        await Prepare();
        var (calc, grid) = OpenAudit();
        try
        {
            calc.CanEditProductsOverride = () => true;
            var row = RowOf(grid);
            row.Cursor.Should().NotBeNull("курсор-рука на строке, которую можно открыть");
            ToolTip.GetTip(row)?.ToString().Should().NotBeNullOrWhiteSpace();
            var hints = new List<string?>();
            foreach (var l in new[] { AppLanguage.Russian, AppLanguage.Kyrgyz, AppLanguage.English, AppLanguage.Turkish, AppLanguage.Uzbek })
            {
                UiShot.Setup(UiTheme.Light, l);
                var box = UiDrive.Find<TextBox>(calc, "AuditSearchBox");
                box.Text = Name + new string(' ', hints.Count + 1); // строки создаются заново — подсказка берётся на текущем языке
                UiShot.Settle(4, 20);
                hints.Add(ToolTip.GetTip(RowOf(UiDrive.Find<DataGrid>(calc, "AuditGrid")))?.ToString());
            }
            hints.Should().OnlyContain(t => !string.IsNullOrWhiteSpace(t));
            hints.Distinct().Should().HaveCount(5, "подсказка переведена на 5 языков");
        }
        finally { UiShot.Setup(UiTheme.Light, AppLanguage.Russian); calc.Close(); }
    }

    [AvaloniaFact]
    public async Task Audit_tab_with_clickable_rows_fits_800x600()
    {
        await Prepare();
        var (calc, grid) = OpenAudit(800, 600);
        try
        {
            var row = RowOf(grid);
            row.Bounds.Width.Should().BeGreaterThan(0);
            var gridBounds = grid.Bounds;
            row.TranslatePoint(new Point(row.Bounds.Width, 0), grid)!.Value.X.Should().BeLessThanOrEqualTo(gridBounds.Width + 1, "строка не шире таблицы");
        }
        finally { calc.Close(); }
    }
}
