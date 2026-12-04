using FluentAssertions;
using NurMarketKassa.Models;
using NurMarketKassa.Models.Pos;
using Xunit;

namespace NurMarketKassa.Tests;

/// <summary>2026-12-03 («✎ Изменить товар» в строке приёмки): строка принимает сохранённую карточку — изменённое в карточке берётся из неё,
/// набранное в приёмке (количество, цена накладной, своя цена продажи) не теряется.</summary>
public sealed class ReceivingCardEditApplyTests
{
    private static CatalogProductTileVm Card(string name = "Молоко", double sale = 100, double buy = 50, string barcode = "4600000000011", string unit = "шт",
        double stock = 4, double wholesale = 0, params string[] alternates) =>
        new("p1", name, sale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " сом", false)
        {
            Barcode = barcode, Unit = unit, Quantity = stock, PurchasePrice = buy, WholesalePrice = wholesale,
            AlternateBarcodeVariants = alternates.Select(a => new AlternateBarcodeVariant { Barcode = a }).ToList(),
        };

    private static ReceivingLineVm Line(double quantity = 7, double buy = 50, double sale = 100, string barcode = "4600000000011") => new()
    {
        ProductId = "p1", Barcode = barcode, ProductName = "Молоко", OriginalName = "Молоко", Unit = "шт", OriginalUnit = "шт", Source = ReceivingSource.Warehouse,
        StockBefore = 4, Quantity = quantity, PurchasePrice = buy, SalePrice = sale, OriginalPurchasePrice = 50, OriginalSalePrice = 100,
    };

    [Fact]
    public void Saved_card_updates_name_barcode_unit_and_sale_price_and_keeps_quantity_and_invoice_price()
    {
        var line = Line(quantity: 7, buy: 55); // цену накладной набрали в приёмке
        line.ApplyCardEdit(Card(), Card(name: "Молоко 3,2 %", sale: 120, barcode: "4600000000028", unit: "л", stock: 9), written: true);

        line.ProductName.Should().Be("Молоко 3,2 %");
        line.Barcode.Should().Be("4600000000028");
        line.Unit.Should().Be("л");
        line.SalePrice.Should().Be(120);
        line.Quantity.Should().Be(7);
        line.PurchasePrice.Should().Be(55);
        line.StockBefore.Should().Be(9);
        line.NameRenamed.Should().BeFalse("карточка уже переименована");
        line.NameOrUnitChanged.Should().BeFalse();
        line.OriginalSalePrice.Should().Be(120, "проведение не вернёт старую цену");
    }

    [Fact]
    public void Unchanged_card_fields_keep_what_was_typed_in_receiving()
    {
        var line = Line(sale: 150);
        line.ProductName = "Молоко домашнее"; // переименовали в приёмке, ещё не проведено
        line.ApplyCardEdit(Card(), Card(stock: 4), written: true);

        line.ProductName.Should().Be("Молоко домашнее");
        line.NameRenamed.Should().BeTrue();
        line.SalePrice.Should().Be(150, "свою цену продажи карточка не затирает, если в ней цену не меняли");
        line.OriginalSalePrice.Should().Be(100);
    }

    [Fact]
    public void Purchase_price_from_card_is_taken_only_when_not_typed_in_receiving()
    {
        var untouched = Line(buy: 50);
        untouched.ApplyCardEdit(Card(), Card(buy: 60), written: true);
        untouched.PurchasePrice.Should().Be(60);

        var typed = Line(buy: 50);
        typed.PurchasePriceText = "47";
        typed.CommitText();
        typed.ApplyCardEdit(Card(), Card(buy: 60), written: true);
        typed.PurchasePrice.Should().Be(47);
    }

    [Fact]
    public void Unconfirmed_write_keeps_originals_so_posting_sends_the_new_values()
    {
        var line = Line();
        line.ApplyCardEdit(Card(), Card(name: "Кефир", sale: 130), written: false);

        line.ProductName.Should().Be("Кефир");
        line.OriginalName.Should().Be("Молоко");
        line.NameOrUnitChanged.Should().BeTrue();
        line.SalePrice.Should().Be(130);
        line.OriginalSalePrice.Should().Be(100);
        line.StockBefore.Should().Be(4);
    }

    [Fact]
    public void Scanned_alternate_barcode_stays_unless_removed_from_the_card()
    {
        var kept = Line(barcode: "111111");
        kept.ApplyCardEdit(Card(alternates: "111111"), Card(barcode: "4600000000028", alternates: "111111"), written: true);
        kept.Barcode.Should().Be("111111");

        var removed = Line(barcode: "111111");
        removed.ApplyCardEdit(Card(alternates: "111111"), Card(), written: true);
        removed.Barcode.Should().Be("4600000000011");
    }

    [Fact]
    public void Wholesale_price_typed_in_receiving_follows_the_card_only_when_the_card_changed_it()
    {
        var line = Line();
        line.WholesalePrice = 90;
        line.ApplyCardEdit(Card(wholesale: 80), Card(wholesale: 80), written: true);
        line.WholesalePrice.Should().Be(90);
        line.ApplyCardEdit(Card(wholesale: 80), Card(wholesale: 85), written: true);
        line.WholesalePrice.Should().Be(85);
    }
}
