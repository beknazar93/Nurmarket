namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>2026-10-04, владелец: «раздели каталог и корзину для всех мобильных устройств». Какой аппарат под
/// кассой: телефон или планшет (экран до 11") — или стационарный кассовый терминал. Задаёт Android-часть при
/// запуске (AndroidBootstrap); в Windows всегда false.</summary>
public static class DeviceForm
{
    /// <summary>Телефон или планшет: каталог и чек — два экрана с переключателем «Товары / Чек»
    /// в любом положении экрана (MainWindow.ApplyPortraitLayout).</summary>
    public static bool IsHandheld { get; set; }

    // 2026-12-10 (владелец: «делай всё, как рекомендуешь» — планшет/терминал Sunmi T2 Mini в альбомной): на большом экране каталог и чек помещаются
    // рядом (как на компьютере), вкладки «Товары / Чек» нужны только телефону и книжному положению. Размеры экрана аппарата в точках (dp) ставит
    // Android-часть при запуске (AndroidBootstrap); порог — по ширине/высоте экрана, а не по платформе. Телефон боком (≈ 900×400 dp) под порог не попадает.
    /// <summary>Меньшая сторона экрана аппарата, dp (не зависит от поворота); 0 — неизвестна.</summary>
    public static double ScreenShortDp { get; set; }

    /// <summary>Большая сторона экрана аппарата, dp; 0 — неизвестна.</summary>
    public static double ScreenLongDp { get; set; }

    /// <summary>Альбомный планшет/терминал: большая сторона не меньше этого (каталог ≥ 470 + чек ≥ 490 точек рядом).</summary>
    public const double SideBySideMinLongDp = 900;

    /// <summary>…и меньшая не меньше этого (телефон боком — до ≈ 430 dp, планшет 7" — 600 dp).</summary>
    public const double SideBySideMinShortDp = 540;

    /// <summary>Нужны ли вкладки «Товары / Чек» из-за формы аппарата: телефон — всегда; планшет/терминал — только в книжном положении.
    /// Чистая функция (тесты). <paramref name="portrait"/> — окно выше, чем шире.</summary>
    public static bool HandheldUsesTabs(bool handheld, bool portrait, double shortDp, double longDp) =>
        handheld && (portrait || shortDp < SideBySideMinShortDp || longDp < SideBySideMinLongDp);

    /// <summary>2026-12-11 (аудит Android 11.12, п. 1.2): у аппарата есть физическая клавиатура (Android: Configuration.Keyboard ≠ NoKeys). На сенсорном Android без неё
    /// подсказки сочетаний клавиш («Ctrl+K») не показываем. Windows/Linux — true; ставит AndroidBootstrap.</summary>
    public static bool HasHardwareKeyboard { get; set; } = true;

    /// <summary>2026-12-11 (аудит Android 11.12, п. 6.2 адаптивности): USB-сканер штрихкодов для Android — такая же HID-клавиатура, и по <c>Configuration.Keyboard</c>
    /// от настоящей не отличается. Отличаем по названию устройства (InputDevice.Name): «Barcode Scanner», «Symbol/Zebra», «Honeywell», «Datalogic», «Newland», «Scanner»,
    /// «2D Imager» и т. п. Чистая функция (тесты). Сканер с нейтральным названием («HID Keyboard») отличить нельзя — тогда «Ctrl+K» покажется (мелочь).</summary>
    public static bool LooksLikeBarcodeScanner(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
            return false;
        foreach (var word in ScannerNameWords)
            if (deviceName.Contains(word, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static readonly string[] ScannerNameWords =
    [
        "scan", "barcode", "bar code", "imager", "symbol", "zebra", "honeywell", "datalogic", "newland", "opticon", "metrologic", "cino", "sunmi scanner", "reader", "qr code",
    ];

    /// <summary>2026-12-11 (аудит Android 11.12, п. 1.3): телефон по размеру АППАРАТА (меньшая сторона экрана &lt; 600 dp), а не окна: открытая экранная клавиатура
    /// или разделённый экран на планшете телефоном его не делают. 0 (неизвестно) — не телефон.</summary>
    public const double PhoneMaxShortDp = 600;

    public static bool IsPhoneScreen(double shortDp) => shortDp > 0 && shortDp < PhoneMaxShortDp;

    /// <summary>2026-12-11 (аудит Android 11.12, п. 6.2 и 2.1): раскладка окна кассы «как на Android» (плитки каталога, порог плотного чека 800, нижняя строка с камерой).
    /// На Android — всегда; в Windows — только в UI-тестах (<see cref="AndroidLayoutForTests"/>), чтобы снимать эталоны Android-терминала 1366×768 и 1280×720.</summary>
    public static bool AndroidLayout => OperatingSystem.IsAndroid() || AndroidLayoutForTests;

    /// <summary>Только для UI-тестов: окно кассы раскладывается как на Android (ставить до создания окна).</summary>
    public static bool AndroidLayoutForTests { get; set; }

    /// <summary><see cref="HandheldUsesTabs(bool,bool,double,double)"/> для этого аппарата.</summary>
    public static bool HandheldUsesTabs(bool portrait) => HandheldUsesTabs(IsHandheld, portrait, ScreenShortDp, ScreenLongDp);
}
