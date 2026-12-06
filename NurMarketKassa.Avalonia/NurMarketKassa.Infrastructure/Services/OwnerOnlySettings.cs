namespace NurMarketKassa.Services;

/// <summary>2026-11-21 (владелец: «Убрать ИИ и Сотрудники из настроек КАССЫ! Телеграм-бот тоже, что касается владельца, удалить!»): единая проверка
/// для всех входов — вкладки «Сотрудники» и «ИИ» окна «Настройки», карточка «Телеграм-бот владельца» в «Операциях» (мастер, токен, получатель, сводки,
/// команды, напоминания о долгах), ключи ИИ и тумблеры Нур Советника. Всё это — только в программе владельца (<see cref="AppMode.IsOwner"/>, ключ --owner);
/// в кассе (Windows/Android/Linux) вкладок, карточек и пунктов нет — вместо них короткое пояснение <see cref="KassaNote"/>.
/// Вкладка «Операции» остаётся в кассе (QR-оплата, смена, удаления из чека, вид магазина). Бот, уже настроенный на сервере NurCRM, работает как работал.</summary>
public static class OwnerOnlySettings
{
    /// <summary>true — программа владельца: «ИИ» и карточка Телеграм-бота доступны (дальше действуют обычные права и тариф).</summary>
    public static bool Allowed => AppMode.IsOwner;

    /// <summary>«Сотрудники»: как <see cref="Allowed"/>, но в автономном режиме (OwnerSectionsInKassa: учётки без NurCRM, программа владельца там не работает)
    /// вкладка остаётся в кассе — это единственное место, где задаются локальные коды доступа сотрудников.</summary>
    /// <remarks>2026-12-04 (решение владельца, этап 1): на «Старте», «Мини» и «Своё» вкладка снова в кассе — только вошедшему владельцу или администратору
    /// (отменяет для этих тарифов решение 21.11).</remarks>
    public static bool EmployeesAllowed => AppMode.IsOwner || AppMode.OwnerSectionsInKassa
        || TariffGate.IsKassaSectionsPlan && EmployeeAccessGate.CurrentUserIsOwnerOrAdmin();

    /// <summary>2026-12-04: есть ли вкладка «Сотрудники» в этой программе вообще (для подсказок о пути; кому она открыта — <see cref="EmployeesAllowed"/>).</summary>
    private static bool EmployeesTabHere => AppMode.IsOwner || AppMode.OwnerSectionsInKassa || TariffGate.IsKassaSectionsPlan;

    /// <summary>Пояснение вместо вкладки/кнопки в кассе.</summary>
    public static string KassaNote => Tr.T("Это — в программе владельца", "Бул — ээсинин программасында", "This is in the owner program",
        "Bu, sahip programında", "Bu — egasi dasturida");

    // 2026-12-05: предлог перед путём («в Настройки…», «in Settings…») забирается в приставку — иначе выходило «в в программе владельца», «in in the owner program».
    private static readonly System.Text.RegularExpressions.Regex EmployeesPathRx = new(
        @"(?<prep>(?<!\p{L})(?:[Вв]|[Ii]n) )?(?<path>(Настройки|Жөндөөлөр|Settings|Ayarlar|Sozlamalar) → [«“]?(Сотрудники|Кызматкерлер|Employees|Staff|Personel|Çalışanlar|Xodimlar))",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Подсказки кассиру вида «Настройки → Сотрудники»: в кассе этой вкладки нет — путь получает приставку «в программе владельца: …».</summary>
    public static string EmployeesPath(string text) => EmployeesTabHere || string.IsNullOrEmpty(text)
        ? text
        : EmployeesPathRx.Replace(text, m =>
        {
            var where = Tr.T("в программе владельца: ", "ээсинин программасында: ", "in the owner program: ", "sahip programında: ", "egasi dasturida: ");
            if (m.Groups["prep"].Success && char.IsUpper(m.Value[0]))
                where = char.ToUpperInvariant(where[0]) + where[1..];
            return where + m.Groups["path"].Value;
        });
}
