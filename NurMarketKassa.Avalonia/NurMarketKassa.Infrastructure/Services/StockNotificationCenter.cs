using System.Text.Json;
using NurMarketKassa.Models.Pos;

namespace NurMarketKassa.Services;

/// <summary>Файл <c>owner-notifications.json</c>: отметки «прочитано» и последняя копия сроков годности (для работы без связи). Данные компании.</summary>
public sealed class StockNotificationData
{
    public string CompanyId { get; set; } = "";
    public List<string> Read { get; set; } = new();
    public DateTime? ExpiryAtUtc { get; set; }
    public List<StockExpiringRow>? Expiry { get; set; }
}

/// <summary>Уведомления на сейчас. <c>ExpiryAtUtc</c> — когда сроки получены с сервера (null — ещё ни разу).</summary>
public sealed record StockNoticeSnapshot(IReadOnlyList<StockNotice> Notices, IReadOnlySet<string> ReadKeys, DateTime? ExpiryAtUtc, bool StockLoaded)
{
    public static readonly StockNoticeSnapshot Empty = new([], new HashSet<string>(), null, false);

    public bool IsRead(StockNotice notice) => ReadKeys.Contains(notice.Key);

    public int Unread => Notices.Count(n => !ReadKeys.Contains(n.Key));

    public bool ExpiryLoaded => ExpiryAtUtc is not null;

    public StockNoticeCounts Counts => StockNotifications.Count(Notices);
}

/// <summary>
/// 2026-12-03 (задача D): состояние колокольчика программы владельца. Прочитанное не шумит повторно; ключ снимается, только когда уведомление ушло
/// из списка (товар пополнили, партию списали) — тогда в следующий раз это новое уведомление. Пока источник не загружен, его отметки не трогаются.
/// Файл — в папке данных программы, привязан к компании (CompanyStoreRegistry.CompanyItems + поле CompanyId): чужие отметки и сроки не показываются.
/// </summary>
public sealed class StockNotificationCenter
{
    public const string FileName = "owner-notifications.json";

    /// <summary>Только для тестов: другой файл.</summary>
    public static string? PathOverride { get; set; }

    public static string FilePath => PathOverride ?? Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "owner-notifications.json");

    private readonly Func<string> _companyId;
    private StockNotificationData? _data;
    private string _dataPath = "";
    private IReadOnlyList<StockNotice> _notices = [];

    public StockNotificationCenter(Func<string>? companyId = null) =>
        _companyId = companyId ?? (() => CompanyInfoService.KnownCompanyId ?? "");

    public StockNoticeSnapshot Current { get; private set; } = StockNoticeSnapshot.Empty;

    /// <summary>Пересчитать. <paramref name="products"/> — снимок каталога (пустой — остатки ещё не загружены); <paramref name="freshExpiry"/> и
    /// <paramref name="freshExpiryAtUtc"/> — сроки, полученные с сервера в этом запуске (null — нет связи или ещё не пришли: берётся сохранённая копия).</summary>
    public StockNoticeSnapshot Refresh(IReadOnlyList<CatalogProductTileVm> products, IReadOnlyList<StockExpiringRow>? freshExpiry, DateTime? freshExpiryAtUtc, DateTime today)
    {
        var data = Data();
        var changed = false;
        if (freshExpiry is not null && freshExpiryAtUtc is { } at && data.ExpiryAtUtc != at)
        {
            data.Expiry = freshExpiry.ToList();
            data.ExpiryAtUtc = at;
            changed = true;
        }

        var catalog = new Dictionary<string, CatalogProductTileVm>(products.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var p in products)
            if (!string.IsNullOrEmpty(p.Id))
                catalog.TryAdd(p.Id, p);

        var notices = new List<StockNotice>();
        if (data.Expiry is { } rows)
            notices.AddRange(StockNotifications.Expiry(rows, today, catalog));
        if (products.Count > 0)
            notices.AddRange(StockNotifications.Stock(products));
        _notices = notices;

        var active = notices.Select(n => n.Key).ToHashSet(StringComparer.Ordinal);
        var removed = data.Read.RemoveAll(k => !active.Contains(k)
            && (k.StartsWith(StockNotifications.StockPrefix, StringComparison.Ordinal) ? products.Count > 0 : data.Expiry is not null));
        if (changed || removed > 0)
            Save(data);

        return Publish(data, products.Count > 0);
    }

    public StockNoticeSnapshot MarkRead(IEnumerable<StockNotice> notices)
    {
        var data = Data();
        var read = data.Read.ToHashSet(StringComparer.Ordinal);
        var added = false;
        foreach (var n in notices)
            if (read.Add(n.Key))
            {
                data.Read.Add(n.Key);
                added = true;
            }

        if (added)
            Save(data);
        return Publish(data, Current.StockLoaded);
    }

    public StockNoticeSnapshot MarkAllRead() => MarkRead(_notices);

    private StockNoticeSnapshot Publish(StockNotificationData data, bool stockLoaded) =>
        Current = new StockNoticeSnapshot(_notices, data.Read.ToHashSet(StringComparer.Ordinal), data.ExpiryAtUtc, stockLoaded);

    /// <summary>Данные текущей компании; сменилась компания (или файл в тестах) — перечитываются, прежние уведомления забываются.</summary>
    private StockNotificationData Data()
    {
        var company = _companyId() ?? "";
        var path = FilePath;
        if (_data is { } d && _dataPath == path && string.Equals(d.CompanyId, company, StringComparison.OrdinalIgnoreCase))
            return d;
        _notices = [];
        Current = StockNoticeSnapshot.Empty;
        _dataPath = path;
        return _data = Load(path, company);
    }

    private static StockNotificationData Load(string path, string company)
    {
        try
        {
            if (company.Length > 0 && File.Exists(path)
                && JsonSerializer.Deserialize<StockNotificationData>(AtomicFile.ReadWithRetry(path)) is { } data
                && string.Equals(data.CompanyId, company, StringComparison.OrdinalIgnoreCase))
            {
                data.Read ??= new();
                return data;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Уведомления склада: файл не прочитан, начат заново ({ex.Message}).", "WARNING");
        }

        return new StockNotificationData { CompanyId = company };
    }

    private static void Save(StockNotificationData data)
    {
        if (data.CompanyId.Length == 0)
            return; // компания неизвестна — только в памяти, чтобы отметки не достались другой
        try
        {
            AtomicFile.WriteAllTextWithRetry(FilePath, JsonSerializer.Serialize(data));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PosLogger.Log($"Уведомления склада: отметки не сохранены ({ex.Message}).", "WARNING");
        }
    }
}
