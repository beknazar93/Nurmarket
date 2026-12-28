using System.Text;
using System.Text.RegularExpressions;

namespace NurMarketKassa.Services;

internal static class ReceiptTextFormatter
{
    /// <param name="rightMarginChars">Защитный отступ справа (графика: 2, ESC/POS: 1).</param>
    internal static string FormatForPrinter(string text, int width = 32, int rightMarginChars = 1)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        // 2026-11-21 (редактор чека): чек уже сверстан по шаблону — переносы, «ИТОГО» столбиком и выравнивание не пересобираются.
        if (ReceiptLineStyle.IsLaidOut(text))
            return FormatLaidOut(text, width);

        var normalized = text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');

        var lines = normalized.Split('\n');
        var output = new List<string>(lines.Length);
        var previousBlank = false;

        foreach (var rawLine in lines)
        {
            // Не Trim() целиком — иначе ломается Center() и PadBoth() в чеке (32 колонки).
            var line = (rawLine ?? string.Empty).TrimEnd('\r', '\n');
            if (string.IsNullOrWhiteSpace(line))
            {
                if (!previousBlank)
                    output.Add(string.Empty);
                previousBlank = true;
                continue;
            }

            previousBlank = false;

            if (LooksLikeSeparator(line.Trim()))
            {
                output.Add(new string(line.Contains('=') ? '=' : '-', width));
                continue;
            }

            var collapsed = CollapseInnerWhitespace(line.Trim());

            if (IsPlainPaymentMethodLine(collapsed))
            {
                output.Add(collapsed);
                continue;
            }

            if (TryFormatSummaryLine(line, width, rightMarginChars, out var summaryLines))
            {
                output.AddRange(summaryLines);
                continue;
            }

            // 2026-12-28: строка, отцентрованная построителем («Товарный чек», название магазина, адрес), на бумаге уходила влево —
            // отступы схлопывались ниже. Распознаём ровно отступ ReceiptLineLayout.Center.
            var indent = line.Length - line.TrimStart().Length;
            if (indent > 0 && indent == (width - line.Trim().Length) / 2)
            {
                output.Add(line.TrimEnd());
                continue;
            }

            if (ShouldCenter(line, width))
            {
                foreach (var wrapped in WrapLine(line.Trim(), width))
                    output.Add(ReceiptLineLayout.Center(wrapped, width));
                continue;
            }

            var upperLine = line.Trim().ToUpperInvariant();
            if (upperLine.EndsWith("СОМ", StringComparison.Ordinal) ||
                upperLine.EndsWith("COM", StringComparison.Ordinal))
            {
                // 2026-11-28 (Z-отчёт на 58 мм): строка «подпись: сумма сом» длиннее ленты обрезалась справа вместе с суммой
                // («ВЫРУЧКА (БЕЗ ДОЛГА): 72878.56 С»). Теперь подпись своей строкой, сумма под ней справа.
                var trimmedMoney = line.Trim();
                var colon = trimmedMoney.LastIndexOf(": ", StringComparison.Ordinal);
                if (trimmedMoney.Length > width - rightMarginChars && colon > 0)
                {
                    output.AddRange(ReceiptLineLayout.FormatStackedLabelAmount(trimmedMoney[..colon], trimmedMoney[(colon + 2)..].Trim(), width, appendSom: false, rightMarginChars));
                    continue;
                }
                output.Add(ReceiptLineLayout.RightAlignWithMargin(line.Trim(), width, rightMarginChars));
                continue;
            }

            // Уже сверстанная строка чека — не схлопывать пробелы.
            if (line.Length == width)
            {
                output.Add(line);
                continue;
            }

            foreach (var wrapped in WrapLine(collapsed, width))
                output.Add(wrapped);
        }

        while (output.Count > 0 && output[^1].Length == 0)
            output.RemoveAt(output.Count - 1);

        return string.Join("\n", output);
    }

    /// <summary>Чек по шаблону: строки как есть (отступы слева — выравнивание), без лишних пустых строк, слишком длинные переносятся.</summary>
    private static string FormatLaidOut(string text, int width)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var output = new List<string>(lines.Length);
        var previousBlank = false;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            var clean = ReceiptLineStyle.Parse(line, out var bold, out var size);
            if (string.IsNullOrWhiteSpace(clean))
            {
                if (!previousBlank)
                    output.Add(string.Empty);
                previousBlank = true;
                continue;
            }

            previousBlank = false;
            if (clean.Contains(CompactReceipt.RequisiteMark))
            {
                output.Add(clean); // 2026-12-04: строка реквизитов компактного чека — переносится при печати блока
                continue;
            }
            var prefix = ReceiptLineStyle.Prefix(bold, size);
            var limit = size >= 3 ? Math.Max(8, width / 2) : width;
            if (clean.Length <= limit)
                output.Add(prefix + clean);
            else
                foreach (var part in ReceiptLineLayout.WrapLeft(clean.Trim(), limit))
                    output.Add(prefix + part);
        }

        while (output.Count > 0 && output[^1].Length == 0)
            output.RemoveAt(output.Count - 1);
        return ReceiptLineStyle.LaidOut + string.Join("\n", output);
    }

    private static bool IsPlainPaymentMethodLine(string normalized) =>
        normalized.StartsWith("Способ оплаты:", StringComparison.OrdinalIgnoreCase)
        || normalized.StartsWith("СПОСОБ ОПЛАТЫ", StringComparison.OrdinalIgnoreCase);

    private static bool TryFormatSummaryLine(
        string line,
        int width,
        int rightMarginChars,
        out List<string> formattedLines)
    {
        formattedLines = new List<string>();
        var normalized = CollapseInnerWhitespace(line);
        var summaryPrefixes = new[]
        {
            "ПРОМЕЖУТОЧНЫЙ ИТОГ", "ИТОГО К ОПЛАТЕ", "К ОПЛАТЕ", "ИТОГО", "ИТОГ", "ПОДИТОГ",
            "СДАЧА", "ВНЕСЕНО", "СКИДКА ПОЗИЦИЙ", "СКИДКА НА ЧЕК", "СКИДКА",
            "НДС", "РЕЖИМ ПЕЧАТИ",
        };

        foreach (var prefix in summaryPrefixes)
        {
            if (!normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;

            var value = ExtractValue(normalized[prefix.Length..]);
            if (string.IsNullOrEmpty(value))
            {
                formattedLines.Add(normalized);
                return true;
            }

            var left = prefix.EndsWith(':') ? prefix : prefix + ":";
            var appendSom = !prefix.StartsWith("РЕЖИМ ПЕЧАТИ", StringComparison.OrdinalIgnoreCase);
            formattedLines.AddRange(
                ReceiptLineLayout.FormatStackedLabelAmount(left, value, width, appendSom, rightMarginChars));
            return true;
        }

        return false;
    }

    private static string ExtractValue(string tail)
    {
        var cleaned = tail.Trim();
        if (cleaned.StartsWith(":", StringComparison.Ordinal))
            cleaned = cleaned[1..].Trim();

        cleaned = Regex.Replace(cleaned, @"\s+", " ");
        return cleaned;
    }

    private static bool LooksLikeSeparator(string line)
    {
        if (line.Length < 3)
            return false;

        var compact = line.Replace(" ", string.Empty, StringComparison.Ordinal);
        return compact.All(ch => ch is '-' or '=' or '_' or '*' or '—');
    }

    private static bool ShouldCenter(string line, int width)
    {
        var trimmed = line.Trim();
        if (trimmed.Length > width)
            return false;

        var upper = trimmed.ToUpperInvariant();
        return upper.Contains("НУР МАРКЕТ", StringComparison.Ordinal) ||
               upper.Contains("НУР СРМ", StringComparison.Ordinal) || // 2026-10-29: программа переименована в NurCRM
               upper.Contains("MARKET PLUS", StringComparison.Ordinal) ||
               upper.Contains("СПАСИБО", StringComparison.Ordinal) ||
               upper.Contains("ДОБРО ПОЖАЛОВАТЬ", StringComparison.Ordinal) ||
               upper.StartsWith("ОФФЛАЙН", StringComparison.Ordinal) ||
               upper.StartsWith("ЧЕК", StringComparison.Ordinal) ||
               upper.StartsWith("ДАТА:", StringComparison.Ordinal) ||
               upper.StartsWith("ИНН:", StringComparison.Ordinal) ||
               upper.StartsWith("АДРЕС:", StringComparison.Ordinal);
    }

    private static IEnumerable<string> WrapLine(string line, int width)
    {
        if (line.Length <= width)
        {
            yield return line;
            yield break;
        }

        var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            yield return line[..Math.Min(line.Length, width)];
            yield break;
        }

        var current = new StringBuilder(width);
        foreach (var word in words)
        {
            if (word.Length > width)
            {
                if (current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                }

                for (var i = 0; i < word.Length; i += width)
                    yield return word.Substring(i, Math.Min(width, word.Length - i));
                continue;
            }

            if (current.Length == 0)
            {
                current.Append(word);
                continue;
            }

            if (current.Length + 1 + word.Length <= width)
            {
                current.Append(' ').Append(word);
                continue;
            }

            yield return current.ToString();
            current.Clear();
            current.Append(word);
        }

        if (current.Length > 0)
            yield return current.ToString();
    }

    private static string CollapseInnerWhitespace(string value) =>
        Regex.Replace(value.Trim(), @"\s+", " ");
}
