using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using FluentAssertions;
using NurMarketKassa.AvaloniaHost.ViewModels;
using NurMarketKassa.AvaloniaHost.Views.Customer;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;
using NurMarketKassa.UiTests.Harness;
using SkiaSharp;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-11-27, владелец: «Почему рекламный блок фото не работает в мониторе покупателя?». Причины в коде: при товарах в чеке и загруженном QR банка QR занимал
/// место рекламы всегда (реклама не показывалась, пока в чеке есть товары); «На пустом экране» не учитывалось; в «Минимале» рекламы не было вовсе; у рекламы с фото без текста
/// покупатель видел служебное «Здесь может отображаться акция…». Окно экрана покупателя в Avalonia.Headless, три вида, 1366×720; снимки для глаз (не эталоны):
/// %TEMP%\nurmarket-tests\ui-actual\custdisp-ad-*.png. Данные — временная папка прогона, боевые настройки не трогаются.</summary>
[Collection("UiScenarios")]
public sealed class CustomerDisplayAdvertisementUiTests
{
    public static IEnumerable<object[]> Styles() => new[] { "standard", "table", "minimal" }.Select(s => new object[] { s });

    private static string WritePng(string dir, string name, SKColor color)
    {
        using var bmp = new SKBitmap(400, 300);
        bmp.Erase(color);
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private static CustomerDisplayCartSnapshot OneItem() => new()
    {
        Lines = [new CustomerDisplayLine { Title = "Молоко 1 л", Barcode = "4870000000001", Quantity = 2, LineTotal = 190 }],
        Subtotal = 190,
        Total = 190,
    };

    private sealed class Rig : IDisposable
    {
        public required DirectoryInfo Dir { get; init; }
        public required string AdPath { get; init; }
        public required string QrPath { get; init; }
        public required CustomerDisplayStateService State { get; init; }
        public required CustomerDisplayViewModel Vm { get; init; }
        public required CustomerDisplayWindow Window { get; init; }
        private readonly CustomerDisplaySettings _savedSettings = UserPreferences.Instance.CustomerDisplay.Clone();
        private readonly Dictionary<string, string> _savedBanks = new(UserPreferences.Instance.BankQrPaths ?? new());
        public void Dispose()
        {
            Window.Close();
            UserPreferences.Instance.CustomerDisplay = _savedSettings;
            UserPreferences.Instance.BankQrPaths = _savedBanks;
            try { Dir.Delete(true); } catch { /* файл мог быть ещё занят окном */ }
        }
    }

    private static Rig Open(string style, CustomerDisplayAdvertisementPosition position = CustomerDisplayAdvertisementPosition.Right)
    {
        var dir = Directory.CreateTempSubdirectory("nm-custad-");
        var ad = WritePng(dir.FullName, "ad.png", SKColors.OrangeRed);
        var qr = WritePng(dir.FullName, "bank-qr.png", SKColors.Black);
        UserPreferences.Instance.BankQrPaths = new Dictionary<string, string> { ["MBank"] = qr };
        UserPreferences.Instance.DynamicPaymentQrEnabled = false;
        var settings = UserPreferences.Instance.CustomerDisplay.Clone();
        settings.AdvertisementEnabled = true;
        settings.AdvertisementTitle = "";
        settings.AdvertisementDescription = "";
        settings.AdvertisementImagePath = ad;
        settings.AdvertisementPosition = position;
        settings.DisplayStyle = style;
        settings.ShowPaymentQr = true;
        UserPreferences.Instance.CustomerDisplay = settings;
        var state = new CustomerDisplayStateService();
        var vm = new CustomerDisplayViewModel(state);
        var window = new CustomerDisplayWindow(vm) { Width = 1366, Height = 720 };
        window.Show();
        UiShot.Settle(3);
        return new Rig { Dir = dir, AdPath = ad, QrPath = qr, State = state, Vm = vm, Window = window };
    }

    private static void Snap(Window w, string name)
    {
        using var shot = UiShot.Render(w);
        using var image = SKImage.FromBitmap(shot);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        var dir = Path.Combine(Path.GetTempPath(), "nurmarket-tests", "ui-actual");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, $"custdisp-ad-{name}.png"), data.ToArray());
    }

    [AvaloniaTheory]
    [MemberData(nameof(Styles))]
    public async Task EmptyScreen_ShowsAdPhoto_WithoutOwnerPlaceholders_AndNoMinimalExclusion(string style)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        using var rig = Open(style);

        // «Минимал» на пустом экране показывает приветствие во всю ширину — рекламы там нет (так и задумано); в остальных видах фото рекламы стоит справа.
        if (style == "minimal")
        {
            rig.State.UpdateCart(OneItem());
            UiShot.Settle(3);
        }

        rig.Vm.InformationImagePath.Should().Be(rig.AdPath, style);
        var image = UiDrive.Find<Image>(rig.Window, "StaticImage");
        image.IsEffectivelyVisible.Should().BeTrue($"фото рекламы видно ({style})");
        image.Source.Should().BeOfType<Bitmap>($"фото рекламы загружено ({style})");
        UiDrive.AllText(rig.Window).Should().NotContain("Здесь может отображаться", "служебная подсказка владельца не для покупателя");
        rig.Vm.InformationDescription.Should().BeEmpty(style);
        Snap(rig.Window, $"{style}-empty");
    }

    [AvaloniaTheory]
    [MemberData(nameof(Styles))]
    public async Task WithItems_AdKeepsPlace_UntilCashierPicksQr(string style)
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        using var rig = Open(style);

        rig.State.UpdateCart(OneItem());
        UiShot.Settle(3);
        rig.Vm.HasPaymentQr.Should().BeFalse($"реклама включена — QR не занимает её место, пока кассир не выбрал оплату по QR ({style})");
        rig.Vm.InformationImagePath.Should().Be(rig.AdPath, style);
        UiDrive.Find<Image>(rig.Window, "StaticImage").Source.Should().NotBeNull(style);
        Snap(rig.Window, $"{style}-items");

        // Кассир выбрал оплату по QR — на оплате QR важнее рекламы.
        rig.State.SetSelectedBankQrPath(rig.QrPath);
        UiShot.Settle(3);
        rig.Vm.HasPaymentQr.Should().BeTrue(style);
        rig.Vm.InformationImagePath.Should().Be(rig.QrPath, style);
        Snap(rig.Window, $"{style}-qr");

        // Оплата закрыта без оплаты — снова реклама.
        rig.State.SetSelectedBankQrPath(null);
        UiShot.Settle(3);
        rig.Vm.InformationImagePath.Should().Be(rig.AdPath, style);
    }

    [AvaloniaFact]
    public async Task PositionEmptyScreen_NoAdNextToReceipt_QrAsBefore()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        using var rig = Open("table", CustomerDisplayAdvertisementPosition.EmptyScreen);

        rig.Vm.InformationImagePath.Should().Be(rig.AdPath, "пустой экран — реклама");
        rig.State.UpdateCart(OneItem());
        UiShot.Settle(3);
        rig.Vm.InformationImagePath.Should().Be(rig.QrPath, "«На пустом экране»: с товарами рекламы нет, как раньше — QR банка");
    }

    [AvaloniaFact]
    public async Task AdDisabled_ShowsNoAd_AndQrAsBefore()
    {
        await TestHost.WarmAsync();
        UiShot.Setup(UiTheme.Light, AppLanguage.Russian);
        using var rig = Open("standard");
        var off = UserPreferences.Instance.CustomerDisplay.Clone();
        off.AdvertisementEnabled = false;
        rig.Vm.ApplySettings(off);

        rig.Vm.InformationImagePath.Should().BeEmpty("реклама выключена");
        rig.Vm.HasInformationContent.Should().BeFalse();
        rig.State.UpdateCart(OneItem());
        UiShot.Settle(3);
        rig.Vm.InformationImagePath.Should().Be(rig.QrPath, "без рекламы QR показывается при товарах, как раньше");
    }
}
