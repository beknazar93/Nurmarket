using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace NurMarketKassa.Services.Api;

// 2026-12-07: сервер принимает «Быструю приёмку» (POST suppliers/{id}/receipt/ kind:"quick", без строк товара). Одним запросом он записывает и документ, и деньги:
// payment_type cash — расход (из смены, если передана shift, иначе из cashbox); debt — долг поставщику (create_deal); prepayment — расход paid_amount и долг на остаток.
// Поэтому касса в этом случае сама ни расход, ни изъятие, ни долг не пишет. Ключ повтора один на документ — повтор после обрыва второго прихода и расхода не создаёт.

/// <summary>Что отправить. PaymentType: cash | debt | prepayment. CashboxId / ShiftId — только когда деньги уходят сейчас (cash / prepayment).</summary>
public sealed record QuickReceiptServerRequest(
    string SupplierId, string DocId, string Number, double Total, string PaymentType, double PaidAmount, DateTime? FirstDueDate, DateTime DocumentDate,
    string SupplierDocNumber, string Comment, string? CashboxId, string? ShiftId, bool FromDrawer);

/// <summary>Что записал сервер. CashflowId / DealId пусты — сервер их не прислал.</summary>
public sealed record QuickReceiptServerAnswer(string ReceiptId, string CashflowId, string DealId);

public static class QuickReceiptApi
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(40);

    /// <summary>Короткая метка документа в комментарии прихода — по ней после обрыва находим уже принятый сервером приход.</summary>
    public static string Tag(string docId)
    {
        var id = (docId ?? "").Replace("-", "").Trim();
        return "quick:" + (id.Length > 12 ? id[..12] : id);
    }

    public static Dictionary<string, object?> Body(QuickReceiptServerRequest r)
    {
        static string Money(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
        var comment = string.Join(" · ", new[] { (r.Comment ?? "").Trim(), r.Number, Tag(r.DocId) }.Where(x => x.Length > 0));
        var body = new Dictionary<string, object?>
        {
            ["kind"] = "quick",
            ["items"] = Array.Empty<object>(),
            ["total_amount"] = Money(r.Total),
            ["payment_type"] = r.PaymentType,
            ["create_deal"] = true,
            ["comment"] = comment.Length > 2000 ? comment[..2000] : comment,
            ["document_date"] = r.DocumentDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["idempotency_key"] = Key(r.DocId),
        };
        if (!string.IsNullOrWhiteSpace(r.SupplierDocNumber))
            body["document_number"] = r.SupplierDocNumber.Trim();
        if (r.PaymentType == "prepayment")
            body["paid_amount"] = Money(r.PaidAmount);
        if (r.PaymentType != "cash" && r.FirstDueDate is { } due)
            body["first_due_date"] = due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        // Деньги уходят сейчас — всегда говорим откуда: смена (ящик) или выбранная касса.
        if (r.PaymentType != "debt")
        {
            if (r.FromDrawer && !string.IsNullOrWhiteSpace(r.ShiftId))
            {
                body["shift"] = r.ShiftId.Trim();
                body["cashbox_role"] = "pos_main";
            }
            if (!string.IsNullOrWhiteSpace(r.CashboxId))
                body["cashbox"] = r.CashboxId.Trim();
        }
        return body;
    }

    private static string Key(string docId) => "quick-" + docId.Trim();

    /// <summary>null — сервер не умеет быстрый приход (404/405 или отказ из-за пустого списка товаров): вызывающий проводит по-старому. Остальные отказы — исключением.</summary>
    public static async Task<QuickReceiptServerAnswer?> PostAsync(NurMarketApiClient api, QuickReceiptServerRequest r, CancellationToken ct = default)
    {
        var headers = new Dictionary<string, string> { ["Idempotency-Key"] = Key(r.DocId) };
        SupplierApiService.InvalidateSummaries();
        try
        {
            var (data, _) = await api.RequestWithHeadersAsync(HttpMethod.Post, $"api/main/suppliers/{Uri.EscapeDataString(r.SupplierId.Trim())}/receipt/", Body(r), headers, ct, Timeout)
                .ConfigureAwait(false);
            var id = SupplierApiService.Str(data, "receipt_id") is { Length: > 0 } rid ? rid : SupplierApiService.Str(data, "id");
            if (id.Length == 0)
                throw new InvalidOperationException("сервер ответил без номера прихода");
            return new QuickReceiptServerAnswer(id, SupplierApiService.Str(data, "cashflow_id"), SupplierApiService.Str(data, "deal_id"));
        }
        catch (ApiException ex) when (IsUnsupported(ex))
        {
            PosLogger.Log($"Быстрая приёмка: сервер не принимает приход одной суммой ({ex.StatusCode}) — проводим по-старому, документ остаётся на этом компьютере.", "WARNING");
            return null;
        }
        finally
        {
            SupplierApiService.InvalidateSummaries();
        }
    }

    /// <summary>Сервер без быстрого прихода: адреса нет или пустой список товаров отвергнут (свои коды отказа быстрого прихода сюда не входят).</summary>
    public static bool IsUnsupported(ApiException ex)
    {
        if (ex.StatusCode is 404 or 405)
            return true;
        if (ex.StatusCode != 400 || ex.Payload is not { } p)
            return false;
        return ServerErrorCodes.Code(p) is not ("total_amount_invalid" or "quick_items_not_allowed" or "payment_type_invalid" or "paid_amount_exceeds_total")
               && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("items", out _);
    }

    /// <summary>Уже принятый сервером приход этого документа (по метке в комментарии); null — не найден.</summary>
    public static async Task<QuickReceiptServerAnswer?> FindAsync(NurMarketApiClient api, string supplierId, string docId, CancellationToken ct = default)
    {
        var (receipts, _) = await new SupplierApiService(api).GetReceiptsAsync(supplierId, 100, ct).ConfigureAwait(false);
        var tag = Tag(docId);
        var found = receipts.FirstOrDefault(x => x.Comment.Contains(tag, StringComparison.OrdinalIgnoreCase));
        return found is null ? null : new QuickReceiptServerAnswer(found.Id, "", "");
    }

    /// <summary>Понятный текст отказа сервера по быстрому приходу; null — не из этого списка.</summary>
    public static string? RefusalText(string? code) => code switch
    {
        "total_amount_invalid" => Tr.T("Сервер не принял сумму прихода — проверьте её.", "Сервер кирүүнүн суммасын кабыл алган жок — текшериңиз.",
            "The server did not accept the delivery amount — check it.", "Sunucu giriş tutarını kabul etmedi — kontrol edin.", "Server kirim summasini qabul qilmadi — tekshiring."),
        "paid_amount_exceeds_total" => Tr.T("Оплачено сразу больше суммы прихода.", "Дароо төлөнгөн сумма кирүүнүн суммасынан чоң.",
            "The amount paid now is greater than the delivery total.", "Hemen ödenen, giriş tutarından büyük.", "Darhol to'langan summa kirim summasidan katta."),
        "payment_type_invalid" => Tr.T("Сервер не принял способ оплаты.", "Сервер төлөм ыкмасын кабыл алган жок.", "The server did not accept the payment method.",
            "Sunucu ödeme yöntemini kabul etmedi.", "Server to'lov usulini qabul qilmadi."),
        "quick_receipt_not_editable" => NotEditableText(),
        _ => null,
    };

    public static string NotEditableText() => Tr.T("Это приход одной суммой — править и удалять его нельзя. Ошибку исправьте обратным расходом или правкой долга поставщику.",
        "Бул бир сумма менен кирүү — аны оңдоого жана өчүрүүгө болбойт. Катаны кайтарым чыгым же жеткирүүчүнүн карызын оңдоо менен түзөтүңүз.",
        "This is a one-amount delivery — it cannot be edited or deleted. Fix a mistake with a reverse expense or by correcting the supplier debt.",
        "Bu tek tutarlık bir giriş — düzenlenemez ve silinemez. Hatayı ters giderle veya tedarikçi borcunu düzelterek giderin.",
        "Bu bitta summadagi kirim — uni tahrirlab yoki o'chirib bo'lmaydi. Xatoni teskari xarajat yoki yetkazib beruvchi qarzini to'g'rilash bilan tuzating.");
}
