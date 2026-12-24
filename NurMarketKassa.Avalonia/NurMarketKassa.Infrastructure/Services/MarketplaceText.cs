using System;
using System.Collections.Generic;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-20 (просьба владельца: «инструкцию в Маркетплейсе — в нормальном виде, а не длинным текстом»): делит длинное описание карточки на предложения,
/// чтобы подробная страница показывала короткий список пунктов. Чистая функция, без Avalonia — проверяется юнит-тестами.
/// </summary>
public static class MarketplaceText
{
    // Сокращения, после которых точка не конец предложения (в нижнем регистре, без точки; «ж.б.» и «e.g.» — вместе с внутренними точками).
    private static readonly HashSet<string> Abbreviations = new(StringComparer.Ordinal)
    {
        "напр", "руб", "тыс", "млн", "млрд", "коп", "см", "мм", "км", "им", "ул", "стр", "рис", "табл", "прим", "пр", "др", "проч", "тел",
        "ж.б", "ж.б.у.с", "б.а",
        "e.g", "i.e", "etc", "approx", "vs", "mr", "mrs", "dr", "no", "tel",
        "vb", "örn", "yak", "bkz",
    };

    /// <summary>Делит текст на предложения по «. », «! », «? », если дальше заглавная буква, кавычка («, “, ") или цифра.
    /// Не режет на сокращениях («т. д.», «т. е.», «напр.», «руб.», «e.g.»), на числах и десятичных («1 800», «0,5», «1.5») и на «1. Шаг».
    /// Одно предложение (или пустой текст) — возвращается один элемент с исходным текстом.</summary>
    public static IReadOnlyList<string> SplitSentences(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
            return result;

        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is not ('.' or '!' or '?'))
                continue;

            // Несколько знаков подряд («?!», «...») и закрывающие кавычки/скобки после них — всё это ещё конец одного предложения.
            var end = i;
            while (end + 1 < text.Length && text[end + 1] is '.' or '!' or '?' or '…')
                end++;
            while (end + 1 < text.Length && text[end + 1] is '»' or '”' or '"' or '\'' or ')')
                end++;
            if (end + 1 >= text.Length || !char.IsWhiteSpace(text[end + 1]))
            {
                i = end;
                continue;
            }

            var next = end + 1;
            while (next < text.Length && char.IsWhiteSpace(text[next]))
                next++;
            if (next >= text.Length)
                break;
            var n = text[next];
            if (!(char.IsUpper(n) || char.IsDigit(n) || n is '«' or '“' or '"'))
            {
                i = end;
                continue;
            }

            if (c == '.' && end == i && IsAbbreviationOrNumbering(text, start, i))
            {
                continue;
            }

            Add(result, text, start, end + 1);
            start = next;
            i = end;
        }
        Add(result, text, start, text.Length);

        // Одно предложение — оставляем исходный абзац как есть.
        if (result.Count <= 1)
        {
            result.Clear();
            result.Add(text.Trim());
        }
        return result;
    }

    private static void Add(List<string> list, string text, int from, int to)
    {
        var part = text[from..to].Trim();
        if (part.Length > 0)
            list.Add(part);
    }

    /// <summary>Слово перед точкой — сокращение, одна буква (инициал, «г.») или номер пункта «1.» в начале предложения.</summary>
    private static bool IsAbbreviationOrNumbering(string text, int sentenceStart, int dot)
    {
        // Слово — подряд идущие буквы/цифры/апострофы и внутренние точки («ж.б», «e.g»), справа налево от точки.
        var s = dot;
        while (s > sentenceStart && (char.IsLetterOrDigit(text[s - 1]) || text[s - 1] is '.' or '\''))
            s--;
        if (s == dot)
            return false;
        var token = text[s..dot].ToLowerInvariant();

        if (Abbreviations.Contains(token))
            return true;

        var allDigits = true;
        foreach (var ch in token)
            if (!char.IsDigit(ch)) { allDigits = false; break; }
        // «1. Нажмите» в начале предложения — нумерация; а «сумма 1 800. Далее» — конец предложения.
        if (allDigits)
            return text[sentenceStart..s].Trim().Length == 0;

        if (token.Length == 1)
        {
            // «т. д.» и «т. п.» обычно заканчивают предложение; остальные одиночные буквы — инициалы и «г.», «е.» в «т. е.».
            if (token is "д" or "п" && s >= 3 && text[s - 1] == ' ' && text[s - 2] == '.' && char.ToLowerInvariant(text[s - 3]) == 'т')
                return false;
            return true;
        }
        return false;
    }

    // 2026-12-21 (аудит): предложения-ограничения («Без модуля касса работает как раньше», «Не отправляет…», «Только…», «Без интернета…» и аналоги на 5 языках) — не возможности:
    // им не ставится галочка, они идут отдельным мелким абзацем.
    private static readonly string[] RestrictionStarts =
    [
        // ru
        "без модуля", "без интернета", "без подключения", "без права", "без разрешения", "не отправляет", "не работает", "не заменяет", "не передаёт", "не передает", "не сохраняет", "не изменяет", "не меняет", "только ", "нет ",
        // ky
        "модулсуз", "модулусуз", "модуль жок", "интернетсиз", "интернет жок", "жөн гана ", "гана ", "укугу жок",
        // en
        "without the module", "without a module", "without module", "without internet", "without the internet", "without a connection", "does not send", "doesn't send", "does not work", "doesn't work",
        "does not replace", "doesn't replace", "does not change", "doesn't change", "only ", "no internet", "there is no ",
        // tr
        "modül olmadan", "modülsüz", "internet olmadan", "internetsiz", "bağlantı olmadan", "yalnızca ", "sadece ", "göndermez", "çalışmaz",
        // uz
        "modulsiz", "modul bo'lmasa", "internetsiz", "internet bo'lmasa", "faqat ", "yubormaydi", "ishlamaydi",
    ];

    // Ключевые слова-ограничения внутри предложения (кыргызский ставит отрицание в конец: «…иштебейт»).
    private static readonly string[] RestrictionContains =
    [
        "жөнөтпөйт", "иштебейт", "алмаштырбайт", "өзгөртпөйт",
        " не отправляет", " не передаёт", " не передает", " не заменяет", " не работает", " не сохраняет", " не меняет", " не изменяет",
        "does not send", "doesn't send", "does not work", "doesn't work", "does not replace", "doesn't replace", "does not change", "doesn't change",
        "göndermez", "çalışmaz", "yubormaydi", "ishlamaydi",
    ];

    /// <summary>Предложение — ограничение (чего модуль НЕ делает / при каком условии работает), а не возможность. Определяется по началу предложения (и по сказуемому с отрицанием у кыргызского).</summary>
    public static bool IsRestriction(string? sentence)
    {
        if (string.IsNullOrWhiteSpace(sentence))
            return false;
        var t = sentence.Trim().TrimStart('«', '“', '"', '\'', '-', '—', '–', ' ').ToLowerInvariant();
        foreach (var p in RestrictionStarts)
            if (t.StartsWith(p, StringComparison.Ordinal))
                return true;
        foreach (var c in RestrictionContains)
            if (t.Contains(c, StringComparison.Ordinal))
                return true;
        return false;
    }

    /// <summary>Делит предложения на возможности (с галочкой) и ограничения (отдельным абзацем). Порядок сохраняется внутри каждой группы.</summary>
    public static (IReadOnlyList<string> Features, IReadOnlyList<string> Limits) SplitFeaturesAndLimits(IEnumerable<string> sentences)
    {
        var features = new List<string>();
        var limits = new List<string>();
        foreach (var s in sentences)
            (IsRestriction(s) ? limits : features).Add(s);
        return (features, limits);
    }
}
