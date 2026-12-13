using NurMarketKassa.Services;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-04 («Простая касса»): названия действий для крупных кнопок, «Моей панели», окна настройки и правила их показа.
// Сами действия выполняет вид (SimpleKassaView) теми же командами корзины и меню — своих правил оплаты и прав здесь нет.

public static class SimpleKassaActions
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public static string ModeTitle => T("Простая касса", "Жөнөкөй касса", "Simple register", "Basit kasa", "Oddiy kassa");

    public static string ExitTitle => T("Обычная касса", "Кадимки касса", "Standard register", "Normal kasa", "Odatiy kassa");

    public static string SetupTitle => T("Настроить кнопки", "Баскычтарды ыңгайлоо", "Set up buttons", "Düğmeleri ayarla", "Tugmalarni sozlash");

    public static string PanelTitle => T("Моя панель", "Менин панелим", "My panel", "Panelim", "Mening panelim");

    public static string Title(string id) => id switch
    {
        SimpleKassaRules.Quick => T("Быстрые товары", "Ыкчам товарлар", "Quick products", "Hızlı ürünler", "Tezkor mahsulotlar"),
        SimpleKassaRules.Quantity => T("Количество", "Саны", "Quantity", "Miktar", "Miqdor"),
        SimpleKassaRules.Plus => T("Плюс 1", "Бирди кошуу", "Plus one", "Bir artır", "Bittaga ko'paytirish"),
        SimpleKassaRules.Minus => T("Минус 1", "Бирди азайтуу", "Minus one", "Bir azalt", "Bittaga kamaytirish"),
        SimpleKassaRules.Edit => T("Изменить товар", "Товарды өзгөртүү", "Change item", "Ürünü değiştir", "Mahsulotni o'zgartirish"),
        SimpleKassaRules.Defer => T("Отложка", "Кийинкиге", "Hold", "Beklet", "Kechiktirish"),
        SimpleKassaRules.More => T("Доп. функции", "Кошумча функциялар", "More", "Ek işlevler", "Qo'shimcha"),
        SimpleKassaRules.Universal => T("Универсальный товар", "Универсалдуу товар", "Custom item", "Serbest ürün", "Universal mahsulot"),
        SimpleKassaRules.Delete => T("Удалить", "Өчүрүү", "Delete", "Sil", "O'chirish"),
        SimpleKassaRules.Pay => T("Оплата", "Төлөө", "Pay", "Ödeme", "To'lov"),
        SimpleKassaRules.Discount => T("Скидка на чек", "Чекке арзандатуу", "Receipt discount", "Fişe indirim", "Chekka chegirma"),
        SimpleKassaRules.Wholesale => T("Опт на весь чек", "Бүт чекке дүң баа", "Wholesale receipt", "Tüm fiş toptan", "Butun chek ulgurji"),
        SimpleKassaRules.NewReceipt => T("Новый чек", "Жаңы чек", "New receipt", "Yeni fiş", "Yangi chek"),
        SimpleKassaRules.ClearReceipt => T("Удалить чек", "Чекти өчүрүү", "Delete receipt", "Fişi sil", "Chekni o'chirish"),
        SimpleKassaRules.DeferredList => T("Отложенные чеки", "Калтырылган чектер", "Held receipts", "Bekleyen fişler", "Kechiktirilgan cheklar"),
        SimpleKassaRules.Restore => T("Вернуть отложенный", "Калтырылганды кайтаруу", "Restore held", "Bekleyeni geri al", "Kechiktirilganni qaytarish"),
        SimpleKassaRules.PayDebt => T("Оплата долга", "Карызды төлөө", "Pay debt", "Borç ödeme", "Qarzni to'lash"),
        SimpleKassaRules.Return => T("Возврат", "Кайтаруу", "Return", "İade", "Qaytarish"),
        SimpleKassaRules.History => T("История чеков", "Чектердин тарыхы", "Receipt history", "Fiş geçmişi", "Cheklar tarixi"),
        SimpleKassaRules.LastReceipt => T("Копия чека", "Чектин көчүрмөсү", "Receipt copy", "Fiş kopyası", "Chek nusxasi"),
        SimpleKassaRules.WriteOff => T("Списание", "Эсептен чыгаруу", "Write-off", "Zayi kaydı", "Hisobdan chiqarish"),
        SimpleKassaRules.Cash => T("Внесение и изъятие", "Кассага салуу, алуу", "Cash in / out", "Kasa giriş / çıkış", "Kirim va chiqim"),
        _ => id,
    };

    /// <summary>Крупный знак вместо подписи («+», «−»); null — подпись.</summary>
    public static string? Sign(string id) => id switch
    {
        SimpleKassaRules.Plus => "+",
        SimpleKassaRules.Minus => "−",
        _ => null,
    };

    /// <summary>Показывать ли действие этому сотруднику сейчас: скрытые меню разделы («Показывать разделы», тариф, права) не получают
    /// обходной кнопки. Права на само действие проверяют те же команды, что и в обычной кассе.</summary>
    public static bool IsVisible(string id, MainWindowViewModel? vm) => id switch
    {
        SimpleKassaRules.Return => vm?.SideMenu.CanViewReturn == true,
        SimpleKassaRules.PayDebt => vm?.SideMenu.CanViewPayDebt == true,
        // 2026-12-11 (схема «Старт»): «Отложка» — только при купленном «Долги Pro»; список/возврат отложенного — и пока отложенные чеки остались.
        SimpleKassaRules.Defer => vm?.Basket.CanHoldReceipt == true,
        SimpleKassaRules.DeferredList or SimpleKassaRules.Restore => vm?.Basket.ShowDeferredList == true,
        _ => SimpleKassaRules.IsKnown(id),
    };

    /// <summary>Подпись клавиши на кнопке: своя клавиша кнопки, иначе уже действующее назначение кассы. Пусто — клавиши нет.
    /// <paramref name="takenByGroup"/> — на клавише группа быстрых товаров (она важнее, такую подпись не показываем).</summary>
    public static string KeyHint(SimpleKassaSettings? settings, string id, PosHotkeyService hotkeys, Func<string, bool> takenByGroup)
    {
        var own = SimpleKassaRules.KeyFor(settings, id);
        if (own.Length > 0 && !(PosHotkeyService.IsBareFunctionKey(own) && takenByGroup(own)))
            return PosHotkeyService.Display(own);
        var gesture = id switch
        {
            SimpleKassaRules.Pay => hotkeys.GetGesture(PosHotkeyAction.Pay),
            SimpleKassaRules.Plus => hotkeys.GetGesture(PosHotkeyAction.AddCatalogItem),
            SimpleKassaRules.Minus => hotkeys.GetGesture(PosHotkeyAction.DecreaseQuantity),
            SimpleKassaRules.Delete => "Delete",
            SimpleKassaRules.Discount => hotkeys.GetGesture(PosHotkeyAction.ApplyDiscount),
            SimpleKassaRules.ClearReceipt => hotkeys.GetGesture(PosHotkeyAction.ClearCart),
            _ => "",
        };
        return gesture.Length > 0 ? PosHotkeyService.Display(gesture) : "";
    }
}
