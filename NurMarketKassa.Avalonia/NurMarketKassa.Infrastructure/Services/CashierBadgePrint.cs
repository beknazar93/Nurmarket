using NurMarketKassa.Services.Hardware;

namespace NurMarketKassa.Services;

/// <summary>2026-12-01 (1.18.0): печать бейджа кассира. Лента — через принтер чеков кассы (ESC/POS, родной QR принтера, ширина по настройкам чековой печати,
/// очередь <see cref="ReceiptPrintService.PrinterGate"/>); A4 — страницей-картинкой через драйвер Windows/CUPS (<see cref="ClientDocPrint"/>).
/// Оба метода возвращают понятный текст ошибки на языке интерфейса или null; код QR в журнал не пишется.</summary>
public static class CashierBadgePrint
{
    private static string Fail(string detail) =>
        Tr.T("Не удалось напечатать бейдж: ", "Бейджди басып чыгаруу мүмкүн болгон жок: ", "Could not print the badge: ", "Rozet yazdırılamadı: ", "Beydjni chop etib bo'lmadi: ") + detail;

    /// <summary>Бейдж на чековую ленту. Блокирующий — вызывать из Task.Run.</summary>
    public static string? PrintRibbon(CashierBadgeCard card)
    {
        var prefs = UserPreferences.Instance;
        if (!prefs.ReceiptEnabled)
            return Tr.T("Печать чеков выключена в настройках кассы — сохраните PDF ленты и напечатайте его.",
                "Чек басып чыгаруу кассанын жөндөөлөрүндө өчүрүлгөн — лентанын PDF'ин сактап, басып чыгарыңыз.",
                "Receipt printing is turned off in the till settings — save the ribbon PDF and print it.",
                "Fiş yazdırma kasa ayarlarında kapalı — şerit PDF'ini kaydedip yazdırın.",
                "Chek chop etish kassa sozlamalarida o'chirilgan — lenta PDF'ini saqlab, chop eting.");
        if (HardwareModeHelper.IsNonePort(prefs.ReceiptDevicePath))
            return Tr.T("Принтер чеков не выбран в настройках — сохраните PDF ленты и напечатайте его.",
                "Чек принтери жөндөөлөрдө тандалган эмес — лентанын PDF'ин сактап, басып чыгарыңыз.",
                "No receipt printer is selected in the settings — save the ribbon PDF and print it.",
                "Ayarlarda fiş yazıcısı seçilmemiş — şerit PDF'ini kaydedip yazdırın.",
                "Sozlamalarda chek printeri tanlanmagan — lenta PDF'ini saqlab, chop eting.");
        try
        {
            var text = CashierBadgeSkia.RibbonText(card, ReceiptLayout.CharWidth);
            var taken = ReceiptPrintService.PrinterGate.Wait(TimeSpan.FromSeconds(15));
            try
            {
                EscPosTextReceiptPrinter.PrintFiscal(prefs.ToReceiptPrinterSettings(), text);
            }
            finally
            {
                if (taken)
                    ReceiptPrintService.PrinterGate.Release();
            }
            PosLogger.Log("Бейдж кассира: напечатан на чековой ленте.", "STAFF");
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Бейдж кассира: печать на ленту не удалась ({ex.GetType().Name}).", "PRINTER");
            return Fail(ex.Message);
        }
    }

    /// <summary>Бейдж на лист A4 выбранным принтером (страница-картинка 200 dpi). Блокирующий — вызывать из Task.Run.</summary>
    public static string? PrintA4(string printer, string documentName, CashierBadgeCard card)
    {
        try
        {
            var png = CashierBadgeSkia.RenderPng(card, CashierBadgeFormat.A4, dpi: 200);
            var error = ClientDocPrint.Print(printer, documentName, new[] { png });
            if (error is null)
                PosLogger.Log("Бейдж кассира: напечатан на листе A4.", "STAFF");
            return error;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Бейдж кассира: печать A4 не удалась ({ex.GetType().Name}).", "PRINTER");
            return Fail(ex.Message);
        }
    }
}
