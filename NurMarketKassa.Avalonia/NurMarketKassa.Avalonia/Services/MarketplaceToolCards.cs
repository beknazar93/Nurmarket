using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.MainKassir;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-11 (решение владельца: пункт «Доп. функции» убран, каждая функция из него — отдельная плитка Маркетплейса со своим значком и описанием «что делает» на 5 языках):
// итог дня, загрузка товаров / клиентов / накладной из файла, калькуляция, «Удалено из чека», заказы с сайта, настройки витрины. «Акции», «Скидочные купоны» и «Табель» уже были плитками
// (MarketplaceFeatureCards, «timesheet»). Окна и права — те же, что были в окне «Доп. функции» (ExtraFeaturesDialog.TryOpen).
// Плитка здесь собирается как на «Стандарте» (входит в тариф, «Открыть»); что она пишет и открывает на «Старте», «Мини» и «Своё», решает MarketplaceStartPlan по правилам PaidTools.
// Модуль сервера для каждой плитки — PaidTools.CardModule (Умару: уточнить, какой модуль должен открывать каждую функцию и какая у него цена).
public static class MarketplaceToolCards
{
    public const string DaySummary = "day_summary", ImportGoods = "import_goods", ImportClients = "import_clients", ImportInvoice = "import_invoice",
        PriceCalc = "price_calc", CartRemovals = "cart_removals", SiteOrders = "site_orders", SiteSettings = "site_settings";

    /// <summary>Все коды плиток бывших «Доп. функций» (без «Акций», «Купонов» и «Табеля», у которых плитки были раньше).</summary>
    public static readonly string[] Ids = [DaySummary, ImportGoods, ImportClients, ImportInvoice, PriceCalc, CartRemovals, SiteOrders, SiteSettings];

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private sealed record Def(string Id, string ExtraKey, MarketplaceGroup Group, Func<string> Title, Func<string> Requirement, string[] Related);

    private static readonly Def[] Defs =
    [
        new(DaySummary, "daysummary", MarketplaceGroup.Owner, () => T("Итог дня", "Күндүн жыйынтыгы", "Day summary", "Gün özeti", "Kun yakuni"),
            () => T("Право «Аналитика»; роль владельца или администратора", "«Аналитика» укугу; ээси же администратор ролу", "The “Analytics” right; the owner or administrator role", "«Analiz» yetkisi; sahip veya yönetici rolü", "«Analitika» huquqi; egasi yoki administrator roli"), ["shiftstats"]),
        new(ImportGoods, "transfer", MarketplaceGroup.Warehouse, () => T("Загрузка товаров из файла", "Товарларды файлдан жүктөө", "Load products from a file", "Ürünleri dosyadan yükle", "Mahsulotlarni fayldan yuklash"),
            () => T("Файл Excel или CSV; право «Склад: редактирование»", "Excel же CSV файлы; «Кампа: оңдоо» укугу", "An Excel or CSV file; the “Warehouse: edit” right", "Excel veya CSV dosyası; «Depo: düzenleme» yetkisi", "Excel yoki CSV fayli; «Ombor: tahrirlash» huquqi"), [ImportClients, ImportInvoice]),
        new(ImportClients, "clients", MarketplaceGroup.Sales, () => T("Клиенты из файла", "Кардарлар файлдан", "Customers from a file", "Dosyadan müşteriler", "Mijozlar fayldan"),
            () => T("Файл Excel или CSV; право «Склад: редактирование»", "Excel же CSV файлы; «Кампа: оңдоо» укугу", "An Excel or CSV file; the “Warehouse: edit” right", "Excel veya CSV dosyası; «Depo: düzenleme» yetkisi", "Excel yoki CSV fayli; «Ombor: tahrirlash» huquqi"), [ImportGoods]),
        new(ImportInvoice, "invoice", MarketplaceGroup.Warehouse, () => T("Накладная из файла", "Накладной файлдан", "Invoice from a file", "Dosyadan fatura", "Yuk xati fayldan"),
            () => T("Файл накладной (Excel или CSV); право «Склад: просмотр»", "Накладной файлы (Excel же CSV); «Кампа: көрүү» укугу", "An invoice file (Excel or CSV); the “Warehouse: view” right", "Fatura dosyası (Excel veya CSV); «Depo: görüntüleme» yetkisi", "Yuk xati fayli (Excel yoki CSV); «Ombor: ko'rish» huquqi"), [ImportGoods]),
        new(PriceCalc, "calculator", MarketplaceGroup.Warehouse, () => T("Калькуляция", "Калькуляция", "Pricing calculator", "Hesaplama", "Kalkulyatsiya"),
            () => T("Право «Аналитика»", "«Аналитика» укугу", "The “Analytics” right", "«Analiz» yetkisi", "«Analitika» huquqi"), [DaySummary]),
        new(CartRemovals, "removals", MarketplaceGroup.Owner, () => T("Удалено из чека", "Чектен алынгандар", "Removed from receipt", "Fişten çıkarılanlar", "Chekdan olib tashlanganlar"),
            () => T("Право «Настройки»; журнал на этой кассе пишется всегда", "«Жөндөөлөр» укугу; журнал ушул кассада дайыма жазылат", "The “Settings” right; the log is always kept on this till", "«Ayarlar» yetkisi; günlük bu kasada her zaman tutulur", "«Sozlamalar» huquqi; jurnal shu kassada doim yoziladi"), [DaySummary]),
        new(SiteOrders, "siteorders", MarketplaceGroup.Sales, () => T("Заказы с сайта", "Сайттан заказдар", "Website orders", "Web sitesi siparişleri", "Saytdan buyurtmalar"),
            () => T("Подключённая онлайн-витрина; право «Заказы»", "Туташкан онлайн-витрина; «Заказдар» укугу", "A connected online storefront; the “Orders” right", "Bağlı çevrimiçi vitrin; «Siparişler» yetkisi", "Ulangan onlayn-vitrina; «Buyurtmalar» huquqi"), [SiteSettings, "telegram"]),
        new(SiteSettings, "sitesettings", MarketplaceGroup.Sales, () => T("Настройки витрины", "Витринанын жөндөөлөрү", "Showcase settings", "Vitrin ayarları", "Vitrina sozlamalari"),
            () => T("Подключённая онлайн-витрина; права «Настройки» и «Управление сайтом»", "Туташкан онлайн-витрина; «Жөндөөлөр» жана «Сайтты башкаруу» укуктары", "A connected online storefront; the “Settings” and “Manage site” rights", "Bağlı çevrimiçi vitrin; «Ayarlar» ve «Siteyi yönetme» yetkileri", "Ulangan onlayn-vitrina; «Sozlamalar» va «Saytni boshqarish» huquqlari"), [SiteOrders]),
    ];

    private static readonly HashSet<string> IdSet = new(Ids, StringComparer.OrdinalIgnoreCase);

    /// <summary>Код — одна из таких плиток.</summary>
    public static bool IsTool(string id) => IdSet.Contains(id);

    /// <summary>Группа витрины (для MarketplaceContent.GroupOf); null — не наша плитка.</summary>
    public static MarketplaceGroup? GroupOf(string itemId)
    {
        var id = itemId.StartsWith("module:", StringComparison.Ordinal) ? itemId["module:".Length..] : itemId;
        return Defs.FirstOrDefault(d => d.Id == id)?.Group;
    }

    /// <summary>Ключ прежнего пункта окна «Доп. функции» для плитки (для проверки, что ни одна функция не потерялась).</summary>
    public static string ExtraKeyOf(string id) => Defs.First(d => d.Id == id).ExtraKey;

    /// <summary>Плитки бывших «Доп. функций»: как на «Стандарте» — входит в тариф, «Открыть». Для «Старта» их перерабатывает MarketplaceStartPlan.</summary>
    internal static void Append(IList<MarketplaceItem> items, Action<string> run, string version)
    {
        var byPlan = TariffGate.AllIncludedInPlan;
        var snap = CompanyModules.Snapshot;
        foreach (var def in Defs)
        {
            if (snap?.Knows(def.Id) == true)
                continue; // сервер завёл такой код модуля — карточку соберёт общий MarketplaceModules.Append
            var id = def.Id;
            var text = MarketplaceModuleContent.TextOf(id);
            var line = MarketplaceModuleContent.LineOf(id) ?? "";
            var title = def.Title();
            var terms = byPlan
                ? MarketplaceModules.PlanTerms()
                : T("Входит в программу без доплаты.", "Программага кошумча төлөмсүз кирет.", "Included in the program at no extra charge.", "Programa ek ücretsiz dahildir.", "Dasturga qo'shimcha to'lovsiz kiradi.");
            items.Add(new MarketplaceItem
            {
                Id = "module:" + id,
                IsModule = true,
                Kind = MarketplaceKind.Feature,
                Title = title,
                IconKey = MarketplaceModuleContent.IconKeyOf(id),
                IconGlyph = "➕",
                IconColor = MarketplaceModuleContent.ColorOf(id),
                Tagline = text?.Short ?? line,
                Line = line,
                HowTo = text?.Steps ?? [],
                Audience = text?.Audience ?? [],
                ShortDescription = text?.Short ?? line,
                LongDescription = text?.What ?? line,
                Status = MarketplaceStatus.Installed,
                StatusText = byPlan ? TariffGate.IncludedInPlanText : T("Входит в программу", "Программага кирет", "Included in the program", "Programa dahil", "Dasturga kiradi"),
                Version = version,
                Tags = [T("Возможность", "Мүмкүнчүлүк", "Feature", "Özellik", "Imkon")],
                Features = [],
                Requirements = [def.Requirement()],
                Note = terms,
                PriceTerms = terms,
                Primary = new MarketplaceAction(T("Открыть", "Ачуу", "Open", "Aç", "Ochish"), () => run("open:" + id)),
                Secondary = [],
                RelatedIds = def.Related.Select(r => r == "telegram" ? r : "module:" + r).ToList(),
            });
        }
    }

    /// <summary>«Открыть» на плитке. Окна и права те же, что в окне «Доп. функции» (ExtraFeaturesDialog.TryOpen); перенос данных в кассе на «Стандарте» — только в программе владельца.</summary>
    internal static void Open(string id, Window? owner)
    {
        var def = Defs.FirstOrDefault(d => d.Id == id);
        if (def is null)
            return;
        var title = def.Title();
        // 2026-12-11: общий замок платных инструментов (PaidToolGate) — для витрины и переноса данных; остальным плиткам хватает правила PaidTools.CardOpen
        var tool = id is SiteOrders or SiteSettings ? PaidTool.MenuShowcase : id is ImportGoods or ImportClients or ImportInvoice ? PaidTool.DataTransfer : (PaidTool?)null;
        if (tool is { } t ? !PaidToolGate.Ensure(t, owner) : !PaidTools.CardOpen(id))
        {
            if (tool is not null)
                return; // окно «подключите» уже показано

            PosAlertDialog.Show(owner, title, MarketplaceStartPlan.PaidLabel(PaidTools.CardPrice(id)), PosAlertKind.Info);
            return;
        }
        if (id is ImportGoods or ImportClients or ImportInvoice && !ImportAccess.Allowed)
        {
            PosAlertDialog.Show(owner, title, ImportAccess.KassaNote, PosAlertKind.Info);
            return;
        }
        var kassa = KassaWindowOf(owner);
        if (id == ImportInvoice && kassa is not MainWindow)
        {
            PosAlertDialog.Show(owner, title, T("Откройте «Склад → Приёмка» и нажмите «Накладная из файла».", "«Кампа → Кабыл алуу» бөлүмүн ачып, «Накладной файлдан» баскычын басыңыз.",
                "Open “Warehouse → Receiving” and press “Invoice from a file”.", "«Depo → Mal kabul»ü açıp «Dosyadan fatura»ya basın.", "«Ombor → Qabul»ni ochib, «Yuk xati fayldan»ni bosing."), PosAlertKind.Info);
            return;
        }
        if (kassa is null)
            return;
        var error = ExtraFeaturesDialog.TryOpen(kassa, App.GetRequiredService<IPermissionService>(), def.ExtraKey);
        if (error is not null)
            PosAlertDialog.Show(owner, title, error, PosAlertKind.Warning);
    }

    /// <summary>Окно кассы (или программы владельца), поверх которого открываются окна функций: цепочка владельцев окна Маркетплейса до главного окна.</summary>
    private static Window? KassaWindowOf(Window? owner)
    {
        for (var w = owner; w is not null; w = w.Owner as Window)
            if (w is MainWindow)
                return w;
        return owner;
    }
}
