using NurMarketKassa.Core.Application;
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-10-23, по просьбе владельца («как в Play Market… в будущем туда будут выходить функции, темы и т.д.»): единый каталог
// Маркетплейса. Все элементы — функции, темы, виды кассы — описаны одной моделью MarketplaceItem; витрина и страница
// «подробно» (MarketplaceStoreView) рисуют только её. Откуда берутся элементы, решает IMarketplaceCatalogSource: сейчас —
// LocalMarketplaceCatalogSource (всё зашито в код, сети нет), позже можно подключить источник с сервера, не трогая
// витрину. Как добавить элемент: см. LocalMarketplaceCatalogSource.GetItems — один новый вызов в нужном разделе списка.

/// <summary>Вид элемента каталога. Список расширяемый: новый вид = новое значение + чип в витрине.</summary>
public enum MarketplaceKind { Feature, Theme, Layout, Service }

/// <summary>Состояние для плитки и страницы: Available — можно взять бесплатно/уже разблокировано, но не включено;
/// Installed — включено/установлено/выбрано; Paid — нужна активация за деньги; ComingSoon — ещё нет.</summary>
public enum MarketplaceStatus { Available, Installed, Paid, ComingSoon }

public enum MarketplacePricePeriod { OneTime, PerMonth }

/// <summary>Цена. Amount == null — платно, но сумма в коде не задана («Платно»). MonthlyFee — абонплата сверх разовой суммы.</summary>
public sealed record MarketplacePrice(decimal? Amount, MarketplacePricePeriod Period = MarketplacePricePeriod.OneTime,
    decimal? MonthlyFee = null, string Currency = "сом")
{
    // 2026-12-10: валюта — из ответа сервера (public/modules.currency; «сом» по умолчанию и для KGS); чужой код (USD…) выводим как есть.
    private string CurrencyWord => Currency == "сом" ? TariffGate.CurrencyWord
        : Currency.Equals("KGS", StringComparison.OrdinalIgnoreCase) ? Tr.T("сом", "сом", "som", "som", "so'm") : Currency;

    /// <summary>2026-12-10 (решение владельца: «касса показывает только серверные цены»): цена пакета/дополнения из каталога сервера (public/tariffs → packs[]).
    /// Сервер цену не прислал — «Платно» без суммы (число не выдумываем; ненулевой объект нужен карточке для статуса «Куплено»).</summary>
    public static MarketplacePrice ForPack(string slug) => TariffGate.ServerPackPrice(slug) switch
    {
        { Once: > 0 } p => new MarketplacePrice(p.Once, MarketplacePricePeriod.OneTime, p.Monthly > 0 ? p.Monthly : null),
        { } p => new MarketplacePrice(p.Monthly, MarketplacePricePeriod.PerMonth),
        _ => new MarketplacePrice((decimal?)null), // (decimal?) — иначе внутри record выбирается копирующий конструктор и падает NullReferenceException
    };

    public string Label
    {
        get
        {
            if (Amount is null)
                return Tr.T("Платно", "Акылуу", "Paid", "Ücretli", "Pullik");
            var perMonth = Period == MarketplacePricePeriod.PerMonth
                ? Tr.T("/мес", "/ай", "/mo", "/ay", "/oy") : "";
            var text = $"{Amount:0.##} {CurrencyWord}{perMonth}";
            if (MonthlyFee is { } fee)
                text += $" + {fee:0.##} {CurrencyWord}" + Tr.T("/мес", "/ай", "/mo", "/ay", "/oy");
            return text;
        }
    }
}

/// <summary>Действие на странице: подпись и делегат (внутри — существующая логика активации/открытия/применения).</summary>
/// <remarks>2026-12-13 (аудит 13.12, С-8): OwnerOnly — подключает/включает/выключает только владелец или администратор; кассиру кнопка не показывается (MarketplaceStartPlan.ForCashier).</remarks>
public sealed record MarketplaceAction(string Label, Action Run, bool IsEnabled = true, bool OwnerOnly = false);

/// <summary>Один элемент каталога. Все тексты уже на языке программы (Tr.T) — каталог собирается заново при смене языка/состояния.</summary>
public sealed class MarketplaceItem
{
    public required string Id { get; init; }
    public MarketplaceKind Kind { get; init; } = MarketplaceKind.Feature;
    public required string Title { get; set; } // 2026-12-23: set — название из пакета модуля (MarketplaceModulePackages.Apply)
    public string ShortDescription { get; set; } = ""; // 2026-12-23: set — строка из пакета модуля
    public string LongDescription { get; set; } = ""; // 2026-11-26: set — подробное «Что делает» пакетов дописывает MarketplaceDemos.Apply
    /// <summary>Эмодзи на значке и цвет подложки (hex). Для тем и видов кассы вместо глифа — IconVisual.</summary>
    public string IconGlyph { get; init; } = "";
    public string IconColor { get; set; } = "#FFB208"; // 2026-12-23: set — цвет из пакета модуля
    /// <summary>null = бесплатно.</summary>
    public MarketplacePrice? Price { get; set; } // 2026-12-11: set — на «Старте» MarketplaceStartPlan меняет цену и подпись после сборки
    public MarketplaceStatus Status { get; set; } = MarketplaceStatus.Available;
    /// <summary>Подпись состояния на плитке и странице («Включено», «Выбрана», «Входит в тариф»…); пусто — показать цену.</summary>
    public string StatusText { get; set; } = "";
    public string Version { get; init; } = "";
    /// <summary>2026-12-11: Version — не версия функции, а минимальная версия кассы (min_app_version модуля сервера; пусто — не задана): шапка пишет «Модуль NurCRM · касса от X».</summary>
    public bool VersionIsMinimum { get; init; }
    public string Vendor { get; init; } = "NUR CRM";
    public IReadOnlyList<string> Tags { get; init; } = [];
    /// <summary>Пути ресурсов-скриншотов (avares://…); пусто — блока нет.</summary>
    public IReadOnlyList<string> Screenshots { get; init; } = [];
    /// <summary>Список «Что внутри / возможности».</summary>
    public IReadOnlyList<string> Features { get; set; } = []; // 2026-12-01: set — MarketplaceExtras дополняет после сборки
    public IReadOnlyList<string> Requirements { get; set; } = [];
    public string WhatsNew { get; init; } = "";
    /// <summary>Пояснение на странице (отдельным блоком под описанием).</summary>
    public string Note { get; set; } = "";
    public bool IsFeatured { get; init; }
    // 2026-12-18: set — витрина оставляет метку «НОВОЕ» только у самых свежих (LimitNewBadges), остальным сбрасывает.
    public bool IsNew { get; set; }
    /// <summary>Главное действие (Установить/Активировать/Открыть/Применить). null — кнопки нет.</summary>
    public MarketplaceAction? Primary { get; set; }
    public IReadOnlyList<MarketplaceAction> Secondary { get; set; } = [];
    public IReadOnlyList<string> RelatedIds { get; set; } = [];
    /// <summary>Рисует значок вместо глифа (размер стороны квадрата).</summary>
    public Func<double, Control>? IconVisual { get; init; }
    /// <summary>Крупный предпросмотр на странице (темы, виды кассы).</summary>
    public Func<Control>? HeroVisual { get; init; }
    /// <summary>Id готового блока управления внутри страницы (его даёт MarketplaceStoreView.InlineControlProvider).</summary>
    public string? InlineControlId { get; init; }

    // 2026-10-23, ТЗ «Маркетплейс — редизайн и медиа» (П-0): поля для новой витрины и страницы «подробно». Заполняет MarketplaceContent.Enrich
    // (пакет П-1); set, а не init — чтобы отдельный файл контента дописывал их после сборки элемента.
    public MarketplaceGroup Group { get; set; }
    /// <summary>Ключ векторного значка (MarketplaceIcons); пусто — прежний IconGlyph.</summary>
    public string IconKey { get; set; } = "";
    /// <summary>Одна строка пользы для героя и обложки.</summary>
    public string Tagline { get; set; } = "";
    /// <summary>2026-11-26 (замечание владельца: «описание новым функциям что он делает»): одна строка «что делает» без названия — для плитки и строк списков; у модулей — MarketplaceModuleContent.LineOf.</summary>
    public string Line { get; set; } = "";
    /// <summary>Что показать под названием плитки: своя строка, иначе Tagline, иначе ShortDescription (у темы или вида кассы — их короткое описание).</summary>
    public string BlurbText => !string.IsNullOrWhiteSpace(Line) ? Line : !string.IsNullOrWhiteSpace(Tagline) ? Tagline : ShortDescription;
    /// <summary>До 3 коротких чипов в шапке.</summary>
    public IReadOnlyList<string> KeyFacts { get; set; } = [];
    public IReadOnlyList<MarketplaceSlide> Slides { get; set; } = [];
    public MarketplaceDemo? Demo { get; set; }
    /// <summary>2026-12-01 (1.18.0, «максимально лучшее описание»): кадры «Как это работает» — настоящие окна (WebP step-N[.ky|.uz].webp, 1280×720) с подписями текстом на 5 языках; играет MarketplaceStepPlayer. Заполняет MarketplaceExtras.</summary>
    public IReadOnlyList<MarketplaceSlide> Steps { get; set; } = [];
    /// <summary>2026-11-26: демонстрация работы, нарисованная кодом (3–5 шагов; MarketplaceDemos.*); пусто — демонстрации нет. Показывается вместо баннера-обложки.</summary>
    public IReadOnlyList<MockStep> MockDemo { get; set; } = [];
    public IReadOnlyList<MarketplaceBenefit> Benefits { get; set; } = [];
    /// <summary>Шаги «Как включить».</summary>
    public IReadOnlyList<string> HowTo { get; set; } = [];
    /// <summary>«Для кого».</summary>
    public IReadOnlyList<string> Audience { get; set; } = [];
    /// <summary>Условия цены: «Разовая активация ключом», «Входит в тариф „Стандарт“» и т.п.</summary>
    public string PriceTerms { get; set; } = "";
    /// <summary>Папка медиа в Assets/marketplace (theme:nurmarket → theme_nurmarket).</summary>
    public string MediaFolder => Id.Replace(':', '_');

    /// <summary>2026-10-31 (ТЗ Умара «функции маркетплейса — с сервера»): функция включена на сервере, ключа на этой кассе нет — значок «Подключено».</summary>
    public bool ConnectedByServer { get; set; }
    /// <summary>2026-11-21: модуль компании на сервере (включается и выключается здесь; цена — сом/мес с сервера): страница пишет цену и «Входит в вашу сферу» / «Включено», а не «Куплено».</summary>
    public bool IsModule { get; set; }
    /// <summary>2026-10-31: пояснение под кнопками действий («Оплата пока через поддержку…»).</summary>
    public string ActionHint { get; set; } = "";

    /// <summary>2026-12-18: цена ещё не известна («Цена уточняется» — сервер не прислал) — такая плитка не «Бесплатная» и не «Платная» в фильтре «Функции».</summary>
    public bool PriceUnknown { get; set; }

    public bool IsComingSoon => Status == MarketplaceStatus.ComingSoon;

    public string KindLabel => Kind switch
    {
        // 2026-10-27: темы сайта (sitetheme:*) — свой вид «Тема сайта», чтобы не путать с темой кассы.
        MarketplaceKind.Theme => Id.StartsWith("sitetheme:", StringComparison.Ordinal)
            ? Tr.T("Тема сайта", "Сайт темасы", "Website theme", "Site teması", "Sayt mavzusi")
            : Tr.T("Тема", "Тема", "Theme", "Tema", "Mavzu"),
        MarketplaceKind.Layout => Tr.T("Вид кассы", "Касса көрүнүшү", "Till layout", "Kasa görünümü", "Kassa ko'rinishi"),
        MarketplaceKind.Service => Tr.T("Услуга", "Кызмат", "Service", "Hizmet", "Xizmat"),
        _ => Tr.T("Функция", "Функция", "Feature", "Özellik", "Funksiya"),
    };

    /// <summary>Строка под плитку: состояние, а если его нет — цена/«Бесплатно»/«Скоро».</summary>
    public string TileStatusLine
    {
        get
        {
            if (IsComingSoon)
                return Tr.T("Скоро", "Жакында", "Coming soon", "Yakında", "Tez orada");
            if (!string.IsNullOrEmpty(StatusText))
                return Status == MarketplaceStatus.Installed ? "✓ " + StatusText : StatusText;
            return Price is null ? Tr.T("Бесплатно", "Акысыз", "Free", "Ücretsiz", "Bepul") : Price.Label;
        }
    }

    /// <summary>Поиск без регистра по названию, описаниям, меткам и поставщику.</summary>
    public bool Matches(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;
        // 2026-10-29: единый поиск (слова в любом порядке, ё=е, раскладка/транслит) — SearchMatch.
        return SearchMatch.Matches(query, Title, ShortDescription, LongDescription, Vendor, KindLabel, string.Join(" ", Tags), string.Join(" ", Features));
    }
}

/// <summary>Откуда витрина берёт элементы. Сейчас — локальный список; позже — загрузка с сервера (реализация этого интерфейса).</summary>
public interface IMarketplaceCatalogSource
{
    IReadOnlyList<MarketplaceItem> GetItems();
}

/// <summary>Локальный каталог: функции, темы и виды кассы, которые уже есть в программе. Сетевых запросов нет.
/// Команды действий уходят в <c>run</c> (реализует MarketplaceView): "unlock:ID" — ввод ключа и существующая активация,
/// "open:ID" — открыть экран функции, "theme:ID", "layout:ID", "themeeditor", "customerdisplay".</summary>
public sealed class LocalMarketplaceCatalogSource : IMarketplaceCatalogSource
{
    private readonly Action<string> _run;

    public LocalMarketplaceCatalogSource(Action<string> run) => _run = run;

    private static string T(string ru, string ky, string en, string tr, string uz) => NurMarketKassa.AvaloniaHost.Views.Dialogs.ScaleUi.OwnerPath(Tr.T(ru, ky, en, tr, uz)); // 2026-11-11: в программе владельца «Настройки → Весы» = «Товары → Весы»

    private static readonly string AppVersion = typeof(MarketplaceItem).Assembly.GetName().Version is { } v
        ? $"{v.Major}.{v.Minor}.{v.Build}" : "";

    // Метки (используются в поиске и на странице)
    private static string TagWarehouse => T("Склад", "Кампа", "Warehouse", "Depo", "Ombor");
    private static string TagPrint => T("Печать", "Басып чыгаруу", "Printing", "Yazdırma", "Chop etish");
    private static string TagAnalytics => T("Аналитика", "Аналитика", "Analytics", "Analiz", "Analitika");
    private static string TagStaff => T("Сотрудники", "Кызматкерлер", "Staff", "Personel", "Xodimlar");
    private static string TagSales => T("Продажи", "Сатуулар", "Sales", "Satışlar", "Sotuvlar");
    private static string TagOwner => T("Для владельца", "Ээси үчүн", "For the owner", "Sahibi için", "Egasi uchun");
    private static string TagLook => T("Оформление", "Жасалгалоо", "Appearance", "Görünüm", "Ko'rinish");

    /// <summary>2026-12-11: карточки, вошедшие в модули: «Лояльность» → clients_loyalty, «Табель» → staff_pay, «Аналитика склада» → analytics_pro, «Ценник», «Массовые ценники», «Редактор этикеток» → labels_scales.</summary>
    internal static readonly string[] RetiredCards = ["loyalty", "timesheet", "analytics", "pricetag", "bulktag", "labeleditor"];

    // ------------------------------------------------------------------ функции
    public IReadOnlyList<MarketplaceItem> GetItems()
    {
        var items = new List<MarketplaceItem>();
        var prefs = UserPreferences.Instance;
        var start = TariffGate.PaidOnlyIfBought; // 2026-12-04: цены пакетов видят и «Мини», «Своё»

        // 2026-10-27: карточка «Голосовое управление» убрана — есть ИИ-ассистент.

        // --- Программа лояльности (цена — только серверная; после активации работает сама)
        // 2026-12-03 (решение владельца: «в Стандарте открыть всё»): на «Стандарте» входит в тариф — без ключа; сама не включается (баллы меняют сумму к оплате), включают кнопкой здесь.
        var loyaltyByPlan = TariffGate.AllIncludedInPlan;
        var loyaltyOff = loyaltyByPlan && !prefs.LoyaltyEnabled;
        items.Add(Gated("loyalty", "🎁", "#DB2777",
            T("Программа лояльности", "Лоялдуулук программасы", "Loyalty program", "Sadakat programı", "Sodiqlik dasturi"),
            T("Бонусные баллы за покупки", "Сатып алуулар үчүн бонус упайлар", "Bonus points for purchases", "Alışveriş için bonus puanlar", "Xaridlar uchun bonus ballar"),
            T("Бонусные баллы клиентам за покупки — начисление и списание при следующей оплате.",
              "Клиенттерге сатып алуулары үчүн бонус упайлар: топтолот жана кийинки төлөмдө чегерилет.",
              "Bonus points for customer purchases — earned at payment and redeemed on the next one.",
              "Alışveriş yapan müşterilere bonus puan: puanlar ödemede kazanılır ve sonraki alışverişte harcanır.",
              "Xaridlar uchun mijozlarga bonus ballar: ball yig'ish va keyingi to'lovda ularni ishlatish."),
            [T("Баллы начисляются автоматически при оплате", "Упайлар төлөмдө автоматтык түрдө эсептелет", "Points are earned automatically at payment", "Puanlar ödemede otomatik kazanılır", "Ballar to'lovda avtomatik hisoblanadi"),
             T($"Процент начисления по умолчанию — {prefs.LoyaltyEarnPercent:0.#}% от суммы покупки", $"Демейки эсептөө пайызы — сатып алуу суммасынын {prefs.LoyaltyEarnPercent:0.#}%", $"Default earn rate — {prefs.LoyaltyEarnPercent:0.#}% of the purchase amount", $"Varsayılan kazanım oranı — alışveriş tutarının %{prefs.LoyaltyEarnPercent:0.#}'i", $"Standart hisoblash foizi — xarid summasining {prefs.LoyaltyEarnPercent:0.#}%"),
             T("Списание баллов при следующей оплате", "Упайлар кийинки төлөмдө чегерилет", "Points are redeemed on the next payment", "Puanlar sonraki ödemede harcanır", "Ballar keyingi to'lovda ishlatiladi"),
             T("После активации включается сразу — отдельного тумблера нет", "Активдештирүүдөн кийин дароо күйөт — өзүнчө которгуч жок", "Turns on right after activation — there is no separate switch", "Etkinleştirmeden sonra hemen açılır — ayrı bir anahtar yoktur", "Faollashtirilgach darhol yoqiladi — alohida almashtirgich yo'q")],
            [T("Нужны клиенты в базе кассы", "Кассанын базасында кардарлар болушу керек", "Customers in the till database", "Kasa veritabanında müşteriler gerekir", "Kassa bazasida mijozlar bo'lishi kerak")],
            prefs.LoyaltyEnabled || loyaltyByPlan, loyaltyByPlan ? null : MarketplacePrice.ForPack("loyalty"), openLabel: loyaltyOff ? MarketplaceModules.EnableLabel : null,
            hint: loyaltyOff ? "" : T("Работает автоматически на кассе — отдельно ничего открывать не нужно.", "Кассада автоматтык түрдө иштейт — өзүнчө эч нерсе ачуунун кереги жок.", "Works automatically at the till — nothing to open separately.", "Kasada otomatik çalışır — ayrıca bir şey açmanıza gerek yok.", "Kassada avtomatik ishlaydi — alohida hech narsani ochish shart emas."),
            tags: [TagSales, T("Клиенты", "Кардарлар", "Customers", "Müşteriler", "Mijozlar")],
            statusText: loyaltyByPlan ? TariffGate.IncludedInPlanText : T("Включено", "Күйгүзүлгөн", "Enabled", "Etkin", "Yoqilgan"), installedStatus: !loyaltyOff,
            primaryCommand: loyaltyOff ? "plan-on:loyalty" : null,
            secondary: loyaltyByPlan && prefs.LoyaltyOnByPlan && !prefs.IsKeyUnlocked("loyalty") && !ServerAddons.IsGranted("loyalty")
                ? [new MarketplaceAction(T("Выключить", "Өчүрүү", "Turn off", "Kapat", "O'chirish"), () => _run("plan-off:loyalty"))]
                : null,
            whatsNew: T("В Маркетплейсе с 05.09.2026", "Маркетплейсте 05.09.2026 тартып", "In the Marketplace since 05.09.2026", "Marketplace'te 05.09.2026'dan beri", "Marketpleysda 05.09.2026 dan beri"),
            featured: true, related: ["timesheet"]));

        // --- Учёт сотрудников (цена — только серверная; открывает табель)
        items.Add(Gated("timesheet", "🧑‍💼", "#0D9488",
            T("Учёт сотрудников", "Кызматкерлерди эсепке алуу", "Staff timesheet", "Personel takibi", "Xodimlar hisobi"),
            T("Табель по кассирам: смены, часы, выручка", "Кассирлер боюнча табель: смена, саат, түшүм", "Cashier timesheet: shifts, hours, revenue", "Kasiyer çizelgesi: vardiya, saat, ciro", "Kassirlar tabeli: smenalar, soatlar, tushum"),
            // 2026-10-23, ТЗ «Маркетплейс» (П-1): точный состав таблицы (7 колонок) и источник — закрытые смены из NurCRM.
            T("Табель по кассирам за выбранный период: смены, дни, часы, средняя смена, выручка и даты первой и последней смены — по закрытым сменам из NurCRM.",
              "Тандалган мезгил үчүн кассирлер боюнча табель: сменалар, күндөр, сааттар, орточо смена, түшүм жана биринчи, акыркы сменанын күнү — NurCRM'деги жабылган сменалар боюнча.",
              "A cashier timesheet for any period: shifts, days, hours, average shift, revenue and first/last shift dates — from closed shifts in NurCRM.",
              "Seçilen dönem için kasiyer çizelgesi: vardiyalar, günler, saatler, ortalama vardiya, ciro, ilk ve son vardiya tarihi — NurCRM'deki kapanmış vardiyalardan.",
              "Tanlangan davr uchun kassirlar tabeli: smenalar, kunlar, soatlar, o'rtacha smena, tushum hamda birinchi va oxirgi smena sanalari — NurCRM yopilgan smenalari asosida."),
            [T("Количество смен и отработанных часов по каждому кассиру", "Ар бир кассир боюнча смена жана иштелген саат саны", "Number of shifts and hours worked per cashier", "Her kasiyer için vardiya ve çalışılan saat sayısı", "Har bir kassir bo'yicha smenalar va ishlangan soatlar soni"),
             T("Выручка за выбранный период", "Тандалган мезгил үчүн түшүм", "Revenue for the selected period", "Seçilen dönem için ciro", "Tanlangan davr uchun tushum"),
             T("Данные берутся из смен — вводить ничего не нужно", "Маалымат сменалардан алынат — эч нерсе киргизүүнүн кереги жок", "Data comes from shifts — no manual entry", "Veriler vardiyalardan alınır — elle giriş gerekmez", "Ma'lumot smenalardan olinadi — hech narsa kiritish shart emas")],
            // 2026-10-23: данные идут с сервера NurCRM, без связи таблица пуста (StaffTimesheetWindow) — «нужен интернет».
            [T("Интернет: смены берутся из NurCRM", "Интернет: сменалар NurCRM'ден алынат", "Internet: shifts are taken from NurCRM", "İnternet: vardiyalar NurCRM'den alınır", "Internet: smenalar NurCRM'dan olinadi")],
            prefs.StaffTimesheetUnlocked, MarketplacePrice.ForPack("timesheet"),
            openLabel: T("Открыть табель", "Табелди ачуу", "Open timesheet", "Çizelgeyi aç", "Tabelni ochish"),
            tags: [TagStaff, TagAnalytics], related: ["analytics", "shiftstats"]));

        // --- 2026-11-13 (решение владельца: «Ремонт и trade-in — как доп. услуги в маркетплейсе, чтобы желающие могли подключить»): «Ремонт и сервис» и
        // «Trade-in / скупка» — подключаемые функции любой сферы (не часть «Электроники»). Данные хранятся на кассе локально (сервер их пока не умеет),
        // деньги — только путями кассы. Цены 1200 и 1000 сом (решение владельца 13.11); подключает поддержка или ключ; коды сервера «kassa-repair» / «kassa-trade_in».
        var repairCard = MarketplaceModules.For(ModuleIds.Repair, prefs.RepairUnlocked); // 2026-11-21: модуль сервера repair (электроника — из коробки, без ключа)
        // 2026-12-03: на «Стандарте» ремонт и trade-in входят в тариф — без ключа даже без ответа сервера о модулях: кнопка «Включить».
        var repairToggle = repairCard.ServerMode || (repairCard.InPlan && !prefs.RepairUnlocked);
        items.Add(Gated("repair", "🛠", "#EA580C",
            T("Ремонт и сервис", "Оңдоо жана тейлөө", "Repair and service", "Tamir ve servis", "Ta'mirlash va servis"),
            T("Приём в ремонт: квитанция, статусы, выдача", "Оңдоого кабыл алуу: квитанция, статустар, берүү", "Repair intake: receipt, statuses, hand-over", "Tamire kabul: makbuz, durumlar, teslim", "Ta'mirlashga qabul: kvitansiya, statuslar, topshirish"),
            T("Приём техники, обуви, часов и другого в ремонт: квитанция с номером, клиент и телефон, устройство, серийный номер или IMEI, неисправность, комплектация, предоплата, срок. Статусы «принят → в работе → готов → выдан», печать квитанции и акта выдачи, сообщение клиенту «готово» в WhatsApp. Оплата работ — обычной продажей услуги при выдаче.",
              "Техниканы, бут кийимди, саатты жана башкаларды оңдоого кабыл алуу: номери бар квитанция, кардар жана телефон, түзмөк, сериялык номер же IMEI, бузулуу, комплектация, алдын ала төлөм, мөөнөт. «Кабыл алынды → иште → даяр → берилди» статустары, квитанцияны жана берүү актысын басуу, кардарга WhatsApp'та «даяр» билдирүүсү. Иштин төлөмү — берүүдө кадимки кызмат сатуусу менен.",
              "Take electronics, shoes, watches and more in for repair: a numbered receipt, customer and phone, device, serial number or IMEI, fault, included items, prepayment, due date. Statuses “accepted → in progress → ready → handed over”, printing of the receipt and hand-over act, a “ready” message to the customer on WhatsApp. The work is paid as an ordinary service sale at hand-over.",
              "Elektronik, ayakkabı, saat vb. tamire kabul: numaralı makbuz, müşteri ve telefon, cihaz, seri numarası veya IMEI, arıza, teslim edilenler, ön ödeme, süre. «Kabul → işlemde → hazır → teslim» durumları, makbuz ve teslim tutanağı baskısı, müşteriye WhatsApp'ta «hazır» mesajı. İş ücreti teslimde sıradan hizmet satışı olarak alınır.",
              "Texnika, poyabzal, soat va boshqalarni ta'mirlashga qabul qilish: raqamli kvitansiya, mijoz va telefon, qurilma, seriya raqami yoki IMEI, nosozlik, komplektatsiya, oldindan to'lov, muddat. «Qabul → ishda → tayyor → topshirildi» statuslari, kvitansiya va topshirish dalolatnomasini chop etish, mijozga WhatsApp'da «tayyor» xabari. Ish to'lovi — topshirishda oddiy xizmat sotuvi bilan."),
            [T("Квитанция приёма с номером Р-0001 и печатью", "Р-0001 номерлүү кабыл алуу квитанциясы жана басуу", "Intake receipt with a number R-0001 and printing", "R-0001 numaralı kabul makbuzu ve baskı", "R-0001 raqamli qabul kvitansiyasi va chop etish"),
             T("Статусы: принят, в работе, готов, выдан", "Статустар: кабыл алынды, иште, даяр, берилди", "Statuses: accepted, in progress, ready, handed over", "Durumlar: kabul, işlemde, hazır, teslim", "Statuslar: qabul, ishda, tayyor, topshirildi"),
             T("Предоплата и возврат — через внесение и изъятие кассы", "Алдын ала төлөм жана кайтаруу — касса салуу жана алуу аркылуу", "Prepayment and refund go through the till cash in and out", "Ön ödeme ve iade kasa giriş ve çıkışı üzerinden", "Oldindan to'lov va qaytarish — kassa kirim va chiqimi orqali"),
             T("Журнал ремонтов — и в программе владельца", "Оңдоолор журналы — ээсинин программасында да", "The repair journal is in the owner's program too", "Tamir günlüğü sahibin programında da", "Ta'mirlar jurnali — egasining dasturida ham")],
            [T("Данные хранятся на этой кассе и не передаются между компьютерами (сервер ремонт пока не поддерживает)", "Маалымат ушул кассада сакталат жана компьютерлердин ортосунда берилбейт (сервер оңдоону азырынча колдобойт)", "Data is stored on this till and is not shared between computers (the server does not support repairs yet)", "Veriler bu kasada saklanır ve bilgisayarlar arasında paylaşılmaz (sunucu henüz tamiri desteklemiyor)", "Ma'lumotlar shu kassada saqlanadi va kompyuterlar o'rtasida uzatilmaydi (server ta'mirni hali qo'llamaydi)")],
            repairToggle || prefs.RepairUnlocked, repairCard.ServerMode || repairCard.InPlan ? repairCard.Price : repairCard.Price ?? new MarketplacePrice(null), // 2026-11-21: цена только с сервера (public/modules, сом/мес); прежние 1200 сом разово убраны
            openLabel: repairToggle && !repairCard.On ? MarketplaceModules.EnableLabelOf(repairCard) : T("Открыть ремонт", "Оңдоону ачуу", "Open repairs", "Tamirleri aç", "Ta'mirlarni ochish"),
            module: repairCard.ServerMode, primaryCommand: repairToggle && !repairCard.On ? "module-on:repair" : null,
            statusText: repairCard.ServerMode || repairCard.InPlan ? MarketplaceModules.StatusText(repairCard) : "", installedStatus: (repairCard.ServerMode || repairCard.InPlan) && repairCard.On,
            secondary: repairCard.ServerMode ? MarketplaceModules.Secondary("repair", repairCard, true, _run) : null,
            hint: T("Раздел «Ремонт и сервис» — в меню кассы и в программе владельца.", "«Оңдоо жана тейлөө» бөлүмү — касса менюсунда жана ээсинин программасында.", "The “Repair and service” section is in the till menu and in the owner's program.", "«Tamir ve servis» bölümü kasa menüsünde ve sahip programında.", "«Ta'mirlash va servis» bo'limi — kassa menyusida va egasining dasturida."),
            tags: [TagSales, T("Сервис", "Тейлөө", "Service", "Servis", "Servis")],
            isNew: true,
            related: ["trade_in"],
            note: T("Подойдёт любому магазину: электроника, телефоны, бытовая техника, часы, обувь. Пока сервер ремонт не умеет, квитанции ведутся на кассе; деньги идут только обычными путями кассы.", "Ар бир дүкөнгө ылайыктуу: электроника, телефон, тиричилик техникасы, саат, бут кийим. Сервер оңдоону азырынча колдобогондуктан, квитанциялар кассада жүргүзүлөт; акча кассанын кадимки жолдору менен гана өтөт.", "Suits any shop: electronics, phones, appliances, watches, shoes. Until the server supports repairs, receipts are kept on the till; money moves only through the till's ordinary paths.", "Her mağazaya uygun: elektronik, telefon, beyaz eşya, saat, ayakkabı. Sunucu tamiri desteklemeyene kadar makbuzlar kasada tutulur; para yalnızca kasanın olağan yollarıyla hareket eder.", "Har qanday do'konga mos: elektronika, telefonlar, maishiy texnika, soat, poyabzal. Server ta'mirni qo'llamaguncha kvitansiyalar kassada yuritiladi; pul faqat kassaning oddiy yo'llari orqali o'tadi.")));

        var tradeCard = MarketplaceModules.For(ModuleIds.TradeIn, prefs.TradeInUnlocked); // 2026-11-21: модуль сервера trade_in
        var tradeToggle = tradeCard.ServerMode || (tradeCard.InPlan && !prefs.TradeInUnlocked); // 2026-12-03: как у ремонта
        items.Add(Gated("trade_in", "🔄", "#0891B2",
            T("Trade-in / скупка", "Trade-in / сатып алуу", "Trade-in / buy-back", "Trade-in / alım", "Trade-in / sotib olish"),
            T("Приём б/у у клиента: оценка, выплата или зачёт", "Кардардан б/у кабыл алуу: баалоо, төлөө же эсептөө", "Taking used items from customers: appraisal, payout or credit", "Müşteriden ikinci el alım: değerleme, ödeme veya mahsup", "Mijozdan b/u qabul qilish: baholash, to'lov yoki hisobga olish"),
            T("Приём б/у устройства у клиента: оценка, паспорт и телефон, серийный номер или IMEI, фото по желанию, сумма выкупа. Расчёт — выплатой из кассы или зачётом в покупку (отрицательная строка в чеке). Принятое оприходуется на склад как б/у, закупка равна сумме выкупа. Печать акта приёма.",
              "Кардардан б/у түзмөктү кабыл алуу: баалоо, паспорт жана телефон, сериялык номер же IMEI, каалоо боюнча сүрөт, сатып алуу суммасы. Эсептешүү — кассадан төлөө же сатып алууга эсептөө (чектеги терс сап). Кабыл алынган б/у катары кампага кирет, сатып алуу баасы сатып алуу суммасына барабар. Кабыл алуу актысын басуу.",
              "Taking a used device from a customer: appraisal, passport and phone, serial number or IMEI, optional photos, buy-back amount. Settlement is a payout from the till or a credit to a purchase (a negative line in the receipt). The item goes into stock as used, purchase price equals the buy-back amount. Printing of the acceptance act.",
              "Müşteriden ikinci el cihaz alımı: değerleme, pasaport ve telefon, seri numarası veya IMEI, isteğe bağlı fotoğraf, alım tutarı. Ödeme kasadan verilir veya alışverişe mahsup edilir (fişte negatif satır). Alınan ürün ikinci el olarak depoya girer, alış fiyatı alım tutarına eşittir. Kabul tutanağı baskısı.",
              "Mijozdan b/u qurilma qabul qilish: baholash, pasport va telefon, seriya raqami yoki IMEI, ixtiyoriy rasm, sotib olish summasi. Hisob-kitob — kassadan to'lov yoki xaridga hisobga olish (chekdagi manfiy qator). Qabul qilingan narsa b/u sifatida omborga kiradi, xarid narxi sotib olish summasiga teng. Qabul dalolatnomasini chop etish."),
            [T("Оценка, паспорт, серийный номер / IMEI, фото", "Баа, паспорт, сериялык номер / IMEI, сүрөт", "Appraisal, passport, serial number / IMEI, photos", "Değerleme, pasaport, seri numarası / IMEI, fotoğraf", "Baho, pasport, seriya raqami / IMEI, rasm"),
             T("Выплата из кассы или зачёт в покупку", "Кассадан төлөө же сатып алууга эсептөө", "Payout from the till or credit to a purchase", "Kasadan ödeme veya alışverişe mahsup", "Kassadan to'lov yoki xaridga hisobga olish"),
             T("Оприходование на склад как б/у, закупка = сумма выкупа", "Кампага б/у катары кирүү, сатып алуу = сатып алуу суммасы", "Received into stock as used, purchase price = buy-back amount", "İkinci el olarak depoya giriş, alış = alım tutarı", "Omborga b/u sifatida kirim, xarid = sotib olish summasi"),
             T("Печать акта приёма, журнал выкупов — и в программе владельца", "Кабыл алуу актысын басуу, сатып алуулар журналы — ээсинин программасында да", "Printing of the acceptance act, buy-back journal in the owner's program too", "Kabul tutanağı baskısı, alım günlüğü sahip programında da", "Qabul dalolatnomasini chop etish, sotib olishlar jurnali — egasining dasturida ham")],
            [T("Данные хранятся на этой кассе и не передаются между компьютерами (сервер trade-in пока не поддерживает)", "Маалымат ушул кассада сакталат жана компьютерлердин ортосунда берилбейт (сервер trade-in'ди азырынча колдобойт)", "Data is stored on this till and is not shared between computers (the server does not support trade-in yet)", "Veriler bu kasada saklanır ve bilgisayarlar arasında paylaşılmaz (sunucu henüz trade-in'i desteklemiyor)", "Ma'lumotlar shu kassada saqlanadi va kompyuterlar o'rtasida uzatilmaydi (server trade-in ni hali qo'llamaydi)")],
            tradeToggle || prefs.TradeInUnlocked, tradeCard.ServerMode || tradeCard.InPlan ? tradeCard.Price : tradeCard.Price ?? new MarketplacePrice(null), // 2026-11-21: цена только с сервера (public/modules, сом/мес); прежние 1000 сом разово убраны
            openLabel: tradeToggle && !tradeCard.On ? MarketplaceModules.EnableLabelOf(tradeCard) : T("Открыть trade-in", "Trade-in ачуу", "Open trade-in", "Trade-in'i aç", "Trade-in ni ochish"),
            module: tradeCard.ServerMode, primaryCommand: tradeToggle && !tradeCard.On ? "module-on:trade_in" : null,
            statusText: tradeCard.ServerMode || tradeCard.InPlan ? MarketplaceModules.StatusText(tradeCard) : "", installedStatus: (tradeCard.ServerMode || tradeCard.InPlan) && tradeCard.On,
            secondary: tradeCard.ServerMode ? MarketplaceModules.Secondary("trade_in", tradeCard, true, _run) : null,
            hint: T("Раздел «Trade-in / скупка» — в меню кассы и в программе владельца.", "«Trade-in / сатып алуу» бөлүмү — касса менюсунда жана ээсинин программасында.", "The “Trade-in / buy-back” section is in the till menu and in the owner's program.", "«Trade-in / alım» bölümü kasa menüsünde ve sahip programında.", "«Trade-in / sotib olish» bo'limi — kassa menyusida va egasining dasturida."),
            tags: [TagSales, TagWarehouse],
            isNew: true,
            related: ["repair"],
            note: T("Подойдёт магазинам электроники, телефонов и техники. Деньги — только путями кассы: выплата — изъятие с основанием, зачёт — строка в чеке; зачёт засчитывается после «чек оплачен».", "Электроника, телефон жана техника дүкөндөрүнө ылайыктуу. Акча — кассанын жолдору менен гана: төлөө — негиздемеси бар алуу, эсептөө — чектеги сап; эсептөө «чек төлөндү» болгондон кийин эсептелет.", "Suits electronics, phone and appliance shops. Money moves only through the till: a payout is a cash withdrawal with a reason, a credit is a line in the receipt; a credit counts after “receipt paid”.", "Elektronik, telefon ve teknik mağazalarına uygun. Para yalnızca kasa yollarıyla: ödeme gerekçeli çekim, mahsup fişte satır; mahsup «fiş ödendi»den sonra geçerli olur.", "Elektronika, telefon va texnika do'konlariga mos. Pul faqat kassa yo'llari orqali: to'lov — asosli chiqim, hisobga olish — chekdagi qator; hisobga olish «chek to'landi» dan keyin hisoblanadi.")));

        // --- 2026-11-19 («Смета», ТЗ 19.11.2026): модуль «Смета» — калькулятор сметы для строймаркета. Бесплатный (EstimateFeature.PriceSom = 0 — цена в одном месте), локальный (estimates.json), в сфере «Хозтовары и стройматериалы»
        // доступен сразу, в других включается одним нажатием здесь. Карточка без цены и без ключа: «Включить бесплатно» → включается и открывается окно.
        var estimateOn = EstimateFeature.IsAvailable;
        var estimateCard = MarketplaceModules.For(ModuleIds.Estimate, estimateOn); // 2026-11-21: модуль сервера estimate; цена — только с сервера (300 сом/мес вне Строймага), «бесплатно» убрано
        items.Add(Gated("estimate", "🧮", "#D97706",
            T("Смета", "Смета", "Estimate", "Keşif", "Smeta"),
            T("Калькулятор сметы для строймаркета: расход материала, печать, в чек", "Курулуш дүкөнү үчүн смета калькулятору: материалдын сарптоосу, басуу, чекке", "An estimate calculator for building-material shops: consumption, printing, to the receipt", "Yapı marketi için keşif hesaplayıcı: malzeme tüketimi, baskı, fişe", "Qurilish do'koni uchun smeta kalkulyatori: material sarfi, chop etish, chekka"),
            T("Считает, сколько материала нужно на комнату (краска, плитка, ламинат, обои, гипсокартон, смеси), собирает смету с разделами и своими позициями, печатает на A4 и ленту, отправляет текстом в WhatsApp и переносит всё в чек по текущим ценам. Данные — только на этом компьютере.",
              "Бөлмөгө канча материал керек экенин эсептейт (боёк, плитка, ламинат, обои, гипсокартон, аралашмалар), бөлүмдөрү жана өз позициялары бар смета түзөт, A4 жана лентага басат, WhatsApp'ка текст менен жөнөтөт жана баарын азыркы баа боюнча чекке өткөрөт. Маалымат — ушул компьютерде гана.",
              "Works out how much material a room needs (paint, tiles, laminate, wallpaper, drywall, mixes), builds an estimate with sections and custom lines, prints on A4 and the tape, sends it as text to WhatsApp and moves everything into the receipt at current prices. Data stays on this computer only.",
              "Bir oda için ne kadar malzeme gerektiğini hesaplar (boya, fayans, laminat, duvar kağıdı, alçıpan, karışımlar), bölümlü ve özel kalemli keşif hazırlar, A4 ve fiş şeridine yazdırır, WhatsApp'a metin olarak gönderir ve her şeyi güncel fiyatlarla fişe aktarır. Veriler yalnızca bu bilgisayarda kalır.",
              "Xonaga qancha material kerakligini hisoblaydi (bo'yoq, plitka, laminat, oboy, gipsokarton, aralashmalar), bo'limlar va o'z pozitsiyalari bilan smeta tuzadi, A4 va lentaga chop etadi, WhatsApp'ga matn bilan yuboradi va hammasini hozirgi narxlar bo'yicha chekka o'tkazadi. Ma'lumotlar faqat shu kompyuterda qoladi."),
            [T("Краска, грунт, плитка, ламинат, обои, гипсокартон, шпаклёвка, штукатурка, клей", "Боёк, грунт, плитка, ламинат, обои, гипсокартон, шпаклёвка, штукатурка, желим", "Paint, primer, tiles, laminate, wallpaper, drywall, putty, plaster, adhesive", "Boya, astar, fayans, laminat, duvar kağıdı, alçıpan, macun, sıva, yapıştırıcı", "Bo'yoq, grunt, plitka, laminat, oboy, gipsokarton, shpatlyovka, suvoq, yelim"),
             T("Нормы расхода правит владелец («Нормы расхода» в смете)", "Сарптоо нормаларын ээси оңдойт (смета ичиндеги «Сарптоо нормалары»)", "The owner edits the consumption rates (“Consumption rates” in the estimate)", "Tüketim normlarını sahip düzenler (keşifteki «Tüketim normları»)", "Sarf normalarini egasi tahrirlaydi (smetadagi «Sarf normalari»)"),
             T("Печать A4 и на ленту, текст для WhatsApp и Telegram", "A4 жана лентага басуу, WhatsApp жана Telegram үчүн текст", "Printing on A4 and the tape, text for WhatsApp and Telegram", "A4 ve fiş şeridine baskı, WhatsApp ve Telegram için metin", "A4 va lentaga chop etish, WhatsApp va Telegram uchun matn"),
             T("«Добавить всё в чек» в кассе — с проверкой цен и остатков", "Кассада «Баарын чекке кошуу» — баалар жана калдыктар текшерилет", "“Add all to the receipt” at the till — with a check of prices and stock", "Kasada «Hepsini fişe ekle» — fiyat ve stok kontrolüyle", "Kassada «Hammasini chekka qo'shish» — narx va qoldiq tekshiruvi bilan")],
            [T("Сметы хранятся только на этом компьютере и не передаются на другие кассы", "Сметалар ушул компьютерде гана сакталат жана башка кассаларга берилбейт", "Estimates are stored on this computer only and are not shared with other tills", "Keşifler yalnızca bu bilgisayarda saklanır, diğer kasalara aktarılmaz", "Smetalar faqat shu kompyuterda saqlanadi va boshqa kassalarga uzatilmaydi")],
            true, estimateCard.Price,
            openLabel: estimateOn ? T("Открыть смету", "Сметаны ачуу", "Open the estimate", "Keşfi aç", "Smetani ochish") : MarketplaceModules.EnableLabelOf(estimateCard), // 2026-12-12: payment_required — «Оплатить и подключить»
            module: estimateCard.ServerMode, primaryCommand: estimateCard.ServerMode && !estimateOn ? "module-on:estimate" : null,
            secondary: estimateOn && (estimateCard.ServerMode || prefs.EstimateEnabled) ? [MarketplaceModules.DisableAction("estimate", _run)] : MarketplaceModules.Secondary("estimate", estimateCard, false, _run),
            hint: T("Раздел «Смета» — в меню кассы и в программе владельца (Товары → Смета).", "«Смета» бөлүмү — касса менюсунда жана ээсинин программасында (Товарлар → Смета).", "The “Estimate” section is in the till menu and in the owner's program (Products → Estimate).", "«Keşif» bölümü kasa menüsünde ve sahip programında (Ürünler → Keşif).", "«Smeta» bo'limi — kassa menyusida va egasining dasturida (Mahsulotlar → Smeta)."),
            tags: [TagSales, T("Строймаркет", "Курулуш дүкөнү", "Building materials", "Yapı market", "Qurilish do'koni")],
            statusText: MarketplaceModules.StatusText(estimateCard), installedStatus: estimateOn,
            isNew: true,
            note: T("Данные хранятся на этом компьютере; кассир не видит закупочные цены (только владелец и сотрудники с правом на закупку).", "Маалымат ушул компьютерде сакталат; кассир сатып алуу баасын көрбөйт (ээси жана сатып алуу укугу бар кызматкерлер гана).", "Data is stored on this computer; the cashier does not see purchase prices (only the owner and staff with the purchase right).", "Veriler bu bilgisayarda saklanır; kasiyer alış fiyatlarını görmez (yalnızca sahip ve alış hakkı olan personel).", "Ma'lumotlar shu kompyuterda saqlanadi; kassir xarid narxlarini ko'rmaydi (faqat egasi va xarid huquqi bor xodimlar).")));

        // --- 2026-11-20 («Прокат (аренда)», решение владельца: «аренда по умолчанию только в строймаге, у остальных — через Маркетплейс»): бесплатный модуль, цена в одном месте (RentalFeature.PriceSom = 0).
        // 2026-11-21 (решение владельца): Строймаркет — «Входит в вашу сферу» (в тарифе); другие сферы — докупается здесь, цена «N сом/мес» с сервера; старые данные проката модуль сами не включают. Данные проката — на сервере NurCRM, смена сферы их не удаляет.
        var rentalOn = RentalFeature.IsAvailable;
        var rentalCard = MarketplaceModules.For(ModuleIds.Rental, rentalOn); // 2026-11-21: модуль сервера rental; цена — только с сервера (300 сом/мес вне Строймага), «бесплатно» убрано
        items.Add(Gated("rental", "📆", "#7C3AED",
            T("Прокат (аренда)", "Прокат (ижара)", "Rentals", "Kiralama", "Prokat (ijara)"),
            T("Выдача вещей и инструмента в прокат: залог, срок, возврат, штраф за просрочку", "Буюмдарды жана аспапты прокатка берүү: күрөө, мөөнөт, кайтаруу, кечиктирүү үчүн айып", "Renting out items and tools: deposit, term, return, late penalty", "Eşya ve alet kiralama: depozito, süre, iade, gecikme cezası", "Buyum va asbobni prokatga berish: garov, muddat, qaytarish, kechikish jarimasi"),
            T("Оформление проката: клиент, вещь, срок, сумма за день, залог. «Оформить как прокат» в окне оплаты, возврат со штрафом за просрочку, значок сроков и напоминание в Телеграм-боте, раздел «Прокат» в меню кассы и в программе владельца.",
              "Прокатты тариздөө: кардар, буюм, мөөнөт, күнүнө сумма, күрөө. Төлөм терезесинде «Прокатка тариздөө», кечиктирүү үчүн айыбы менен кайтаруу, мөөнөт белгиси жана Телеграм-ботто эскертме, касса менюсунда жана ээсинин программасында «Прокат» бөлүмү.",
              "Renting out: customer, item, term, daily rate, deposit. “Rent it out” in the payment window, return with a late penalty, a term badge and a Telegram-bot reminder, a “Rentals” section in the till menu and in the owner's program.",
              "Kiralama düzenleme: müşteri, eşya, süre, günlük ücret, depozito. Ödeme penceresinde «Kiralama olarak düzenle», gecikme cezalı iade, süre rozeti ve Telegram botunda hatırlatma, kasa menüsünde ve sahip programında «Kiralama» bölümü.",
              "Prokatni rasmiylashtirish: mijoz, buyum, muddat, kunlik summa, garov. To'lov oynasida «Prokat sifatida rasmiylashtirish», kechikish jarimasi bilan qaytarish, muddat belgisi va Telegram-botda eslatma, kassa menyusida va egasining dasturida «Prokat» bo'limi."),
            [T("Залог деньгами или документом, срок и сумма за день", "Күрөө акча же документ менен, мөөнөт жана күнүнө сумма", "Deposit in money or a document, term and daily rate", "Para veya belge ile depozito, süre ve günlük ücret", "Pul yoki hujjat bilan garov, muddat va kunlik summa"),
             T("Штраф за просрочку — в чеке и при возврате", "Кечиктирүү үчүн айып — чекте жана кайтарууда", "Late penalty — on the receipt and at return", "Gecikme cezası — fişte ve iadede", "Kechikish jarimasi — chekda va qaytarishda"),
             T("Напоминание о сроке возврата владельцу в Телеграм", "Кайтаруу мөөнөтү жөнүндө ээсине Телеграмда эскертме", "A reminder about the return date to the owner in Telegram", "İade tarihi için sahibe Telegram'da hatırlatma", "Qaytarish muddati haqida egasiga Telegramda eslatma")],
            [T("Данные проката хранятся в NurCRM; нужен интернет", "Прокат маалыматы NurCRM'де сакталат; интернет керек", "Rental data is stored in NurCRM; internet needed", "Kiralama verileri NurCRM'de saklanır; internet gerekir", "Prokat ma'lumotlari NurCRM'da saqlanadi; internet kerak")],
            true, rentalCard.Price,
            openLabel: rentalOn ? T("Открыть прокат", "Прокатты ачуу", "Open rentals", "Kiralamayı aç", "Prokatni ochish") : MarketplaceModules.EnableLabelOf(rentalCard), // 2026-12-12
            module: rentalCard.ServerMode, primaryCommand: rentalCard.ServerMode && !rentalOn ? "module-on:rental" : null,
            secondary: rentalOn && (rentalCard.ServerMode || prefs.RentalEnabled) ? [MarketplaceModules.DisableAction("rental", _run)] : MarketplaceModules.Secondary("rental", rentalCard, false, _run),
            hint: T("Раздел «Прокат» — в меню кассы (☰ или «Ещё») и в программе владельца (Продажи → Прокат).", "«Прокат» бөлүмү — касса менюсунда (☰ же «Дагы») жана ээсинин программасында (Сатуулар → Прокат).", "The “Rentals” section is in the till menu (☰ or “More”) and in the owner's program (Sales → Rentals).", "«Kiralama» bölümü kasa menüsünde (☰ veya «Daha fazla») ve sahip programında (Satışlar → Kiralama).", "«Prokat» bo'limi — kassa menyusida (☰ yoki «Yana») va egasining dasturida (Sotuvlar → Prokat)."),
            tags: [TagSales, T("Строймаркет", "Курулуш дүкөнү", "Building materials", "Yapı market", "Qurilish do'koni")],
            statusText: rentalOn && !rentalCard.ServerMode && MarketSpheres.Profile.HasRentalsByDefault
                ? T("Включено по умолчанию", "Демейки күйгүзүлгөн", "On by default", "Varsayılan olarak açık", "Odatiy yoqilgan")
                : MarketplaceModules.StatusText(rentalCard),
            installedStatus: rentalOn,
            isNew: true,
            note: T("В строймаркете входит в тариф; в других сферах докупается здесь — цену модуля (в месяц) задаёт сервер. Включённый модуль остаётся при смене сферы, данные проката не удаляются, а сами по себе старые прокаты модуль не включают.", "Курулуш дүкөнүндө тарифке кирет; башка чөйрөлөрдө ушул жерден кошумча сатылып алынат — модулдун баасын (айына) сервер коёт. Күйгүзүлгөн модуль чөйрө алмашканда калат, прокат маалыматы өчүрүлбөйт, ал эми эски прокаттар модулду өзү күйгүзбөйт.", "Included in the plan for building-material shops; in other spheres you buy it here — the server sets the module price (per month). A turned-on module stays when the sphere changes and rental data is not deleted, but old rentals do not turn the module on by themselves.", "Yapı marketlerinde tarifeye dahildir; diğer alanlarda buradan satın alınır — modül fiyatını (aylık) sunucu belirler. Açık modül alan değişince kalır, kiralama verileri silinmez; eski kiralamalar modülü kendiliğinden açmaz.", "Qurilish do'konlarida tarifga kiradi; boshqa sohalarda shu yerda sotib olinadi — modul narxini (oyiga) server belgilaydi. Yoqilgan modul soha almashganda qoladi, prokat ma'lumotlari o'chirilmaydi, eski prokatlar esa modulni o'zi yoqmaydi.")));

        // --- Весы
        // 2026-11-29 (решение владельца: отправка цен и PLU на весы — только в программе владельца): в кассе плитка ничего не открывает — скрыта; в программе владельца осталась.
        // 2026-11-30 (задача I, решение владельца): на «Старте», «Мини» и «Своё» — подключаемая функция (цена ТОЛЬКО с сервера: вписанных 1500 + 400 сом больше нет, нет серверной цены — «Платно» без суммы);
        // на «Стандарте» — со значком «Входит в ваш тариф». Тем, кто уже пользовался весами, — плашка «станут платными — подключите до дд.мм» (льгота 30 дней, TariffGate.ScalesGraceUntilDate).
        // 2026-12-04 (этап 4): и в кассе — на «Старте», «Мини» и «Своё», где весы куплены или идёт льгота (сюда же ведёт «Подключить» из плашки льготы).
        // 2026-12-04 (решение владельца): не купившим на этих тарифах плитка тоже есть — с замком и ценой с сервера, чтобы купить из кассы.
        if (TariffGate.ScalesSendingHere || TariffGate.ScalesPlanForKassa)
        {
            var scalesIncluded = TariffGate.ScalesIncludedInPlan || TariffGate.ScalesAutonomousKassa; // 2026-12-05: в автономной кассе весы открыты без тарифа и покупки
            ScalesGate.WarmCatalog();
            items.Add(Gated("scales", "⚖", "#2563EB",
                T("Весы", "Тараза", "Scales", "Tartı", "Tarozi"),
                T("Отправка товаров с PLU на сетевые весы", "PLU менен товарларды тармактык таразага жөнөтүү", "Send PLU products to network scales", "PLU'lu ürünleri ağ tartılarına gönder", "PLU li mahsulotlarni tarmoq tarozisiga yuborish"),
                // 2026-10-23, ТЗ «Маркетплейс» (П-1): марок больше, чем «Штрих-М, Rongta» — Штрих, Rongta, TM-30F (Dahua), AI-весы (только файл) (ScaleUi).
                T("Отправляет весовые товары с PLU-кодами на весы с печатью этикеток: Штрих, Rongta, TM-30F (Dahua); для AI-весов готовит файл. Настройки → Весы. Взвешивание на кассе через COM остаётся бесплатным.",
                  "PLU коддору бар салмактуу товарларды этикетка басуучу таразаларга жөнөтөт: Штрих, Rongta, TM-30F (Dahua); AI-таразалар үчүн файл даярдайт. Жөндөөлөр → Тараза. Кассада COM аркылуу тартуу акысыз бойдон калат.",
                  "Sends weighed products with PLU codes to label-printing scales: Shtrikh, Rongta, TM-30F (Dahua); prepares a file for AI scales. Settings → Scales. Weighing at the till over COM stays free.",
                  "PLU kodlu tartılı ürünleri etiket basan terazilere gönderir: Shtrikh, Rongta, TM-30F (Dahua); AI teraziler için dosya hazırlar. Ayarlar → Tartılar. Kasada COM ile tartım ücretsiz kalır.",
                  "PLU kodli vaznli mahsulotlarni yorliq bosuvchi tarozilarga yuboradi: Shtrix, Rongta, TM-30F (Dahua); AI tarozilar uchun fayl tayyorlaydi. Sozlamalar → Tarozilar. Kassada COM orqali tortish bepul qoladi."),
                [T("Отправка PLU на весы Штрих, Rongta и TM-30F (Dahua); для AI-весов — файл", "PLU'ну Штрих, Rongta жана TM-30F (Dahua) таразаларына жөнөтүү; AI-таразалар үчүн — файл", "Send PLU to Shtrikh, Rongta and TM-30F (Dahua) scales; a file for AI scales", "PLU'yu Shtrikh, Rongta ve TM-30F (Dahua) terazilerine gönderme; AI teraziler için dosya", "PLU ni Shtrix, Rongta va TM-30F (Dahua) tarozilariga yuborish; AI tarozilar uchun — fayl"),
                 T("Раздел — Настройки → Весы", "Бөлүм — Жөндөөлөр → Тараза", "Section — Settings → Scales", "Bölüm — Ayarlar → Tartılar", "Bo'lim — Sozlamalar → Tarozilar"),
                 T("Взвешивание на кассе по COM остаётся бесплатным", "Кассадагы COM аркылуу тартуу акысыз бойдон калат", "Weighing at the till over COM stays free", "Kasada COM ile tartım ücretsiz kalır", "Kassada COM orqali tortish bepul qoladi")],
                [T("Весы Штрих, Rongta или TM-30F (Dahua); для AI-весов — файл", "Штрих, Rongta же TM-30F (Dahua) таразасы; AI-таразалар үчүн — файл", "Shtrikh, Rongta or TM-30F (Dahua) scales; a file for AI scales", "Shtrikh, Rongta veya TM-30F (Dahua) tartısı; AI teraziler için dosya", "Shtrix, Rongta yoki TM-30F (Dahua) tarozisi; AI tarozilar uchun — fayl"),
                 T("Тариф «Старт», «Мини» или «Своё» (на «Стандарте» входит в тариф)", "«Старт», «Мини» же «Өзүмдүкү» тарифи («Стандарт» тарифине кирет)", "“Start”, “Mini” or “Custom” plan (included in “Standard”)", "«Start», «Mini» veya «Özel» tarifesi («Standart»'a dahildir)", "«Start», «Mini» yoki «O'zimniki» tarifi («Standart» tarifiga kiradi)")],
                scalesIncluded || prefs.ScalesUnlocked,
                // 2026-12-12: на «Старте» докупаются НЕСКОЛЬКО весов — модулем «Этикетки и весы»; цена модуля с сервера (нет — прежняя цена пакета «scales»)
                scalesIncluded ? null : TariffGate.ScalesOneFreePlan && PlanMatrix.PriceOf(FuncModuleIds.LabelsScales) is { } moduleMonthly && moduleMonthly > 0 ? new MarketplacePrice(moduleMonthly, MarketplacePricePeriod.PerMonth) : ScalesGate.PriceForTile(), openLabel: null,
                hint: TariffGate.ScalesPlanForKassa || TariffGate.ScalesStandardInKassa // 2026-12-04: в кассе вкладка — только владельцу и администратору; 2026-12-16: и «Стандарт» в кассе
                    ? T("Открыто на вкладке Настройки → Весы → «Весы с этикетками» (владельцу и администратору).", "Жөндөөлөр → Тараза → «Этикеткалуу тараза» бетинде ачык (ээсине жана администраторго).",
                        "Available on Settings → Scales → “Label scales” (to the owner and the administrator).", "Ayarlar → Tartılar → «Etiketli tartı» sekmesinde açık (sahip ve yönetici için).",
                        "Sozlamalar → Tarozilar → «Yorliqli tarozi» bo'limida ochiq (egasi va administratorga).")
                    : T("Открыто на вкладке Настройки → Весы.", "Жөндөөлөр → Тараза бетинде ачык.", "Available on the Settings → Scales tab.", "Ayarlar → Tartılar sekmesinde açık.", "Sozlamalar → Tarozilar bo'limida ochiq."),
                tags: [TagWarehouse, TagSales],
                statusText: scalesIncluded && !TariffGate.ScalesAutonomousKassa ? T("Входит в ваш тариф", "Сиздин тарифке кирет", "Included in your plan", "Tarifinize dahil", "Tarifingizga kiradi") : T("Разблокировано", "Ачылды", "Unlocked", "Kilidi açıldı", "Ochildi"), installedStatus: true,
                note: TariffGate.ScalesOneFreePlan && !TariffGate.ScalesMultiOpen ? ScalesGate.OneFreeNotice(false) // 2026-12-12: «Старт» — одни весы бесплатно, льготы 30 дней нет
                    : !scalesIncluded && !prefs.ScalesUnlocked && TariffGate.ScalesGraceUntilDate is { } graceUntil ? ScalesGate.GraceNotice(graceUntil) : "",
                whatsNew: T("В Маркетплейсе с 21.09.2026", "Маркетплейсте 21.09.2026 тартып", "In the Marketplace since 21.09.2026", "Marketplace'te 21.09.2026'dan beri", "Marketpleysda 21.09.2026 dan beri"),
                related: ["pricetag", "bulktag"]));
        }

        // --- Аналитика склада (цена — только серверная)
        items.Add(Gated("analytics", "📊", "#2563EB",
            T("Аналитика склада", "Складдын аналитикасы", "Warehouse analytics", "Depo analitiği", "Ombor analitikasi"),
            T("Остатки, топ товаров, категории", "Калдыктар, топ товарлар, категориялар", "Stock, top products, categories", "Stok, en iyi ürünler, kategoriler", "Qoldiqlar, top mahsulotlar, kategoriyalar"),
            // 2026-10-23, ТЗ «Маркетплейс» (П-1): во вкладке только остатки, продаж там нет (WarehouseStockAnalyticsView) — убрано «и продажам».
            T("Вкладка «Аналитика» на складе: сколько товаров в каталоге, сколько закончилось и заканчивается, сумма остатка по закупке и по продаже и наценка, сколько без цены, штрихкода и категории, фильтры по категории и поиск, таблица категорий с раскрытием в список товаров, списки «Заканчивается» и «Нет в наличии», топ-20 товаров по стоимости остатка и выгрузка в Excel.",
              "Кампадагы «Аналитика» өтмөгү: каталогдо канча товар бар, канчасы түгөндү жана түгөнүп баратат, калдыктын сатып алуу жана сатуу баасы боюнча суммасы, калдыктын наркы боюнча топ-20 товар, категориялар боюнча таблица (товарларына ачылат), баасыз, штрихкодсуз жана категориясыз товарлар, чыпкалар, издөө жана Excel'ге чыгаруу.",
              "An “Analytics” tab in the warehouse: products in the catalog, out of stock and low stock, stock value at purchase and sale price, potential markup, items without price, barcode or category, category and search filters, a category table that expands into its products, “Running low” and “Out of stock” lists, top 20 by stock value and Excel export.",
              "Depoda «Analiz» sekmesi: katalogdaki ürün sayısı, tükenen ve azalanlar, alış ve satış fiyatına göre stok değeri, potansiyel kâr, fiyatsız, barkodsuz ve kategorisiz ürünler, kategori ve arama filtreleri, ürünlerine açılan kategori tablosu, «Tükenmek üzere» ve «Stokta yok» listeleri, stok değerine göre ilk 20 ürün ve Excel'e aktarma.",
              "Omborda «Analitika» bo'limi: katalogdagi mahsulotlar soni, tugagan va kamayayotganlar, xarid va sotuv narxi bo'yicha qoldiq qiymati, qoldiq qiymati bo'yicha top-20 mahsulot, narxsiz, shtrixkodsiz va kategoriyasiz mahsulotlar, kategoriya va qidiruv filtrlari, mahsulotlarga ochiladigan kategoriyalar jadvali, «Tugab bormoqda» va «Mavjud emas» ro'yxatlari va Excel'ga yuklash."),
            [T("Показатели по остаткам: сколько товаров, что закончилось, сумма по закупке и по продаже", "Калдыктар боюнча көрсөткүчтөр: канча товар, эмне түгөндү, сатып алуу жана сатуу баасы боюнча сумма", "Stock metrics: product count, what ran out, totals at purchase and sale price", "Stok göstergeleri: ürün sayısı, tükenenler, alış ve satış fiyatına göre tutar", "Qoldiq ko'rsatkichlari: mahsulotlar soni, nima tugadi, xarid va sotuv narxi bo'yicha summa"),
             T("Топ товаров по стоимости", "Наркы боюнча топ товарлар", "Top products by value", "Değere göre en iyi ürünler", "Qiymati bo'yicha top mahsulotlar"),
             T("Разбивка по категориям", "Категориялар боюнча бөлүштүрүү", "Category breakdown", "Kategori dağılımı", "Kategoriyalar kesimi")],
            [T("Товары в базе кассы", "Кассанын базасындагы товарлар", "Products in the till database", "Kasa veritabanındaki ürünler", "Kassa bazasidagi mahsulotlar")],
            prefs.WarehouseAnalyticsUnlocked, MarketplacePrice.ForPack("analytics"),
            openLabel: T("Открыть аналитику склада", "Склад аналитикасын ачуу", "Open warehouse analytics", "Depo analitiğini aç", "Ombor analitikasini ochish"),
            tags: [TagWarehouse, TagAnalytics], featured: true, related: ["export", "shiftstats"]));

        // --- Редактор ценников / массовая печать / редактор этикетки (цена — только серверная, флаги независимые)
        items.Add(Gated("pricetag", "💲", "#F97316",
            T("Редактор ценников", "Баа белгиси редактору", "Price tag editor", "Fiyat etiketi düzenleyici", "Narx yorliqlari muharriri"),
            T("6 готовых шаблонов ценника", "Баа белгисинин 6 даяр шаблону", "6 ready-made price tag templates", "6 hazır fiyat etiketi şablonu", "Narx yorlig'ining 6 ta tayyor shabloni"),
            // 2026-10-23, ТЗ «Маркетплейс» (П-1): акционных шаблонов два (PriceTagService).
            T("Ценник для товара: 6 готовых шаблонов — простой, со штрих-кодом, акционный, акционный с цветным фоном, подробный и с QR-кодом — с живым предпросмотром и печатью на термопринтер или A4. Склад → вкладка «Штрихкоды».",
              "Товар үчүн баа белгиси: 6 даяр шаблон — жөнөкөй, штрих-код менен, акциялык, түстүү фону бар акциялык, толук жана QR-код менен — түз алдын ала көрүү жана термопринтерге же A4 барагына басып чыгаруу менен. Кампа → «Штрих-коддор» өтмөгү.",
              "A price tag for a product: 6 ready templates — simple, with barcode, promo, promo with colored background, detailed and with QR code — with a live preview and printing on a thermal printer or A4. Warehouse → the “Barcodes” tab.",
              "Ürün için fiyat etiketi: 6 hazır şablon — basit, barkodlu, promosyonlu, renkli zeminli promosyon, detaylı ve QR kodlu — canlı önizleme ve termal yazıcı ya da A4'e baskı. Depo → «Barkodlar» sekmesi.",
              "Mahsulot uchun narx yorlig'i: 6 ta tayyor shablon — oddiy, shtrix-kodli, aksiya, rangli fonli aksiya, batafsil va QR-kodli — jonli ko'rinish va termoprinter yoki A4 ga chop etish. Ombor → «Shtrix-kodlar» bo'limi."),
            [T("Простой, со штрих-кодом, два акционных, подробный и с QR-кодом", "Жөнөкөй, штрих-код менен, эки акциялык, толук жана QR-код менен", "Simple, with barcode, two promo ones, detailed and with QR code", "Basit, barkodlu, iki promosyonlu, detaylı ve QR kodlu", "Oddiy, shtrix-kodli, ikkita aksiya, batafsil va QR-kodli"),
             T("Печать для одного товара из карточки товара", "Товар карточкасынан бир товар үчүн басып чыгаруу", "Print for one product from the product card", "Ürün kartından tek ürün için yazdırma", "Mahsulot kartasidan bitta mahsulot uchun chop etish")],
            [T("Принтер этикеток или обычный принтер", "Этикетка принтери же кадимки принтер", "A label printer or a regular printer", "Etiket yazıcısı veya normal yazıcı", "Yorliq printeri yoki oddiy printer")],
            prefs.PriceTagEditorUnlocked, MarketplacePrice.ForPack("pricetag"),
            openLabel: T("Открыть «Штрихкоды»", "«Штрих-коддор» ачуу", "Open “Barcodes”", "«Barkodlar»ı aç", "«Shtrix-kodlar»ni ochish"),
            tags: [TagWarehouse, TagPrint], related: ["bulktag", "labeleditor"]));

        items.Add(Gated("bulktag", "🏷", "#F97316",
            T("Массовая печать ценников", "Баа белгилерин топтоп басып чыгаруу", "Bulk price tag printing", "Toplu fiyat etiketi baskısı", "Narx yorliqlarini ommaviy chop etish"),
            T("Ценники для многих товаров за один проход", "Көп товардын баа белгилери бир жолу", "Price tags for many products at once", "Birçok ürünün fiyat etiketi tek seferde", "Ko'p mahsulot narx yorliqlari bir yo'la"),
            T("Печать ценников сразу для нескольких товаров за один проход — на термопринтер или обычный A4, вместо печати по одному — «Склад» → вкладка «Штрихкоды».",
              "Бир нече товардын баа белгилерин бир жолу басып чыгаруу — термопринтерге же кадимки A4 барагына, бирден басып отурбай — «Кампа» → «Штрих-коддор» өтмөгү.",
              "Print price tags for several products in one go — on a thermal printer or plain A4 — instead of one at a time. “Warehouse” → the “Barcodes” tab.",
              "Birden fazla ürünün fiyat etiketini tek seferde yazdırma — termal yazıcıya veya normal A4'e, tek tek yazdırmak yerine — «Depo» → «Barkodlar» sekmesi.",
              "Bir nechta mahsulotning narx yorliqlarini bir yo'la chop etish — termoprinterda yoki oddiy A4 printerda, birma-bir emas — «Ombor» → «Shtrix-kodlar» bo'limi."),
            [T("Выбор нескольких товаров и печать за один проход", "Бир нече товарды тандап, бир жолу басып чыгаруу", "Select several products and print in one pass", "Birden fazla ürünü seçip tek seferde yazdırma", "Bir nechta mahsulotni tanlab, bir yo'la chop etish"),
             T("Термопринтер или обычный лист A4", "Термопринтер же кадимки A4 барагы", "Thermal printer or plain A4 sheet", "Termal yazıcı veya normal A4 sayfa", "Termoprinter yoki oddiy A4 varaq")],
            [T("Термопринтер или принтер A4", "Термопринтер же A4 принтери", "A thermal or A4 printer", "Termal veya A4 yazıcı", "Termoprinter yoki A4 printer")],
            prefs.BulkPriceTagUnlocked, MarketplacePrice.ForPack("bulktag"),
            openLabel: T("Открыть «Штрихкоды»", "«Штрих-коддор» ачуу", "Open “Barcodes”", "«Barkodlar»ı aç", "«Shtrix-kodlar»ni ochish"),
            tags: [TagWarehouse, TagPrint], whatsNew: T("Отдельная активация с 04.09.2026", "Өзүнчө активдештирүү 04.09.2026 тартып", "Separate activation since 04.09.2026", "Ayrı etkinleştirme 04.09.2026'dan beri", "Alohida faollashtirish 04.09.2026 dan beri"),
            related: ["pricetag", "labeleditor"]));

        items.Add(Gated("labeleditor", "🎨", "#DB2777",
            T("Редактор этикетки", "Этикетка редактору", "Label editor", "Etiket düzenleyici", "Yorliq muharriri"),
            T("Свой макет этикетки: штрих-код, цена, название", "Өз этикетка макети: штрих-код, баа, аталыш", "Your own label layout: barcode, price, name", "Kendi etiket yerleşiminiz: barkod, fiyat, ad", "O'z yorliq maketi: shtrix-kod, narx, nom"),
            T("Расположение штрих-кода, названия, цены, артикула, единицы измерения и магазина на этикетке — с перетаскиванием и настройкой каждого элемента.",
              "Штрих-коддун, аталыштын, баанын, артикулдун, өлчөм бирдигинин жана дүкөндүн этикеткадагы жайгашуусу — ар бир элементти сүйрөп жылдырууга жана жөндөөгө болот.",
              "Place the barcode, name, price, SKU, unit and store name on the label — drag and configure each element.",
              "Etiketteki barkod, ad, fiyat, stok kodu, ölçü birimi ve mağaza adının yerleşimi — her öğe sürüklenip ayrı ayrı ayarlanabilir.",
              "Yorliqdagi shtrix-kod, nom, narx, artikul, o'lchov birligi va do'kon nomining joylashuvi — har bir elementni sudrab ko'chirish va sozlash imkoni bilan."),
            [T("Штрих-код, название, цена, артикул, единица, магазин", "Штрих-код, аталыш, баа, артикул, бирдик, дүкөн", "Barcode, name, price, SKU, unit, store", "Barkod, ad, fiyat, stok kodu, birim, mağaza", "Shtrix-kod, nom, narx, artikul, birlik, do'kon"),
             T("Перетаскивание и настройка каждого элемента", "Ар бир элементти сүйрөө жана жөндөө", "Drag and configure every element", "Her öğeyi sürükleme ve ayarlama", "Har bir elementni sudrash va sozlash")],
            [T("Принтер этикеток", "Этикетка принтери", "A label printer", "Etiket yazıcısı", "Yorliq printeri")],
            TariffGate.LabelEditorAvailable, MarketplacePrice.ForPack("labeleditor"), // 2026-11-28: «Стандарт» — входит, «Старт» — платный (addon/ключ)
            openLabel: T("Открыть «Штрихкоды»", "«Штрих-коддор» ачуу", "Open “Barcodes”", "«Barkodlar»ı aç", "«Shtrix-kodlar»ni ochish"),
            tags: [TagWarehouse, TagPrint], whatsNew: T("Платная с 07.09.2026", "Акылуу 07.09.2026 тартып", "Paid since 07.09.2026", "07.09.2026'dan beri ücretli", "07.09.2026 dan beri pullik"),
            related: ["pricetag", "bulktag"]));

        // --- Выгрузка аналитики / бот / итоги смены: на «Старте» платные, на «Стандарте» входят в тариф
        var inTariff = T("Входит в тариф", "Тарифке кирет", "Included in the plan", "Tarifeye dahil", "Tarifga kiradi");
        var connected = T("Подключено", "Туташтырылды", "Connected", "Bağlandı", "Ulandi");

        items.Add(Gated("export", "📤", "#16A34A",
            // 2026-10-23, ТЗ «Маркетплейс» (П-1): с 19.10 «Excel» в «Отчётах» выгружает список чеков (листы «Чеки» и «Товары»), графики — только в Word.
            T("Отчёты в Word и Excel", "Word жана Excel отчёттору", "Reports to Word and Excel", "Word ve Excel raporları", "Word va Excel hisobotlari"),
            T("Word-отчёт с графиками и Excel со всеми чеками", "Графиктери бар Word отчёту жана бардык чектери бар Excel", "A Word report with charts and an Excel file with all receipts", "Grafikli Word raporu ve tüm fişleri içeren Excel", "Grafikli Word hisoboti va barcha cheklar bilan Excel"),
            T("В «Отчётах» за любой период: Word — аналитический отчёт с графиками (итоги, выручка по дням, топ товаров, ABC-анализ, что пора заказать); Excel — все чеки и проданные товары. Файлы собирает сама касса — Office не нужен.",
              "«Отчёттордо» каалаган мезгил үчүн: Word — графиктери бар аналитикалык отчёт (жыйынтыктар, күндөр боюнча түшүм, топ товарлар, ABC-анализ, эмнеге буйрутма берүү керек); Excel — бардык чектер жана сатылган товарлар. Файлдарды касса өзү түзөт — Office керек эмес.",
              "In “Reports”, for any period: Word — an analytics report with charts (totals, revenue by day, top products, ABC analysis, what to reorder); Excel — all receipts and sold items. The till builds the files itself — no Office needed.",
              "«Raporlar»da her dönem için: Word — grafikli analiz raporu (toplamlar, günlük ciro, en çok satanlar, ABC analizi, sipariş edilecekler); Excel — tüm fişler ve satılan ürünler. Dosyaları kasa kendisi oluşturur — Office gerekmez.",
              "«Hisobotlar»da istalgan davr uchun: Word — grafikli tahliliy hisobot (yakunlar, kunlik tushum, top mahsulotlar, ABC-tahlil, nimani buyurtma qilish kerak); Excel — barcha cheklar va sotilgan mahsulotlar. Fayllarni kassaning o'zi tayyorlaydi — Office shart emas."),
            [T("Word: аналитический отчёт с графиками — итоги, выручка по дням, топ товаров, ABC-анализ, что пора заказать", "Word: графиктери бар аналитикалык отчёт — жыйынтыктар, күндөр боюнча түшүм, топ товарлар, ABC-анализ, эмнеге буйрутма берүү керек", "Word: an analytics report with charts — totals, revenue by day, top products, ABC analysis, what to reorder", "Word: grafikli analiz raporu — toplamlar, günlük ciro, en çok satanlar, ABC analizi, sipariş edilecekler", "Word: grafikli tahliliy hisobot — yakunlar, kunlik tushum, top mahsulotlar, ABC-tahlil, nimani buyurtma qilish kerak"),
             T("Excel: все чеки и проданные товары за период (листы «Чеки» и «Товары»)", "Excel: мезгилдеги бардык чектер жана сатылган товарлар («Чектер» жана «Товарлар» барактары)", "Excel: all receipts and sold items for the period (“Receipts” and “Products” sheets)", "Excel: dönemdeki tüm fişler ve satılan ürünler («Fişler» ve «Ürünler» sayfaları)", "Excel: davrdagi barcha cheklar va sotilgan mahsulotlar («Cheklar» va «Mahsulotlar» varaqlari)"),
             T("Excel и Word на компьютере не нужны", "Компьютерде Excel жана Word керек эмес", "No Excel or Word needed on the computer", "Bilgisayarda Excel ve Word gerekmez", "Kompyuterda Excel va Word shart emas")],
            [T("Кнопки «Excel» и «Word» — в разделе «Отчёты»", "«Excel» жана «Word» баскычтары — «Отчёттор» бөлүмүндө", "The “Excel” and “Word” buttons are in the “Reports” section", "«Excel» ve «Word» düğmeleri «Raporlar» bölümünde", "«Excel» va «Word» tugmalari — «Hisobotlar» bo'limida")],
            TariffGate.CanUseAnalyticsExport, start ? MarketplacePrice.ForPack("export") : null,
            openLabel: T("Где выгрузить", "Кайдан чыгарса болот", "Where to export", "Nereden aktarılır", "Qayerda eksport qilinadi"),
            tags: [TagAnalytics, TagOwner],
            statusText: start ? connected : inTariff, installedStatus: true,
            whatsNew: T("В Маркетплейсе с 22.09.2026", "Маркетплейсте 22.09.2026 тартып", "In the Marketplace since 22.09.2026", "Marketplace'te 22.09.2026'dan beri", "Marketpleysda 22.09.2026 dan beri"),
            isNew: true, related: ["analytics", "shiftstats"],
            note: T("Excel со сводкой и графиками (ABC, по дням, склад) — в окне ABC-анализа раздела «Аналитика» (на «Старте» — пакет «Продажи и аналитика»).",
                "Жыйынтыгы жана графиктери бар Excel (ABC, күндөр боюнча, кампа) — «Аналитика» бөлүмүнүн ABC-анализ терезесинде («Стартта» — «Сатуулар жана аналитика» пакети).",
                "Excel with a summary and charts (ABC, by day, warehouse) is in the ABC analysis window of the “Analytics” section (on “Start” — the “Sales and analytics” pack).",
                "Özet ve grafikli Excel (ABC, günlük, depo) «Analiz» bölümünün ABC analizi penceresindedir («Start»'ta — «Satışlar ve analiz» paketi).",
                "Yakun va grafikli Excel (ABC, kunlar bo'yicha, ombor) «Analitika» bo'limining ABC-tahlil oynasida («Start»da — «Sotuvlar va analitika» paketi).")));

        items.Add(Gated("telegram", "✈", "#0EA5E9",
            T("Телеграм-бот владельца", "Ээсинин телеграм-боту", "Owner's Telegram bot", "Sahibin Telegram botu", "Egasi uchun Telegram-bot"),
            T("Сводка по смене и ответы на вопросы в Telegram", "Смена жыйынтыгы жана суроолорго жооптор Telegram'да", "Shift summary and answers in Telegram", "Vardiya özeti ve yanıtlar Telegram'da", "Smena hisoboti va savollarga javoblar Telegram'da"),
            T("Сводка по закрытой смене приходит вам в Telegram. Бот отвечает на команды: выручка за день и неделю, топ товаров, что пора заказать, что заканчивается, список должников со ссылками для напоминания.",
              "Жабылган смена боюнча жыйынтык сизге Telegram'га келет. Бот буйруктарга жооп берет: күндүк жана жумалык түшүм, топ товарлар, эмнеге буйрутма берүү керек, эмне түгөнүп баратат, эскертүү шилтемелери менен карызкорлордун тизмеси.",
              "You get a summary of each closed shift in Telegram. The bot answers commands: revenue for the day and week, top products, what to reorder, what's running low, and a list of debtors with reminder links.",
              "Kapanan vardiyanın özeti size Telegram'dan gelir. Bot şu komutlara yanıt verir: günlük ve haftalık ciro, en çok satanlar, sipariş edilmesi gerekenler, tükenmek üzere olanlar, hatırlatma bağlantılı borçlu listesi.",
              "Yopilgan smena bo'yicha hisobot sizga Telegram'da keladi. Bot buyruqlarga javob beradi: kunlik va haftalik tushum, top mahsulotlar, nimani buyurtma qilish kerak, nima tugayapti, eslatma havolalari bilan qarzdorlar ro'yxati."),
            [T("Сводка при закрытии смены", "Смена жабылганда жыйынтык", "Summary when a shift closes", "Vardiya kapanınca özet", "Smena yopilganda hisobot"),
             T("Выручка за день и неделю, топ товаров", "Күндүк жана жумалык түшүм, топ товарлар", "Revenue for the day and week, top products", "Günlük ve haftalık ciro, en çok satanlar", "Kunlik va haftalik tushum, top mahsulotlar"),
             T("Что пора заказать и что заканчивается", "Эмнеге буйрутма берүү керек жана эмне түгөнүп баратат", "What to reorder and what's running low", "Neyin sipariş edileceği ve neyin tükendiği", "Nimani buyurtma qilish va nima tugayotgani"),
             T("Список должников со ссылками для напоминания", "Эскертүү шилтемелери менен карызкорлордун тизмеси", "A list of debtors with reminder links", "Hatırlatma bağlantılı borçlu listesi", "Eslatma havolalari bilan qarzdorlar ro'yxati")],
            // 2026-10-23, ТЗ «Маркетплейс» (П-1): без переноса на сервер бот отвечает, только пока включена касса (TelegramBotPollingService).
            [T("Telegram и интернет; без переноса на сервер бот работает, пока включена касса", "Telegram жана интернет; серверге которулбаса, бот касса күйүп турганда иштейт", "Telegram and internet; without moving to the server the bot works while the till is on", "Telegram ve internet; sunucuya taşınmazsa bot kasa açıkken çalışır", "Telegram va internet; serverga ko'chirilmasa, bot kassa yoniq turganda ishlaydi")],
            TariffGate.CanUseTelegramBot, start ? MarketplacePrice.ForPack("telegram") : null,
            openLabel: T("Настроить бота", "Ботту жөндөө", "Set up the bot", "Botu ayarla", "Botni sozlash"),
            tags: [TagOwner, TagAnalytics],
            statusText: start ? connected : inTariff, installedStatus: true,
            whatsNew: T("В Маркетплейсе с 22.09.2026", "Маркетплейсте 22.09.2026 тартып", "In the Marketplace since 22.09.2026", "Marketplace'te 22.09.2026'dan beri", "Marketpleysda 22.09.2026 dan beri"),
            isNew: true, featured: true, related: ["shiftstats", "export"]));

        items.Add(Gated("shiftstats", "🧾", "#16A34A",
            T("Расширенные итоги смены", "Кеңейтилген смена жыйынтыктары", "Extended shift totals", "Genişletilmiş vardiya toplamları", "Kengaytirilgan smena yakunlari"),
            T("Возвраты, списания, расход и скидки по смене", "Смена боюнча кайтаруулар, чыгымдар жана арзандатуулар", "Returns, write-offs, expenses and discounts per shift", "Vardiya için iadeler, giderler ve indirimler", "Smena bo'yicha qaytarishlar, xarajatlar va chegirmalar"),
            // 2026-10-23, ТЗ «Маркетплейс» (П-1): часть цифр (возвраты, расход, скидки) берётся с сервера, когда он доступен (ShiftDetailsDialog) — «работает без интернета» убрано.
            T("В окне смены появляется ряд из 5 плиток: возвраты, списания, расход, оплата долгов и скидки (в том числе бонусами); нажатие открывает подробности. Возвраты, списания, расход и оплата долгов попадают и в X/Z-отчёт.",
              "Смена терезесинде 5 плиткадан турган сап пайда болот: кайтаруулар, эсептен чыгаруулар, чыгым, карыз төлөмдөрү жана арзандатуулар (бонус менен да); басканда толук маалымат ачылат. Кайтаруулар, эсептен чыгаруулар, чыгым жана карыз төлөмдөрү X/Z-отчётко да кирет.",
              "The shift window gets a row of 5 tiles: returns, write-offs, expenses, debt payments and discounts (including points); a click opens details. Returns, write-offs, expenses and debt payments also go into the X/Z report.",
              "Vardiya penceresine 5 kutucuk eklenir: iadeler, stok düşümleri, giderler, borç ödemeleri ve indirimler (puanlar dahil); tıklayınca ayrıntılar açılır. İadeler, düşümler, giderler ve borç ödemeleri X/Z raporuna da girer.",
              "Smena oynasida 5 ta plitka paydo bo'ladi: qaytarishlar, hisobdan chiqarishlar, xarajat, qarz to'lovlari va chegirmalar (bonuslar bilan ham); bosilganda tafsilotlar ochiladi. Qaytarishlar, hisobdan chiqarishlar, xarajat va qarz to'lovlari X/Z-hisobotga ham tushadi."),
            [T("Возвраты, списания, расход, оплата долгов, скидки", "Кайтаруулар, эсептен чыгаруулар, чыгымдар, карыз төлөмдөрү, арзандатуулар", "Returns, write-offs, expenses, debt payments, discounts", "İadeler, stok düşümleri, giderler, borç ödemeleri, indirimler", "Qaytarishlar, hisobdan chiqarishlar, xarajatlar, qarz to'lovlari, chegirmalar"),
             T("В окне смены, X/Z-отчёте и сводке закрытия", "Смена терезесинде, X/Z-отчётто жана жабуу жыйынтыгында", "In the shift window, the X/Z report and the closing summary", "Vardiya penceresinde, X/Z raporunda ve kapanış özetinde", "Smena oynasida, X/Z-hisobotda va yopilish hisobotida"),
             T("Учёт ведётся с версии 1.16.86; без связи показывается то, что записала эта касса", "Эсеп 1.16.86 версиясынан бери жүрөт; байланыш жок болсо, ушул касса жазганы көрсөтүлөт", "Tracked since version 1.16.86; without a connection, what this till recorded is shown", "Kayıt 1.16.86 sürümünden beri tutulur; bağlantı yokken bu kasanın kaydettikleri gösterilir", "Hisob 1.16.86 versiyasidan beri yuritiladi; aloqa bo'lmasa, shu kassa yozganlari ko'rsatiladi")],
            [T("Итоги открываются из меню кассы: «Смены» → выбрать смену", "Жыйынтыктар касса менюсунан ачылат: «Смена» → сменаны тандаңыз", "Totals open from the till menu: “Shifts” → select a shift", "Özet kasa menüsünden açılır: «Vardiyalar» → vardiyayı seçin", "Yakunlar kassa menyusidan ochiladi: «Smenalar» → smenani tanlang")],
            TariffGate.CanUseShiftAnalytics, start ? MarketplacePrice.ForPack("shiftstats") : null,
            openLabel: T("Открыть смены", "Сменаларды көрүү", "View shifts", "Vardiyaları aç", "Smenalar bo'limini ochish"),
            tags: [TagSales, TagAnalytics],
            statusText: start ? connected : inTariff, installedStatus: true,
            whatsNew: T("В Маркетплейсе с 22.09.2026", "Маркетплейсте 22.09.2026 тартып", "In the Marketplace since 22.09.2026", "Marketplace'te 22.09.2026'dan beri", "Marketpleysda 22.09.2026 dan beri"),
            isNew: true, related: ["telegram", "timesheet"],
            note: T("Учёт ведётся с версии 1.16.86 — у более старых смен в плитках «—». Без связи показывается то, что записала эта касса.",
                "Эсеп 1.16.86 версиясынан бери жүрөт — эски сменаларда плиткаларда «—». Байланыш жок болсо, ушул касса жазганы көрсөтүлөт.",
                "Tracked since version 1.16.86 — older shifts show “—” in the tiles. Without a connection, what this till recorded is shown.",
                "Kayıtlar 1.16.86 sürümünden beri tutuluyor — daha eski vardiyalarda kutucuklarda «—» görünür. Bağlantı yokken bu kasanın kaydettikleri gösterilir.",
                "Hisob 1.16.86 versiyasidan beri yuritiladi — eski smenalarda plitkalarda «—» bo'ladi. Aloqa bo'lmasa, shu kassa yozganlari ko'rsatiladi.")));

        // --- Языковой пакет (платный, сумма в коде не задана)
        {
            var unlocked = true; // 2026-12-11: языки бесплатны (LanguagePackGate.IsUnlocked всегда true)
            items.Add(Gated("language", "🌐", "#2563EB",
                T("Языковой пакет", "Тил пакети", "Language pack", "Dil paketi", "Til paketi"),
                T("English, Türkçe, O'zbekcha", "English, Türkçe, O'zbekcha", "English, Türkçe, O'zbekcha", "English, Türkçe, O'zbekcha", "English, Türkçe, O'zbekcha"),
                T("English, Türkçe, O'zbekcha — дополнительные языки интерфейса кассы. По умолчанию доступны русский и кыргызский. Все языки бесплатны на всех тарифах и выбираются в Настройки → Экран.",
                  "English, Türkçe, O'zbekcha — кассанын кошумча интерфейс тилдери. Демейки боюнча орусча жана кыргызча жеткиликтүү. Бардык тилдер бардык тарифтерде акысыз, Жөндөөлөр → Экран бөлүмүндө тандалат.",
                  "English, Türkçe, O'zbekcha — additional interface languages for the till. Russian and Kyrgyz are available by default. All languages are free on every plan and are chosen in Settings → Screen.",
                  "English, Türkçe, O'zbekcha — kasa arayüzü için ek diller. Varsayılan olarak Rusça ve Kırgızca kullanılabilir. Tüm diller her tarifede ücretsizdir ve Ayarlar → Ekran bölümünde seçilir.",
                  "English, Türkçe, O'zbekcha — kassa interfeysining qo'shimcha tillari. Standart holatda rus va qirg'iz tillari mavjud. Barcha tillar har qanday tarifda bepul va Sozlamalar → Ekran bo'limida tanlanadi."),
                [T("Три дополнительных языка интерфейса: английский, турецкий, узбекский", "Интерфейстин үч кошумча тили: англисче, түркчө, өзбекче", "Three extra interface languages: English, Turkish, Uzbek", "Üç ek arayüz dili: İngilizce, Türkçe, Özbekçe", "Interfeysning uchta qo'shimcha tili: inglizcha, turkcha, o'zbekcha"),
                 T("Словари встроены — скачивать ничего не нужно", "Сөздүктөр орнотулган — эч нерсе жүктөөнүн кереги жок", "Dictionaries are built in — nothing to download", "Sözlükler dahili — indirmeye gerek yok", "Lug'atlar o'rnatilgan — hech narsa yuklab olish shart emas"),
                 T("Языки включаются в Настройки → Экран", "Тилдер Жөндөөлөр → Экран бөлүмүндө күйгүзүлөт", "Languages are selected in Settings → Screen", "Diller Ayarlar → Ekran'da seçilir", "Tillar Sozlamalar → Ekran bo'limida tanlanadi")],
                [T("Русский и кыргызский доступны всегда", "Орус жана кыргыз тили дайыма жеткиликтүү", "Russian and Kyrgyz are always available", "Rusça ve Kırgızca her zaman kullanılabilir", "Rus va qirg'iz tillari doim mavjud")],
                unlocked, null, openLabel: null, // 2026-12-11 (решение владельца): языки бесплатны на всех тарифах — без пометки цены
                hint: T("Языки появились в Настройки → Экран.", "Тилдер Жөндөөлөр → Экран бөлүмүндө пайда болду.", "The languages are now in Settings → Screen.", "Diller Ayarlar → Ekran bölümünde göründü.", "Tillar Sozlamalar → Ekran bo'limida paydo bo'ldi."),
                tags: [TagLook, T("Языки", "Тилдер", "Languages", "Diller", "Tillar")],
                statusText: T("Бесплатно на всех тарифах", "Бардык тарифтерде акысыз", "Free on every plan", "Her tarifede ücretsiz", "Har qanday tarifda bepul"), installedStatus: true,
                whatsNew: T("В Маркетплейсе с 07.09.2026", "Маркетплейсте 07.09.2026 тартып", "In the Marketplace since 07.09.2026", "Marketplace'te 07.09.2026'dan beri", "Marketpleysda 07.09.2026 dan beri"),
                related: ["nurmarket"]));
        }

        // --- SMS (скоро)
        items.Add(new MarketplaceItem
        {
            Id = "sms",
            Kind = MarketplaceKind.Feature,
            Title = T("SMS-уведомления клиентам", "Кардарларга SMS-билдирмелер", "SMS notifications for customers", "Müşterilere SMS bildirimleri", "Mijozlarga SMS-xabarnomalar"),
            ShortDescription = T("Статус заказа и акции — по SMS", "Заказдын статусу жана акциялар — SMS аркылуу", "Order status and promotions by SMS", "Sipariş durumu ve kampanyalar SMS ile", "Buyurtma holati va aksiyalar — SMS orqali"),
            LongDescription = T("Автоматические уведомления о статусе заказа и акциях.", "Заказдын статусу жана акциялар жөнүндө автоматтык билдирмелер.", "Automatic notifications about order status and promotions.", "Sipariş durumu ve kampanyalar hakkında otomatik bildirimler.", "Buyurtma holati va aksiyalar haqida avtomatik xabarnomalar."),
            IconGlyph = "💬",
            IconColor = "#0EA5E9",
            Status = MarketplaceStatus.ComingSoon,
            Version = "",
            Tags = [T("Клиенты", "Кардарлар", "Customers", "Müşteriler", "Mijozlar")],
            Features =
            [
                T("Уведомление клиента о статусе заказа", "Кардарга заказдын статусу жөнүндө билдирме", "Notify the customer about the order status", "Müşteriye sipariş durumu bildirimi", "Mijozga buyurtma holati haqida xabar"),
                T("Рассылка об акциях", "Акциялар жөнүндө жиберүү", "Promotion mailings", "Kampanya gönderimleri", "Aksiyalar haqida xabar yuborish"),
            ],
            Requirements = [T("Функция в разработке — дата выхода и цена пока не объявлены", "Функция иштелип жатат — чыгуу күнү жана баасы азырынча жарыяланган жок", "In development — release date and price are not announced yet", "Geliştirme aşamasında — çıkış tarihi ve fiyat henüz açıklanmadı", "Ishlab chiqilmoqda — chiqish sanasi va narxi hali e'lon qilinmagan")],
            RelatedIds = ["loyalty", "telegram"],
        });

        // --- Пакеты «Стандарта» на «Старте»
        if (start)
        {
            foreach (var (slug, title, description) in MarketplaceView.StandardPacks())
            {
                var has = TariffGate.HasPack(slug);
                items.Add(Gated("pack:" + slug, "🧩", "#7C3AED", title, description, description,
                    // 2026-10-23, ТЗ «Маркетплейс» (П-1, 5.14): «Что откроется» — по разделам пакета; общая плашка — что пакетами не открывается.
                    MarketplaceContent.PackFeatures(slug),
                    [!TariffGate.IsStartTariff
                        ? T("Тарифы «Своё» и «Мини» (на «Стандарте» всё это уже входит в тариф)", "«Өзүмдүкү» жана «Мини» тарифтери («Стандарт» тарифинде мунун баары кирет)", "“Custom” and “Mini” plans (all of this is already in “Standard”)", "«Özel» ve «Mini» tarifeleri («Standart»'ta bunların hepsi dahildir)", "«O'zimniki» va «Mini» tariflari («Standart» tarifida bularning hammasi kiradi)")
                        : T("Тариф «Старт» (на «Стандарте» всё это уже входит в тариф)", "«Старт» тарифи («Стандарт» тарифинде мунун баары кирет)", "“Start” plan (all of this is already in “Standard”)", "«Start» tarifesi («Standart»'ta bunların hepsi dahildir)", "«Start» tarifi («Standart» tarifida bularning hammasi kiradi)")],
                    has, MarketplacePrice.ForPack(slug), openLabel: null,
                    hint: T("Подключено — разделы в меню.", "Туташтырылды — бөлүмдөр менюда.", "Connected — the sections are in the menu.", "Bağlandı — bölümler menüde.", "Ulandi — bo'limlar menyuda."),
                    tags: [T("Пакет «Стандарта»", "«Стандарт» пакети", "“Standard” pack", "«Standart» paketi", "«Standart» paketi")],
                    statusText: connected, installedStatus: true,
                    whatsNew: T("В Маркетплейсе с 05.10.2026", "Маркетплейсте 05.10.2026 тартып", "In the Marketplace since 05.10.2026", "Marketplace'te 05.10.2026'dan beri", "Marketpleysda 05.10.2026 dan beri"),
                    related: [], kind: MarketplaceKind.Service, note: MarketplaceContent.PackNote()));
            }
        }

        // ------------------------------------------------------------------ виды кассы
        var currentLayout = KassaLayouts.Normalize(prefs.MainLayoutMode);
        var layoutColors = new Dictionary<string, string>
        {
            [KassaLayouts.Standard] = "#FFB208", [KassaLayouts.Table] = "#2563EB", [KassaLayouts.Cards] = "#16A34A",
            [KassaLayouts.Minimal] = "#0D9488", [KassaLayouts.Pro] = "#7C3AED", [KassaLayouts.OneC] = "#F97316",
        };
        foreach (var option in KassaLayouts.All)
        {
            var id = option.Id;
            var isCurrent = id == currentLayout;
            var label = option.Label();
            var oneCExtra = id == KassaLayouts.OneC
                ? T("Товар добавляется только сканером или из избранного.", "Товар сканер же тандалмалар аркылуу гана кошулат.", "Products are added by scanner or from favorites only.", "Ürün yalnızca barkod okuyucu veya favorilerle eklenir.", "Mahsulot faqat skaner yoki sevimlilar orqali qo'shiladi.")
                : "";
            items.Add(new MarketplaceItem
            {
                Id = "layout:" + id,
                Kind = MarketplaceKind.Layout,
                Title = id == KassaLayouts.OneC ? T("Интерфейс кассира 1С", "1С кассир интерфейси", "1C cashier interface", "1C kasiyer arayüzü", "1C kassir interfeysi") : label,
                ShortDescription = ShortLayout(id),
                LongDescription = option.Description(),
                IconGlyph = "🖥",
                IconColor = layoutColors.GetValueOrDefault(id, "#FFB208"),
                Status = isCurrent ? MarketplaceStatus.Installed : MarketplaceStatus.Available,
                StatusText = isCurrent ? T("Выбран", "Тандалган", "Selected", "Seçili", "Tanlangan") : "",
                Version = AppVersion,
                Tags = [TagLook, T("Вид кассы", "Касса көрүнүшү", "Till layout", "Kasa görünümü", "Kassa ko'rinishi")],
                Features =
                [
                    T("Применяется мгновенно, без перезапуска", "Дароо колдонулат, кайра ачуунун кереги жок", "Applies instantly, no restart", "Anında uygulanır, yeniden başlatma gerekmez", "Darhol qo'llanadi, qayta ishga tushirish shart emas"),
                    T("Второй экран покупателя меняется вместе с видом кассы", "Сатып алуучунун экинчи экраны кассанын көрүнүшү менен бирге өзгөрөт", "The customer's second screen changes together with the layout", "Müşterinin ikinci ekranı görünümle birlikte değişir", "Xaridorning ikkinchi ekrani ko'rinish bilan birga o'zgaradi"),
                    T("Вернуться к другому виду можно в любой момент: здесь или в Настройки → Экран", "Башка көрүнүшкө каалаган убакта кайтууга болот: бул жерде же Жөндөөлөр → Экран", "Switch back any time: here or in Settings → Screen", "İstediğiniz zaman geri dönebilirsiniz: burada veya Ayarlar → Ekran", "Istalgan vaqtda qaytish mumkin: shu yerda yoki Sozlamalar → Ekran"),
                ],
                Requirements = oneCExtra == "" ? [] : [oneCExtra],
                WhatsNew = id is KassaLayouts.Standard or KassaLayouts.OneC ? "" : T("В Маркетплейсе с 28.09.2026", "Маркетплейсте 28.09.2026 тартып", "In the Marketplace since 28.09.2026", "Marketplace'te 28.09.2026'dan beri", "Marketpleysda 28.09.2026 dan beri"),
                IsNew = id is not (KassaLayouts.Standard or KassaLayouts.OneC),
                IsFeatured = id == KassaLayouts.Cards,
                Primary = isCurrent
                    ? new MarketplaceAction(T("Выбран", "Тандалган", "Selected", "Seçili", "Tanlangan"), () => { }, false)
                    : new MarketplaceAction(T("Применить вид", "Көрүнүштү колдонуу", "Apply layout", "Görünümü uygula", "Ko'rinishni qo'llash"), () => _run("layout:" + id)),
                IconVisual = size => new Viewbox
                {
                    Width = size - 10,
                    Height = size - 10,
                    Stretch = Stretch.Uniform,
                    Child = KassaLayouts.BuildPreview(id, 220, 132),
                },
                HeroVisual = () => MarketplaceLookPreview.LayoutHero(id),
                RelatedIds = KassaLayouts.All.Where(o => o.Id != id).Take(3).Select(o => "layout:" + o.Id).Append("customerdisplay").ToList(),
            });
        }

        // --- Экран покупателя (редактор)
        items.Add(new MarketplaceItem
        {
            Id = "customerdisplay",
            Kind = MarketplaceKind.Layout,
            Title = T("Экран покупателя", "Сатып алуучунун экраны", "Customer display", "Müşteri ekranı", "Xaridor ekrani"),
            ShortDescription = T("Второй экран: надписи, цвета, что показывать", "Экинчи экран: жазуулар, түстөр, эмнени көрсөтүү", "Second screen: captions, colors, what to show", "İkinci ekran: yazılar, renkler, ne gösterilecek", "Ikkinchi ekran: yozuvlar, ranglar, nimani ko'rsatish"),
            LongDescription = CustomerDisplayText(),
            IconGlyph = "🖥",
            IconColor = "#0D9488",
            Status = MarketplaceStatus.Available,
            Version = AppVersion,
            Tags = [TagLook, TagSales],
            Features =
            [
                T("Живой предпросмотр экрана в нынешнем виде", "Экрандын азыркы көрүнүшүнүн түз алдын ала көрүнүшү", "A live preview of the screen as it looks now", "Ekranın şu anki halinin canlı önizlemesi", "Ekranning hozirgi ko'rinishining jonli ko'rinishi"),
                T("Надписи, цвета и состав показываемых данных — в редакторе", "Жазуулар, түстөр жана көрсөтүлүүчү маалыматтар — редактордо", "Captions, colors and what data to show — in the editor", "Yazılar, renkler ve gösterilecek veriler — düzenleyicide", "Yozuvlar, ranglar va ko'rsatiladigan ma'lumotlar — muharrirda"),
            ],
            Requirements = [T("Второй монитор для экрана покупателя (предпросмотр есть и без него)", "Сатып алуучунун экраны үчүн экинчи монитор (алдын ала көрүү андан тышкары да бар)", "A second monitor for the customer display (the preview works without it)", "Müşteri ekranı için ikinci monitör (önizleme onsuz da çalışır)", "Xaridor ekrani uchun ikkinchi monitor (ko'rinish usiz ham ishlaydi)")],
            Primary = new MarketplaceAction(T("Открыть редактор экрана покупателя", "Сатып алуучунун экраны редакторун ачуу", "Open the customer display editor", "Müşteri ekranı düzenleyicisini aç", "Xaridor ekrani muharririni ochish"), () => _run("customerdisplay")),
            HeroVisual = MarketplaceLookPreview.CustomerDisplayHero,
            RelatedIds = KassaLayouts.All.Take(3).Select(o => "layout:" + o.Id).ToList(),
        });

        // ------------------------------------------------------------------ темы
        var dark = prefs.DarkTheme;
        var currentTheme = AppliedThemeId(AccentThemeService.Normalize(prefs.AccentTheme),
            AccentThemeService.AvailableThemes.Select(t => t.Id));
        // 2026-10-24 (приёмка, ПР-2): пояснение про «программу владельца» — только в программе владельца; в кассе оно лишнее.
        var themeNote = !AppMode.IsOwner ? "" : T("Тема программы владельца и тема кассы выбираются отдельно: отметка «Выбрана» относится к той программе, в которой вы сейчас. Чтобы сменить тему кассы, откройте этот раздел в самой кассе.",
            "Ээсинин программасынын темасы жана кассанын темасы өзүнчө тандалат: «Тандалган» белгиси азыр өзүңүз турган программага тиешелүү. Кассанын темасын өзгөртүү үчүн бул бөлүмдү кассанын өзүндө ачыңыз.",
            "The owner app theme and the till theme are chosen separately: the “Selected” mark refers to the program you are in now. To change the till theme, open this section in the till itself.",
            "Sahip programının teması ile kasanın teması ayrı seçilir: «Seçili» işareti şu an içinde olduğunuz programa aittir. Kasa temasını değiştirmek için bu bölümü kasanın kendisinde açın.",
            "Egasi dasturi mavzusi va kassa mavzusi alohida tanlanadi: «Tanlangan» belgisi hozir turgan dasturingizga tegishli. Kassa mavzusini o'zgartirish uchun bu bo'limni kassaning o'zida oching.");
        // 2026-10-27 (аудит редакторов, В-5): своя тема выбрана, а на этой кассе её нет (создана на другом компьютере) — раньше молча включалась «Классическая».
        if (AccentThemeService.MissingCustomThemeId is not null)
            themeNote = (themeNote.Length > 0 ? themeNote + " " : "") + T("⚠ Выбранной в настройках своей темы нет на этой кассе (она создана на другом компьютере), поэтому показана «Классическая». Перенесите тему файлом: «Редактор тем» → «Экспорт» на той кассе и «Импорт» здесь.",
                "⚠ Жөндөөдө тандалган өз тема бул кассада жок (башка компьютерде түзүлгөн), ошондуктан «Классикалык» көрсөтүлдү. Темаңызды файл менен которуңуз: «Темалар редактору» → ал кассада «Экспорт», бул жерде «Импорт».",
                "⚠ The custom theme chosen in the settings is not on this till (it was created on another computer), so “Classic” is shown. Move the theme with a file: “Theme editor” → “Export” on that till and “Import” here.",
                "⚠ Ayarlarda seçilen özel tema bu kasada yok (başka bir bilgisayarda oluşturulmuş), bu yüzden «Klasik» gösteriliyor. Temayı dosyayla taşıyın: «Tema düzenleyici» → o kasada «Dışa aktar», burada «İçe aktar».",
                "⚠ Sozlamalarda tanlangan o'z mavzusi bu kassada yo'q (boshqa kompyuterda yaratilgan), shuning uchun «Klassik» ko'rsatilmoqda. Mavzuni fayl bilan ko'chiring: «Mavzu muharriri» → u kassada «Eksport», bu yerda «Import».");
        var selectedText = T("Выбрана", "Тандалган", "Selected", "Seçili", "Tanlangan");
        var themeIds = AccentThemeService.AvailableThemes.Select(t => t.Id).ToList();

        foreach (var theme in AccentThemeService.AvailableThemes)
            items.Add(ThemeItem(theme.Id, theme.Label, theme.Description, false, theme.Id == currentTheme, themeNote, selectedText, dark,
                related: themeIds.Where(i => i != theme.Id).Take(4).Select(i => "theme:" + i).Append("themeeditor").ToList()));

        foreach (var custom in CustomThemeStore.All)
        {
            if (MarketplaceServerThemes.IsServerCustomTheme(custom.Id))
                continue; // 2026-11-06: тема поставлена с сайта — у неё своя карточка «servertheme:…» (Установлено/Обновить/Удалить)
            items.Add(ThemeItem(custom.Id, custom.Name,
                T("Своя тема. Изменить — кнопка «Редактор тем».", "Өз темаңыз. Өзгөртүү — «Темалар редактору» баскычы.", "Your own theme. To change it, use the “Theme editor” button.", "Kendi temanız. Değiştirmek için «Tema düzenleyici» düğmesi.", "O'z mavzuingiz. O'zgartirish — «Mavzu muharriri» tugmasi."),
                true, string.Equals(custom.Id, currentTheme, StringComparison.OrdinalIgnoreCase), themeNote, selectedText, dark,
                related: ["themeeditor"]));
        }

        items.Add(new MarketplaceItem
        {
            Id = "themeeditor",
            Kind = MarketplaceKind.Theme,
            Title = T("Редактор тем", "Темалар редактору", "Theme editor", "Tema düzenleyici", "Mavzu muharriri"),
            ShortDescription = T("Создайте свою тему на основе любой", "Каалаган тема негизинде өз темаңызды түзүңүз", "Create your own theme from any other", "Herhangi birinden kendi temanızı oluşturun", "Istalganidan o'z mavzuingizni yarating"),
            // 2026-10-23, ТЗ «Маркетплейс» (П-1): в редакторе меняется размер шрифта (12–18 px), а не сам шрифт (CustomThemeStore).
            LongDescription = T("Своя тема на основе любой встроенной: 9 цветов отдельно для светлого и тёмного варианта, скругление углов 0–24 px и размер шрифта 12–18 px. Темы можно копировать, удалять и переносить файлом.",
                "Каалаган орнотулган тема негизинде өз темаңыз: ачык жана караңгы вариант үчүн өзүнчө 9 түс, бурчтардын тегеректиги 0–24 px жана шрифттин өлчөмү 12–18 px. Темаларды көчүрүүгө, өчүрүүгө жана файл менен которууга болот.",
                "Your own theme based on any built-in one: 9 colors for light and dark separately, corner rounding 0–24 px and font size 12–18 px. Themes can be copied, deleted and moved as a file.",
                "Herhangi bir yerleşik temaya dayalı kendi temanız: açık ve koyu için ayrı 9 renk, köşe yuvarlaklığı 0–24 px ve yazı boyutu 12–18 px. Temalar kopyalanabilir, silinebilir ve dosyayla taşınabilir.",
                "Istalgan o'rnatilgan mavzu asosida o'z mavzuingiz: yorug' va qorong'i uchun alohida 9 rang, burchak yumaloqligi 0–24 px va shrift o'lchami 12–18 px. Mavzularni nusxalash, o'chirish va fayl bilan ko'chirish mumkin."),
            IconGlyph = "🎨",
            IconColor = "#DB2777",
            Status = MarketplaceStatus.Available,
            Version = AppVersion,
            Tags = [TagLook],
            Features =
            [
                T("Цвета, скругление и размер шрифта на основе любой темы", "Каалаган темага негизделген түстөр, тегеректик жана шрифттин өлчөмү", "Colors, rounding and font size based on any theme", "Herhangi bir temaya dayalı renkler, yuvarlaklık ve yazı boyutu", "Istalgan mavzu asosidagi ranglar, yumaloqlik va shrift o'lchami"),
                T("Свои темы появляются среди тем с пометкой «Своя»", "Өз темаларыңыз темалардын арасында «Өзүңүздүкү» белгиси менен чыгат", "Your themes appear among the themes marked “Custom”", "Kendi temalarınız «Özel» etiketiyle temaların arasında görünür", "O'z mavzularingiz «O'zingizniki» belgisi bilan mavzular orasida paydo bo'ladi"),
            ],
            WhatsNew = T("В Маркетплейсе с 28.09.2026", "Маркетплейсте 28.09.2026 тартып", "In the Marketplace since 28.09.2026", "Marketplace'te 28.09.2026'dan beri", "Marketpleysda 28.09.2026 dan beri"),
            IsNew = true,
            Primary = new MarketplaceAction(T("Открыть редактор тем", "Темалар редакторун ачуу", "Open the theme editor", "Tema düzenleyiciyi aç", "Mavzu muharririni ochish"), () => _run("themeeditor")),
            RelatedIds = themeIds.Take(4).Select(i => "theme:" + i).ToList(),
        });

        MarketplaceSiteThemes.Append(items, _run); // 2026-10-27: темы сайта (в т.ч. 10 тем одежды) — ТЗ «Сайт», С-3
        MarketplaceServerThemes.Append(items, _run); // 2026-11-06: темы и виды кассы с сервера (покупка на сайте) — только при признаке marketplace_themes
        MarketplaceModules.Append(items, _run, AppVersion); // 2026-11-21: общие карточки «Модуль» для модулей сервера без своей карточки (только при ответе сервера)
        MarketplaceFuncModules.Append(items, _run, AppVersion); // 2026-12-07: платные модули-функции (GET users/func-modules/) — только при ответе сервера
        MarketplaceFeatureCards.Append(items, _run, AppVersion); // 2026-11-26: функции без модуля сервера (бот-продавец, торг бота, ЭСФ, онлайн-ККМ, рассылки, 1С, QR…) — с описанием и демонстрацией
        MarketplaceToolCards.Append(items, _run, AppVersion); // 2026-12-11: бывшие «Доп. функции» (итог дня, загрузка из файла, калькуляция, «Удалено из чека», заказы и настройки витрины) — каждая своей плиткой
        // 2026-12-11 (решение владельца): старые карточки, которые дублируют новые модули-функции, убраны; доступ по старому ключу (TariffGate / UserPreferences.*Unlocked) остаётся.
        items.RemoveAll(i => RetiredCards.Contains(i.Id));
        MarketplaceContent.Enrich(items); // 2026-10-23: группы и (позже) контент страницы «подробно» — отдельным файлом
        MarketplaceStartPlan.Apply(items, _run); // 2026-12-11: «Старт», «Мини», «Своё»: без «Бесплатно / Входит в программу / Доступно / Входит в тариф» у небазовых, цена только с сервера
        MarketplaceStartPlan.ForCashier(items); // 2026-12-13 (аудит 13.12, С-8): кассиру вместо «Подключить» — «Обратитесь к владельцу»
        LimitNewBadges(items);
        return items;
    }

    /// <summary>2026-12-18 («бейдж НОВОЕ почти на каждой плитке — шум»): признак IsNew ставили вручную при создании карточек, и «новым» стали почти все виды кассы, темы сайта и десяток функций.
    /// Теперь метка остаётся не более чем у <see cref="MaxNewBadges"/> самых свежих: по дате из «В Маркетплейсе с дд.мм.гггг» (свежее — раньше), без даты — по порядку каталога (позже — свежее); остальным IsNew = false.</summary>
    internal const int MaxNewBadges = 6;

    internal static void LimitNewBadges(IList<MarketplaceItem> items)
    {
        var fresh = new List<(MarketplaceItem Item, DateTime Date, int Index)>();
        for (var i = 0; i < items.Count; i++)
            if (items[i].IsNew)
                fresh.Add((items[i], WhatsNewDate(items[i].WhatsNew), i));
        if (fresh.Count <= MaxNewBadges)
            return;
        var keep = fresh.OrderByDescending(f => f.Date).ThenByDescending(f => f.Index).Take(MaxNewBadges).Select(f => f.Item).ToHashSet();
        foreach (var f in fresh)
            if (!keep.Contains(f.Item))
                f.Item.IsNew = false;
    }

    private static DateTime WhatsNewDate(string whatsNew)
    {
        var m = System.Text.RegularExpressions.Regex.Match(whatsNew ?? "", @"\b(\d{2})\.(\d{2})\.(\d{4})\b");
        return m.Success && DateTime.TryParseExact(m.Value, "dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : DateTime.MinValue;
    }

    // ------------------------------------------------------------------ сборка элементов

    /// <summary>Функция, которую открывает серийный ключ. Разблокирована — главное действие «Открыть…» (если есть);
    /// нет — «Активировать — N сом». installedStatus: считать «Установлено» когда разблокирована.</summary>
    private MarketplaceItem Gated(string id, string glyph, string color, string title, string shortD, string longD,
        string[] features, string[] requirements, bool unlocked, MarketplacePrice? price, string? openLabel,
        string hint = "", string[]? tags = null, string statusText = "", bool installedStatus = false, string whatsNew = "",
        bool featured = false, bool isNew = false, string? inline = null, string[]? related = null,
        MarketplaceKind kind = MarketplaceKind.Feature, string note = "",
        bool module = false, string? primaryCommand = null, MarketplaceAction[]? secondary = null)
    {
        var slug = id;
        // 2026-12-03 (решение владельца: «в Стандарте открыть всё»): открытое тарифом — «Входит в ваш тариф», без цены, «Куплено» и «Подключено» (одно место для всех таких плиток).
        var byPlan = !module && ServerAddons.IncludedByPlan(id);
        if (byPlan)
        {
            unlocked = true;
            price = null;
            statusText = TariffGate.IncludedInPlanText;
            installedStatus = true;
        }
        // 2026-10-31 (ТЗ Умара): включено сервером без ключа — «Подключено» (функции, входящие в тариф «Стандарт», остаются «Входит в тариф»).
        var byServer = !module && !byPlan && unlocked && ServerAddons.IsServerOnly(id) && !TariffGate.AllIncludedInPlan && !(id is "export" or "telegram" or "shiftstats" && !TariffGate.PaidOnlyIfBought)
            && !(id == "scales" && TariffGate.ScalesIncludedInPlan); // 2026-11-30 (задача I): весы на «Стандарте» — «Входит в ваш тариф», а не «Подключено»
        if (byServer)
        {
            statusText = T("Подключено", "Туташтырылды", "Connected", "Bağlandı", "Ulandi");
            // 2026-11-13 (сервер «ev1311», addons.source): «Подключено · по ключу / пробный период / включено поддержкой»; неизвестный источник — без подписи.
            if (ServerAddons.SourceLabel(ServerAddons.GrantedSource(id)) is { Length: > 0 } sourceLabel)
                statusText += " · " + sourceLabel;
        }
        MarketplaceAction? primary;
        if (unlocked)
            primary = openLabel is null ? null : new MarketplaceAction(openLabel, () => _run(primaryCommand ?? "open:" + slug), OwnerOnly: primaryCommand?.StartsWith("module-on:", StringComparison.Ordinal) == true); // 2026-11-21: primaryCommand — «module-on:id» у выключенного модуля сервера
        else
            // 2026-10-23, ТЗ «Маркетплейс» (П-1): подпись кнопки — просто «Активировать» (без замка-эмодзи и без цены: цену показывает
            // страница рядом с кнопкой, значок замка рисует сама страница при Status == Paid).
            primary = new MarketplaceAction(
                T("Активировать", "Активдештирүү", "Activate", "Etkinleştir", "Faollashtirish"),
                () => _run("unlock:" + slug));

        MarketplaceStatus status;
        if (!unlocked)
            status = MarketplaceStatus.Paid;
        else
            // 2026-10-24 (приёмка, ПР-2): купленная платная функция без своей подписи (аналитика, ценники, этикетка, табель) — «Куплено»,
            // а не «Доступно» с ценой: иначе плитка рисовала цену, а страница не писала «Куплено» (риск второй оплаты).
            // Голос/лояльность/языковой пакет/тарифные (свой statusText) не меняются.
            status = installedStatus || (price != null && statusText.Length == 0) ? MarketplaceStatus.Installed : MarketplaceStatus.Available;

        return new MarketplaceItem
        {
            Id = id,
            Kind = kind,
            Title = title,
            ShortDescription = shortD,
            LongDescription = longD,
            // 2026-10-23: note — пояснение, которое видно всегда (hint — только после активации).
            Note = unlocked ? (hint + (hint.Length > 0 && note.Length > 0 ? " " : "") + note) : note,
            IconGlyph = glyph,
            IconColor = color,
            Price = price,
            Status = status,
            StatusText = unlocked
                ? (statusText.Length == 0 && price != null
                    ? T("Куплено", "Сатып алынган", "Purchased", "Satın alındı", "Sotib olingan") // 2026-10-24 (приёмка, ПР-2)
                    : statusText)
                : "",
            Version = AppVersion,
            Tags = tags ?? [],
            Features = features,
            Requirements = requirements,
            WhatsNew = whatsNew,
            IsFeatured = featured,
            IsNew = isNew,
            Primary = primary,
            RelatedIds = related ?? [],
            InlineControlId = inline,
            ConnectedByServer = byServer,
            IsModule = module,
            // 2026-10-31 (ТЗ Умара): у платной функции без ключа и без включения на сервере — «Подключить» (заявка в поддержку) рядом с вводом ключа.
            Secondary = secondary is not null ? secondary : !unlocked && kind == MarketplaceKind.Feature && Array.IndexOf(ServerAddons.Slugs, id) >= 0
                ? [new MarketplaceAction(T("Подключить", "Туташтыруу", "Connect", "Bağla", "Ulash"), () => _run("request:" + slug)),
                   // 2026-11-06: купить можно и на сайте — вернётесь в программу, и покупка подхватится сама
                   new MarketplaceAction(T("Купить на сайте", "Сайттан сатып алуу", "Buy on the website", "Web sitesinden satın al", "Saytdan sotib olish"), () => _run("web:" + ServerAddons.CodePrefix + slug))]
                : [],
            ActionHint = !unlocked && kind == MarketplaceKind.Feature && Array.IndexOf(ServerAddons.Slugs, id) >= 0
                ? T("Оплата пока через поддержку: оставьте заявку — перезвоним, примем оплату и включим функцию",
                    "Төлөм азырынча колдоо кызматы аркылуу: өтүнмө калтырыңыз — чалабыз, төлөмдү кабыл алабыз жана функцияны иштетебиз",
                    "Payment is through support for now: leave a request — we will call you, take the payment and turn the feature on",
                    "Ödeme şimdilik destek üzerinden: talep bırakın — sizi arayıp ödemeyi alır ve özelliği açarız",
                    "To'lov hozircha qo'llab-quvvatlash orqali: ariza qoldiring — qo'ng'iroq qilamiz, to'lovni qabul qilamiz va funksiyani yoqamiz")
                : "",
        };
    }

    private MarketplaceItem ThemeItem(string themeId, string label, string description, bool custom, bool isCurrent,
        string note, string selectedText, bool dark, IReadOnlyList<string> related)
    {
        var hex = AccentThemeService.GetAccentHex(themeId) ?? "#FFB208";
        // 2026-10-27 (аудит редакторов, В-7): команда несёт id темы — редактор открывает именно её, а не применённую или первую.
        var secondary = custom
            ? new[] { new MarketplaceAction(T("Изменить в редакторе", "Редактордо өзгөртүү", "Edit in the editor", "Düzenleyicide değiştir", "Muharrirda o'zgartirish"), () => _run("themeeditor:" + themeId)) }
            : Array.Empty<MarketplaceAction>();
        // 2026-10-27 (аудит редакторов, В-8): у своей темы с нечитаемыми цветами — пометка на плитке; применить её можно только через «Всё равно применить».
        var unreadable = custom && CustomThemeStore.Find(themeId) is { } customDef && AccentThemeService.CheckContrastBoth(customDef).Count > 0;
        return new MarketplaceItem
        {
            Id = "theme:" + themeId,
            Kind = MarketplaceKind.Theme,
            Title = label,
            ShortDescription = custom
                ? T("Своя тема", "Өз тема", "Custom theme", "Özel tema", "O'z mavzu") + (unreadable ? " · " + T("⚠ плохо читается", "⚠ начар окулат", "⚠ hard to read", "⚠ zor okunuyor", "⚠ yomon o'qiladi") : "")
                : ShortTheme(description),
            LongDescription = description,
            IconGlyph = "🎨",
            IconColor = hex,
            Status = isCurrent ? MarketplaceStatus.Installed : MarketplaceStatus.Available,
            StatusText = isCurrent ? selectedText : "",
            Version = AppVersion,
            Tags = [TagLook, custom ? T("Своя", "Өзүңүздүкү", "Custom", "Özel", "O'zingizniki") : T("Тема", "Тема", "Theme", "Tema", "Mavzu")],
            Features =
            [
                T("Меняет цвета, форму кнопок и карточек, шрифт и фон окон сразу во всей программе", "Түстөрдү, баскычтардын жана карточкалардын формасын, шрифтти жана терезелердин фонун бүт программада бирдей өзгөртөт", "Changes colors, button and card shapes, font and window backgrounds across the whole program at once", "Renkleri, düğme ve kart şekillerini, yazı tipini ve pencere arka planını tüm programda bir anda değiştirir", "Ranglarni, tugma va kartochkalar shaklini, shriftni va oyna fonini butun dasturda birdan o'zgartiradi"),
                T("Есть светлый и тёмный вариант — переключатель «Тема» в шапке", "Ачык жана караңгы варианты бар — үстүндөгү «Тема» которгучу", "Has a light and a dark variant — the “Theme” switch in the header", "Açık ve koyu varyantı vardır — üstteki «Tema» anahtarı", "Yorug' va qorong'i varianti bor — tepadagi «Mavzu» almashtirgichi"),
                T("Применяется одним нажатием, без перезапуска", "Бир басуу менен колдонулат, кайра ачуунун кереги жок", "Applies in one click, no restart", "Tek tıkla uygulanır, yeniden başlatma gerekmez", "Bir bosish bilan qo'llanadi, qayta ishga tushirish shart emas"),
            ],
            Note = note,
            WhatsNew = themeId == "nurmarket" ? T("Фирменная тема NUR CRM — с 22.10.2026", "NUR CRM фирмалык темасы — 22.10.2026 тартып", "The NUR CRM brand theme — since 22.10.2026", "NUR CRM kurumsal teması — 22.10.2026'dan beri", "NUR CRM firma mavzusi — 22.10.2026 dan beri") : "",
            IsNew = themeId == "nurmarket",
            IsFeatured = themeId is "nurmarket" or "classic",
            Primary = isCurrent
                ? new MarketplaceAction(selectedText, () => { }, false)
                : new MarketplaceAction(T("Применить тему", "Теманы колдонуу", "Apply theme", "Temayı uygula", "Mavzuni qo'llash"), () => _run("theme:" + themeId)),
            Secondary = secondary,
            IconVisual = size => MarketplaceLookPreview.ThemePreview(themeId, dark, size - 8, size - 8, false),
            HeroVisual = () => custom ? MarketplaceLookPreview.CustomThemeHero(themeId, dark) : MarketplaceLookPreview.ThemeHero(themeId, dark),
            RelatedIds = related,
        };
    }

    private static string ShortTheme(string description)
    {
        // Первая фраза описания темы — короткая строка для плитки.
        var cut = description.IndexOfAny(['.', '—', ':']);
        var text = cut > 8 ? description[..cut] : description;
        return text.Length > 60 ? text[..57].TrimEnd() + "…" : text.Trim();
    }

    private static string ShortLayout(string id) => id switch
    {
        KassaLayouts.Standard => T("Каталог слева, чек справа", "Сол жакта каталог, оң жакта чек", "Catalog on the left, receipt on the right", "Solda katalog, sağda fiş", "Chapda katalog, o'ngda chek"),
        KassaLayouts.Table => T("Плотная таблица чека, для клавиатуры", "Чектин тыгыз таблицасы, баскычтоп үчүн", "A dense receipt table, for the keyboard", "Sık fiş tablosu, klavye için", "Chekning zich jadvali, klaviatura uchun"),
        KassaLayouts.Cards => T("Светлые карточки и зелёная «Оплатить»", "Жарык карточкалар жана жашыл «Төлөө»", "Light cards and a green “Pay”", "Aydınlık kartlar ve yeşil «Öde»", "Yorug' kartochkalar va yashil «To'lash»"),
        KassaLayouts.Minimal => T("Много воздуха, крупные плитки", "Көп бош орун, чоң плиткалар", "Lots of space, large tiles", "Bol boşluk, büyük karolar", "Ko'p bo'sh joy, katta plitkalar"),
        KassaLayouts.Pro => T("Боковая панель и крупный поиск", "Каптал панель жана чоң издөө", "A side rail and a large search", "Yan menü ve büyük arama", "Yon panel va katta qidiruv"),
        KassaLayouts.OneC => T("Как «Рабочее место кассира» 1С", "1С «Кассирдин жумуш орду» сыяктуу", "Like the 1C “Cashier workplace”", "1C «Kasiyer çalışma yeri» gibi", "1C «Kassir ish joyi» kabi"),
        _ => "",
    };

    /// <summary>Та же проверка, что была в галерее тем: «Выбрана» — на теме, цвета которой реально включены сейчас.</summary>
    private static string AppliedThemeId(string saved, IEnumerable<string> builtInIds) => MarketplaceView.AppliedThemeId(saved, builtInIds);

    private static string CustomerDisplayText()
    {
        try
        {
            var settings = UserPreferences.Instance.CustomerDisplay;
            var effective = NurMarketKassa.AvaloniaHost.ViewModels.CustomerDisplayViewModel.ResolveStyle(settings.DisplayStyle);
            var name = KassaLayouts.All.FirstOrDefault(o => o.Id == effective)?.Label() ?? effective;
            var follows = string.IsNullOrWhiteSpace(settings.DisplayStyle)
                          || string.Equals(settings.DisplayStyle, CustomerDisplaySettings.StyleAuto, StringComparison.OrdinalIgnoreCase);
            return follows
                ? T($"Второй экран покупателя меняется вместе с видом кассы. Сейчас: «{name}». В редакторе — надписи, цвета и что показывать.",
                    $"Сатып алуучунун экинчи экраны кассанын көрүнүшү менен бирге өзгөрөт. Азыр: «{name}». Редактордо — жазуулар, түстөр жана эмнени көрсөтүү.",
                    $"The customer's second screen changes together with the till layout. Now: “{name}”. The editor sets captions, colors and what to show.",
                    $"Müşterinin ikinci ekranı kasa görünümüyle birlikte değişir. Şu an: «{name}». Düzenleyicide yazılar, renkler ve neyin gösterileceği ayarlanır.",
                    $"Xaridorning ikkinchi ekrani kassa ko'rinishi bilan birga o'zgaradi. Hozir: «{name}». Muharrirda — yozuvlar, ranglar va nimani ko'rsatish.")
                : T($"Второй экран покупателя всегда в виде «{name}» — так выбрано в редакторе.",
                    $"Сатып алуучунун экинчи экраны дайыма «{name}» көрүнүшүндө — редактордо ушундай тандалган.",
                    $"The customer's second screen always uses the “{name}” layout — as chosen in the editor.",
                    $"Müşterinin ikinci ekranı her zaman «{name}» görünümünde — düzenleyicide böyle seçildi.",
                    $"Xaridorning ikkinchi ekrani doim «{name}» ko'rinishida — muharrirda shunday tanlangan.");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Маркетплейс: текст экрана покупателя: {ex.Message}", "WARNING");
            return "";
        }
    }
}
