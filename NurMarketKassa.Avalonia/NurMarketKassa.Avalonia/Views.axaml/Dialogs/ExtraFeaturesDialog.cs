using Avalonia;
using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-11 (решение владельца): пункт меню и окно «Доп. функции» убраны — каждая функция стала отдельной плиткой Маркетплейса (<see cref="MarketplaceToolCards"/>),
/// здесь остался только список функций и общий вход «открыть» (права и окна те же, что были в окне «Доп. функции» с 2026-12-04, этап 1 и 2 плана «касса и программа владельца вместе»).
/// Имя класса прежнее: на <see cref="MenuText"/> ссылаются другие окна (в заголовках сообщений).</summary>
public static class ExtraFeaturesDialog
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public static string MenuText => T("Доп. функции", "Кошумча функциялар", "Extra tools", "Ek işlevler", "Qo'shimcha funksiyalar");

    /// <summary>Пункт окна: ключ, подписи, виден ли, какое право, что открыть. <paramref name="Launch"/> — вход со своим правилом открытия (мастер переноса,
    /// модальное окно клиентов, приёмка склада); тогда <paramref name="Create"/> не используется.</summary>
    public sealed record Item(string Key, string Title, string Note, bool Visible, string? Permission, Func<Window>? Create, Action<Window>? Launch = null, string Card = "");

    public static IReadOnlyList<Item> Items() => new[]
    {
        new Item("daysummary", T("Итог дня", "Күндүн жыйынтыгы", "Day summary", "Gün özeti", "Kun yakuni"),
            T("Выручка, оплаты, долги и заканчивающиеся товары", "Түшүм, төлөмдөр, карыздар жана түгөнүп бараткан товарлар",
                "Revenue, payments, debts and items running low", "Ciro, ödemeler, borçlar ve azalan ürünler", "Tushum, to'lovlar, qarzlar va tugayotgan mahsulotlar"),
            true, PosPermissions.ViewAnalytics, () => new DaySummaryDialog(), Card: "day_summary"),
        // 2026-12-04 (этап 2): перенос данных — ровно то, что на этом тарифе есть в программе владельца (платное внутри мастера и накладной — по TariffGate).
        new Item("transfer", T("Загрузка товаров из файла", "Товарларды файлдан жүктөө", "Load products from a file", "Ürünleri dosyadan yükle", "Mahsulotlarni fayldan yuklash"),
            T("Перенос из Excel, CSV и других программ", "Excel, CSV жана башка программалардан которуу", "Move from Excel, CSV and other programs",
                "Excel, CSV ve diğer programlardan aktarım", "Excel, CSV va boshqa dasturlardan ko'chirish"),
            ImportAccess.Allowed, PosPermissions.EditProducts, null, kassa => BulkImportWizardWindow.OpenTransfer(kassa), Card: "import_goods"),
        new Item("clients", T("Клиенты из файла", "Кардарлар файлдан", "Customers from a file", "Dosyadan müşteriler", "Mijozlar fayldan"),
            T("Список клиентов из Excel или CSV", "Excel же CSV'ден кардарлардын тизмеси", "Customer list from Excel or CSV",
                "Excel veya CSV'den müşteri listesi", "Excel yoki CSV dan mijozlar ro'yxati"),
            ImportAccess.Allowed, PosPermissions.EditProducts, null, kassa => _ = ShowClientsImportAsync(kassa), Card: "import_clients"),
        new Item("invoice", T("Накладная из файла", "Накладной файлдан", "Invoice from a file", "Dosyadan fatura", "Yuk xati fayldan"),
            T("Накладная поставщика — в «Склад → Приёмка»", "Жеткирүүчүнүн накладнойу — «Кампа → Кабыл алуу» бөлүмүнө", "Supplier invoice into “Warehouse → Receiving”",
                "Tedarikçi faturası — «Depo → Mal kabul»", "Yetkazib beruvchi yuk xati — «Ombor → Qabul»"),
            ImportAccess.Allowed, PosPermissions.ViewProducts, null, kassa => (kassa as MainWindow)?.OpenInvoiceImport(), Card: "import_invoice"),
        new Item("calculator", T("Калькуляция", "Калькуляция", "Pricing calculator", "Hesaplama", "Kalkulyatsiya"),
            T("Цена по наценке, себестоимость партии, проверка цен", "Үстөк боюнча баа, партиянын өздүк наркы, бааларды текшерүү",
                "Price by markup, batch cost, price check", "Kâr oranıyla fiyat, parti maliyeti, fiyat denetimi", "Ustama bo'yicha narx, partiya tannarxi, narxlarni tekshirish"),
            true, PosPermissions.ViewAnalytics, () => new CalculatorWindow(), Card: "price_calc"),
        new Item("timesheet", T("Табель", "Табель", "Timesheet", "Çizelge", "Tabel"),
            T("Отметки сотрудников по дням и итоги по сменам", "Кызматкерлердин күндөр боюнча белгилери жана сменалардын жыйынтыгы",
                "Daily staff marks and shift totals", "Günlük personel işaretleri ve vardiya toplamları", "Xodimlarning kunlik belgilari va smena yakunlari"),
            UserPreferences.Instance.StaffTimesheetUnlocked && !SectionVisibility.IsHidden("kassa.timesheet"), PosPermissions.ViewSettings, () => new StaffTimesheetWindow(), Card: "timesheet"),
        // Акции: признак сервера и роль владелец/админ — как в программе владельца (PromotionsWindow.CanOffer).
        new Item("promotions", T("Акции", "Акциялар", "Promotions", "Kampanyalar", "Aksiyalar"),
            T("Скидки, которые касса считает сама", "Касса өзү эсептеген арзандатуулар", "Discounts the till calculates itself",
                "Kasanın kendisi hesapladığı indirimler", "Kassa o'zi hisoblaydigan chegirmalar"),
            PromotionsWindow.CanOffer(), null, () => new PromotionsWindow(), Card: "promotions"),
        // 2026-12-10: скидочные купоны — выдача и печать на чековый принтер; роль владелец/админ (CouponsWindow.CanOffer), как у «Акций»; в программе владельца — отдельный пункт меню.
        new Item("coupons", T("Скидочные купоны", "Арзандатуу купондору", "Discount coupons", "İndirim kuponları", "Chegirma kuponlari"),
            T("Выдать и напечатать купон на скидку", "Арзандатуу купонун берүү жана басып чыгаруу", "Issue and print a discount coupon",
                "İndirim kuponu ver ve yazdır", "Chegirma kuponini berish va chop etish"),
            CouponsWindow.CanOffer(), null, () => new CouponsWindow(), Card: "coupons"),
        new Item("siteorders", T("Заказы с сайта", "Сайттан заказдар", "Website orders", "Web sitesi siparişleri", "Saytdan buyurtmalar"),
            T("Заказы покупателей с витрины и из Telegram-бота", "Витринадан жана Telegram-боттон түшкөн заказдар",
                "Customer orders from the showcase and the Telegram bot", "Vitrinden ve Telegram botundan siparişler", "Vitrina va Telegram-botdan buyurtmalar"),
            OwnerExtras.ShowcaseConnected, PosPermissions.ViewOrders, () => new SiteOrdersWindow(), Card: "site_orders"),
        new Item("sitesettings", T("Настройки витрины", "Витринанын жөндөөлөрү", "Showcase settings", "Vitrin ayarları", "Vitrina sozlamalari"),
            T("Адрес витрины и номер WhatsApp для заказов", "Витринанын дареги жана заказдар үчүн WhatsApp номери",
                "Showcase address and WhatsApp number for orders", "Vitrin adresi ve siparişler için WhatsApp numarası", "Vitrina manzili va buyurtmalar uchun WhatsApp raqami"),
            OwnerExtras.ShowcaseConnected, PosPermissions.ViewSettings, () => new SiteSettingsWindow(), Card: "site_settings"),
        new Item("removals", T("Удалено из чека", "Чектен алынгандар", "Removed from receipt", "Fişten çıkarılanlar", "Chekdan olib tashlanganlar"),
            T("Строки, убранные из чека до оплаты", "Төлөөгө чейин чектен алынган саптар", "Lines removed before payment",
                "Ödemeden önce çıkarılan satırlar", "To'lovdan oldin olib tashlangan qatorlar"),
            true, PosPermissions.ViewSettings, () => new CartRemovalsWindow(), Card: "cart_removals"),
    };

    private static async Task ShowClientsImportAsync(Window kassa)
    {
        try
        {
            await ClientsImportWindow.ShowAsync(kassa).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Доп. функции: клиенты из файла не открылись: {ex}", "WARNING");
        }
    }

    /// <summary>Открыть функцию по ключу (прежний вход окна «Доп. функции»): сначала право, потом окно. Возвращает текст отказа (нет права, нет такой функции, функция сейчас недоступна) или null — открыто.</summary>
    public static string? TryOpen(Window host, IPermissionService permissions, string key)
    {
        var item = Items().FirstOrDefault(i => i.Key == key);
        if (item is null)
            return T("Функция не найдена.", "Функция табылган жок.", "The feature was not found.", "Özellik bulunamadı.", "Funksiya topilmadi.");
        if (!item.Visible)
            return T("Сейчас недоступно: нужна роль владельца или администратора и включённая функция.", "Азыр жеткиликсиз: ээсинин же администратордун ролу жана күйгүзүлгөн функция керек.",
                "Not available now: the owner or administrator role and the feature turned on are needed.", "Şu an kullanılamıyor: sahip veya yönetici rolü ve açık özellik gerekir.", "Hozir mavjud emas: egasi yoki administrator roli va yoqilgan funksiya kerak.");
        if (item.Permission is { } permission && !permissions.HasPermission(permission))
        {
            PosLogger.Log($"Permission denied: {permission}", "WARNING");
            return PermissionService.DeniedMessage(permissions, permission);
        }
        // 2026-12-07: новые права сотрудника (табель, сайт) — явный запрет показываем тут же.
        var funcRight = item.Key == "timesheet" ? FuncRights.ViewTimesheet : item.Key == "sitesettings" ? FuncRights.ManageSite : null;
        if (funcRight is not null && FuncRights.IsDenied(funcRight))
            return FuncRights.DeniedMessage(funcRight);
        try
        {
            if (item.Launch is { } launch)
            {
                launch(host);
                return null;
            }
            if (item.Key == "removals")
            {
                _ = PosDialogHost.ShowAsync(item.Create!(), host);
                return null;
            }
            var windowKey = "extra:" + item.Key;
            if (WindowSingleton.TryActivate(windowKey))
                return null;
            var window = item.Create!();
            window.Opened += (_, _) => window.FitToKassaScreen(); // окна программы владельца крупнее экрана кассы 1024×768
            window.Show(host);
            WindowSingleton.Register(windowKey, window);
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Функция «{item.Key}» не открылась: {ex}", "WARNING");
            return T("Не удалось открыть: ", "Ачуу мүмкүн болгон жок: ", "Could not open: ", "Açılamadı: ", "Ochib bo'lmadi: ") + ServerOutageMonitor.UserText(ex);
        }
    }
}
