using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Checkout;

/// <summary>2026-12-05 (жалоба владельца: «новый чек ведь минимальный!»): при «Компактном чеке» PDF — плотный; выключен — прежний.
/// Данные вымышленные. Задана NURMARKET_PREVIEW_DIR — образцы PDF «в долг» складываются туда (посмотреть глазами).</summary>
public sealed class CompactReceiptPdfTests : IDisposable
{
    public void Dispose() => ReceiptStyle.Override = null;

    private static SaleReceiptCardData Debt(bool qr)
    {
        var d = new SaleReceiptCardData
        {
            Shop = "Дүкөн «Өрүк» — азык-түлүк", Inn = "00000000000000", Address = "Бишкек ш., Үлгү көчөсү, 1",
            Number = "1601", Shift = "12", DateTimeText = "05.12.2026 14:35", Cashier = "Үсөнова Нургүл", Cashbox = "Касса №1",
            Client = "Өмүрбеков Эңилчек Токтосунович", Title = SaleReceiptCardData.TitleText(false),
            Status = SaleReceiptCardData.StatusKind.Debt, TotalLabel = "ИТОГО", TotalText = "12 480,50 сом",
            QrUrl = qr ? "https://market.example.invalid/receipt/0000000000-1111-2222-3333-444444444444" : null,
        };
        d.Lines.Add(new SaleReceiptCardData.Line("Ун «Алтын дан» 1-сорт, 50 кг кап — өтө узун аталыштагы товар, үстүнкү катарга батпайт", "2 шт × 2 450", "4 900", null));
        d.Lines.Add(new SaleReceiptCardData.Line("Май өсүмдүк 5 л", "3 шт × 780", "2 220", "скидка −120"));
        d.Lines.Add(new SaleReceiptCardData.Line("Эт (уй) салмак менен", "7,845 кг × 683,30", "5 360,50", null, Returned: "кайтарылды: 1 кг"));
        d.BeforeTotal.Add(new SaleReceiptCardData.Row("Сумма без скидки", "12 600,50"));
        d.BeforeTotal.Add(new SaleReceiptCardData.Row("Скидка", "−120", 2));
        d.Payment.Add(new SaleReceiptCardData.Row("Оплата", "В долг"));
        d.Payment.Add(new SaleReceiptCardData.Row("Внесено", "2 000"));
        d.Payment.Add(new SaleReceiptCardData.Row("Долг", "10 480,50", 1));
        d.Payment.Add(new SaleReceiptCardData.Row("Вернуть до", "05.01.2027", 1));
        d.Payment.Add(new SaleReceiptCardData.Row(SaleReceiptCardData.DebtPaidLaterLabel, "3 000"));
        d.Payment.Add(new SaleReceiptCardData.Row("06.12.2026 · наличными", "1 000"));
        d.Payment.Add(new SaleReceiptCardData.Row("08.12.2026 · безналом", "2 000"));
        d.Payment.Add(new SaleReceiptCardData.Row("Остаток долга сейчас", "7 480,50", 1));
        d.Payment.Add(new SaleReceiptCardData.Row("Телефон клиента", "+996 ••• ••• 000"));
        return d;
    }

    private static (double Width, double Height) PageSize(byte[] pdf)
    {
        var m = Regex.Match(Encoding.Latin1.GetString(pdf), @"/MediaBox\s*\[\s*0\s+0\s+([\d.]+)\s+([\d.]+)\s*\]");
        m.Success.Should().BeTrue();
        return (double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Compact_PdfIsMuchShorter_SameWidth(bool qr)
    {
        ReceiptStyle.Override = false;
        var usual = ReceiptSkiaPdf.Render(Debt(qr));
        ReceiptStyle.Override = true;
        var compact = ReceiptSkiaPdf.Render(Debt(qr));

        PageSize(compact).Width.Should().BeApproximately(PageSize(usual).Width, 0.5);
        PageSize(compact).Height.Should().BeLessThan(PageSize(usual).Height * 0.92);

        if (Environment.GetEnvironmentVariable("NURMARKET_PREVIEW_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"compact-debt{(qr ? "-qr" : "")}.pdf"), compact);
            File.WriteAllBytes(Path.Combine(dir, $"usual-debt{(qr ? "-qr" : "")}.pdf"), usual);
        }
    }

    [Fact]
    public void Create_FollowsTheCompactSetting()
    {
        var path = Path.Combine(Path.GetTempPath(), "nm-compact-" + Guid.NewGuid().ToString("N")[..8] + ".pdf");
        try
        {
            ReceiptStyle.Override = true;
            ReceiptPaperPdf.Create(Debt(false), path);
            var compact = PageSize(File.ReadAllBytes(path));
            compact.Should().Be(PageSize(ReceiptSkiaPdf.RenderCompact(Debt(false))));

            ReceiptStyle.Override = false;
            ReceiptPaperPdf.Create(Debt(false), path);
            File.ReadAllBytes(path).Length.Should().BeGreaterThan(1000);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
