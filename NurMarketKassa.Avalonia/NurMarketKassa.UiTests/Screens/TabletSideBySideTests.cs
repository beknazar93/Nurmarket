using NurMarketKassa.AvaloniaHost.Services;
using Xunit;

namespace NurMarketKassa.UiTests.Screens;

/// <summary>2026-12-10 (владелец: «планшет/терминал в альбомной — каталог и чек рядом, а не двумя вкладками»): правило выбора вкладок «Товары / Чек» по форме аппарата
/// (DeviceForm.HandheldUsesTabs). Телефоны и книжное положение — вкладки; альбомный экран от 900×540 dp — рядом; Windows (не «ручной» аппарат) — вкладок из-за формы нет.</summary>
public sealed class TabletSideBySideTests
{
    [Theory]
    // телефон (Redmi 12: 393×894 dp) — вкладки и в книжной, и боком
    [InlineData(true, false, 393, 894, true)]
    [InlineData(true, true, 393, 894, true)]
    // телефон-«лопата» боком: короткая сторона < 540
    [InlineData(true, false, 430, 932, true)]
    // планшет 10" 1280×800 dp: боком — рядом; книжное — вкладки
    [InlineData(true, false, 800, 1280, false)]
    [InlineData(true, true, 800, 1280, true)]
    // Sunmi T2 Mini 1920×1080 при 240 dpi = 1280×720 dp; 1366×768 при 160 dpi
    [InlineData(true, false, 720, 1280, false)]
    [InlineData(true, false, 768, 1366, false)]
    // планшет 7" 600×960 dp: ровно на пороге — рядом
    [InlineData(true, false, 600, 960, false)]
    // 7" 600×900 — граница 900 включительно; 600×880 — слишком узко
    [InlineData(true, false, 600, 900, false)]
    [InlineData(true, false, 600, 880, true)]
    // не «ручной» аппарат (Windows, кассовый терминал) — вкладок из-за формы нет
    [InlineData(false, false, 393, 894, false)]
    [InlineData(false, true, 800, 1280, false)]
    public void HandheldUsesTabs_Rule(bool handheld, bool portrait, double shortDp, double longDp, bool expectedTabs)
        => Assert.Equal(expectedTabs, DeviceForm.HandheldUsesTabs(handheld, portrait, shortDp, longDp));

    [Fact]
    public void HandheldUsesTabs_UnknownScreenSize_KeepsTabs()
    {
        // Размер экрана аппарата не определён (0) — как раньше: вкладки.
        Assert.True(DeviceForm.HandheldUsesTabs(true, false, 0, 0));
    }

    // 2026-12-11 (аудит Android 11.12, п. 1.3): подсказка допродажи прячется по размеру аппарата, а не окна.
    [Theory]
    [InlineData(393, true)]   // телефон
    [InlineData(599, true)]
    [InlineData(600, false)]  // планшет 7"
    [InlineData(720, false)]  // Sunmi T2 Mini FHD
    [InlineData(0, false)]    // неизвестно — не телефон
    public void IsPhoneScreen_ByDeviceShortSide(double shortDp, bool phone)
        => Assert.Equal(phone, DeviceForm.IsPhoneScreen(shortDp));

    // 2026-12-11 (аудит Android 11.12, повтор п. 6.2): USB-сканер штрихкодов — HID-клавиатура; по названию устройства его не считаем клавиатурой («Ctrl+K» не нужен).
    [Theory]
    [InlineData("Symbol Bar Code Scanner", true)]
    [InlineData("Honeywell Imaging 1900", true)]
    [InlineData("NLS-FR40 Barcode Reader", true)]
    [InlineData("2D Imager", true)]
    [InlineData("Logitech USB Keyboard", false)]
    [InlineData("HID Keyboard", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void LooksLikeBarcodeScanner_ByDeviceName(string? name, bool scanner)
        => Assert.Equal(scanner, DeviceForm.LooksLikeBarcodeScanner(name));
}
