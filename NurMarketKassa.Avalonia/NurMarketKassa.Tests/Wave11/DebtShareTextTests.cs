using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Wave11;

/// <summary>2026-12-28, «поделиться долгом клиента с должником»: текст по одному чеку, нескольким и общей суммой, сокращение, языки, позиции.</summary>
public sealed class DebtShareTextTests
{
    private static DebtShareText.Receipt Receipt(string number, decimal total, decimal left, params DebtShareText.Item[] items) =>
        new(number, new DateTime(2026, 11, 5), total, left, false, items);

    private static DebtShareText.Request Selected(params DebtShareText.Receipt[] receipts) => new("Айбек", "Семья", false, Receipts: receipts);

    [Fact]
    public void One_receipt_has_number_date_items_and_amounts()
    {
        var text = DebtShareText.Build(Selected(Receipt("101", 1500m, 1100.5m, new("Хлеб", 2), new("Сахар", 1.5m))), "ru");

        text.Should().Contain("Здравствуйте, Айбек!").And.Contain("в магазине «Семья»").And.Contain("Чек №101 от 05.11.2026")
            .And.Contain("• Хлеб × 2").And.Contain("• Сахар × 1,5")
            .And.Contain("Сумма: 1 500,00 сом, оплачено: 399,50 сом, остаток: 1 100,50 сом")
            .And.Contain("Итого к оплате: 1 100,50 сом").And.NotContain("\u00A0");
    }

    [Fact]
    public void Several_receipts_are_summed_and_debt_without_receipt_is_named()
    {
        var noSale = new DebtShareText.Receipt("", new DateTime(2026, 10, 1), 300m, 300m, NoSale: true);

        var text = DebtShareText.Build(Selected(Receipt("101", 500m, 400m), Receipt("102", 0.1m, 0.1m), noSale), "ru");

        text.Should().Contain("Чек №101").And.Contain("Чек №102").And.Contain("Долг без чека от 01.10.2026").And.Contain("Итого к оплате: 700,10 сом");
    }

    [Fact]
    public void General_debt_is_one_line_with_since()
    {
        var text = DebtShareText.Build(new("Айбек", "", true, 12345.5m, new DateTime(2026, 10, 1)), "ru");

        text.Should().Contain("в нашем магазине").And.Contain("Общий долг: 12 345,50 сом").And.Contain("Долг с 01.10.2026.").And.NotContain("Чек");
    }

    [Fact]
    public void Unknown_total_shows_only_the_balance_and_no_items_is_fine()
    {
        var text = DebtShareText.Build(Selected(new DebtShareText.Receipt("7", null, null, 50m)), "ru");

        text.Should().Contain("Чек №7\nостаток: 50,00 сом").And.NotContain("Сумма").And.NotContain("•");
    }

    [Theory]
    [InlineData("ru", "Здравствуйте", "и ещё 3", "Итого к оплате")]
    [InlineData("ky", "Саламатсызбы", "дагы 3", "Төлөөгө жалпы")]
    [InlineData("en", "Hello", "and 3 more", "Total to pay")]
    [InlineData("tr", "Merhaba", "ve 3 ürün daha", "Ödenecek toplam")]
    [InlineData("uz", "Assalomu alaykum", "yana 3 ta", "Jami to'lov")]
    public void Client_language_and_long_item_list(string lang, string hello, string more, string toPay)
    {
        var items = Enumerable.Range(1, DebtShareText.MaxItemsPerReceipt + 3).Select(i => new DebtShareText.Item("T" + i, 1)).ToArray();

        var text = DebtShareText.Build(Selected(Receipt("1", 10m, 10m, items)), lang);

        text.Should().Contain(hello).And.Contain(more).And.Contain(toPay).And.Contain("T5").And.NotContain("T6");
    }

    [Fact]
    public void Link_text_fits_and_says_how_many_receipts_are_left_out()
    {
        var receipts = Enumerable.Range(1, 80).Select(i => Receipt(i.ToString(), 100m, 100m, new DebtShareText.Item("Молоко пастеризованное", 2))).ToArray();
        var request = Selected(receipts);

        var full = DebtShareText.Build(request, "ru");
        var link = DebtShareText.BuildForLink(request, "ru", 2000);

        full.Should().Contain("Чек №80");
        Uri.EscapeDataString(link).Length.Should().BeLessThanOrEqualTo(2000);
        link.Should().Contain("Чек №1 ").And.NotContain("Чек №80").And.Contain("И ещё чеков: ").And.Contain("Итого к оплате: 8 000,00 сом");
    }

    [Fact]
    public void Short_text_is_not_shortened()
    {
        var request = Selected(Receipt("1", 10m, 10m, new DebtShareText.Item("Хлеб", 1)));

        DebtShareText.BuildForLink(request, "ru").Should().Be(DebtShareText.Build(request, "ru"));
    }

    [Fact]
    public void Items_are_read_from_the_server_sale()
    {
        var sale = JsonDocument.Parse("""{"items":[{"name_snapshot":"Асу","product_name":"Асу","variant_name":"Клубничный","quantity":"3.000","returnable_qty":"2.000"},{"name":"Хлеб","product_name":"Хлеб","quantity":1,"returnable_qty":0}]}""").RootElement;

        var items = DebtShareText.ParseItems(sale);

        items.Should().ContainSingle();
        items[0].Name.Should().Contain("Асу").And.Contain("Клубничный");
        items[0].Quantity.Should().Be(2m);
        DebtShareText.ParseItems(JsonDocument.Parse("{}").RootElement).Should().BeEmpty();
    }
}
