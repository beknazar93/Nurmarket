using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

#nullable enable

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-25 (сравнение с UMAG, раздел 6, п. 6; решение владельца «новые функции — только модулями Маркетплейса»): запреты продажи на кассе входят в модуль-функцию
/// сервера «Касса Плюс» (<see cref="FuncModuleIds.KassaPlus"/>). Модуль не включён — касса ничего не проверяет и не спрашивает, карточки настроек нет: всё как раньше.
/// Для проверки, пока модуль не подключён: переменная среды NURMARKET_SALE_RULES=1 (только у того, кто запускает программу сам).
/// </summary>
public static class SaleRestrictionFeature
{
    /// <summary>Только для тестов: принудительно включить/выключить (null — по модулю сервера).</summary>
    public static bool? ForTests { get; set; }

    public static bool IsAvailable
    {
        get
        {
            if (ForTests is { } forced)
                return forced;
            try
            {
                return Environment.GetEnvironmentVariable("NURMARKET_SALE_RULES") == "1" || FuncModuleAccess.IsOn(FuncModuleIds.KassaPlus);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Запреты продажи: состояние модуля «Касса Плюс» не прочитано ({ex.GetType().Name}) — выключены.", "WARNING");
                return false;
            }
        }
    }
}

/// <summary>2026-12-25: товар в правиле (id и название — название только для показа владельцу).</summary>
public sealed class SaleRestrictionProduct
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
}

/// <summary>2026-12-25: «не продаётся с … до …» (время магазина по часам сервера). Интервал может переходить через полночь (23:00–08:00).</summary>
public sealed class SaleHoursRule
{
    [JsonPropertyName("from")] public string From { get; set; } = "23:00";
    [JsonPropertyName("to")] public string To { get; set; } = "08:00";
    [JsonPropertyName("categories")] public List<string> Categories { get; set; } = new();
    [JsonPropertyName("products")] public List<SaleRestrictionProduct> Products { get; set; } = new();
}

/// <summary>2026-12-25: все правила магазина — товары/категории «18+» и запреты по часам.</summary>
public sealed class SaleRestrictionSettings
{
    [JsonPropertyName("v")] public int Version { get; set; } = 1;
    [JsonPropertyName("adult_categories")] public List<string> AdultCategories { get; set; } = new();
    [JsonPropertyName("adult_products")] public List<SaleRestrictionProduct> AdultProducts { get; set; } = new();
    [JsonPropertyName("hours")] public List<SaleHoursRule> Hours { get; set; } = new();

    [JsonIgnore]
    public bool IsEmpty => AdultCategories.Count == 0 && AdultProducts.Count == 0 && Hours.All(h => h.Categories.Count == 0 && h.Products.Count == 0);
}

/// <summary>2026-12-25: что сказала проверка товара. <see cref="HoursRule"/> — сейчас запрещено (касса не добавляет без PIN); <see cref="Adult"/> — нужен вопрос «Покупателю есть 18».</summary>
public readonly record struct SaleRestrictionCheck(bool Adult, SaleHoursRule? HoursRule)
{
    public bool Blocked => HoursRule is not null;
    public bool Any => Adult || Blocked;
}

/// <summary>
/// 2026-12-25: правила запретов продажи. 2026-12-27: признак 18+ самого товара (<c>is_adult</c>) присылает сервер (<see cref="AdultProductFlags"/>, свой файл — схема базы
/// не менялась); он добавляется к правилам магазина. Правила — общий ключ настроек магазина <see cref="UserPreferences.SaleRestrictionsJson"/>
/// (SettingsCloudSync, CompanyKeys — действует на всех кассах; правит владелец), он же локальный кэш в user-settings.json.
/// Время — по часам сервера в поясе магазина (<see cref="ServerClock.ShopNow"/>, 2026-12-26), не по часам и поясу ПК. Исключений наружу нет: битые правила = правил нет.
/// </summary>
public static class SaleRestrictions
{
    public const string CloudKey = "SaleRestrictionsJson";
    public const int MaxJsonBytes = 64 * 1024;

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.Never, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly object Sync = new();
    private static string? _lastJson;
    private static SaleRestrictionSettings _current = new();
    private static bool _loaded;

    /// <summary>Правила изменились (сохранил владелец на этом ПК).</summary>
    public static event Action? Changed;

    /// <summary>Текущие правила (облако могло прислать новые — сверка строки ключа, без изменений дёшево). Общий разбор — не менять; для правки — <see cref="Parse"/> ключа.</summary>
    public static SaleRestrictionSettings Current
    {
        get
        {
            lock (Sync)
            {
                var json = UserPreferences.Instance.SaleRestrictionsJson;
                if (!_loaded || !string.Equals(json, _lastJson, StringComparison.Ordinal))
                {
                    _loaded = true;
                    _lastJson = json;
                    _current = Parse(json);
                }
                return _current;
            }
        }
    }

    /// <summary>Разбор ключа: пусто, битый JSON или больше лимита → правил нет. Пустые названия категорий и товары без id выбрасываются.</summary>
    public static SaleRestrictionSettings Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || Encoding.UTF8.GetByteCount(json) > MaxJsonBytes)
            return new SaleRestrictionSettings();
        try
        {
            var s = JsonSerializer.Deserialize<SaleRestrictionSettings>(json, Json) ?? new SaleRestrictionSettings();
            return Normalize(s);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            return new SaleRestrictionSettings();
        }
    }

    private static List<string> Cats(IEnumerable<string>? list) =>
        (list ?? Enumerable.Empty<string>()).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static List<SaleRestrictionProduct> Products(IEnumerable<SaleRestrictionProduct?>? list) =>
        (list ?? Enumerable.Empty<SaleRestrictionProduct?>()).Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Id) && p.Id.Length <= 64)
            .GroupBy(p => p!.Id.Trim(), StringComparer.Ordinal).Select(g => new SaleRestrictionProduct { Id = g.Key, Name = (g.First()!.Name ?? "").Trim() }).ToList();

    private static SaleRestrictionSettings Normalize(SaleRestrictionSettings s) => new()
    {
        Version = 1,
        AdultCategories = Cats(s.AdultCategories),
        AdultProducts = Products(s.AdultProducts),
        Hours = (s.Hours ?? new()).Where(h => h is not null && TryParseTime(h.From, out _) && TryParseTime(h.To, out _))
            .Select(h => new SaleHoursRule
            {
                From = FormatTime(ParseTimeOrZero(h.From)), To = FormatTime(ParseTimeOrZero(h.To)),
                Categories = Cats(h.Categories), Products = Products(h.Products),
            }).ToList(),
    };

    /// <summary>Строка для ключа настроек; пустые правила — null (в облако null не уходит, ключ просто пуст).</summary>
    public static string? Serialize(SaleRestrictionSettings s)
    {
        var n = Normalize(s);
        return n.IsEmpty && n.Hours.Count == 0 ? null : JsonSerializer.Serialize(n, Json);
    }

    /// <summary>Сохранить правила (программа владельца). false — не поместились в лимит, ничего не изменено.</summary>
    public static bool Save(SaleRestrictionSettings s)
    {
        try
        {
            var json = Serialize(s);
            if (json is not null && Encoding.UTF8.GetByteCount(json) > MaxJsonBytes)
            {
                PosLogger.Log("Запреты продажи: правил слишком много для общих настроек — не записаны.", "WARNING");
                return false;
            }
            var prefs = UserPreferences.Instance;
            if (string.Equals(prefs.SaleRestrictionsJson, json, StringComparison.Ordinal))
                return true;
            prefs.SaleRestrictionsJson = json;
            prefs.SaveToDisk(); // SettingsCloudSync.OnSaved — через 3 с правила уходят на сервер, оттуда на другие кассы
            PosLogger.Log("Запреты продажи: правила изменены.", "SETTINGS");
            Changed?.Invoke();
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Запреты продажи: правила не сохранены ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            return false;
        }
    }

    // ───────────────────────────── время ─────────────────────────────

    /// <summary>«23:00», «8:30», «8», «08.30» → минуты от полуночи (0…1439). «24:00» не принимается.</summary>
    public static bool TryParseTime(string? text, out int minutes)
    {
        minutes = 0;
        var t = (text ?? "").Trim().Replace('.', ':').Replace(',', ':');
        if (t.Length == 0)
            return false;
        var parts = t.Split(':');
        if (parts.Length > 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h) || h is < 0 or > 23)
            return false;
        var m = 0;
        if (parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out m) || m is < 0 or > 59 || parts[1].Length > 2))
            return false;
        minutes = h * 60 + m;
        return true;
    }

    private static int ParseTimeOrZero(string? text) => TryParseTime(text, out var m) ? m : 0;

    public static string FormatTime(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

    /// <summary>Минута суток <paramref name="minute"/> внутри [from; to). from &gt; to — через полночь (23:00–08:00: 23:30 и 07:59 внутри, 08:00 уже нет). from = to — весь день.</summary>
    public static bool InWindow(int from, int to, int minute)
    {
        if (from == to)
            return true;
        return from < to ? minute >= from && minute < to : minute >= from || minute < to;
    }

    // ───────────────────────────── проверка товара ─────────────────────────────

    private static bool Matches(IReadOnlyCollection<string> categories, IReadOnlyCollection<SaleRestrictionProduct> products, string? productId, string? category) =>
        (!string.IsNullOrWhiteSpace(productId) && products.Any(p => string.Equals(p.Id, productId.Trim(), StringComparison.Ordinal)))
        || (!string.IsNullOrWhiteSpace(category) && categories.Any(c => string.Equals(c, category.Trim(), StringComparison.OrdinalIgnoreCase)));

    /// <summary>Чистое правило (для тестов): товар 18+ и/или под запретом по часам в момент <paramref name="localNow"/> (время магазина по часам сервера).</summary>
    public static SaleRestrictionCheck Check(SaleRestrictionSettings rules, string? productId, string? category, DateTime localNow)
    {
        var minute = localNow.Hour * 60 + localNow.Minute;
        var adult = Matches(rules.AdultCategories, rules.AdultProducts, productId, category);
        SaleHoursRule? blocked = null;
        foreach (var h in rules.Hours)
            if (TryParseTime(h.From, out var from) && TryParseTime(h.To, out var to) && Matches(h.Categories, h.Products, productId, category) && InWindow(from, to, minute))
            {
                blocked = h;
                break;
            }
        return new(adult, blocked);
    }

    /// <summary>Проверка на кассе: модуль выключен — ничего (всё как раньше); иначе по текущим правилам и часам сервера.</summary>
    public static SaleRestrictionCheck CheckNow(string? productId, string? category)
    {
        try
        {
            if (!SaleRestrictionFeature.IsAvailable)
                return default;
            var rules = Current;
            var serverAdult = AdultProductFlags.IsAdult(productId); // 2026-12-27: отметка «18+» товара на сервере — действует и без правил магазина
            if (rules.IsEmpty)
                return new(serverAdult, null);
            var check = Check(rules, productId, category, ServerClock.ShopNow); // 2026-12-26 (аудит кассы, п.5): пояс магазина, не пояс ПК
            return serverAdult ? check with { Adult = true } : check;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Запреты продажи: проверка не выполнена ({ex.GetType().Name}: {ex.Message}) — товар без ограничений.", "WARNING");
            return default;
        }
    }

    // ───────────────────────────── тексты (5 языков) ─────────────────────────────

    public static string HoursText(SaleHoursRule r) => $"{r.From}–{r.To}";

    public static string BlockedText(string title, SaleHoursRule r) => Tr.T(
        $"«{title}» не продаётся с {r.From} до {r.To} — правило магазина. Продать можно только по PIN владельца или администратора.",
        $"«{title}» {r.From} баштап {r.To} чейин сатылбайт — дүкөндүн эрежеси. Ээсинин же администратордун PIN коду менен гана сатууга болот.",
        $"“{title}” is not sold from {r.From} to {r.To} — a shop rule. It can be sold only with the owner's or administrator's PIN.",
        $"«{title}» {r.From} ile {r.To} arasında satılmaz — mağaza kuralı. Yalnızca sahibin veya yöneticinin PIN'i ile satılabilir.",
        $"«{title}» {r.From} dan {r.To} gacha sotilmaydi — do'kon qoidasi. Faqat egasi yoki administrator PIN kodi bilan sotish mumkin.");

    public static string AdultText(string title) => Tr.T(
        $"«{title}» — товар 18+. Проверьте возраст покупателя (документ, если сомневаетесь).",
        $"«{title}» — 18+ товар. Сатып алуучунун жашын текшериңиз (шектенсеңиз, документин).",
        $"“{title}” is an 18+ product. Check the customer's age (ask for ID if in doubt).",
        $"«{title}» 18+ ürün. Müşterinin yaşını kontrol edin (emin değilseniz kimlik isteyin).",
        $"«{title}» — 18+ mahsulot. Xaridorning yoshini tekshiring (shubha bo'lsa, hujjatini so'rang).");
}
