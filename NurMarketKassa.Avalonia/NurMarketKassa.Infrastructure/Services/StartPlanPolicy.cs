namespace NurMarketKassa.Services;

/// <summary>2026-12-11 (решения владельца 11.12, схема «Старт» = самый минимум): правила, по которым касса читает модули сервера на «Старте», «Мини» и «Своё»
/// (то есть там, где платное открыто только купленное — <see cref="TariffGate.PaidOnlyIfBought"/>). «Стандарт» не затрагивается.
/// • Льгота «по старым условиям» (source = "legacy", legacy_days) на этих тарифах не действует: касса её не показывает и не применяет, функция платная с ценой сервера.
/// • «Бесплатно», пришедшее с сервера (free_on_plan, source = "default"), на «Старте» не принимается для небазовых функций: показывается цена или «Платно — цена уточняется»
///   (доступ по такому признаку закрывается только на самом «Старте»: у «Своё» и «Мини» состав задаёт конструктор тарифа).
/// Всё за одним флагом, включённым по умолчанию: <see cref="Enabled"/>. Выключить — переменная среды NURMARKET_KEEP_LEGACY=1 (вернуть прежнее поведение до выпуска исправления на сервере).</summary>
public static class StartPlanPolicy
{
    private static bool? _override;

    /// <summary>Флаг правила «Старта». По умолчанию включён; NURMARKET_KEEP_LEGACY=1 — выключен (льгота снова действует).</summary>
    public static bool Enabled => _override ?? !string.Equals(Environment.GetEnvironmentVariable("NURMARKET_KEEP_LEGACY"), "1", StringComparison.Ordinal);

    /// <summary>Только для тестов.</summary>
    internal static void SetForTests(bool? value) => _override = value;

    /// <summary>Правила действуют прямо сейчас: флаг включён и тариф «Старт», «Мини» или «Своё» (платное открыто только купленное).</summary>
    public static bool Active => Enabled && TariffGate.PaidOnlyIfBought;

    /// <summary>Строго «Старт» (не «Мини» и не «Своё»): здесь «бесплатно с сервера» не принимается и для доступа.</summary>
    public static bool StrictStart => Enabled && TariffGate.IsStartTariff;

    /// <summary>Льгота «по старым условиям».</summary>
    public static bool IsLegacy(FuncModule m) => string.Equals(m.Source, "legacy", StringComparison.OrdinalIgnoreCase);

    /// <summary>Сервер говорит «входит в тариф / бесплатно»: free_on_plan или source = "default" (но не куплено, добавлено владельцем и не проба).</summary>
    public static bool ServerSaysFree(FuncModule m) =>
        m.Source is not ("added" or "purchased" or "trial") && (m.FreeOnPlan || string.Equals(m.Source, "default", StringComparison.OrdinalIgnoreCase));

    /// <summary>Модуль на этом тарифе не принимается как включённый: льгота (все платные тарифы) или «бесплатно с сервера» (только «Старт»).</summary>
    // 2026-12-11 (решение владельца, вечер): льгота «по старым условиям» снимается только на «Старте»; на «Мини» и «Своё» обещанные 60 дней сохраняются.
    public static bool IsIgnored(FuncModule m) => IsIgnored(m, StrictStart, StrictStart);

    internal static bool IsIgnored(FuncModule m, bool ignoreLegacy, bool ignoreFree) => (ignoreLegacy && IsLegacy(m)) || (ignoreFree && ServerSaysFree(m));

    // 2026-12-26 (аудит «Старта», Б4): правило «на «Старте» бесплатное с сервера и льготу не принимаем» действовало только для users/func-modules/. Платные модули из users/company/modules/
    // («Мясной отдел», «Ремонт», Trade-in, ИИ-контроль кассы, ИИ-закупщик) и дополнения kassa-* с source "tariff" открывались по признаку «входит в тариф» на любом тарифе. Теперь на самом
    // «Старте» их открывает только то, что владелец купил, добавил сам или взял на пробу (purchased / added / trial), а у kassa-* — всё, кроме «входит в тариф» / «по умолчанию» / «по старым условиям».
    // Модули сферы (варианты, упаковки, дробное количество и т. п.) — базовые и бесплатные, их правило не трогает.
    /// <summary>Платные модули Маркетплейса из users/company/modules/, к которым на «Старте» применяется правило <see cref="AcceptedOnStart"/>.</summary>
    public static readonly string[] PaidCompanyModules = { ModuleIds.MeatCounter, ModuleIds.Repair, ModuleIds.TradeIn, ModuleIds.AiCashControl, ModuleIds.AiProcurement };

    /// <summary>Источник модуля, который на «Старте» считается покупкой: куплено, добавлено владельцем, проба.</summary>
    public static bool AcceptedOnStart(string? source) =>
        source is not null && (source.Equals("purchased", StringComparison.OrdinalIgnoreCase) || source.Equals("added", StringComparison.OrdinalIgnoreCase)
                               || source.Equals("trial", StringComparison.OrdinalIgnoreCase));

    /// <summary>Платный модуль компании (users/company/modules/) на этом тарифе не принимается: строго «Старт», модуль платный, источник — не покупка.</summary>
    public static bool IgnoresCompanyModule(string id, string? source) => IgnoresCompanyModule(id, source, StrictStart);

    internal static bool IgnoresCompanyModule(string id, string? source, bool strictStart) =>
        strictStart && Array.Exists(PaidCompanyModules, m => m.Equals(id, StringComparison.OrdinalIgnoreCase)) && !AcceptedOnStart(source);

    /// <summary>Дополнение kassa-* на этом тарифе не принимается: строго «Старт» и сервер включил его тарифом / по умолчанию / по старым условиям (а не ключом, пробой, поддержкой, промокодом, покупкой).</summary>
    public static bool IgnoresAddonSource(string? source) => IgnoresAddonSource(source, StrictStart);

    internal static bool IgnoresAddonSource(string? source, bool strictStart) =>
        strictStart && source is not null && (source.Equals("tariff", StringComparison.OrdinalIgnoreCase) || source.Equals("default", StringComparison.OrdinalIgnoreCase)
                                              || source.Equals("legacy", StringComparison.OrdinalIgnoreCase));

    /// <summary>Модуль включён с учётом правил «Старта» (для плиток и таблицы тарифа).</summary>
    public static bool IsEnabled(FuncModule m) => m.Enabled && !IsIgnored(m);

    /// <summary>Сервер считает модуль бесплатным, а касса на этом тарифе этому не верит: плитка показывает цену, а не «Входит в тариф».</summary>
    public static bool DistrustFree(FuncModule m) => Active && (m.FreeOnPlan || string.Equals(m.Source, "default", StringComparison.OrdinalIgnoreCase));

    /// <summary>Какие из пришедших с сервера модулей помечены «бесплатно» (free_on_plan или source = "default") — для списка Умару. Пусто — ответа сервера нет.</summary>
    public static IReadOnlyList<string> ServerFreeModules() =>
        FuncModules.Snapshot?.Items.Where(m => m.FreeOnPlan || string.Equals(m.Source, "default", StringComparison.OrdinalIgnoreCase)).Select(m => m.Id).ToList()
        ?? new List<string>();

    /// <summary>Модули, которые касса получила как «по старым условиям» — что у этого клиента закроется (для отчёта и подсказки).</summary>
    public static IReadOnlyList<FuncModule> LegacyModules() => FuncModules.Snapshot?.Items.Where(m => IsLegacy(m) && m.Enabled).ToList() ?? new List<FuncModule>();
}
