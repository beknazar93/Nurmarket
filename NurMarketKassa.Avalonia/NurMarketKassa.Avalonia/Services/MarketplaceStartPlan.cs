using System;
using System.Collections.Generic;
using System.Linq;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Services;

// 2026-12-11 (решения владельца 11.12, схема «Старт» = самый минимум): на «Старте», «Мини» и «Своё» (платное открыто только купленное — TariffGate.PaidOnlyIfBought) плитки Маркетплейса
// не пишут «Бесплатно», «Входит в программу», «Доступно», «Входит в тариф» — кроме базовых (PaidTools.CardRule.Base). Платные показывают «+N сом/мес» (цена только с сервера) или
// «Платно — цена уточняется»; то, чего у сервера нет отдельным модулем, — «Чтобы установить — смените тариф на «Стандарт» или выберите тариф «Своё»» с кнопкой в окно тарифа.
// Правило применяется одним проходом по готовому каталогу (MarketplaceCatalog.GetItems), «Стандарт» не затрагивается. Темы и виды кассы не меняются.
internal static class MarketplaceStartPlan
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    /// <summary>«+N сом/мес» (цена с сервера) или «Платно — цена уточняется», если сервер цену не прислал.</summary>
    internal static string PaidLabel(decimal? monthly) => PlanMatrix.PaidLabel(monthly); // одна подпись и на плитках, и в таблице тарифа

    /// <summary>Пометка функций, которые на «Старте» нельзя купить отдельным модулем.</summary>
    // 2026-12-11: тот, кто уже на «Своё», не должен читать «выберите тариф «Своё»» — ему честно: этой функции отдельным модулем пока нет в сборке, она есть в «Стандарте».
    internal static string StandardOnlyText => TariffGate.CurrentPlanCode == TariffGate.PlanCodeCustom
        ? T("Пока нет в сборке «Своё» (отдельным модулем её нет) — она есть в тарифе «Стандарт»",
            "«Өзүмдүкү» жыйнагында азырынча жок (өзүнчө модул катары жок) — «Стандарт» тарифинде бар",
            "Not in the “Custom” build yet (there is no separate module for it) — it is in the “Standard” plan",
            "«Özel» yapısında henüz yok (ayrı modülü yok) — «Standart» tarifesinde var",
            "«O'zimniki» to'plamida hozircha yo'q (alohida moduli yo'q) — «Standart» tarifida bor")
        : T("Чтобы установить — смените тариф на «Стандарт» или выберите тариф «Своё»",
        "Орнотуу үчүн — тарифти «Стандарт» кылып алмаштырыңыз же «Өзүмдүкү» тарифин тандаңыз",
        "To install, switch to the “Standard” plan or choose the “Custom” plan",
        "Kurmak için tarifeyi «Standart» olarak değiştirin veya «Özel» tarifeyi seçin",
        "O'rnatish uchun tarifni «Standart»ga almashtiring yoki «O'zimniki» tarifini tanlang");

    /// <summary>2026-12-11: подпись цены на плитке. На «Своё» с известной ценой — «+N сом/мес к абонплате»; без цены — «Платно — цена уточняется» (как везде).</summary>
    internal static string PlanPaidLabel(decimal? monthly) => monthly is not null && TariffGate.CurrentPlanCode == TariffGate.PlanCodeCustom
        ? PaidLabel(monthly) + T(" к абонплате", " абонплатага", " to the fee", " ücrete", " abonent to'loviga")
        : PaidLabel(monthly);

    internal static string ChangePlanLabel => T("Сменить тариф", "Тарифти алмаштыруу", "Change plan", "Tarifeyi değiştir", "Tarifni almashtirish");

    private static string Connected => T("Подключён", "Туташтырылган", "Connected", "Bağlı", "Ulangan");

    /// <summary>Условия цены на странице «подробно»: сумма с сервера, добавляется к абонплате.</summary>
    internal static string PaidTerms(decimal? monthly)
    {
        var price = monthly is { } m ? new MarketplacePrice(m, MarketplacePricePeriod.PerMonth).Label : null;
        return price is null
            ? T("Платная функция: цену задаёт сервер — она появится здесь, как только будет получена. Подключается в Маркетплейсе, цена в месяц добавляется к абонплате.",
                "Акылуу функция: бааны сервер коёт — алынгандан кийин бул жерде пайда болот. Маркетплейстен туташтырылат, айлык баасы абонплатага кошулат.",
                "A paid feature: the price is set by the server — it appears here once received. It is connected in the Marketplace; the monthly price is added to the subscription fee.",
                "Ücretli özellik: fiyatı sunucu belirler — alınınca burada görünür. Marketplace'ten bağlanır, aylık fiyat abonelik ücretine eklenir.",
                "Pullik funksiya: narxni server belgilaydi — olingach shu yerda paydo bo'ladi. Marketpleysda ulanadi, oylik narx abonent to'loviga qo'shiladi.")
            : T($"{price}, цена с сервера. Подключается в Маркетплейсе, цена в месяц добавляется к абонплате.",
                $"{price}, баа серверден. Маркетплейстен туташтырылат, айлык баасы абонплатага кошулат.",
                $"{price}, the price comes from the server. Connected in the Marketplace; the monthly price is added to the subscription fee.",
                $"{price}, fiyat sunucudan gelir. Marketplace'ten bağlanır, aylık fiyat abonelik ücretine eklenir.",
                $"{price}, narx serverdan. Marketpleysda ulanadi, oylik narx abonent to'loviga qo'shiladi.");
    }

    /// <summary>Подписи, которые на платном тарифе запрещены для небазовых плиток (на языке интерфейса).</summary>
    internal static bool IsBannedFree(string statusText)
    {
        if (string.IsNullOrWhiteSpace(statusText))
            return false;
        return statusText == T("Бесплатно", "Акысыз", "Free", "Ücretsiz", "Bepul")
            || statusText == T("Входит в программу", "Программага кирет", "Included in the program", "Programa dahil", "Dasturga kiradi")
            || statusText == T("Доступно", "Жеткиликтүү", "Available", "Kullanılabilir", "Mavjud")
            || statusText == T("Входит в тариф", "Тарифке кирет", "Included in the plan", "Tarifeye dahil", "Tarifga kiradi")
            || statusText == T("Входит в вашу сферу", "Сиздин чөйрөгө кирет", "Included in your sphere", "Alanınıza dahil", "Sohangizga kiradi") // 2026-12-11
            || statusText == TariffGate.IncludedInPlanText;
    }

    internal static string AskOwnerLabel => T("Обратитесь к владельцу", "Ээсине кайрылыңыз", "Ask the owner", "Sahibe başvurun", "Egasiga murojaat qiling");

    /// <summary>Проверка «вошедший вправе подключать модули». В программе владельца — всегда да; пока профиль входа неизвестен (ещё не пришёл) — тоже да, кнопки не прячем (отказ даст сервер).</summary>
    internal static Func<bool> MayConnectProbe { get; set; } = () =>
        AppMode.IsOwner || EmployeeAccessGate.CurrentUserProvider?.Invoke().ValueKind != System.Text.Json.JsonValueKind.Object || PaidToolGate.MayConnect();

    /// <summary>2026-12-13 (аудит 13.12, С-8): кассир (не владелец и не администратор) не может подключать, включать и выключать модули — отказ приходил только после нажатия.
    /// Главная кнопка таких действий заменяется выключенной «Обратитесь к владельцу», вторые («Попробовать», «Выключить») убираются.</summary>
    internal static void ForCashier(IList<MarketplaceItem> items)
    {
        if (MayConnectProbe())
            return;
        foreach (var item in items)
        {
            if (item.Primary is { OwnerOnly: true })
                item.Primary = new MarketplaceAction(AskOwnerLabel, () => { }, IsEnabled: false);
            if (item.Secondary.Any(a => a.OwnerOnly))
                item.Secondary = item.Secondary.Where(a => !a.OwnerOnly).ToList();
        }
    }

    /// <summary>2026-12-13 (аудит 13.12, С-5): в тексте есть слово «бесплатно» (на языке интерфейса) — такие строки «Требований» на «Старте» у платных и «только Стандарт» плиток не показываем.</summary>
    internal static bool MentionsFree(string text) =>
        !string.IsNullOrWhiteSpace(text) && new[] { "бесплатн", "акысыз", "бекер", "free", "ücretsiz", "bepul" }.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>2026-12-13 (аудит 13.12, С-5): у плитки, которую на «Старте» не поставить без смены тарифа или оплаты, нет чипа «Бесплатно» и строки «бесплатно, по умолчанию выключено» (раньше чип стоял рядом с «смените тариф»).</summary>
    private static void StripFreeClaims(MarketplaceItem item)
    {
        if (item.KeyFacts.Any(IsBannedFree))
            item.KeyFacts = item.KeyFacts.Where(f => !IsBannedFree(f)).ToList();
        if (item.Requirements.Any(MentionsFree))
            item.Requirements = item.Requirements.Where(r => !MentionsFree(r)).ToList();
    }

    /// <summary>Применить правила «Старта» к готовому каталогу. «Стандарт» (платное входит в тариф) — без изменений.</summary>
    internal static void Apply(IList<MarketplaceItem> items, Action<string> run)
    {
        if (!TariffGate.PaidOnlyIfBought)
            return;
        foreach (var item in items)
        {
            if (item.Kind is not (MarketplaceKind.Feature or MarketplaceKind.Service) || item.IsComingSoon)
                continue;
            var code = item.Id.StartsWith("module:", StringComparison.Ordinal) ? item.Id["module:".Length..] : item.Id;
            switch (PaidTools.RuleOf(code))
            {
                case PaidTools.CardRule.Module:
                    PaidModule(item, code, run);
                    break;
                case PaidTools.CardRule.StandardOnly:
                    StandardOnly(item, code, run);
                    break;
                case PaidTools.CardRule.Base:
                    break;
                default:
                    // у плитки нет нашего правила: запрещённую подпись всё равно не оставляем (что платное и сколько стоит — решает сервер)
                    if (IsBannedFree(item.StatusText))
                    {
                        item.Status = MarketplaceStatus.Available;
                        item.StatusText = PaidLabel(null);
                        item.Price = null;
                    }
                    break;
            }
        }
    }

    private static void PaidModule(MarketplaceItem item, string code, Action<string> run)
    {
        if (PaidTools.CardModuleOn(code))
        {
            item.Status = MarketplaceStatus.Installed;
            item.StatusText = Connected;
            item.Price = null;
            return;
        }
        var module = PaidTools.CardModule(code)!;
        var price = PaidTools.CardPrice(code);
        StripFreeClaims(item);
        item.Status = MarketplaceStatus.Available;
        item.Price = price is { } p ? new MarketplacePrice(p, MarketplacePricePeriod.PerMonth) : null;
        item.StatusText = PlanPaidLabel(price);
        item.PriceTerms = PaidTerms(price);
        item.Note = PaidTerms(price);
        if (!PaidTools.CardBuyable(code))
            return; // сервер модуль не предлагает: купить нечего — кнопку «Открыть» не убираем (PaidTools.CardOpen тоже не закрывает)
        if (FuncModuleIds.IsFunc(module))
            item.Primary = FuncModules.Snapshot?.Item(module) is { } fm && MarketplaceFuncModules.CanConnect(fm)
                ? new MarketplaceAction(MarketplaceFuncModules.ConnectLabelOf(fm), () => run("func-on:" + module), OwnerOnly: true) // 2026-12-11: payment_required — «Оплатить и подключить»
                : null;
        else
        {
            // 2026-12-12 (ответ Умара 12.12): payment_required у модуля сферы — «Оплатить и подключить» и пометка «Оплата перед подключением»
            var payFirst = CompanyModules.IsPaymentRequired(module);
            if (payFirst)
            {
                item.StatusText = PlanPaidLabel(price) + " · " + MarketplaceFuncModules.PaymentBeforeText;
                if (price is { } due)
                    item.PriceTerms = item.Note = MarketplaceFuncModules.PayFirstTerms(new MarketplacePrice(due, MarketplacePricePeriod.PerMonth).Label);
            }
            item.Primary = price is not null ? new MarketplaceAction(payFirst ? MarketplaceFuncModules.PayAndConnectLabel : MarketplaceFuncModules.ConnectLabel, () => run("module-on:" + module), OwnerOnly: true) : null;
        }
        item.Secondary = [];
    }

    private static void StandardOnly(MarketplaceItem item, string code, Action<string> run)
    {
        // уже включённый местный модуль продолжает работать: настройки клиента при обновлении не трогаем
        if (item.Status == MarketplaceStatus.Installed && code is ModuleIds.CarcassYield or ModuleIds.PluCatalog or ModuleIds.HeaderCash)
        {
            if (IsBannedFree(item.StatusText))
                item.StatusText = Connected;
            return;
        }
        StripFreeClaims(item);
        item.Status = MarketplaceStatus.Available;
        item.Price = null;
        item.StatusText = StandardOnlyText;
        item.PriceTerms = StandardOnlyText;
        item.Note = StandardOnlyText;
        item.Primary = new MarketplaceAction(ChangePlanLabel, () => run("tariff"));
        item.Secondary = [];
    }
}
