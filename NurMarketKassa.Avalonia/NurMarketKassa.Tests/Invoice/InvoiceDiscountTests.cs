using System.Text;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.InvoiceImport;

namespace NurMarketKassa.Tests.Invoice;

/// <summary>2026-12-03 (проверка по видео клиента Umag): столбцы «скидка» в накладной из файла раньше пропускались — цена закупки и долг поставщику
/// выходили по цене ДО скидки. Теперь скидка применяется к цене и итогу, 100 % — бонус (закупка 0), непонятное не угадывается.</summary>
[Collection("InvoiceColumnMemory")]
public sealed class InvoiceDiscountTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "invoice-discount-" + Guid.NewGuid().ToString("N")[..8]);

    public InvoiceDiscountTests() => InvoiceImportRegistry.DataDirOverride = _dir;

    public void Dispose()
    {
        InvoiceImportRegistry.DataDirOverride = null;
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private static ProductFileTable Csv(params string[] lines)
    {
        var read = ProductFileReader.ReadCsv(Encoding.UTF8.GetBytes(string.Join("\n", lines)), "test.csv");
        read.Ok.Should().BeTrue(read.Error);
        return read.Table!;
    }

    private static InvoiceDocument Read(params string[] lines)
    {
        var table = Csv(lines);
        var found = InvoiceTableParser.Detect(table);
        found.Recognized.Should().BeTrue();
        return InvoiceTableParser.Parse(table, found.HeaderIndex, found.Mapping);
    }

    [Theory]
    [InlineData("Скидка", InvoiceField.DiscountPercent)]
    [InlineData("Скидка, %", InvoiceField.DiscountPercent)]
    [InlineData("Процент скидки", InvoiceField.DiscountPercent)]
    [InlineData("Сумма скидки", InvoiceField.DiscountSum)]
    [InlineData("Скидка (сом)", InvoiceField.DiscountSum)]
    [InlineData("Цена со скидкой", InvoiceField.PriceDiscounted)]
    [InlineData("Скидочная цена", InvoiceField.PriceDiscounted)]
    [InlineData("Сумма с учетом скидки", InvoiceField.SumDiscounted)]
    [InlineData("İndirimli fiyat", InvoiceField.PriceDiscounted)]
    [InlineData("Chegirmali narx", InvoiceField.PriceDiscounted)]
    [InlineData("Арзандатылган баа", InvoiceField.Price)] // «арзандат» отдельным словом скидки не считаем без «жеңилд»/«скидк» — обычная цена, кассир видит в окне
    [InlineData("Цена без скидки", InvoiceField.Price)]
    [InlineData("Сумма без скидки", InvoiceField.Sum)]
    public void DiscountHeaders_AreClassified(string header, InvoiceField field) => InvoiceColumnMapping.Classify(header).Should().Be(field);

    [Fact]
    public void Percent_LowersPriceSumAndDebt_AndTheFileTotal()
    {
        var doc = Read("Наименование;Кол-во;Цена;Скидка %;Сумма",
            "Молоко 1 л;10;100;10;1000",
            "Хлеб белый;4;25;;100",
            "Итого;;;;1100");

        doc.Items[0].UnitPrice(false).Should().Be(90);
        doc.Items[0].Sum.Should().Be(900);
        doc.Items[0].PriceBeforeDiscount.Should().Be(100);
        doc.Items[0].Warnings.Should().BeEmpty("после скидки цена × количество = сумма");
        doc.Items[1].UnitPrice(false).Should().Be(25, "пустая скидка ничего не меняет");
        doc.LinesTotal(false).Should().Be(1000);
        doc.Header.TotalFromFile.Should().Be(1000, "«Итого» посчитан по суммам до скидки — показываем уже со скидкой");
        doc.Warnings.Should().Contain(w => w.Contains('1'));
    }

    [Fact]
    public void DiscountedPriceColumn_IsThePurchasePrice()
    {
        var doc = Read("Наименование;Кол-во;Цена;Цена со скидкой;Сумма", "Сок 1 л;5;200;180;900", "Вода 0,5;2;20;;40");

        doc.Items[0].UnitPrice(false).Should().Be(180);
        doc.Items[0].Sum.Should().Be(900, "сумма в файле уже со скидкой — второй раз не уменьшаем");
        doc.Items[1].UnitPrice(false).Should().Be(20);
    }

    [Fact]
    public void DiscountedSumColumn_GivesUnitPrice()
    {
        var doc = Read("Наименование;Кол-во;Цена;Сумма;Сумма со скидкой", "Масло;4;50;200;180", "Итого;;;200;180");

        doc.Items[0].UnitPrice(false).Should().Be(45);
        doc.LinesTotal(false).Should().Be(180);
        doc.Header.TotalFromFile.Should().Be(180);
    }

    [Fact]
    public void DiscountMoney_WhenSumIsAlreadyReduced_IsNotSubtractedTwice()
    {
        var doc = Read("Наименование;Кол-во;Цена;Сумма скидки;Сумма", "Рис;10;100;150;850", "Сахар;10;100;150;1000");

        doc.Items[0].UnitPrice(false).Should().Be(85);
        doc.Items[0].Sum.Should().Be(850);
        doc.Items[1].UnitPrice(false).Should().Be(85);
        doc.Items[1].Sum.Should().Be(850, "сумма была до скидки");
    }

    [Theory]
    [InlineData("10", 90)]
    [InlineData("10%", 90)]
    [InlineData("0,1", 90)]
    [InlineData("0", 100)]
    [InlineData("", 100)]
    [InlineData("нет", 100)]
    public void PlainDiscountColumn_ReadsPercentOrFraction(string cell, double expected)
    {
        var doc = Read("Наименование;Кол-во;Цена;Скидка", $"Товар;3;100;{cell}");

        doc.Items[0].UnitPrice(false).Should().Be(expected);
    }

    [Fact]
    public void UnclearDiscount_IsNotGuessed_AndTheRowIsMarked()
    {
        var doc = Read("Наименование;Кол-во;Цена;Скидка %", "Товар;1;100;250");

        doc.Items[0].UnitPrice(false).Should().Be(100);
        doc.Items[0].Warnings.Should().ContainSingle();
    }

    [Fact]
    public void FullDiscount_BecomesBonusLine_WithZeroPurchase_AndPostable()
    {
        var doc = Read("Наименование;Кол-во;Цена;Скидка %;Цена продажи;Сумма", "Шоколад;5;40;;60;200", "Шоколад подарок;1;40;100;60;40");

        doc.Items[1].IsBonus.Should().BeTrue();
        doc.Items[1].UnitPrice(false).Should().Be(0);
        var plan = InvoicePlan.Build(doc, [], _ => null, null);
        var bonus = plan.Rows[1].Line;
        bonus.IsBonus.Should().BeTrue();
        bonus.PurchasePrice.Should().Be(0);
        bonus.LineTotal.Should().Be(0);
        plan.Totals().LinesTotal.Should().Be(200, "бонус в долг не идёт");
        PurchaseReceivingService.Validate([bonus]).Should().BeEmpty("бонус можно провести с закупкой 0");
    }

    [Fact]
    public void ImportedDiscount_IsShownInTheReceivingLine()
    {
        var doc = Read("Наименование;Кол-во;Цена;Скидка %;Цена продажи", "Кофе;2;200;25;300");

        var line = InvoicePlan.Build(doc, [], _ => null, null).Rows[0].Line;

        line.PurchasePrice.Should().Be(150);
        line.DiscountPercent.Should().Be(25);
        line.ListPrice.Should().Be(200);
        line.NameSubText.Should().Contain("200");
    }

    [Fact]
    public void ColumnsRememberedBeforeDiscountSupport_StillPickTheDiscountUp()
    {
        var table = Csv("Наименование;Кол-во;Цена;Скидка %", "Товар;1;100;10");
        var mapping = new InvoiceColumnMapping();
        mapping.Set(InvoiceField.Name, 0);
        mapping.Set(InvoiceField.Quantity, 1);
        mapping.Set(InvoiceField.Price, 2);
        InvoiceImportRegistry.SaveMapping(table.Rows[0].Cells, mapping);
        var file = Path.Combine(_dir, "invoice-imports.json");
        var json = File.ReadAllText(file);
        json.Should().Contain("DiscountAware");
        File.WriteAllText(file, System.Text.RegularExpressions.Regex.Replace(json, "\"DiscountAware\"\\s*:\\s*true", "\"DiscountAware\": false"));

        var found = InvoiceTableParser.Detect(table);

        found.Mapping.ColumnOf(InvoiceField.DiscountPercent).Should().Be(3);
        InvoiceTableParser.Parse(table, found.HeaderIndex, found.Mapping).Items[0].UnitPrice(false).Should().Be(90);
    }
}
