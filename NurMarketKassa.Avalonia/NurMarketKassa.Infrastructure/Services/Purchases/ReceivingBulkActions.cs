using NurMarketKassa.Models;

namespace NurMarketKassa.Services;

/// <summary>
/// 2026-12-25 (сравнение с UMAG, раздел 6, п. 4; решение владельца «новые функции — только модулями Маркетплейса»): массовые действия в обычной приёмке
/// («Закупки → Приём товара») — галочки у строк и для выбранных «задать цену продажи», «задать наценку %», «вернуть прежнюю цену продажи», «ценники выбранным».
/// Входит в модуль-функцию сервера «Закупки» (<see cref="FuncModuleIds.Purchasing"/>): модуль не включён — галочек и панели нет, приёмка как раньше.
/// Для проверки, пока модуль не подключён: переменная среды NURMARKET_BULK_RECEIVING=1 (только у того, кто запускает программу сам).
/// </summary>
public static class ReceivingBulkFeature
{
    /// <summary>Только для тестов: принудительно включить/выключить (null — по модулю сервера).</summary>
    public static bool? ForTests { get; set; }

    public static bool IsAvailable
    {
        get
        {
            if (ForTests is { } forced)
                return forced;
            try
            {
                return Environment.GetEnvironmentVariable("NURMARKET_BULK_RECEIVING") == "1" || FuncModuleAccess.IsOn(FuncModuleIds.Purchasing);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PosLogger.Log($"Массовые действия приёмки: состояние модуля «Закупки» не прочитано ({ex.GetType().Name}) — выключены.", "WARNING");
                return false;
            }
        }
    }
}

/// <summary>2026-12-25: снимок выбранных строк до массового действия — «Отменить» возвращает их как были (тот же снимок, что у Esc в ячейке: <see cref="ReceivingLineVm.CaptureCellState"/>).</summary>
public sealed class ReceivingBulkUndo
{
    internal ReceivingBulkUndo(List<(ReceivingLineVm Line, object State)> items) => Items = items;

    internal List<(ReceivingLineVm Line, object State)> Items { get; }

    public int Count => Items.Count;
}

/// <summary>
/// 2026-12-25: сами массовые действия. Своих расчётов денег здесь нет: каждая строка меняется ровно тем же кодом, что при ручной правке ячейки
/// (<see cref="ReceivingLineVm.SetSaleText"/> — «Цена продажи», <see cref="ReceivingLineVm.MarkupText"/> — «Наценка %»), с теми же проверками
/// (штрихкод вместо цены, предел сервера) и тем же признаком «цена вручную». Строки, где значение не принято, считаются пропущенными.
/// </summary>
public static class ReceivingBulkActions
{
    /// <summary>Сколько строк изменилось и сколько пропущено (значение не подошло этой строке).</summary>
    public readonly record struct Result(int Changed, int Skipped);

    /// <summary>Запомнить строки до действия (для «Отменить»).</summary>
    public static ReceivingBulkUndo Capture(IEnumerable<ReceivingLineVm> lines) =>
        new(lines.Select(l => (l, l.CaptureCellState())).ToList());

    /// <summary>Вернуть строки к снимку.</summary>
    public static void Restore(ReceivingBulkUndo undo)
    {
        foreach (var (line, state) in undo.Items)
            line.RestoreCellState(state);
    }

    /// <summary>2026-12-26 (аудит кассы, п.10): цены сравниваются в деньгах — decimal, округление до 2 знаков (как на сервере). Раньше — double с допуском 1e-9 / 0.005:
    /// 99.995 и 100.00 считались разными (или равными) в зависимости от двоичного представления.</summary>
    internal static bool SamePrice(double a, double b)
    {
        if (double.IsNaN(a) || double.IsNaN(b) || double.IsInfinity(a) || double.IsInfinity(b) || Math.Abs(a) > 1e15 || Math.Abs(b) > 1e15)
            return a.Equals(b);
        return Math.Round((decimal)a, 2, MidpointRounding.AwayFromZero) == Math.Round((decimal)b, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>«Задать цену продажи» — как ввод числа в ячейку «Цена продажи» каждой строки.</summary>
    public static Result SetSalePrice(IEnumerable<ReceivingLineVm> lines, string? text)
    {
        int changed = 0, skipped = 0;
        foreach (var line in lines)
        {
            var before = line.SalePrice;
            line.SetSaleText(text);
            var rejected = line.PriceProblemText.Length > 0 && SamePrice(line.SalePrice, before) && !string.IsNullOrWhiteSpace(text);
            line.CommitText();
            if (rejected || string.IsNullOrWhiteSpace(text))
                skipped++;
            else if (!SamePrice(line.SalePrice, before))
                changed++;
        }
        return new(changed, skipped);
    }

    /// <summary>«Задать наценку %» — как ввод в ячейку «Наценка %»: цена продажи = закупка × (1 + M/100) по правилам округления приёмки. Без цены закупки считать не из чего — строка пропускается.</summary>
    public static Result SetMarkup(IEnumerable<ReceivingLineVm> lines, string? text)
    {
        var valid = !string.IsNullOrWhiteSpace(text) && ProductCsvImporter.TryParseNumber(text, out var markup) && markup >= 0 && !ReceivingLineVm.LooksLikeBarcode(text);
        int changed = 0, skipped = 0;
        foreach (var line in lines)
        {
            if (!valid || line.PurchasePrice <= 0)
            {
                skipped++;
                continue;
            }
            var before = line.SalePrice;
            line.MarkupText = text!;
            line.CommitText();
            if (!SamePrice(line.SalePrice, before))
                changed++;
        }
        return new(changed, skipped);
    }

    /// <summary>У строки есть прежняя цена продажи — цена товара в каталоге до этого прихода (новый товар, упаковка с поштучной продажей — нет).</summary>
    public static bool HasPreviousSale(ReceivingLineVm line) => !line.IsNew && !line.PackSale && line.OriginalSalePrice > 0;

    /// <summary>«Вернуть прежнюю цену продажи» — цену, что была у товара до этого прихода; ввод как в ячейку, поэтому строка становится «вручную» и автонаценка её не трогает.</summary>
    public static Result RestorePreviousSale(IEnumerable<ReceivingLineVm> lines)
    {
        int changed = 0, skipped = 0;
        foreach (var line in lines)
        {
            if (!HasPreviousSale(line))
            {
                skipped++;
                continue;
            }
            if (SamePrice(line.SalePrice, line.OriginalSalePrice))
                continue;
            line.SetSaleText(ReceivingLineVm.FormatPrice(line.OriginalSalePrice));
            line.CommitText();
            if (SamePrice(line.SalePrice, line.OriginalSalePrice))
                changed++;
            else
                skipped++;
        }
        return new(changed, skipped);
    }

    /// <summary>Итог действия для плашки приёмки (5 языков).</summary>
    public static string ResultText(Result r)
    {
        var text = Tr.T($"Цена продажи изменилась у {r.Changed} {Tr.Plural(r.Changed, "товара", "товаров", "товаров")}.",
            $"{r.Changed} товардын сатуу баасы өзгөрдү.",
            $"The sale price changed for {r.Changed} {Tr.PluralEn(r.Changed, "product", "products")}.",
            $"{r.Changed} ürünün satış fiyatı değişti.",
            $"{r.Changed} ta mahsulotning sotuv narxi o'zgardi.");
        if (r.Skipped > 0)
            text += " " + Tr.T($"Пропущено: {r.Skipped} (значение не подошло, нет цены закупки или прежней цены).",
                $"Өткөрүлдү: {r.Skipped} (маани туура келген жок, сатып алуу баасы же мурунку баасы жок).",
                $"Skipped: {r.Skipped} (the value did not fit, or there is no purchase or previous price).",
                $"Atlandı: {r.Skipped} (değer uymadı ya da alış veya önceki fiyat yok).",
                $"O'tkazib yuborildi: {r.Skipped} (qiymat mos kelmadi, xarid yoki avvalgi narx yo'q).");
        return text;
    }
}
