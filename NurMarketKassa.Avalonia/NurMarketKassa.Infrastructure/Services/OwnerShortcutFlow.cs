using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

// 2026-12-04 (решение владельца, этап 3 плана «касса и программа владельца вместе»): когда ставить ярлык программы владельца.
// Новая установка: выбор «обе программы / только касса» решается после первого входа, когда тариф известен: «Старт», «Мини», «Своё» — ярлык не создаётся и
// не спрашивается; другие тарифы — тот же вопрос, что раньше. Действующим на этих тарифах с ярлыком один раз предлагается его убрать (только по нажатию).
// Переход на «Стандарт» и выше: если ярлыка нет и от него не отказывались сами — создаётся. Обратный переход ничего не удаляет.
// Здесь только правила; ярлыки и отметки — за IOwnerShortcutHost (программа — OwnerShortcuts, тесты — свой). Папку данных владельца этот код не меняет.

/// <summary>Тариф компании для правил ярлыка.</summary>
public enum OwnerPlanKind
{
    /// <summary>Тариф с сервера в этом запуске не получен (нет связи, только кэш, ответы расходятся) — ничего не решаем.</summary>
    Unknown,
    /// <summary>Получен, но название незнакомое: для новой установки — как «другие тарифы», сменой тарифа не считается.</summary>
    Unrecognized,
    /// <summary>«Старт», «Мини», «Своё» — разделы владельца в кассе.</summary>
    KassaSections,
    /// <summary>«Стандарт» и выше.</summary>
    Full,
}

/// <summary>Что было с ярлыком программы владельца на этом ПК.</summary>
public enum OwnerShortcutHistory
{
    None,
    /// <summary>Создавался (если теперь его нет — убрали руками, не возвращаем).</summary>
    Created,
    /// <summary>Человек сам отказался: «только касса» или «Убрать ярлык».</summary>
    Refused,
    /// <summary>Не создавали из-за тарифа.</summary>
    SkippedByTariff,
}

/// <summary>Какое окно показать.</summary>
public enum OwnerShortcutWindow
{
    None,
    /// <summary>Новая установка не на «Старте»: «обе программы / только касса».</summary>
    AskChoice,
    /// <summary>Тариф стал «Стандарт» и выше.</summary>
    Upgraded,
    /// <summary>«Основное теперь есть в кассе» — предложить убрать ярлык (после проверки данных владельца, <see cref="OwnerDataProbe"/>).</summary>
    OfferRemoval,
}

/// <summary>Ярлыки и отметки этого компьютера.</summary>
public interface IOwnerShortcutHost
{
    /// <summary>Установленная программа, где ярлыками можно управлять (не стенд, не запуск из сборки, не отдельный пакет владельца).</summary>
    bool Supported { get; }
    /// <summary>Досоздавать ярлык, которого никогда не было (Windows: хук установки не сработал). Linux — нет: значки ставит скрипт.</summary>
    bool CreatesMissingSilently { get; }
    /// <summary>Новая установка, выбор ещё не сделан.</summary>
    bool ChoicePending { get; }
    OwnerShortcutHistory History { get; }
    /// <summary>Есть ярлык программы владельца.</summary>
    bool Installed { get; }
    /// <summary>Есть ярлык, ведущий на эту программу (только такой можно убрать).</summary>
    bool OwnShortcutInstalled { get; }
    /// <summary>Создать ярлык; false — не получилось.</summary>
    bool Create();
    /// <summary>Убрать ярлык по просьбе человека и запомнить отказ. Данные программы владельца не трогаются.</summary>
    void Remove();
    void MarkCreated();
    void MarkSkippedByTariff();
    void ClearChoicePending();
    string? ReadNote(string name);
    void WriteNote(string name, string? value);
}

public static class OwnerShortcutFlow
{
    public const string RemovalOfferedNote = "removal-offered";
    /// <summary>Окно о переходе на «Стандарт» ждёт показа: «created» — ярлык создан, «draft» — только предупредить о черновике.</summary>
    public const string UpgradeNote = "upgrade-window";
    public const string UpgradeCreated = "created", UpgradeDraftOnly = "draft";
    private const string KindKassa = "kassa", KindFull = "full";

    internal static string PlanNote(string companyKey) => "plan:" + companyKey;

    /// <summary>Тариф ТОЛЬКО по ответам сервера этого запуска: компания с названием тарифа (и тариф из capabilities, если пришёл). Сохранённое название не считается;
    /// ответы расходятся (один уже новый, другой ещё старый) — Unknown.</summary>
    public static OwnerPlanKind ConfirmedPlan()
    {
        if (CompanyInfoService.LastCompany is not { Id.Length: > 0 } company || string.IsNullOrWhiteSpace(company.SubscriptionPlanName))
            return OwnerPlanKind.Unknown;
        var byName = Kind(TariffGate.PlanCodeByName(company.SubscriptionPlanName));
        var byServer = Kind(ServerCapabilities.Plan?.Code?.Trim().ToLowerInvariant());
        if (byName != OwnerPlanKind.Unrecognized && byServer != OwnerPlanKind.Unrecognized && byName != byServer)
            return OwnerPlanKind.Unknown;
        return byServer != OwnerPlanKind.Unrecognized ? byServer : byName;
    }

    private static OwnerPlanKind Kind(string? code) => code switch
    {
        null or "" => OwnerPlanKind.Unrecognized,
        TariffGate.PlanCodeStart or TariffGate.PlanCodeMini or TariffGate.PlanCodeCustom => OwnerPlanKind.KassaSections,
        _ => OwnerPlanKind.Full,
    };

    /// <summary>Один шаг: делает то, что не требует человека (отметки, создание ярлыка при переходе на «Стандарт»), и говорит, какое окно пора показать.
    /// Окно можно не показать (кассир занят) — следующий шаг вернёт его снова.</summary>
    public static OwnerShortcutWindow Step(IOwnerShortcutHost host, OwnerPlanKind plan, string companyKey, bool ownerOrAdmin, Func<bool> kassaHasDraft)
    {
        if (!host.Supported || plan == OwnerPlanKind.Unknown || string.IsNullOrEmpty(companyKey))
            return OwnerShortcutWindow.None;

        if (host.ChoicePending)
        {
            if (host.History != OwnerShortcutHistory.None)
                host.ClearChoicePending(); // выбор уже сделан раньше — не пересматриваем
            else if (host.Installed)
            {
                host.MarkCreated();
                host.ClearChoicePending();
            }
            else if (plan == OwnerPlanKind.KassaSections)
            {
                host.MarkSkippedByTariff();
                host.ClearChoicePending();
                PosLogger.Log("Программа владельца: новая установка, тариф с разделами в кассе — ярлык не создаётся.", "INFO");
            }
            else
                return OwnerShortcutWindow.AskChoice;
        }

        var previous = host.ReadNote(PlanNote(companyKey));
        if (plan == OwnerPlanKind.KassaSections)
        {
            if (host.History == OwnerShortcutHistory.None && !host.Installed)
                host.MarkSkippedByTariff(); // чтобы обновление не поставило ярлык, а переход на «Стандарт» — поставил
            if (previous != KindKassa)
                host.WriteNote(PlanNote(companyKey), KindKassa);
            host.WriteNote(UpgradeNote, null); // вернулись на «Старт» — окно о «Стандарте» больше не к месту; ничего не удаляем
            return ownerOrAdmin && host.ReadNote(RemovalOfferedNote) is null && host.OwnShortcutInstalled
                ? OwnerShortcutWindow.OfferRemoval
                : OwnerShortcutWindow.None;
        }

        // «Стандарт» и выше (или незнакомое название)
        if (plan == OwnerPlanKind.Full && (previous == KindKassa || host.History == OwnerShortcutHistory.SkippedByTariff))
        {
            var created = false;
            if (!host.Installed && host.History is OwnerShortcutHistory.None or OwnerShortcutHistory.SkippedByTariff)
            {
                if (!host.Create())
                    return OwnerShortcutWindow.None; // не получилось — тариф не запоминаем, повторим
                created = true;
                PosLogger.Log("Программа владельца: тариф стал «Стандарт» или выше — ярлык создан.", "INFO");
            }
            host.WriteNote(PlanNote(companyKey), KindFull);
            if (created || kassaHasDraft())
                host.WriteNote(UpgradeNote, created ? UpgradeCreated : UpgradeDraftOnly);
        }
        else
        {
            if (host.History == OwnerShortcutHistory.None && !host.Installed && host.CreatesMissingSilently)
                host.Create(); // как раньше: хук установки не смог сделать ярлык
            if (plan == OwnerPlanKind.Full && previous != KindFull)
                host.WriteNote(PlanNote(companyKey), KindFull);
        }

        return ownerOrAdmin && host.ReadNote(UpgradeNote) is not null ? OwnerShortcutWindow.Upgraded : OwnerShortcutWindow.None;
    }

    /// <summary>Незаконченная приёмка в ЭТОЙ программе: черновик склада, закупок или отложенный приём.</summary>
    public static bool HasUnfinishedReceiving() =>
        ReceivingDraftStore.Load(ReceivingDraftSlots.Warehouse) is not null
        || ReceivingDraftStore.Load(ReceivingDraftSlots.Purchases) is not null
        || ReceivingHeldDrafts.List(ReceivingDraftSlots.Purchases).Count > 0;
}
