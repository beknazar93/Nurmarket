using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-13 (мобилка без интернета): программа владельца тоже принимает телефоны по сети магазина — телефон, у которого пропал интернет, добавляет через неё новые товары
/// (они встают в «Неотправленное» с пометкой «С телефона» и уходят на сервер сами). Включается в Настройках → Печать (карточка «Телефон: товары без интернета»); по умолчанию выключено, порт закрыт.
/// Сканы чека здесь не принимаются: телефон получает «касса не готова». Сервер, сопряжение и очередь — общие с кассой (<see cref="PhoneLinkHost"/>).</summary>
public partial class OwnerShellWindow
{
    private bool _phoneLinkHooked;

    private void StartPhoneLinkOwner()
    {
        if (!PhoneLinkHost.Supported)
            return;
        try
        {
            PhoneLinkHost.AttachOwner(this);
            if (!_phoneLinkHooked)
            {
                _phoneLinkHooked = true;
                Closed += (_, _) => PhoneLinkHost.Detach(this);
            }
        }
        catch (Exception ex)
        {
            // Приём телефонов не должен мешать входу в программу владельца.
            PosLogger.Log($"PHONELINK: приём телефонов в программе владельца не запущен: {ex.Message}", "WARNING");
        }
    }
}
