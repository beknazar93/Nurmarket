using System.Globalization;
using System.Text.Json;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.Services;

/// <summary>2026-12-05 (строгий режим сервера): сведения из отказа 409 receipt_duplicate — какой приход с таким же номером накладной поставщика уже есть.
/// Сохраняются на диск вместе с задачей фонового прихода: кассир решает позже, а сверка после повтора не принимает старый приход за новый.</summary>
public sealed class ReceiptDuplicateInfo
{
    public string ReceiptId { get; set; } = "";
    public string Number { get; set; } = "";
    public string DocumentNumber { get; set; } = "";
    public string DocumentDate { get; set; } = "";
}

/// <summary>2026-12-05: сервер не даёт молча провести вторую накладную с тем же номером того же поставщика. Это отказ по существу (ничего не проведено);
/// «провести ещё раз» — только по явному «да» кассира: allow_duplicate=true и НОВЫЙ ключ повтора.</summary>
public static class ReceiptDuplicate
{
    public const string Code = "receipt_duplicate";
    public const string AllowField = "allow_duplicate";

    public static bool Is(Exception? ex) =>
        ex is ApiException { StatusCode: 409, Payload: { ValueKind: JsonValueKind.Object } p }
        && p.TryGetProperty("code", out var c) && c.ToString().Contains(Code, StringComparison.Ordinal);

    public static ReceiptDuplicateInfo Parse(Exception ex)
    {
        var p = ex is ApiException { Payload: { } payload } ? payload : default;
        return new ReceiptDuplicateInfo
        {
            ReceiptId = SupplierApiService.Str(p, "receipt_id"),
            Number = SupplierApiService.Str(p, "number"),
            DocumentNumber = SupplierApiService.Str(p, "document_number"),
            DocumentDate = SupplierApiService.Str(p, "document_date"),
        };
    }

    /// <summary>«Такая накладная уже есть: № 45 от 29.10.2026 (приход 12).»</summary>
    public static string Describe(ReceiptDuplicateInfo? info)
    {
        var what = "";
        if (info is { DocumentNumber.Length: > 0 })
            what = "№ " + info.DocumentNumber;
        if (info is { DocumentDate.Length: > 0 })
        {
            var date = DateTime.TryParse(info.DocumentDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : info.DocumentDate;
            what += (what.Length > 0 ? " · " : "") + date;
        }
        var receipt = info is { Number.Length: > 0 }
            ? Tr.T($" (приход {info.Number})", $" (кирүү {info.Number})", $" (delivery {info.Number})", $" (mal kabul {info.Number})", $" (kirim {info.Number})")
            : "";
        var tail = what.Length > 0 ? ": " + what : "";
        return Tr.T("Такая накладная уже есть", "Мындай накладной мурунтан бар", "This invoice already exists", "Bu fatura zaten var", "Bunday yuk xati allaqachon bor") + tail + receipt + ".";
    }

    /// <summary>Вопрос кассиру перед повторной проводкой.</summary>
    public static string Question(ReceiptDuplicateInfo? info) => Describe(info) + " " + Tr.T(
        "Провести ещё раз? Если это тот же самый приход, остаток и долг или расход задвоятся.",
        "Кайра өткөрөбүзбү? Бул эле ошол кирүү болсо, калдык жана карыз же чыгым эки эселенет.",
        "Post it again? If this is the same delivery, the stock and the debt or expense will be doubled.",
        "Yine de işlensin mi? Bu aynı mal kabulüyse stok ve borç veya gider iki katına çıkar.",
        "Yana o'tkazilsinmi? Agar bu o'sha kirimning o'zi bo'lsa, qoldiq va qarz yoki xarajat ikki barobar bo'ladi.");
}
