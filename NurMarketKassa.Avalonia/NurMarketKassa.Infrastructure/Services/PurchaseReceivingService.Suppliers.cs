using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using NurMarketKassa.Models;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

// 2026-12-19: часть приёмки вынесена из PurchaseReceivingService.cs без изменений логики (оптимизация, аудит 19.12).
public sealed partial class PurchaseReceivingService
{
    public async Task<List<Supplier>> LoadSuppliersAsync(CancellationToken ct = default) => (await LoadSuppliersWithSourceAsync(ct).ConfigureAwait(false)).Suppliers;

    /// <summary>2026-11-28 (владелец: «если интернет пропал, поставщики не грузятся»): список поставщиков и, если он взят из сохранённой копии (нет связи), — время этой копии (null — свежий, с сервера).
    /// Политика одна на все окна (<see cref="SuppliersLoadPolicy"/>): при любом сбое сервера — копия сразу (не ждём сеть дольше 8 с), копии нет — ошибка. Успешный список ещё и пишется
    /// в прежнюю память приёмки (suppliers-cache.json), как и раньше.</summary>
    public async Task<(List<Supplier> Suppliers, DateTimeOffset? CachedAt)> LoadSuppliersWithSourceAsync(CancellationToken ct = default)
    {
        // 2026-11-06 (баг 3 журнала клиента): сессия уже объявлена недействительной — на сервер не ходим (раньше 11 запросов за 2 с, каждый с отказом и записью в журнал):
        // берём сохранённый список, а без него — понятный отказ «Сессия недействительна»; в журнал — раз в 10 минут.
        if (SessionExpiryMonitor.IsExpired)
        {
            SessionExpiryMonitor.LogOnce("suppliers-list", "Поставщики: сессия недействительна — запрос списка не отправляю, беру сохранённый (если есть).");
            if (SuppliersSnapshotStore.Load() is { Items.Count: > 0 } offline)
                return (offline.Items.Select(ToSupplier).ToList(), offline.SavedAt);
            throw new ApiException(NurMarketApiClient.AuthInvalidHintRu, 401);
        }
        // 2026-11-06: офлайн-приход — список поставщиков запоминается на диск (по компании); без связи окно приёма берёт последний удачный, а не падает.
        // 2026-11-28: при ЛЮБОМ отказе (нет сети, таймаут 8 с, 4xx/5xx, 401, «предохранитель») — сохранённая копия (SuppliersLoadPolicy); нет копии — ошибка, как раньше.
        var load = await SuppliersLoadPolicy.LoadAsync(LoadSupplierInfosFromServerAsync, ct).ConfigureAwait(false);
        var list = load.Items.Select(ToSupplier).ToList();
        if (!load.FromCache)
            SaveSuppliersCache(list);
        return (list, load.CachedAt);
    }

    private static Supplier ToSupplier(SupplierInfo s) =>
        new(s.Id, s.Name, string.IsNullOrWhiteSpace(s.Inn) ? null : s.Inn, string.IsNullOrWhiteSpace(s.Phone) ? null : s.Phone);

    /// <summary>2026-11-06 (живой тест, Б-5): сохранённый список поставщиков этой компании (память кассы) для окон, у которых свой запрос списка («Закупки»); null — списка нет.</summary>
    public static List<Supplier>? CachedSuppliers() => LoadSuppliersCache() is { Count: > 0 } list ? list : null;

    /// <summary>2026-11-06 (Б-5): окно «Закупки» загрузило список поставщиков своим запросом — запоминаем его в память кассы, чтобы без интернета приём не оставался с пустым списком.</summary>
    public static void RememberSuppliers(IEnumerable<SupplierInfo> suppliers) =>
        SaveSuppliersCache(suppliers.Where(s => !string.IsNullOrWhiteSpace(s.Id) && !string.IsNullOrWhiteSpace(s.Name))
            .Select(s => new Supplier(s.Id, s.Name, string.IsNullOrWhiteSpace(s.Inn) ? null : s.Inn, string.IsNullOrWhiteSpace(s.Phone) ? null : s.Phone)).ToList());

    internal static string SuppliersCachePath => Path.Combine(AppPaths.Roaming, AppMode.DataFolderName, "suppliers-cache.json"); // 2026-11-28: internal — читает SuppliersSnapshotStore

    private sealed class SuppliersCacheFile
    {
        public string CompanyId { get; set; } = "";
        public List<Supplier> Items { get; set; } = new();
    }

    /// <summary>2026-11-06 (Б-5): настоящий id компании для файла памяти. LastCompany может быть ещё не загружен (раньше в файл писалось пусто) — тогда берём компанию из ключа данных
    /// аккаунта («c:{id}», его ставит AccountDataIsolation), чтобы список чужой компании не показался после смены аккаунта.</summary>
    internal static string CurrentCompanyId() // 2026-11-28: internal — общий id компании для SuppliersSnapshotStore
    {
        var id = CompanyInfoService.LastCompany?.Id ?? "";
        if (id.Length > 0)
            return id;
        var key = UserPreferences.Instance.LastDataAccountKey ?? "";
        var at = key.LastIndexOf("c:", StringComparison.Ordinal);
        return at >= 0 ? key[(at + 2)..].Trim() : "";
    }

    private static void SaveSuppliersCache(List<Supplier> list)
    {
        try
        {
            if (list.Count == 0)
                return;
            Directory.CreateDirectory(Path.GetDirectoryName(SuppliersCachePath)!);
            AtomicFile.WriteAllTextWithRetry(SuppliersCachePath, JsonSerializer.Serialize(new SuppliersCacheFile { CompanyId = CurrentCompanyId(), Items = list }));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Поставщики: список не сохранён на диск ({ex.Message}).", "WARNING");
        }
    }

    private static List<Supplier>? LoadSuppliersCache()
    {
        try
        {
            if (!File.Exists(SuppliersCachePath))
                return null;
            var file = JsonSerializer.Deserialize<SuppliersCacheFile>(File.ReadAllText(SuppliersCachePath));
            var company = CurrentCompanyId();
            // Старые записи с пустой компанией (до этой правки) читаем для текущей компании; чужую — нет (при смене компании файл ещё и уносится в карантин: CompanyStoreRegistry).
            if (file is null || (file.CompanyId.Length > 0 && company.Length > 0 && !string.Equals(file.CompanyId, company, StringComparison.OrdinalIgnoreCase)))
                return null; // чужая компания — не показываем
            return file.Items;
        }
        catch
        {
            return null;
        }
    }

    // 2026-11-28: отдаёт SupplierInfo со всеми реквизитами (раньше — укороченный Supplier): полная копия для SuppliersSnapshotStore; разбор строки — тот же, что у «Поставщиков» (ParseSupplier:
    // название — full_name, иначе name, llc, телефон).
    private async Task<List<SupplierInfo>> LoadSupplierInfosFromServerAsync(CancellationToken ct)
    {
        var data = await Api.ListSuppliersAsync(ct).ConfigureAwait(false);
        var rows = data.ValueKind == JsonValueKind.Array
            ? data.EnumerateArray()
            : data.ValueKind == JsonValueKind.Object && data.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array
                ? r.EnumerateArray()
                : default;

        var list = new List<SupplierInfo>();
        foreach (var row in rows)
            if (SupplierApiService.ParseSupplier(row) is { } info && !string.IsNullOrWhiteSpace(info.Id) && !string.IsNullOrWhiteSpace(info.Name))
                list.Add(info);

        return list.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>2026-10-20, владелец: «+ Новый поставщик» в карточке товара — создаёт поставщика в NurCRM (clients/, type=suppliers,
    /// как сайт). Возвращает созданного (id из ответа сервера); null — сервер не вернул id.</summary>
    public async Task<Supplier?> CreateSupplierAsync(string name, string phone, CancellationToken ct = default)
    {
        var row = await Api.CreateSupplierAsync(name, phone, ct).ConfigureAwait(false);
        var id = Str(row, "id");
        if (string.IsNullOrWhiteSpace(id))
            return null;
        return new Supplier(id!, (Str(row, "full_name") ?? name).Trim(), Str(row, "inn")?.Trim(), (Str(row, "phone") ?? phone).Trim());
    }

    /// <summary>2026-10-19: поставщик из списка NurCRM, похожий на распознанного в накладной: сначала по ИНН (цифры совпали), затем
    /// по названию без кавычек и формы (ОсОО, ООО, ИП…). Только предложение — выбирает владелец. null — похожего нет.</summary>
    public static Supplier? MatchSupplier(IEnumerable<Supplier> suppliers, string? name, string? inn)
    {
        var list = suppliers.Where(s => !string.IsNullOrEmpty(s.Id)).ToList();
        var innDigits = new string((inn ?? "").Where(char.IsDigit).ToArray());
        if (innDigits.Length >= 6 && list.FirstOrDefault(s => new string((s.Inn ?? "").Where(char.IsDigit).ToArray()) == innDigits) is { } byInn)
            return byInn;
        var key = SupplierNameKey(name);
        if (key.Length < 3)
            return null;
        return list.FirstOrDefault(s => SupplierNameKey(s.Name) == key)
               ?? (list.Where(s => SupplierNameKey(s.Name) is { Length: >= 4 } k && (k.Contains(key, StringComparison.Ordinal) || key.Contains(k, StringComparison.Ordinal)))
                   .Take(2).ToList() is { Count: 1 } one ? one[0] : null);
    }

    /// <summary>2026-10-19: название поставщика для сверки — без регистра, кавычек, знаков и организационно-правовой формы.</summary>
    public static string SupplierNameKey(string? name)
    {
        // 2026-10-31: «L.T.D.» / «L.L.C.» (буквы через точки) схлопываются в «ltd» / «llc», а форма «OcOO» (латинские O и c, как её читает ИИ с фото) —
        // в «осоо»: раньше такие слова не отбрасывались и поставщик из накладной не находился в списке.
        var lower = System.Text.RegularExpressions.Regex.Replace((name ?? "").ToLowerInvariant().Replace('ё', 'е'), @"(?<=\b\p{L})\.(?=\p{L}\b)", "");
        static string Fold(string w) => w.Replace('o', 'о').Replace('c', 'с').Replace('a', 'а').Replace('p', 'р').Replace('e', 'е').Replace('x', 'х').Replace('k', 'к');
        var words = System.Text.RegularExpressions.Regex.Split(lower, @"[^\p{L}\p{N}]+")
            .Where(w => w.Length > 0 && Fold(w) is not ("осоо" or "ооо" or "оао" or "зао" or "ао" or "пао" or "ип" or "чп" or "тоо" or "фх") && w is not ("llc" or "ltd"))
            .ToList();
        return string.Join(" ", words);
    }

    /// <summary>Товар, который раньше приходовали от поставщика: последняя цена закупки и количество.</summary>
    public sealed record SupplierProduct(string ProductId, string Name, double LastPurchasePrice, double LastQuantity, DateTime LastAt);

    /// <summary>2026-10-11, тестировщик (склад.md, 2.2.1): «при выборе поставщика не отображаются товары, которые
    /// оприходовались на его имя (как на сайте)». Приходы с сервера (suppliers/receipts — и сделанные на сайте, и кассой),
    /// только этого поставщика: каждый товар один раз, с последней ценой закупки; свежие первыми.</summary>
    public async Task<List<SupplierProduct>> LoadSupplierProductsAsync(Supplier supplier, CancellationToken ct = default)
    {
        var byProduct = new Dictionary<string, SupplierProduct>(StringComparer.OrdinalIgnoreCase);
        for (var page = 1; page <= 5; page++)
        {
            var data = await Api.ListSupplierReceiptsAsync(page, 100, ct).ConfigureAwait(false);
            if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("results", out var receipts)
                || receipts.ValueKind != JsonValueKind.Array)
                break;
            foreach (var receipt in receipts.EnumerateArray())
            {
                var supplierId = Str(receipt, "supplier") ?? Str(receipt, "supplier_id");
                var supplierName = Str(receipt, "supplier_name");
                var ours = (supplierId is not null && string.Equals(supplierId, supplier.Id, StringComparison.OrdinalIgnoreCase))
                           || (supplierId is null && supplierName is not null && string.Equals(supplierName.Trim(), supplier.Name.Trim(), StringComparison.CurrentCultureIgnoreCase));
                if (!ours || !receipt.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                    continue;
                DateTime.TryParse(Str(receipt, "created_at"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at);
                foreach (var item in items.EnumerateArray())
                {
                    var productId = Str(item, "product_id") ?? Str(item, "product");
                    if (productId is null || (byProduct.TryGetValue(productId, out var known) && known.LastAt >= at))
                        continue;
                    byProduct[productId] = new SupplierProduct(productId, Str(item, "product_name") ?? Str(item, "name") ?? "",
                        Num(item, "purchase_price"), Num(item, "qty"), at);
                }
            }
            if (!data.TryGetProperty("next", out var next) || next.ValueKind != JsonValueKind.String)
                break;
        }
        PosLogger.Log($"Приёмка: товары поставщика «{supplier.Name}» — {byProduct.Count}.", "STOCK");
        return byProduct.Values.OrderByDescending(p => p.LastAt).ToList();
    }

    // ------------------------------------------------------------------ 2026-11-07: цена продажи после ответа сервера
}
