namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-10 (просьба бэкенда, Умар): доступ к функциям кассы — по САМИМ модулям-функциям (users/func-modules/ и users/company/modules/), а не только по старым кодам.
/// Правило везде одно: доступ = (старое правило как раньше) ИЛИ (соответствующий модуль-функция включён). Модуль только ДОБАВЛЯЕТ доступ: у кого функция открыта по старому правилу
/// (пакет в company.features, дополнение kassa-*, ключ, тариф «Стандарт»), она остаётся открытой.
///
/// Место подключения — два: <see cref="TariffGate"/> (CompanyHasFeature: пакеты и признаки сервера, IsShowcaseConnected) и <see cref="ServerAddons.IsGranted(string, string?)"/> (дополнения kassa-*,
/// их читают все *Unlocked в UserPreferences). Экраны ничего не проверяют сами.
///
/// Модуль «включён», если: сервер прислал enabled=true в users/func-modules/ (или в items[]/modules[] users/company/modules/), срок (until) не вышел
/// (legacy-модуль — «по старым условиям до 05.02.2027» — тоже включён, пока срок не вышел), и версия кассы не ниже min_app_version модуля (если поля нет — подходит).
/// Нет ответа сервера по модулям (старый сервер, нет связи) — модуль ничего не открывает, всё как раньше.
/// </summary>
public static class FuncModuleAccess
{
    /// <summary>Что открывает модуль: коды функций компании на сервере (company.features), slug дополнений kassa-*, и онлайн-витрина.</summary>
    public sealed record Opens(string[] Features, string[] Addons, bool Showcase = false);

    private static readonly string[] None = Array.Empty<string>();

    /// <summary>Таблица «модуль-функция → что открывает». Модули без записи (stock_pro, branches, kassa_plus) в кассе по старым кодам не закрывались: их действие — только права сотрудника (can_*).</summary>
    public static readonly IReadOnlyDictionary<string, Opens> Map = new Dictionary<string, Opens>(StringComparer.OrdinalIgnoreCase)
    {
        [FuncModuleIds.Purchasing] = new(new[] { "restock" }, None),
        [FuncModuleIds.LabelsScales] = new(new[] { "scales" }, new[] { "pricetag", "bulktag", "labeleditor", "scales" }),
        [FuncModuleIds.AnalyticsPro] = new(new[] { "sales_analytics", "analytics_export", "shift_analytics" }, new[] { "analytics", "export", "shiftstats" }),
        [FuncModuleIds.ClientsLoyalty] = new(new[] { "clients" }, new[] { "loyalty" }),
        [FuncModuleIds.DebtsPro] = new(new[] { "debts" }, None),
        [FuncModuleIds.StaffPay] = new(new[] { "salary" }, new[] { "timesheet" }),
        [FuncModuleIds.AiNur] = new(new[] { "ai" }, None),
        [FuncModuleIds.OnlineStore] = new(new[] { "telegram_bot" }, new[] { "telegram" }, Showcase: true),
    };

    /// <summary>Только для тестов: версия кассы и «сегодня».</summary>
    internal static Version? AppVersionOverride { get; set; }
    internal static Func<DateTime>? TodayOverride { get; set; }

    private static DateTime Today => (TodayOverride?.Invoke() ?? DateTime.Now).Date;

    /// <summary>Функция компании (код сервера, как в company.features) открыта каким-то включённым модулем.</summary>
    public static bool OpensFeature(string featureCode) =>
        Map.Any(kv => kv.Value.Features.Contains(featureCode, StringComparer.OrdinalIgnoreCase) && IsOn(kv.Key));

    /// <summary>Дополнение kassa-&lt;slug&gt; открыто включённым модулем.
    /// «Лояльность» меняет сумму чека и сама не включается (решение 03.12): её открывает только то, что владелец подключил, купил или взял на пробу, — не «входит в тариф»/«по старым условиям».</summary>
    public static bool OpensAddon(string slug) =>
        Map.Any(kv => kv.Value.Addons.Contains(slug, StringComparer.OrdinalIgnoreCase) && IsOn(kv.Key, explicitOnly: slug.Equals("loyalty", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Онлайн-витрина (сайт магазина) открыта модулем «Интернет-магазин».</summary>
    public static bool OpensShowcase => Map.Any(kv => kv.Value.Showcase && IsOn(kv.Key));

    /// <summary>Модуль-функция включён для этой компании (ответы сервера в памяти/кэше; без ответа — false).</summary>
    public static bool IsOn(string moduleId, bool explicitOnly = false) =>
        // 2026-12-11 (вечер, решение владельца): льгота снимается только на «Старте» — на «Мини» и «Своё» обещанные 60 дней действуют (было StartPlanPolicy.Active).
        Decide(FuncModules.Snapshot, CompanyModules.Snapshot, moduleId, explicitOnly, AppVersionOverride, Today, StartPlanPolicy.StrictStart, StartPlanPolicy.StrictStart);

    /// <summary>Чистое правило (для тестов). Версия кассы ниже min_app_version модуля — не открывает ничего (ни по одному источнику).</summary>
    internal static bool Decide(FuncModulesSnapshot? func, CompanyModulesSnapshot? company, string moduleId, bool explicitOnly, Version? app, DateTime today,
        bool ignoreLegacy = false, bool ignoreServerFree = false)
    {
        var item = func?.Item(moduleId);
        if (item is not null && !item.MeetsMinAppVersion(app))
            return false;
        // 2026-12-19 (аудит тарифов): срок модуля по users/func-modules/ вышел — модуль закрыт, даже если company/modules ещё отдаёт его включённым без trial_until.
        if (item is { Until: { } itemUntil } && !NotExpired(itemUntil, today))
            return false;
        // 2026-12-11 (решения владельца 11.12): на «Старте», «Мини» и «Своё» льгота «по старым условиям» не действует, а на «Старте» ещё и «бесплатно» с сервера (free_on_plan, default) — см. StartPlanPolicy.
        var ignored = item is not null && StartPlanPolicy.IsIgnored(item, ignoreLegacy, ignoreServerFree);
        if (item is not null && item.Enabled && !ignored && NotExpired(item.Until, today) && (!explicitOnly || item.Source is "added" or "purchased" or "trial"))
            return true;
        // users/company/modules/: тот же код в items[] / modules[] (сервер ставит туда и модули-функции); убранный владельцем (removed) не считается.
        var own = company?.Item(moduleId);
        if (own is { Source: "removed" })
            return false;
        if (company is null || !company.IsEnabled(moduleId))
            return false;
        // 2026-12-26 (аудит «Старта», Б4): модуля нет в users/func-modules/, а в users/company/modules/ он «по умолчанию» (default) или «по старым условиям» (legacy) — на «Старте» это не покупка.
        if (item is null && own is not null && ((ignoreServerFree && !StartPlanPolicy.AcceptedOnStart(own.Source))
                                                || (ignoreLegacy && string.Equals(own.Source, "legacy", StringComparison.OrdinalIgnoreCase))))
            return false;
        if (ignored)
            return own is { Source: "added" or "trial" or "purchased" } && NotExpired(own.TrialUntil, today); // льготу не принимаем, а то, что владелец подключил сам, остаётся
        if (explicitOnly)
            return own is { Source: "added" or "trial" };
        return own is null || NotExpired(own.TrialUntil, today);
    }

    private static bool NotExpired(DateTimeOffset? until, DateTime today) => until is not { } u || u.LocalDateTime.Date >= today;
}
