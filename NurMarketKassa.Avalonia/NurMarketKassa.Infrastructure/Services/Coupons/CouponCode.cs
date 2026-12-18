using System.Security.Cryptography;
using System.Text;

namespace NurMarketKassa.Services;

/// <summary>2026-12-10 (просьба владельца «скидочный купон с печатью на чековом принтере»): код купона — «NMC» + 10 символов (50 бит) из 32-значного алфавита
/// без 0, O, 1, I (их путают на бумаге и при ручном вводе). Влезает в QR и Code128 на ленте 58 мм. В QR ТОЛЬКО код: ни телефона, ни ФИО клиента —
/// «именной» купон = код привязан к клиенту в реестре (<see cref="CouponRegistry"/>), а имя печатается текстом на купоне. В реестре — только SHA-256 кода.
/// Сканер-клавиатура в русской/кыргызской раскладке печатает ЙЦУКЕН — буквы переводятся обратно по клавишам, как у <see cref="CashierBadgeCode"/>.</summary>
public static class CouponCode
{
    public const string Prefix = "NMC";
    public const int BodyLength = 10;
    public const int TotalLength = 13;

    /// <summary>32 знака: цифры 2–9 и латинские буквы без I и O.</summary>
    public const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    /// <summary>Новый случайный код вида «NMC7K2M9XQ4HA».</summary>
    public static string Generate()
    {
        var sb = new StringBuilder(TotalLength).Append(Prefix);
        var bytes = RandomNumberGenerator.GetBytes(BodyLength);
        foreach (var b in bytes)
            sb.Append(Alphabet[b & 31]); // 256 делится на 32 без остатка — перекоса нет
        return sb.ToString();
    }

    /// <summary>Строка — корректный код купона (после перевода раскладки; пробелы и дефисы по краям и внутри игнорируются). Код приводится к верхнему регистру.</summary>
    public static bool TryParse(string? raw, out string code)
    {
        code = "";
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 40)
            return false;
        var latin = CashierBadgeCode.ToLatinLayout(raw.Trim());
        var sb = new StringBuilder(TotalLength);
        foreach (var c in latin)
        {
            if (c is ' ' or '-' or '_')
                continue;
            sb.Append(char.ToUpperInvariant(c));
        }
        var text = sb.ToString();
        if (text.Length != TotalLength || !text.StartsWith(Prefix, StringComparison.Ordinal))
            return false;
        foreach (var c in text.AsSpan(Prefix.Length))
            if (Alphabet.IndexOf(c) < 0)
                return false;
        code = text;
        return true;
    }

    /// <summary>Строка похожа на купон (корректный код). Только такие строки касса не ищет как товар.</summary>
    public static bool LooksLikeCoupon(string? raw) => TryParse(raw, out _);

    /// <summary>Хэш кода для реестра: первые 128 бит SHA-256, шестнадцатеричные (32 знака) — реестру на 64 КБ нужно место, а для поиска записи этого с запасом хватает.</summary>
    public static string Hash(string code) => Hash(code, null);

    /// <summary>2026-12-17 (аудит: хэш без соли): с солью компании («NMC|v2|id|код») одинаковые коды в разных компаниях и готовые таблицы хэшей не совпадают. Соль — id компании: он один на все кассы
    /// компании, поэтому реестр, розданный облаком, проверяется на любой кассе. Без соли (null/пусто) — прежний хэш v1, которым подписаны все уже выданные купоны.</summary>
    public static string Hash(string code, string? salt)
    {
        var text = string.IsNullOrWhiteSpace(salt)
            ? "NMC|v1|" + code.Trim().ToUpperInvariant()
            : "NMC|v2|" + salt.Trim() + "|" + code.Trim().ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 16).ToLowerInvariant();
    }

    /// <summary>Хэши, под которыми код может лежать в реестре: с солью компании (новые купоны) и без неё (выданные до 17.12.2026). Старые купоны продолжают проверяться.</summary>
    public static IReadOnlyList<string> AcceptedHashes(string code, string? salt) =>
        string.IsNullOrWhiteSpace(salt) ? [Hash(code, null)] : [Hash(code, salt), Hash(code, null)];

    /// <summary>«…XA» — две последние буквы кода для списков и журнала. В реестре и журнале — только хэш и эти две буквы; полный код лежит лишь в записи очереди чеков (promo_code в корзине чека: он нужен серверу при досылке) и исчезает вместе с записью, когда чек проведён или закрыт.</summary>
    public static string Mask(string code) => code.Length >= 2 ? "…" + code[^2..] : "…";

    /// <summary>Сравнение хэшей за постоянное время.</summary>
    public static bool HashEquals(string? a, string? b) => CashierBadgeCode.HashEquals(a, b);
}
