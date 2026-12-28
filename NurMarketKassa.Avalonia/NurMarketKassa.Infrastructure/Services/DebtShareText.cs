using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NurMarketKassa.Services;

/// <summary>2026-12-28, владелец: «Добавь возможность поделиться долгом клиента с должником… выбрать 1 чек долга или несколько или общую».
/// Чистая логика: текст сообщения о долге на языке клиента (ru / ky / en / tr / uz) по выбранным чекам или общей суммой. Суммы — только те,
/// что дал сервер; здесь они не пересчитываются по позициям.</summary>
public static class DebtShareText
{
    /// <summary>Предел длины закодированного текста в ссылке wa.me / t.me: длиннее браузер или мессенджер может обрезать ссылку.</summary>
    public const int MaxLinkTextLength = 6000;

    /// <summary>Сколько позиций чека перечисляется, остальные — «и ещё N».</summary>
    public const int MaxItemsPerReceipt = 5;

    public sealed record Item(string Name, decimal Quantity);

    /// <summary>Чек долга. Number — номер чека (пусто — только дата); NoSale — долг без чека; Total — сумма (null — не показывать «сумма, оплачено»);
    /// Left — остаток долга; Items — позиции (пусто — без списка).</summary>
    public sealed record Receipt(string Number, DateTime? Date, decimal? Total, decimal Left, bool NoSale = false, IReadOnlyList<Item>? Items = null);

    /// <summary>General — «Общий долг» (вся сумма одной строкой, <see cref="GeneralTotal"/> и <see cref="Since"/>), иначе перечисляются <see cref="Receipts"/>.</summary>
    public sealed record Request(string Name, string? Shop, bool General, decimal GeneralTotal = 0m, DateTime? Since = null, IReadOnlyList<Receipt>? Receipts = null);

    /// <summary>Позиции из карточки чека (GET pos/sales/{id}/ или строка списка): название с вариантом и количество; у чека с возвратом —
    /// returnable_qty (что осталось у покупателя), возвращённое целиком не перечисляется. Нет поля items — пусто.</summary>
    public static List<Item> ParseItems(JsonElement sale)
    {
        var result = new List<Item>();
        if (sale.ValueKind != JsonValueKind.Object || !sale.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var line in items.EnumerateArray())
        {
            if (line.ValueKind != JsonValueKind.Object)
                continue;
            var quantity = Number(line, "returnable_qty") ?? Number(line, "quantity") ?? 1m;
            var name = CartDisplayHelper.ItemTitle(line).Trim();
            if (quantity > 0m && name.Length > 0)
                result.Add(new Item(name, quantity));
        }
        return result;
    }

    private static decimal? Number(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var v))
            return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d))
            return d;
        if (v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return null;
    }

    /// <summary>Полный текст (для «Копировать» и системного «Поделиться»).</summary>
    public static string Build(Request request, string lang) =>
        Compose(request, lang, request.Receipts?.Count ?? 0, MaxItemsPerReceipt);

    /// <summary>Текст для ссылки: если не помещается в <paramref name="maxEncodedLength"/>, сначала убираются позиции, потом чеки с конца —
    /// вместо них «и ещё N чеков на …»; итог всегда по всем выбранным.</summary>
    public static string BuildForLink(Request request, string lang, int maxEncodedLength = MaxLinkTextLength)
    {
        var count = request.Receipts?.Count ?? 0;
        foreach (var items in new[] { MaxItemsPerReceipt, 2, 0 })
        {
            var text = Compose(request, lang, count, items);
            if (Fits(text, maxEncodedLength))
                return text;
        }
        for (var shown = count - 1; shown > 0; shown--)
        {
            var text = Compose(request, lang, shown, 0);
            if (Fits(text, maxEncodedLength))
                return text;
        }
        return Compose(request, lang, 0, 0);
    }

    private static bool Fits(string text, int max) => Uri.EscapeDataString(text).Length <= max;

    private static string Compose(Request request, string lang, int shown, int maxItems)
    {
        var w = Words.For(DebtWhatsAppLink.NormalizeLanguage(lang));
        var name = (request.Name ?? "").Trim();
        var shop = (request.Shop ?? "").Trim();
        var receipts = request.Receipts ?? Array.Empty<Receipt>();
        var sb = new StringBuilder();
        sb.Append(name.Length > 0 ? string.Format(w.HelloName, name) : w.Hello).Append('\n');
        sb.Append(shop.Length > 0 ? string.Format(w.DebtAtShop, shop) : w.DebtAtOurShop).Append('\n');

        if (request.General)
        {
            sb.Append('\n').Append(w.GeneralDebt).Append(": ").Append(Money(request.GeneralTotal, w)).Append('\n');
            if (request.Since is { } since)
                sb.Append(string.Format(w.Since, Date(since))).Append('\n');
        }
        else
        {
            foreach (var r in receipts.Take(shown))
            {
                sb.Append('\n').Append(Title(r, w)).Append('\n');
                var items = r.Items ?? Array.Empty<Item>();
                if (maxItems > 0 && items.Count > 0)
                {
                    foreach (var item in items.Take(maxItems))
                        sb.Append("• ").Append(item.Name).Append(" × ").Append(Plain(MoneyText.Weight(item.Quantity))).Append('\n');
                    if (items.Count > maxItems)
                        sb.Append("• ").Append(string.Format(w.MoreItems, items.Count - maxItems)).Append('\n');
                }
                // «Оплачено» — только когда сумма чека известна и не меньше остатка.
                if (r.Total is { } total && total >= r.Left)
                    sb.Append(w.Amount).Append(": ").Append(Money(total, w)).Append(", ")
                        .Append(w.Paid).Append(": ").Append(Money(total - r.Left, w)).Append(", ");
                sb.Append(w.Left).Append(": ").Append(Money(r.Left, w)).Append('\n');
            }
            if (receipts.Count > shown)
                sb.Append('\n').Append(string.Format(w.MoreReceipts, receipts.Count - shown, Money(receipts.Skip(shown).Sum(r => r.Left), w))).Append('\n');
            sb.Append('\n').Append(w.ToPay).Append(": ").Append(Money(receipts.Sum(r => r.Left), w)).Append('\n');
        }
        sb.Append(w.Thanks);
        return sb.ToString();
    }

    private static string Title(Receipt r, Words w)
    {
        var head = r.NoSale ? w.NoReceipt : r.Number.Length > 0 ? w.Receipt + " №" + r.Number : w.Receipt;
        return r.Date is { } date ? head + " " + string.Format(w.From, Date(date)) : head;
    }

    private static string Date(DateTime d) => d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    // Неразрывный пробел разрядов заменяется обычным — как в напоминании «WA» (иначе в чате «кракозябры»).
    private static string Plain(string text) => text.Replace('\u00A0', ' ').Replace('\u202F', ' ');

    private static string Money(decimal value, Words w) => Plain(MoneyText.Amount(value)) + " " + w.Som;

    private sealed record Words(string Hello, string HelloName, string DebtAtShop, string DebtAtOurShop, string GeneralDebt, string Since, string Receipt,
        string NoReceipt, string From, string MoreItems, string Amount, string Paid, string Left, string MoreReceipts, string ToPay, string Thanks, string Som)
    {
        public static Words For(string lang) => lang switch
        {
            "ky" => new("Саламатсызбы!", "Саламатсызбы, {0}!", "«{0}» дүкөнүндөгү карызыңыз:", "Дүкөнүбүздөгү карызыңыз:", "Жалпы карыз", "Карыз {0} баштап.", "Чек",
                "Чексиз карыз", "({0})", "дагы {0}", "Суммасы", "төлөндү", "калдык", "Дагы {0} чек, калдыгы {1}.", "Төлөөгө жалпы", "Рахмат!", "сом"),
            "en" => new("Hello!", "Hello, {0}!", "Your debt at “{0}”:", "Your debt at our shop:", "Total debt", "Owed since {0}.", "Receipt",
                "Debt without a receipt", "of {0}", "and {0} more", "Amount", "paid", "left", "And {0} more receipt(s), {1} left.", "Total to pay", "Thank you!", "som"),
            "tr" => new("Merhaba!", "Merhaba {0}!", "«{0}» mağazasındaki borcunuz:", "Mağazamızdaki borcunuz:", "Toplam borç", "Borç {0} tarihinden beri.", "Fiş",
                "Fişsiz borç", "({0})", "ve {0} ürün daha", "Tutar", "ödenen", "kalan", "{0} fiş daha, kalan {1}.", "Ödenecek toplam", "Teşekkürler!", "som"),
            "uz" => new("Assalomu alaykum!", "Assalomu alaykum, {0}!", "«{0}» do'konidagi qarzingiz:", "Do'konimizdagi qarzingiz:", "Umumiy qarz", "Qarz {0} dan beri.", "Chek",
                "Cheksiz qarz", "({0})", "yana {0} ta", "Summa", "to'langan", "qoldiq", "Yana {0} ta chek, qoldig'i {1}.", "Jami to'lov", "Rahmat!", "so'm"),
            _ => new("Здравствуйте!", "Здравствуйте, {0}!", "Ваш долг в магазине «{0}»:", "Ваш долг в нашем магазине:", "Общий долг", "Долг с {0}.", "Чек",
                "Долг без чека", "от {0}", "и ещё {0}", "Сумма", "оплачено", "остаток", "И ещё чеков: {0}, остаток по ним {1}.", "Итого к оплате", "Спасибо!", "сом"),
        };
    }
}
