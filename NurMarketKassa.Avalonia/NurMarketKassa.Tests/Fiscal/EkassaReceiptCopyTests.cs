using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;
using NurMarketKassa.Services.Fiscal;
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Tests.Checkout;
using NurMarketKassa.Tests.Infrastructure;
using Xunit;
using static NurMarketKassa.Tests.Wave1.ScenarioSupport;

namespace NurMarketKassa.Tests.Fiscal;

/// <summary>2026-12-04: копия фискального чека eKassa из «Истории чеков» — только чтение, пометка «КОПИЯ», реквизиты и суммы только с сервера.
/// Настоящие чеки не пробиваются, на принтер ничего не уходит (проверяются байты).</summary>
public sealed partial class EkassaCompactReceiptTests
{
    private const string ServerReturnText = "СЕРВЕРНЫЙ ВОЗВРАТ ЕКАССЫ\nИТОГ 650.00\nQR\t" + ReturnQr;

    private static string Card(string saleId, string extra) => "{\"id\":\"" + saleId + "\"" + (extra.Length > 0 ? "," + extra : "") + "}";

    private static string ReturnsField(string status = "ok", string text = ServerReturnText) => "\"ekassa\":{\"status\":\"ok\"},\"ekassa_fiscal\":{\"returns\":"
        + new JsonObject { ["ret-test-1"] = new JsonObject { ["status"] = status, ["fd_number"] = 1240, ["receipt_txt"] = text } }.ToJsonString() + "}";

    private static JsonElement CardEl(string extra) => El(JsonNode.Parse(Card("s", extra))!);

    private static int Count(string all, string part) => all.Split(part).Length - 1;

    private static byte[] CopyBytes(string text)
    {
        text.Should().StartWith(FiscalServerReceipt.Marker + EkassaReceiptCopy.Flag);
        return EscPosTextReceiptPrinter.BuildFiscalPayload(Cfg(), text[FiscalServerReceipt.Marker.Length..]);
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("\"status\":\"paid\",\"fiscal_status\":\"none\"", 0)]
    [InlineData("\"ekassa\":{\"status\":\"error\"}", 0)]
    [InlineData("\"ekassa\":{\"status\":\"pending\"}", 0)]
    [InlineData("\"ekassa\":null,\"ekassa_fiscal\":{\"returns\":{}}", 0)]
    [InlineData("\"ekassa\":{\"status\":\"ok\",\"fd_number\":1234}", 1)]
    [InlineData("\"fiscal_status\":\"accepted\",\"fiscal_doc_number\":\"7\"", 1)]
    [InlineData("\"ekassa_fiscal\":{\"status\":\"ok\"}", 1)]
    public void Copy_Available_OnlyWhenPunched(string extra, int count) => EkassaReceiptCopy.Available(CardEl(extra)).Should().HaveCount(count);

    [Fact]
    public void Copy_Available_SaleAndPunchedReturns()
    {
        EkassaReceiptCopy.Available(CardEl(ReturnsField())).Should().Equal(new EkassaReceiptCopy.Doc(null, 0), new EkassaReceiptCopy.Doc("ret-test-1", 1240));
        EkassaReceiptCopy.Available(CardEl(ReturnsField("pending"))).Should().Equal(new EkassaReceiptCopy.Doc(null, 0));
    }

    [Theory]
    [InlineData(58, false)]
    [InlineData(80, false)]
    [InlineData(58, true)]
    [InlineData(80, true)]
    public void Copy_Sale_MarkedTwice_OneReceipt(int mm, bool compact)
    {
        Paper(mm);
        ReceiptStyle.Override = compact;

        var payload = CopyBytes(EkassaReceiptCopy.FromSaleAnswer(El(SaleAnswer()))!);

        var printed = Ansi(payload);
        Count(printed, "КОПИЯ").Should().Be(2, "пометка сверху и снизу");
        Cuts(payload).Should().Be(1);
        EscPosQrReader.Read(payload).Should().ContainSingle().Which.Text.Should().Be(SaleQr);
        if (compact)
            printed.Should().Contain("Кассовый чек").And.Contain("1495.12").And.NotContain("СЕРВЕРНЫЙ").And.NotContain("FISCAL").And.NotContain("COPY");
        else
            printed.Should().Contain("СЕРВЕРНЫЙ ЧЕК ЕКАССЫ\nИТОГ 1495.12\n").And.NotContain("Кассовый чек").And.NotContain("FISCAL").And.NotContain("COPY");
    }

    /// <summary>2026-12-05: копия чека со скидкой на чек, «Получено» и «Сдачей» — те же строки, что у первой печати.</summary>
    [Theory]
    [InlineData(58)]
    [InlineData(80)]
    public void Copy_Sale_Discount_Received_Change(int mm)
    {
        Paper(mm);

        var copy = EkassaReceiptCopy.FromSaleAnswer(El(DiscountedAnswer()))!;

        var payload = CopyBytes(copy);
        Ansi(payload).Should().Contain("Скидка на чек:").And.Contain("-536.86").And.Contain("Получено:").And.Contain("1000.00")
            .And.Contain("Сдача:").And.Contain("41.74").And.NotContain("СЕРВЕРНЫЙ");
        Count(Ansi(payload), "КОПИЯ").Should().Be(2);
        Cuts(payload).Should().Be(1);

        var body = copy[(FiscalServerReceipt.Marker + EkassaReceiptCopy.Flag).Length..];
        var raster = body[..body.IndexOf(EkassaCompactReceipt.FallbackSeparator, StringComparison.Ordinal)];
        Printed(raster).Should().OnlyContain(l => l.Length <= ReceiptLayout.CharWidth);
        using var picture = CompactReceiptRaster.RenderReceipt(raster, ReceiptLayout.RasterWidthPixels, ReceiptLayout.CharWidth);
        Decode(picture).Should().Be(SaleQr);
        var folder = Environment.GetEnvironmentVariable("NURMARKET_RECEIPT_SAMPLES");
        if (!string.IsNullOrWhiteSpace(folder))
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, $"ekassa_copy_discount_change_{mm}mm.png"), CompactReceiptRaster.ToPng(picture));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Copy_Return_Marked(bool compact)
    {
        ReceiptStyle.Override = compact;

        var payload = CopyBytes(EkassaReceiptCopy.AsCopy(EkassaCompactReceipt.Compose(ServerReturnText, El(ReturnAnswer()), "ret-test-1", 1240)));

        Count(Ansi(payload), "КОПИЯ").Should().Be(2);
        EscPosQrReader.Read(payload).Should().ContainSingle().Which.Text.Should().Be(ReturnQr);
        Cuts(payload).Should().Be(1);
        if (compact)
            Ansi(payload).Should().Contain("Возврат прихода").And.NotContain("СЕРВЕРНЫЙ").And.NotContain("1495.12");
        else
            Ansi(payload).Should().Contain("СЕРВЕРНЫЙ ВОЗВРАТ ЕКАССЫ\nИТОГ 650.00\n").And.NotContain("Возврат прихода");
    }

    /// <summary>Вид чека здесь любой: после await поток другой, а переопределение вида — на поток (виды проверены выше без сервера).</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("ret-test-1")]
    public async Task Copy_Load_OnlyReads(string? returnId)
    {
        ReceiptStyle.Override = null; // 2026-12-04: переопределение вида на поток — снять до await, чтобы не осталось на чужом
        using var fake = new FakeNurCrmServer();
        var saleId = "sale-copy-" + (returnId ?? "sale");
        fake.Json("GET", $"/api/main/pos/sales/{saleId}/", 200, Card(saleId, ReturnsField()));
        fake.Json("GET", $"/api/main/pos/sales/{saleId}/receipt/", 200, (returnId is null ? SaleAnswer() : ReturnAnswer()).ToJsonString());
        PosApp.SalesApi = new SalesApiService(await LoggedInAsync(fake));
        var before = fake.Server.LogEntries.Count();
        var printedBefore = FiscalServerReceipt.PrintedReturns.Count;

        var (text, problem) = await EkassaReceiptCopy.LoadAsync(saleId, new EkassaReceiptCopy.Doc(returnId, returnId is null ? 0 : 1240));

        problem.Should().BeNull();
        var payload = CopyBytes(text!);
        Count(Ansi(payload), "КОПИЯ").Should().Be(2);
        EscPosQrReader.Read(payload).Should().ContainSingle().Which.Text.Should().Be(returnId is null ? SaleQr : ReturnQr);
        var made = fake.Server.LogEntries.Skip(before).ToList();
        made.Should().NotBeEmpty().And.OnlyContain(e => e.RequestMessage!.Method == "GET", "копия только читает");
        FiscalServerReceipt.PrintedReturns.Count.Should().Be(printedBefore, "копия не мешает первой печати возврата");
    }

    [Theory]
    [InlineData(200, "{\"receipt_text\":\"ТОВАРНЫЙ ЧЕК\"}")]
    [InlineData(200, "{\"ekassa\":{\"status\":\"error\"},\"receipt_text\":\"ЧЕК\"}")]
    [InlineData(200, "{\"ekassa\":{\"status\":\"pending\"},\"receipt_text\":\"ЧЕК\"}")]
    [InlineData(200, "{\"ekassa\":{\"status\":\"ok\"}}")]
    [InlineData(200, "{\"ekassa\":{\"status\":\"ok\"},\"receipt_text\":\"Фискальный чек не получен\"}")]
    [InlineData(404, "{\"detail\":\"not found\"}")]
    [InlineData(500, "{\"detail\":\"boom\"}")]
    public async Task Copy_NothingOnServer_NothingToPrint(int status, string body)
    {
        ReceiptStyle.Override = null; // 2026-12-04: переопределение вида на поток — снять до await, чтобы не осталось на чужом
        using var fake = new FakeNurCrmServer();
        fake.Json("GET", "/api/main/pos/sales/sale-none/receipt/", status, body);
        PosApp.SalesApi = new SalesApiService(await LoggedInAsync(fake));

        var (text, problem) = await EkassaReceiptCopy.LoadAsync("sale-none", new EkassaReceiptCopy.Doc(null, 0));

        text.Should().BeNull();
        problem.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Copy_ReturnWithoutText_OrNoServer_NothingToPrint()
    {
        ReceiptStyle.Override = null; // 2026-12-04: переопределение вида на поток — снять до await, чтобы не осталось на чужом
        var doc = new EkassaReceiptCopy.Doc("ret-test-1", 1240);
        using var fake = new FakeNurCrmServer();
        fake.Json("GET", "/api/main/pos/sales/sale-empty/", 200, Card("sale-empty", ReturnsField(text: "")));
        PosApp.SalesApi = new SalesApiService(await LoggedInAsync(fake));
        (await EkassaReceiptCopy.LoadAsync("sale-empty", doc)).Text.Should().BeNull();

        fake.Server.Stop(); // нет связи
        var (text, problem) = await EkassaReceiptCopy.LoadAsync("sale-empty", doc);
        text.Should().BeNull();
        problem.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData(58, false)]
    [InlineData(80, false)]
    [InlineData(58, true)]
    [InlineData(80, true)]
    public void Copy_GraphicMode_Picture_QrDecodes_NoOwnQr(int mm, bool compact)
    {
        Paper(mm);
        ReceiptStyle.Override = compact;
        var copy = EkassaReceiptCopy.FromSaleAnswer(El(SaleAnswer()))!;
        var body = copy[(FiscalServerReceipt.Marker + EkassaReceiptCopy.Flag).Length..];
        var settings = new GraphicReceiptSettings { PaperWidthPixels = ReceiptLayout.RasterWidthPixels, ShowQrCode = true, QrCodePath = "нет-такого-файла.png" };

        EkassaReceiptCopy.BuildGraphicPayload(body, settings).Should().NotBeEmpty();
        settings.ShowQrCode.Should().BeFalse("свой QR на фискальный не наносится");

        var rasterText = compact
            ? body[..body.IndexOf(EkassaCompactReceipt.FallbackSeparator, StringComparison.Ordinal)]
            : EkassaReceiptCopy.ServerTextForRaster(body, ReceiptLayout.RasterWidthPixels);
        var printed = ReceiptLineStyle.Strip(ReceiptPrintPipeline.Prepare(rasterText, ReceiptLayout.CharWidth));
        Count(printed, "КОПИЯ").Should().Be(2);
        if (!compact)
            printed.Should().Contain("СЕРВЕРНЫЙ ЧЕК ЕКАССЫ").And.Contain("ИТОГ 1495.12");
        using var picture = CompactReceiptRaster.RenderReceipt(rasterText, ReceiptLayout.RasterWidthPixels, ReceiptLayout.CharWidth);
        Decode(picture).Should().Be(SaleQr);
        var folder = Environment.GetEnvironmentVariable("NURMARKET_RECEIPT_SAMPLES");
        if (!string.IsNullOrWhiteSpace(folder))
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, $"ekassa_copy_{(compact ? "compact" : "server")}_{mm}mm.png"), CompactReceiptRaster.ToPng(picture));
        }
    }
}
