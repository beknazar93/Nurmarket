using FluentAssertions;
using Xunit;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Shop;

/// <summary>2026-11-27 (просьба владельца «Видишь чек у Умага! Добавь возможность печатать и штрихкод товара»): штрихкод товара в строке позиции чека —
/// «Название [штрихкод]» (как у Умага) или отдельной строкой; лента 58 мм (32 знака) и 80 мм (48), перенос без обрезки штрихкода, пустой штрихкод — без скобок,
/// опция выключена (по умолчанию) — чек ровно прежний; чек продажи, копия из «Продаж» и чек возврата.</summary>
[Collection("UserPreferences")]
public sealed class ReceiptItemBarcodeTests : IDisposable
{
    private readonly UserPreferences _p = UserPreferences.Instance;
    private readonly (bool On, bool Own, bool Items, bool Total, bool Name, string? Template, string? User) _old;

    public ReceiptItemBarcodeTests()
    {
        _old = (_p.ReceiptItemBarcode, _p.ReceiptItemBarcodeOwnLine, _p.ShowItems, _p.ShowTotal, _p.ShowStoreName, _p.ReceiptTemplateJson, PosApp.CurrentUserDisplayName);
        _p.ReceiptTemplateJson = null;
        _p.ShowItems = _p.ShowTotal = true;
        _p.ReceiptItemBarcode = false;
        _p.ReceiptItemBarcodeOwnLine = false;
        PosApp.CurrentUserDisplayName = "Айгуль К.";
    }

    public void Dispose()
    {
        ReceiptLayout.WidthOverride = null;
        (_p.ReceiptItemBarcode, _p.ReceiptItemBarcodeOwnLine, _p.ShowItems, _p.ShowTotal, _p.ShowStoreName, _p.ReceiptTemplateJson) =
            (_old.On, _old.Own, _old.Items, _old.Total, _old.Name, _old.Template);
        PosApp.CurrentUserDisplayName = _old.User;
    }

    private static string Cart(string name, string? barcode, string unit = "", double qty = 2, double price = 160, double total = 320)
    {
        var bc = barcode is null ? "" : $"\"barcode\": \"{barcode}\", ";
        return $$"""{ "receipt_number": "20261127-0001", "items": [ { "product_name": "{{name}}", {{bc}}"quantity": {{qty}}, "unit_price": {{price}}, "line_total": {{total}} } ] }""";
    }

    private static string Receipt(string cart, int width)
    {
        ReceiptLayout.WidthOverride = width;
        return CartReceiptTextBuilder.BuildSimpleReceipt(cart, null, "cash", "500", new DateTime(2026, 11, 27, 10, 0, 0));
    }

    // ───────────── опция выключена — чек прежний ─────────────

    [Theory]
    [InlineData(32)]
    [InlineData(48)]
    public void Off_ByDefault_ReceiptIsIdenticalToCartWithoutBarcode(int width)
    {
        new UserPreferences().ReceiptItemBarcode.Should().BeFalse("у действующих клиентов чек после обновления не меняется");
        var withCode = Receipt(Cart("Мадина чай зелёный #110", "2760182000004"), width);
        var withoutCode = Receipt(Cart("Мадина чай зелёный #110", null), width);
        withCode.Should().Be(withoutCode, "опция выключена — построчно тот же чек, даже если у позиции штрихкод есть");
        withCode.Should().NotContain("[");
    }

    [Fact]
    public void Off_ReprintFromSales_IsIdenticalToSaleWithoutBarcode()
    {
        ReceiptLayout.WidthOverride = 32;
        var a = SaleReceiptTextBuilder.Build(Sale("2760182000004"), "9", 0m, 320m);
        var b = SaleReceiptTextBuilder.Build(Sale(null), "9", 0m, 320m);
        a.Should().Be(b);
        a.Should().NotContain("[");
    }

    // ───────────── в скобках после названия (как у Умага) ─────────────

    [Fact]
    public void Inline_80mm_NameAndBarcodeInBracketsOnOneLine_SumLineUntouched()
    {
        _p.ReceiptItemBarcode = true;
        var text = Receipt(Cart("Мадина чай зелёный #110", "2760182000004", qty: 2, price: 160, total: 320), 48);
        var lines = text.Split('\n');
        lines.Should().Contain("МАДИНА ЧАЙ ЗЕЛЁНЫЙ #110 [2760182000004]");
        var idx = Array.IndexOf(lines, "МАДИНА ЧАЙ ЗЕЛЁНЫЙ #110 [2760182000004]");
        lines[idx + 1].Should().StartWith("2 X 160.00").And.Match("*320.00 ", "колонка суммы справа не сломана");
        lines[idx + 1].Length.Should().Be(48);
    }

    [Fact]
    public void Inline_58mm_LongName_WrapsByWidth_BarcodeNeverSplit_SumColumnIntact()
    {
        _p.ReceiptItemBarcode = true;
        var text = Receipt(Cart("Средство для посуды AOS 1000 ML лимон", "4604049095476", qty: 1, price: 230, total: 230), 32);
        var lines = text.Split('\n');
        lines.Should().OnlyContain(l => l.Length <= 32, "ни одна строка не шире ленты 58 мм");
        lines.Should().Contain(l => l.Contains("[4604049095476]", StringComparison.Ordinal), "штрихкод целиком в одной строке, не обрезан");
        var idx = Array.FindIndex(lines, l => l.StartsWith("СРЕДСТВО", StringComparison.Ordinal));
        var sum = lines.Skip(idx).First(l => l.StartsWith("1 X 230.00", StringComparison.Ordinal));
        sum.Length.Should().Be(32);
        sum.TrimEnd().Should().EndWith("230.00");
    }

    [Fact]
    public void Inline_EmptyOrMissingBarcode_NoBrackets()
    {
        _p.ReceiptItemBarcode = true;
        Receipt(Cart("Хлеб белый", null), 32).Should().NotContain("[");
        Receipt(Cart("Хлеб белый", "  "), 32).Should().NotContain("[");
        Receipt(Cart("Хлеб белый", "[]"), 32).Should().NotContain("[", "пустой код в скобках — тоже пусто");
    }

    // ───────────── отдельной строкой ─────────────

    [Fact]
    public void OwnLine_BarcodeUnderName_NotInName()
    {
        _p.ReceiptItemBarcode = true;
        _p.ReceiptItemBarcodeOwnLine = true;
        var lines = Receipt(Cart("Мадина чай зелёный #110", "2760182000004"), 32).Split('\n');
        var idx = Array.IndexOf(lines, "МАДИНА ЧАЙ ЗЕЛЁНЫЙ #110");
        idx.Should().BeGreaterThan(0, "название без скобок");
        lines[idx + 1].Should().Be("[2760182000004]");
        lines[idx + 2].Should().StartWith("2 X 160.00");
    }

    // ───────────── ядро: перенос и крайние случаи ─────────────

    [Theory]
    [InlineData(32)]
    [InlineData(48)]
    public void NameLines_EveryLineFits_BarcodeKeptWhole(int width)
    {
        _p.ReceiptItemBarcode = true;
        var lines = ReceiptItemBarcode.NameLines("Очень длинное название товара для проверки переноса по ширине ленты", "4604049095476", width, ReceiptLineLayout.WrapLeft).ToList();
        lines.Should().OnlyContain(l => l.Length <= width);
        lines.Count(l => l.Contains("[4604049095476]", StringComparison.Ordinal)).Should().Be(1);
    }

    [Fact]
    public void NameLines_BarcodeLongerThanTape_SplitByWidth_NothingLost()
    {
        _p.ReceiptItemBarcode = true;
        var code = new string('7', 40);
        var lines = ReceiptItemBarcode.NameLines("Товар", code, 32, ReceiptLineLayout.WrapLeft).ToList();
        lines.Should().OnlyContain(l => l.Length <= 32);
        string.Concat(lines.Skip(1)).Should().Be("[" + code + "]");
    }

    [Fact]
    public void NameLines_Off_EqualsPlainWrap()
    {
        var plain = ReceiptLineLayout.WrapLeft("Средство для посуды AOS 1000 ML лимон", 32).ToList();
        ReceiptItemBarcode.NameLines("Средство для посуды AOS 1000 ML лимон", "4604049095476", 32, ReceiptLineLayout.WrapLeft).Should().Equal(plain);
    }

    // ───────────── какой штрихкод берётся у товара ─────────────

    [Fact]
    public void FromTile_PrimaryWins_ThenFirstAlternate_FallbackArticleIgnored()
    {
        ReceiptItemBarcode.FromTile(new CatalogProductTileVm("a", "A", "1 сом", false) { Barcode = "4600000000011", AlternateBarcodesRaw = "4600000000028\n4600000000035" })
            .Should().Be("4600000000011", "у товара с несколькими штрихкодами — основной");
        ReceiptItemBarcode.FromTile(new CatalogProductTileVm("b", "B", "1 сом", false) { Barcode = "", AlternateBarcodesRaw = "4600000000028\n4600000000035" })
            .Should().Be("4600000000028", "нет основного — первый дополнительный");
        ReceiptItemBarcode.FromTile(new CatalogProductTileVm("c", "C", "1 сом", false) { Barcode = "0160", Article = "0160" })
            .Should().BeNull("«запасной» код вместо штрихкода (артикул) не печатается");
        ReceiptItemBarcode.FromTile(new CatalogProductTileVm("d", "D", "1 сом", false) { Barcode = null }).Should().BeNull();
        ReceiptItemBarcode.FromTile(null).Should().BeNull();
    }

    // ───────────── копия чека из «Продаж» и чек возврата ─────────────

    private static string Sale(string? barcode)
    {
        var bc = barcode is null ? "" : $"\"barcode\":\"{barcode}\",";
        return $$"""{"id":"sale-bc-1","items":[{"product_name":"Мадина чай зелёный #110",{{bc}}"quantity":"2.000","price":"160.00","total":"320.00"}],"created_at":"2026-11-27T10:00:00"}""";
    }

    [Fact]
    public void Reprint_FromSales_InlineBarcode_AndOwnLine()
    {
        ReceiptLayout.WidthOverride = 48;
        _p.ReceiptItemBarcode = true;
        SaleReceiptTextBuilder.Build(Sale("2760182000004"), "9", 0m, 320m, isReprint: true)
            .Split('\n').Should().Contain("Мадина чай зелёный #110 [2760182000004]");
        SaleReceiptTextBuilder.Build(Sale(null), "9", 0m, 320m).Should().NotContain("[");
        _p.ReceiptItemBarcodeOwnLine = true;
        var lines = SaleReceiptTextBuilder.Build(Sale("2760182000004"), "9", 0m, 320m).Split('\n');
        var idx = Array.IndexOf(lines, "Мадина чай зелёный #110");
        idx.Should().BeGreaterThan(0);
        lines[idx + 1].Should().Be("[2760182000004]");
    }

    private static readonly IReadOnlyList<(string Name, double Quantity, decimal UnitPrice, decimal Sum)> ReturnLines =
        [("Мадина чай зелёный #110", 2, 160m, 320m), ("Хлеб", 1, 30m, 30m)];

    [Fact]
    public void ReturnReceipt_BarcodeOnlyWhenOptionOn_AndPerLine()
    {
        ReceiptLayout.WidthOverride = 48;
        var codes = new string?[] { "2760182000004", null };
        var off = ReturnReceiptTextBuilder.Build("20261127-0001", ReturnLines, 350m, "Брак", false, "Айгуль К.", codes);
        off.Should().NotContain("[").And.Be(ReturnReceiptTextBuilder.Build("20261127-0001", ReturnLines, 350m, "Брак", false, "Айгуль К."));

        _p.ReceiptItemBarcode = true;
        var on = ReturnReceiptTextBuilder.Build("20261127-0001", ReturnLines, 350m, "Брак", false, "Айгуль К.", codes);
        on.Split('\n').Should().Contain("Мадина чай зелёный #110 [2760182000004]");
        on.Split('\n').Count(l => l.Contains('[')).Should().Be(1, "у «Хлеба» штрихкода нет — скобок нет");
    }
}
