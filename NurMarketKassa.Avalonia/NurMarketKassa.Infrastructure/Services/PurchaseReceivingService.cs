using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using NurMarketKassa.Models;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>Приёмка товара на склад — по образцу «Массового сканирования» сайта (2026-09-24).
///
/// Раньше приёмка кассы проводилась актом инвентаризации: остаток прибавлялся, но ни цены
/// закупки, ни поставщика, ни следа в истории товара не оставалось. Теперь:
///  • штрихкод ищется по своему складу, затем по общей базе CRM (товар узнан, но у магазина
///    его ещё нет), и только потом считается неизвестным — те же три колонки, что на сайте;
///  • у каждой строки обязательны цена закупки и цена продажи;
///  • с поставщиком приход проводится документом «Закупки» сайта (сервер сам прибавляет
///    остаток и помнит цену закупки), без поставщика — как у сайта: остаток и цены пишутся
///    прямо в товар;
///  • каждая принятая строка ложится в историю закупок товара — её видно в карточке.</summary>
public sealed partial class PurchaseReceivingService
{
    public static PurchaseReceivingService Instance { get; } = new();

    /// <param name="Inn">2026-10-19: ИНН поставщика из NurCRM, если сервер его отдаёт (поле inn), — сверка с распознанной накладной.</param>
    /// <param name="Phone">2026-10-20: телефон поставщика (поле phone) — поиск поставщика в карточке товара по номеру.</param>
    public sealed record Supplier(string Id, string Name, string? Inn = null, string? Phone = null);

    public sealed record HistoryEntry(
        DateTime At,
        double Quantity,
        string? Unit,
        double PurchasePrice,
        double? SalePrice,
        string? SupplierName,
        string? Employee,
        string Source,
        string? ReceiptId);

    /// <param name="ReceiptId">2026-10-20, этап П3: id прихода от поставщика из ответа сервера (для записи долга «в долг»); без поставщика — null.</param>
    /// <param name="ReceiptTotal">2026-10-20, этап П3: сумма прихода по ответу сервера (total_amount), если сервер её вернул.</param>
    /// <param name="ReceiptAt">2026-10-20, этап П3: время прихода по ответу сервера (created_at, местное), если вернул.</param>
    /// <param name="ReceiptKey">2026-10-20, этап П3: ключ идемпотентности прихода — метка долга, если сервер не вернул id.</param>
    /// <param name="ReceiptNumber">2026-11-06 (живой тест, Б-3): серверный номер прихода (number_display из ответа POST) — единственный номер для показа, печати и PDF; null — сервер его не вернул (тогда номер кассы только предварительный).</param>
    public sealed record PostResult(IReadOnlyList<ReceivingLineVm> PostedLines, double TotalAmount, int Created, IReadOnlyList<string> Errors,
        string? ReceiptId = null, double? ReceiptTotal = null, DateTime? ReceiptAt = null, string? ReceiptKey = null, string? ReceiptNumber = null);

    private bool _tableReady;

    /// <summary>2026-10-15, ревью: ключ идемпотентности документа прихода от поставщика. Живёт до ответа сервера: таймаут —
    /// строки остаются в списке, кассир жмёт «Провести» ещё раз, и тот же приход (тот же поставщик, товары, количества,
    /// цены) уходит с тем же ключом, а не вторым документом с двойным остатком и двойным долгом поставщику.
    /// Новый ключ — после успеха, отказа сервера по существу (4xx) или если состав прихода изменился.
    /// 2026-10-16, ревью: общий PendingIdempotencyKey вместо скопированной логики (то же правило 4xx, кроме 408/429).</summary>
    private readonly PendingIdempotencyKey _pendingReceiptKey = new();

    /// <summary>2026-10-15, ревью: приёмка без поставщика — какой остаток касса записала в товар последним PATCH.
    /// Если ответ потерялся (таймаут), строка осталась в списке, и повторное «Провести» прибавляло количество ещё раз
    /// (остаток читается свежий, уже с прибавкой). Теперь при повторе: остаток на сервере равен записанному — PATCH дошёл,
    /// количество второй раз не прибавляется.
    /// 2026-10-16, ревью: сравнение только с записанным остатком ломалось от любой продажи в это время (остаток уже не
    /// равен ни прежнему, ни записанному) — количество прибавлялось второй раз. Теперь помним и остаток ДО прибавки:
    /// свежий = прежний — PATCH не дошёл, прибавляем; = записанный — дошёл, не прибавляем; иначе исход не понять —
    /// количество НЕ прибавляем, строка остаётся в списке с предупреждением проверить остаток вручную.</summary>
    private sealed record PendingStockPatch(double PreStock, double Target);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ReceivingLineVm, PendingStockPatch> _pendingStockPatches = new();

    /// <summary>2026-10-19, ревью: цена продажи, с которой касса создала новый товар строки. Она уже в карточке — отдельный PATCH
    /// цены после прихода нужен, только если её поправили позже (повтор после обрыва).</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ReceivingLineVm, StrongBox<double>> _createdSalePrice = new();

    /// <summary>2026-10-22 (закупки как в вебе): цена продажи товара строки на сервере до первой попытки прихода — какой ей остаться.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ReceivingLineVm, StrongBox<double>> _priceBefore = new();

    private static ICatalogApiService Api => PosApp.CatalogApi;

    // ------------------------------------------------------------------ 2026-10-25 (ТЗ «оприходование в фоне», Q1): состояние повторов

    /// <summary>Понятный текст вместо английского «The request was canceled due to the configured HttpClient.Timeout…» (TaskCanceledException).</summary>
    public static string NoAnswerText => Tr.T(
        "сервер не ответил вовремя или нет связи — операция будет повторена",
        "сервер өз убагында жооп берген жок же байланыш жок — операция кайталанат",
        "the server did not answer in time or there is no connection — the operation will be retried",
        "sunucu zamanında yanıt vermedi veya bağlantı yok — işlem tekrarlanacak",
        "server o'z vaqtida javob bermadi yoki aloqa yo'q — amal qayta bajariladi");

    private static string VariantsCheckText(string productName) => Tr.T(
        $"{productName}: товар принят, но остатки размеров могли не обновиться — проверьте в «Размеры и цвета».",
        $"{productName}: товар кабыл алынды, бирок өлчөмдөрдүн калдыгы жаңырбай калган болушу мүмкүн — «Өлчөмдөр жана түстөр» бөлүмүн текшериңиз.",
        $"{productName}: received, but the size stock may not have been updated — check “Sizes and colors”.",
        $"{productName}: kabul edildi ancak beden stokları güncellenmemiş olabilir — «Bedenler ve renkler»i kontrol edin.",
        $"{productName}: qabul qilindi, lekin o'lchamlar qoldig'i yangilanmagan bo'lishi mumkin — «O'lchamlar va ranglar»ni tekshiring.");

    private bool PatchTryGet(ReceivingPostState? st, ReceivingLineVm l, out PendingStockPatch patch)
    {
        if (st is null)
            return _pendingStockPatches.TryGetValue(l, out patch!);
        var ok = st.TryGetPatch(l, out var p);
        patch = new PendingStockPatch(p.PreStock, p.Target);
        return ok;
    }

    private void PatchSet(ReceivingPostState? st, ReceivingLineVm l, double preStock, double target)
    {
        if (st is null)
            _pendingStockPatches.AddOrUpdate(l, new PendingStockPatch(preStock, target));
        else
            st.SetPatch(l, preStock, target);
    }

    private void PatchRemove(ReceivingPostState? st, ReceivingLineVm l)
    {
        if (st is null)
            _pendingStockPatches.Remove(l);
        else
            st.RemovePatch(l);
    }

    private bool CreatedPriceTryGet(ReceivingPostState? st, ReceivingLineVm l, out double price)
    {
        if (st is not null)
            return st.TryGetCreatedPrice(l, out price);
        var ok = _createdSalePrice.TryGetValue(l, out var box);
        price = box?.Value ?? 0;
        return ok;
    }

    private void CreatedPriceSet(ReceivingPostState? st, ReceivingLineVm l, double price)
    {
        if (st is null)
            _createdSalePrice.AddOrUpdate(l, new StrongBox<double>(price));
        else
            st.SetCreatedPrice(l, price);
    }

    private bool PriceBeforeTryGet(ReceivingPostState? st, ReceivingLineVm l, out double price)
    {
        if (st is not null)
            return st.TryGetPriceBefore(l, out price);
        var ok = _priceBefore.TryGetValue(l, out var box);
        price = box?.Value ?? 0;
        return ok;
    }

    private void PriceBeforeSet(ReceivingPostState? st, ReceivingLineVm l, double price)
    {
        if (st is null)
            _priceBefore.AddOrUpdate(l, new StrongBox<double>(price));
        else
            st.SetPriceBefore(l, price);
    }

    private static bool IsLineOutcome(ReceivingPostState st, ReceivingLineVm l, string outcome)
    {
        lock (st.Gate)
            return st.LineOutcome.TryGetValue(st.KeyOf(l), out var o) && o == outcome;
    }

    /// <summary>Отказ по строке в приходе из очереди: сеть/таймаут/5xx/429 — «исход неизвестен» (повторим), 4xx — «отказ» (не повторяем сами).</summary>
    private static void NoteLineFailure(ReceivingPostState? st, ReceivingLineVm line, Exception ex)
    {
        line.RefusalCode = ProductRefusals.CodeOf(ex); // 2026-12-05: окно спросит «сохранить всё равно?»
        if (st is null)
            return;
        st.NoteFailure(ex);
        st.SetOutcome(line, IsQueueRetryable(ex) ? "unknown" : "rejected");
        if (ex is OperationCanceledException)
            st.Interrupted = true;
    }

    /// <summary>2026-10-19: итог проведения для кассира — тот же текст у «Приёмки» склада и закупки по скану накладной.</summary>
    public static string SummaryText(PostResult result)
    {
        var summary = Tr.T($"Принято позиций: {result.PostedLines.Count} на {result.TotalAmount:0.##} сом.",
            $"Кабыл алынды: {result.PostedLines.Count} позиция, {result.TotalAmount:0.##} сом.",
            $"Received {result.PostedLines.Count} items worth {result.TotalAmount:0.##} som.",
            $"Kabul edildi: {result.PostedLines.Count} kalem, {result.TotalAmount:0.##} som.",
            $"Qabul qilingan pozitsiyalar: {result.PostedLines.Count}, jami {result.TotalAmount:0.##} so'm.");
        if (result.Created > 0)
            summary += " " + Tr.T($"Новых товаров создано: {result.Created}.", $"Жаңы товар түзүлдү: {result.Created}.",
                $"New products created: {result.Created}.", $"Oluşturulan yeni ürün: {result.Created}.",
                $"Yaratilgan yangi mahsulotlar: {result.Created}.");
        return summary;
    }

    // ------------------------------------------------------------------ скан

    private static string? Str(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out var v))
            return null;
        return v.ValueKind switch
        {
            JsonValueKind.String => string.IsNullOrWhiteSpace(v.GetString()) ? null : v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        };
    }

    /// <summary>2026-10-03: другой товар каталога с тем же штрихкодом (дубль) — его название; null — дубля нет.</summary>
    private static string? DuplicateOf(ReceivingLineVm line)
    {
        if (string.IsNullOrWhiteSpace(line.Barcode))
            return null;
        try
        {
            return CatalogCacheService.Products
                .Where(p => !string.Equals(p.Id, line.ProductId, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(p.Barcode?.Trim(), line.Barcode.Trim(), StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Title).FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static double Num(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var v)
        && JsonNumericReader.TryToDouble(v, out var d)
            ? d
            : 0;
}
