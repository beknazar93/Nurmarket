using NurMarketKassa.Models.Pos;

namespace NurMarketKassa.Services;

// 2026-12-03 (задача D, владелец: «в программе владельца выведи в сводках или сделай колокольчик уведомлений, чтобы туда выходили уведомления об окончании
// срока годности и о количестве товаров на складе»): ОДИН расчёт уведомлений — сроки по партиям сервера (ProductExpiryIndex) и остатки по каталогу.

/// <summary>Вид уведомления. Порядок — порядок групп в панели; первые три — сроки годности.</summary>
public enum StockNoticeKind
{
    Expired,
    Expiring7,
    Expiring30,
    Negative,
    OutOfStock,
    Low,
}

/// <summary>Одно уведомление: товар, остаток (для сроков — остаток партии), срок и партия (для сроков), порог «заканчивается» (для остатков).</summary>
public sealed record StockNotice(StockNoticeKind Kind, string ProductId, string Title, double Quantity, string Unit,
    DateTime? Date = null, int? DaysLeft = null, string LotNo = "", string BatchId = "", double Threshold = 0)
{
    public bool IsExpiry => Kind <= StockNoticeKind.Expiring30;

    /// <summary>Ключ отметки «прочитано». Вид входит в ключ: «истекает за 30 дней» → «за 7» → «просрочено» — новое уведомление, а повтор того же — нет.</summary>
    public string Key => IsExpiry
        ? $"{StockNotifications.ExpiryPrefix}{Kind}|{ProductId}|{(BatchId.Length > 0 ? BatchId : LotNo)}|{Date:yyyy-MM-dd}"
        : $"{StockNotifications.StockPrefix}{Kind}|{ProductId}";
}

/// <summary>Числа для карточки «Требует внимания»: товаров со сроками (просрочено и ближайшие 30 дней), заканчивается, нет в наличии (вместе с «в минусе» — как на «Складе»).</summary>
public sealed record StockNoticeCounts(int ExpiryProducts, int Low, int OutOfStock);

public static class StockNotifications
{
    public const int SoonDays = 7;
    public const int MonthDays = 30;
    internal const string ExpiryPrefix = "exp:";
    internal const string StockPrefix = "stk:";

    /// <summary>Сроки: просрочено, ближайшие 7 дней, 8–30 дней. Партии без остатка и со сроком дальше 30 дней не показываются. Дни считаются от <paramref name="today"/>,
    /// поэтому сохранённая вчера копия сегодня показывает верные группы.</summary>
    public static List<StockNotice> Expiry(IEnumerable<StockExpiringRow> rows, DateTime today, IReadOnlyDictionary<string, CatalogProductTileVm>? catalog = null)
    {
        var map = new Dictionary<string, StockNotice>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.Quantity <= 0.0005 || string.IsNullOrWhiteSpace(row.ProductId))
                continue;
            var days = (int)(row.Date.Date - today.Date).TotalDays;
            var expired = days < 0 || (row.Expired && days <= 0);
            if (!expired && days > MonthDays)
                continue;
            CatalogProductTileVm? tile = null;
            catalog?.TryGetValue(row.ProductId, out tile);
            var title = tile?.Title is { Length: > 0 } t ? t : row.Name;
            if (string.IsNullOrWhiteSpace(title))
                continue;
            var notice = new StockNotice(expired ? StockNoticeKind.Expired : days <= SoonDays ? StockNoticeKind.Expiring7 : StockNoticeKind.Expiring30,
                row.ProductId, title, row.Quantity, tile?.Unit ?? "", row.Date.Date, days, row.LotNo ?? "", row.BatchId ?? "");
            // две строки без номера партии с одним сроком — одно уведомление с общим остатком
            map[notice.Key] = map.TryGetValue(notice.Key, out var same) ? same with { Quantity = same.Quantity + notice.Quantity } : notice;
        }

        return map.Values.OrderBy(n => n.Kind).ThenBy(n => n.Date).ThenBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Остатки по каталогу: «в минусе», «нет в наличии», «заканчивается» (минимальный остаток карточки, иначе общий порог — <see cref="CatalogProductTileVm.IsLow"/>,
    /// то же правило, что на «Складе»). Услуги остатка не имеют.</summary>
    public static List<StockNotice> Stock(IEnumerable<CatalogProductTileVm> products)
    {
        var list = new List<StockNotice>();
        foreach (var p in products)
        {
            if (p.IsService || string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Title))
                continue;
            var threshold = p.MinQuantity is > 0 ? p.MinQuantity.Value : CatalogProductTileVm.LowStockQuantityThreshold;
            StockNoticeKind kind;
            if (p.IsNegativeStock)
                kind = StockNoticeKind.Negative;
            else if (p.Quantity <= 0)
                kind = StockNoticeKind.OutOfStock;
            else if (CatalogProductTileVm.IsLow(p.Quantity, p.MinQuantity))
                kind = StockNoticeKind.Low;
            else
                continue;
            list.Add(new StockNotice(kind, p.Id, p.Title, p.Quantity, p.Unit ?? "", Threshold: threshold));
        }

        return list
            .OrderBy(n => n.Kind)
            .ThenBy(n => n.Kind == StockNoticeKind.Low ? n.Quantity / n.Threshold : n.Kind == StockNoticeKind.Negative ? n.Quantity : 0)
            .ThenBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static StockNoticeCounts Count(IEnumerable<StockNotice> notices)
    {
        var list = notices as IReadOnlyCollection<StockNotice> ?? notices.ToList();
        return new StockNoticeCounts(
            list.Where(n => n.IsExpiry).Select(n => n.ProductId).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            list.Count(n => n.Kind == StockNoticeKind.Low),
            list.Count(n => n.Kind is StockNoticeKind.OutOfStock or StockNoticeKind.Negative));
    }

    public static string KindTitle(StockNoticeKind kind) => kind switch
    {
        StockNoticeKind.Expired => Tr.T("Просрочено", "Мөөнөтү өткөн", "Expired", "Süresi geçmiş", "Muddati o'tgan"),
        StockNoticeKind.Expiring7 => Tr.T("Срок истекает за 7 дней", "Мөөнөтү 7 күндө бүтөт", "Expires within 7 days", "7 gün içinde sona eriyor", "Muddati 7 kunda tugaydi"),
        StockNoticeKind.Expiring30 => Tr.T("Срок истекает за 30 дней", "Мөөнөтү 30 күндө бүтөт", "Expires within 30 days", "30 gün içinde sona eriyor", "Muddati 30 kunda tugaydi"),
        StockNoticeKind.Negative => Tr.T("Остаток в минусе", "Калдык минуста", "Negative stock", "Eksi stok", "Qoldiq minusda"),
        StockNoticeKind.OutOfStock => Tr.T("Нет в наличии", "Калдыкта жок", "Out of stock", "Stokta yok", "Mavjud emas"),
        _ => Tr.T("Заканчивается", "Түгөнүп баратат", "Running low", "Tükenmek üzere", "Tugab bormoqda"),
    };

    /// <summary>Строка под названием товара: партия, срок и остаток — или остаток и минимум.</summary>
    public static string Details(StockNotice n)
    {
        var qty = n.Quantity.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture) + (n.Unit.Length > 0 ? " " + n.Unit : "");
        var left = Tr.T($"остаток {qty}", $"калдык {qty}", $"stock {qty}", $"stok {qty}", $"qoldiq {qty}");
        if (n.IsExpiry)
        {
            var date = $"{n.Date:dd.MM.yyyy}";
            var days = n.DaysLeft ?? 0;
            var when = n.Kind == StockNoticeKind.Expired
                ? Tr.T($"просрочен с {date}", $"{date} тартып мөөнөтү өткөн", $"expired {date}", $"{date} tarihinde süresi geçti", $"{date} dan muddati o'tgan")
                : days == 0
                    ? Tr.T($"годен до {date} (сегодня)", $"{date} чейин жарактуу (бүгүн)", $"expires {date} (today)", $"son tarih {date} (bugün)", $"{date} gacha yaroqli (bugun)")
                    : Tr.T($"годен до {date} (через {days} дн.)", $"{date} чейин жарактуу ({days} күн калды)", $"expires {date} (in {days} d)", $"son tarih {date} ({days} gün sonra)", $"{date} gacha yaroqli ({days} kundan keyin)");
            var lot = n.LotNo.Length > 0 ? Tr.T($"Партия № {n.LotNo}", $"Партия № {n.LotNo}", $"Lot {n.LotNo}", $"Parti {n.LotNo}", $"Partiya № {n.LotNo}") + " · " : "";
            return lot + when + " · " + left;
        }

        if (n.Kind != StockNoticeKind.Low)
            return left;
        var min = n.Threshold.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture);
        return left + " · " + Tr.T($"порог {min}", $"чек {min}", $"threshold {min}", $"eşik {min}", $"chegara {min}");
    }
}
