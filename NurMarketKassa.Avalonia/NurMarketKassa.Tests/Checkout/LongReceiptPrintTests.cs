using System.Net;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using NurMarketKassa.Configuration;
using NurMarketKassa.Services;
using Xunit;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-10 (жалоба клиентов: «чек на 100 и более товаров выходит не весь»): лимит отправки на принтер считался только по байтам —
/// текстовый чек на 150 позиций (≈ 15 КБ) получал 8,4 с, а печатается 10–25 с; WinUSB / LPT (copy /b) / COM / Android обрывали передачу посреди чека.
/// Сетевой принтер терял хвост: закрытие соединения ждало досылки всего 3 с. Проверяем: все 150 позиций в байтах печати (текст и картинка),
/// лимит покрывает длину ленты, сетевая отправка доходит целиком до медленного принтера.</summary>
[Collection("UserPreferences")]
public sealed class LongReceiptPrintTests
{
    private const int Items = 150;

    static LongReceiptPrintTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private static string LongReceipt()
    {
        var sb = new StringBuilder();
        sb.AppendLine("МАГАЗИН");
        sb.AppendLine("Чек № 1");
        for (var i = 1; i <= Items; i++)
        {
            sb.AppendLine($"Товар {i:000}");
            sb.AppendLine($"  1 x 100 = 100");
        }
        sb.AppendLine("ИТОГО 15000");
        return sb.ToString();
    }

    [Fact]
    public void TextReceipt_150Items_AllItemsInPayload_AndTimeoutCoversPaper()
    {
        var cfg = new ReceiptPrinterSettings { Enabled = true, DevicePath = "COM1", TextEncoding = "wpc1251" };
        var payload = EscPosTextReceiptPrinter.BuildEscPosPayload(cfg, LongReceipt(), 32);
        var decoded = Encoding.GetEncoding(1251).GetString(payload).ToUpperInvariant(); // текстовый чек печатается заглавными

        for (var i = 1; i <= Items; i++)
            decoded.Should().Contain($"ТОВАР {i:000}", $"позиция {i} должна попасть в байты печати");
        decoded.Should().Contain("ИТОГО", "итог после последней позиции тоже печатается");

        var lines = PrinterPortService.EstimateFeedLines(payload);
        lines.Should().BeGreaterThanOrEqualTo(Items * 2, "каждая позиция — две строки ленты");
        var timeout = PrinterPortService.WriteTimeout(payload);
        // Старый лимит (8 с + байты / 40) — меньше 9 с; печать 300+ строк по ≈ 4 мм на 50–100 мм/с — 12–25 с.
        timeout.Should().BeGreaterThan(TimeSpan.FromSeconds(30));
        timeout.Should().BeGreaterThan(PrinterPortService.WriteTimeout(payload.Length));
        PrinterPortService.ComWriteTimeout(payload).Should().BeGreaterThanOrEqualTo(timeout);
    }

    [Fact]
    public void GraphicReceipt_150Items_BitmapHasAllLines_AndAllBandsSent()
    {
        var settings = new GraphicReceiptSettings();
        using var one = GraphicReceiptSkia.GenerateReceiptBitmap("МАГАЗИН\nТовар 001\n  1 x 100 = 100\nИТОГО 100", settings);
        using var full = GraphicReceiptSkia.GenerateReceiptBitmap(LongReceipt(), settings);

        // Картинка растёт на каждую из 149 добавленных позиций (две строки) — ни одна строка не обрезана по высоте.
        full.Height.Should().BeGreaterThanOrEqualTo((int)(one.Height + (Items - 1) * 2 * TestReceiptLineBuilder.CompactLineStepPx));

        var bytes = GraphicReceiptSkia.ConvertToEscPosRaster(full);
        var bands = (full.Height + 23) / 24;
        CountEscStar(bytes).Should().Be(bands, "все полосы картинки уходят на принтер");
        PrinterPortService.EstimateFeedLines(bytes).Should().BeGreaterThanOrEqualTo(bands);
        PrinterPortService.WriteTimeout(bytes).TotalMilliseconds.Should().BeGreaterThanOrEqualTo(8_000 + bands * 100.0 - 1);
    }

    [Fact]
    public void EstimateFeedLines_SkipsImageData()
    {
        // Полоса ESC * с байтами 0x0A внутри данных картинки — одна строка, а не 1 + 3·4.
        var band = new List<byte> { 0x1B, 0x2A, 33, 4, 0 };
        band.AddRange(Enumerable.Repeat((byte)0x0A, 12));
        band.Add(0x0A);
        PrinterPortService.EstimateFeedLines(band.ToArray()).Should().Be(1);
        PrinterPortService.EstimateFeedLines([0x1B, 0x64, 5]).Should().Be(5);
    }

    [Fact]
    public async Task Network_SlowPrinter_ReceivesWholeLongReceipt()
    {
        // Медленный «принтер»: маленький буфер приёма, читает ≈ 20 КБ/с — 120 КБ идут ≈ 6 с (раньше через 3 с соединение сбрасывалось).
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Server.ReceiveBufferSize = 4096;
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var sb = new StringBuilder();
        while (sb.Length < 120_000)
            sb.Append("Товар 001                     1 x 100 = 100\n");
        var payload = Encoding.UTF8.GetBytes(sb.ToString());

        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            client.ReceiveBufferSize = 4096;
            using var stream = client.GetStream();
            var buf = new byte[1024];
            var total = 0;
            while (true)
            {
                var n = await stream.ReadAsync(buf);
                if (n == 0)
                    break;
                total += n;
                await Task.Delay(50);
            }
            return total;
        });

        try
        {
            await Task.Run(() => NetworkPrinterAddress.Write($"TCP:127.0.0.1:{port}", payload, PrinterPortService.WriteTimeout(payload)));
            int received;
            try
            {
                received = await server.WaitAsync(TimeSpan.FromSeconds(60));
            }
            catch (IOException)
            {
                received = -1; // соединение сброшено — хвост потерян
            }
            received.Should().Be(payload.Length, "сетевой принтер должен получить чек целиком");
        }
        finally
        {
            listener.Stop();
        }
    }

    private static int CountEscStar(byte[] bytes)
    {
        var count = 0;
        var i = 0;
        while (i + 4 < bytes.Length)
        {
            if (bytes[i] == 0x1B && bytes[i + 1] == 0x2A)
            {
                var n = bytes[i + 3] + bytes[i + 4] * 256;
                count++;
                i += 5 + (bytes[i + 2] is 32 or 33 ? 3 : 1) * n;
            }
            else
            {
                i++;
            }
        }
        return count;
    }
}
