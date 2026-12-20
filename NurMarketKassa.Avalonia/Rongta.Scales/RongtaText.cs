using System.Globalization;
using System.Text;

namespace Rongta.Scales;

/// <summary>2026-12-19: текст, который уходит на весы шрифтом весов (сейчас это только название товара, однобайтовая кодировка Windows-1251).
/// В памяти весов нет кыргызских, турецких и узбекских букв: вместо них весы напечатали бы «?». Здесь они меняются на похожие.
/// Подписи этикетки (Упаковано, Время, ИТОГО…) сюда не попадают: они рисуются на компьютере одной картинкой, любыми буквами.</summary>
public static class RongtaText
{
    private static readonly Dictionary<char, char> Similar = new()
    {
        ['ң'] = 'н', ['ө'] = 'о', ['ү'] = 'у', ['Ң'] = 'Н', ['Ө'] = 'О', ['Ү'] = 'У', // кыргызский
        ['ұ'] = 'у', ['Ұ'] = 'У', ['қ'] = 'к', ['Қ'] = 'К', ['ғ'] = 'г', ['Ғ'] = 'Г', ['һ'] = 'х', ['Һ'] = 'Х', ['ә'] = 'а', ['Ә'] = 'А', // казахский
        ['ş'] = 's', ['Ş'] = 'S', ['ğ'] = 'g', ['Ğ'] = 'G', ['ı'] = 'i', ['İ'] = 'I', ['ç'] = 'c', ['Ç'] = 'C', // турецкий
        ['ö'] = 'o', ['Ö'] = 'O', ['ü'] = 'u', ['Ü'] = 'U',
    };

    /// <summary>Знаки, которыми в узбекском пишут «o‘», «g‘» (ʻ ʼ ‘ ’ и ` ): после o и g они пропадают, в других местах становятся обычным апострофом.
    /// Обычный апостроф ' не трогаем: он печатается и так.</summary>
    private static bool IsTurn(char c) => c is 'ʻ' or 'ʼ' or '‘' or '’' or '`';

    /// <summary>Название товара так, как его напечатают весы: недоступные буквы заменены на похожие, остальное не тронуто.</summary>
    public static string ForScale(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (Similar.TryGetValue(c, out var like))
                sb.Append(like);
            else if (IsTurn(c))
            {
                if (!(sb.Length > 0 && sb[^1] is 'o' or 'O' or 'g' or 'G'))
                    sb.Append('\'');
            }
            else if (c < 0x80 || InCp1251(c))
                sb.Append(c);
            else
                sb.Append(Plain(c));
        }
        return sb.ToString();
    }

    /// <summary>Есть ли буква в Windows-1251 на самом деле. Кодировка из .NET подставляет «похожую» букву сама (è в e), поэтому проверяем возвратом: байт обратно в ту же букву.</summary>
    private static bool InCp1251(char c)
    {
        var text = c.ToString();
        return RongtaItem.Cp1251.GetString(RongtaItem.Cp1251.GetBytes(text)) == text;
    }

    /// <summary>Остальные латинские буквы со значками (é, ñ…): без значка. Чего нет совсем, остаётся как есть и станет «?».</summary>
    private static string Plain(char c)
    {
        var plain = c.ToString().Normalize(NormalizationForm.FormD).Where(x => CharUnicodeInfo.GetUnicodeCategory(x) != UnicodeCategory.NonSpacingMark).ToArray();
        return plain.Length > 0 && plain.All(x => x < 0x80) ? new string(plain) : c.ToString();
    }
}
