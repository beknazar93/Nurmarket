namespace NurMarketKassa.AvaloniaHost.Services;

/// <summary>Страницы своей экранной клавиатуры.</summary>
public enum OwnKeyboardPage { Russian, Kyrgyz, English, Symbols, Digits }

/// <summary>2026-12-03 (владелец: «клавиатуру можно» — своя экранная клавиатура, максимально лёгкая): раскладки и место клавиатуры — без окон, проверяется тестом.</summary>
public static class OwnKeyboardLayout
{
    // Служебные клавиши (всё остальное — набираемый символ).
    public const string Shift = "{shift}", Back = "{back}", Enter = "{enter}", Space = "{space}", Language = "{lang}", Symbols = "{sym}",
        Letters = "{abc}", Left = "{left}", Right = "{right}", Hide = "{hide}";

    /// <summary>Ряды клавиш страницы: клавиша и её ширина в долях.</summary>
    public static IReadOnlyList<IReadOnlyList<(string Key, double Width)>> Rows(OwnKeyboardPage page) => page switch
    {
        OwnKeyboardPage.Russian => LetterRows("1234567890", "йцукенгшщзхъ", "фывапролджэ", "ячсмитьбюё"),
        OwnKeyboardPage.Kyrgyz => LetterRows("1234567890өүң", "йцукенгшщзхъ", "фывапролджэ", "ячсмитьбюё"),
        OwnKeyboardPage.English => LetterRows("1234567890", "qwertyuiop", "asdfghjkl", "zxcvbnm'-@"),
        OwnKeyboardPage.Symbols => new[]
        {
            Chars("1234567890"),
            Chars("+-*/=%№#()"),
            Chars("@&_\"':;!?$"),
            Chars("€<>[]|\\~").Append((Back, 2.0)).ToArray(),
            new (string, double)[] { (Letters, 1.6), (",", 1), (Space, 4), (".", 1), (Left, 1), (Right, 1), (Enter, 1.8), (Hide, 1) },
        },
        _ => new[]
        {
            new (string, double)[] { ("7", 1), ("8", 1), ("9", 1), (Back, 1) },
            new (string, double)[] { ("4", 1), ("5", 1), ("6", 1), (Left, 0.5), (Right, 0.5) },
            new (string, double)[] { ("1", 1), ("2", 1), ("3", 1), ("-", 1) },
            new (string, double)[] { (",", 1), ("0", 1), (".", 1), (Enter, 1) },
            new (string, double)[] { (Letters, 2), (Hide, 2) },
        },
    };

    private static (string, double)[] Chars(string chars) => chars.Select(c => (c.ToString(), 1.0)).ToArray();

    private static IReadOnlyList<IReadOnlyList<(string, double)>> LetterRows(string top, string first, string second, string third) => new[]
    {
        Chars(top).Append((Back, 1.6)).ToArray(),
        Chars(first),
        Chars(second),
        new (string, double)[] { (Shift, 1.6) }.Concat(Chars(third)).ToArray(),
        new (string, double)[] { (Symbols, 1.4), (Language, 1.4), (",", 1), (Space, 4), (".", 1), (Left, 1), (Right, 1), (Enter, 1.8), (Hide, 1) },
    };

    /// <summary>Следующий язык по клавише переключения.</summary>
    public static OwnKeyboardPage NextLanguage(OwnKeyboardPage page) => page switch
    {
        OwnKeyboardPage.Russian => OwnKeyboardPage.Kyrgyz,
        OwnKeyboardPage.Kyrgyz => OwnKeyboardPage.English,
        _ => OwnKeyboardPage.Russian,
    };

    /// <summary>2026-12-03 (живая проверка 1.18.2: клавиатура закрывала «Оплатить»): место окна-диалога над клавиатурой. Окно поднимается, а если выше свободной
    /// полосы — ужимается до неё. Всё в пикселях экрана: верх и высота окна, верх рабочей области, верх клавиатуры.</summary>
    public static (int Top, int Height) FitAbove(int windowTop, int windowHeight, int areaTop, int keyboardTop)
    {
        var height = Math.Min(windowHeight, Math.Max(0, keyboardTop - areaTop));
        return (Math.Clamp(windowTop, areaTop, Math.Max(areaTop, keyboardTop - height)), height);
    }

    /// <summary>Высота клавиатуры в точках по высоте рабочей области экрана.</summary>
    public static double HeightFor(double areaHeight) => Math.Clamp(areaHeight * 0.40, 232, 340);
}
