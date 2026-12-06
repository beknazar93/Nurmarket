using System.Text.Json;
using System.Text.RegularExpressions;

namespace NurMarketKassa.Services;

/// <summary>2026-12-05 (строгий режим сервера): отказ записи товара, который снимается только подтверждением пользователя и повтором с флагом. Текст — свой, без чисел
/// из ответа сервера: в них бывает цена закупки, а видеть её может не каждый. Payload ответа сохраняется — прежние проверки по ApiException работают.</summary>
public sealed class ProductRefusalException : ApiException
{
    public string Code { get; }

    public ProductRefusalException(string code, int? statusCode, JsonElement? payload)
        : base(ProductRefusals.Text(code), statusCode, payload) => Code = code;
}

public static class ProductRefusals
{
    public const string BarcodeChecksum = "barcode_checksum";
    public const string PriceZero = "price_zero";
    public const string PriceBelowCost = "price_below_cost";

    private static readonly Regex CodeRx = new("(?<![a-z_])(barcode_checksum|price_zero|price_below_cost)(?![a-z_])", RegexOptions.Compiled);

    /// <summary>Имя поля тела запроса, которым пользователь разрешает такую запись.</summary>
    public static string FlagOf(string code) => code switch
    {
        BarcodeChecksum => "allow_invalid_barcode",
        PriceZero => "allow_zero_price",
        _ => "allow_below_cost",
    };

    /// <summary>Код отказа из ответа сервера на запись товара; null — это другой отказ.</summary>
    public static string? CodeOf(Exception? ex)
    {
        if (ex is ProductRefusalException known)
            return known.Code;
        if (ex is not ApiException { StatusCode: 400 or 422, Payload: { } payload })
            return null;
        if (payload.ValueKind == JsonValueKind.Object)
        {
            if (payload.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String && CodeRx.Match(c.GetString() ?? "") is { Success: true } direct)
                return direct.Value;
            // «warnings» — не причина отказа: код оттуда не берём.
            foreach (var p in payload.EnumerateObject().Where(p => p.Name != "warnings"))
                if (CodeRx.Match(p.Name + " " + p.Value.GetRawText()) is { Success: true } inside)
                    return inside.Value;
            return null;
        }
        return CodeRx.Match(payload.GetRawText()) is { Success: true } any ? any.Value : null;
    }

    /// <summary>Отказ с кодом — в понятный (без чисел сервера); остальные ошибки возвращаются как есть.</summary>
    public static ApiException Translate(ApiException ex) => CodeOf(ex) is { } code ? new ProductRefusalException(code, ex.StatusCode, ex.Payload) : ex;

    public static string Text(string code) => code switch
    {
        BarcodeChecksum => Tr.T("Штрихкод не проходит проверку контрольной цифры — проверьте, правильно ли он введён.", "Штрихкод текшерүү цифрасынан өтпөй жатат — туура киргизилгенин текшериңиз.",
            "The barcode fails the check digit test — check that it was entered correctly.", "Barkod kontrol basamağı testinden geçmiyor — doğru girildiğini kontrol edin.",
            "Shtrix-kod nazorat raqami tekshiruvidan o'tmadi — to'g'ri kiritilganini tekshiring."),
        PriceZero => Tr.T("Цена продажи 0 — без подтверждения такой товар не сохраняется.", "Сатуу баасы 0 — ырастоосуз мындай товар сакталбайт.",
            "The sale price is 0 — such a product is not saved without confirmation.", "Satış fiyatı 0 — onay olmadan böyle bir ürün kaydedilmez.",
            "Sotuv narxi 0 — tasdiqsiz bunday mahsulot saqlanmaydi."),
        _ => Tr.T("Цена продажи ниже закупочной — без подтверждения такая цена не сохраняется.", "Сатуу баасы сатып алуу баасынан төмөн — ырастоосуз мындай баа сакталбайт.",
            "The sale price is below cost — such a price is not saved without confirmation.", "Satış fiyatı alış fiyatının altında — onay olmadan böyle bir fiyat kaydedilmez.",
            "Sotuv narxi xarid narxidan past — tasdiqsiz bunday narx saqlanmaydi."),
    };

    /// <summary>Разрешения строки приёмки — в тело запроса товара.</summary>
    public static void ApplyAllows(this NurMarketKassa.Models.ReceivingLineVm line, IDictionary<string, object?> body) =>
        Apply(body, line.AllowInvalidBarcode, line.AllowZeroPrice, line.AllowBelowCost);

    public static void Allow(this NurMarketKassa.Models.ReceivingLineVm line, string code)
    {
        line.AllowInvalidBarcode |= code == BarcodeChecksum;
        line.AllowZeroPrice |= code == PriceZero;
        line.AllowBelowCost |= code == PriceBelowCost;
    }

    public static string Question(string code) => Text(code) + " " + Tr.T("Сохранить всё равно?", "Баары бир сактайбызбы?", "Save anyway?", "Yine de kaydedilsin mi?", "Baribir saqlansinmi?");

    /// <summary>Добавить к телу PATCH флаги, которые пользователь уже разрешил.</summary>
    public static void Apply(IDictionary<string, object?> body, bool invalidBarcode, bool zeroPrice, bool belowCost)
    {
        if (invalidBarcode)
            body[FlagOf(BarcodeChecksum)] = true;
        if (zeroPrice)
            body[FlagOf(PriceZero)] = true;
        if (belowCost)
            body[FlagOf(PriceBelowCost)] = true;
    }
}
