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
    // 2026-12-28: переменная среды открывала платное и в выпускной сборке — действует только в отладочной
    public static bool Enabled => _override ?? !DebugFlags.IsOn("NURMARKET_KEEP_LEGACY");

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

    /// <summary>Источник модуля, который на «Старте» считается покупкой: куплено, добавлено владельцем, проба (для модулей-функций, см. FuncModuleAccess).</summary>
    public static bool AcceptedOnStart(string? source) =>
        source is not null && (source.Equals("purchased", StringComparison.OrdinalIgnoreCase) || source.Equals("added", StringComparison.OrdinalIgnoreCase)
                               || source.Equals("trial", StringComparison.OrdinalIgnoreCase));

    // 2026-12-28 (решение владельца «слушать сервер» и для модулей компании): правило Б4 для платных модулей из users/company/modules/ («Мясной отдел», «Ремонт», Trade-in,
    // ИИ-контроль кассы, ИИ-закупщик — на «Старте» открывала только покупка, добавление или проба) снято: сервер прислал модуль включённым — касса открывает его при любом source
    // (см. CompanyModules.Decide). Убранный владельцем (removed) и неактивный на сервере по-прежнему закрыты.

    // 2026-12-27 (решение владельца 27.12 «слушать сервер»): правило Б4 для дополнений kassa-* (IgnoresAddonSource — «входит в тариф» / «по умолчанию» / «по старым условиям»
    // на «Старте» не открывает) снято: если сервер прислал дополнение активным, касса его открывает при любом source. Неактивное на сервере платное по-прежнему закрыто.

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
