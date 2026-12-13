using System.Text.Json;
using System.Text.Json.Serialization;

namespace NurMarketKassa.Services;

/// <summary>2026-12-10: одно применение купона — по одному чеку. <see cref="SaleRef"/> — номер продажи или временная ссылка очереди (<see cref="QueuedSaleRef"/>).</summary>
public sealed class CouponUseEntry
{
    [JsonPropertyName("c")] public string CouponId { get; set; } = "";
    [JsonPropertyName("s")] public string SaleRef { get; set; } = "";
    [JsonPropertyName("t")] public long At { get; set; }
    /// <summary>Применение возвращено (полный возврат чека или чек закрыт без отправки) — в остаток не входит.</summary>
    [JsonPropertyName("r")] public bool Released { get; set; }
}

/// <summary>2026-12-10: журнал применений скидочных купонов — файл coupon-uses.json в локальной папке кассы (общий для кассы и программы владельца на этом ПК,
/// схема базы не меняется). ВАЖНО: счётчик локальный — пока сервер не считает применения, у каждой кассы он свой (честно сказано в окне купонов и в Маркетплейсе).
/// Применение записывается только ПОСЛЕ успешной оплаты (в том числе чека в очереди без связи); полный возврат чека возвращает применение, частичный — нет.
/// Запись идёт под межпроцессным замком (<see cref="AtomicFile.Update"/>). Повторная запись того же (купон, чек) ничего не задваивает.</summary>
public sealed class CouponUseJournal
{
    private const int MaxEntries = 20000;
    private readonly string _path;

    public CouponUseJournal(string path) => _path = path;

    private static CouponUseJournal? _default;

    /// <summary>Журнал этой кассы (%LOCALAPPDATA%\NurMarketKassa\coupon-uses.json).</summary>
    public static CouponUseJournal Default => _default ??= new CouponUseJournal(Path.Combine(AppPaths.KassaLocal, "coupon-uses.json"));

    /// <summary>Сколько раз купон применён (возвращённые не считаются).
    /// 2026-12-11 (аудит 11.12, блокер 3): журнал не читается (занят, повреждён без целой копии) — купон считается НЕдоступным (fail-closed): возвращается заведомо большое число,
    /// и проверка купона даёт «применения исчерпаны». Понятный текст кассиру — <see cref="IsAvailable"/> / <see cref="UnavailableText"/> (проверяются раньше). Раньше было 0 — скидка без ограничений.</summary>
    public int UsedCount(string couponId) => UsedCountOrNull(couponId) ?? FailClosedUses;

    /// <summary>Заведомо больше любого лимита применений (для fail-closed).</summary>
    public const int FailClosedUses = int.MaxValue / 4;

    /// <summary>2026-12-11: то же, что <see cref="UsedCount"/>, но null — журнал не прочитан (для показа в окне купонов, где «?» честнее, чем «исчерпан»).</summary>
    public int? UsedCountOrNull(string couponId)
    {
        var list = Read();
        if (list is null)
            return null;
        var n = 0;
        foreach (var e in list)
            if (!e.Released && string.Equals(e.CouponId, couponId, StringComparison.OrdinalIgnoreCase))
                n++;
        return n;
    }

    /// <summary>2026-12-11 (аудит 11.12, блокер 3): журнал прочитан (или его ещё нет). false — локальные купоны на этой кассе временно не применяются.</summary>
    public bool IsAvailable => Read() is not null;

    /// <summary>2026-12-11: прогреть кэш журнала вне UI-потока (скан купона, перед оплатой): потом проверка в UI-потоке берёт данные из памяти.</summary>
    public void Warm() => _ = Read();

    /// <summary>2026-12-11: текст кассиру, когда журнал применений не читается.</summary>
    public static string UnavailableText() => Tr.T(
        "Журнал применений купонов на этой кассе недоступен (файл занят или повреждён), поэтому остаток купона проверить нельзя. Скидка не применена. Повторите через минуту; если не поможет — обратитесь в поддержку.",
        "Бул кассадагы купон колдонуу журналы жеткиликсиз (файл ээленген же бузулган), ошондуктан купондун калдыгын текшерүүгө болбойт. Арзандатуу колдонулган жок. Бир мүнөттөн кийин кайталаңыз; жардам бербесе — колдоо кызматына кайрылыңыз.",
        "The coupon usage journal on this till is unavailable (the file is locked or damaged), so the coupon's remaining uses cannot be checked. The discount was not applied. Try again in a minute; if that does not help, contact support.",
        "Bu kasadaki kupon kullanım günlüğü kullanılamıyor (dosya kilitli veya bozuk), bu yüzden kuponun kalan hakkı kontrol edilemiyor. İndirim uygulanmadı. Bir dakika sonra tekrar deneyin; olmazsa desteğe başvurun.",
        "Bu kassadagi kupon qo'llanish jurnali mavjud emas (fayl band yoki buzilgan), shuning uchun kupon qoldig'ini tekshirib bo'lmaydi. Chegirma qo'llanmadi. Bir daqiqadan keyin qayta urining; yordam bermasa — qo'llab-quvvatlashga murojaat qiling.");

    /// <summary>Применён ли купон в этом чеке (не возвращён).</summary>
    public bool IsUsedInSale(string couponId, string? saleRef) =>
        !string.IsNullOrWhiteSpace(saleRef) && (Read() ?? new()).Any(e => !e.Released
            && string.Equals(e.CouponId, couponId, StringComparison.OrdinalIgnoreCase) && string.Equals(e.SaleRef, saleRef, StringComparison.Ordinal));

    /// <summary>Записать применение. Без номера чека (<paramref name="saleRef"/> пусто) — запись всё равно делается под служебной ссылкой, чтобы остаток не завышался.</summary>
    public void Record(string couponId, string? saleRef, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(couponId))
            return;
        var key = string.IsNullOrWhiteSpace(saleRef) ? "nosale:" + Guid.NewGuid().ToString("n") : saleRef.Trim();
        Mutate(list =>
        {
            if (list.Any(e => string.Equals(e.CouponId, couponId, StringComparison.OrdinalIgnoreCase) && string.Equals(e.SaleRef, key, StringComparison.Ordinal)))
                return false;
            list.Add(new CouponUseEntry { CouponId = couponId.Trim(), SaleRef = key, At = now.ToUnixTimeMilliseconds() });
            if (list.Count > MaxEntries)
                list.RemoveRange(0, list.Count - MaxEntries);
            return true;
        });
    }

    /// <summary>Полный возврат чека (или чек очереди закрыт без отправки): применение возвращается купону. true — что-то освобождено.</summary>
    public bool ReleaseForSale(string? saleRef)
    {
        if (string.IsNullOrWhiteSpace(saleRef))
            return false;
        var any = false;
        Mutate(list =>
        {
            foreach (var e in list.Where(e => !e.Released && string.Equals(e.SaleRef, saleRef.Trim(), StringComparison.Ordinal)))
            {
                e.Released = true;
                any = true;
            }
            return any;
        });
        return any;
    }

    /// <summary>Чек очереди принят сервером — записи под временной ссылкой переезжают на номер продажи.</summary>
    public void Relink(string from, string to)
    {
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to))
            return;
        Mutate(list =>
        {
            var changed = false;
            foreach (var e in list.Where(e => string.Equals(e.SaleRef, from, StringComparison.Ordinal)))
            {
                e.SaleRef = to;
                changed = true;
            }
            return changed;
        });
    }

    /// <summary>Оставить записи только живых купонов (реестр почищен при выдаче). Возвращённые старше 30 дней тоже уходят.</summary>
    public void Prune(IReadOnlyCollection<string> liveCouponIds, DateTimeOffset now)
    {
        var cutoff = now.AddDays(-30).ToUnixTimeMilliseconds();
        Mutate(list => list.RemoveAll(e => !liveCouponIds.Contains(e.CouponId, StringComparer.OrdinalIgnoreCase) || (e.Released && e.At < cutoff)) > 0);
    }

    // 2026-12-11 (аудит 10.12 и 11.12, оптимизация): журнал (до 20 тыс. записей) больше не читается и не разбирается целиком на КАЖДЫЙ вызов (скан, проверка перед оплатой, окно купонов —
    // UsedCount на каждый купон): разобранный список держится в памяти, пока у файла те же время изменения и размер. Свою запись кэш сбрасывает сам.
    private readonly object _cacheGate = new();
    private List<CouponUseEntry>? _cache;
    private (DateTime Time, long Length) _cacheStamp;

    private static bool IsValidList(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<List<CouponUseEntry>>(text) is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>2026-12-11 (аудит 11.12, блокер 3): рабочего файла нет, а рядом лежит .bad — журнал был испорчен и целой копии не нашлось. Пустой журнал здесь — неправда (все купоны снова «полные»),
    /// поэтому журнал считается недоступным и поверх не пишется, пока поддержка не разберёт файл.</summary>
    private bool LostToCorruption() => !File.Exists(_path) && File.Exists(_path + ".bad");

    /// <summary>null — журнал не прочитан (занят, нет доступа, повреждён без целой копии .bak).</summary>
    private List<CouponUseEntry>? Read()
    {
        try
        {
            lock (_cacheGate)
            {
                var info = new FileInfo(_path);
                if (!info.Exists)
                {
                    if (LostToCorruption())
                    {
                        PosLogger.Log("Журнал купонов повреждён (есть coupon-uses.json.bad, целой копии нет) — локальные купоны недоступны.", "WARNING");
                        return null;
                    }
                    _cache = null;
                    return new();
                }
                var stamp = (info.LastWriteTimeUtc, info.Length);
                if (_cache is not null && _cacheStamp == stamp)
                    return _cache;
                // битый файл AtomicFile переименует в .bad и вернёт данные из копии .bak (если она целая) — вместо прежнего «пусто и затереть»
                var text = AtomicFile.ReadAllText(_path, IsValidList);
                if (string.IsNullOrWhiteSpace(text))
                {
                    if (LostToCorruption())
                    {
                        PosLogger.Log("Журнал купонов повреждён и целой копии нет (сохранён как coupon-uses.json.bad) — локальные купоны недоступны, поверх не пишем.", "ERROR");
                        return null;
                    }
                    return new();
                }
                var list = JsonSerializer.Deserialize<List<CouponUseEntry>>(text) ?? new();
                var after = new FileInfo(_path);
                _cache = list;
                _cacheStamp = after.Exists ? (after.LastWriteTimeUtc, after.Length) : default;
                return list;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            PosLogger.Log($"Журнал купонов не прочитан ({ex.GetType().Name}): локальные купоны временно недоступны.", "WARNING");
            return null;
        }
    }

    private void Mutate(Func<List<CouponUseEntry>, bool> change)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            lock (_cacheGate)
            {
                _cache = null; // своя запись: следующее чтение — с диска
                if (LostToCorruption())
                {
                    PosLogger.Log("Журнал купонов повреждён (coupon-uses.json.bad) — запись не делается, чтобы не начать счёт с нуля.", "WARNING");
                    return;
                }
                AtomicFile.Update(_path, text =>
                {
                    var list = new List<CouponUseEntry>();
                    if (!string.IsNullOrWhiteSpace(text))
                        list = JsonSerializer.Deserialize<List<CouponUseEntry>>(text) ?? new();
                    else if (LostToCorruption())
                        return null; // файл только что признан битым и целой копии нет — поверх не пишем
                    return change(list) ? JsonSerializer.Serialize(list) : null;
                }, IsValidList);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            PosLogger.Log($"Журнал купонов: запись не удалась ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }
}
