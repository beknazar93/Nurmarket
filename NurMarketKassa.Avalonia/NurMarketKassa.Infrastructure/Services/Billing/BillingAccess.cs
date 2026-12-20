using System.Globalization;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services.Billing;

/// <summary>Срок подписки для шапки окна и напоминаний: Normal — больше 7 дней, Soon — 7 дней и меньше, Expired — просрочена, Unknown — даты нет.</summary>
public enum BillingExpiry { Unknown, Normal, Soon, Expired }

/// <summary>2026-12-17: что делает нажатие на сообщение о сроке подписки (см. <see cref="BillingAccess.ClickRoute"/>).</summary>
public enum SubscriptionPayRoute { None, OpenPayment, AskOwner }

/// <summary>2026-11-19 (оплата подписки ELQR): кто и когда видит экран «Подписка», учебная оплата и напоминания о конце срока. Чистая логика без окон — проверяется юнит-тестами.</summary>
public static class BillingAccess
{
    /// <summary>Признак сервера <c>billing_elqr</c> в GET main/capabilities/ (в том числе вложенный features). Без него экран не показывается нигде.</summary>
    public static bool FeatureOn() => ServerCapabilities.Has(ServerCapabilities.BillingElqr);

    /// <summary>Показывать ли пункт «Подписка / Оплатить»: признак есть, роль владелец/админ. Кассир видит только «Подписка до …» (Настройки → Аккаунт).</summary>
    public static bool ShouldOffer(bool featureOn, bool isOwnerOrAdmin) => featureOn && isOwnerOrAdmin;

    /// <summary>2026-12-17 (жалоба владельца: «чтобы оплатить, идти в Настройки → Аккаунт слишком долго»): пункт «Оплата тарифа» в меню виден владельцу/админу ВСЕГДА (не только при признаке billing_elqr):
    /// если онлайн-оплаты на сервере нет, экран показывает тариф, срок и как оплатить (сайт, поддержка). Нет пункта только в автономном режиме (нет сервера) и у остальных ролей.</summary>
    public static bool ShouldShowPayEntry(bool autonomous, bool isOwnerOrAdmin) => !autonomous && isOwnerOrAdmin;

    /// <summary>2026-12-17: куда ведёт нажатие на сообщение о сроке/оплате тарифа: владельцу/админу — экран оплаты; кассиру без прав — подсказка «Попросите владельца оплатить тариф»; автономный режим — никуда.</summary>
    public static SubscriptionPayRoute ClickRoute(bool autonomous, bool isOwnerOrAdmin) =>
        autonomous ? SubscriptionPayRoute.None : isOwnerOrAdmin ? SubscriptionPayRoute.OpenPayment : SubscriptionPayRoute.AskOwner;

    /// <summary>Название пункта меню и кнопки: «Оплата тарифа».</summary>
    public static string PayEntryTitle() => Tr.T("Оплата тарифа", "Тарифти төлөө", "Pay for the plan", "Tarife ödemesi", "Tarif to'lovi");

    /// <summary>Короткая кнопка в строке сообщения о сроке: «Оплатить ›».</summary>
    public static string PayActionText() => Tr.T("Оплатить", "Төлөө", "Pay", "Öde", "To'lash");

    /// <summary>Кассиру без прав вместо открытия оплаты.</summary>
    public static string AskOwnerText() => Tr.T("Попросите владельца оплатить тариф", "Ээсинен тарифти төлөп берүүнү сураныңыз", "Ask the owner to pay for the plan",
        "Sahibinden tarifeyi ödemesini isteyin", "Egasidan tarifni to'lashni so'rang");

    /// <summary>Строка под сообщением о сроке подписки (окна «Скоро истекает подписка»): владельцу/админу — «нажмите на сообщение», кассиру — «Попросите владельца…», иначе пусто.</summary>
    public static string ClickHintText(SubscriptionPayRoute route) => route switch
    {
        SubscriptionPayRoute.OpenPayment => Tr.T("Нажмите на это сообщение — откроется оплата тарифа.", "Бул билдирүүнү басыңыз — тарифти төлөө терезеси ачылат.",
            "Click this message to open the plan payment.", "Ödeme penceresini açmak için bu mesaja tıklayın.", "Tarif to'lovini ochish uchun shu xabarni bosing."),
        SubscriptionPayRoute.AskOwner => AskOwnerText(),
        _ => "",
    };

    /// <summary>Оплата возможна: признак есть и config.available == true. Иначе окно говорит «ещё не подключена для вашей компании».</summary>
    public static bool CanPay(bool featureOn, BillingConfig? config) => featureOn && config is { Available: true };

    /// <summary>«Учебная оплата (тест)»: ТОЛЬКО когда config.mode == "test" и пользователь владелец/админ. В боевом режиме кнопки нет вообще.</summary>
    public static bool CanTestPay(BillingConfig? config, bool isOwnerOrAdmin) => config is { IsTest: true } && isOwnerOrAdmin;

    /// <summary>Дней до конца подписки по календарю (сегодня — 0, вчера — −1). null — даты нет.</summary>
    public static int? DaysLeft(DateTimeOffset? validUntil, DateTimeOffset now) =>
        validUntil is { } v ? (int)(v.ToLocalTime().Date - now.ToLocalTime().Date).TotalDays : null;

    // 2026-12-19 (аудит тарифов): одно правило напоминаний — ступени ReminderStep (7/3/1); касса (CompanyInfoService, было 3 дня) и программа владельца берут отсюда.
    public static BillingExpiry ExpiryState(DateTimeOffset? validUntil, DateTimeOffset now) =>
        ReminderStep(validUntil, now) switch
        {
            null => BillingExpiry.Unknown,
            -1 => BillingExpiry.Expired,
            0 => BillingExpiry.Normal,
            _ => BillingExpiry.Soon,
        };

    /// <summary>2026-12-19: как часто повторять окно-напоминание в кассе: за 7–4 дня — раз в 12 часов, за 3–2 — раз в 4 часа, в последний день и после срока — раз в 15 минут.</summary>
    public static TimeSpan ReminderInterval(int? step) => step switch
    {
        7 => TimeSpan.FromHours(12),
        3 => TimeSpan.FromHours(4),
        _ => TimeSpan.FromMinutes(15),
    };

    /// <summary>2026-12-19 (льгота 3 дня): «Подписка закончилась 19.12 — оплатите, осталось 2 дн.» — предупреждение, пока касса работает после окончания срока.</summary>
    public static string GraceText(DateTimeOffset end, int daysLeft)
    {
        var d = end.ToOffset(SubscriptionTerm.Bishkek).ToString("dd.MM", CultureInfo.InvariantCulture);
        return Tr.T($"Подписка закончилась {d} — оплатите, осталось {daysLeft} дн.", $"Жазылуу {d} бүттү — төлөңүз, {daysLeft} күн калды.",
            $"Subscription ended on {d} — please pay, {daysLeft} days left.", $"Abonelik {d} tarihinde bitti — lütfen ödeyin, {daysLeft} gün kaldı.",
            $"Obuna {d} sanasida tugadi — to'lang, {daysLeft} kun qoldi.");
    }

    /// <summary>2026-12-19: срок и льгота кончились, но смена открыта — кассу не закрываем посреди смены; закройте смену и оплатите.</summary>
    public static string ExpiredOpenShiftText(DateTimeOffset end)
    {
        var d = end.ToOffset(SubscriptionTerm.Bishkek).ToString("dd.MM", CultureInfo.InvariantCulture);
        return Tr.T($"Подписка закончилась {d}, льготные дни вышли — закройте смену и оплатите, после этого вход в кассу закроется.",
            $"Жазылуу {d} бүттү, жеңилдик күндөрү өттү — сменаны жаап, төлөңүз, андан кийин кассага кирүү жабылат.",
            $"Subscription ended on {d} and the grace days are over — close the shift and pay; after that sign-in will be closed.",
            $"Abonelik {d} tarihinde bitti, ek günler doldu — vardiyayı kapatıp ödeyin, bundan sonra kasa girişi kapanacak.",
            $"Obuna {d} sanasida tugadi, imtiyoz kunlari tugadi — smenani yopib, to'lang, shundan keyin kassaga kirish yopiladi.");
    }

    /// <summary>Ступень напоминания: 7 (от 7 до 4 дней), 3 (3–2 дня), 1 (последний день и сегодня), 0 — напоминать рано, −1 — подписка просрочена, null — даты нет.</summary>
    public static int? ReminderStep(DateTimeOffset? validUntil, DateTimeOffset now) =>
        DaysLeft(validUntil, now) switch
        {
            null => null,
            < 0 => -1,
            <= 1 => 1,
            <= 3 => 3,
            <= 7 => 7,
            _ => 0,
        };

    /// <summary>«Подписка до 19.12.2026».</summary>
    public static string Day(DateTimeOffset value) => value.ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    /// <summary>Текст напоминания: «Подписка заканчивается через 3 дн.» / «…завтра» / «…сегодня» / «Подписка истекла». null — напоминать не нужно.</summary>
    public static string? ReminderText(DateTimeOffset? validUntil, DateTimeOffset now)
    {
        var days = DaysLeft(validUntil, now);
        if (days is null or > 7)
            return null;
        if (days < 0)
            return Tr.T("Подписка истекла", "Жазылуу мөөнөтү бүттү", "Subscription expired", "Abonelik sona erdi", "Obuna muddati tugadi");
        if (days == 0)
            return Tr.T("Подписка заканчивается сегодня", "Жазылуу бүгүн бүтөт", "Subscription ends today", "Abonelik bugün bitiyor", "Obuna bugun tugaydi");
        if (days == 1)
            return Tr.T("Подписка заканчивается завтра", "Жазылуу эртең бүтөт", "Subscription ends tomorrow", "Abonelik yarın bitiyor", "Obuna ertaga tugaydi");
        return Tr.T($"Подписка заканчивается через {days} дн.", $"Жазылуу {days} күндөн кийин бүтөт", $"Subscription ends in {days} days",
            $"Abonelik {days} gün içinde bitiyor", $"Obuna {days} kundan keyin tugaydi");
    }
}
