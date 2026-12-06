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
    private static string? CachedPlanName =>
        UserPreferences.Instance.LastKnownPlanName is { Length: > 0 } name ? name.Trim() : null;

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
                UserPreferences.Instance.LastKnownPlanName = live;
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
    /// <summary>Платное открыто только купленное: «Старт», а также «Мини» и «Своё», когда список купленного получен с сервера.</summary>
    public static bool PaidOnlyIfBought =>
        IsStartTariff
        || (CurrentPlanCode is PlanCodeMini or PlanCodeCustom
            && CompanyInfoService.LastCompany?.Features is not null
            && ServerAddons.IsLoaded(UserPreferences.Instance.LastDataAccountKey));

    private static bool CompanyHasFeature(string code) =>
        CompanyInfoService.LastCompany?.Features?.Contains(code, StringComparer.OrdinalIgnoreCase) ?? false;

    /// <summary>2026-10-05, владелец: «всё, что есть на тарифе «Стандарт», можно подключить и на «Старт», но абонплата за
    /// каждую услугу добавляется по 400 сом + подключение (активация) 1500 сом». Пакеты функций «Стандарта» — открываются на
    /// «Старте» серийным ключом в Маркетплейс → Доп. функции (LicenseKeys, slug пакета), список — UserPreferences.UnlockedPacks.</summary>
    public const int PackActivationFee = 1500, PackMonthlyFee = 400;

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

    public static string PackPriceLabel =>
        Tr.T($"🔒 Подключить — {PackActivationFee} сом + {PackMonthlyFee} сом/мес", $"🔒 Туташтыруу — {PackActivationFee} сом + {PackMonthlyFee} сом/ай",
             $"🔒 Connect — {PackActivationFee} som + {PackMonthlyFee} som/mo", $"🔒 Bağla — {PackActivationFee} som + {PackMonthlyFee} som/ay",
             $"🔒 Ulash — {PackActivationFee} so'm + {PackMonthlyFee} so'm/oy");

    /// <summary>Раздел «Клиенты» — на сайте скрыт для «Старт» в секторе «Магазин». 2026-10-05: подключается пакетом.</summary>
    public static bool CanViewClients => HasPack(Packs.Clients);

    /// <summary>Продажи, финансы, аналитика, ABC, прибыль и деньги, продажи в убыток, план продаж.</summary>
    public static bool CanUseSalesAnalytics => HasPack(Packs.SalesAnalytics);

    public static bool CanUseRestock => HasPack(Packs.Restock);

    public static bool CanUseSalary => HasPack(Packs.Salary);

    // 2026-12-03 (задача владельца «Добавь долг в тарифе старт облегченную»): долг делится на две части одним правилом здесь.
    // Облегчённый долг — на любом тарифе бесплатно: продажа «в долг» (покупатель, предоплата), приём оплаты долга, список должников с чеками.
    // Полный пакет (ключ / функция компании / тариф выше «Старта») — как раньше: отложенные чеки, напоминания, давность долгов, долги в «Клиентах».
    // Рассрочка в пакет не входит — она зависит от сферы магазина (CanSellOnInstallment ниже).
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

    public static string ClientsLockedMessage =>
        Tr.T("Раздел «Клиенты» входит в тариф «Стандарт». На «Старт» его можно подключить в Маркетплейс → Доп. функции.",
             "«Кардарлар» бөлүмү «Стандарт» тарифине кирет. «Старт» тарифинде аны Маркетплейс → Кошумча функциялар бөлүмүндө туташтырууга болот.",
             "The “Customers” section is included in the “Standard” plan. On “Start”, it can be connected in Marketplace → Extras.",
             "«Müşteriler» bölümü «Standart» tarifesine dahildir. «Start» tarifesinde Marketplace → Ek özellikler bölümünden bağlanabilir.",
             "«Mijozlar» bo'limi «Standart» tarifiga kiradi. «Start» tarifida uni Marketpleys → Qo'shimcha funksiyalar bo'limida ulash mumkin.");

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
            return PlanCodeByName(CurrentPlanName is { Length: > 0 } live ? live : CachedPlanName);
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
                return CurrentPlanName is not { Length: > 0 } // незнакомое название тарифа — не «Стандарт»
                       && prefs.StandardPlanCompanyKey is { Length: > 0 } seen && seen == prefs.LastDataAccountKey;
            if (CompanyInfoService.LastCompany?.Id is { Length: > 0 } id)
            {
                var key = AppPaths.CompanyKey(id);
                if (code == PlanCodeStandard)
                    prefs.StandardPlanCompanyKey = key;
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
            var prefs = UserPreferences.Instance;
            if (prefs.ScalesUnlocked)
                return true;
            if (CompanyInfoService.LastCompany?.Features?.Contains("scales", StringComparer.OrdinalIgnoreCase) ?? false)
                return true;
            if (!ServerAddons.IsLoaded(prefs.LastDataAccountKey))
                return true;
            EnsureScalesGraceDecided();
            return ScalesGraceActive;
        }
    }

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
            if (AppMode.IsOwner || ScalesIncludedInPlan)
                return false;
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

    /// <summary>Есть ли в этой программе отправка товаров и цен на весы: программа владельца — всегда (дальше действует <see cref="CanUseScales"/>), касса — <see cref="ScalesInKassa"/>.</summary>
    public static bool ScalesSendingHere => AppMode.IsOwner || ScalesInKassa;

    // 2026-12-04 (решение владельца): не купившим на «Старте», «Мини» и «Своё» в Маркетплейсе кассы нужна плитка «Весы» с замком и ценой — иначе купить из кассы неоткуда.
    /// <summary>Касса на тарифе, где весы с этикетками подключаются отдельно и после покупки работают здесь (куплено или ещё нет).</summary>
    public static bool ScalesPlanForKassa => !AppMode.IsOwner && !AppMode.OwnerSectionsInKassa && !ScalesIncludedInPlan;

    /// <summary>2026-12-05: тексты Маркетплейса «где делается» называют и кассу — где весы в кассе есть или покупаются (включая автономную).</summary>
    public static bool ScalesTextsNameKassa => ScalesPlanForKassa || ScalesAutonomousKassa;

    // 2026-12-04 (решение владельца): настройка весов с этикетками в кассе — только вошедшему владельцу или администратору (по роли из профиля). Взвешивание
    // и автоотправка, включённая владельцем, от роли не зависят: они смотрят на ScalesInKassa.
    /// <summary>Можно ли ЗДЕСЬ и СЕЙЧАС настраивать весы с этикетками (вкладка, окно «Весы», копия настроек): программа владельца — всегда, касса — где есть весы и вошёл владелец или администратор.</summary>
    // 2026-12-05: в автономном режиме ролей NurCRM нет (профиль пуст, учётная запись одна — локальный владелец), поэтому роль там не проверяется.
    public static bool ScalesSetupHere => AppMode.IsOwner || ScalesInKassa && (ScalesAutonomousKassa || EmployeeAccessGate.CurrentUserIsOwnerOrAdmin());

    public static string ScalesLockedMessage =>
        Tr.T("Отправка цен на весы входит в тариф «Стандарт». На «Старте», «Мини» и «Своё» она подключается отдельно в Маркетплейс → Доп. функции.",
             "Таразага баа жөнөтүү «Стандарт» тарифине кирет. «Старт», «Мини» жана «Өзүмдүкү» тарифтеринде ал Маркетплейс → Кошумча функциялар бөлүмүндө өзүнчө туташтырылат.",
             "Sending prices to scales is included in the “Standard” plan. On “Start”, “Mini” and “Custom” it is connected separately in Marketplace → Extras.",
             "Tartılara fiyat gönderimi «Standart» tarifesine dahildir. «Start», «Mini» ve «Özel» tarifelerde Marketplace → Ek özellikler bölümünden ayrıca bağlanır.",
             "Tarozilarga narx yuborish «Standart» tarifiga kiradi. «Start», «Mini» va «O'zimniki» tariflarida u Marketpleys → Qo'shimcha funksiyalar bo'limida alohida ulanadi.");

    /// <summary>Телеграм-бот владельца (2026-09-22). Правило, заданное владельцем: НОВЫЕ функции
    /// входят в «Стандарт», а на «Старт» покупаются в Маркетплейсе. Базовая касса — продажи,
    /// чеки, склад, печать — остаётся бесплатной на любом тарифе.</summary>
    public static bool CanUseTelegramBot => !PaidOnlyIfBought || UserPreferences.Instance.TelegramBotUnlocked || CompanyHasFeature("telegram_bot"); // 2026-12-04: купленный пакет сервера

    public static string TelegramBotLockedMessage =>
        Tr.T("Телеграм-бот владельца входит в тариф «Стандарт». На «Старт» его можно активировать в Маркетплейс → Доп. функции.",
             "Ээсинин телеграм-боту «Стандарт» тарифине кирет. «Старт» тарифинде аны Маркетплейс → Кошумча функциялар бөлүмүндө иштетүүгө болот.", "The owner's Telegram bot is included in the “Standard” plan. On “Start”, it can be activated in Marketplace → Extras.", "İşletme sahibinin Telegram botu «Standart» tarifesine dahildir. «Start» tarifesinde Marketplace → Ek özellikler bölümünden etkinleştirilebilir.", "Egasining Telegram-boti «Standart» tarifiga kiradi. «Start» tarifida uni Marketpleys → Qo'shimcha funksiyalar bo'limida faollashtirish mumkin.");

    /// <summary>2026-10-05, владелец: «почему на тарифе Старт отображаются ИИ-чаты и телеграм-боты — строго соблюдай
    /// разделение тарифов». ИИ (советник в программе владельца, ИИ в Telegram-боте, голосовой ИИ, поиск в интернете
    /// и фото товаров через ИИ) — «Стандарт» и выше; на «Старте» — пакет «ИИ» из Маркетплейса.</summary>
    public static bool CanUseAi => HasPack(Packs.Ai);

    public static string AiLockedMessage =>
        Tr.T("ИИ-советник и ИИ в боте входят в тариф «Стандарт». На «Старт» их можно подключить в Маркетплейс → Доп. функции.",
             "ИИ-кеңешчи жана боттогу ИИ «Стандарт» тарифине кирет. «Старт» тарифинде аларды Маркетплейс → Кошумча функциялар бөлүмүндө туташтырууга болот.",
             "The AI advisor and the bot's AI are included in the “Standard” plan. On “Start”, they can be connected in Marketplace → Extras.",
             "Yapay zekâ danışmanı ve bottaki yapay zekâ «Standart» tarifesine dahildir. «Start» tarifesinde Marketplace → Ek özellikler bölümünden bağlanabilir.",
             "SI maslahatchi va botdagi SI «Standart» tarifiga kiradi. «Start» tarifida ularni Marketpleys → Qo'shimcha funksiyalar bo'limida ulash mumkin.");

    /// <summary>Расширенные итоги смены: возвраты, списания, расход, оплата долгов и скидки.</summary>
    public static bool CanUseShiftAnalytics => !PaidOnlyIfBought || UserPreferences.Instance.ShiftAnalyticsUnlocked || CompanyHasFeature("shift_analytics");

    public static string ShiftAnalyticsLockedMessage =>
        Tr.T("Расширенные итоги смены входят в тариф «Стандарт». На «Старт» их можно активировать в Маркетплейс → Доп. функции.",
             "Сменанын кеңейтилген жыйынтыктары «Стандарт» тарифине кирет. «Старт» тарифинде аларды Маркетплейс → Кошумча функциялар бөлүмүндө иштетүүгө болот.", "Extended shift totals are included in the “Standard” plan. On “Start”, they can be activated in Marketplace → Extras.", "Genişletilmiş vardiya sonuçları «Standart» tarifesine dahildir. «Start» tarifesinde Marketplace → Ek özellikler bölümünden etkinleştirilebilir.", "Smenaning kengaytirilgan yakunlari «Standart» tarifiga kiradi. «Start» tarifida ularni Marketpleys → Qo'shimcha funksiyalar bo'limida faollashtirish mumkin.");

    /// <summary>Выгрузка аналитики продаж и склада в Excel и Word с графиками.</summary>
    public static bool CanUseAnalyticsExport => !PaidOnlyIfBought || UserPreferences.Instance.AnalyticsExportUnlocked || CompanyHasFeature("analytics_export");

    public static string AnalyticsExportLockedMessage =>
        Tr.T("Выгрузка аналитики в Excel и Word входит в тариф «Стандарт». На «Старт» её можно активировать в Маркетплейс → Доп. функции.",
             "Аналитиканы Excel жана Word'ко чыгаруу «Стандарт» тарифине кирет. «Старт» тарифинде аны Маркетплейс → Кошумча функциялар бөлүмүндө иштетүүгө болот.", "Exporting analytics to Excel and Word is included in the “Standard” plan. On “Start”, it can be activated in Marketplace → Extras.", "Analizlerin Excel ve Word'e aktarılması «Standart» tarifesine dahildir. «Start» tarifesinde Marketplace → Ek özellikler bölümünden etkinleştirilebilir.", "Analitikani Excel va Word'ga eksport qilish «Standart» tarifiga kiradi. «Start» tarifida uni Marketpleys → Qo'shimcha funksiyalar bo'limida faollashtirish mumkin.");
}
