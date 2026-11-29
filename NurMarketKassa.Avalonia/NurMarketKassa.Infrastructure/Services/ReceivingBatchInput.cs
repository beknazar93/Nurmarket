using System.Globalization;

namespace NurMarketKassa.Services;

/// <summary>2026-11-27 (жалоба владельца, фото «Срок годности и партия»): дата в окне срока годности вводилась «19,03,2027» (запятая с цифровой клавиатуры) — окно отвечало
/// «Дата — в виде дд.мм.гггг» под последним полем. Теперь дата принимается с разделителями «.», «,», «-», «/», пробел и без разделителей (190327, 19032027),
/// с двузначным годом (19.03.26 → 2026) и в виде гггг-мм-дд. Пустая строка — «даты нет» (допустимо). Окно (ReceivingBatchDialog) только вызывает этот разбор.</summary>
public static class ReceivingBatchInput
{
    private static readonly char[] Separators = { '.', ',', '-', '/', ' ', '\\', '_', ':', ';' };

    /// <summary>true — дата разобрана (или поле пустое: value = null). false — текст не дата (value = null).</summary>
    public static bool TryParseDate(string? text, out DateTime? value)
    {
        value = null;
        var s = (text ?? "").Trim();
        if (s.Length == 0)
            return true;
        int day, month, year;
        var parts = s.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1)
        {
            // без разделителей: ддммгг (6) или ддммгггг (8)
            var p = parts[0];
            if (!p.All(char.IsAsciiDigit) || p.Length is not (6 or 8))
                return false;
            if (!int.TryParse(p.AsSpan(0, 2), NumberStyles.None, CultureInfo.InvariantCulture, out day)
                || !int.TryParse(p.AsSpan(2, 2), NumberStyles.None, CultureInfo.InvariantCulture, out month)
                || !int.TryParse(p.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out year))
                return false;
        }
        else if (parts.Length == 3)
        {
            if (parts.Any(p => p.Length == 0 || !p.All(char.IsAsciiDigit)))
                return false;
            var iso = parts[0].Length == 4; // гггг-мм-дд
            if (!int.TryParse(parts[iso ? 2 : 0], NumberStyles.None, CultureInfo.InvariantCulture, out day)
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out month)
                || !int.TryParse(parts[iso ? 0 : 2], NumberStyles.None, CultureInfo.InvariantCulture, out year))
                return false;
            if (!iso && parts[2].Length is not (2 or 4))
                return false;
            if (!iso && (parts[0].Length > 2 || parts[1].Length > 2))
                return false;
        }
        else
            return false;
        if (year < 100)
            year += 2000; // 19.03.26 → 2026
        if (year < 1900 || year > 2200 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
            return false;
        value = new DateTime(year, month, day);
        return true;
    }

    /// <summary>Показ даты в окне: дд.мм.гггг (так же пишет Summary и принимает сервер).</summary>
    public static string FormatDate(DateTime? date) => date?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "";

    /// <summary>Срок хранения в днях: целое от 1 до 36500 (пробелы по краям не мешают). Пусто — «не задан» (days = null, true).</summary>
    public static bool TryParseShelfDays(string? text, out int? days)
    {
        days = null;
        var s = (text ?? "").Trim();
        if (s.Length == 0)
            return true;
        if (!int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var d) || d <= 0 || d > 36500)
            return false;
        days = d;
        return true;
    }
}
