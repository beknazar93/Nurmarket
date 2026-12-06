using System.IO;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Fiscal;
using SkiaSharp;
using Xunit;
using ZXing;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-04 (компактный чек по примеру владельца): старым настройкам — прежний чек, новой установке — компактный; длинные строки переносятся;
/// все реквизиты на месте; QR блока «QR + реквизиты» расшифровывается из байтов принтера на 58 и 80 мм. Все данные вымышленные.</summary>
[Collection("UserPreferences")]
public sealed class CompactReceiptTests : IDisposable
{
    private const string LinkUrl = "https://app.nurcrm.kg/r/TEST-0000-compact-sample";
    private const string FiscalUrl = "https://example.test/fiscal/check?fm=0000000000000001&fd=1234&fp=0000009999&sum=1485.12";
    private const string LongName = "Капсула для стирки с очень длинным названием для проверки переноса Яблоко-Груша 18 шт";

    private const string Cart = """
        {
          "receipt_number": "20261204-0042", "cashbox_name": "Касса 1", "shift_no": "17",
          "items": [
            { "product_name": "Капсула для стирки с очень длинным названием для проверки переноса Яблоко-Груша 18 шт", "quantity": 2, "unit_price": 650, "line_total": 1300 },
            { "product_name": "Колбаса тестовая", "is_weight": true, "quantity": 0.356, "unit_price": 520, "line_total": 175.12, "discount_total": 10 },
            { "product_name": "Хлеб белый", "quantity": 1, "unit_price": 10, "line_total": 10 }
          ]
        }
        """;

    private const string FiscalSale = """
        {
          "id": "sale-test-1", "created_at": "2026-12-04T14:30:00", "payment_method": "cash", "cash_received": "2000.00",
          "cashier_display": "Тестова Айгуль", "cashbox_name": "Касса 1", "shift_no": "17",
          "fiscal_status": "accepted", "fiscal_doc_number": "1234", "fiscal_memory_number": "9999999999999999",
          "kkm_reg_number": "0000000000012345", "fiscal_sign": "0000009999", "kkm_shift_id": "58",
          "fiscal_at": "2026-12-04T14:30:05+06:00",
          "fiscal_qr_url": "https://example.test/fiscal/check?fm=0000000000000001&fd=1234&fp=0000009999&sum=1485.12",
          "items": [
            { "product_name": "Капсула для стирки с очень длинным названием для проверки переноса Яблоко-Груша 18 шт", "quantity": "2", "unit_price": "650.00", "total": "1300.00" },
            { "product_name": "Колбаса тестовая", "quantity": "0.356", "unit_price": "520.00", "total": "175.12", "discount_total": "10.00" },
            { "product_name": "Хлеб белый", "quantity": "1", "unit_price": "10.00", "total": "10.00" }
          ]
        }
        """;

    private readonly UserPreferences _p = UserPreferences.Instance;
    private readonly (bool, string?, string?, string?, bool, bool, bool, int, int, int, string?, bool) _keep;

    public CompactReceiptTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        _keep = (_p.ReceiptCompact, _p.StoreName, _p.StoreInn, _p.StoreAddress, _p.ShowStoreName, _p.ShowInn, _p.ShowAddress,
            _p.ReceiptPaperWidthMm, _p.ReceiptQrSize, _p.ReceiptQrAlign, _p.ReceiptQrCaption, _p.PrintReceiptLinkQr);
        _p.StoreName = "ОсОО «Ромашка-Тест»";
        _p.StoreInn = "00000000000000";
        _p.StoreAddress = "г. Тестоград, ул. Примерная, 1";
        _p.ShowStoreName = _p.ShowInn = _p.ShowAddress = true;
        _p.ReceiptQrSize = 1;
        _p.ReceiptQrAlign = 1;
        _p.ReceiptQrCaption = null;
        _p.PrintReceiptLinkQr = true;
        Paper(58);
        ReceiptStyle.Override = true;
    }

    public void Dispose()
    {
        ReceiptStyle.Override = null;
        ReceiptLayout.WidthOverride = null;
        CompactReceipt.FiscalEnabledOverride = null;
        (_p.ReceiptCompact, _p.StoreName, _p.StoreInn, _p.StoreAddress, _p.ShowStoreName, _p.ShowInn, _p.ShowAddress,
            _p.ReceiptPaperWidthMm, _p.ReceiptQrSize, _p.ReceiptQrAlign, _p.ReceiptQrCaption, _p.PrintReceiptLinkQr) = _keep;
    }

    private void Paper(int mm)
    {
        _p.ReceiptPaperWidthMm = mm;
        ReceiptLayout.WidthOverride = ReceiptPaperProfile.GetCharWidth(mm);
    }

    private static string CartText() => CartReceiptTextBuilder.BuildSimpleReceipt(Cart, null, "cash", "2000", new DateTime(2026, 12, 4, 14, 30, 0));

    private static string FiscalText()
    {
        CompactReceipt.FiscalEnabledOverride = true;
        using var doc = JsonDocument.Parse(FiscalSale);
        return SaleReceiptTextBuilder.Build(doc.RootElement, "20261204-0042", 10m, 1485.12m);
    }

    private static ReceiptPrinterSettings Cfg() => new() { Enabled = true, DevicePath = "LPT1", TextEncoding = "wpc1251", EscPosTableByte = 46, RetryCount = 1 };

    private static byte[] Payload(string text, string? url = null) =>
        EscPosTextReceiptPrinter.BuildEscPosPayload(Cfg(), text, ReceiptLayout.CharWidth, url);

    // ─── Настройки ─────────────────────────────────────────────

    [Fact]
    public void OldSettingsFile_WithoutField_KeepsClassicReceipt()
    {
        UserPreferences.ResolveReceiptCompact(null).Should().BeFalse("в старом файле поля нет — чек не меняется");
        UserPreferences.ResolveReceiptCompact(true).Should().BeTrue();

        ReceiptStyle.Override = null;
        _p.ReceiptCompact = false;
        var text = CartText();
        CompactReceipt.IsCompact(text).Should().BeFalse();
        text.Should().Contain("ТОВАРНЫЙ ЧЕК:").And.Contain("МАРКЕТ - ").And.NotContain(CompactReceipt.RequisiteMark.ToString());
    }

    [Fact]
    public void FreshInstall_IsCompact_AndStaysCompact_OldTracesAreClassic()
    {
        var root = Path.Combine(Path.GetTempPath(), "nm-compact-" + Guid.NewGuid().ToString("N"));
        try
        {
            var fresh = Path.Combine(root, "fresh");
            var program = Path.Combine(root, "program");
            UserPreferences.ResolveFreshReceiptCompact(fresh, program).Should().BeTrue();
            var data = Path.Combine(fresh, "NurMarketKassa", "data");
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "pos_local.db"), "");
            UserPreferences.ResolveFreshReceiptCompact(fresh, program).Should().BeTrue("метка новой установки: база появилась раньше первого сохранения настроек");

            var withDb = Path.Combine(root, "old-db");
            Directory.CreateDirectory(Path.Combine(withDb, "NurMarketKassa", "data"));
            File.WriteAllText(Path.Combine(withDb, "NurMarketKassa", "data", "pos_local.db"), "");
            UserPreferences.ResolveFreshReceiptCompact(withDb, program).Should().BeFalse();

            var withBackup = Path.Combine(root, "old-bak");
            Directory.CreateDirectory(Path.Combine(withBackup, "NurCrmKassa"));
            File.WriteAllText(Path.Combine(withBackup, "NurCrmKassa", "user-settings.json.bak"), "{}");
            UserPreferences.ResolveFreshReceiptCompact(withBackup, program).Should().BeFalse();
        }
        finally
        {
            try { Directory.Delete(root, true); }
            catch (IOException) { }
        }
    }

    // ─── Вёрстка ───────────────────────────────────────────────

    [Theory]
    [InlineData(58)]
    [InlineData(80)]
    public void LongNames_AreWrapped_NotCut_AndLinesFit(int mm)
    {
        Paper(mm);
        var width = ReceiptLayout.CharWidth;
        var text = CartText();
        CompactReceipt.IsCompact(text).Should().BeTrue();
        var printed = ReceiptLineStyle.Strip(ReceiptPrintPipeline.Prepare(text, width));
        var joined = string.Join(" ", printed.Split('\n').Select(l => l.Trim()));
        foreach (var word in LongName.Split(' '))
            joined.Should().Contain(word, "длинное название переносится, а не обрезается");
        foreach (var line in printed.Split('\n'))
            line.Length.Should().BeLessThanOrEqualTo(width, line);
        printed.Split('\n').Should().NotContain(l => l.Trim().Length == 0, "пустых строк нет");
        joined.Should().Contain("Чек №").And.Contain("ИТОГО: 1485.12").And.Contain("Оплачено: 2000.00").And.Contain("Сдача: 514.88")
            .And.Contain("Касса:").And.Contain("Смена №:").And.Contain("СПАСИБО ЗА ПОКУПКУ!").And.Contain("-10.00")
            .And.NotContain("НДС", "сумм НДС касса не получает — не выдумываем");
    }

    [Theory]
    [InlineData(58)]
    [InlineData(80)]
    public void FiscalReceipt_HasAllRequisites(int mm)
    {
        Paper(mm);
        var text = ReceiptLineStyle.Strip(FiscalText());
        var joined = string.Join(" ", text.Split('\n').Select(l => l.Trim()));
        foreach (var expected in new[]
                 {
                     "КАССОВЫЙ ЧЕК", "Ромашка-Тест", "ИНН 00000000000000", "Примерная", "Тестова Айгуль", "Касса:", "Касса 1", "Номер смены:", "58",
                     "Чек №:", "20261204-0042", "Дата:", "04.12.2026", "ИНН:", "РН ККМ:", "0000000000012345", "ФМ:", "9999999999999999",
                     "ФД:", "1234", "ФПД:", "0000009999", "Итого без скидки:", "1495.12", "Ваша скидка:", "0.356 x 520.00", "Оплачено: 2000.00", "Сдача: 514.88",
                 })
            joined.ToUpperInvariant().Should().Contain(expected.ToUpperInvariant());
    }

    [Fact]
    public void TurnedOffFooter_DoesNotRemoveRequisites()
    {
        var template = ReceiptTemplate.Default();
        template.Block(ReceiptTemplate.Footer)!.On = false;
        using var draft = ReceiptTemplateEngine.UseDraft(template);
        var text = ReceiptLineStyle.Strip(CartText());
        text.Should().Contain("Касса:").And.Contain("Смена №:").And.NotContain("СПАСИБО");
    }

    [Fact]
    public void DebtAndNonCash_BlocksAreKept()
    {
        var debt = ReceiptLineStyle.Strip(CartReceiptTextBuilder.BuildSimpleReceipt(Cart, null, "debt", null, new DateTime(2026, 12, 4, 14, 30, 0)));
        debt.ToUpperInvariant().Should().Contain("ДОЛГ").And.NotContain("СДАЧА");
        var card = ReceiptLineStyle.Strip(CartReceiptTextBuilder.BuildSimpleReceipt(Cart, null, "transfer", null, new DateTime(2026, 12, 4, 14, 30, 0)));
        card.Should().Contain("Оплачено: 1485.12").And.Contain("Безналичными:").And.NotContain("Наличными:");
    }

    // ─── Деньги строки со скидкой (2026-12-04) ─────────────────

    /// <summary>Строка суммы товара: первая строка после названия, начинающаяся с «  кол-во x цена».</summary>
    private static string Row(string text, string qtyPrice) =>
        ReceiptLineStyle.Strip(text).Split('\n').Single(l => l.TrimStart().StartsWith(qtyPrice, StringComparison.Ordinal));

    private static string[] Cells(string row) => row.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static CartService RealCart()
    {
        var cart = new CartService();
        LocalCartService.StartNewLocalCart(cart, "shift-compact");
        LocalCartService.AddProduct(cart, new CatalogProductTileVm(Guid.NewGuid().ToString(), "Капсула", "650.00 сом", false) { ServerIsWeight = false, Quantity = 100 }, "2");
        LocalCartService.AddProduct(cart, new CatalogProductTileVm(Guid.NewGuid().ToString(), "Колбаса", "520.00 сом", true) { ServerIsWeight = true, Quantity = 100 }, "0.356");
        return cart;
    }

    private static string LineId(CartService cart, int index) => cart.Root.GetProperty("items")[index].GetProperty("id").GetString()!;

    [Fact]
    public void RealCart_LineAndReceiptDiscount_WeighedLine_TotalColumnIsNet()
    {
        Paper(80);
        var cart = RealCart();
        LocalCartService.PatchLineDiscount(cart, LineId(cart, 0), "percent", "10");
        LocalCartService.PatchLineDiscount(cart, LineId(cart, 1), "sum", "5.12");
        LocalCartService.PatchOrderDiscount(cart, null, "50");
        var text = CartReceiptTextBuilder.BuildSimpleReceipt(cart.Root.GetRawText(), null, "cash", "2000", new DateTime(2026, 12, 4, 14, 30, 0));

        Cells(Row(text, "2 x 650.00")).TakeLast(3).Should().Equal("1300.00", "-130.00", "1170.00");
        Cells(Row(text, "0.356 x 520.00")).TakeLast(3).Should().Equal("185.12", "-5.12", "180.00");
        // Скидка на чек строки не меняет — она в итогах.
        var plain = ReceiptLineStyle.Strip(text);
        plain.Should().Contain("ИТОГО: 1300.00").And.Contain("-185.12", "скидки строк и чека вместе");
    }

    [Fact]
    public void RealCart_ReceiptDiscountOnly_LinesKeepFullSum()
    {
        Paper(80);
        var cart = RealCart();
        LocalCartService.PatchOrderDiscount(cart, "10", null);
        var text = CartReceiptTextBuilder.BuildSimpleReceipt(cart.Root.GetRawText(), null, "cash", "2000", new DateTime(2026, 12, 4, 14, 30, 0));
        Row(text, "0.356 x 520.00").TrimEnd().Should().EndWith("185.12").And.NotContain("-");
        ReceiptLineStyle.Strip(text).Should().Contain("Ваша скидка:").And.Contain("ИТОГО: 1336.61");
    }

    /// <summary>В line_total строки может лежать сумма без скидки (так было в образце редактора) — «Итого» всё равно сумма минус скидка.</summary>
    [Theory]
    [InlineData(58)]
    [InlineData(80)]
    public void LineTotalWithoutDiscount_TotalColumnIsStillNet(int mm)
    {
        Paper(mm);
        const string cart = """
            { "items": [ { "product_name": "Колбаса", "product_id": "p3", "is_weight": true, "quantity": 0.356, "unit_price": 520, "line_total": 185.12, "discount_total": 5.12 } ] }
            """;
        var lines = ReceiptLineStyle.Strip(CartReceiptTextBuilder.BuildSimpleReceipt(cart, null, "cash", "500", new DateTime(2026, 12, 4, 14, 30, 0))).Split('\n');
        var row = lines.Single(l => l.Contains("-5.12", StringComparison.Ordinal) && !l.Contains("скидка", StringComparison.Ordinal));
        Cells(row)[^1].Should().Be("180.00");
        string.Join("\n", lines).Should().Contain("ИТОГО: 180.00");
    }

    [Theory]
    [InlineData(58)]
    [InlineData(80)]
    public void EditorSample_DiscountedLine_ShowsNet(int mm)
    {
        var rendered = ReceiptSample.Render(ReceiptTemplate.Default(), mm, compact: true);
        var lines = rendered.Lines.Select(l => l.Text.TrimEnd()).ToList();
        var at = lines.FindIndex(l => l.Contains("0.356", StringComparison.Ordinal)); // «-5.12» есть и в строке итога скидки
        // на 58 мм товар со скидкой — две строки: «кол-во x цена = сумма» и «Скидка -… итого»
        var item = mm == 80 ? lines[at] : lines[at] + " " + lines[at + 1];
        item.Should().Contain("185.12").And.Contain("-5.12").And.EndWith("180.00");
    }

    [Fact]
    public void ServerSale_DiscountedWeighedLine_TotalColumnIsNet()
    {
        Paper(80);
        Cells(Row(FiscalText(), "0.356 x 520.00")).TakeLast(3).Should().Equal("185.12", "-10.00", "175.12");
    }

    // ─── Печать ────────────────────────────────────────────────

    [Theory]
    [InlineData(58)]
    [InlineData(80)]
    public void PrinterBytes_FiscalQr_NextToRequisites_Decodes(int mm)
    {
        Paper(mm);
        var payload = Payload(FiscalText());
        var qr = EscPosQrReader.Read(payload).Should().ContainSingle().Subject;
        qr.Text.Should().Be(FiscalUrl);
        qr.Width.Should().Be(ReceiptLayout.RasterWidthPixels);
        EscPosQrReader.IndexOf(payload, EscPosQrReader.NativeQr).Should().BeLessThan(0, "родную команду QR дешёвые принтеры не понимают");
        // Реквизиты — в картинке рядом с QR, отдельными строками текста не дублируются.
        Encoding.GetEncoding(1251).GetString(payload).Should().NotContain("ФПД:");
    }

    [Theory]
    [InlineData(58)]
    [InlineData(80)]
    public void PrinterBytes_LinkQr_Decodes(int mm)
    {
        Paper(mm);
        EscPosQrReader.Read(Payload(CartText(), LinkUrl)).Should().ContainSingle().Which.Text.Should().Be(LinkUrl);
    }

    [Fact]
    public void PrinterBytes_NoQr_RequisitesAsFullWidthText()
    {
        var payload = Payload(CartText());
        EscPosQrReader.Read(payload).Should().BeEmpty();
        Encoding.GetEncoding(1251).GetString(payload).Should().Contain("Касса:").And.Contain("Смена №:").And.Contain("Чек №:");
    }

    [Theory]
    [InlineData(384)]
    [InlineData(576)]
    public void Block_ModuleIsAtLeastThreeDots_AndDecodes(int dots)
    {
        var rows = new List<(string, string)> { ("Касса", "Касса 1"), ("РН ККМ", "0000000000012345"), ("ФПД", "0000009999") };
        using var block = CompactReceiptRaster.RenderBlock(rows, FiscalUrl, dots, 3, 1);
        block.Should().NotBeNull();
        Decode(block!).Should().Be(FiscalUrl);
        // Левый верхний квадрат QR (после тихой зоны) начинается с 7 чёрных модулей подряд — по нему меряем модуль.
        var run = 0;
        for (var y = 0; y < block!.Height && run == 0; y++)
            for (var x = 0; x < block.Width / 2; x++)
                if (block.GetPixel(x, y).Red < 128)
                {
                    while (block.GetPixel(x + run, y).Red < 128)
                        run++;
                    break;
                }
        (run / 7).Should().BeGreaterThanOrEqualTo(3);
    }

    /// <summary>Образцы для владельца: пишутся, только если задана папка в NURMARKET_RECEIPT_SAMPLES.</summary>
    [Fact]
    public void WriteSamples_WhenFolderGiven()
    {
        var folder = Environment.GetEnvironmentVariable("NURMARKET_RECEIPT_SAMPLES");
        foreach (var mm in new[] { 58, 80 })
        {
            Paper(mm);
            var dots = ReceiptLayout.RasterWidthPixels;
            foreach (var (name, text, url) in new[]
                     {
                         ($"compact_{mm}mm_fiscal.png", FiscalText(), (string?)null),
                         ($"compact_{mm}mm.png", CartText(), LinkUrl),
                         ($"compact_{mm}mm_no_qr.png", CartText(), null),
                     })
            {
                using var picture = CompactReceiptRaster.RenderReceipt(text, dots, ReceiptLayout.CharWidth, url);
                if (url != null || name.Contains("fiscal"))
                    Decode(picture).Should().NotBeNull(name);
                if (string.IsNullOrWhiteSpace(folder))
                    continue;
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, name), CompactReceiptRaster.ToPng(picture));
            }
        }
    }

    private static string? Decode(SKBitmap picture)
    {
        var gray = new byte[picture.Width * picture.Height];
        for (var y = 0; y < picture.Height; y++)
            for (var x = 0; x < picture.Width; x++)
                gray[y * picture.Width + x] = picture.GetPixel(x, y).Red;
        var reader = new BarcodeReaderGeneric { Options = new ZXing.Common.DecodingOptions { TryHarder = true, PossibleFormats = new[] { BarcodeFormat.QR_CODE } } };
        return reader.Decode(new RGBLuminanceSource(gray, picture.Width, picture.Height, RGBLuminanceSource.BitmapFormat.Gray8))?.Text;
    }
}
