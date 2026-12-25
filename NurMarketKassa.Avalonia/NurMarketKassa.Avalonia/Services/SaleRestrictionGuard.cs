using Avalonia.Controls;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-25 (сравнение с UMAG, раздел 6, п. 6; модуль Маркетплейса «Касса Плюс»): запреты продажи при добавлении товара в чек — одна точка вызова рядом с ExpiredSaleGuard
// (MainWindow.AddProductFromCatalogAsync и весовой штрихкод). Правила — SaleRestrictions (общие настройки магазина, правит владелец), время — по часам сервера.
// 1) «по часам»: товар/категория не продаётся в интервале — касса не добавляет и пишет почему; обход — PIN владельца/администратора (то же окно и та же проверка
//    на сервере, что у просрочки), каждое подтверждение и отказ — в журнал «Подозрительные операции» (FraudMonitor.OnPin);
// 2) «18+»: одно нажатие «Покупателю есть 18» (Enter = «Убрать» — следующий скан не подтвердит возраст случайно).
// Модуль выключен или правил нет — ничего не делает. Ничего не бросает: сбой проверки = «можно» (касса не должна встать из-за подсказки).

public static class SaleRestrictionGuard
{
    // Возраст по товару помним минуту: «+» ещё одной бутылки того же покупателя не спрашивает второй раз.
    private static readonly Dictionary<string, DateTime> AgeChecked = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan AgeCheckedFor = TimeSpan.FromMinutes(1);
    // Обход по PIN помним 3 минуты (как «продать просрочку по PIN»): шесть бутылок в одном чеке — один PIN.
    private static readonly Dictionary<string, DateTime> PinAllowed = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan PinAllowedFor = TimeSpan.FromMinutes(3);

    private static bool Fresh(Dictionary<string, DateTime> map, string id)
    {
        lock (map)
            return map.TryGetValue(id, out var until) && until > DateTime.UtcNow;
    }

    private static void Mark(Dictionary<string, DateTime> map, string id, TimeSpan span)
    {
        lock (map)
        {
            var now = DateTime.UtcNow;
            foreach (var old in map.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList())
                map.Remove(old);
            map[id] = now + span;
        }
    }

    /// <summary>true — товар можно добавить в чек.</summary>
    public static async Task<bool> ConfirmAsync(Window? owner, CatalogProductTileVm vm)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(vm.Id))
                return true;
            var check = SaleRestrictions.CheckNow(vm.Id, vm.Category);
            if (!check.Any)
                return true;
            if (check.HoursRule is { } rule && !Fresh(PinAllowed, vm.Id) && !await BypassByPinAsync(owner, vm, rule).ConfigureAwait(true))
                return false;
            if (check.Adult && !Fresh(AgeChecked, vm.Id))
            {
                var ok = await PosDialogs.ConfirmYesNoModalAsync(owner, SaleRestrictions.AdultText(vm.Title),
                    Tr.T("Товар 18+", "18+ товар", "18+ product", "18+ ürün", "18+ mahsulot"),
                    confirmText: Tr.T("Покупателю есть 18", "Сатып алуучу 18 жашта", "Customer is 18+", "Müşteri 18 yaşında", "Xaridor 18 yoshda"),
                    cancelText: Tr.T("Убрать", "Алып салуу", "Remove", "Kaldır", "Olib tashlash"), enterCancels: true).ConfigureAwait(true);
                PosLogger.Log($"Запреты продажи: «{vm.Title}» 18+ — {(ok ? "возраст подтверждён кассиром" : "не подтверждён, товар не добавлен")}.", "INFO");
                if (!ok)
                    return false;
                Mark(AgeChecked, vm.Id, AgeCheckedFor);
            }
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Запреты продажи: проверка не выполнена ({ex.GetType().Name}: {ex.Message}) — товар добавлен.", "WARNING");
            return true;
        }
    }

    /// <summary>Запрет по часам: сообщение «почему» и предложение PIN. Подтверждение/отказ PIN — в журнал антифрода.</summary>
    private static async Task<bool> BypassByPinAsync(Window? owner, CatalogProductTileVm vm, SaleHoursRule rule)
    {
        var hours = SaleRestrictions.HoursText(rule);
        var askPin = await PosDialogs.ConfirmYesNoModalAsync(owner, SaleRestrictions.BlockedText(vm.Title, rule),
            Tr.T("Продажа запрещена", "Сатууга тыюу салынган", "Sale not allowed", "Satış yasak", "Sotish taqiqlangan"),
            confirmText: Tr.T("Ввести PIN", "PIN киргизүү", "Enter PIN", "PIN gir", "PIN kiritish"),
            cancelText: Tr.T("Понятно", "Түшүнүктүү", "OK", "Anladım", "Tushunarli"), danger: true, enterCancels: true).ConfigureAwait(true);
        if (!askPin)
        {
            PosLogger.Log($"Запреты продажи: «{vm.Title}» не добавлен — запрет {hours}.", "INFO");
            return false;
        }
        var granted = await ExpiredSaleGuard.AskOwnerPinAsync(reason: SaleRestrictions.BlockedText(vm.Title, rule)).ConfigureAwait(true);
        FraudMonitor.OnPin(GuardAction.SaleRestriction, 0, granted, $"{vm.Title} · {hours}");
        PosLogger.Log($"Запреты продажи: «{vm.Title}» (запрет {hours}) — PIN {(granted ? "принят, продажа разрешена" : "не принят")}.", granted ? "INFO" : "WARNING");
        if (!granted)
        {
            App.GetRequiredService<IUserPrompts>().ShowToast(ExpiredSaleGuard.LastPinCheckUnavailable
                ? Tr.T("Нет связи — PIN не проверен, товар не добавлен.", "Байланыш жок — PIN текшерилген жок, товар кошулган жок.", "No connection — the PIN was not checked, the product was not added.",
                    "Bağlantı yok — PIN doğrulanmadı, ürün eklenmedi.", "Aloqa yo'q — PIN tekshirilmadi, mahsulot qo'shilmadi.")
                : Tr.T("PIN не принят — товар не добавлен.", "PIN кабыл алынган жок — товар кошулган жок.", "PIN not accepted — the product was not added.", "PIN kabul edilmedi — ürün eklenmedi.", "PIN qabul qilinmadi — mahsulot qo'shilmadi."),
                isWarning: true);
            return false;
        }
        Mark(PinAllowed, vm.Id, PinAllowedFor);
        return true;
    }
}
