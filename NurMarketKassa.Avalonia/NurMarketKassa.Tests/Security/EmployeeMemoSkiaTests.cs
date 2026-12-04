using FluentAssertions;
using NurMarketKassa.Services;
using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace NurMarketKassa.Tests.Security;

/// <summary>2026-12-04 (1.18.2, задача 6 «памятка входа»): на листе A4 — имя, роль, магазин, логин, пароль целиком, адрес входа, предупреждение и (по желанию) QR;
/// ничего не вылезает за лист и не налезает; QR читается сканером; пароль не «утекает» через ToString.</summary>
public sealed class EmployeeMemoSkiaTests
{
    private const string Code = "NMBADGE:v1:a1b2c3d4e5f6:00112233445566778899aabbccddeeff";
    private const string Password = "Qx7!lI1O0-pass";

    private static EmployeeMemo Memo(bool badge, string login = "kassir.test@example.kg", string password = Password, string name = "Айгерим Абдыкадырова") => new()
    {
        Name = name,
        Role = "Кассир",
        Store = "Магазин «Нур»",
        StoreAddress = "Бишкек, ул. Тестовая, 1",
        Login = login,
        Password = password,
        Badge = badge ? new CashierBadgeCard(Code, name, "Кассир", "Магазин «Нур»", new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero)) : null,
    };

    private static void AllInside(EmployeeMemoSkia.Scene s)
    {
        foreach (var (text, box) in s.Texts)
        {
            box.Left.Should().BeGreaterThanOrEqualTo(0, text);
            box.Right.Should().BeLessThanOrEqualTo(s.Width + 0.01f, "строка не вылезает за лист: " + text);
            box.Bottom.Should().BeLessThanOrEqualTo(s.Height + 0.01f, text);
        }
        for (var i = 0; i < s.Texts.Count; i++)
            for (var j = i + 1; j < s.Texts.Count; j++)
            {
                var a = s.Texts[i].Box;
                a.Inflate(0, -0.5f);
                a.IntersectsWith(s.Texts[j].Box).Should().BeFalse($"строки не налезают: «{s.Texts[i].Text}» и «{s.Texts[j].Text}»");
            }
        if (s.Qr.Width > 0)
        {
            s.Qr.Bottom.Should().BeLessThanOrEqualTo(s.Height);
            foreach (var (text, box) in s.Texts)
                box.IntersectsWith(s.Qr).Should().BeFalse("текст не лежит на QR: " + text);
        }
        s.Warning.Bottom.Should().BeLessThanOrEqualTo(s.Height);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Scene_HasLoginPasswordAddressWarning_AllOnThePage(bool badge)
    {
        var s = EmployeeMemoSkia.BuildScene(Memo(badge));
        var all = string.Join("|", s.Texts.Select(t => t.Text));
        all.Should().Contain("Айгерим").And.Contain("Кассир").And.Contain("Магазин").And.Contain("ул. Тестовая")
            .And.Contain("kassir.test@example.kg").And.Contain(Password).And.Contain("https://").And.Contain("Храните памятку надёжно");
        all.Contains("QR-ключ").Should().Be(badge);
        (s.Qr.Width > 80).Should().Be(badge);
        AllInside(s);
    }

    [Fact]
    public void LongLoginAndPassword_AreWrapped_NeverCut()
    {
        var login = new string('a', 70) + "@" + new string('b', 40) + ".kg";
        var password = new string('W', 90);
        var s = EmployeeMemoSkia.BuildScene(Memo(true, login, password, string.Concat(Enumerable.Repeat("Абдурахманов-Кыргызбаев ", 6))));
        var joined = string.Concat(s.Texts.Select(t => t.Text));
        joined.Should().Contain(login).And.Contain(password, "логин и пароль на листе целиком");
        AllInside(s);
    }

    [Fact]
    public void Png_QrReadsBack_And_PdfIsPdf()
    {
        var png = EmployeeMemoSkia.RenderPng(Memo(true), dpi: 150);
        using var bmp = SKBitmap.Decode(png);
        using var gray = bmp.Copy(SKColorType.Gray8);
        var reader = new BarcodeReaderGeneric { Options = new DecodingOptions { TryHarder = true, PossibleFormats = new[] { BarcodeFormat.QR_CODE } } };
        reader.Decode(new RGBLuminanceSource(gray.Bytes, gray.Width, gray.Height, RGBLuminanceSource.BitmapFormat.Gray8))?.Text.Should().Be(Code);

        var pdf = EmployeeMemoSkia.CreatePdf(Memo(false));
        System.Text.Encoding.ASCII.GetString(pdf, 0, 5).Should().Be("%PDF-");
    }

    [Fact]
    public void ToString_DoesNotRevealThePassword()
    {
        Memo(true).ToString().Should().NotContain(Password).And.NotContain(Code);
    }
}
