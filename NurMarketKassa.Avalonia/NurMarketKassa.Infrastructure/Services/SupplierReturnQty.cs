using System.Globalization;
using System.Text.Json;

namespace NurMarketKassa.Services;

// 2026-12-24 (баг от Умара, аудит владельца №12): «Закупки» → возврат поставщику — весовое количество (1,250, 0,400) не вводилось.
// Сервер с 24.12 принимает дробь до 3 знаков, если товар весовой (is_weight=true в карточке) ИЛИ его единица — кг, г, л, мл, м, м², м³, пог.м;
// для остальных (шт, уп, т…) дробь даёт 400. В строке прихода есть только unit — признак «весовой» берётся из карточки товара (каталог кассы).
// Количество — decimal; запятая принимается, в запрос уходит точка: дробные единицы — ровно 3 знака («1.250»), штучные — целое («2»).
public static class SupplierReturnQty
{
    /// <summary>Наибольшее число знаков после запятой, которое принимает сервер.</summary>
    public const int MaxDecimals = 3;

    // Единицы, у которых сервер разрешает дробь (как в ответе Умара 24.12), с привычными написаниями.
    private static readonly HashSet<string> FractionUnits = new(StringComparer.OrdinalIgnoreCase)
    {
        "кг", "kg", "г", "гр", "g", "л", "l", "мл", "ml", "м", "m", "м²", "м2", "кв.м", "m²", "m2", "м³", "м3", "куб.м", "m³", "m3",
        "пог.м", "пог. м", "пог м", "п.м", "пм", "пог.метр",
    };

    /// <summary>Разрешена ли дробь: весовой товар по карточке или единица из списка сервера.</summary>
    public static bool AllowsFraction(string? unit, bool cardIsWeight) =>
        cardIsWeight || IsFractionUnit(unit);

    /// <summary>Единица из списка сервера (кг, г, л, мл, м, м², м³, пог.м). Точка на конце («кг.») не мешает.</summary>
    public static bool IsFractionUnit(string? unit)
    {
        var u = (unit ?? "").Trim().TrimEnd('.').Trim();
        if (u.Length == 0)
            return false;
        return FractionUnits.Contains(u) || (UnitCatalog.Normalize(u) is { } storage && FractionUnits.Contains(storage) && storage != "т");
    }

    /// <summary>Весовой ли товар по карточке из каталога кассы (признак «весовой» или единица кг). Карточки нет — false.</summary>
    public static bool CardIsWeight(string? productId)
    {
        var id = (productId ?? "").Trim();
        if (id.Length == 0)
            return false;
        var card = ProductActions.Find(id);
        return card is not null && string.Equals(card.Id, id, StringComparison.OrdinalIgnoreCase) && (card.MustWeigh || card.IsWeighted);
    }

    /// <summary>2026-12-24 (независимый аудит владельца №14, п. 9): признак «весовой» с сервера — поле строки прихода или карточки (is_weight, product_is_weight,
    /// product.is_weight); сервер его не прислал — null (тогда запасной путь — каталог ПК, <see cref="CardIsWeight(string?)"/>).</summary>
    public static bool? ServerIsWeight(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var name in new[] { "is_weight", "product_is_weight" })
            if (row.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return v.ValueKind == JsonValueKind.True;
        return row.TryGetProperty("product", out var product) && product.ValueKind == JsonValueKind.Object ? ServerIsWeight(product) : null;
    }

    /// <summary>2026-12-24 (независимый аудит владельца №14, п. 9): весовой ли товар — сначала признак сервера, каталог ПК — только запасной (карточки на ПК может не быть или она устарела).</summary>
    public static bool CardIsWeight(string? productId, bool? serverIsWeight) =>
        serverIsWeight ?? CardIsWeight(productId);

    /// <summary>Число из поля ввода: запятая или точка, пробелы (и неразрывные) игнорируются. Пусто/мусор — null.</summary>
    public static decimal? Parse(string? text)
    {
        var t = (text ?? "").Replace(" ", "").Replace("\u00A0", "").Replace("\u202F", "").Replace(',', '.').Trim();
        return t.Length > 0 && decimal.TryParse(t, NumberStyles.Number & ~NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    /// <summary>Знаков после запятой у числа (1,250 → 2, 1,2505 → 4).</summary>
    public static int Decimals(decimal value)
    {
        value = Math.Abs(value);
        var n = 0;
        while (value != decimal.Truncate(value) && n < 28)
        {
            value *= 10;
            n++;
        }
        return n;
    }

    /// <summary>Строка количества для запроса: дробное — точка и ровно 3 знака («1.250», «0.400»), целое — без знаков («2», и у кг тоже: сервер принимает, как раньше).
    /// fraction — единица допускает дробь (оставлен для ясности вызова; целое пишется одинаково).</summary>
    public static string Format(decimal qty, bool fraction) =>
        qty != decimal.Truncate(qty)
            ? Math.Round(qty, MaxDecimals, MidpointRounding.AwayFromZero).ToString("0.000", CultureInfo.InvariantCulture)
            : qty.ToString("0", CultureInfo.InvariantCulture);

    /// <summary>Что не так с количеством строки (5 языков); null — можно отправлять. max — «можно вернуть» строки прихода (без округления).</summary>
    public static string? Problem(decimal qty, decimal? max, bool fraction, bool piece, string unit)
    {
        if (qty <= 0)
            return Tr.T("укажите количество больше 0", "0дөн көп санды жазыңыз", "enter a quantity above 0", "0'dan büyük adet girin", "0 dan katta miqdor kiriting");
        if (!fraction && qty != decimal.Truncate(qty))
            return piece
                ? Tr.T("для штучного товара — целое число", "даана товар үчүн — бүтүн сан", "a whole number for piece goods", "adetli ürün için tam sayı", "donali mahsulot uchun — butun son")
                : Tr.T($"для единицы «{unit}» — целое число", $"«{unit}» бирдиги үчүн — бүтүн сан", $"a whole number for the unit “{unit}”", $"«{unit}» birimi için tam sayı", $"«{unit}» birligi uchun — butun son");
        if (Decimals(qty) > MaxDecimals)
            return Tr.T("не больше 3 знаков после запятой", "үтүрдөн кийин 3 белгиден ашпасын", "no more than 3 decimal places", "virgülden sonra en fazla 3 basamak", "verguldan keyin 3 ta raqamdan oshmasin");
        if (max is { } m && qty > m + 0.0005m)
        {
            var shown = MaxText(m, unit); // 2026-12-24 (аудит владельца №13, п. 6): по языку интерфейса и с единицей — было ru-RU без единицы («more than 1,25»)
            return Tr.T($"нельзя вернуть больше {shown}", $"{shown} ашык кайтарууга болбойт", $"cannot return more than {shown}", $"{shown} fazlası iade edilemez", $"{shown} dan ko'p qaytarib bo'lmaydi");
        }
        return null;
    }

    /// <summary>2026-12-24 (аудит владельца №13, п. 6): количество для текстов ошибок — по правилу языка интерфейса (<see cref="MoneyText.Qty(decimal)"/>) и с единицей
    /// на этом языке («1,25 кг», «3 pcs»); пустая единица — «шт.» по справочнику.</summary>
    public static string MaxText(decimal qty, string? unit) => MoneyText.Qty(qty) + "\u00A0" + UnitCatalog.Display(unit);
}
