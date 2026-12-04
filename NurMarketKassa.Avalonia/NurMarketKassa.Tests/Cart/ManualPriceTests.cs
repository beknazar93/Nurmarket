using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Tests.Basket;
using NurMarketKassa.Tests.Helpers;

namespace NurMarketKassa.Tests.Cart;

/// <summary>2026-12-03 (задача «правка цены на кассе по праву сотрудника»): цена меняется только в чеке, уходит на сервер как намеренная,
/// сверка с каталогом и цены клиента её не перетирают; вернули цену товара — строка снова обычная; кто / было / стало — в журнале.</summary>
[Collection("UserPreferences")] // подменяет путь журнала антифрода
public sealed class ManualPriceTests
{
    private static CartService CartWith(string id, string name, decimal price, double qty)
    {
        var cart = new CartService();
        CartTestHelper.StartEmptyCart(cart);
        cart.AddItem(CartTestHelper.CreateProduct(id, name, price), qty);
        return cart;
    }

    [Fact]
    public void ManualPrice_ChangesTheLine_IsKept_AndGoesToServerAsIntentional()
    {
        using var cart = CartWith("p1", "Чай", 100m, 2);
        var id = cart.Items.Single().Id!;

        var change = ReceiptSnapshotCartEditor.SetLineManualPrice(cart, id, 80m);

        change.Should().NotBeNull();
        change!.OldPrice.Should().Be(100);
        change.NewPrice.Should().Be(80);
        change.Quantity.Should().Be(2);
        cart.Items.Single().LineTotal.Should().Be(160m);
        var json = CartDisplayHelper.EnumerateItems(cart.Root).Single();
        ReceiptSnapshotCartEditor.ManualPriceWas(json).Should().Be(100);
        QuickCheckoutBody.IsIntentionalPrice(json).Should().BeTrue("серверу — price_override, иначе 409 price_changed");

        ReceiptSnapshotCartEditor.ApplyCatalogPrices(cart, new Dictionary<string, double> { ["p1"] = 100 }).Should().BeEmpty("сверка с каталогом цену кассира не перетирает");
        ReceiptSnapshotCartEditor.SetLinePriceLevel(cart, id, "l1", 70m).Should().BeFalse("цена клиента тоже");
        cart.Items.Single().UnitPrice.Should().Be(80m);

        ReceiptSnapshotCartEditor.SetLineManualPrice(cart, id, 100m).Should().NotBeNull();
        var back = CartDisplayHelper.EnumerateItems(cart.Root).Single();
        ReceiptSnapshotCartEditor.IsManualPriceLine(back).Should().BeFalse("вернули цену товара — строка снова обычная");
        QuickCheckoutBody.IsIntentionalPrice(back).Should().BeFalse();
    }

    [Fact]
    public void ManualPrice_OverAWholesaleLine_AndUndo()
    {
        using var cart = CartWith("p1", "Чай", 100m, 1);
        var id = cart.Items.Single().Id!;
        ReceiptSnapshotCartEditor.SetLineWholesale(cart, id, true, 90).Should().BeTrue();

        var change = ReceiptSnapshotCartEditor.SetLineManualPrice(cart, id, 85m)!;

        var json = CartDisplayHelper.EnumerateItems(cart.Root).Single();
        json.TryGetProperty("is_wholesale", out _).Should().BeFalse();
        ReceiptSnapshotCartEditor.ManualPriceWas(json).Should().Be(100, "«было» — обычная цена товара, а не оптовая");

        ReceiptSnapshotCartEditor.UndoManualPrice(cart, change);
        cart.Items.Single().UnitPrice.Should().Be(90m);
        CartDisplayHelper.EnumerateItems(cart.Root).Single().GetProperty("is_wholesale").GetBoolean().Should().BeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(100)]
    public void ManualPrice_BadOrSamePrice_ChangesNothing(int price)
    {
        using var cart = CartWith("p1", "Чай", 100m, 1);

        ReceiptSnapshotCartEditor.SetLineManualPrice(cart, cart.Items.Single().Id!, price).Should().BeNull();

        cart.Items.Single().UnitPrice.Should().Be(100m);
    }

    [Fact]
    public void Basket_ShowsWasPrice_AndHidesWholesaleOnTheLine()
    {
        using var harness = new BasketVmHarness();
        harness.Cart.AddItem(CartTestHelper.CreateProduct("p1", "Чай", 100m), 1); // не AddProduct: тот ставит цену явно — это «штука из пачки», ей цену не меняют
        harness.Vm.RefreshFromCart();
        ReceiptSnapshotCartEditor.SetLineManualPrice(harness.Cart, harness.Vm.Lines.Single().ItemId!, 75m).Should().NotBeNull();

        harness.Vm.RefreshFromCart();

        var line = harness.Vm.Lines.Single();
        line.IsManualPrice.Should().BeTrue();
        line.CanWholesale.Should().BeFalse();
        line.PriceNote.Should().Contain("100");
        line.UnitPrice.Should().Be(75);
    }

    [Fact]
    public void PriceChange_IsWrittenToTheJournal_WithWasAndNow()
    {
        var path = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "price-journal-" + Guid.NewGuid().ToString("N")[..8] + ".jsonl");
        var old = FraudEventStore.PathOverride;
        FraudEventStore.PathOverride = path;
        try
        {
            FraudMonitor.OnPriceChange("Чай", 100, 80, byPin: false);

            var e = FraudEventStore.ReadAll().Single(x => x.Kind == FraudKinds.PriceChange);
            e.Value.Should().Be(100);
            e.Amount.Should().Be(80);
            e.Subject.Should().Be("Чай");
            e.At.Should().BeCloseTo(DateTimeOffset.Now, TimeSpan.FromMinutes(1));
            FraudText.Describe(e).Should().Contain("Чай").And.Contain("100").And.Contain("80");
        }
        finally
        {
            FraudEventStore.PathOverride = old;
            try { File.Delete(path); } catch { /* временный файл */ }
        }
    }
}
