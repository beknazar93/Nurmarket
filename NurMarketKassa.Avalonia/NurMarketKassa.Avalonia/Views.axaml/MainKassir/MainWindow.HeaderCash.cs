using Avalonia.Threading;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir;

// 2026-12-07 (владелец: «в маркетплейс верни отображение наверху суммы кассы»): строка «Касса: N сом» в шапке — только при включённой функции «Сумма кассы наверху»
// (HeaderCashFeature, по умолчанию выключена). Сумма — та же EffectiveShiftCashBalance; пересчитывается вместе с остальной шапкой (UpdateShiftBalanceUi: продажи, возвраты,
// внесения/изъятия, ответ сервера, язык). Пока функция выключена, ничего не читается и вёрстка прежняя.
public partial class MainWindow
{
    internal void UpdateHeaderCash()
    {
        var text = HeaderCashFeature.IsAvailable ? HeaderCashLine() : "";
        HeaderCashText.Text = text;
        // Вертикальный телефон — строка не показывается (не помещается), как было до 29.11.
        var shown = text.Length > 0 && !_portraitLayout;
        if (Classes.Contains("headercash") == shown)
            return;
        Classes.Set("headercash", shown);
        // Шапка стала шире или уже — узкий вид решается заново, а не по запомненной ширине.
        _headerOverflowAt = 0;
        Classes.Set("headertiny", false);
        UpdateHeaderNarrow();
    }

    private string HeaderCashLine()
    {
        var till = Tr.T("Касса: ", "Касса: ", "Till: ", "Kasa: ", "Kassa: ");
        var open = _session.IsShiftOpen;
        // Слепой пересчёт: при открытой смене сумму в ящике кассир не видит, иначе пересчёт не «слепой».
        if (open && OperationsGate.BlindCashCount) // 2026-12-11: см. OperationsGate
            return Tr.T("Касса: скрыто", "Касса: жашырылган", "Till: hidden", "Kasa: gizli", "Kassa: yashirilgan");
        if (EffectiveShiftCashBalance is not { } cash)
            return ""; // остаток ещё неизвестен — не рисуем «0»
        if (open)
            return till + MoneyText.Som(cash);
        // Смена закрыта: пересчитанный остаток в ящике — с пометкой; нуля «по умолчанию» не показываем.
        return cash > 0m
            ? till + MoneyText.Som(cash) + Tr.T(" (смена закрыта)", " (смена жабылды)", " (shift closed)", " (vardiya kapalı)", " (smena yopilgan)")
            : "";
    }

    /// <summary>Функцию включили или выключили в Маркетплейсе (или пришли модули с сервера) — событие может прийти из фонового потока.</summary>
    private void OnPacksChangedHeaderCash() => Dispatcher.UIThread.Post(UpdateHeaderCash, DispatcherPriority.Background);
}
