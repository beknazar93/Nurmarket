using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.UiTests.Harness;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-06 (ТЗ «склад лучше UMAG», волна 2): окно «Ниже минимума — заказать» — группы по поставщикам, количество до минимума и правка, «Без поставщика» с выбором вручную,
/// «Создать заказы» по одному заказу на поставщика (повторное нажатие обновляет, а не дублирует), кнопка «Ниже минимума (N)» на «Складе»; на 1920×1080, 1366×768, 1024×768 (обычная и сенсорная тема,
/// ru / ky / uz) поля и подписи не налезают, текст не обрезан. Журнал закупок — в памяти (PurchasesStore.ReadOnly), настоящий не трогается.</summary>
[Collection("UiScenarios")]
public sealed class MinStockOrderUiTests : IDisposable
{
    private const string Tag = "МинТест1206";
    private readonly bool _readOnly = PurchasesStore.ReadOnly;
    private readonly List<CatalogProductTileVm> _saved = CatalogCacheService.Products.ToList();

    public MinStockOrderUiTests()
    {
        TestHost.Ensure();
        PurchasesStore.ReadOnly = true;
    }

    public void Dispose()
    {
        PurchasesStore.ReadOnly = _readOnly;
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange(_saved);
    }

    private static MinStockProduct P(string id, string name, double stock, double min, double price, string supplierId = "", string supplierName = "", string unit = "шт") =>
        new(id, name, "47000" + id, "", unit, stock, min, price, unit == "кг", supplierId, supplierName);

    private static SupplierInfo S(string id, string name, string phone = "+996700000001") => new(id, name, phone, "", "", "", "", "", "", "", null);

    private static readonly SupplierInfo Alpha = S(Tag + "-s1", Tag + " Альфа Дистрибуция Бишкек");
    private static readonly SupplierInfo Beta = S(Tag + "-s2", Tag + " Бета", "+996700000002");

    private static (List<MinStockGroup> Groups, List<SupplierInfo> Suppliers) Data() => (MinStockOrder.Build(
    [
        P("a1", "Вода питьевая негазированная «Ала-Арча» 0,5 л (упаковка 12 шт, ПЭТ)", 3, 20, 1250.5, Alpha.Id, Alpha.Name),
        P("a2", "Сок яблочный осветлённый 1 л", 0, 12, 95, Alpha.Id, Alpha.Name),
        P("a3", "Печенье овсяное с изюмом и орехами «Домашнее»", 4, 10, 88.25, Alpha.Id, Alpha.Name),
        P("a4", "Сыр «Российский»", 1.25, 5, 640, Alpha.Id, Alpha.Name, "кг"),
        P("b1", "Масло подсолнечное 1 л", 2, 8, 140, Beta.Id, Beta.Name),
        P("b2", "Сахар-песок", 10, 50, 62, Beta.Id, Beta.Name),
        P("n1", "Спички хозяйственные", 1, 20, 4.5),
        P("n2", "Свечи для торта с длинным названием, набор из двадцати четырёх штук", 0, 6, 55, "", Tag + " Неизвестный поставщик"),
    ]), [Alpha, Beta]);

    private static List<PurchaseOrder> Mine() => PurchasesStore.Orders().Where(o => o.SupplierName.StartsWith(Tag)).ToList();

    private static MinStockOrderDialog Dialog()
    {
        var (groups, suppliers) = Data();
        var d = new MinStockOrderDialog();
        d.SetData(groups, suppliers);
        return d;
    }

    public static IEnumerable<object[]> Sizes() => NewWindowCheck.Matrix();

    [AvaloniaTheory]
    [MemberData(nameof(Sizes))]
    public async Task Window_FitsAndNothingOverlaps(int w, int h, UiTheme theme, AppLanguage lang)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(theme, lang);
        await NewWindowCheck.Check(Dialog, "min-stock-order", theme, lang, new UiSize(w, h));
    }

    [AvaloniaFact]
    public async Task ShowsGroupsAndQuantitiesUpToMinimum_AndSummary()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var d = Dialog();
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(d, new UiSize(1366, 768));
            var text = UiDrive.AllText(d);
            text.Should().Contain(Alpha.Name).And.Contain(Beta.Name).And.Contain("Без поставщика").And.Contain("нет в списке поставщиков");
            text.Should().Contain("Сок яблочный осветлённый 1 л").And.Contain("Спички хозяйственные");
            d.GroupCount.Should().Be(4, "Альфа, Бета, неизвестный по имени и «Без поставщика»");
            QtyBox(d, "Сок яблочный осветлённый 1 л").Text.Should().Be("12", "остаток 0, минимум 12");
            QtyBox(d, "Вода питьевая негазированная «Ала-Арча» 0,5 л (упаковка 12 шт, ПЭТ)").Text.Should().Be("17");
            QtyBox(d, "Сыр «Российский»").Text.Should().Be("3,75", "весовой: 5 − 1,25");
            // К заказу — только поставщики с известным id: Альфа и Бета (две других группы ждут выбора поставщика)
            d.SummaryText.Should().Contain("2 из 4");
            d.CanCreate.Should().BeTrue();
        }
        finally
        {
            d.Close();
            UiShot.Pump();
        }
    }

    private static TextBox QtyBox(Window w, string productName) =>
        w.GetVisualDescendants().OfType<TextBox>().First(t => Avalonia.Automation.AutomationProperties.GetName(t) == "Заказать " + productName);

    [AvaloniaFact]
    public async Task CreateOrders_OnePerSupplier_EditedQuantityUsed_RepeatUpdatesNotDuplicates()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var d = Dialog();
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(d, new UiSize(1366, 768));
            UiDrive.Type(d, QtyBox(d, "Масло подсолнечное 1 л"), "9");
            UiDrive.Click(d, UiDrive.ButtonByText(d, "Создать заказы"));
            var orders = Mine();
            orders.Should().HaveCount(2, "заказ каждому поставщику с известным id; «Без поставщика» и неизвестный ждут выбора");
            d.CreatedOrders.Should().Be(2);
            var beta = orders.Single(o => o.SupplierId == Beta.Id);
            beta.Status.Should().Be("draft");
            beta.SupplierPhone.Should().Be("+996700000002");
            beta.Lines.Single(l => l.ProductId == "b1").Qty.Should().Be(9, "правка количества попадает в заказ");
            beta.Lines.Single(l => l.ProductId == "b2").Qty.Should().Be(40);
            orders.Single(o => o.SupplierId == Alpha.Id).Lines.Should().HaveCount(4);
            d.NoteText.Should().Contain("Создано заказов: 2").And.Contain("Пропущено без поставщика или количества: 2");

            // Выбрали поставщика для «Без поставщика» и нажали ещё раз: три заказа, прежние обновлены, а не удвоены.
            d.ChooseSupplierForTests(2, Alpha);
            d.ChooseSupplierForTests(3, Beta);
            UiDrive.Type(d, QtyBox(d, "Масло подсолнечное 1 л"), "11");
            UiDrive.Click(d, UiDrive.ButtonByText(d, "Создать заказы"));
            Mine().Should().HaveCount(4, "Альфа, Бета + две выбранные группы; Альфа и Бета уже были — не дублируются");
            Mine().Where(o => o.SupplierId == Beta.Id).Should().HaveCount(2, "у Беты второй заказ — группа «Без поставщика» отдельным заказом, а не дописана в первый");
            Mine().Where(o => o.SupplierId == Beta.Id && o.Lines.Any(l => l.ProductId == "b1")).Single().Lines.Single(l => l.ProductId == "b1").Qty.Should().Be(11);
        }
        finally
        {
            d.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task NothingBelowMinimum_ShowsHint_AndNoOrders()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        var d = new MinStockOrderDialog();
        d.SetData([], []);
        try
        {
            ServiceFormsFitUiTests.ShowLikeInApp(d, new UiSize(1366, 768));
            UiDrive.AllText(d).Should().Contain("Товаров ниже минимального остатка нет");
            d.CanCreate.Should().BeFalse();
        }
        finally
        {
            d.Close();
            UiShot.Pump();
        }
    }

    [AvaloniaFact]
    public async Task WarehouseButton_AppearsOnlyWhenProductsBelowMinimum()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        CatalogProductTileVm T(string id, double qty, double? min)
        {
            var t = new CatalogProductTileVm(id, "Товар " + id, "10.00 сом", false) { Unit = "шт" };
            t.MinQuantity = min;
            t.Quantity = qty;
            return t;
        }
        CatalogCacheService.Products.Clear();
        CatalogCacheService.Products.AddRange([T("w1", 1, 5), T("w2", 0, 3), T("w3", 9, 5), T("w4", 0, null)]);
        var wh = TestHost.Services.GetRequiredService<WarehouseWindow>();
        try
        {
            wh.Width = 1366;
            wh.Height = 768;
            wh.Show();
            UiShot.Settle(6, 30);
            var button = UiDrive.Find<Button>(wh, "WarehouseMinOrderButton");
            button.IsVisible.Should().BeTrue();
            UiDrive.LabelOf(button).Should().Be("Ниже минимума (2)", "ниже минимума — w1 и w2; w3 выше, у w4 минимума нет");
        }
        finally
        {
            wh.Close();
            UiShot.Pump();
        }
    }
}
