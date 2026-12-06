using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace NurMarketKassa.Services;

/// <summary>Чек на движение денег помимо продажи: возврат товара и внесение/изъятие из кассы.
///
/// Обе операции — это деньги, вынутые из ящика или положенные в него, и обе до сих пор
/// проходили молча: на экране появлялось «Возврат оформлен» или «Изъятие оформлено», а на
/// руках не оставалось ничего. При пересчёте кассы в конце смены такую строку нечем
/// подтвердить, а покупателю нечего показать.
///
/// Печать вынесена сюда, а не в каждое окно, потому что правило одно на оба случая: если
/// печать чеков включена — бумага обязана выйти, и об отказе принтера кассир должен узнать
/// сразу, а не из расхождения в Z-отчёте.</summary>
public static class OperationReceiptPrinter
{
    /// <summary>Печатает чек возврата. Возвращает текст ошибки, если напечатать не удалось,
    /// иначе null. Сам возврат к этому моменту уже проведён, поэтому исключение наружу не
    /// пускаем: сорванная печать не должна выглядеть как несостоявшийся возврат.</summary>
    public static string? PrintReturn(
        string? originalReceiptNumber,
        IReadOnlyList<(string Name, double Quantity, decimal UnitPrice, decimal Sum)> lines,
        decimal refundTotal,
        string? reason,
        bool isWholeSale,
        string? cashierName,
        string? saleId = null,
        IReadOnlyList<string?>? barcodes = null) // 2026-11-27: штрихкоды позиций по порядку lines (опция «Печатать штрихкод товара в чеке»)
    {
        if (OwnerSkipsPrint("возврата"))
            return null;
        // 2026-11-19 (eKassa, ТЗ Умара п. 5): сервер сам отправляет возврат в eKassa — ждём статус ok (до 45 с) и печатаем его текст как есть.
        var fiscal = saleId is { Length: > 0 } ? TryFiscalReturnText(saleId) : null;
        return Print(() => fiscal ?? ReturnReceiptTextBuilder.Build(
            originalReceiptNumber, lines, refundTotal, reason, isWholeSale, cashierName, barcodes), "возврата");
    }

    internal static string? TryFiscalReturnText(string saleId)
    {
        try
        {
            if (!NurMarketKassa.Services.Fiscal.FiscalSettings.ServerFiscalizes || PosApp.SalesApi is null)
                return null;
            var until = DateTime.UtcNow.AddSeconds(45);
            while (DateTime.UtcNow < until)
            {
                var sale = PosApp.SalesApi.PosSaleGetAsync(saleId).GetAwaiter().GetResult();
                var all = FiscalServerReceipt.ParseReturns(sale);
                if (all.Count == 0)
                    return null; // исходный чек не фискальный — обычный чек возврата NurCRM
                var fresh = all.Where(r => !FiscalServerReceipt.PrintedReturns.Contains(r.Id)).OrderByDescending(r => r.Fd).ToList();
                if (fresh.Count == 0)
                    return null;
                var ok = fresh.FirstOrDefault(r => string.Equals(r.Status, "ok", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(r.Text));
                if (ok.Id is not null)
                {
                    FiscalServerReceipt.PrintedReturns.Add(ok.Id);
                    return EkassaCompactReceipt.Compose(ok.Text!, TryEkassaPrintAnswer(saleId), ok.Id, ok.Fd); // 2026-12-04: компактный вид по ekassa_print_returns[]
                }
                if (fresh.Any(r => string.Equals(r.Status, "error", StringComparison.OrdinalIgnoreCase)))
                    break;
                Thread.Sleep(1500);
            }
            PosLogger.Log($"eKassa: фискальный возврат продажи {saleId} не получен за 45 с — печатаю обычный чек возврата, сервер отправит повторно.", "WARNING");
            FiscalServerReceipt.RaiseNotSent(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"eKassa: фискальный возврат продажи {saleId}: {ex.Message} — обычный чек.", "WARNING");
        }
        return null;
    }

    /// <summary>2026-12-04: сколько ждём поля ekassa_print_returns для компактного вида (возврат в eKassa уже пробит — ответ обычно мгновенный).</summary>
    private static readonly TimeSpan EkassaPrintWait = TimeSpan.FromSeconds(5);

    /// <summary>2026-12-04: ответ pos/sales/{id}/receipt/ с полями фискального чека — только при виде «Компактный». Не получен — пустой ответ,
    /// печатается уже полученный receipt_txt возврата.</summary>
    private static System.Text.Json.JsonElement TryEkassaPrintAnswer(string saleId)
    {
        if (!ReceiptStyle.IsCompact || PosApp.SalesApi is not NurMarketKassa.Services.Api.SalesApiService api)
            return default;
        try
        {
            using var cts = new CancellationTokenSource(EkassaPrintWait);
            return api.PosFiscalReceiptAsync(saleId, cts.Token).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"eKassa: поля фискального чека возврата по продаже {saleId} не получены ({ex.Message}) — печатаю текст сервера.", "PRINTER");
            return default;
        }
    }

    /// <summary>2026-10-06 (О-30, магазин одежды): чек обмена — что вернули, что выдали, доплата или сдача.</summary>
    public static string? PrintExchange(
        string? originalReceiptNumber,
        DateTime? originalDate,
        string? newReceiptNumber,
        IReadOnlyList<(string Name, double Quantity, decimal UnitPrice, decimal Sum)> returned,
        IReadOnlyList<(string Name, double Quantity, decimal UnitPrice, decimal Sum)> issued,
        decimal returnedAmount,
        decimal newAmount,
        decimal difference,
        string? paymentMethod,
        string? reason,
        string? cashierName)
    {
        if (OwnerSkipsPrint("обмена"))
            return null;
        return Print(() => ExchangeReceiptTextBuilder.Build(originalReceiptNumber, originalDate, newReceiptNumber, returned, issued,
            returnedAmount, newAmount, difference, paymentMethod, reason, cashierName), "обмена");
    }

    /// <summary>Печатает приходный или расходный чек по операции с кассой.</summary>
    public static string? PrintCashOperation(
        bool isWithdrawal,
        decimal amount,
        string? reason,
        string? cashierName)
    {
        return Print(() => BuildCashOperation(isWithdrawal, amount, reason, cashierName),
            isWithdrawal ? "расхода" : "прихода");
    }

    /// <summary>2026-11-12 (владелец: «Возврат чеков добавь и программу владельца»): программа владельца (--owner) работает без кассовой смены и ящика —
    /// чек возврата/обмена на принтер чеков не печатается (печать чека по ESC/POS открывала бы и ящик). Касса — как раньше.</summary>
    internal static bool OwnerSkipsPrint(string what)
    {
        if (!AppMode.IsOwner)
            return false;
        PosLogger.Log($"Чек {what} не печатается: программа владельца (без кассовой смены и ящика).", "PRINTER");
        return true;
    }

    private static string? Print(Func<string> buildText, string what)
    {
        // 2026-11-01 (Ж-04): возврат/изъятие печатаются только если печать чека включена в настройках, порт принтера указан и
        // кассир не выключил «Напечатать чек» в окне оплаты (то же правило, что у продажи). Иначе — молча, без «ошибки печати» на LPT1.
        var prefs = UserPreferences.Instance;
        if (!prefs.CheckoutPrintReceiptDefault || !Hardware.HardwareModeHelper.IsPrinterPortConfigured())
        {
            PosLogger.Log($"Чек {what} не печатается: печать чека выключена или принтер не настроен.", "PRINTER");
            return null;
        }

        try
        {
            ReceiptPrintService.PrintReceipt("{}", receiptText: buildText());
            return null;
        }
        catch (Exception ex)
        {
            // 2026-10-20 (живой аудит кассы, К7/К18): уровнем Warning — ошибка печати видна в «Логи и ошибки» (было Information).
            // 2026-10-23 (аудит): в журнал — коротко (тип и сообщение), без трассы на каждую операцию без принтера.
            PosLogger.Log($"Чек {what} не напечатан: {ex.GetType().Name}: {ex.Message}", "PRINTER-WARNING");
            return Tr.T(
                $"Операция проведена, но чек не напечатался: {ex.Message}",
                $"Операция жасалды, бирок чек басылган жок: {ex.Message}",
                $"The operation went through, but the receipt did not print: {ex.Message}",
                $"İşlem tamamlandı, ancak fiş yazdırılamadı: {ex.Message}",
                $"Amal bajarildi, lekin chek chop etilmadi: {ex.Message}");
        }
    }

    /// <summary>Приходный/расходный чек. Формат общий с чеком продажи, но заголовок и слово
    /// у суммы разные: кассир, разбирая смену, не должен гадать, что за бумажка у него в руках.</summary>
    private static string BuildCashOperation(
        bool isWithdrawal,
        decimal amount,
        string? reason,
        string? cashierName)
    {
        var w = ReceiptLayout.CharWidth;
        var prefs = UserPreferences.Instance;
        var sb = new StringBuilder(400);

        void Line(string s = "") => sb.Append(s).Append('\n');

        Line(ReceiptLineLayout.Center(isWithdrawal ? "РАСХОДНЫЙ ЧЕК" : "ПРИХОДНЫЙ ЧЕК", w));
        Line();

        if (prefs.ShowStoreName)
            Line($"Маркет - {prefs.StoreName ?? "MARKET PLUS"}");

        if (prefs.ShowInn && !string.IsNullOrWhiteSpace(prefs.StoreInn))
            Line($"ИНН: {prefs.StoreInn.Trim()}");

        Line($"Дата: {DateTime.Now:dd.MM.yyyy HH:mm}");

        if (!string.IsNullOrWhiteSpace(cashierName))
            Line($"Кассир: {cashierName.Trim()}");

        Line(new string('-', w));

        Line(ReceiptLineLayout.FormatLabelAmount(
            isWithdrawal ? "ИЗЪЯТО" : "ВНЕСЕНО",
            ReceiptLineLayout.WithSom(amount.ToString("N2", CultureInfo.CurrentCulture)),
            w));

        if (!string.IsNullOrWhiteSpace(reason))
        {
            Line();
            Line("Основание:");
            foreach (var part in ReceiptLineLayout.WrapLeft(reason.Trim(), w))
                Line(part);
        }

        Line();
        Line(ReceiptLineLayout.Center("Подпись ____________", w));

        return sb.ToString().TrimEnd('\n');
    }
}
