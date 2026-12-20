namespace Rongta.Editor;

/// <summary>2026-12-19: язык надписей, которые печатаются на бумажной этикетке («Упаковано», «Время», «ИТОГО, сом», «МОЙ МАГАЗИН»). По умолчанию — язык кассы,
/// но можно выбрать свой (на этикетке для покупателя язык бывает не тот, на котором работает кассир). Выбор хранится рядом с макетами (<see cref="ScaleHub.LabelLanguage"/>).
/// Подписи рисуются на компьютере картинкой, поэтому буквы любые (ү ө ң, ş ğ ı, o‘ g‘). Название товара и «/Кг», «Кг» печатают сами весы своим шрифтом: их язык этим не меняется.</summary>
public static class LabelLang
{
    public const string Auto = "auto";
    public static readonly IReadOnlyList<string> Codes = new[] { "ru", "ky", "en", "tr", "uz" };

    /// <summary>«auto» (как в кассе) или код языка.</summary>
    public static string Choice { get; set; } = Auto;

    /// <summary>Язык, на котором печатается этикетка сейчас.</summary>
    public static string Current => Codes.Contains(Choice) ? Choice : Codes.Contains(Loc.KassaLanguage()) ? Loc.KassaLanguage() : "ru";

    /// <summary>Печатный текст на языке этикетки. Ключ — русская строка; нет перевода — она же.</summary>
    public static string Print(string ru) => ru.Length == 0 ? ru : Loc.TranslateTo(Current, ru);

    /// <summary>Название языка его же словами (не переводится).</summary>
    public static string Title(string code) => code switch
    {
        "ru" => "Русский",
        "ky" => "Кыргызча",
        "en" => "English",
        "tr" => "Türkçe",
        "uz" => "O‘zbekcha",
        _ => code,
    };

    public static string Normalize(string? code) => code is not null && Codes.Contains(code.Trim().ToLowerInvariant()) ? code.Trim().ToLowerInvariant() : Auto;
}
