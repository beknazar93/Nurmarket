using System.Text.Json;
using FluentAssertions;
using NurMarketKassa.Services;

namespace NurMarketKassa.Tests.Coupons;

/// <summary>2026-12-10: скидочные купоны — текст ленты 58 / 80 мм (строки не шире ленты, QR строкой «QR&lt;TAB&gt;код», логотип по желанию), хранилище кодов на этом ПК
/// (зашифровано, кода нет в открытом виде), подсчёт чеков клиента для статуса посещаемости.</summary>
public sealed class CouponPrintTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "coupon-print-" + Guid.NewGuid().ToString("N")[..8]);
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);

    public CouponPrintTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* временная папка */ }
    }

    private static CouponCard Card(string? client = "Айгуль Темирова", string? status = "Постоянник", string? logo = null, decimal? min = 500, DateTimeOffset? until = null) =>
        new("NMC7K2M9XQ4HA", "Магазин Нур", "СКИДОЧНЫЙ КУПОН", "10 %", client, status, 7, 6, until ?? Now.AddDays(30), min,
            "Спасибо, что вы с нами! Ждём вас снова в нашем магазине.", "Один купон — один чек. Не суммируется с другими скидками.", logo);

    [Theory]
    [InlineData(32)]
    [InlineData(42)]
    [InlineData(48)]
    public void Ribbon_LinesFitTheTape_AndQrCarriesOnlyTheCode(int width)
    {
        var text = CouponPrint.RibbonText(Card(), width);
        foreach (var line in text.Split('\n').Where(l => !l.StartsWith("QR\t") && !l.StartsWith("LOGO\t")))
            line.Length.Should().BeLessOrEqualTo(width, $"строка «{line}» не шире ленты {width}");
        var qr = text.Split('\n').Single(l => l.StartsWith("QR\t"));
        qr.Should().Be("QR\tNMC7K2M9XQ4HA", "в QR только код: ни телефона, ни имени");
        text.Should().Contain("СКИДКА 10 %").And.Contain("Для: Айгуль Темирова").And.Contain("Статус: Постоянник").And.Contain("Применений: 6 из 7")
            .And.Contain("Действует до 09.01.2027").And.Contain("500").And.Contain("Магазин Нур");
        text.Split('\n').Count(l => l.Contains("NMC7K2M9XQ4HA")).Should().Be(2, "код в QR и подписью под ним — для ручного ввода");
    }

    [Fact]
    public void Ribbon_Bearer_NoClientNoStatus_NoExpiry_NoLogoLine()
    {
        var text = CouponPrint.RibbonText(Card(client: null, status: null, until: null) with { ValidUntil = null, MinReceipt = null }, 32);
        text.Should().Contain("На предъявителя").And.Contain("Без срока");
        text.Should().NotContain("Статус:").And.NotContain("Для:").And.NotContain("LOGO");
        text.Should().NotContain("На чек от");
    }

    [Fact]
    public void Ribbon_Logo_IsFirstLine_WhenPathGiven()
    {
        var text = CouponPrint.RibbonText(Card(logo: @"C:\logo.png"), 32);
        text.Split('\n')[0].Should().Be("LOGO\t" + @"C:\logo.png");
    }

    [Fact]
    public void Ribbon_LongWordsAndTexts_AreWrapped_NeverCut()
    {
        var card = Card() with { Text = new string('Ы', 80), Terms = "Очень длинное условие, которое обязано целиком уместиться на узкой ленте без обрезания слов и потери текста." };
        var text = CouponPrint.RibbonText(card, 32);
        text.Replace("\n", "").Replace(" ", "").Should().Contain(new string('Ы', 80), "длинное слово разбито по строкам, а не потеряно");
        text.Should().Contain("потери");
    }

    [Fact]
    public void CodeVault_IsEncrypted_RoundTrips_AndPrunes()
    {
        var path = Path.Combine(_dir, "coupon-codes.dat");
        var vault = new CouponCodeVault(path);
        vault.Save("id-1", "NMC7K2M9XQ4HA");
        vault.Save("id-2", "nmcaaaaaaaaaa");
        File.ReadAllText(path).Should().NotContain("NMC7K2M9XQ4HA", "код на диске не лежит открытым текстом");
        new CouponCodeVault(path).TryGet("id-1").Should().Be("NMC7K2M9XQ4HA");
        vault.TryGet("id-2").Should().Be("NMCAAAAAAAAAA");
        vault.TryGet("nope").Should().BeNull();
        vault.Prune(new[] { "id-2" });
        vault.TryGet("id-1").Should().BeNull();
        vault.TryGet("id-2").Should().NotBeNull();
    }

    [Fact]
    public void CodeVault_BrokenFile_ReadsAsEmpty_AndIsRewritten()
    {
        var path = Path.Combine(_dir, "coupon-codes.dat");
        File.WriteAllBytes(path, [1, 2, 3, 4, 5]);
        var vault = new CouponCodeVault(path);
        vault.TryGet("x").Should().BeNull();
        vault.Save("x", "NMC2222222222");
        vault.TryGet("x").Should().Be("NMC2222222222");
    }

    [Fact]
    public void AppliedStore_KeepsOnlyOpenReceipts()
    {
        var store = new CouponAppliedStore(Path.Combine(_dir, "coupon-applied.json"));
        store.Set(new CouponAppliedEntry { SessionId = "s1", CouponId = "c1", Percent = "10" });
        store.Set(new CouponAppliedEntry { SessionId = "s2", CouponId = "c2", Total = "100" });
        store.Set(new CouponAppliedEntry { SessionId = "s1", CouponId = "c3", Percent = "5" });
        store.Get("s1")!.CouponId.Should().Be("c3", "на вкладке один купон — последний");
        store.Keep(new[] { "s2" });
        store.Get("s1").Should().BeNull();
        store.Get("s2")!.Total.Should().Be("100");
        store.Remove("s2");
        store.Get("s2").Should().BeNull();
    }

    [Fact]
    public void VisitCounter_CountsOnlyRecentNotCancelledReceipts()
    {
        using var doc = JsonDocument.Parse("""
        [
          {"created_at":"2026-12-09T10:00:00Z","status":"paid"},
          {"created_at":"2026-11-20T10:00:00Z"},
          {"created_at":"2026-10-01T10:00:00Z","status":"paid"},
          {"created_at":"2026-12-01T10:00:00Z","status":"cancelled"},
          {"created_at":"2026-12-02T10:00:00Z","status":"returned"},
          {"created_at":"не дата"},
          {"status":"paid"},
          5
        ]
        """);
        ClientVisitCounter.CountReceipts(doc.RootElement.EnumerateArray(), Now, 90).Should().Be(3, "три чека за 90 дней: 09.12, 20.11 и 01.10 (70 дней назад); отменённый, возвращённый и без даты не считаются");
        ClientVisitCounter.CountReceipts(doc.RootElement.EnumerateArray(), Now, 30).Should().Be(2);
    }
}
