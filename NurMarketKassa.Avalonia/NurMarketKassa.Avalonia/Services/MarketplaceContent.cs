using System;
using System.Collections.Generic;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-10-23, ТЗ «Маркетплейс — редизайн и медиа» (П-1): контент страницы «подробно» и витрины по Id элементов каталога —
// группа, значок, строка пользы, чипы, слайды, анимация, выгоды, шаги, «для кого», условия цены. Только данные и тексты (Tr.T на 5 языках);
// логика активации, цены и условия открытия остаются в LocalMarketplaceCatalogSource. Тексты — только то, что проверено по коду
// (источники — в ТЗ, раздел 5). Функции — MarketplaceContent.Features.cs, пакеты/виды/темы — MarketplaceContent.Looks.cs.
internal static partial class MarketplaceContent
{
    /// <summary>Дополнить собранные элементы каталога: группа витрины и контент страницы «подробно». Вызывается в конце GetItems().</summary>
    internal static void Enrich(IList<MarketplaceItem> items)
    {
        foreach (var item in items)
        {
            item.Group = GroupOf(item);
            // 2026-11-26: у Сметы, Проката, Ремонта и Trade-in (свои карточки) строка «что делает» — та же, что в диалоге «Своё» (MarketplaceModuleContent.Lines).
            if (item.Line.Length == 0 && Array.IndexOf(ModuleIds.WithOwnCard, item.Id) >= 0)
                item.Line = MarketplaceModuleContent.LineOf(item.Id) ?? "";
            try
            {
                Fill(item);
                MarketplaceDemos.Apply(item); // 2026-11-26: демонстрация работы (код-макет) и «Что получите» — для функций без GIF
                MarketplaceExtras.Apply(item); // 2026-12-01 (1.18.0): бейджи, плашка, требования, «Похожие», «Что внутри», кадры настоящих окон — по Id, в том числе у общей карточки «Модуль»
                MarketplacePageFill.Apply(item); // 2026-12-11: единая схема страницы — то, чего не хватало у местных плиток
                ApplyIncludedInPlan(item); // 2026-12-03
                MarketplaceModulePackages.Apply(item); // 2026-12-23 (докачка модулей): контент подписанного пакета модуля поверх встроенного; пакета нет — встроенное
            }
            catch (Exception ex)
            {
                // Контент — украшение страницы: сбой в одном элементе не должен ронять весь каталог.
                PosLogger.Log($"Маркетплейс: контент «{item.Id}» не собрался: {ex.Message}", "WARNING");
            }
        }
    }

    /// <summary>2026-12-03 (решение владельца: «в Стандарте открыть всё»): на странице «подробно» вместо «активируйте ключом» и условий покупки — «входит в ваш тариф».</summary>
    private static void ApplyIncludedInPlan(MarketplaceItem item)
    {
        if (!TariffGate.AllIncludedInPlan || item.Id is not ("loyalty" or "timesheet" or "analytics" or "pricetag" or "bulktag" or "labeleditor" or "language" or "repair" or "trade_in"))
            return;
        item.PriceTerms = MarketplaceModules.PlanTerms();
        if (item.Id is "repair" or "trade_in" || item.HowTo.Count == 0)
            return;
        var steps = item.HowTo.ToArray();
        steps[0] = item.Id == "loyalty"
            ? T("Нажмите «Включить» на этой карточке — ключ не нужен.", "Бул карточкада «Күйгүзүү» баскычын басыңыз — ачкыч керек эмес.",
                "Press “Turn on” on this card — no key is needed.", "Bu kartta «Aç»a basın — anahtar gerekmez.", "Shu kartochkada «Yoqish»ni bosing — kalit kerak emas.")
            : T("Ключ не нужен: функция входит в ваш тариф.", "Ачкыч керек эмес: функция сиздин тарифке кирет.",
                "No key is needed: the feature is included in your plan.", "Anahtar gerekmez: özellik tarifinize dahildir.", "Kalit kerak emas: funksiya tarifingizga kiradi.");
        item.HowTo = [.. steps];
    }

    // Группа по Kind/Id (ТЗ 5.0). Функция, которой нет в таблице, остаётся в «Продажах» (значение по умолчанию).
    private static MarketplaceGroup GroupOf(MarketplaceItem item)
    {
        switch (item.Kind)
        {
            case MarketplaceKind.Theme:
                return MarketplaceGroup.Themes;
            case MarketplaceKind.Layout:
                return MarketplaceGroup.Layouts;
            case MarketplaceKind.Service:
                return MarketplaceGroup.Packs;
        }

        if (MarketplaceFuncModules.GroupOf(item.Id) is { } funcGroup) // 2026-12-07
            return funcGroup;

        return item.Id switch
        {
            "sms" => MarketplaceGroup.Soon,
            "timesheet" or "export" or "telegram" => MarketplaceGroup.Owner,
            "scales" or "analytics" or "pricetag" or "bulktag" or "labeleditor" => MarketplaceGroup.Warehouse,
            _ => MarketplaceFeatureCards.GroupOf(item.Id) ?? MarketplaceToolCards.GroupOf(item.Id) ?? MarketplaceGroup.Sales, // 2026-12-11: + плитки бывших «Доп. функций» // loyalty, shiftstats, language; 2026-11-26: карточки без модуля сервера — своя группа
        };
    }

    private static void Fill(MarketplaceItem item)
    {
        switch (item.Id)
        {
            case "loyalty": Loyalty(item); return;
            case "timesheet": Timesheet(item); return;
            case "repair": Repair(item); return;     // 2026-11-13
            case "trade_in": TradeIn(item); return;  // 2026-11-13
            case "estimate": Estimate(item); return; // 2026-11-19
            case "rental": Rental(item); return;     // 2026-11-20
            case "scales": Scales(item); return;
            case "analytics": Analytics(item); return;
            case "pricetag": PriceTag(item); return;
            case "bulktag": BulkTag(item); return;
            case "labeleditor": LabelEditor(item); return;
            case "export": Export(item); return;
            case "telegram": Telegram(item); return;
            case "shiftstats": ShiftStats(item); return;
            case "language": Language(item); return;
            case "sms": Sms(item); return;
            case "customerdisplay": CustomerDisplay(item); return;
            case "themeeditor": ThemeEditor(item); return;
        }

        // 2026-12-19: готовый 3D-ролик про ИИ-агентов — Assets/marketplace/module_ai_cash_control|module_ai_procurement/demo.webp (папка = Id с «_» вместо «:»).
        if (item.Id == "module:" + MarketplaceFeatureCards.AiCashControl || item.Id == "module:" + MarketplaceFeatureCards.AiProcurement)
            item.Demo = Demo(T("Как ИИ-агенты работают в магазине", "ИИ-агенттер дүкөндө кандай иштейт", "How AI agents work in a shop", "Yapay zeka ajanları mağazada nasıl çalışır", "AI-agentlar do'konda qanday ishlaydi"));

        if (item.Id.StartsWith("pack:", StringComparison.Ordinal))
            Pack(item);
        else if (item.Id.StartsWith("layout:", StringComparison.Ordinal))
            Layout(item);
        else if (item.Id.StartsWith("theme:", StringComparison.Ordinal))
            Theme(item);
        else if (item.Id.StartsWith("sitetheme:", StringComparison.Ordinal))
            SiteTheme(item); // 2026-10-27: темы сайта — MarketplaceSiteThemes.cs
    }

    // ------------------------------------------------------------------ общее

    private static string T(string ru, string ky, string en, string tr, string uz) => NurMarketKassa.AvaloniaHost.Views.Dialogs.ScaleUi.OwnerPath(Tr.T(ru, ky, en, tr, uz)); // 2026-11-11: в программе владельца «Настройки → Весы» = «Товары → Весы»

    private static MarketplaceBenefit B(string iconKey, string title, string text) => new(iconKey, title, text);

    private static MarketplaceSlide S(int number, string caption) => new("slide-" + number, caption);

    private static MarketplaceDemo Demo(string caption) => new("demo", caption);

    /// <summary>Цена в скобках для шага «Активируйте…»; у функции без суммы в коде («Платно») — пусто, цену не придумываем.</summary>
    private static string PriceInBrackets(MarketplaceItem item) =>
        item.Price?.Amount is null ? "" : " (" + item.Price.Label + ")";

    /// <summary>Первый шаг «Как включить» для функций с разовой активацией ключом.</summary>
    private static string ActivateStep(MarketplaceItem item)
    {
        var p = PriceInBrackets(item);
        // 2026-10-24 (приёмка, ПР-3, С-8): шаг не должен звать платить за уже купленное.
        return T($"Если функция ещё не активирована — активируйте ключом{p}.", $"Функция али активдештирилбесе — ачкыч менен активдештириңиз{p}.",
            $"If the function is not activated yet, activate it with a serial key{p}.", $"İşlev henüz etkinleştirilmediyse seri anahtarla etkinleştirin{p}.",
            $"Funksiya hali faollashtirilmagan bo'lsa, seriya kaliti bilan faollashtiring{p}.");
    }

    /// <summary>Условия цены: разовая активация серийным ключом.</summary>
    private static string OnceTerms() => T(
        "Разовая активация серийным ключом", "Сериялык ачкыч менен бир жолку активдештирүү",
        "One-time activation with a serial key", "Seri anahtarla tek seferlik etkinleştirme", "Seriya kaliti bilan bir martalik faollashtirish");

    /// <summary>2026-12-10 (решение владельца: «только серверные цены»): «Подключение 1500 сом + 400 сом/мес.» по цене пакета из каталога сервера;
    /// сервер цену не прислал — «Цена — у менеджера.» (вшитых сумм нет).</summary>
    private static string ConnectPhrase(string slug) =>
        TariffGate.PackPriceText(slug) is { Length: > 0 } price
            ? T($"Подключение {price}.", $"Туташтыруу {price}.", $"Connection {price}.", $"Bağlantı {price}.", $"Ulash {price}.")
            : TariffGate.PriceAskManager + ".";

    /// <summary>Условия цены для того, что на «Старте» подключается платно, а на «Стандарте» входит в тариф.
    /// Суммы — из каталога сервера (TariffGate.PackPriceText), чтобы не разойтись с ценой на кнопке.</summary>
    private static string TariffTerms(string slug)
    {
        return TariffGate.PaidOnlyIfBought // 2026-12-04: и на «Мини», «Своё»
            ? ConnectPhrase(slug) + " " + T("На тарифе «Стандарт» входит в тариф.", "«Стандарт» тарифине кирет.", "Included in the “Standard” plan.",
                "«Standart» tarifesine dahildir.", "«Standart» tarifiga kiradi.")
            : T("Входит в тариф «Стандарт»", "«Стандарт» тарифине кирет", "Included in the “Standard” plan",
                "«Standart» tarifesine dahildir", "«Standart» tarifiga kiradi");
    }

    /// <summary>Условия цены пакета «Стандарта» на «Старте» (ТЗ 5.14).</summary>
    private static string PackTerms(string slug) => ConnectPhrase(slug) + " " + T(
        "На тарифе «Стандарт» всё это уже входит.",
        "«Стандарт» тарифинде мунун баары кирет.",
        "All of this is already included in the “Standard” plan.",
        "«Standart» tarifesinde bunların hepsi dahildir.",
        "«Standart» tarifida bularning hammasi kiradi.");

    private static string SubscribeStep(string slug)
    {
        var price = TariffGate.PackPriceText(slug);
        var p = price.Length > 0 ? $" ({price})" : "";
        return T($"«Старт»: подключите{p}; «Стандарт»: уже входит.",
            $"«Старт»: туташтырыңыз{p}; «Стандарт»: тарифке кирет.",
            $"“Start”: connect it{p}; “Standard”: already included.",
            $"«Start»: bağlayın{p}; «Standart»: zaten dahildir.",
            $"«Start»: ulang{p}; «Standart»: tarifga kiradi.");
    }

    private static string LightVariant() => T("Светлый вариант", "Ачык вариант", "Light variant", "Açık varyant", "Yorug' variant");

    private static string DarkVariant() => T("Тёмный вариант", "Караңгы вариант", "Dark variant", "Koyu varyant", "Qorong'i variant");
}
