#nullable enable
namespace NurMarketKassa.Services;

/// <summary>2026-12-28: что печатать в шапке чека продажи.</summary>
public sealed record ReceiptHeader(
    bool ShowStoreName, string? StoreName, bool ShowInn, string? StoreInn,
    bool ShowAddress, string? StoreAddress, bool ShowReceiptNumber, bool ShowDate)
{
    public static ReceiptHeader From(UserPreferences p) =>
        new(p.ShowStoreName, p.StoreName, p.ShowInn, p.StoreInn, p.ShowAddress, p.StoreAddress, p.ShowReceiptNumber, p.ShowDate);
}

/// <summary>Строка готового чека: текст без служебных знаков и её стиль.</summary>
public readonly record struct RenderedReceiptLine(string Text, bool Bold, int Size);

/// <summary>Готовый чек для предпросмотра: ширина в знаках и строки «как напечатает принтер».</summary>
public sealed record RenderedReceipt(int Width, IReadOnlyList<RenderedReceiptLine> Lines, string PrinterText);

/// <summary>2026-11-21 (редактор чека): образец чека для предпросмотра и тест-печати. Собирается НАСТОЯЩИМ построителем чека (CartReceiptTextBuilder)
/// по шаблону-черновику и проходит тот же конвейер подготовки к принтеру (<see cref="ReceiptPrintPipeline"/>), что и печать, — предпросмотр и бумага совпадают.
/// Название магазина, ИНН, адрес, кассир и включённые пункты берутся из настоящих настроек; товары — образец.</summary>
public static class ReceiptSample
{
    /// <summary>2026-12-28: шапка чека из ещё не сохранённых полей настроек (пробная печать и предпросмотр) — настоящие настройки не трогаются; null — из настроек.</summary>
    [ThreadStatic] internal static ReceiptHeader? HeaderOverride;

    /// <summary>Образец корзины: длинное название (переносится), весовой товар, скидка на позицию. 2026-11-27: у двух товаров есть штрихкод (виден при включённой опции «Печатать штрихкод товара в чеке»), у «Хлеба» нет — скобки не печатаются.
    /// 2026-12-04: line_total — как у настоящей корзины кассы: уже со скидкой (0,356 × 520 − 5,12 = 180,00).</summary>
    public const string SampleCartJson = """
        {
          "receipt_number": "20261121-0042",
          "items": [
            { "product_name": "Капсула First Fresh 1шт*18 с длинным названием для проверки переноса", "barcode": "4604049095476", "quantity": 2, "unit_price": 18, "line_total": 36 },
            { "product_name": "Хлеб белый", "quantity": 1, "unit_price": 30, "line_total": 30 },
            { "product_name": "Колбаса Докторская", "product_id": "p3", "barcode": "2760182000004", "is_weight": true, "quantity": 0.356, "unit_price": 520, "line_total": 180, "discount_total": 5.12 }
          ]
        }
        """;

    /// <summary>Текст образца чека для принтера (с метками шаблона), по шаблону <paramref name="template"/> и ширине ленты <paramref name="paperWidthMm"/>.
    /// 2026-12-04: <paramref name="compact"/> — вид чека черновика редактора; null — как в настройках.</summary>
    public static string BuildText(ReceiptTemplate template, int paperWidthMm, bool? compact = null, int? charWidth = null)
    {
        using var draft = ReceiptTemplateEngine.UseDraft(template);
        var previous = ReceiptLayout.WidthOverride;
        var previousStyle = ReceiptStyle.Override;
        ReceiptLayout.WidthOverride = charWidth ?? ReceiptPaperProfile.GetCharWidth(paperWidthMm);
        ReceiptStyle.Override = compact ?? previousStyle;
        try
        {
            return CartReceiptTextBuilder.BuildSimpleReceipt(SampleCartJson, null, "cash", "500", new DateTime(2026, 11, 21, 14, 30, 0));
        }
        finally
        {
            ReceiptLayout.WidthOverride = previous;
            ReceiptStyle.Override = previousStyle;
        }
    }

    /// <summary>2026-12-28: пробный чек «Настройки → Печать» — настоящий чек продажи (тот же построитель и «Блоки чека»), а не отдельный
    /// макет, у которого название было по центру, а на настоящем чеке — слева. В конце — строки для проверки кодировки.</summary>
    public static string BuildTestPrint(ReceiptHeader header, int paperWidthMm, int charWidth, bool compact)
    {
        var previous = HeaderOverride;
        HeaderOverride = header;
        try
        {
            return BuildText(ReceiptTemplateEngine.Load(), paperWidthMm, compact, charWidth).TrimEnd('\n')
                + "\n\nКириллица:\nАБВГДЕЁЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯ\nКыргызча: Салам дүйнө!\n";
        }
        finally
        {
            HeaderOverride = previous;
        }
    }

    /// <summary>2026-12-28: текст для окна предпросмотра — тот же конвейер, что перед отправкой на принтер.</summary>
    public static string PreviewText(string text, int charWidth)
    {
        var previous = ReceiptLayout.WidthOverride;
        ReceiptLayout.WidthOverride = charWidth;
        try
        {
            return ReceiptLineStyle.Strip(ReceiptPrintPipeline.Prepare(text, charWidth));
        }
        finally
        {
            ReceiptLayout.WidthOverride = previous;
        }
    }

    /// <summary>Предпросмотр: то, что уйдёт на принтер (ESC/POS-конвейер), по строкам.</summary>
    public static RenderedReceipt Render(ReceiptTemplate template, int paperWidthMm, bool? compact = null)
    {
        var width = ReceiptPaperProfile.GetCharWidth(paperWidthMm);
        var text = BuildText(template, paperWidthMm, compact);
        var prepared = ReceiptPrintPipeline.Prepare(text, width);
        var lines = new List<RenderedReceiptLine>();
        foreach (var raw in prepared.Split('\n'))
        {
            var clean = ReceiptLineStyle.Parse(raw, out var bold, out var size);
            if (CompactReceipt.TryRequisite(clean, out var label, out var value))
                foreach (var part in CompactReceipt.RequisiteText(label, value, width))
                    lines.Add(new RenderedReceiptLine(part, false, 1));
            else
                lines.Add(new RenderedReceiptLine(clean, bold, size));
        }
        return new RenderedReceipt(width, lines, prepared);
    }
}
