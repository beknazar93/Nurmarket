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
    // 2026-12-26 (аудит кассы, п.8): подтверждения помним В ЧЕКЕ (ключ — id корзины), а не по товару на минуту/3 минуты для всех: раньше PIN или «есть 18»
    // переходили на следующего покупателя. Сбрасываются после оплаты (ForgetReceipt) и когда чек пуст (очистили, убрали все строки).
    // Шесть бутылок в одном чеке — по-прежнему один PIN и один вопрос.
    private static readonly object Gate = new();
    private static readonly Dictionary<string, HashSet<string>> AgeChecked = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, HashSet<string>> PinAllowed = new(StringComparer.Ordinal);

    private static string Key(string? receiptKey) => receiptKey ?? "";

    private static bool Has(Dictionary<string, HashSet<string>> map, string? receiptKey, string id)
    {
        lock (Gate)
            return map.TryGetValue(Key(receiptKey), out var set) && set.Contains(id);
    }

    private static void Mark(Dictionary<string, HashSet<string>> map, string? receiptKey, string id)
    {
        lock (Gate)
        {
            if (!map.TryGetValue(Key(receiptKey), out var set))
                map[Key(receiptKey)] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(id);
        }
    }

    /// <summary>2026-12-26 (п.8): забыть подтверждения чека (оплачен, очищен).</summary>
    public static void ForgetReceipt(string? receiptKey)
    {
        lock (Gate)
        {
            AgeChecked.Remove(Key(receiptKey));
            PinAllowed.Remove(Key(receiptKey));
        }
    }

    /// <summary>true — товар можно добавить в чек. <paramref name="receiptKey"/> — id корзины текущего чека; <paramref name="receiptEmpty"/> — в чеке ещё нет строк
    /// (подтверждения прошлого содержимого этого чека не действуют).</summary>
    public static async Task<bool> ConfirmAsync(Window? owner, CatalogProductTileVm vm, string? receiptKey = null, bool receiptEmpty = false)
    {
        try
        {
            if (receiptEmpty)
                ForgetReceipt(receiptKey);
            if (string.IsNullOrWhiteSpace(vm.Id))
                return true;
            var check = SaleRestrictions.CheckNow(vm.Id, vm.Category);
            return await ConfirmCheckAsync(owner, vm.Id, vm.Title, check, receiptKey, atPayment: false).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Запреты продажи: проверка не выполнена ({ex.GetType().Name}: {ex.Message}) — товар добавлен.", "WARNING");
            return true;
        }
    }

    /// <summary>2026-12-26 (аудит кассы, п.4): перед оплатой — снова по всем строкам чека. Запрет по часам мог начаться после добавления (товар пробили в 22:59),
    /// а 18+ — не подтверждён в этом чеке (чек из отложенных, с другой кассы, после перезапуска). Запрещённые по часам — PIN (тот же путь, что при добавлении),
    /// 18+ — вопрос о возрасте. Модуль «Касса Плюс» выключен — ничего не делает (как раньше). false — оплату не начинать.</summary>
    public static async Task<bool> ConfirmBeforePaymentAsync(Window? owner, IEnumerable<(string ProductId, string Title)> lines, string? receiptKey)
    {
        try
        {
            if (!SaleRestrictionFeature.IsAvailable)
                return true;
            foreach (var (productId, title) in lines.Where(l => !string.IsNullOrWhiteSpace(l.ProductId)).DistinctBy(l => l.ProductId, StringComparer.OrdinalIgnoreCase).ToList())
            {
                var category = (CatalogCacheService.FindProductById(productId) ?? LocalProductRepository.Instance.TryGetTileById(productId))?.Category;
                var check = SaleRestrictions.CheckNow(productId, category);
                if (!await ConfirmCheckAsync(owner, productId, title, check, receiptKey, atPayment: true).ConfigureAwait(true))
                    return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Запреты продажи: проверка перед оплатой не выполнена ({ex.GetType().Name}: {ex.Message}) — оплата продолжается.", "WARNING");
            return true;
        }
    }

    private static async Task<bool> ConfirmCheckAsync(Window? owner, string productId, string title, SaleRestrictionCheck check, string? receiptKey, bool atPayment)
    {
        if (!check.Any)
            return true;
        if (check.HoursRule is { } rule && !Has(PinAllowed, receiptKey, productId) && !await BypassByPinAsync(owner, productId, title, rule, receiptKey, atPayment).ConfigureAwait(true))
            return false;
        if (check.Adult && !Has(AgeChecked, receiptKey, productId))
        {
            var ok = await PosDialogs.ConfirmYesNoModalAsync(owner, SaleRestrictions.AdultText(title),
                Tr.T("Товар 18+", "18+ товар", "18+ product", "18+ ürün", "18+ mahsulot"),
                confirmText: Tr.T("Покупателю есть 18", "Сатып алуучу 18 жашта", "Customer is 18+", "Müşteri 18 yaşında", "Xaridor 18 yoshda"),
                cancelText: atPayment ? Tr.T("Не платить", "Төлөбөө", "Do not pay", "Ödeme", "To'lamaslik") : Tr.T("Убрать", "Алып салуу", "Remove", "Kaldır", "Olib tashlash"),
                enterCancels: true).ConfigureAwait(true);
            PosLogger.Log($"Запреты продажи: «{title}» 18+ {(atPayment ? "(перед оплатой) " : "")}— {(ok ? "возраст подтверждён кассиром" : atPayment ? "не подтверждён, оплата остановлена" : "не подтверждён, товар не добавлен")}.", "INFO");
            if (!ok)
                return false;
            Mark(AgeChecked, receiptKey, productId);
        }
        return true;
    }

    /// <summary>Запрет по часам: сообщение «почему» и предложение PIN. Подтверждение/отказ PIN — в журнал антифрода.</summary>
    private static async Task<bool> BypassByPinAsync(Window? owner, string productId, string title, SaleHoursRule rule, string? receiptKey, bool atPayment)
    {
        var hours = SaleRestrictions.HoursText(rule);
        var askPin = await PosDialogs.ConfirmYesNoModalAsync(owner, SaleRestrictions.BlockedText(title, rule),
            Tr.T("Продажа запрещена", "Сатууга тыюу салынган", "Sale not allowed", "Satış yasak", "Sotish taqiqlangan"),
            confirmText: Tr.T("Ввести PIN", "PIN киргизүү", "Enter PIN", "PIN gir", "PIN kiritish"),
            cancelText: Tr.T("Понятно", "Түшүнүктүү", "OK", "Anladım", "Tushunarli"), danger: true, enterCancels: true).ConfigureAwait(true);
        if (!askPin)
        {
            PosLogger.Log($"Запреты продажи: «{title}» {(atPayment ? "— оплата остановлена" : "не добавлен")} — запрет {hours}.", "INFO");
            return false;
        }
        var granted = await ExpiredSaleGuard.AskOwnerPinAsync(reason: SaleRestrictions.BlockedText(title, rule)).ConfigureAwait(true);
        FraudMonitor.OnPin(GuardAction.SaleRestriction, 0, granted, $"{title} · {hours}");
        PosLogger.Log($"Запреты продажи: «{title}» (запрет {hours}) — PIN {(granted ? "принят, продажа разрешена" : "не принят")}.", granted ? "INFO" : "WARNING");
        if (!granted)
        {
            App.GetRequiredService<IUserPrompts>().ShowToast(atPayment
                ? Tr.T($"PIN не принят — «{title}» сейчас продавать нельзя. Уберите товар из чека или оплатите позже.",
                    $"PIN кабыл алынган жок — «{title}» азыр сатууга болбойт. Товарды чектен алып салыңыз же кийинчерээк төлөңүз.",
                    $"PIN not accepted — “{title}” cannot be sold now. Remove it from the receipt or pay later.",
                    $"PIN kabul edilmedi — «{title}» şu anda satılamaz. Ürünü fişten çıkarın veya daha sonra ödeyin.",
                    $"PIN qabul qilinmadi — «{title}» hozir sotilmaydi. Mahsulotni chekdan olib tashlang yoki keyinroq to'lang.")
                : ExpiredSaleGuard.LastPinCheckUnavailable
                ? Tr.T("Нет связи — PIN не проверен, товар не добавлен.", "Байланыш жок — PIN текшерилген жок, товар кошулган жок.", "No connection — the PIN was not checked, the product was not added.",
                    "Bağlantı yok — PIN doğrulanmadı, ürün eklenmedi.", "Aloqa yo'q — PIN tekshirilmadi, mahsulot qo'shilmadi.")
                : Tr.T("PIN не принят — товар не добавлен.", "PIN кабыл алынган жок — товар кошулган жок.", "PIN not accepted — the product was not added.", "PIN kabul edilmedi — ürün eklenmedi.", "PIN qabul qilinmadi — mahsulot qo'shilmadi."),
                isWarning: true);
            return false;
        }
        Mark(PinAllowed, receiptKey, productId);
        return true;
    }
}
