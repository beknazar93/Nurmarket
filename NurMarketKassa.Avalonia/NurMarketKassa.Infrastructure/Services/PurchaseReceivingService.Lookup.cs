using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using NurMarketKassa.Models;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

// 2026-12-19: часть приёмки вынесена из PurchaseReceivingService.cs без изменений логики (оптимизация, аудит 19.12).
public sealed partial class PurchaseReceivingService
{
    /// <summary>Строка приёмки по штрихкоду: свой склад (сначала локальный каталог, он мгновенный,
    /// потом сервер — вдруг товар добавили на сайте минуту назад), общая база CRM, неизвестный.</summary>
    public async Task<ReceivingLineVm> LookupAsync(string barcode, double quantity, CancellationToken ct = default)
    {
        var code = barcode.Trim();

        // 2026-10-21: этот компьютер — тем же поиском, что касса (ProductCodeLookup: штрихкод в базе кассы, id, доп.
        // штрихкод пока индекс не прогрет, размер, артикул), без весовой этикетки (склад не находит товар по скану).
        var tile = ProductCodeLookup.FindLocal(code, allowWeightLabel: false)?.Product;
        if (tile is not null)
        {
            LogScan(code, "база кассы", $"товар {tile.Id}");
            return FromTile(tile, quantity);
        }

        // 2026-11-06: офлайн-приход — связи нет: сервер не спрашиваем (раньше каждый скан ждал таймаут запроса до 55 с). Неизвестный штрихкод встаёт как новый товар,
        // приход сохранится в очередь; если товар на самом деле есть на складе — сервер отклонит дубль штрихкода, и приход покажет «Требует внимания».
        if (BackgroundReceivingQueue.NoConnectionNow)
        {
            LogScan(code, "нет связи", "неизвестно");
            return new ReceivingLineVm { Barcode = code, ProductName = "", Source = ReceivingSource.Unknown, Quantity = quantity };
        }

        var forms = ProductCodeLookup.Candidates(code);
        try
        {
            var product = await Api.FindWarehouseProductByBarcodeAsync(code, ct).ConfigureAwait(false);
            // 2026-11-11 (владелец: «многие товары показывает как ВЕСОВОЙ»): сервер по коду «20…29» мог вернуть ЧУЖОЙ товар (весовой по PLU внутри кода).
            // Берём товар склада, только если у него именно этот штрихкод (основной или дополнительный), иначе ответ отбрасываем и ищем дальше.
            if (product is { } other && !ServerAnswerHasCode(other, forms, requireField: true))
            {
                LogScan(code, "склад на сервере", $"отброшен товар {Str(other, "id") ?? "?"} — у него другой штрихкод");
                product = null;
            }
            if (product is { } p)
            {
                LogScan(code, "склад на сервере", $"товар {Str(p, "id") ?? "?"}");
                var price = Num(p, "price");
                var purchase = Num(p, "purchase_price");
                var name = Str(p, "name") ?? code;
                var unit = Str(p, "unit") ?? "шт";
                return new ReceivingLineVm
                {
                    ProductId = Str(p, "id"),
                    Barcode = Str(p, "barcode") ?? code,
                    ProductName = name,
                    Unit = unit,
                    OriginalName = name,
                    OriginalUnit = unit,
                    Source = ReceivingSource.Warehouse,
                    StockBefore = Num(p, "quantity"),
                    Quantity = quantity,
                    PurchasePrice = purchase,
                    SalePrice = price,
                    OriginalPurchasePrice = purchase,
                    OriginalSalePrice = price,
                    OriginalMarkupPercent = Num(p, "markup_percent"),
                };
            }

            var global = await Api.FindGlobalProductByBarcodeAsync(code, ct).ConfigureAwait(false);
            // 2026-10-03: UPC-A из сканера (12 цифр) ↔ EAN-13 с нулём в общей базе — см. BarcodeForms.
            if (global is null && BarcodeForms.Alternate(code) is { } alternate)
                global = await Api.FindGlobalProductByBarcodeAsync(alternate, ct).ConfigureAwait(false);
            // 2026-11-11: и из общей базы — только товар с этим штрихкодом (поля штрихкода в ответе нет — ответ на точный запрос по коду принимаем).
            if (global is { } otherGlobal && !ServerAnswerHasCode(otherGlobal, forms, requireField: false))
            {
                LogScan(code, "общая база NurCRM", "отброшен ответ — другой штрихкод");
                global = null;
            }
            if (global is { } g)
            {
                LogScan(code, "общая база NurCRM", "найден");
                var fromBase = new ReceivingLineVm
                {
                    Barcode = Str(g, "barcode") ?? code,
                    ProductName = Str(g, "name") ?? "",
                    Source = ReceivingSource.GlobalBase,
                    Quantity = quantity,
                };
                GlobalProducts.GlobalProductFields.ApplyTo(fromBase, g); // 2026-12-04: категория и единица общей базы, если есть в ответе
                return fromBase;
            }
        }
        catch (AmbiguousBarcodeException)
        {
            // 2026-11-11 (ответ Умара): один штрихкод у нескольких товаров — НЕ «новый товар» и не случайный: окно показывает понятное сообщение, строки не добавляет.
            LogScan(code, "склад на сервере", "неоднозначный штрихкод (у нескольких товаров)");
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Нет связи — не повод терять скан: строка встанет как новая, и название можно
            // вписать руками. При проведении сервер всё равно ещё раз увидит штрихкод.
            PosLogger.Log($"Приёмка: поиск штрихкода {MaskCode(code)} на сервере не удался: {ex.Message}", "WARNING");
        }

        LogScan(code, "нигде не найден", "неизвестно (новый товар)");
        return new ReceivingLineVm
        {
            Barcode = code,
            ProductName = "",
            Source = ReceivingSource.Unknown,
            Quantity = quantity,
        };
    }

    /// <summary>2026-11-11: штрихкод в журнале — без середины («46…11»), чтобы журнал не хранил полные коды.</summary>
    public static string MaskCode(string? code)
    {
        var c = (code ?? "").Trim();
        return c.Length <= 4 ? new string('*', c.Length) : c[..2] + new string('*', c.Length - 4) + c[^2..];
    }

    /// <summary>2026-11-11 (владелец: «криво работает определение штрихкодов»): запись в журнал о каждом скане приёмки — код (маска), путь решения, результат. Без персональных данных.</summary>
    public static void LogScan(string code, string path, string result) =>
        PosLogger.Log($"Приёмка: скан {MaskCode(code)} → {path} → {result}.", "STOCK");

    /// <summary>2026-11-11: у товара из ответа сервера именно этот штрихкод — основной («barcode») или среди дополнительных («alternate_barcodes»: строки или объекты с «barcode»).
    /// <paramref name="requireField"/> = false — если штрихкода в ответе нет вовсе, ответ принимается (общая база отвечает на точный запрос по коду).</summary>
    public static bool ServerAnswerHasCode(JsonElement product, IReadOnlyCollection<string> forms, bool requireField)
    {
        if (product.ValueKind != JsonValueKind.Object)
            return false;
        var any = false;
        bool Match(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;
            any = true;
            return forms.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase);
        }
        if (product.TryGetProperty("barcode", out var main) && main.ValueKind == JsonValueKind.String && Match(main.GetString()))
            return true;
        if (product.TryGetProperty("alternate_barcodes", out var alts) && alts.ValueKind == JsonValueKind.Array)
            foreach (var a in alts.EnumerateArray())
            {
                var value = a.ValueKind == JsonValueKind.String ? a.GetString()
                    : a.ValueKind == JsonValueKind.Object && a.TryGetProperty("barcode", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() : null;
                if (Match(value))
                    return true;
            }
        return !requireField && !any;
    }

    /// <summary>2026-11-11 (разбор «Кыргызстанские штрихкоды», п. 4): ответ сервера по штрихкоду — только если в нём именно этот код (основной или доп., формы — ProductCodeLookup.Candidates),
    /// иначе null. Для карточки товара, массовой загрузки, фоновых новых товаров и проверки «товар уже есть» — чтобы чужой товар не подставлялся и не считался найденным.</summary>
    public static JsonElement? OnlyIfHasCode(JsonElement? answer, string? code, bool requireField)
    {
        if (answer is not { } a)
            return null;
        if (ServerAnswerHasCode(a, ProductCodeLookup.Candidates(code), requireField))
            return a;
        PosLogger.Log($"Штрихкод {MaskCode(code)}: ответ сервера отброшен — у товара {Str(a, "id") ?? "?"} другой штрихкод.", "CATALOG");
        return null;
    }

    public static ReceivingLineVm FromTile(NurMarketKassa.Models.Pos.CatalogProductTileVm tile, double quantity)
    {
        var price = LocalCartService.ParsePrice(tile.PriceLine ?? "");
        var unit = string.IsNullOrWhiteSpace(tile.Unit) ? "шт" : tile.Unit!;
        return new ReceivingLineVm
        {
            ProductId = tile.Id,
            Barcode = tile.Barcode ?? "",
            ProductName = tile.Title,
            Unit = unit,
            OriginalName = tile.Title,
            OriginalUnit = unit,
            Source = ReceivingSource.Warehouse,
            StockBefore = tile.Quantity,
            Quantity = quantity,
            PurchasePrice = tile.PurchasePrice,
            SalePrice = price,
            OriginalPurchasePrice = tile.PurchasePrice,
            OriginalSalePrice = price,
            OriginalMarkupPercent = tile.MarkupPercent,
        };
    }

    // ------------------------------------------------------------------ проведение
}
