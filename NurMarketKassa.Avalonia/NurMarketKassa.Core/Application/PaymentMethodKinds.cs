namespace NurMarketKassa.Core.Application;

/// <summary>2026-11-29 (ответ Умара 29.11: сервер принимает способы оплаты «card» и «qr», в by_payment отчёта смены они приходят отдельными ключами; владелец: «В безнал входит
/// оплата по QR и переводом — не разделяй!»): одно место, где сказано, какие ключи способа оплаты — безнал. Касса по-прежнему отправляет любой безнал как раньше (transfer),
/// но card и qr могут прийти с сервера от других устройств (мобилка, сайт) — они обязаны считаться безналом, а не пропасть и не стать наличными.
/// Карта, QR и перевод в отчётах — одна строка «Безналичные»; отдельных «Карта» и «QR» нет (банки mbank/optima/… — как были).</summary>
public static class PaymentMethodKinds
{
    /// <summary>Ключи, которые точно безнал (сравнение — после <see cref="Normalize"/>).</summary>
    private static readonly HashSet<string> NonCashKeys = new(StringComparer.Ordinal)
    {
        "transfer", "card", "qr", "noncash", "non_cash", "cashless", "bank", "bank_transfer", "pos", "terminal",
        "mbank", "optima", "obank", "bakai", "elkart", "elsom", "odengi", "o!dengi", "megapay",
    };

    /// <summary>Ключи «карта / QR / перевод» (без банков): в отчётах смены они сливаются в одну строку.</summary>
    private static readonly HashSet<string> CardQrTransferKeys = new(StringComparer.Ordinal)
    {
        "transfer", "card", "qr", "noncash", "non_cash", "cashless", "pos", "terminal",
    };

    /// <summary>Ключ способа оплаты в нижнем регистре без пробелов; null — пусто.</summary>
    public static string Normalize(string? method) => (method ?? "").Trim().ToLowerInvariant();

    /// <summary>Безнал по ключу способа оплаты: transfer, card, qr, банки (mbank, optima, obank, bakai …). Наличные, смешанная, долг и пусто — нет.
    /// Составные ключи вида «qr_mbank», «card_visa» тоже безнал.</summary>
    public static bool IsNonCash(string? method)
    {
        var key = Normalize(method);
        if (key.Length == 0)
            return false;
        return NonCashKeys.Contains(key)
               || key.StartsWith("qr_", StringComparison.Ordinal)
               || key.StartsWith("card_", StringComparison.Ordinal);
    }

    /// <summary>Карта, QR или перевод (в том числе составные «qr_…», «card_…») — то, что в отчётах показывается одной строкой «карта/QR/перевод».</summary>
    public static bool IsCardQrOrTransfer(string? method)
    {
        var key = Normalize(method);
        return CardQrTransferKeys.Contains(key)
               || key.StartsWith("qr_", StringComparison.Ordinal)
               || key.StartsWith("card_", StringComparison.Ordinal);
    }

    /// <summary>Ключ строки разбивки безнала в отчёте смены: карта, QR и перевод — один ключ «transfer»; банки и прочее — как пришли.</summary>
    public static string ReportKey(string? method) => IsCardQrOrTransfer(method) ? "transfer" : Normalize(method);
}
