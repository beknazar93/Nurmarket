using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using NurMarketKassa.Models;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

// 2026-12-19: часть приёмки вынесена из PurchaseReceivingService.cs без изменений логики (оптимизация, аудит 19.12).
public sealed partial class PurchaseReceivingService
{
    private void EnsureTable(Microsoft.Data.Sqlite.SqliteConnection connection)
    {
        if (_tableReady)
            return;

        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS ProductPurchaseHistory (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                company_id TEXT,
                product_id TEXT NOT NULL,
                product_name TEXT,
                barcode TEXT,
                quantity REAL NOT NULL,
                unit TEXT,
                purchase_price REAL NOT NULL,
                sale_price REAL,
                supplier_name TEXT,
                receipt_id TEXT,
                employee TEXT,
                at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_purchase_history_product ON ProductPurchaseHistory(product_id);
            """;
        command.ExecuteNonQuery();
        _tableReady = true;
    }

    private void AppendHistory(ReceivingLineVm line, string? supplierName, string? employee, string? receiptId) =>
        AppendHistoryBatch(new[] { line }, supplierName, employee, receiptId);

    /// <summary>2026-11-06: В5 Л-4 (шаг 3, п. 8; замер «Волна 1 — В5»): запись истории закупок всего прихода ОДНОЙ транзакцией, одной подготовленной командой.
    /// Раньше на каждую строку — своё соединение, замок записи и отдельная фиксация при synchronous=FULL (fsync на строку): 50 строк ≈ 41–48 мс, на HDD до 2 с.
    /// Время строк — общая отметка + по одному «тику» на строку, чтобы порядок «позже — новее» (ORDER BY at DESC) остался, как при записи по одной.
    /// Ошибку записи истории вызывающий по-прежнему только журналирует; при сбое пачки строки пробуются по одной, чтобы одна плохая не потеряла остальные.</summary>
    internal void AppendHistoryBatch(IReadOnlyList<ReceivingLineVm> lines, string? supplierName, string? employee, string? receiptId, DateTime? receivedAt = null)
    {
        if (lines.Count == 0)
            return;
        var company = DatabaseService.Instance.CurrentCompany();
        var stamp = receivedAt ?? DateTime.Now; // 2026-11-06: офлайн-приход — в истории закупок время ПРИЁМА, а не отправки
        try
        {
            DatabaseService.Instance.WithConnection(connection =>
            {
                EnsureTable(connection);
                using var transaction = connection.BeginTransaction();
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO ProductPurchaseHistory
                        (company_id, product_id, product_name, barcode, quantity, unit, purchase_price,
                         sale_price, supplier_name, receipt_id, employee, at)
                    VALUES ($company, $product, $name, $barcode, $qty, $unit, $purchase,
                            $sale, $supplier, $receipt, $employee, $at);
                    """;
                var pCompany = command.Parameters.Add("$company", Microsoft.Data.Sqlite.SqliteType.Text);
                var pProduct = command.Parameters.Add("$product", Microsoft.Data.Sqlite.SqliteType.Text);
                var pName = command.Parameters.Add("$name", Microsoft.Data.Sqlite.SqliteType.Text);
                var pBarcode = command.Parameters.Add("$barcode", Microsoft.Data.Sqlite.SqliteType.Text);
                var pQty = command.Parameters.Add("$qty", Microsoft.Data.Sqlite.SqliteType.Real);
                var pUnit = command.Parameters.Add("$unit", Microsoft.Data.Sqlite.SqliteType.Text);
                var pPurchase = command.Parameters.Add("$purchase", Microsoft.Data.Sqlite.SqliteType.Real);
                var pSale = command.Parameters.Add("$sale", Microsoft.Data.Sqlite.SqliteType.Real);
                var pSupplier = command.Parameters.Add("$supplier", Microsoft.Data.Sqlite.SqliteType.Text);
                var pReceipt = command.Parameters.Add("$receipt", Microsoft.Data.Sqlite.SqliteType.Text);
                var pEmployee = command.Parameters.Add("$employee", Microsoft.Data.Sqlite.SqliteType.Text);
                var pAt = command.Parameters.Add("$at", Microsoft.Data.Sqlite.SqliteType.Text);
                pCompany.Value = (object?)company ?? DBNull.Value;
                pSupplier.Value = (object?)supplierName ?? DBNull.Value;
                pReceipt.Value = (object?)receiptId ?? DBNull.Value;
                pEmployee.Value = (object?)employee ?? DBNull.Value;
                for (var i = 0; i < lines.Count; i++)
                {
                    var line = lines[i];
                    pProduct.Value = (object?)line.ProductId ?? DBNull.Value; // как раньше: пустой код товара даст NOT NULL-ошибку этой строки
                    pName.Value = (object?)line.ProductName ?? DBNull.Value;
                    pBarcode.Value = (object?)line.Barcode ?? DBNull.Value;
                    pQty.Value = line.Quantity;
                    pUnit.Value = (object?)line.Unit ?? DBNull.Value;
                    pPurchase.Value = line.PurchasePrice;
                    pSale.Value = line.SalePrice;
                    pAt.Value = stamp.AddTicks(i).ToString("o", CultureInfo.InvariantCulture);
                    command.ExecuteNonQuery();
                }
                transaction.Commit();
            });
        }
        catch (Exception ex) when (lines.Count > 1)
        {
            // Пачка откатилась целиком (например, у одной строки нет кода товара): пишем по одной, плохая строка не должна терять остальные.
            PosLogger.Log($"Приёмка: пачка истории закупок не записана ({ex.Message}), пишу строки по одной.", "WARNING");
            for (var i = 0; i < lines.Count; i++)
            {
                try
                {
                    AppendHistoryBatch(new[] { lines[i] }, supplierName, employee, receiptId, receivedAt);
                }
                catch (Exception lineEx)
                {
                    PosLogger.Log($"Приёмка: строка истории закупок не записана: {lineEx.Message}", "WARNING");
                }
            }
        }
    }

    /// <summary>2026-11-06: В5 25.4 — таблица истории создаётся под замком ЗАПИСИ один раз, чтения после этого идут через WithReadConnection (без замка записи, не ждут запись продажи).</summary>
    private void EnsureTableReady()
    {
        if (!_tableReady)
            DatabaseService.Instance.WithConnection(EnsureTable);
    }

    public List<HistoryEntry> LoadLocalHistory(string productId)
    {
        // 2026-11-06: В5 25.4 — чтение через WithReadConnection (раньше WithConnection брал замок ЗАПИСИ: окно «Пополнение» и накладная ждали продажу и наоборот).
        var map = LoadLocalHistoryMany(new[] { productId });
        return map.TryGetValue(productId, out var list) ? list : new List<HistoryEntry>();
    }

    /// <summary>2026-11-06: В5 Л-3 (шаг 3, п. 8): история закупок СРАЗУ для многих товаров — «Пополнение» (до 300 товаров) и накладная вызывали LoadLocalHistory на каждый товар:
    /// соединение, два PRAGMA, замок записи на каждый (300 захватов, пока продажа ждёт). Здесь пачками по 500 кодов одним <c>IN (…)</c>, замок чтения берётся один раз.
    /// Результат — словарь «код товара → записи, новые первыми» (как у <see cref="LoadLocalHistory"/>); товары без истории в словаре отсутствуют.</summary>
    public Dictionary<string, List<HistoryEntry>> LoadLocalHistoryMany(IReadOnlyCollection<string> productIds)
    {
        var result = new Dictionary<string, List<HistoryEntry>>(StringComparer.Ordinal);
        var ids = productIds.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0)
            return result;
        EnsureTableReady();
        const int batchSize = 500;
        var tillName = Tr.T("Касса", "Касса", "Till", "Kasa", "Kassa"); // 2026-11-06: В5 — один раз на вызов, а не на каждую строку
        DatabaseService.Instance.WithReadConnection(connection =>
        {
            for (var offset = 0; offset < ids.Count; offset += batchSize)
            {
                var batch = ids.Skip(offset).Take(batchSize).ToList();
                using var command = connection.CreateCommand();
                var names = new string[batch.Count];
                for (var i = 0; i < batch.Count; i++)
                {
                    names[i] = "$p" + i;
                    command.Parameters.AddWithValue(names[i], batch[i]);
                }
                command.CommandText = "SELECT product_id, at, quantity, unit, purchase_price, sale_price, supplier_name, employee, receipt_id "
                    + "FROM ProductPurchaseHistory WHERE product_id IN (" + string.Join(",", names) + ")"
                    + DatabaseService.Instance.OwnRowsClauseFor(command)
                    + " ORDER BY at DESC;";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    // 2026-11-06: В5 — время записано как «o» (ToString("o")): точный разбор формата втрое быстрее общего TryParse, а на тысячах строк это основная часть чтения
                    var atText = reader.GetString(1);
                    if (!DateTime.TryParseExact(atText, "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at))
                        DateTime.TryParse(atText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out at);
                    var productId = reader.GetString(0);
                    if (!result.TryGetValue(productId, out var list))
                        result[productId] = list = new List<HistoryEntry>();
                    list.Add(new HistoryEntry(
                        at,
                        reader.GetDouble(2),
                        reader.IsDBNull(3) ? null : reader.GetString(3),
                        reader.GetDouble(4),
                        reader.IsDBNull(5) ? null : reader.GetDouble(5),
                        reader.IsDBNull(6) ? null : reader.GetString(6),
                        reader.IsDBNull(7) ? null : reader.GetString(7),
                        tillName,
                        reader.IsDBNull(8) ? null : reader.GetString(8)));
                }
            }
        });
        return result;
    }

    /// <summary>История закупок товара: приёмки этой кассы плюс приходы от поставщиков с сервера
    /// (в том числе сделанные на сайте). Приход, который провела сама касса, есть в обоих
    /// местах — показываем его один раз, из кассы: там помнится ещё и цена продажи.</summary>
    public async Task<List<HistoryEntry>> LoadHistoryAsync(string productId, CancellationToken ct = default)
    {
        var local = LoadLocalHistory(productId);
        var known = local.Where(h => !string.IsNullOrWhiteSpace(h.ReceiptId)).Select(h => h.ReceiptId!).ToHashSet();
        var result = new List<HistoryEntry>(local);

        try
        {
            for (var page = 1; page <= 3; page++)
            {
                var data = await Api.ListSupplierReceiptsAsync(page, 100, ct).ConfigureAwait(false);
                if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("results", out var receipts)
                    || receipts.ValueKind != JsonValueKind.Array)
                    break;

                foreach (var receipt in receipts.EnumerateArray())
                {
                    var receiptId = Str(receipt, "id");
                    if (receiptId is not null && known.Contains(receiptId))
                        continue;
                    if (!receipt.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                        continue;

                    DateTime.TryParse(Str(receipt, "created_at"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at);
                    foreach (var item in items.EnumerateArray())
                    {
                        if (!string.Equals(Str(item, "product_id") ?? Str(item, "product"), productId, StringComparison.OrdinalIgnoreCase))
                            continue;

                        result.Add(new HistoryEntry(
                            at,
                            Num(item, "qty"),
                            Str(item, "unit"),
                            Num(item, "purchase_price"),
                            null,
                            Str(receipt, "supplier_name"),
                            Str(receipt, "created_by_name"),
                            Tr.T("Закупки на сайте", "Сайттагы сатып алуулар", "Website purchases", "Sitedeki alımlar", "Saytdagi xaridlar"),
                            receiptId));
                    }
                }

                if (!data.TryGetProperty("next", out var next) || next.ValueKind != JsonValueKind.String)
                    break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PosLogger.Log($"История закупок: приходы с сервера не загружены: {ex.Message}", "WARNING");
        }

        return result.OrderByDescending(h => h.At).ToList();
    }
}
