using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NurMarketKassa.Services;

/// <summary>2026-12-10: запись реестра скидочных купонов (общая настройка компании <see cref="UserPreferences.CouponsJson"/>, ключ <see cref="CouponRegistry.CloudKey"/>,
/// раздаётся на все кассы облаком; пишут только владелец и администратор). Самого кода здесь нет — только SHA-256 и две последние буквы для списков.
/// Имена полей короткие: на 64 КБ помещается 250–400 купонов.</summary>
public sealed class CouponRecord
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("h")] public string Hash { get; set; } = "";
    /// <summary>Две последние буквы кода («XA») — для строки «…XA» в списках.</summary>
    [JsonPropertyName("m")] public string Last2 { get; set; } = "";
    /// <summary>id клиента; пусто — купон «на предъявителя».</summary>
    [JsonPropertyName("c")] public string? ClientId { get; set; }
    [JsonPropertyName("cn")] public string? ClientName { get; set; }
    [JsonPropertyName("cp")] public string? ClientPhone { get; set; }
    /// <summary>"percent" — процент от суммы чека, "sum" — сумма в сомах.</summary>
    [JsonPropertyName("k")] public string Kind { get; set; } = CouponRegistry.KindPercent;
    [JsonPropertyName("v")] public decimal Value { get; set; }
    /// <summary>Сколько всего раз можно применить (одно применение = один чек).</summary>
    [JsonPropertyName("u")] public int MaxUses { get; set; } = 1;
    /// <summary>Минимальная сумма чека (сумма товаров после скидок на строки); null — без минимума.</summary>
    [JsonPropertyName("mr")] public decimal? MinReceipt { get; set; }
    [JsonPropertyName("ca")] public long CreatedAt { get; set; }
    [JsonPropertyName("ea")] public long? ExpiresAt { get; set; }
    [JsonPropertyName("ba")] public long? BlockedAt { get; set; }
    /// <summary>Статус клиента на момент выдачи (<see cref="ClientVisitStatus"/>: "casual"/"regular"/"vip"); null — не печатался.</summary>
    [JsonPropertyName("vs")] public string? VisitStatus { get; set; }

    /// <summary>2026-12-10: запись пришла с сервера (список promo-codes/) — сколько раз применён и состояние по версии сервера; в реестр компании не пишется.</summary>
    [JsonIgnore] public int? ServerUsed { get; set; }
    [JsonIgnore] public string? ServerStatus { get; set; }

    [JsonIgnore] public bool IsPercent => string.Equals(Kind, CouponRegistry.KindPercent, StringComparison.OrdinalIgnoreCase);
    [JsonIgnore] public bool IsPersonal => !string.IsNullOrWhiteSpace(ClientId);
}

/// <summary>Итог проверки отсканированного купона.</summary>
public enum CouponStatus
{
    /// <summary>Не купон (обычный штрихкод).</summary>
    NotCoupon,
    /// <summary>Формат верный, но в реестре этой кассы такого нет (не получен ещё, удалён при чистке или подделка).</summary>
    Unknown,
    Blocked,
    Expired,
    Exhausted,
    /// <summary>Именной купон другого клиента.</summary>
    WrongClient,
    /// <summary>Сумма чека меньше минимальной.</summary>
    MinReceipt,
    Ok,
}

public sealed record CouponCheck(CouponStatus Status, CouponRecord? Record = null, int Used = 0)
{
    public int Left => Record is null ? 0 : Math.Max(0, Record.MaxUses - Used);
}

/// <summary>2026-12-10: реестр скидочных купонов — разбор/запись JSON, выдача, проверка (чистая логика без файлов и сети; счётчик применений — <see cref="CouponUseJournal"/>).</summary>
public static class CouponRegistry
{
    public const string CloudKey = "CouponsJson";
    public const string KindPercent = "percent";
    public const string KindSum = "sum";

    /// <summary>Потолок размера JSON (как у других общих JSON-настроек) и числа записей.</summary>
    public const int MaxJsonBytes = 64 * 1024;
    public const int MaxRecords = 400;
    public const int DefaultValidDays = 30;
    public const int MaxUsesLimit = 1000;

    /// <summary>2026-12-17: соль хэша купонов — id компании (общий для всех касс компании). Компания ещё не загружена — пусто (прежний хэш без соли).</summary>
    public static string? CompanySalt() => CompanyInfoService.LastCompany?.Id is { Length: > 0 } id ? id : null;

    // 2026-12-10: кириллица остаётся буквами (UTF-8), а не кодами «\uXXXX» — иначе имя клиента съедает втрое больше из 64 КБ.
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed class Doc
    {
        [JsonPropertyName("v")] public int V { get; set; } = 1;
        [JsonPropertyName("coupons")] public List<CouponRecord> Coupons { get; set; } = new();
    }

    public static List<CouponRecord> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || Encoding.UTF8.GetByteCount(json) > MaxJsonBytes)
            return new List<CouponRecord>();
        try
        {
            var doc = JsonSerializer.Deserialize<Doc>(json, JsonOpts);
            return (doc?.Coupons ?? new List<CouponRecord>())
                .Where(c => !string.IsNullOrWhiteSpace(c.Id) && !string.IsNullOrWhiteSpace(c.Hash))
                .ToList();
        }
        catch (JsonException)
        {
            return new List<CouponRecord>();
        }
    }

    /// <summary>Самые новые — первыми; сверх потолка записей старые отбрасываются.</summary>
    public static string Serialize(IEnumerable<CouponRecord> records) =>
        JsonSerializer.Serialize(new Doc { Coupons = records.OrderByDescending(r => r.CreatedAt).Take(MaxRecords).ToList() }, JsonOpts);

    public static bool Fits(string json) => Encoding.UTF8.GetByteCount(json) <= MaxJsonBytes;

    /// <summary>Что задаёт владелец при выдаче.</summary>
    public sealed record IssueSpec(
        bool Percent, decimal Value, int MaxUses, int? ValidDays, decimal? MinReceipt,
        string? ClientId, string? ClientName, string? ClientPhone, string? VisitStatus);

    /// <summary>Ошибка в задании на выдачу (текст на языке интерфейса) или null.</summary>
    public static string? Validate(IssueSpec spec)
    {
        if (spec.Percent ? spec.Value is <= 0 or > 100 : spec.Value <= 0)
            return spec.Percent
                ? Tr.T("Процент скидки — от 0,01 до 100.", "Арзандатуу пайызы — 0,01ден 100гө чейин.", "The discount percentage must be from 0.01 to 100.", "İndirim yüzdesi 0,01 ile 100 arasında olmalı.", "Chegirma foizi 0,01 dan 100 gacha bo'lishi kerak.")
                : Tr.T("Сумма скидки должна быть больше нуля.", "Арзандатуунун суммасы нөлдөн чоң болушу керек.", "The discount amount must be greater than zero.", "İndirim tutarı sıfırdan büyük olmalı.", "Chegirma summasi noldan katta bo'lishi kerak.");
        if (spec.MaxUses is < 1 or > MaxUsesLimit)
            return Tr.T($"Число применений — от 1 до {MaxUsesLimit}.", $"Колдонуу саны — 1ден {MaxUsesLimit}ге чейин.", $"The number of uses must be from 1 to {MaxUsesLimit}.", $"Kullanım sayısı 1 ile {MaxUsesLimit} arasında olmalı.", $"Qo'llanish soni 1 dan {MaxUsesLimit} gacha bo'lishi kerak.");
        if (spec.ValidDays is < 1 or > 3650)
            return Tr.T("Срок — от 1 до 3650 дней или «без срока».", "Мөөнөт — 1ден 3650 күнгө чейин же «мөөнөтсүз».", "The term is 1 to 3650 days or “no expiry”.", "Süre 1 ile 3650 gün arasında olmalı veya «süresiz».", "Muddat — 1 dan 3650 kungacha yoki «muddatsiz».");
        if (spec.MinReceipt is < 0)
            return Tr.T("Минимальная сумма чека не может быть отрицательной.", "Чектин минималдуу суммасы терс болбошу керек.", "The minimum receipt amount cannot be negative.", "Minimum fiş tutarı negatif olamaz.", "Chekning minimal summasi manfiy bo'lmasligi kerak.");
        return null;
    }

    /// <summary>Выдать новый купон. Перед этим из реестра убираются отработавшие: просроченные больше недели назад и полностью израсходованные
    /// (<paramref name="usedOf"/> — сколько раз купон уже применён), а также заблокированные старше 90 дней. Возвращает новый список и код для печати (показать один раз).</summary>
    public static (List<CouponRecord> Records, string Code, CouponRecord Record) Issue(
        IEnumerable<CouponRecord> current, IssueSpec spec, DateTimeOffset now, string? issuedBy = null, Func<string, int>? usedOf = null, string? salt = null)
    {
        var error = Validate(spec);
        if (error is not null)
            throw new ArgumentException(error);
        var list = Cleanup(current, now, usedOf);
        var code = CouponCode.Generate();
        var record = new CouponRecord
        {
            Id = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(),
            Hash = CouponCode.Hash(code, salt), // 2026-12-17: новые купоны — с солью компании (salt пусто — прежний хэш)
            Last2 = code[^2..],
            ClientId = string.IsNullOrWhiteSpace(spec.ClientId) ? null : spec.ClientId.Trim(),
            ClientName = string.IsNullOrWhiteSpace(spec.ClientId) || string.IsNullOrWhiteSpace(spec.ClientName) ? null : spec.ClientName.Trim(),
            ClientPhone = string.IsNullOrWhiteSpace(spec.ClientId) || string.IsNullOrWhiteSpace(spec.ClientPhone) ? null : spec.ClientPhone.Trim(),
            Kind = spec.Percent ? KindPercent : KindSum,
            Value = Math.Round(spec.Value, 2, MidpointRounding.AwayFromZero),
            MaxUses = spec.MaxUses,
            MinReceipt = spec.MinReceipt is > 0 ? Math.Round(spec.MinReceipt.Value, 2, MidpointRounding.AwayFromZero) : null,
            CreatedAt = now.ToUnixTimeMilliseconds(),
            ExpiresAt = spec.ValidDays is { } days ? now.AddDays(days).ToUnixTimeMilliseconds() : null,
            VisitStatus = string.IsNullOrWhiteSpace(spec.VisitStatus) ? null : spec.VisitStatus,
        };
        list.Insert(0, record);
        return (list, code, record);
    }

    /// <summary>Убирает отработавшие записи (см. <see cref="Issue"/>). Копия списка — исходный не меняется.</summary>
    public static List<CouponRecord> Cleanup(IEnumerable<CouponRecord> current, DateTimeOffset now, Func<string, int>? usedOf)
    {
        var nowMs = now.ToUnixTimeMilliseconds();
        var week = (long)TimeSpan.FromDays(7).TotalMilliseconds;
        var quarter = (long)TimeSpan.FromDays(90).TotalMilliseconds;
        return current.Where(r =>
            !(r.ExpiresAt is { } exp && nowMs - exp > week)
            && !(r.BlockedAt is { } blocked && nowMs - blocked > quarter)
            && !(usedOf is not null && usedOf(r.Id) >= r.MaxUses)).ToList();
    }

    /// <summary>Заблокировать купон (касса скажет «заблокирован»); true — состояние изменилось.</summary>
    public static bool Block(IEnumerable<CouponRecord> records, string id, DateTimeOffset now)
    {
        var record = records.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
        if (record is null || record.BlockedAt is not null)
            return false;
        record.BlockedAt = now.ToUnixTimeMilliseconds();
        return true;
    }

    /// <summary>Снять блокировку; true — состояние изменилось.</summary>
    public static bool Unblock(IEnumerable<CouponRecord> records, string id)
    {
        var record = records.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
        if (record is null || record.BlockedAt is null)
            return false;
        record.BlockedAt = null;
        return true;
    }

    /// <summary>Проверка отсканированной строки по реестру. Порядок: формат → запись → блокировка → срок → остаток применений → чужой клиент.
    /// <paramref name="clientId"/> — клиент текущего чека (null — клиента нет: именной купон допустим, касса подставит его сама).</summary>
    public static CouponCheck Verify(string? raw, IReadOnlyCollection<CouponRecord> records, DateTimeOffset now, Func<string, int> usedOf, string? clientId, string? salt = null)
    {
        if (!CouponCode.TryParse(raw, out var code))
            return new CouponCheck(CouponStatus.NotCoupon);
        // 2026-12-17: ищем и по хэшу с солью, и по старому без соли — купоны, выданные до соли, продолжают работать.
        var hashes = CouponCode.AcceptedHashes(code, salt);
        var record = records.FirstOrDefault(r => hashes.Any(h => CouponCode.HashEquals(r.Hash, h)));
        if (record is null)
            return new CouponCheck(CouponStatus.Unknown);
        return Check(record, now, usedOf, clientId);
    }

    /// <summary>То же, что <see cref="Verify"/>, но для уже найденной записи (чек с приложенным купоном перед оплатой: кода у кассы уже нет, есть только запись).</summary>
    public static CouponCheck Check(CouponRecord record, DateTimeOffset now, Func<string, int> usedOf, string? clientId)
    {
        var used = usedOf(record.Id);
        if (record.BlockedAt is not null)
            return new CouponCheck(CouponStatus.Blocked, record, used);
        if (record.ExpiresAt is { } exp && now.ToUnixTimeMilliseconds() >= exp)
            return new CouponCheck(CouponStatus.Expired, record, used);
        if (used >= record.MaxUses)
            return new CouponCheck(CouponStatus.Exhausted, record, used);
        if (record.IsPersonal && !string.IsNullOrWhiteSpace(clientId)
            && !string.Equals(record.ClientId, clientId.Trim(), StringComparison.OrdinalIgnoreCase))
            return new CouponCheck(CouponStatus.WrongClient, record, used);
        return new CouponCheck(CouponStatus.Ok, record, used);
    }

    /// <summary>Хватает ли суммы чека на минимум купона. <paramref name="receiptBase"/> — сумма товаров после скидок на строки.</summary>
    public static bool MeetsMinimum(CouponRecord record, decimal receiptBase) =>
        record.MinReceipt is not { } min || receiptBase + 0.004m >= min;

    /// <summary>Сколько сомов скидки даёт купон на сумму <paramref name="receiptBase"/> (не больше самой суммы).</summary>
    public static decimal DiscountAmount(CouponRecord record, decimal receiptBase)
    {
        if (receiptBase <= 0)
            return 0m;
        var amount = record.IsPercent ? receiptBase * record.Value / 100m : record.Value;
        return Math.Round(Math.Min(amount, receiptBase), 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>«10 %» или «200 сом» — для сообщений и купона.</summary>
    public static string ValueText(CouponRecord record) =>
        record.IsPercent
            ? record.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " %"
            : MoneyText.Som(record.Value);

    public static string StatusText(CouponStatus status, CouponCheck? check = null) => status switch
    {
        CouponStatus.Unknown => Tr.T("Этот купон кассе неизвестен: его нет в списке купонов магазина (выдан не здесь, удалён или касса ещё не получила список). Скидка не применена.",
            "Бул купон кассага белгисиз: ал дүкөндүн купондор тизмесинде жок (бул жерде берилген эмес, өчүрүлгөн же касса тизмени азырынча алган эмес). Арзандатуу колдонулган жок.",
            "This till does not know this coupon: it is not in the shop's coupon list (issued elsewhere, removed, or the till has not received the list yet). The discount was not applied.",
            "Bu kasa bu kuponu tanımıyor: mağazanın kupon listesinde yok (başka yerde verilmiş, silinmiş veya kasa listeyi henüz almamış). İndirim uygulanmadı.",
            "Bu kassa kuponni tanimaydi: u do'kon kuponlari ro'yxatida yo'q (boshqa joyda berilgan, o'chirilgan yoki kassa ro'yxatni hali olmagan). Chegirma qo'llanmadi."),
        CouponStatus.Blocked => Tr.T("Купон заблокирован владельцем. Скидка не применена.", "Купонду ээси бөгөттөгөн. Арзандатуу колдонулган жок.",
            "The coupon was blocked by the owner. The discount was not applied.", "Kupon sahibi tarafından engellendi. İndirim uygulanmadı.", "Kuponni egasi bloklagan. Chegirma qo'llanmadi."),
        CouponStatus.Expired => Tr.T("Срок действия купона истёк. Скидка не применена.", "Купондун мөөнөтү бүттү. Арзандатуу колдонулган жок.",
            "The coupon has expired. The discount was not applied.", "Kuponun süresi doldu. İndirim uygulanmadı.", "Kupon muddati tugagan. Chegirma qo'llanmadi."),
        CouponStatus.Exhausted => Tr.T("Все применения купона уже использованы. Скидка не применена.", "Купондун бардык колдонулуштары жумшалды. Арзандатуу колдонулган жок.",
            "All uses of the coupon have been used up. The discount was not applied.", "Kuponun tüm kullanımları bitti. İndirim uygulanmadı.", "Kuponning barcha qo'llanishlari ishlatilgan. Chegirma qo'llanmadi."),
        CouponStatus.WrongClient => check?.Record is { ClientName: { Length: > 0 } name }
            ? Tr.T($"Это именной купон клиента «{name}» — в чеке другой клиент. Скидка не применена.", $"Бул «{name}» кардарынын жеке купону — чекте башка кардар. Арзандатуу колдонулган жок.",
                $"This is a personal coupon of “{name}” — the receipt has another customer. The discount was not applied.", $"Bu «{name}» müşterisinin kişisel kuponu — fişte başka müşteri var. İndirim uygulanmadı.",
                $"Bu «{name}» mijozining shaxsiy kuponi — chekda boshqa mijoz. Chegirma qo'llanmadi.")
            : Tr.T("Это именной купон другого клиента. Скидка не применена.", "Бул башка кардардын жеке купону. Арзандатуу колдонулган жок.",
                "This is another customer's personal coupon. The discount was not applied.", "Bu başka bir müşterinin kişisel kuponu. İndirim uygulanmadı.", "Bu boshqa mijozning shaxsiy kuponi. Chegirma qo'llanmadi."),
        CouponStatus.MinReceipt => check?.Record is { MinReceipt: { } min }
            ? Tr.T($"Купон действует на чек от {MoneyText.Som(min)}. Добавьте товары — скидка применится при следующем скане.", $"Купон {MoneyText.Som(min)} жана андан жогору чекке жарайт. Товар кошуңуз — арзандатуу кийинки сканерлөөдө колдонулат.",
                $"The coupon works on receipts of {MoneyText.Som(min)} or more. Add items — the discount applies on the next scan.", $"Kupon {MoneyText.Som(min)} ve üzeri fişlerde geçerli. Ürün ekleyin — indirim bir sonraki okutmada uygulanır.",
                $"Kupon {MoneyText.Som(min)} va undan yuqori cheklarda amal qiladi. Mahsulot qo'shing — chegirma keyingi skanerlashda qo'llanadi.")
            : "",
        _ => "",
    };
}
