#nullable enable
using System.Globalization;
using System.Text;
using System.Text.Json;
using NurMarketKassa.Services.Fiscal;

namespace NurMarketKassa.Services;

// 2026-12-04 (владелец показал компактный фискальный чек другой программы: «Сделай так же у нас»): отдельный вид чека продажи «Компактный» —
// шапка по центру, «Чек № / дата / кассир» одной строкой, товар в две строки с заголовками колонок один раз, колонка скидки только когда она есть,
// ИТОГО крупно, «Оплачено» и «Сдача» одной строкой, внизу QR слева и реквизиты справа, без пустых строк. Прежний вид не меняется: всё ниже
// работает только при включённом «Компактном» (UserPreferences.ReceiptCompact). Остальные блоки (долг, прокат, гарантия, возврат, акции) строят прежние
// построители. Суммы НДС/НСП и «номер чека за смену» касса из продажи не получает — не печатаются (ничего не выдумываем).
// Фискальный чек eKassa: если сервер прислал отдельные поля (ekassa_print) — компактный вид собирает EkassaCompactReceipt; иначе готовый текст сервера слово в слово (FiscalServerReceipt).

/// <summary>Какой вид чека продажи выбран.</summary>
public static class ReceiptStyle
{
    /// <summary>Редактор чека и тесты: вид на этом потоке; null — по настройкам.</summary>
    [ThreadStatic] internal static bool? Override;

    public static bool IsCompact => Override ?? UserPreferences.Instance.ReceiptCompact;
}

/// <summary>Вёрстка компактного чека (текст). Строки уже сверстаны под ширину ленты; растр — <see cref="CompactReceiptRaster"/>.</summary>
public static class CompactReceipt
{
    /// <summary>Невидимый знак после <see cref="ReceiptLineStyle.LaidOut"/>: чек компактный (без перевода в верхний регистр, высота букв обычная).</summary>
    public const char Mark = '\u200B';

    /// <summary>Невидимый знак строки реквизитов: «знак подпись TAB значение» (блок «QR + реквизиты»). Строка из одного знака — только место блока.</summary>
    public const char RequisiteMark = '\u200C';

    /// <summary>Подпись строки реквизитов, в которой значение — не реквизит, а текст фискального QR.</summary>
    public const string QrLabel = "\u200D";

    /// <summary>Разделы-спутники шаблона чека (в редакторе отдельными блоками не показываются).</summary>
    public const string PaymentSection = "compact_payment", RequisitesSection = "compact_requisites";

    /// <summary>Шаг строк компактного чека в точках (буква принтера — 24 точки; обычный интервал принтера — 30).</summary>
    public const int LineDots = 26;

    /// <summary>От этой ширины (знаков) скидка печатается тремя колонками в одной строке (80 мм).</summary>
    private const int WideChars = 40;

    /// <summary>Тесты и образцы: считать фискальный шаблон включённым; null — как есть (<see cref="FiscalReceiptTemplate.Enabled"/>).</summary>
    [ThreadStatic] internal static bool? FiscalEnabledOverride;

    public static bool IsCompact(string? text) =>
        text is { Length: >= 2 } && text[0] == ReceiptLineStyle.LaidOut && text[1] == Mark;

    // ─── Шапка ────────────────────────────────────────────────

    internal static void StoreHeader(StringBuilder sb, UserPreferences prefs, int width)
    {
        if (prefs.ShowStoreName)
        {
            var first = true;
            foreach (var line in ReceiptLineLayout.WrapCenter(prefs.StoreName ?? "MARKET PLUS", width))
            {
                Add(sb, (first ? ReceiptLineStyle.Prefix(true, 1) : "") + line);
                first = false;
            }
        }
        if (prefs.ShowInn && !string.IsNullOrWhiteSpace(prefs.StoreInn))
            foreach (var line in ReceiptLineLayout.WrapCenter("ИНН " + prefs.StoreInn.Trim(), width))
                Add(sb, line);
        if (prefs.ShowAddress && !string.IsNullOrWhiteSpace(prefs.StoreAddress))
            foreach (var line in ReceiptLineLayout.WrapCenter(prefs.StoreAddress.Trim(), width))
                Add(sb, line);
    }

    /// <summary>«Чек №… дата время  Кассир: …» — одной строкой, а на узкой ленте — столько строк, сколько нужно.</summary>
    internal static void Meta(StringBuilder sb, string? number, DateTime? at, string? cashier, int width)
    {
        var date = at is { } d ? d.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : null;
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(number))
        {
            var no = "Чек №" + number.Trim().TrimStart('№').Trim();
            if (date is not null && no.Length + 1 + date.Length <= width)
                parts.Add(no + " " + date);
            else
            {
                parts.Add(no);
                if (date is not null)
                    parts.Add(date); // дата и время не разрываются
            }
        }
        else if (date is not null)
            parts.Add(date);
        if (!string.IsNullOrWhiteSpace(cashier))
            parts.Add("Кассир: " + cashier.Trim());

        Parts(sb, parts, width);
    }

    /// <summary>Короткие части в одну строку по центру, пока помещаются; остальные — следующими строками.</summary>
    internal static void Parts(StringBuilder sb, IEnumerable<string> parts, int width)
    {
        var line = "";
        foreach (var part in parts)
        {
            if (line.Length > 0 && line.Length + 2 + part.Length <= width)
            {
                line += "  " + part;
                continue;
            }
            Flush();
            line = part;
        }
        Flush();

        void Flush()
        {
            if (line.Length == 0)
                return;
            foreach (var wrapped in ReceiptLineLayout.WrapCenter(line, width))
                Add(sb, wrapped);
            line = "";
        }
    }

    // ─── Товары ───────────────────────────────────────────────

    /// <summary>Строка суммы позиции. <paramref name="Gross"/> — сумма до скидки, <paramref name="Net"/> — итог строки (как его печатает обычный чек).</summary>
    internal readonly record struct Item(string QtyPrice, decimal Gross, decimal Discount, decimal Net, string NetText)
    {
        public bool HasDiscount => Discount > 0.005m;

        /// <summary>Три числа сходятся (сумма − скидка = итог) — можно печатать колонками; иначе печатаем только то, что есть.</summary>
        public bool Consistent => Math.Abs(Gross - Discount - Net) <= 0.011m;
    }

    private static string Num(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>Ширины колонок «Сумма / Скидка / Итого» на широкой ленте; null — колонок нет (узкая лента или скидок в чеке нет).</summary>
    internal static (int Qty, int Sum, int Disc, int Total)? Columns(IReadOnlyList<Item> items, int width)
    {
        if (width < WideChars || !items.Any(i => i.HasDiscount))
            return null;
        var sum = Math.Max(5, items.Max(i => Num(i.Gross).Length)) + 1;
        var disc = Math.Max(6, items.Max(i => i.HasDiscount ? Num(i.Discount).Length + 1 : 0)) + 1;
        var total = Math.Max(5, items.Max(i => i.NetText.Length)) + 1;
        var qty = width - 1 - sum - disc - total;
        return qty >= 15 ? (qty, sum, disc, total) : null;
    }

    internal static void ItemsHeader(StringBuilder sb, IReadOnlyList<Item> items, int width)
    {
        Add(sb, "№ Наименование товара");
        if (Columns(items, width) is { } c)
            Add(sb, "  Кол-во x Цена".PadRight(c.Qty)[..c.Qty] + "Сумма".PadLeft(c.Sum) + "Скидка".PadLeft(c.Disc) + "Итого".PadLeft(c.Total));
        else if (items.Any(i => i.HasDiscount))
        {
            Add(sb, "  Кол-во x Цена = Сумма");
            Add(sb, ReceiptLineLayout.FormatLabelAmount("  Скидка", "Итого", width));
        }
        else
            Add(sb, ReceiptLineLayout.FormatLabelAmount("  Кол-во x Цена", "Сумма", width));
        Add(sb, new string('-', width));
    }

    internal static void ItemRow(StringBuilder sb, Item item, IReadOnlyList<Item> all, int width)
    {
        var left = "  " + item.QtyPrice;
        if (Columns(all, width) is { } c && (!item.HasDiscount || item.Consistent))
        {
            var cells = (item.HasDiscount ? Num(item.Gross) : item.NetText).PadLeft(c.Sum)
                        + (item.HasDiscount ? "-" + Num(item.Discount) : "").PadLeft(c.Disc)
                        + item.NetText.PadLeft(c.Total);
            if (left.Length <= c.Qty)
                Add(sb, left.PadRight(c.Qty) + cells);
            else
            {
                foreach (var part in ReceiptLineLayout.WrapLeft(left.Trim(), width - 2))
                    Add(sb, "  " + part);
                Add(sb, new string(' ', c.Qty) + cells);
            }
            return;
        }

        if (!item.HasDiscount)
        {
            Add(sb, ReceiptLineLayout.FormatLabelAmount(left, item.NetText, width));
            return;
        }

        if (item.Consistent)
        {
            foreach (var part in ReceiptLineLayout.WrapLeft(item.QtyPrice + " = " + Num(item.Gross), width - 2))
                Add(sb, "  " + part);
            Add(sb, ReceiptLineLayout.FormatLabelAmount("  Скидка -" + Num(item.Discount), item.NetText, width));
            return;
        }

        Add(sb, ReceiptLineLayout.FormatLabelAmount(left, item.NetText, width));
        Add(sb, "  Скидка -" + Num(item.Discount));
    }

    // ─── Итоги и оплата ───────────────────────────────────────

    /// <summary>«ИТОГО» по центру крупно: вдвое шире и выше, а длинная сумма — только вдвое выше.</summary>
    internal static void Total(StringBuilder sb, string amountWithSom, int width)
    {
        var text = "ИТОГО: " + amountWithSom;
        if (text.Length <= width / 2)
            Add(sb, ReceiptLineStyle.Prefix(true, 3) + ReceiptLineLayout.Center(text, width / 2));
        else
            foreach (var line in ReceiptLineLayout.WrapCenter(text, width))
                Add(sb, ReceiptLineStyle.Prefix(true, 2) + line);
    }

    /// <summary>«Оплачено» и «Сдача» одной строкой (не помещаются — двумя), ниже — наличные и безналичные. null — этой суммы касса не знает.</summary>
    internal static void Paid(StringBuilder sb, decimal paid, decimal? change, decimal? cash, decimal? nonCash, int width)
    {
        var left = "Оплачено: " + Num(paid);
        if (change is { } ch)
        {
            var right = "Сдача: " + Num(ch);
            if (left.Length + 1 + right.Length <= width - 1)
                Add(sb, ReceiptLineStyle.Prefix(true, 1) + ReceiptLineLayout.FormatLabelAmount(left, right, width));
            else
            {
                Add(sb, ReceiptLineStyle.Prefix(true, 1) + Money("Оплачено:", paid, width));
                Add(sb, ReceiptLineStyle.Prefix(true, 1) + Money("Сдача:", ch, width));
            }
        }
        else
            Add(sb, ReceiptLineStyle.Prefix(true, 1) + Money("Оплачено:", paid, width));
        if (cash is { } c)
            Add(sb, Money("Наличными:", c, width));
        if (nonCash is { } n)
            Add(sb, Money("Безналичными:", n, width));
    }

    private static string Money(string label, decimal value, int width) =>
        ReceiptLineLayout.FormatLabelAmount(label, ReceiptLineLayout.WithSom(Num(value)), width);

    internal static bool IsNonCash(string method) => method is "transfer" or "card" or "qr" or "mbank" or "optima" or "obank" or "bakai";

    // ─── Реквизиты и QR ───────────────────────────────────────

    /// <summary>Реквизиты для блока внизу чека: только то, что касса действительно знает. Фискальные — лишь у принятого чека при включённом фискальном шаблоне.</summary>
    internal static (List<(string Label, string Value)> Rows, string? FiscalQr) Requisites(
        string? receiptNumber, string? cashbox, string? shift, FiscalRequisites? fiscal)
    {
        var rows = new List<(string, string)>();
        void Row(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                rows.Add((label, value.Trim()));
        }

        Row("Касса", cashbox);
        if (fiscal is null)
        {
            Row("Смена №", shift);
            Row("Чек №", receiptNumber?.Trim().TrimStart('№'));
            return (rows, null);
        }

        var prefs = UserPreferences.Instance;
        Row("Номер смены", string.IsNullOrWhiteSpace(fiscal.KkmShiftId) ? shift : fiscal.KkmShiftId);
        Row("Чек №", receiptNumber?.Trim().TrimStart('№'));
        Row("Дата", fiscal.At?.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture));
        Row("ИНН", prefs.StoreInn);
        Row("Версия ККМ", FiscalSettings.Current.Kkm?.Version);
        Row("РН ККМ", fiscal.KkmRegNumber);
        Row("ФМ", fiscal.MemoryNumber);
        Row("ФД", fiscal.DocNumber);
        Row("ФПД", fiscal.Sign);
        return (rows, string.IsNullOrWhiteSpace(fiscal.QrUrl) ? null : fiscal.QrUrl.Trim());
    }

    /// <summary>Принятые фискальные реквизиты продажи; null — чек нефискальный (или фискальный шаблон выключен: нефискальный чек за фискальный не выдаётся).</summary>
    internal static FiscalRequisites? AcceptedFiscal(JsonElement sale)
    {
        if (!(FiscalEnabledOverride ?? FiscalReceiptTemplate.Enabled))
            return null;
        var parsed = FiscalRequisites.Parse(sale);
        return parsed.Status == FiscalStatus.Accepted ? parsed : null;
    }

    internal static void AppendRequisites(StringBuilder sb, (List<(string Label, string Value)> Rows, string? FiscalQr) block)
    {
        Add(sb, ReceiptTemplateEngine.Section(RequisitesSection));
        Add(sb, RequisiteMark.ToString());
        foreach (var (label, value) in block.Rows)
            Add(sb, RequisiteMark + label + "\t" + Clean(value));
        if (block.FiscalQr is { } url)
            Add(sb, RequisiteMark + QrLabel + "\t" + Clean(url));

        static string Clean(string v) => v.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
    }

    /// <summary>Разбирает строку реквизитов; пустая подпись — только место блока.</summary>
    internal static bool TryRequisite(string line, out string label, out string value)
    {
        label = value = "";
        var at = line.IndexOf(RequisiteMark);
        if (at < 0)
            return false;
        var body = line[(at + 1)..];
        var tab = body.IndexOf('\t');
        if (tab >= 0)
        {
            label = body[..tab];
            value = body[(tab + 1)..];
        }
        return true;
    }

    /// <summary>Реквизит обычным текстом (нет QR — на всю ширину): «Подпись:      значение», не помещается — значение ниже справа, длинное переносится.</summary>
    internal static IEnumerable<string> RequisiteText(string label, string value, int width)
    {
        if (label.Length == 0)
            yield break;
        if (label == QrLabel)
            label = "QR";
        var head = label + ":";
        if (head.Length + 1 + value.Length <= width - 1)
        {
            yield return ReceiptLineLayout.FormatLabelAmount(head, value, width);
            yield break;
        }
        foreach (var part in ReceiptLineLayout.WrapLeft(head, width - 1))
            yield return part;
        foreach (var part in ReceiptLineLayout.WrapLeft(value, width - 1))
            yield return part.PadLeft(width - 1);
    }

    // ─── Сборка ───────────────────────────────────────────────

    /// <summary>Применяет шаблон редактора, убирает пустые строки и помечает текст как компактный.</summary>
    internal static string Finish(string raw)
    {
        var applied = ReceiptTemplateEngine.Apply(raw);
        if (ReceiptLineStyle.IsLaidOut(applied))
            applied = applied[1..];
        return Seal(applied);
    }

    /// <summary>Без шаблона редактора (фискальный чек не переставляется и не выключается): убирает пустые строки и помечает текст как компактный.</summary>
    internal static string Seal(string raw)
    {
        var lines = raw.Replace("\r\n", "\n").Split('\n')
            .Where(l => !l.StartsWith(ReceiptLineStyle.SectionMark))
            .Where(l => l.Contains(RequisiteMark) || !string.IsNullOrWhiteSpace(ReceiptLineStyle.Parse(l, out _, out _)));
        return ReceiptLineStyle.LaidOut.ToString() + Mark + string.Join("\n", lines) + "\n";
    }

    private static void Add(StringBuilder sb, string line) => sb.Append(line).Append('\n');
}
