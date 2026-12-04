using System.Text.RegularExpressions;

namespace NurMarketKassa.Services;

/// <summary>2026-12-04 (1.18.2, задача 7): что пишет человек — ошибку или пожелание.</summary>
public enum FeedbackKind { Problem, Idea }

/// <summary>2026-12-04 (1.18.2, задача 7 «сообщить об ошибке / предложить функцию»): готовит текст для поддержки — версия, программа, сфера, описание.
/// Сам ничего не отправляет. Ни компании, ни журнала, ни чеков в тексте нет; всё похожее на пароли, ключи, телефоны, почту и номера карт закрывается —
/// чтобы случайно не уехали секреты и личные данные покупателей (чьи-то имена программа угадать не может, об этом подсказка в окне).</summary>
public static partial class FeedbackText
{
    /// <summary>Длина описания: ссылка wa.me с кириллицей растёт вшестеро, длиннее Windows и WhatsApp могут не принять.</summary>
    public const int MaxDescription = 1000;

    public static string Clean(string? description)
    {
        var text = (description ?? "").Replace("\r\n", "\n").Trim();
        text = NamedPassword().Replace(text, m => m.Groups["word"].Value + ": ***");
        text = CardNumber().Replace(text, "***");
        text = SensitiveDataRedactor.Redact(text);
        return text.Length <= MaxDescription ? text : text[..MaxDescription];
    }

    public static string KindTitle(FeedbackKind kind) => kind == FeedbackKind.Idea
        ? Tr.T("Предложение", "Сунуш", "Suggestion", "Öneri", "Taklif")
        : Tr.T("Сообщение об ошибке", "Ката жөнүндө билдирүү", "Problem report", "Hata bildirimi", "Xato haqida xabar");

    public static string Build(FeedbackKind kind, string? description, string version, string sphere, string system) =>
        $"NurCRM {version} · {(AppMode.IsOwner ? Tr.T("программа владельца", "ээсинин программасы", "owner app", "sahip programı", "egasi dasturi") : Tr.T("касса", "касса", "till", "kasa", "kassa"))} · {system}\n"
        + Tr.T("Сфера: ", "Чөйрө: ", "Business type: ", "Alan: ", "Soha: ") + sphere + "\n"
        + KindTitle(kind) + "\n\n"
        + Clean(description);

    public static string SystemName() =>
        OperatingSystem.IsAndroid() ? "Android" : OperatingSystem.IsWindows() ? WindowsName(Environment.OSVersion.Version) : OperatingSystem.IsMacOS() ? "macOS" : "Linux";

    /// <summary>2026-12-04 (живая проверка): Windows 11 представляется как «10.0.22000» — в обращении писалось «Windows 10.0.22000».</summary>
    public static string WindowsName(Version v) =>
        v.Major == 10 ? v.Build >= 22000 ? "Windows 11" : "Windows 10" : "Windows " + v.ToString(2);

    public static string WhatsAppUrl(string message) =>
        $"https://wa.me/{new string(MarketSphereLock.SupportPhone.Where(char.IsDigit).ToArray())}?text={Uri.EscapeDataString(message)}";

    /// <summary>«пароль: 12345», «PIN=0000», «сырсөз: …» — значение после двоеточия или «=» закрываем.</summary>
    [GeneratedRegex("(?<word>пароль|парол|пин-код|пинкод|пин|сырсөз|password|parol|şifre|sifre|pin)\\s*[:=]\\s*\\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NamedPassword();

    /// <summary>Номер банковской карты: 16–19 цифр подряд или группами через пробел/дефис. Штрихкоды (8–14 цифр) не трогаются.</summary>
    [GeneratedRegex("(?<!\\d)\\d(?:[ \\-]?\\d){15,18}(?!\\d)", RegexOptions.CultureInvariant)]
    private static partial Regex CardNumber();
}
