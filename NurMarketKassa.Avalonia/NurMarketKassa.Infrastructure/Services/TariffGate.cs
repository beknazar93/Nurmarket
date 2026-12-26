using System;
using System.Linq;

namespace NurMarketKassa.Services;

/// <summary>Тарифные ограничения кассы (2026-09-07).
///
/// Проверено на двух тестовых аккаунтах NurCRM ("Старт" и "Стандарт"): сервер отдаёт им ОДИНАКОВЫЕ
/// can_view_market_* флаги (все true) — через права тариф не различить, ограничения сайт делает сам
/// на фронте по имени плана (subscription_plan.name) и сектору. Правила из бандла сайта для сектора
/// "Магазин" на тарифе "Старт": скрыты «Закупки», «Поставщики», «Клиенты», «Обзор», «Отделы»,
/// «Филиалы», «Бронирование», лимит 3 сотрудника (включая владельца). Из этого в кассе есть только
/// раздел «Клиенты» (ClientsWindow) — его и ограничиваем; закупок/поставщиков в кассе нет,
/// лимит сотрудников контролирует сервер при их создании.
///
/// Пока компания не загружена (LastCompany == null, первые секунды после входа) ограничений нет —
/// меню всё равно строится позже, при первом открытии.</summary>
public static class TariffGate
{
    public const string StartPlanName = "Старт";

    public static string? CurrentPlanName => CompanyInfoService.LastCompany?.SubscriptionPlanName?.Trim();

    /// <summary>Имя тарифа, известное по прошлому успешному входу. Нужно на случай, когда
    /// компания ещё не загружена (старт без сети, протухший токен, 5xx): без него касса всю
    /// сессию работала бы как «Стандарт».</summary>
    // 2026-12-26 (аудит «Старта», Б1): сохранённый тариф действует только для компании, чьи данные лежат на этом ПК (ключ LastDataAccountKey), — чужая компания его не наследует.
    // Раньше имя в файл не писалось совсем: после перезапуска (без сети или до ответа сервера) «Старт» считался «Стандартом» и всё платное было открыто.
    private static string? CachedPlanName =>
        CachedPlanIsThisCompany(UserPreferences.Instance) && UserPreferences.Instance.LastKnownPlanName is { Length: > 0 } name ? name.Trim() : null;

    private static bool CachedPlanIsThisCompany(UserPreferences prefs) =>
        prefs.LastKnownPlanCompanyKey is { Length: > 0 } key && string.Equals(key, prefs.LastDataAccountKey, StringComparison.OrdinalIgnoreCase);

    /// <summary>2026-12-26 (Б1): запомнить тариф загруженной компании (имя и код) вместе с её ключом. Пишем только при изменении (свойства читают часто); на диск — со следующим SaveToDisk
    /// (CompanyInfoService сохраняет настройки после каждой загрузки компании).</summary>
    internal static void RememberPlan()
    {
        if (CompanyInfoService.LastCompany is not { Id.Length: > 0 } company)
            return;
        var prefs = UserPreferences.Instance;
        var key = AppPaths.CompanyKey(company.Id);
        var live = company.SubscriptionPlanName?.Trim();
        var code = Api.ServerCapabilities.Plan?.Code is { Length: > 0 } c ? c.Trim().ToLowerInvariant() : null;
        if (string.IsNullOrEmpty(live) && code is null)
            return;
        if (!string.Equals(prefs.LastKnownPlanCompanyKey, key, StringComparison.Ordinal))
        {
            // другая компания — прежние имя и код к ней не относятся
            prefs.LastKnownPlanCompanyKey = key;
            prefs.LastKnownPlanName = null;
            prefs.LastKnownPlanCode = null;
        }
        if (!string.IsNullOrEmpty(live) && !string.Equals(prefs.LastKnownPlanName, live, StringComparison.Ordinal))
            prefs.LastKnownPlanName = live;
        if (code is not null && !string.Equals(prefs.LastKnownPlanCode, code, StringComparison.Ordinal))
            prefs.LastKnownPlanCode = code;
    }

    /// <summary>Редактор этикеток (макета ценника). 2026-11-28 (решение владельца): на «Стандарте» и выше — бесплатно, на «Старте» — платный (замок).
    /// Открыт, если: тариф не «Старт»; ИЛИ addon «kassa-labeleditor» активен (любой source: tariff/addon/trial/key/…) либо куплен ключом (LabelEditorUnlocked);
    /// ИЛИ список addons ещё не получен (не загружен, нет связи, ошибка сервера) — тогда не блокируем, чтобы не ломать клиентов без связи.
    /// Закрывается только сам редактор макета; «Ценники» и печать обычных ценников это не затрагивает. (2026-11-27 было «открыт на любом тарифе» — отменено.)</summary>
    // 2026-11-28 (правило владельца «не менять настройки и сохранение у клиентов при обновлении»): «Старт»-клиент, у которого уже есть свои сохранённые шаблоны (LabelDesignsJson непустой), редактор не теряет.
    // 2026-12-04: то же правило — на «Мини» и «Своё» (PaidOnlyIfBought).
    public static bool LabelEditorAvailable =>
        !PaidOnlyIfBought
        || UserPreferences.Instance.LabelEditorUnlocked
        || !string.IsNullOrWhiteSpace(UserPreferences.Instance.LabelDesignsJson)
        || !ServerAddons.IsLoaded(UserPreferences.Instance.LastDataAccountKey);

    public static bool IsStartTariff
    {
        get
        {
            // 2026-09-23. Раньше здесь было простое сравнение с CurrentPlanName, и при
            // LastCompany == null тариф считался НЕ «Старт» — то есть вся платная часть
            // открывалась бесплатно на всю сессию при любом сбое связи. Проверка окончания
            // подписки рядом уже была написана правильно, с опорой на кешированное значение;
            // приводим тариф к тому же поведению.
            if (CurrentPlanName is { Length: > 0 } live)
            {
                RememberPlan(); // 2026-12-26 (Б1): имя тарифа — вместе с ключом компании (раньше без ключа и без записи в файл)
                return string.Equals(live, StartPlanName, StringComparison.OrdinalIgnoreCase);
            }

            return string.Equals(CachedPlanName, StartPlanName, StringComparison.OrdinalIgnoreCase);
        }
    }

    // 2026-12-04 (решение владельца по плану «касса и программа владельца вместе», этап 1): одно правило для «Старта», «Мини» и «Своё» — минимум разделов владельца
    // живёт в кассе. Решаем по коду тарифа; без связи — по сохранённому названию (CurrentPlanCode). «Стандарт» и неизвестный тариф — без изменений.
    /// <summary>«Старт», «Мини» или «Своё»: разделы владельца, пункт «Доп. функции» и вкладка «Сотрудники» — в кассе.</summary>
    public static bool IsKassaSectionsPlan => IsStartTariff || CurrentPlanCode is PlanCodeStart or PlanCodeMini or PlanCodeCustom;

    /// <summary>«Мини» или «Своё» (не «Старт»).</summary>
    public static bool IsMiniOrCustomPlan => !IsStartTariff && CurrentPlanCode is PlanCodeMini or PlanCodeCustom;

    /// <summary>Платный раздел владельца В КАССЕ. На «Мини» и «Своё» эти разделы появились в кассе впервые, поэтому открываются только купленные
    /// (ключ или функция компании) — и тогда, когда список купленного ещё не получен. Остальные тарифы и автономный режим — как <see cref="HasPack"/>.</summary>
    public static bool HasPackForKassaSection(string slug) =>
        IsMiniOrCustomPlan && !AppMode.OwnerSectionsInKassa
            ? UserPreferences.Instance.UnlockedPacks.Contains(slug, StringComparer.OrdinalIgnoreCase) || CompanyHasFeature(ServerFeatureCode(slug))
            : HasPack(slug);

    // 2026-12-04 (решение владельца: «Своё» и «Мини» открывают только купленное): раньше платное закрывалось лишь по НАЗВАНИЮ «Старт», и всё, что называется иначе
    // («Своё»/«Прайм», «Мини»), получало все пакеты без покупки. Для этих двух решаем по КОДУ тарифа. Купленное — по данным сервера: пакеты в company.features,
    // дополнения kassa-… (ServerAddons), ключи активации. Пока сервер списков не отдал (нет связи, компания или дополнения не загружены, нет поля features) —
    // «Мини» и «Своё» не закрываются, как раньше. «Старт», «Стандарт» и неизвестный тариф — без изменений. Облегчённый долг бесплатен везде (CanUseDebtBasics).
    // 2026-12-19 (аудит тарифов 19.12): без сети (LastCompany == null) «Мини» и «Своё» открывали всё платное. Теперь признаки компании (features) запоминаются на диске при каждой загрузке
    // компании (UserPreferences.LastKnownFeatures, только для той же компании), купленные модули и дополнения и так лежат в кэшах на диске (FuncModules, CompanyModules, ServerAddons).
    // Нет компании и нет кэша (первый запуск без сети) — платное закрыто; продажа не блокируется (закрывается только платное). Компания загружена — правило прежнее.
    /// <summary>Платное открыто только купленное: «Старт», а также «Мини» и «Своё»: по данным сервера, а без связи — по кэшу на диске (нет кэша — закрыто).</summary>
    public static bool PaidOnlyIfBought =>
        IsStartTariff
        || (CurrentPlanCode is PlanCodeMini or PlanCodeCustom
            && (CompanyInfoService.LastCompany is null
                || (CompanyInfoService.LastCompany.Features is not null
                    && ServerAddons.IsLoaded(UserPreferences.Instance.LastDataAccountKey))));

    /// <summary>2026-12-19: признаки (features) компании: с сервера, а пока компания не загружена — сохранённые для той же компании (ключ данных на этом ПК). null — неизвестны.</summary>
    internal static IReadOnlyList<string>? KnownFeatures
    {
        get
        {
            if (CompanyInfoService.LastCompany is { } company)
                return company.Features;
            var prefs = UserPreferences.Instance;
            return prefs.LastKnownFeaturesCompanyKey is { Length: > 0 } key
                   && string.Equals(key, prefs.LastDataAccountKey, StringComparison.OrdinalIgnoreCase)
                ? prefs.LastKnownFeatures
                : null;
        }
    }

    // 2026-12-10 (просьба бэкенда): функция компании открыта, если она в company.features ИЛИ включён соответствующий модуль-функция (FuncModuleAccess). Одно место для всех пакетов и признаков сервера.
    private static bool CompanyHasFeature(string code) =>
        (KnownFeatures?.Contains(code, StringComparer.OrdinalIgnoreCase) ?? false)
        || FuncModuleAccess.OpensFeature(code);

    /// <summary>2026-10-05, владелец: «всё, что есть на тарифе «Стандарт», можно подключить и на «Старт», но абонплата за
    /// каждую услугу добавляется». Пакеты функций «Стандарта» — открываются на «Старте» серийным ключом в Маркетплейс → Доп. функции
    /// (LicenseKeys, slug пакета), список — UserPreferences.UnlockedPacks.
    /// 2026-12-10 (решение владельца 21.11, подтверждено 10.12: «касса показывает только серверные цены»): вшитые 1500 + 400 сом убраны —
    /// суммы только из каталога сервера (<see cref="ServerPackPrice"/>); цена в доступ и списания не входит, это только подпись.</summary>
    public static class PackPricing
    {
        /// <summary>Код пакета в каталоге сервера (public/tariffs → packs[].code) по slug карточки кассы.</summary>
        public static string CatalogCode(string slug) => slug switch
        {
            "salesanalytics" => "sales_analytics",
            "export" => "analytics_export",
            "telegram" => "telegram_bot",
            "shiftstats" => "shift_analytics",
            _ => slug,
        };
    }

    public static class Packs
    {
        public const string Ai = "ai", Clients = "clients", SalesAnalytics = "salesanalytics", Restock = "restock",
            Salary = "salary", Debts = "debts", Service = "service";

        public static readonly string[] All = { Ai, Clients, SalesAnalytics, Restock, Salary, Debts, Service };
    }

    // 2026-10-05, ТЗ ч.13, п. 2 (сервер добавил 05.10): функция компании на сервере (features) открывает пакет на всех
    // устройствах — ключ на одном компьютере больше не «теряется» на другом.
    public static bool HasPack(string slug) =>
        !PaidOnlyIfBought || UserPreferences.Instance.UnlockedPacks.Contains(slug, StringComparer.OrdinalIgnoreCase)
        || CompanyHasFeature(ServerFeatureCode(slug));

    /// <summary>Код функции на сервере для пакета: salesanalytics → sales_analytics, остальные — как есть.</summary>
    public static string ServerFeatureCode(string slug) => slug == Packs.SalesAnalytics ? "sales_analytics" : slug;

    /// <summary>Пакет подключён или отключён (ключ, истёк тестовый доступ) — меню пересобирается.</summary>
    public static event Action? PacksChanged;

    public static void RaisePacksChanged() => PacksChanged?.Invoke();

    /// <summary>2026-12-10: цена пакета/дополнения ТОЛЬКО из каталога сервера (public/tariffs → packs[]): подключение (Once) и абонплата в месяц (Monthly).
    /// null — каталога нет или цены в нём нет: сумму не показываем и не выдумываем.</summary>
    public static (decimal Once, decimal Monthly)? ServerPackPrice(string slug)
    {
        // 2026-12-11 (решение 21.11: цены только серверные, одна цена на модуль): «Расширенные итоги смены» = модуль «Аналитика Pro» (analytics_pro). Раньше плитка брала цену старого пакета
        // shift_analytics из каталога тарифов («1500 + 400»), а окно X-отчёта — цену модуля («+300»). Теперь везде цена модуля; модуля у сервера нет — прежняя цена пакета.
        if (slug == "shiftstats" && FuncModules.Snapshot?.Item(FuncModuleIds.AnalyticsPro)?.Price is { } modulePrice && modulePrice > 0)
            return (0, modulePrice);
        var code = PackPricing.CatalogCode(slug);
        var pack = Api.TariffApi.CachedCatalog?.Packs.FirstOrDefault(p => string.Equals(p.Code, code, StringComparison.OrdinalIgnoreCase));
        if (pack is null || (pack.ActivationFee <= 0 && pack.MonthlyFee <= 0))
            return null;
        return (pack.ActivationFee, pack.MonthlyFee);
    }

    /// <summary>Слово «сом» на языке интерфейса; валюта из ответа сервера (public/modules.currency), если это не сом (KGS).</summary>
    public static string CurrencyWord
    {
        get
        {
            var cur = PublicModules.Currency;
            return string.IsNullOrWhiteSpace(cur) || cur.Equals("KGS", StringComparison.OrdinalIgnoreCase) || cur.Equals("сом", StringComparison.OrdinalIgnoreCase)
                ? Tr.T("сом", "сом", "som", "som", "so'm")
                : cur;
        }
    }

    /// <summary>«1500 сом + 400 сом/мес» / «1500 сом» / «400 сом/мес» — по серверной цене; пусто, если сервер цену не прислал.</summary>
    public static string PackPriceText(string slug)
    {
        if (ServerPackPrice(slug) is not { } p)
            return "";
        var cur = CurrencyWord;
        var month = Tr.T("/мес", "/ай", "/mo", "/ay", "/oy");
        return p.Once > 0 && p.Monthly > 0 ? $"{p.Once:0.##} {cur} + {p.Monthly:0.##} {cur}{month}"
            : p.Once > 0 ? $"{p.Once:0.##} {cur}"
            : $"{p.Monthly:0.##} {cur}{month}";
    }

    /// <summary>«Цена — у менеджера»: вместо суммы, когда сервер цену не прислал.</summary>
    public static string PriceAskManager =>
        Tr.T("Цена — у менеджера", "Баасы — менеджерде", "Price — ask the manager", "Fiyat — yöneticide", "Narx — menejerda");

    /// <summary>Подпись кнопки «Подключить» пакета: с серверной ценой или «цена у менеджера».</summary>
    public static string PackPriceLabelFor(string slug) =>
        PackPriceText(slug) is { Length: > 0 } price
            ? Tr.T("🔒 Подключить — ", "🔒 Туташтыруу — ", "🔒 Connect — ", "🔒 Bağla — ", "🔒 Ulash — ") + price
            : Tr.T("🔒 Подключить — цена у менеджера", "🔒 Туташтыруу — баасы менеджерде", "🔒 Connect — price: ask the manager", "🔒 Bağla — fiyat yöneticide", "🔒 Ulash — narx menejerda");

    /// <summary>Подпись кнопки «Активировать» (ключ) старой платной функции: с серверной ценой или «цена у менеджера».</summary>
    public static string ActivateLabelFor(string slug) =>
        PackPriceText(slug) is { Length: > 0 } price
            ? Tr.T("🔒 Активировать — ", "🔒 Активдештирүү — ", "🔒 Activate — ", "🔒 Etkinleştir — ", "🔒 Faollashtirish — ") + price
            : Tr.T("🔒 Активировать — цена у менеджера", "🔒 Активдештирүү — баасы менеджерде", "🔒 Activate — price: ask the manager", "🔒 Etkinleştir — fiyat yöneticide", "🔒 Faollashtirish — narx menejerda");

    /// <summary>Раздел «Клиенты» — на сайте скрыт для «Старт» в секторе «Магазин». 2026-10-05: подключается пакетом.</summary>
    public static bool CanViewClients => HasPack(Packs.Clients);

    /// <summary>Продажи, финансы, аналитика, ABC, прибыль и деньги, продажи в убыток, план продаж.</summary>
    public static bool CanUseSalesAnalytics => HasPack(Packs.SalesAnalytics);

    // 2026-12-11 (решение владельца): «Продажи и финансы» и «Клиенты» бесплатны на любом тарифе, в том числе «Старт», «Мини», «Своё». Раньше обе открывались пакетами sales_analytics и clients.
    // Пакет sales_analytics теперь закрывает только остальное (ABC, аналитику, прибыль и деньги, продажи в убыток, план продаж, отчёты); funnel/WhatsApp/рассылка остаются за пакетом clients.
    /// <summary>Раздел «Продажи и финансы» (чеки, возвраты, история, смены, итоги) — без покупки.</summary>
    public static bool CanOpenSalesFinance => true;

    /// <summary>Раздел «Клиенты» (список клиентов и их долги) — без покупки.</summary>
    public static bool CanOpenClients => true;

    public static bool CanUseRestock => HasPack(Packs.Restock);

    // 2026-12-26 (аудит «Старта», Б3; владелец: «делай как рекомендуешь»): купленный модуль «Закупки» (purchasing) открывает в программе владельца «Закупки», «Поставщики»,
    // «Возвраты поставщикам» и «ИИ-закупщик», модуль «Филиалы» (branches) — «Филиалы». Раньше там было только «не Старт/Мини/Своё», и купленный модуль ничего не открывал.
    /// <summary>«Закупки», «Поставщики», «Возвраты поставщикам», «ИИ-закупщик»: тариф, где платное входит, или купленный модуль «Закупки».</summary>
    public static bool CanUsePurchasing => !PaidOnlyIfBought || FuncModuleAccess.IsOn(FuncModuleIds.Purchasing);

    /// <summary>«Филиалы»: тариф, где платное входит, или купленный модуль «Филиалы».</summary>
    public static bool CanUseBranches => !PaidOnlyIfBought || FuncModuleAccess.IsOn(FuncModuleIds.Branches);

    public static bool CanUseSalary => HasPack(Packs.Salary);

    // 2026-12-03 (задача владельца «Добавь долг в тарифе старт облегченную»): долг делится на две части одним правилом здесь.
    // Облегчённый долг — на любом тарифе бесплатно: продажа «в долг» (покупатель, предоплата), приём оплаты долга, список должников с чеками.
    // Полный пакет (ключ / функция компании / тариф выше «Старта») — как раньше: отложенные чеки, напоминания, давность долгов, долги в «Клиентах».
    // Рассрочка в пакет не входит — она зависит от сферы магазина (CanSellOnInstallment ниже).
    // 2026-12-11 (окончательное решение владельца): долг-минимум бесплатен и остаётся: продажа «в долг» в чеке, «Оплата долга», список должников.
    // Платно — только расширенное (CanUseDebts: отложенные чеки, напоминания, давность, долги в «Клиентах»).
    /// <summary>Облегчённый долг (оплата долга на кассе, список должников) — бесплатен на любом тарифе. Права сотрудника проверяются отдельно.</summary>
    public static bool CanUseDebtBasics => true;

    /// <summary>Полный пакет долгов: отложенные чеки, напоминания должникам, долги по давности, долги в разделе «Клиенты».</summary>
    public static bool CanUseDebts => HasPack(Packs.Debts);

    /// <summary>2026-12-03 (владелец: «верни флажок рассрочки! в сфере электроника одежда строймаг а в других убери!»): оформить НОВУЮ рассрочку при продаже «в долг»
    /// можно только в «Электронике», «Одежде» и «Строймаге» (старое «hardware» — тоже Строймаг) — на любом тарифе и без пакета долгов; в остальных сферах — ни на каком.
    /// Сфера — та же, что у всей кассы (<see cref="MarketSpheres.Profile"/>). Уже оформленные рассрочки это правило не трогает: они показываются и оплачиваются везде.</summary>
    public static bool CanSellOnInstallment =>
        MarketSpheres.Profile.Id is MarketSpheres.Clothing or ElectronicsProfile.Id or HardwareProfile.StroymagId;

    /// <summary>NurCRM в программе, база знаний, тех. поддержка, журнал ошибок.</summary>
    public static bool CanUseService => HasPack(Packs.Service);

    /// <summary>Отправка PLU на сетевые весы (Штрих-М/Rongta, см. ScaleSettingsView "Выгрузка
    /// весовых товаров...") — на тарифе «Старт» платная доп. услуга, как остальные карточки в
    /// Маркетплейс → Доп. функции (2026-09-21, по просьбе владельца). На «Стандарт» и выше —
    /// бесплатно всегда. Базового COM-довеса (живое взвешивание на кассе, ScaleEnabledCheck выше
    /// на той же вкладке) и дисплея цены покупателя это НЕ касается — они как были, так и остались
    /// бесплатными на любом тарифе.</summary>
    // 2026-11-30 (задача I, решение владельца): «Весы» (отправка цен/PLU на весы; настройки и отправка — только в программе владельца) входят в «Стандарт»;
    // на «Старте», «Мини» и «Своё» подключаются отдельно (серверный код дополнения kassa-scales, серийный ключ или пакет scales у компании).
    // Решаем по КОДУ тарифа (capabilities.plan.code: start / mini / custom / standard), а не по имени: у «Своё» имя «Прайм»/«Своё», и по имени оно «Старт» не было —
    // весы там были бесплатными. Любой другой (неизвестный) код — как «Стандарт»: входит. Взвешивание на кассе (чтение веса со встроенных весов) и вкладка
    // «Штрих-код: вес / сумма» этим правилом НЕ закрываются — они бесплатны на любом тарифе.
    public const string PlanCodeStart = "start", PlanCodeMini = "mini", PlanCodeCustom = "custom", PlanCodeStandard = "standard";

    /// <summary>Код тарифа компании: capabilities.plan.code → по названию в каталоге public/tariffs → по известным названиям («Старт», «Мини», «Своё»/«Прайм», «Стандарт»).
    /// null — тариф неизвестен (компания и план ещё не загружены, нет сохранённого названия) или название незнакомое.</summary>
    public static string? CurrentPlanCode
    {
        get
        {
            if (Api.ServerCapabilities.Plan?.Code is { Length: > 0 } code)
                return code.Trim().ToLowerInvariant();
            if (CurrentPlanName is { Length: > 0 } live)
                return PlanCodeByName(live);
            // 2026-12-26 (Б1): без ответа сервера — сохранённый код этой компании, иначе по сохранённому имени
            var prefs = UserPreferences.Instance;
            if (CachedPlanIsThisCompany(prefs) && prefs.LastKnownPlanCode is { Length: > 0 } savedCode)
                return savedCode.Trim().ToLowerInvariant();
            return PlanCodeByName(CachedPlanName);
        }
    }

    /// <summary>Код тарифа по названию: каталог public/tariffs → известные названия; null — названия нет или оно незнакомое.
    /// 2026-12-04: вынесено из <see cref="CurrentPlanCode"/> — нужно и <see cref="OwnerShortcutFlow.ConfirmedPlan"/>.</summary>
    public static string? PlanCodeByName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        if (Api.TariffCustomRules.ResolvePlanCode(Api.TariffApi.CachedCatalog, name) is { Length: > 0 } byCatalog)
            return byCatalog.ToLowerInvariant();
        return name.Trim().ToLowerInvariant() switch
        {
            "старт" or "start" => PlanCodeStart,
            "мини" or "mini" => PlanCodeMini,
            "своё" or "свое" or "прайм" or "prime" or "custom" => PlanCodeCustom,
            "стандарт" or "standard" => PlanCodeStandard,
            _ => null,
        };
    }

    /// <summary>Название тарифа для окон («Старт», «Мини», «Своё», «Стандарт»): по каталогу сервера, иначе по коду, иначе название из профиля компании.</summary>
    public static string CurrentPlanDisplayName
    {
        get
        {
            var code = CurrentPlanCode;
            if (code is not null && Api.TariffApi.CachedCatalog?.Plan(code)?.Name is { Length: > 0 } catalogName)
                return catalogName;
            return code switch
            {
                PlanCodeStart => "Старт",
                PlanCodeMini => "Мини",
                PlanCodeCustom => "Своё",
                PlanCodeStandard => "Стандарт",
                _ => CurrentPlanName ?? CachedPlanName ?? "",
            };
        }
    }

    // 2026-12-03 (решение владельца: «в тарифе Стандарт открыть всё»): ОДНО правило для всех шлагбаумов — на тарифе с кодом standard платные функции,
    // дополнения и модули Маркетплейса открыты без ключей и покупок. Решаем только по коду standard: неизвестный тариф и остальные — как раньше.
    // На диск и в облако это не пишется (см. ServerAddons.IncludedByPlan): сменили тариф — всё снова по ключам и серверу, настройки клиента не меняются.
    /// <summary>Тариф компании — «Стандарт»: всё платное входит в тариф. Пока тариф не получен (запуск программы до входа, нет связи) — по прошлому входу этой компании
    /// (<see cref="UserPreferences.StandardPlanCompanyKey"/>): иначе перезапуск без ключа сбрасывал бы выбранный язык.</summary>
    public static bool AllIncludedInPlan
    {
        get
        {
            var prefs = UserPreferences.Instance;
            var code = CurrentPlanCode;
            if (code is null)
            {
                // 2026-12-26 (Б1): тариф компании известен (незнакомое название), но это не «Стандарт» — отметку «Стандарт» этой компании стираем: иначе после перезапуска без сети
                // сохранённое незнакомое имя дало бы code == null и снова открыло бы всё по старой отметке.
                if (CurrentPlanName is { Length: > 0 } && CompanyInfoService.LastCompany?.Id is { Length: > 0 } knownId
                    && prefs.StandardPlanCompanyKey == AppPaths.CompanyKey(knownId))
                {
                    RememberPlan();
                    prefs.StandardPlanCompanyKey = null;
                }
                return CurrentPlanName is not { Length: > 0 } // незнакомое название тарифа — не «Стандарт»
                       && prefs.StandardPlanCompanyKey is { Length: > 0 } seen && seen == prefs.LastDataAccountKey;
            }
            if (CompanyInfoService.LastCompany?.Id is { Length: > 0 } id)
            {
                var key = AppPaths.CompanyKey(id);
                RememberPlan(); // 2026-12-26 (Б1): код тарифа из capabilities — тоже на диск (для работы без сети)
                if (code == PlanCodeStandard)
                {
                    if (prefs.StandardPlanCompanyKey != key) // 2026-12-19: пишем только при изменении
                        prefs.StandardPlanCompanyKey = key;
                }
                else if (prefs.StandardPlanCompanyKey == key)
                    prefs.StandardPlanCompanyKey = null;
            }
            return code == PlanCodeStandard;
        }
    }

    /// <summary>Подпись плитки Маркетплейса у того, что входит в тариф.</summary>
    public static string IncludedInPlanText => Tr.T("Входит в ваш тариф", "Сиздин тарифке кирет", "Included in your plan", "Tarifinize dahil", "Tarifingizga kiradi");

    /// <summary>«Весы» входят в тариф: «Стандарт» и любой неизвестный код (и пока тариф не получен). На start / mini / custom — платное дополнение.</summary>
    public static bool ScalesIncludedInPlan => CurrentPlanCode is not (PlanCodeStart or PlanCodeMini or PlanCodeCustom);

    /// <summary>Приложение (Avalonia) сообщает, что весы уже настроены (label-scales.json: адрес задан, или включена автоотправка, или есть отправленные товары) —
    /// Infrastructure про LabelScaleStore не знает. null — приложение ещё не сказало (льготу не решаем).</summary>
    public static Func<bool>? ScalesInUseProbe { get; set; }

    /// <summary>Сегодняшняя дата для льготы; тесты подменяют.</summary>
    internal static Func<DateTime>? TodayOverride { get; set; }

    private static DateTime Today => (TodayOverride?.Invoke() ?? DateTime.Now).Date;

    /// <summary>Сохранение настроек после решения о льготе; тесты подменяют (иначе в файл настроек тестового прогона попадают временные значения других полей).</summary>
    internal static Action SaveSettings { get; set; } = () => UserPreferences.Instance.SaveToDisk();

    private static readonly object ScalesGraceSync = new();

    /// <summary>Сколько дней доступа к «Весам» получают те, кто ими уже пользовался (мягкий переход на платное дополнение).</summary>
    public const int ScalesGraceDays = 30;

    // 2026-12-04 (этап 4 «касса и программа владельца вместе»): у действующих клиентов льготу уже решила программа владельца и записала в свой user-settings.json.
    // Касса на «Старте», «Мини» и «Своё» читает эту дату (только чтение, только той же компании) и свою заново не выдаёт — иначе 30 дней начинались бы дважды.
    private static DateTime? OwnerProgramScalesGrace =>
        AppMode.IsOwner || AppMode.OwnerSectionsInKassa || ScalesIncludedInPlan ? null : UserPreferences.OwnerProgramScalesGraceUntil;

    private static DateTime? ScalesGraceDate => new[] { UserPreferences.Instance.ScalesGraceUntil, OwnerProgramScalesGrace }.Max();

    /// <summary>Льгота идёт: дата в user-settings.json (в кассе — и в настройках программы владельца этого ПК) не раньше сегодняшней (включительно).</summary>
    public static bool ScalesGraceActive => ScalesGraceDate is { } until && until.Date >= Today;

    /// <summary>Дата конца льготы, пока она идёт (для плашки «подключите до дд.мм»); иначе null.</summary>
    public static DateTime? ScalesGraceUntilDate => ScalesGraceActive ? ScalesGraceDate!.Value.Date : null;

    /// <summary>Один раз решает, нужна ли льгота: тариф платный для весов, дополнение не куплено (список addons получен), и весы уже настроены → сегодня + 30 дней; иначе записывается «льготы нет»
    /// (вчерашняя дата), и больше не решается — льгота не повторяется. «Стандарт» и неизвестный тариф ничего не получают и ничего не пишут. true — льгота выдана сейчас.</summary>
    public static bool EnsureScalesGraceDecided()
    {
        lock (ScalesGraceSync)
        {
            var prefs = UserPreferences.Instance;
            if (prefs.ScalesGraceUntil is not null || ScalesIncludedInPlan || ScalesAutonomousKassa || prefs.ScalesUnlocked || OwnerProgramScalesGrace is not null)
                return false;
            if (!ServerAddons.IsLoaded(prefs.LastDataAccountKey) || ScalesInUseProbe is not { } probe)
                return false; // не знаем, куплено ли дополнение / приложение ещё не готово — решим позже
            var inUse = false;
            try { inUse = probe(); }
            catch (Exception ex) { PosLogger.Log($"Весы: льгота — настроены ли весы, не прочитано ({ex.Message}).", "WARNING"); return false; }
            prefs.ScalesGraceUntil = inUse ? Today.AddDays(ScalesGraceDays) : Today.AddDays(-1);
            SaveSettings();
            PosLogger.Log(inUse
                ? $"Весы: тариф «{CurrentPlanDisplayName}», дополнение не куплено, весы уже настроены — доступ без оплаты до {prefs.ScalesGraceUntil:dd.MM.yyyy} (льгота {ScalesGraceDays} дней)."
                : $"Весы: тариф «{CurrentPlanDisplayName}», весы не настроены — льготы нет (дополнение подключается отдельно).", "SCALES");
            return inUse;
        }
    }

    /// <summary>Можно ли отправлять цены/PLU на весы и открывать окно «Весы». Открыто, если: весы входят в тариф; ИЛИ дополнение куплено (серийный ключ или kassa-scales на сервере);
    /// ИЛИ у компании на сервере включён пакет scales; ИЛИ список дополнений ещё не получен (нет связи / не загружен — не закрываем, как у редактора этикеток);
    /// ИЛИ идёт льгота для тех, кто уже пользовался весами.</summary>
    public static bool CanUseScales
    {
        get
        {
            if (ScalesIncludedInPlan || ScalesAutonomousKassa)
                return true;
            if (ScalesOneFreePlan) // 2026-12-12 (решение владельца): на «Старте» одни весы — без покупки (настройка, отправка PLU, продажа по штрихкоду весов); несколько — ScalesMultiOpen
                return true;
            var prefs = UserPreferences.Instance;
            if (prefs.ScalesUnlocked)
                return true;
            if (CompanyHasFeature("scales")) // 2026-12-10: и модуль «Этикетки и весы»
                return true;
            if (!ServerAddons.IsLoaded(prefs.LastDataAccountKey))
                return true;
            EnsureScalesGraceDecided();
            return ScalesGraceActive;
        }
    }

    // 2026-12-12 (решение владельца: «Весы на тарифе Старт верни, пусть будет, но только 1, а если хотят несколько — это уже платно»): на «Старте» одни весы бесплатны, второе и следующие весы — модуль «Этикетки и весы» (labels_scales).
    // «Мини» и «Своё» — как было (весы платные целиком), «Стандарт» — входит. Этикетки и ценники (PaidTool.LabelPrinter, редактор) остаются платными и на «Старте».
    /// <summary>«Старт» (по названию тарифа или коду start): здесь без покупки доступны ровно одни весы.</summary>
    public static bool ScalesOneFreePlan => StartPlanPolicy.Enabled && (IsStartTariff || CurrentPlanCode == PlanCodeStart);

    /// <summary>Сколько весов с этикетками бесплатно на «Старте» (первые весы списка).</summary>
    public const int ScalesFreeCountOnStart = 1;

    /// <summary>Можно ли иметь НЕСКОЛЬКО весов: везде, кроме «Старта»; на «Старте» — модуль «Этикетки и весы» (или ключ, или функция компании scales). Список дополнений не получен — не закрываем (как у <see cref="CanUseScales"/>).</summary>
    public static bool ScalesMultiOpen
    {
        get
        {
            if (!ScalesOneFreePlan || ScalesAutonomousKassa)
                return true;
            var prefs = UserPreferences.Instance;
            return prefs.ScalesUnlocked || CompanyHasFeature("scales") || !ServerAddons.IsLoaded(prefs.LastDataAccountKey);
        }
    }

    /// <summary>Можно ли ДОБАВИТЬ ещё одни весы, если сейчас их <paramref name="currentCount"/>: первые — всегда, следующие на «Старте» — только с модулем. Уже настроенные весы (в том числе несколько, заведённые до этого правила) не отключаются.</summary>
    // 2026-12-13 (аудит 13.12, С-4): ДОБАВИТЬ вторые весы можно только когда модуль/ключ/функция компании подтверждены; «список дополнений не загружен» (нет связи при первом запуске) здесь считается за «закрыто» —
    // иначе вторые весы добавлялись бесплатно и дальше оставались как «уже настроенные». Показ и работа уже настроенных весов (ScalesMultiOpen) не меняются.
    public static bool CanAddScale(int currentCount) => currentCount < ScalesFreeCountOnStart || ScalesMultiConfirmed;

    // 2026-12-13 (аудит 13.12, Н-3): на «Старте» без модуля «Этикетки и весы» товары уходят только на первые N весов списка, где N = max(1, число весов в снимке «до схемы»).
    // Весы, заведённые во время пробы (после снимка), без модуля больше не получают товары (настройки не стираются; после покупки модуля работают). Снимок не взят или числа в нём нет — не ограничиваем (старое правило, клиента не обижаем).
    /// <summary>Сколько первых весов списка могут получать товары (ручная и автоотправка) при текущем тарифе; int.MaxValue — без ограничения.</summary>
    public static int ScalesSendLimit =>
        ScalesMultiOpen ? int.MaxValue : StartSchemeGrandfather.ScalesCount is { } before ? Math.Max(ScalesFreeCountOnStart, before) : int.MaxValue;

    /// <summary>Весы с этим номером в списке (с нуля) могут получать товары: в пределах <see cref="ScalesSendLimit"/>.</summary>
    public static bool CanSendToScale(int indexInList) => indexInList < ScalesSendLimit;

    /// <summary>Несколько весов подтверждены: не «Старт» (или автономная касса), либо куплен ключ / модуль / функция компании scales. Без «не загружено — не закрываем».</summary>
    public static bool ScalesMultiConfirmed => !ScalesOneFreePlan || ScalesAutonomousKassa || UserPreferences.Instance.ScalesUnlocked || CompanyHasFeature("scales");

    // 2026-12-04 (решение владельца, этап 4 плана «касса и программа владельца вместе»): на «Старте», «Мини» и «Своё» у кого весы куплены (или идёт льгота), вкладка
    // «Весы с этикетками», отправка цен и автоотправка есть и в кассе. Решение 29.11 «отправку на весы убрать из кассы» отменено только для этих трёх тарифов.
    /// <summary>Весы с этикетками — в КАССЕ. Строже, чем <see cref="CanUseScales"/>: кто не купил (и пока список купленного не получен), не видит в кассе ничего нового.
    /// 2026-12-05: кроме автономной кассы (<see cref="ScalesAutonomousKassa"/>) — там весы всегда.</summary>
    public static bool ScalesInKassa
    {
        get
        {
            if (ScalesAutonomousKassa)
                return true;
            if (AppMode.IsOwner)
                return false;
            if (ScalesIncludedInPlan) // 2026-12-16 (решение владельца: «верни весы в программу кассира»): на «Стандарте» весы входят в тариф и работают и в кассе
                return ScalesStandardInKassa;
            if (ScalesOneFreePlan) // 2026-12-12: на «Старте» одни весы — и в кассе (настройка владельцем или администратором, отправка PLU)
                return true;
            if (UserPreferences.Instance.ScalesUnlocked || CompanyHasFeature("scales"))
                return true;
            EnsureScalesGraceDecided();
            return ScalesGraceActive;
        }
    }

    // 2026-12-05 (решение владельца): в автономном режиме программы владельца нет — весы с этикетками (вкладка, отправка, автоотправка) снова в кассе, как в 1.17.99;
    // тарифы NurCRM (в том числе сохранённое название тарифа прежнего входа) и покупка дополнения на неё не действуют. Облачный режим не меняется.
    /// <summary>Касса в автономном режиме (без NurCRM): весы с этикетками — всегда здесь.</summary>
    public static bool ScalesAutonomousKassa => !AppMode.IsOwner && AppMode.OwnerSectionsInKassa;

    /// <summary>2026-12-16 (решение владельца): касса на «Стандарте» (весы входят в тариф) — окно «Весы», отправка и автоотправка есть и в кассе, без покупки модуля. Тариф должен быть ИЗВЕСТЕН
    /// (код получен или в прошлый вход этой компании был «Стандарт»): пока тариф не получен, платная «Старт»-касса вкладку весов не видит.</summary>
    public static bool ScalesStandardInKassa => !AppMode.IsOwner && !AppMode.OwnerSectionsInKassa && ScalesIncludedInPlan && (CurrentPlanCode is not null || AllIncludedInPlan);

    /// <summary>Есть ли в этой программе отправка товаров и цен на весы: программа владельца — всегда (дальше действует <see cref="CanUseScales"/>), касса — <see cref="ScalesInKassa"/>.</summary>
    public static bool ScalesSendingHere => AppMode.IsOwner || ScalesInKassa;

    // 2026-12-04 (решение владельца): не купившим на «Старте», «Мини» и «Своё» в Маркетплейсе кассы нужна плитка «Весы» с замком и ценой — иначе купить из кассы неоткуда.
    /// <summary>Касса на тарифе, где весы с этикетками подключаются отдельно и после покупки работают здесь (куплено или ещё нет).</summary>
    public static bool ScalesPlanForKassa => !AppMode.IsOwner && !AppMode.OwnerSectionsInKassa && !ScalesIncludedInPlan;

    /// <summary>2026-12-05: тексты Маркетплейса «где делается» называют и кассу — где весы в кассе есть или покупаются (включая автономную).</summary>
    public static bool ScalesTextsNameKassa => ScalesPlanForKassa || ScalesAutonomousKassa || ScalesStandardInKassa; // 2026-12-16: и «Стандарт» в кассе

    // 2026-12-04 (решение владельца): настройка весов с этикетками в кассе — только вошедшему владельцу или администратору (по роли из профиля). Взвешивание
    // и автоотправка, включённая владельцем, от роли не зависят: они смотрят на ScalesInKassa.
    /// <summary>Можно ли ЗДЕСЬ и СЕЙЧАС настраивать весы с этикетками (вкладка, окно «Весы», копия настроек): программа владельца — всегда, касса — где есть весы и вошёл владелец или администратор.</summary>
    // 2026-12-05: в автономном режиме ролей NurCRM нет (профиль пуст, учётная запись одна — локальный владелец), поэтому роль там не проверяется.
    public static bool ScalesSetupHere => AppMode.IsOwner || ScalesInKassa && (ScalesAutonomousKassa || EmployeeAccessGate.CurrentUserIsOwnerOrAdmin());

    public static string ScalesLockedMessage =>
        Tr.T("Отправка цен на весы входит в тариф «Стандарт». На «Старте», «Мини» и «Своё» она подключается отдельно в Маркетплейсе.",
             "Таразага баа жөнөтүү «Стандарт» тарифине кирет. «Старт», «Мини» жана «Өзүмдүкү» тарифтеринде ал Маркетплейсте өзүнчө туташтырылат.",
             "Sending prices to scales is included in the “Standard” plan. On “Start”, “Mini” and “Custom” it is connected separately in the Marketplace.",
             "Tartılara fiyat gönderimi «Standart» tarifesine dahildir. «Start», «Mini» ve «Özel» tarifelerde Marketplace'ten ayrıca bağlanır.",
             "Tarozilarga narx yuborish «Standart» tarifiga kiradi. «Start», «Mini» va «O'zimniki» tariflarida u Marketpleysda alohida ulanadi.");

    /// <summary>Телеграм-бот владельца (2026-09-22). Правило, заданное владельцем: НОВЫЕ функции
    /// входят в «Стандарт», а на «Старт» покупаются в Маркетплейсе. Базовая касса — продажи,
    /// чеки, склад, печать — остаётся бесплатной на любом тарифе.</summary>
    public static bool CanUseTelegramBot => !PaidOnlyIfBought || UserPreferences.Instance.TelegramBotUnlocked || CompanyHasFeature("telegram_bot"); // 2026-12-04: купленный пакет сервера

    public static string TelegramBotLockedMessage =>
        Tr.T("Телеграм-бот владельца входит в тариф «Стандарт». На «Старт» его можно активировать в Маркетплейсе.",
             "Ээсинин телеграм-боту «Стандарт» тарифине кирет. «Старт» тарифинде аны Маркетплейсте иштетүүгө болот.", "The owner's Telegram bot is included in the “Standard” plan. On “Start”, it can be activated in the Marketplace.", "İşletme sahibinin Telegram botu «Standart» tarifesine dahildir. «Start» tarifesinde Marketplace'ten etkinleştirilebilir.", "Egasining Telegram-boti «Standart» tarifiga kiradi. «Start» tarifida uni Marketpleysda faollashtirish mumkin.");

    /// <summary>2026-10-05, владелец: «почему на тарифе Старт отображаются ИИ-чаты и телеграм-боты — строго соблюдай
    /// разделение тарифов». ИИ (советник в программе владельца, ИИ в Telegram-боте, голосовой ИИ, поиск в интернете
    /// и фото товаров через ИИ) — «Стандарт» и выше; на «Старте» — пакет «ИИ» из Маркетплейса.</summary>
    public static bool CanUseAi => HasPack(Packs.Ai);

    public static string AiLockedMessage =>
        Tr.T("ИИ-советник и ИИ в боте входят в тариф «Стандарт». На «Старт» их можно подключить в Маркетплейсе.",
             "ИИ-кеңешчи жана боттогу ИИ «Стандарт» тарифине кирет. «Старт» тарифинде аларды Маркетплейсте туташтырууга болот.",
             "The AI advisor and the bot's AI are included in the “Standard” plan. On “Start”, they can be connected in the Marketplace.",
             "Yapay zekâ danışmanı ve bottaki yapay zekâ «Standart» tarifesine dahildir. «Start» tarifesinde Marketplace'ten bağlanabilir.",
             "SI maslahatchi va botdagi SI «Standart» tarifiga kiradi. «Start» tarifida ularni Marketpleysda ulash mumkin.");

    /// <summary>Расширенные итоги смены: возвраты, списания, расход, оплата долгов и скидки.</summary>
    public static bool CanUseShiftAnalytics => !PaidOnlyIfBought || UserPreferences.Instance.ShiftAnalyticsUnlocked || CompanyHasFeature("shift_analytics");

    public static string ShiftAnalyticsLockedMessage =>
        Tr.T("Расширенные итоги смены входят в тариф «Стандарт». На «Старт» их можно активировать в Маркетплейсе.",
             "Сменанын кеңейтилген жыйынтыктары «Стандарт» тарифине кирет. «Старт» тарифинде аларды Маркетплейсте иштетүүгө болот.", "Extended shift totals are included in the “Standard” plan. On “Start”, they can be activated in the Marketplace.", "Genişletilmiş vardiya sonuçları «Standart» tarifesine dahildir. «Start» tarifesinde Marketplace'ten etkinleştirilebilir.", "Smenaning kengaytirilgan yakunlari «Standart» tarifiga kiradi. «Start» tarifida ularni Marketpleysda faollashtirish mumkin.");

    /// <summary>Выгрузка аналитики продаж и склада в Excel и Word с графиками.</summary>
    public static bool CanUseAnalyticsExport => !PaidOnlyIfBought || UserPreferences.Instance.AnalyticsExportUnlocked || CompanyHasFeature("analytics_export");

    public static string AnalyticsExportLockedMessage =>
        Tr.T("Выгрузка аналитики в Excel и Word входит в тариф «Стандарт». На «Старт» её можно активировать в Маркетплейсе.",
             "Аналитиканы Excel жана Word'ко чыгаруу «Стандарт» тарифине кирет. «Старт» тарифинде аны Маркетплейсте иштетүүгө болот.", "Exporting analytics to Excel and Word is included in the “Standard” plan. On “Start”, it can be activated in the Marketplace.", "Analizlerin Excel ve Word'e aktarılması «Standart» tarifesine dahildir. «Start» tarifesinde Marketplace'ten etkinleştirilebilir.", "Analitikani Excel va Word'ga eksport qilish «Standart» tarifiga kiradi. «Start» tarifida uni Marketpleysda faollashtirish mumkin.");
}
