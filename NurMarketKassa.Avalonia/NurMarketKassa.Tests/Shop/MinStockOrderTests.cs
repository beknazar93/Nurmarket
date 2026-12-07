using FluentAssertions;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-12-06 (ТЗ «склад лучше UMAG», волна 2): заказ поставщику по «Минимальному остатку» — какие товары ниже минимума, сколько заказать до минимума
/// (кратность, минимальная партия, весовые), группировка по поставщику, «без поставщика», поставщик из карточки / из списков поставщиков, заказ из группы.</summary>
public sealed class MinStockOrderTests
{
    private static MinStockProduct P(string id, string name, double stock, double min, double price = 100, bool weighted = false, string supplierId = "", string supplierName = "") =>
        new(id, name, "", "", weighted ? "кг" : "шт", stock, min, price, weighted, supplierId, supplierName);

    private static SupplierInfo S(string id, string name, string phone = "") => new(id, name, phone, "", "", "", "", "", "", "", null);

    [Theory]
    [InlineData(5, 0, false)]    // минимум не задан
    [InlineData(5, -1, false)]
    [InlineData(10, 10, false)]  // остаток равен минимуму — до минимума ноль
    [InlineData(11, 10, false)]
    [InlineData(9.5, 10, true)]
    [InlineData(0, 10, true)]
    [InlineData(-3, 10, true)]   // минус — всё равно ниже
    public void IsBelow_NeedsMinimumAndStrictlyLowerStock(double stock, double min, bool expected) =>
        MinStockOrder.IsBelow(stock, min).Should().Be(expected);

    [Fact]
    public void Need_IsMinimumMinusStock_RoundedUp()
    {
        MinStockOrder.Need(P("a", "A", 3, 10)).Should().Be(7);
        MinStockOrder.Need(P("a", "A", 2.4, 5)).Should().Be(3, "нехватка 2,6 штуки — заказываем целые вверх");
        MinStockOrder.Need(P("a", "A", 10, 10)).Should().Be(0);
        MinStockOrder.Need(P("a", "A", 4, 0)).Should().Be(0, "минимума нет — товар в заказ не попадает");
    }

    [Fact]
    public void Need_NegativeStockCountsAsZero()
    {
        MinStockOrder.Need(P("a", "A", -4, 10)).Should().Be(10, "минус на складе — учётная ошибка, заказываем до минимума от нуля, а не 14");
    }

    [Fact]
    public void Need_Weighted_RoundsUpToGrams()
    {
        MinStockOrder.Need(P("w", "Сыр", 3.2345, 10.5, weighted: true)).Should().Be(7.266);
        MinStockOrder.Need(P("w", "Сыр", 0.5, 2, weighted: true)).Should().Be(1.5);
    }

    [Fact]
    public void Need_AppliesPackAndMinimumBatch()
    {
        MinStockOrder.Need(P("a", "A", 5, 20), new PlannerOrderRule(12, 0)).Should().Be(24, "нужно 15, упаковка по 12 — две упаковки");
        MinStockOrder.Need(P("a", "A", 5, 20), new PlannerOrderRule(0, 30)).Should().Be(30, "минимальная партия 30");
        MinStockOrder.Need(P("a", "A", 20, 20), new PlannerOrderRule(12, 30)).Should().Be(0, "ниже минимума нет — правила ничего не заказывают");
    }

    [Fact]
    public void Build_GroupsBySupplier_AlphabeticalNoSupplierLast_LinesByName()
    {
        var groups = MinStockOrder.Build(
        [
            P("1", "Яблоки", 1, 5, supplierId: "s2", supplierName: "Бета"),
            P("2", "Груши", 0, 5, supplierId: "s2", supplierName: "Бета"),
            P("3", "Сок", 0, 5),
            P("4", "Вода", 2, 6, supplierId: "s1", supplierName: "Альфа"),
            P("5", "Хлеб", 9, 5, supplierId: "s1", supplierName: "Альфа"), // выше минимума
        ]);
        groups.Select(g => g.SupplierName).Should().Equal("Альфа", "Бета", "");
        groups[0].Lines.Select(l => l.Product.Name).Should().Equal("Вода");
        groups[1].Lines.Select(l => l.Product.Name).Should().Equal("Груши", "Яблоки");
        groups[1].Lines.Select(l => l.Qty).Should().Equal(5, 4);
        groups[2].HasSupplier.Should().BeFalse();
        groups[2].Lines.Single().Product.Id.Should().Be("3");
    }

    [Fact]
    public void Build_SameProductTwice_AndProductsWithoutDeficit_AreSkipped()
    {
        var groups = MinStockOrder.Build([P("1", "A", 1, 5, supplierId: "s"), P("1", "A", 0, 9, supplierId: "s"), P("2", "B", 5, 5, supplierId: "s"), P("3", "C", 1, 0, supplierId: "s")]);
        groups.Should().ContainSingle().Which.Lines.Should().ContainSingle().Which.Qty.Should().Be(4, "повтор товара считается один раз, по первой записи");
        MinStockOrder.Build([]).Should().BeEmpty();
    }

    [Fact]
    public void Build_SupplierWithoutIdIsGroupedByNameIgnoringCase()
    {
        var groups = MinStockOrder.Build([P("1", "A", 0, 3, supplierName: "ОсОО Вега"), P("2", "B", 0, 3, supplierName: " осоо вега "), P("3", "C", 0, 3, supplierName: "Другой")]);
        groups.Should().HaveCount(2);
        groups.Single(g => g.Lines.Count == 2).SupplierId.Should().BeEmpty();
    }

    [Fact]
    public void Build_UsesRulesPerProduct()
    {
        var groups = MinStockOrder.Build([P("1", "A", 5, 20, supplierId: "s"), P("2", "B", 5, 20, supplierId: "s")],
            new Dictionary<string, PlannerOrderRule> { ["1"] = new(12, 0) });
        groups.Single().Lines.Select(l => l.Qty).Should().Equal(24, 15);
    }

    private static CatalogProductTileVm Tile(string id, string title, double qty, double? min, string? supplier = null, string unit = "шт", string? kind = null, double purchase = 100)
    {
        var t = new CatalogProductTileVm(id, title, "10.00 сом", false) { Unit = unit, ClientName = supplier, PurchasePrice = purchase, Barcode = "47000" + id };
        if (kind is not null)
            t.Kind = kind;
        t.MinQuantity = min;
        t.Quantity = qty;
        return t;
    }

    [Fact]
    public void FromTiles_TakesOnlyBelowMinimum_SkipsServicesAndNoMinimum()
    {
        var list = MinStockOrder.FromTiles(
        [
            Tile("1", "Ниже", 1, 5), Tile("2", "Равно", 5, 5), Tile("3", "Без минимума", 0, null), Tile("4", "Нулевой минимум", 0, 0),
            Tile("5", "Услуга", 0, 5, kind: "service"), Tile("6", "Кг", 1, 3, unit: "кг"),
        ], []);
        list.Select(p => p.Id).Should().Equal("1", "6");
        list.Single(p => p.Id == "6").IsWeighted.Should().BeTrue();
        list[0].Barcode.Should().Be("470001");
    }

    [Fact]
    public void FromTiles_SupplierByCardNameIgnoringCase_ThenByProductMap_ElseByNameOnly()
    {
        var alpha = S("s1", "Альфа Дистрибуция", "+996700000001");
        var map = new Dictionary<string, SupplierInfo> { ["3"] = S("s2", "Бета") };
        var list = MinStockOrder.FromTiles(
        [
            Tile("1", "Из карточки", 0, 5, "  альфа дистрибуция "), Tile("2", "Нет в списке", 0, 5, "Неизвестный"), Tile("3", "Из приходов", 0, 5), Tile("4", "Совсем без", 0, 5),
        ], [alpha], map);
        list[0].SupplierId.Should().Be("s1");
        list[0].SupplierName.Should().Be("Альфа Дистрибуция");
        list[1].SupplierId.Should().BeEmpty();
        list[1].SupplierName.Should().Be("Неизвестный", "поставщика нет среди поставщиков сервера — имя остаётся для подписи, id пустой");
        list[2].SupplierId.Should().Be("s2");
        list[3].SupplierId.Should().BeEmpty();
        list[3].SupplierName.Should().BeEmpty();
    }

    [Fact]
    public void ToOrder_DropsZeroLines_UsesEditedQuantities_FillsSupplier()
    {
        var group = MinStockOrder.Build([P("1", "A", 0, 4, price: 50, supplierId: "s1", supplierName: "Альфа"), P("2", "B", 0, 6, price: 10, supplierId: "s1", supplierName: "Альфа"), P("3", "C", 0, 2, supplierId: "s1", supplierName: "Альфа")]).Single();
        var order = MinStockOrder.ToOrder(group, S("s1", "Альфа", "+996700000001"), new Dictionary<string, double> { ["1"] = 10, ["3"] = 0 }, "Касса 1");
        order.SupplierId.Should().Be("s1");
        order.SupplierName.Should().Be("Альфа");
        order.SupplierPhone.Should().Be("+996700000001");
        order.Author.Should().Be("Касса 1");
        order.Note.Should().NotBeNullOrWhiteSpace();
        order.Status.Should().Be("draft");
        order.Lines.Select(l => (l.ProductId, l.Qty, l.Price)).Should().Equal(("1", 10.0, 50.0), ("2", 6.0, 10.0));
        order.Total.Should().Be(560);
    }

    [Fact]
    public void ToOrder_WithoutEdits_UsesCalculatedQuantities()
    {
        var group = MinStockOrder.Build([P("1", "A", 1, 4, supplierId: "s1", supplierName: "Альфа")]).Single();
        MinStockOrder.ToOrder(group, null, null, "").Lines.Single().Qty.Should().Be(3);
    }
}
