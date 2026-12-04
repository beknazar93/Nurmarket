using System.Text.RegularExpressions;

namespace NurMarketKassa.Services;

/// <summary>2026-12-04 (ИИ-советник, первая волна), причина: ответ был сплошным текстом — не видно вывода, причины и что делать дальше. ИИ пишет вывод первой строкой,
/// в конце — служебные блоки «ПОЧЕМУ:» и «ДАЛЕЕ:»; программа показывает «Почему так?» по кнопке, а «ДАЛЕЕ» — кнопкой, которая только ставит текст в поле.</summary>
public static class AdvisorAnswerShape
{
    public const int MaxNextLength = 160;

    public const string Rule =
        "ФОРМА ОТВЕТА: первая строка — вывод одной фразой с главной цифрой. Затем подробности (таблица — по правилам выше). "
        + "Если в ответе есть изменение или отклонение — после подробностей блок ровно «ПОЧЕМУ:» и 2–4 пункта «• » ТОЛЬКО по данным магазина (причину по данным не видно — один пункт «• По данным причину не видно»). "
        + "Последней строкой можно «ДАЛЕЕ: » и одну короткую просьбу от лица владельца, что проверить дальше (например «Покажи, какие товары упали сильнее всего») — только проверить или показать, никаких изменений. "
        + "В приветствиях, коротких ответах и отказах блоки «ПОЧЕМУ:» и «ДАЛЕЕ:» не пиши.";

    public sealed record Shape(string Body, IReadOnlyList<string> Why, string? Next);

    private static readonly Regex Bullet = new(@"^\s*(•|-|–|—|\*(?!\*)|\d{1,2}[.)])\s+", RegexOptions.Compiled);

    /// <summary>Строка-маркер: «ПОЧЕМУ:» или «ДАЛЕЕ:» в начале строки (допускаются «#» и «**» вокруг). Возвращает остаток строки.</summary>
    private static string? Marker(string line, string marker)
    {
        var text = line.TrimStart().TrimStart('#', '*', ' ');
        if (!text.StartsWith(marker, StringComparison.OrdinalIgnoreCase))
            return null;
        return text[marker.Length..].Trim().Trim('*').Trim();
    }

    /// <summary>Блоки разбираются только в конце ответа: слово «Почему» в середине текста или в таблице не трогается. Ответ из одних блоков не режется.</summary>
    public static Shape Parse(string? answer)
    {
        var source = answer ?? "";
        var untouched = new Shape(source, Array.Empty<string>(), null);
        var lines = source.Replace("\r\n", "\n").Split('\n').ToList();
        void TrimEnd()
        {
            while (lines.Count > 0 && lines[^1].Trim().Length == 0)
                lines.RemoveAt(lines.Count - 1);
        }

        TrimEnd();
        string? next = null;
        var found = false;
        if (lines.Count > 0 && Marker(lines[^1], "ДАЛЕЕ:") is { } rest)
        {
            found = true;
            lines.RemoveAt(lines.Count - 1);
            TrimEnd();
            if (rest.Length > 0)
                next = rest.Length > MaxNextLength ? rest[..(MaxNextLength - 1)].TrimEnd() + "…" : rest;
        }

        var why = new List<string>();
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var line = lines[i];
            if (Marker(line, "ПОЧЕМУ:") is { } inline)
            {
                var items = lines.Skip(i + 1).Where(l => l.Trim().Length > 0).Select(l => Bullet.Replace(l, "").Trim()).ToList();
                if (inline.Length > 0)
                    items.Insert(0, Bullet.Replace(inline, "").Trim());
                if (items.Count > 0)
                {
                    why = items;
                    found = true;
                    lines.RemoveRange(i, lines.Count - i);
                    TrimEnd();
                }
                break;
            }

            if (line.Trim().Length > 0 && !Bullet.IsMatch(line))
                break;
        }

        if (!found)
            return untouched;
        var body = string.Join("\n", lines).Trim();
        return body.Length == 0 ? untouched : new Shape(body, why, next);
    }
}
