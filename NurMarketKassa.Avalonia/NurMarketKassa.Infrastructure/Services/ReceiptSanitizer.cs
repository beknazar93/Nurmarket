namespace NurMarketKassa.Services;

/// <summary>Убирает из текста чека служебные строки (смена/касса) и гарантирует приветствие в начале.</summary>
internal static class ReceiptSanitizer
{
    internal static string StripShiftCashboxAndEnsureWelcome(string text)
    {
        var normalized = (text ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var list = new List<string>(lines.Length);
        // 2026-11-28 (владелец, фото Z-отчёта клиента 23.11: «в чеке нет, сколько безналичной оплаты»): X/Z-отчёт смены — не чек продажи, его строки
        // «безналичные: 57205.73 сом», «Оплата долгов наличными: +300 сом» заменялись на «Способ оплаты: Наличными» (сумма пропадала).
        // В отчёте смены строки способов оплаты не трогаем. И служебные строки не вырезаем: по-кыргызски «В ящике должно быть» — «Кассада болушу керек…»
        // (начинается с «Касса») и пропадала с бумаги; строка «Смена: …» (номер смены) в Z-отчёте нужна.
        var shiftReport = lines.Any(IsShiftReportHeader);
        foreach (var line in lines)
        {
            if (!shiftReport && IsShiftOrCashboxLine(line))
                continue;

            var paymentLine = shiftReport ? null : TryNormalizePaymentMethodLine(line);
            list.Add(paymentLine ?? line);
        }

        while (list.Count > 0 && string.IsNullOrWhiteSpace(list[0]))
            list.RemoveAt(0);

        var welcome = WelcomeLine();
        if (!HasWelcomeAsFirstNonEmpty(list, welcome))
            list.Insert(0, welcome);

        return string.Join("\n", list);
    }

    private static string WelcomeLine()
    {
        try
        {
            var v = Environment.GetEnvironmentVariable("DESKTOP_MARKET_RECEIPT_WELCOME");
            if (!string.IsNullOrWhiteSpace(v))
                return v.Trim();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Receipt title environment lookup failed: {ex.GetType().Name}", "DEBUG");
        }

        return "Добро пожаловать";
    }

    private static bool HasWelcomeAsFirstNonEmpty(List<string> lines, string welcome)
    {
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            var t = line.Trim();
            if (t.Equals(welcome.Trim(), StringComparison.OrdinalIgnoreCase))
                return true;
            if (t.Contains("добро", StringComparison.OrdinalIgnoreCase) &&
                t.Contains("пожаловать", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        return false;
    }

    private static string? TryNormalizePaymentMethodLine(string line)
    {
        var t = line.Trim();
        if (t.Length == 0)
            return null;

        var upper = t.ToUpperInvariant();
        if (upper.StartsWith("СПОСОБ ОПЛАТЫ", StringComparison.Ordinal)
            && !ContainsMoneyTail(upper))
            return null;

        if (upper.StartsWith("ОПЛАТА", StringComparison.Ordinal)
            || (upper.StartsWith("НАЛИЧНЫМИ", StringComparison.Ordinal) && ContainsMoneyTail(upper))
            || (upper.StartsWith("БЕЗНАЛ", StringComparison.Ordinal) && ContainsMoneyTail(upper)))
        {
            // 2026-11-28: «БЕЗНАЛИЧНЫЕ» содержит «НАЛИЧ» — безнал проверяется первым (раньше безналичная оплата печаталась как «Наличными»).
            if (upper.Contains("БЕЗНАЛ", StringComparison.Ordinal))
                return "Способ оплаты: Безналичными";
            if (upper.Contains("НАЛИЧ", StringComparison.Ordinal) || upper.Contains("CASH", StringComparison.Ordinal))
                return "Способ оплаты: Наличными";
            if (upper.Contains("БЕЗНАЛ", StringComparison.Ordinal)
                || upper.Contains("CARD", StringComparison.Ordinal)
                || upper.Contains("TRANSFER", StringComparison.Ordinal))
                return "Способ оплаты: Безналичными";
        }

        return null;
    }

    private static bool ContainsMoneyTail(string upperLine) =>
        upperLine.Contains("СОМ", StringComparison.Ordinal)
        || upperLine.Contains("COM", StringComparison.Ordinal)
        || upperLine.Any(char.IsDigit);

    /// <summary>2026-11-28: заголовок X/Z-отчёта смены (ShiftDetailsDialog.BuildPrintableReport) на любом из 5 языков: «*** Z-ОТЧЁТ …», «*** X-REPORT …», «*** Z RAPORU …».</summary>
    internal static bool IsShiftReportHeader(string line)
    {
        var t = line.Trim();
        return t.StartsWith("*** X", StringComparison.OrdinalIgnoreCase) || t.StartsWith("*** Z", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsShiftOrCashboxLine(string line)
    {
        var t = line.Trim();
        if (t.Length == 0)
            return false;
        return t.StartsWith("Смена", StringComparison.OrdinalIgnoreCase)
               || t.StartsWith("Касса", StringComparison.OrdinalIgnoreCase)
               || t.StartsWith("Shift", StringComparison.OrdinalIgnoreCase)
               || t.StartsWith("Cashbox", StringComparison.OrdinalIgnoreCase);
    }
}
