#nullable enable
namespace NurMarketKassa.Services;

/// <summary>Строка готового чека: текст без служебных знаков и её стиль.</summary>
public readonly record struct RenderedReceiptLine(string Text, bool Bold, int Size);

/// <summary>Готовый чек для предпросмотра: ширина в знаках и строки «как напечатает принтер».</summary>
public sealed record RenderedReceipt(int Width, IReadOnlyList<RenderedReceiptLine> Lines, string PrinterText);

/// <summary>2026-11-21 (редактор чека): образец чека для предпросмотра и тест-печати. Собирается НАСТОЯЩИМ построителем чека (CartReceiptTextBuilder)
/// по шаблону-черновику и проходит тот же конвейер подготовки к принтеру (<see cref="ReceiptPrintPipeline"/>), что и печать, — предпросмотр и бумага совпадают.
/// Название магазина, ИНН, адрес, кассир и включённые пункты берутся из настоящих настроек; товары — образец.</summary>
public static class ReceiptSample
{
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
    public static string BuildText(ReceiptTemplate template, int paperWidthMm, bool? compact = null)
    {
        using var draft = ReceiptTemplateEngine.UseDraft(template);
        var previous = ReceiptLayout.WidthOverride;
        var previousStyle = ReceiptStyle.Override;
        ReceiptLayout.WidthOverride = ReceiptPaperProfile.GetCharWidth(paperWidthMm);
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
