using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

// 2026-12-19 (ТЗ «ИИ-закупщик», п. 3.1, исполнитель B): прайс «товар × поставщик» с датами. Источники этапа 1: (1) строки приходов suppliers/receipts/ за 180 дней
// (цена закупки строки, дата прихода) — кэш с догрузкой только НОВЫХ приходов (id уже учтённых хранятся); (2) цены, которые владелец вписал вручную (ответ на «Спросить цены»).
// Хранение: отдельный JSON supplier-prices.&lt;компания&gt;.json рядом с журналом закупок (AppPaths через PurchasesStore.StorageDir) — схема pos_local.db и purchases.json не меняется.
// Сети нет: приходы приносит вызывающий (окно/фон), книга только считает. Этап 2 — прайс поставщика с сервера (вопрос Умару 4).

public enum PriceSource { Receipt, Manual }

/// <summary>Одна известная цена: товар у поставщика на дату. ReceiptId — для цен из прихода (по нему приход не учитывается дважды).</summary>
public sealed record PricePoint(string ProductId, string ProductName, string SupplierId, string SupplierName, double Price, DateTime At, PriceSource Source,
    string ReceiptId = "", double Qty = 0);

/// <summary>Цена товара у поставщика на сегодня: AgeDays — давность; IsFresh — не старше срока годности цены (приход — 60 дней, вручную — 30); Avg90 — средняя за 90 дней по приходам (null — приходов нет).</summary>
public sealed record SupplierOffer(string ProductId, string SupplierId, string SupplierName, double Price, DateTime At, PriceSource Source, int AgeDays, bool IsFresh, double? Avg90);

public sealed class SupplierPriceBook
{
    /// <summary>Сколько дней хранятся цены (старше — удаляются при <see cref="Prune"/>).</summary>
    public const int KeepDays = 180;
    public const int AvgDays = 90;

    private readonly object _gate = new();
    private readonly List<PricePoint> _points = new();
    private readonly HashSet<string> _receipts = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _path;

    public SupplierPriceBook(string? path = null) => _path = path;

    /// <summary>Открыть книгу компании на этом ПК. <paramref name="dir"/> — своя папка (тесты/стенд); по умолчанию рядом с журналом закупок.</summary>
    public static SupplierPriceBook Open(string? companyId = null, string? dir = null)
    {
        var company = (companyId ?? PurchasesStore.CurrentCompany).Trim();
        var safe = new string(company.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        var book = new SupplierPriceBook(Path.Combine(dir ?? PurchasesStore.StorageDir, $"supplier-prices.{(safe.Length > 0 ? safe : "default")}.json"));
        book.Load();
        return book;
    }

    private sealed class FileModel
    {
        public List<PricePoint> Points { get; set; } = new();
        public List<string> Receipts { get; set; } = new();
    }

    public void Load()
    {
        if (_path is null)
            return;
        lock (_gate)
        {
            try
            {
                if (AtomicFile.ReadAllText(_path) is { } text && JsonSerializer.Deserialize<FileModel>(text) is { } m)
                {
                    _points.Clear();
                    _points.AddRange(m.Points.Where(p => p.Price > 0 && p.ProductId.Length > 0));
                    _receipts.Clear();
                    foreach (var r in m.Receipts)
                        _receipts.Add(r);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"ИИ-закупщик: прайс поставщиков не прочитан ({ex.Message}) — начат заново.", "WARNING");
            }
        }
    }

    public void Save()
    {
        if (_path is null)
            return;
        lock (_gate)
        {
            try
            {
                AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(new FileModel { Points = _points.ToList(), Receipts = _receipts.ToList() }));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"ИИ-закупщик: прайс поставщиков не записан ({ex.Message}).", "WARNING");
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
                return _points.Count;
        }
    }

    /// <summary>Дата последнего учтённого прихода — с неё вызывающему достаточно догружать приходы (новее — дозагрузка, старее — уже в книге).</summary>
    public DateTime? LastReceiptAt
    {
        get
        {
            lock (_gate)
                return _points.Where(p => p.Source == PriceSource.Receipt).Select(p => (DateTime?)p.At).Max();
        }
    }

    // ------------------------------------------------------------------ пополнение

    /// <summary>Добавить приходы: учитываются только новые (по Id), не быстрые («одной суммой»), не старше 180 дней, строки с ценой &gt; 0 и количеством &gt; 0.
    /// Возвращает, сколько цен добавлено. Приход без даты пропускается. Книга сама не пишет на диск — после пачки вызвать <see cref="Save"/>.</summary>
    public int AddReceipts(IEnumerable<SupplierReceipt> receipts, DateTime nowLocal)
    {
        var added = 0;
        var from = nowLocal.Date.AddDays(-KeepDays);
        lock (_gate)
        {
            foreach (var r in receipts)
            {
                if (r.IsQuick || r.CreatedAt is not { } at || at.Date < from || r.SupplierId.Length == 0)
                    continue;
                if (r.Id.Length > 0 && !_receipts.Add(r.Id))
                    continue;
                foreach (var l in r.Lines)
                {
                    if (l.ProductId.Length == 0 || l.PurchasePrice <= 0 || l.Qty <= 0)
                        continue;
                    _points.Add(new PricePoint(l.ProductId, l.ProductName, r.SupplierId, r.SupplierName, l.PurchasePrice, at, PriceSource.Receipt, r.Id, l.Qty));
                    added++;
                }
            }
        }
        return added;
    }

    /// <summary>Цена, вписанная владельцем (ответ запасного поставщика). Годна <see cref="ProcurementSettings.ManualPriceDays"/> дней. Книга не пишет на диск — вызвать <see cref="Save"/>.</summary>
    public void SetManual(string productId, string productName, string supplierId, string supplierName, double price, DateTime at)
    {
        if (productId.Length == 0 || supplierId.Length == 0 || !(price > 0) || !double.IsFinite(price))
            return;
        lock (_gate)
        {
            // одна ручная цена на пару «товар × поставщик × день» — повторный ввод заменяет
            _points.RemoveAll(p => p.Source == PriceSource.Manual && p.ProductId == productId && p.SupplierId == supplierId && p.At.Date == at.Date);
            _points.Add(new PricePoint(productId, productName, supplierId, supplierName, price, at, PriceSource.Manual));
        }
    }

    /// <summary>Удалить цены старше 180 дней. Возвращает, сколько удалено.</summary>
    public int Prune(DateTime nowLocal)
    {
        var from = nowLocal.Date.AddDays(-KeepDays);
        lock (_gate)
            return _points.RemoveAll(p => p.At.Date < from);
    }

    // ------------------------------------------------------------------ чтение

    /// <summary>Цены товара по приходам (любые поставщики) за период, от старых к новым — для <see cref="PurchasePriceWatch"/>.</summary>
    public List<PricePoint> ReceiptHistory(string productId, DateTime from, DateTime to)
    {
        lock (_gate)
            return _points.Where(p => p.Source == PriceSource.Receipt && string.Equals(p.ProductId, productId, StringComparison.OrdinalIgnoreCase) && p.At >= from && p.At <= to)
                .OrderBy(p => p.At).ToList();
    }

    /// <summary>Все цены по приходам за период (для сводки «что подорожало»), от старых к новым.</summary>
    public List<PricePoint> ReceiptsBetween(DateTime from, DateTime to)
    {
        lock (_gate)
            return _points.Where(p => p.Source == PriceSource.Receipt && p.At >= from && p.At <= to).OrderBy(p => p.At).ToList();
    }

    /// <summary>Последняя цена товара у поставщика по приходам (null — не покупали за 180 дней).</summary>
    public PricePoint? LastReceipt(string productId, string supplierId)
    {
        lock (_gate)
            return _points.Where(p => p.Source == PriceSource.Receipt && string.Equals(p.ProductId, productId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(p.SupplierId, supplierId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.At).FirstOrDefault();
    }

    /// <summary>Средняя цена закупки за 90 дней (простое среднее строк приходов) по товару и поставщику; supplierId == null — по всем поставщикам. null — приходов нет.</summary>
    public double? Average90(string productId, string? supplierId, DateTime asOf)
    {
        var from = asOf.Date.AddDays(-AvgDays);
        lock (_gate)
        {
            var prices = _points.Where(p => p.Source == PriceSource.Receipt && p.At >= from && p.At <= asOf
                    && string.Equals(p.ProductId, productId, StringComparison.OrdinalIgnoreCase)
                    && (supplierId is null || string.Equals(p.SupplierId, supplierId, StringComparison.OrdinalIgnoreCase)))
                .Select(p => p.Price).ToList();
            return prices.Count > 0 ? prices.Average() : null;
        }
    }

    /// <summary>Цены товара по поставщикам на дату <paramref name="asOf"/>: по каждому поставщику — самая свежая годная цена (приход или ручная); если годных нет — самая свежая устаревшая
    /// (IsFresh = false → «цена устарела, спросить»). Дешёвые — первыми среди годных.</summary>
    public List<SupplierOffer> Offers(string productId, DateTime asOf, ProcurementSettings settings)
    {
        lock (_gate)
        {
            var result = new List<SupplierOffer>();
            foreach (var g in _points.Where(p => string.Equals(p.ProductId, productId, StringComparison.OrdinalIgnoreCase) && p.At <= asOf)
                         .GroupBy(p => p.SupplierId, StringComparer.OrdinalIgnoreCase))
            {
                bool Fresh(PricePoint p) => (asOf.Date - p.At.Date).Days <= (p.Source == PriceSource.Manual ? settings.ManualPriceDays : settings.PriceFreshDays);
                var ordered = g.OrderByDescending(p => p.At).ThenByDescending(p => p.Source == PriceSource.Manual ? 1 : 0).ToList();
                var pick = ordered.FirstOrDefault(Fresh) ?? ordered[0];
                var avgFrom = asOf.Date.AddDays(-AvgDays);
                var avgPrices = g.Where(p => p.Source == PriceSource.Receipt && p.At >= avgFrom).Select(p => p.Price).ToList();
                result.Add(new SupplierOffer(productId, pick.SupplierId, pick.SupplierName, pick.Price, pick.At, pick.Source, Math.Max(0, (asOf.Date - pick.At.Date).Days), Fresh(pick),
                    avgPrices.Count > 0 ? avgPrices.Average() : null));
            }
            return result.OrderByDescending(o => o.IsFresh).ThenBy(o => o.Price).ToList();
        }
    }
}
