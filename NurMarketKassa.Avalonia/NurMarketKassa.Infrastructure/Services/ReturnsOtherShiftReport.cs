using System.Globalization;
using NurMarketKassa.Models;

namespace NurMarketKassa.Services;

/// <summary>2026-11-28 (ответ Умара 28.11): отчёт смены сервера (GET construction/shifts/{id}/report/) теперь отдаёт возвраты по чекам ДРУГИХ смен — returns_other_shift_cash_out
/// (выдано наличными в этой смене по чекам других смен), returns_other_shift_cash_back (вернулось в эту смену) и строку returns_other_shift_cash в cash_in_drawer_breakdown; сумма строк раскладки = expected_cash.
/// Здесь — подписи на 5 языках и строки печатного X/Z-отчёта. Только вывод: цифры берутся из <see cref="ServerShiftReport"/>, ничего не пересчитывается; нет ключа или ноль — ничего не показывается.</summary>
public static class ReturnsOtherShiftReport
{
    public static string Label => Tr.T("Возвраты по чекам других смен", "Башка смендердин чектери боюнча кайтаруулар", "Returns on other shifts' receipts",
        "Diğer vardiyaların fişlerine iadeler", "Boshqa smenalar cheklari bo'yicha qaytarishlar");

    public static string PaidOutLabel => Tr.T("выдано из ящика", "кутудан берилди", "paid out of the drawer", "çekmeceden verildi", "tortmadan berildi");

    public static string CameBackLabel => Tr.T("вернулось в эту смену", "ушул сменага кайтты", "came back to this shift", "bu vardiyaya döndü", "shu smenaga qaytdi");

    /// <summary>Пояснение к строке раскладки (подсказка): чьи это деньги и почему они в этой смене.</summary>
    public static string Tip => Tr.T(
        "Наличные по возвратам, оформленным в этой смене по чекам другой смены (из ящика), и возвраты чеков этой смены, сделанные в другой смене (вернулось в эту смену). Сервер учитывает их в сумме «В ящике должно быть».",
        "Бул сменада башка сменанын чектери боюнча жасалган кайтаруулардын накталай акчасы (кутудан) жана бул сменанын чектеринин башка сменада жасалган кайтаруулары (ушул сменага кайтты). Сервер аларды «Кассада болушу керек» суммасына кошот.",
        "Cash for returns made in this shift on another shift's receipts (out of the drawer) and returns of this shift's receipts made in another shift (came back to this shift). The server counts them in “Should be in the drawer”.",
        "Bu vardiyada başka bir vardiyanın fişleri için yapılan iadelerin nakdi (çekmeceden) ve bu vardiyanın fişlerinin başka vardiyada yapılan iadeleri (bu vardiyaya döndü). Sunucu bunları «Çekmecede olması gereken» tutarına katar.",
        "Bu smenada boshqa smena cheklari bo'yicha rasmiylashtirilgan qaytarishlarning naqd puli (tortmadan) va shu smena cheklarining boshqa smenada qilingan qaytarishlari (shu smenaga qaytdi). Server ularni «Qutida bo'lishi kerak» summasiga qo'shadi.");

    /// <summary>Одна строка для сводки смены на экране: «Возвраты по чекам других смен: выдано из ящика −N сом, вернулось в эту смену +M сом» (только ненулевые части). null — показывать нечего.</summary>
    public static string? SummaryLine(ServerShiftReport? server)
    {
        if (server is null)
            return null;
        var (paidOut, cameBack) = server.ReturnsOtherShiftParts;
        if (paidOut < 0.005m && cameBack < 0.005m)
            return null;
        var som = Tr.T("сом", "сом", "som", "som", "so'm");
        var parts = new List<string>();
        if (paidOut >= 0.005m)
            parts.Add($"{PaidOutLabel} −{paidOut.ToString("N2", CultureInfo.CurrentCulture)} {som}");
        if (cameBack >= 0.005m)
            parts.Add($"{CameBackLabel} +{cameBack.ToString("N2", CultureInfo.CurrentCulture)} {som}");
        return $"{Label}: {string.Join(", ", parts)}";
    }

    /// <summary>Строки печатного отчёта: заголовок и по строке на «выдано» / «вернулось», только ненулевые. Нет отчёта сервера, ключей или обе суммы нули — пусто.</summary>
    public static List<string> PrintLines(ServerShiftReport? server)
    {
        var lines = new List<string>();
        if (server is null)
            return lines;
        var (paidOut, cameBack) = server.ReturnsOtherShiftParts;
        if (paidOut < 0.005m && cameBack < 0.005m)
            return lines;
        var som = Tr.T("сом", "сом", "som", "som", "so'm");
        lines.Add(Label + ":");
        if (paidOut >= 0.005m)
            lines.Add($"  {PaidOutLabel}: -{paidOut.ToString("0.00", CultureInfo.InvariantCulture)} {som}");
        if (cameBack >= 0.005m)
            lines.Add($"  {CameBackLabel}: +{cameBack.ToString("0.00", CultureInfo.InvariantCulture)} {som}");
        return lines;
    }
}
