#nullable enable
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NurMarketKassa.Services;

// 2026-12-04 (бэкенд выкатил поля ekassa_print / ekassa_print_returns[] в GET pos/sales/{id}/receipt/): фискальный чек eKassa в нашем компактном виде.
// Чек — юридический документ: все реквизиты и суммы берутся ТОЛЬКО из блока, ничего не вычисляется и не подставляется (настройки магазина и шаблон редактора
// чека не применяются). Нет блока, нет обязательного реквизита, что-то не разобралось или суммы не сходятся — печатается серверный receipt_text, как раньше.
// Работает только при виде чека «Компактный»; «Обычный» — как было, слово в слово.
// 2026-12-05 (бэкенд добавил discount, received, change): discount — скидка на весь чек (строковые уже в цене строки): сумма позиций − discount = итог,
// иначе receipt_text. received/change — получено наличными и сдача: строки печатаются, только когда оба поля есть и received − change = paid_cash;
// иначе этих строк просто нет, чек не отклоняется. Полей нет или null (старый сервер, старые чеки, возвраты) — всё как раньше.

/// <summary>Компактный фискальный чек eKassa из блока <c>ekassa_print</c> (продажа) или <c>ekassa_print_returns[]</c> (возврат).</summary>
public static class EkassaCompactReceipt
{
    /// <summary>Разделитель внутри фискального текста (после <see cref="FiscalServerReceipt.Marker"/>): сначала компактный вид, после знака — серверный receipt_text
    /// на случай, если компактный не получится напечатать.</summary>
    public const string FallbackSeparator = "\u0001FISCALTEXT\n";

    private const decimal Exact = 0.005m;
    /// <summary>«Кол-во × цена» и сумма позиции: наименьший допуск — тыйын (округление весового).</summary>
    private const decimal LineRounding = 0.01m;
    // 2026-12-05 (уточнение бэкенда): price строки = items[].total / quantity, округлено до тыйына, — расхождение растёт с количеством
    // (до полтыйына на единицу). Сумма позиции печатается как прислана, ничего не пересчитывается.
    private static decimal LineTolerance(decimal quantity) => Math.Max(LineRounding, quantity * Exact + Exact);
    private const int MaxQrChars = 700;

    private sealed class Rejected(string reason) : Exception(reason);

    /// <summary>Текст на печать вместо серверного: компактный вид с запасным receipt_text или — как раньше — только receipt_text. Не бросает: чек не должен пропасть.</summary>
    /// <param name="answer">Ответ GET pos/sales/{id}/receipt/.</param>
    /// <param name="returnId">Возврат (ключ ekassa_fiscal.returns); null — чек продажи.</param>
    /// <param name="expectedFd">Номер фискального документа возврата, уже известный из карточки продажи; 0 — не сверяется.</param>
    public static string Compose(string serverText, JsonElement answer, string? returnId = null, long expectedFd = 0)
    {
        var plain = FiscalServerReceipt.Marker + serverText;
        try
        {
            if (!ReceiptStyle.IsCompact)
                return plain;
            var compact = TryBuild(answer, returnId, expectedFd, out var reason);
            if (compact is not null)
                return FiscalServerReceipt.Marker + compact + FallbackSeparator + serverText;
            PosLogger.Log($"eKassa: компактный фискальный чек не собран ({reason}) — печатаю текст сервера.", "PRINTER");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"eKassa: компактный фискальный чек не собран ({ex.GetType().Name}: {ex.Message}) — печатаю текст сервера.", "WARNING");
        }
        return plain;
    }

    /// <summary>Разделяет фискальный текст (без метки) на компактный вид и серверный receipt_text.</summary>
    internal static bool TrySplit(string body, out string compact, out string serverText)
    {
        compact = serverText = "";
        if (!CompactReceipt.IsCompact(body))
            return false;
        var at = body.IndexOf(FallbackSeparator, StringComparison.Ordinal);
        if (at < 0)
            return false;
        compact = body[..at];
        serverText = body[(at + FallbackSeparator.Length)..];
        return true;
    }

    /// <summary>QR из ссылки помещается на ленту шириной <paramref name="paperDots"/> точек (модуль не меньше 3) — без QR фискальный чек не печатаем.</summary>
    internal static bool QrFits(string compact, int paperDots)
    {
        foreach (var line in compact.Split('\n'))
            if (CompactReceipt.TryRequisite(line, out var label, out var url) && label == CompactReceipt.QrLabel)
                return QrFitsUrl(url.TrimEnd(), paperDots);
        return false;
    }

    internal static bool QrFitsUrl(string url, int paperDots)
    {
        try { return ReceiptQrSizes.Layout(QrPngWriter.Encode(url, 0).Width, 3, 1, paperDots).scale >= 3; }
        catch (Exception ex)
        {
            PosLogger.Log($"eKassa: QR фискального чека не строится ({ex.GetType().Name}).", "PRINTER");
            return false;
        }
    }

    /// <summary>Компактный фискальный чек; null — собрать нельзя, <paramref name="reason"/> — почему (для журнала).</summary>
    public static string? TryBuild(JsonElement answer, string? returnId, long expectedFd, out string reason)
    {
        reason = "";
        try
        {
            return Build(Block(answer, returnId), returnId is not null, expectedFd, ReceiptLayout.CharWidth);
        }
        catch (Rejected r)
        {
            reason = r.Message;
            return null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or OverflowException or ArgumentException)
        {
            reason = "ответ не разобран: " + ex.GetType().Name;
            return null;
        }
    }

    private static JsonElement Block(JsonElement root, string? returnId)
    {
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            root = data;
        if (root.ValueKind != JsonValueKind.Object)
            throw new Rejected("нет ответа сервера");
        if (returnId is null)
            return root.TryGetProperty("ekassa_print", out var sale) && sale.ValueKind == JsonValueKind.Object
                ? sale
                : throw new Rejected("нет блока ekassa_print");
        if (!root.TryGetProperty("ekassa_print_returns", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new Rejected("нет блока ekassa_print_returns");
        var found = list.EnumerateArray()
            .Where(x => x.ValueKind == JsonValueKind.Object && string.Equals(Text(x, "return_id"), returnId.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
        return found.Count == 1 ? found[0] : throw new Rejected(found.Count == 0 ? "нет блока этого возврата" : "несколько блоков одного возврата");
    }

    private sealed record Line(string? Number, string Name, decimal Quantity, decimal Price, decimal Total, decimal? VatRate, decimal? NspRate);

    private sealed record Tax(decimal Rate, decimal Amount);

    private static string Build(JsonElement b, bool isReturn, long expectedFd, int w)
    {
        // ─── Реквизиты (без любого из обязательных — receipt_text) ───
        var operation = Required(b, "operation");
        var wanted = isReturn ? "income_return" : "income";
        if (!string.Equals(operation, wanted, StringComparison.OrdinalIgnoreCase))
            throw new Rejected($"операция «{operation}», ожидалась «{wanted}»");
        var operationName = Required(b, "operation_name");
        var orgName = Required(b, "org_name");
        var orgTin = Required(b, "org_tin");
        var address = Required(b, "address");
        var taxSystem = Required(b, "tax_system_name");
        var cashier = Required(b, "cashier_name");
        var when = DateText(Required(b, "datetime"));
        var shift = Required(b, "shift_number");
        var numberInShift = Required(b, "receipt_number_in_shift");
        var regNumber = Required(b, "kkm_reg_number");
        var serial = Required(b, "kkm_serial_number");
        var fm = Required(b, "fm_number");
        var fd = Required(b, "fd_number");
        var fpd = Required(b, "fpd");
        if (expectedFd > 0 && (!long.TryParse(fd, NumberStyles.None, CultureInfo.InvariantCulture, out var fdNumber) || fdNumber != expectedFd))
            throw new Rejected("номер фискального документа не совпал с карточкой возврата");
        var qr = Required(b, "qr_link");
        if (qr.Length > MaxQrChars || qr.Any(c => c is <= ' ' or > '~')
            || !Uri.TryCreate(qr, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new Rejected("qr_link не ссылка");
        if (!QrFitsUrl(qr, ReceiptLayout.RasterWidthPixels))
            throw new Rejected("QR не помещается на ленту");

        // ─── Деньги ───
        var total = Money(b, "total");
        var cash = Money(b, "paid_cash");
        var cashless = Money(b, "paid_cashless");
        var vat = Taxes(b, "vat");
        var nsp = Taxes(b, "nsp");
        var vatTotal = Money(b, "vat_total");
        var nspTotal = Money(b, "nsp_total");
        var lines = Lines(b);
        var discount = Has(b, "discount") ? Money(b, "discount") : 0m; // 2026-12-05: скидка на весь чек; не разобралась — receipt_text
        if (Math.Abs(lines.Sum(l => l.Total) - discount - total) > Exact)
            throw new Rejected(discount > 0 ? "сумма позиций минус скидка на чек не равна итогу" : "сумма позиций не равна итогу");
        if (lines.Any(l => Math.Abs(l.Quantity * l.Price - l.Total) > LineTolerance(l.Quantity)))
            throw new Rejected("количество × цена не равно сумме позиции");
        if (Math.Abs(cash + cashless - total) > Exact)
            throw new Rejected("оплата не равна итогу");
        if (Math.Abs(vat.Sum(t => t.Amount) - vatTotal) > Exact || Math.Abs(nsp.Sum(t => t.Amount) - nspTotal) > Exact)
            throw new Rejected("суммы налогов по ставкам не равны итогу налога");
        if (vatTotal + nspTotal > total + Exact)
            throw new Rejected("налоги больше итога");
        var tendered = Tendered(b, cash); // 2026-12-05: «Получено / Сдача»; null — не печатаются

        // ─── Вёрстка ───
        var sb = new StringBuilder(900);
        void Add(string line) => sb.Append(line).Append('\n');
        void Dash() => Add(new string('-', w));
        void Center(string text, bool bold = false)
        {
            foreach (var part in ReceiptLineLayout.WrapCenter(text, w))
                Add(ReceiptLineStyle.Prefix(bold, 1) + part);
        }
        void Amount(string label, decimal value) =>
            Add(ReceiptLineLayout.FormatLabelAmount(label, ReceiptLineLayout.WithSom(Num(value)), w));

        Center(orgName, bold: true);
        if (Text(b, "store_name") is { } store && !string.Equals(store, orgName, StringComparison.OrdinalIgnoreCase))
            Center(store);
        Center("ИНН " + orgTin);
        Center(address);
        Center("СНО: " + taxSystem);
        Center("Кассовый чек", bold: true);
        Center(operationName, bold: true);
        CompactReceipt.Parts(sb, new[] { "Смена №" + shift, "Чек за смену №" + numberInShift }, w);
        CompactReceipt.Parts(sb, new[] { when, "Кассир: " + cashier }, w);
        Dash();

        var items = lines.Select(l => new CompactReceipt.Item(Quantity(l.Quantity) + " x " + Num(l.Price), l.Total, 0m, l.Total, Num(l.Total))).ToList();
        CompactReceipt.ItemsHeader(sb, items, w);
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            foreach (var part in ReceiptLineLayout.WrapLeft((l.Number ?? (i + 1).ToString(CultureInfo.InvariantCulture)) + ". " + l.Name, w))
                Add(part);
            CompactReceipt.ItemRow(sb, items[i], items, w);
            var rates = new List<string>(2);
            if (l.VatRate is { } v) rates.Add("НДС " + Percent(v));
            if (l.NspRate is { } n) rates.Add("НсП " + Percent(n));
            if (rates.Count > 0)
                Add("  " + string.Join("  ", rates));
        }

        Dash();
        if (discount > 0)
            Amount("Скидка на чек:", -discount); // 2026-12-05
        CompactReceipt.Total(sb, ReceiptLineLayout.WithSom(Num(total)), w);
        Dash();
        if (cash > 0 || cashless == 0)
            Amount("Наличными:", cash);
        if (cashless > 0)
            Amount("Безналичными:", cashless);
        if (tendered is { } t) // 2026-12-05: суммы как прислал сервер
        {
            Amount("Получено:", t.Received);
            Amount("Сдача:", t.Change);
        }
        void TaxRows(string name, List<Tax> rows, decimal sum)
        {
            foreach (var t in rows)
                Amount(name + " " + Percent(t.Rate) + ":", t.Amount);
            if (rows.Count != 1)
                Amount("Всего " + name + ":", sum);
        }
        TaxRows("НДС", vat, vatTotal);
        TaxRows("НсП", nsp, nspTotal);
        Dash();

        var requisites = new List<(string Label, string Value)> { ("РН ККМ", regNumber), ("ЗН ККМ", serial) };
        if (Text(b, "kkm_model") is { } model) requisites.Add(("Модель ККМ", model));
        if (Text(b, "kkm_version") is { } version) requisites.Add(("Версия ККМ", version));
        if (Text(b, "ffd_version") is { } ffd) requisites.Add(("ФФД", ffd));
        requisites.Add(("ФМ", fm));
        requisites.Add(("ФД", fd));
        requisites.Add(("ФПД", fpd));
        CompactReceipt.AppendRequisites(sb, (requisites, qr));
        if (!isReturn)
            Center("СПАСИБО ЗА ПОКУПКУ!");

        return CompactReceipt.Seal(sb.ToString());
    }

    private static List<Line> Lines(JsonElement b)
    {
        if (!b.TryGetProperty("items", out var array) || array.ValueKind != JsonValueKind.Array || array.GetArrayLength() == 0)
            throw new Rejected("нет позиций");
        var list = new List<Line>();
        foreach (var x in array.EnumerateArray())
        {
            if (x.ValueKind != JsonValueKind.Object)
                throw new Rejected("позиция не разобрана");
            var quantity = Decimal(x, "quantity", 6);
            if (quantity <= 0)
                throw new Rejected("количество позиции не больше нуля");
            list.Add(new Line(Text(x, "n"), Required(x, "name"), quantity, Money(x, "price"), Money(x, "total"),
                OptionalPercent(x, "vat_rate_percent"), OptionalPercent(x, "nsp_rate_percent")));
        }
        return list;
    }

    /// <summary>2026-12-05: получено наличными и сдача из блока; null — поля неполные, не разобраны или не сходятся с paid_cash (received − change,
    /// допуск тыйын). Фискальный документ: лучше без строки, чем с неверной. Сами суммы не вычисляются; чек из-за них не отклоняется.</summary>
    private static (decimal Received, decimal Change)? Tendered(JsonElement b, decimal cash)
    {
        if (!Has(b, "received"))
            return null; // наличных не было или старый сервер
        try
        {
            var received = Money(b, "received");
            var change = Money(b, "change"); // отрицательная не разбирается
            if (cash > 0 && Math.Abs(received - change - cash) <= LineRounding)
                return (received, change);
        }
        catch (Rejected)
        {
        }
        PosLogger.Log("eKassa: received/change не согласованы с paid_cash — «Получено» и «Сдача» на фискальном чеке не печатаются.", "PRINTER");
        return null;
    }

    private static bool Has(JsonElement obj, string name) => obj.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null;

    private static List<Tax> Taxes(JsonElement b, string name)
    {
        if (!b.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array)
            throw new Rejected($"нет списка {name}[]");
        var list = new List<Tax>();
        foreach (var x in array.EnumerateArray())
        {
            if (x.ValueKind != JsonValueKind.Object)
                throw new Rejected($"строка {name}[] не разобрана");
            list.Add(new Tax(OptionalPercent(x, "rate_percent") ?? throw new Rejected($"в {name}[] нет ставки"), Money(x, "amount")));
        }
        return list;
    }

    /// <summary>Строка или число; пусто, нет поля, объект — null. Служебные знаки печати и переводы строк убираются.</summary>
    private static string? Text(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var v))
            return null;
        var raw = v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        };
        if (raw is null)
            return null;
        var clean = new string(raw.Select(c => char.IsControl(c) ? ' ' : c).Where(c => c is not ((>= '​' and <= '‏') or (>= '⁠' and <= '⁤') or '﻿')).ToArray()).Trim();
        return clean.Length == 0 ? null : clean;
    }

    private static string Required(JsonElement obj, string name) => Text(obj, name) ?? throw new Rejected("нет реквизита " + name);

    /// <summary>Неотрицательное число (строка «1.00» или число JSON) не точнее <paramref name="places"/> знаков. «1,00», знак минус, «1e3» строкой — не принимаются.</summary>
    private static decimal Decimal(JsonElement obj, string name, int places)
    {
        decimal value = 0;
        var ok = obj.TryGetProperty(name, out var v) && v.ValueKind switch
        {
            JsonValueKind.Number => v.TryGetDecimal(out value),
            JsonValueKind.String => decimal.TryParse(v.GetString(), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
                CultureInfo.InvariantCulture, out value),
            _ => false,
        };
        if (!ok || value < 0 || value > 1_000_000_000m || Math.Round(value, places) != value)
            throw new Rejected("не разобрано число " + name);
        return value;
    }

    private static decimal Money(JsonElement obj, string name) => Decimal(obj, name, 2);

    private static decimal? OptionalPercent(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null)
            return null;
        var value = Decimal(obj, name, 2);
        return value <= 100 ? value : throw new Rejected("ставка больше 100 %: " + name);
    }

    /// <summary>Дата и время чека как прислал eKassa: часы не пересчитываются; только время в UTC переводится в местное. Незнакомая запись — чек не собирается.</summary>
    private static string DateText(string value)
    {
        const string output = "dd.MM.yyyy HH:mm:ss";
        if (System.DateTime.TryParseExact(value, new[] { "dd.MM.yyyy HH:mm:ss", "dd.MM.yyyy HH:mm", "dd.MM.yyyy, HH:mm:ss", "dd.MM.yyyy, HH:mm" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return value;
        var iso = value.Length >= 16 && value[4] == '-' && value[7] == '-' && value[10] is 'T' or ' ' && value[13] == ':';
        if (iso && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
        {
            var hasZone = value.EndsWith('Z') || value.IndexOfAny(new[] { '+', '-' }, 11) > 0;
            if (!hasZone)
                return System.DateTime.Parse(value, CultureInfo.InvariantCulture).ToString(output, CultureInfo.InvariantCulture);
            return (at.Offset == TimeSpan.Zero ? at.ToLocalTime() : at).ToString(output, CultureInfo.InvariantCulture);
        }
        throw new Rejected("не разобрана дата datetime");
    }

    private static string Num(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Quantity(decimal v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    private static string Percent(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture) + "%";
}
