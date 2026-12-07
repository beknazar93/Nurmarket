using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-04 (решение владельца, этап 1 плана «касса и программа владельца вместе»): «Доп. функции» кассы на «Старте», «Мини» и «Своё» —
/// «Итог дня» и перенос данных (этап 2: товары, клиенты, накладная из файла — те же окна и права, что в программе владельца), калькуляция, табель, акции, заказы с сайта и настройки витрины, «Удалено из чека». Окна те же, что в программе владельца; редактор сайта не переносится.
/// Только владелец и администратор (<see cref="OwnerExtras.MenuAvailable"/>), у каждого пункта — то же право, что у раздела в программе владельца.
/// 2026-12-04 (решение владельца «требовать покупку»): «Табель» — платный, по тому же правилу, что пункт «Табель» в меню кассы: виден, только когда
/// «Учёт сотрудников» подключён (ключ или сервер; цена и подключение — в Маркетплейсе) и пункт не скрыт в «Разделах меню».</summary>
public sealed class ExtraFeaturesDialog : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public static string MenuText => T("Доп. функции", "Кошумча функциялар", "Extra tools", "Ek işlevler", "Qo'shimcha funksiyalar");

    /// <summary>Пункт окна: ключ, подписи, виден ли, какое право, что открыть. <paramref name="Launch"/> — вход со своим правилом открытия (мастер переноса,
    /// модальное окно клиентов, приёмка склада); тогда <paramref name="Create"/> не используется.</summary>
    public sealed record Item(string Key, string Title, string Note, bool Visible, string? Permission, Func<Window>? Create, Action<Window>? Launch = null);

    public static IReadOnlyList<Item> Items() => new[]
    {
        new Item("daysummary", T("Итог дня", "Күндүн жыйынтыгы", "Day summary", "Gün özeti", "Kun yakuni"),
            T("Выручка, оплаты, долги и заканчивающиеся товары", "Түшүм, төлөмдөр, карыздар жана түгөнүп бараткан товарлар",
                "Revenue, payments, debts and items running low", "Ciro, ödemeler, borçlar ve azalan ürünler", "Tushum, to'lovlar, qarzlar va tugayotgan mahsulotlar"),
            true, PosPermissions.ViewAnalytics, () => new DaySummaryDialog()),
        // 2026-12-04 (этап 2): перенос данных — ровно то, что на этом тарифе есть в программе владельца (платное внутри мастера и накладной — по TariffGate).
        new Item("transfer", T("Загрузка товаров из файла", "Товарларды файлдан жүктөө", "Load products from a file", "Ürünleri dosyadan yükle", "Mahsulotlarni fayldan yuklash"),
            T("Перенос из Excel, CSV и других программ", "Excel, CSV жана башка программалардан которуу", "Move from Excel, CSV and other programs",
                "Excel, CSV ve diğer programlardan aktarım", "Excel, CSV va boshqa dasturlardan ko'chirish"),
            ImportAccess.Allowed, PosPermissions.EditProducts, null, kassa => BulkImportWizardWindow.OpenTransfer(kassa)),
        new Item("clients", T("Клиенты из файла", "Кардарлар файлдан", "Customers from a file", "Dosyadan müşteriler", "Mijozlar fayldan"),
            T("Список клиентов из Excel или CSV", "Excel же CSV'ден кардарлардын тизмеси", "Customer list from Excel or CSV",
                "Excel veya CSV'den müşteri listesi", "Excel yoki CSV dan mijozlar ro'yxati"),
            ImportAccess.Allowed, PosPermissions.EditProducts, null, kassa => _ = ShowClientsImportAsync(kassa)),
        new Item("invoice", T("Накладная из файла", "Накладной файлдан", "Invoice from a file", "Dosyadan fatura", "Yuk xati fayldan"),
            T("Накладная поставщика — в «Склад → Приёмка»", "Жеткирүүчүнүн накладнойу — «Кампа → Кабыл алуу» бөлүмүнө", "Supplier invoice into “Warehouse → Receiving”",
                "Tedarikçi faturası — «Depo → Mal kabul»", "Yetkazib beruvchi yuk xati — «Ombor → Qabul»"),
            ImportAccess.Allowed, PosPermissions.ViewProducts, null, kassa => (kassa as MainWindow)?.OpenInvoiceImport()),
        new Item("calculator", T("Калькуляция", "Калькуляция", "Pricing calculator", "Hesaplama", "Kalkulyatsiya"),
            T("Цена по наценке, себестоимость партии, проверка цен", "Үстөк боюнча баа, партиянын өздүк наркы, бааларды текшерүү",
                "Price by markup, batch cost, price check", "Kâr oranıyla fiyat, parti maliyeti, fiyat denetimi", "Ustama bo'yicha narx, partiya tannarxi, narxlarni tekshirish"),
            true, PosPermissions.ViewAnalytics, () => new CalculatorWindow()),
        new Item("timesheet", T("Табель", "Табель", "Timesheet", "Çizelge", "Tabel"),
            T("Отметки сотрудников по дням и итоги по сменам", "Кызматкерлердин күндөр боюнча белгилери жана сменалардын жыйынтыгы",
                "Daily staff marks and shift totals", "Günlük personel işaretleri ve vardiya toplamları", "Xodimlarning kunlik belgilari va smena yakunlari"),
            UserPreferences.Instance.StaffTimesheetUnlocked && !SectionVisibility.IsHidden("kassa.timesheet"), PosPermissions.ViewSettings, () => new StaffTimesheetWindow()),
        // Акции: признак сервера и роль владелец/админ — как в программе владельца (PromotionsWindow.CanOffer).
        new Item("promotions", T("Акции", "Акциялар", "Promotions", "Kampanyalar", "Aksiyalar"),
            T("Скидки, которые касса считает сама", "Касса өзү эсептеген арзандатуулар", "Discounts the till calculates itself",
                "Kasanın kendisi hesapladığı indirimler", "Kassa o'zi hisoblaydigan chegirmalar"),
            PromotionsWindow.CanOffer(), null, () => new PromotionsWindow()),
        new Item("siteorders", T("Заказы с сайта", "Сайттан заказдар", "Website orders", "Web sitesi siparişleri", "Saytdan buyurtmalar"),
            T("Заказы покупателей с витрины и из Telegram-бота", "Витринадан жана Telegram-боттон түшкөн заказдар",
                "Customer orders from the showcase and the Telegram bot", "Vitrinden ve Telegram botundan siparişler", "Vitrina va Telegram-botdan buyurtmalar"),
            OwnerExtras.ShowcaseConnected, PosPermissions.ViewOrders, () => new SiteOrdersWindow()),
        new Item("sitesettings", T("Настройки витрины", "Витринанын жөндөөлөрү", "Showcase settings", "Vitrin ayarları", "Vitrina sozlamalari"),
            T("Адрес витрины и номер WhatsApp для заказов", "Витринанын дареги жана заказдар үчүн WhatsApp номери",
                "Showcase address and WhatsApp number for orders", "Vitrin adresi ve siparişler için WhatsApp numarası", "Vitrina manzili va buyurtmalar uchun WhatsApp raqami"),
            OwnerExtras.ShowcaseConnected, PosPermissions.ViewSettings, () => new SiteSettingsWindow()),
        new Item("removals", T("Удалено из чека", "Чектен алынгандар", "Removed from receipt", "Fişten çıkarılanlar", "Chekdan olib tashlanganlar"),
            T("Строки, убранные из чека до оплаты", "Төлөөгө чейин чектен алынган саптар", "Lines removed before payment",
                "Ödemeden önce çıkarılan satırlar", "To'lovdan oldin olib tashlangan qatorlar"),
            true, PosPermissions.ViewSettings, () => new CartRemovalsWindow()),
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

    private readonly Window _kassa;
    private readonly IPermissionService _permissions;
    private readonly TextBlock _status;

    public ExtraFeaturesDialog(Window kassa, IPermissionService permissions)
    {
        _kassa = kassa;
        _permissions = permissions;
        Title = MenuText;
        Width = 560;
        Height = 600; // помещается на 1024×768 и 1366×768; на меньшем экране список прокручивается
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        Bind(BackgroundProperty, this.GetResourceObservable("DialogWindowBackground"));
        Bind(TransparencyLevelHintProperty, this.GetResourceObservable("DialogTransparencyHint"));

        var list = new StackPanel { Name = "ExtraList", Spacing = 8 };
        foreach (var item in Items().Where(i => i.Visible))
            list.Children.Add(Row(item));

        _status = new TextBlock { Name = "ExtraStatus", FontSize = 13, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        _status.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("BrushWarning"));

        var close = new Button { Name = "ExtraClose", Content = T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"), IsCancel = true };
        close.Classes.Add("modal-cancel");
        close.Click += (_, _) => Close();

        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        var scroll = new ScrollViewer { Content = list, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 1);
        body.Children.Add(_status);
        body.Children.Add(scroll);

        Content = new ModalShell
        {
            Margin = new Thickness(16), Title = MenuText,
            Footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { close } },
            Content = body,
        };
        Opened += (_, _) => this.FitToKassaScreen();
    }

    private Button Row(Item item)
    {
        var title = new TextBlock { Text = item.Title, FontSize = 16, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var note = new TextBlock { Text = item.Note, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        note.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("BrushTextSoft"));
        var button = new Button
        {
            Name = "Extra_" + item.Key, MinHeight = 60, Padding = new Thickness(14, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = new StackPanel { Spacing = 2, Children = { title, note } },
        };
        button.Classes.Add("sec-outline");
        Avalonia.Automation.AutomationProperties.SetName(button, item.Title);
        button.Click += (_, _) => Open(item);
        return button;
    }

    private void Open(Item item)
    {
        // роль и право проверяются ещё раз в момент открытия: доступы могли измениться, пока окно открыто
        if (!OwnerExtras.MenuAvailable)
        {
            Close();
            return;
        }
        if (item.Permission is { } permission && !_permissions.HasPermission(permission))
        {
            PosLogger.Log($"Permission denied: {permission}", "WARNING");
            _status.Text = PermissionService.DeniedMessage(_permissions, permission);
            _status.IsVisible = true;
            return;
        }
        // 2026-12-07: новые права сотрудника (табель, сайт) — явный запрет показываем тут же.
        var funcRight = item.Key == "timesheet" ? NurMarketKassa.Services.FuncRights.ViewTimesheet : item.Key == "sitesettings" ? NurMarketKassa.Services.FuncRights.ManageSite : null;
        if (funcRight is not null && NurMarketKassa.Services.FuncRights.IsDenied(funcRight))
        {
            _status.Text = NurMarketKassa.Services.FuncRights.DeniedMessage(funcRight);
            _status.IsVisible = true;
            return;
        }
        Close();
        try
        {
            if (item.Launch is { } launch)
            {
                launch(_kassa);
                return;
            }
            if (item.Key == "removals")
            {
                _ = PosDialogHost.ShowAsync(item.Create!(), _kassa);
                return;
            }
            var key = "extra:" + item.Key;
            if (WindowSingleton.TryActivate(key))
                return;
            var window = item.Create!();
            window.Opened += (_, _) => window.FitToKassaScreen(); // окна программы владельца крупнее экрана кассы 1024×768
            window.Show(_kassa);
            WindowSingleton.Register(key, window);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Доп. функции: «{item.Key}» не открылось: {ex}", "WARNING");
            _ = PosAlertDialog.ShowAsync(_kassa, MenuText,
                T("Не удалось открыть: ", "Ачуу мүмкүн болгон жок: ", "Could not open: ", "Açılamadı: ", "Ochib bo'lmadi: ") + ServerOutageMonitor.UserText(ex),
                PosAlertKind.Warning);
        }
    }
}
