using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Printing;

#nullable enable

namespace NurMarketKassa.Services;

/// <summary>Стиль текста на листе A4: размер в пунктах и Ж / К / П (жирный, курсив, подчёркнутый).</summary>
public sealed class A4TextStyle
{
    public double SizePt { get; set; } = 12;
    public bool Bold { get; set; } = true;
    public bool Italic { get; set; }
    public bool Underline { get; set; }
}

/// <summary>2026-10-26: настройки листа A4 окна «Печать штрихкодов и ценников» — как боковая панель «Печать на A4» страницы
/// «Печать штрих-кодов» на сайте NurCRM. Сохраняются в BarcodePrintSettingsStore.</summary>
public sealed class A4SheetOptions
{
    /// <summary>Заголовок листа (адрес и т. п.) — одна строка сверху каждого листа. Пусто — полосы нет.</summary>
    public string Title { get; set; } = "";
    public bool Landscape { get; set; }
    public int Columns { get; set; } = 3;
    public int Rows { get; set; } = 8;
    /// <summary>Высота штрихкода в пикселях экрана (96 на дюйм), вместе с цифрами под ним.</summary>
    public int BarcodeHeightPx { get; set; } = 48;
    public bool ShowBarcode { get; set; } = true;
    public bool ShowName { get; set; } = true;
    public bool ShowPrice { get; set; } = true;
    /// <summary>«Скидка (зачеркнуть старую цену)».</summary>
    public bool ShowDiscount { get; set; }
    public bool ShowPlu { get; set; }
    public bool ShowDescription { get; set; }
    public A4TextStyle Name { get; set; } = new() { SizePt = 12, Bold = true };
    public A4TextStyle Price { get; set; } = new() { SizePt = 16, Bold = true };
    /// <summary>Тонкая пунктирная рамка вокруг каждой этикетки (по ней режут лист).</summary>
    public bool CutLines { get; set; } = true;

    // 2026-11-01 (П-8, из веба): стили старой цены, ПЛУ и описания — как у названия и цены (размер, Ж, К, П). Умолчания веба: старая 12, ПЛУ 12 жирный, описание 10.
    public A4TextStyle OldPrice { get; set; } = new() { SizePt = 12, Bold = false };
    public A4TextStyle Plu { get; set; } = new() { SizePt = 12, Bold = true };
    public A4TextStyle Description { get; set; } = new() { SizePt = 10, Bold = false };

    // 2026-11-01 (П-6): самоклеящаяся бумага. Preset: "" — обычный лист с сеткой (как раньше), "custom" — свой формат (поля ниже),
    // иначе ключ готового формата из A4SheetService.Formats. Нет поля в файле — прежний вид листа.
    public string Preset { get; set; } = "";
    public double MarginTopMm { get; set; } = 10;
    public double MarginLeftMm { get; set; } = 10;
    public double CellWmm { get; set; } = 70;
    public double CellHmm { get; set; } = 37;
    public double PitchXmm { get; set; } = 70;
    public double PitchYmm { get; set; } = 37;
    /// <summary>«Начать с ячейки №» — первый лист пропускает N−1 ячеек (доклеить начатый лист).</summary>
    public int StartCell { get; set; } = 1;
    /// <summary>Сдвиг принтера, мм (подгонка под лист): вправо и вниз.</summary>
    public double OffsetXmm { get; set; }
    public double OffsetYmm { get; set; }

    // 2026-11-27 (владелец, фото листа 3×2 без рамок: «в ценники добавь возможность добавить рамку»): рамка вокруг каждого ценника на листе.
    // Рисуется внутри ячейки (по краю, со сдвигами X/Y вместе с ячейкой); вместо пунктира реза. Нет поля в файле — рамки нет, как раньше.
    public bool Frame { get; set; }
    public double FrameThicknessMm { get; set; } = LabelFrameSpec.DefaultThicknessMm;
    public double FrameRadiusMm { get; set; }
    public bool FrameGray { get; set; }
    public bool FrameDashed { get; set; }

    public A4SheetOptions Clone() => new()
    {
        Title = Title, Landscape = Landscape, Columns = Columns, Rows = Rows, BarcodeHeightPx = BarcodeHeightPx,
        ShowBarcode = ShowBarcode, ShowName = ShowName, ShowPrice = ShowPrice, ShowDiscount = ShowDiscount, ShowPlu = ShowPlu,
        ShowDescription = ShowDescription, CutLines = CutLines,
        Name = new A4TextStyle { SizePt = Name.SizePt, Bold = Name.Bold, Italic = Name.Italic, Underline = Name.Underline },
        Price = new A4TextStyle { SizePt = Price.SizePt, Bold = Price.Bold, Italic = Price.Italic, Underline = Price.Underline },
        OldPrice = new A4TextStyle { SizePt = OldPrice.SizePt, Bold = OldPrice.Bold, Italic = OldPrice.Italic, Underline = OldPrice.Underline },
        Plu = new A4TextStyle { SizePt = Plu.SizePt, Bold = Plu.Bold, Italic = Plu.Italic, Underline = Plu.Underline },
        Description = new A4TextStyle { SizePt = Description.SizePt, Bold = Description.Bold, Italic = Description.Italic, Underline = Description.Underline },
        Preset = Preset, MarginTopMm = MarginTopMm, MarginLeftMm = MarginLeftMm, CellWmm = CellWmm, CellHmm = CellHmm,
        PitchXmm = PitchXmm, PitchYmm = PitchYmm, StartCell = StartCell, OffsetXmm = OffsetXmm, OffsetYmm = OffsetYmm,
        Frame = Frame, FrameThicknessMm = FrameThicknessMm, FrameRadiusMm = FrameRadiusMm, FrameGray = FrameGray, FrameDashed = FrameDashed,
    };

    /// <summary>2026-11-27: внутренний отступ содержимого ячейки, мм — 1,2 как раньше; с рамкой — 2 мм и не меньше толщины рамки с зазором
    /// (фото владельца: название и цена касались линии рамки).</summary>
    public double ContentPadMm => Frame ? Math.Max(2.0, LabelFrameSpec.From(this).KeepOutMm + 0.5) : 1.2;
}

/// <summary>Одна позиция листа A4: данные товара (в PriceTagData цена уже готова — «новая», старая в OldPriceText), копии, ПЛУ, описание.</summary>
public sealed record A4SheetItem(PriceTagData Data, int Copies, string? Plu = null, string? Description = null);

/// <summary>Раскладка листа: размер листа, размер ячейки и верх сетки (мм).</summary>
public readonly record struct SheetGeometry(double PageWmm, double PageHmm, double CellWmm, double CellHmm, double GridTopMm,
    int Columns, int Rows, bool HasHeader, double HeaderHeightMm, double GridLeftMm = A4SheetService.MarginMm, double PitchXmm = 0, double PitchYmm = 0,
    double HeaderTopMm = A4SheetService.MarginMm)
{
    public int PerPage => Columns * Rows;
    /// <summary>Шаг по горизонтали/вертикали между ячейками; 0 — ячейка плюс промежуток обычной сетки.</summary>
    public double StepX => PitchXmm > 0 ? PitchXmm : CellWmm + A4SheetService.GapMm;
    public double StepY => PitchYmm > 0 ? PitchYmm : CellHmm + A4SheetService.GapMm;
}

/// <summary>2026-11-28 (владелец: принтер Epson A4): непечатные поля принтера, мм (слева, сверху, справа, снизу). У Epson при лотке ~3/3/3/14 мм.</summary>
public readonly record struct PrinterMargins(double LeftMm, double TopMm, double RightMm, double BottomMm);

/// <summary>2026-11-01 (П-6): готовый формат листа самоклеящейся бумаги A4. Размеры — по распространённым листам (без промежутков или с
/// типовыми промежутками); у каждого производителя они могут отличаться на доли миллиметра — «сверьте с упаковкой бумаги» или «Свой формат».
/// Список — данные: чтобы добавить формат, допишите строку в <see cref="A4SheetService.Formats"/>.</summary>
public sealed record SheetFormat(string Key, int Columns, int Rows, double CellW, double CellH, double TopMm, double LeftMm, double PitchX, double PitchY)
{
    public int PerSheet => Columns * Rows;
}

/// <summary>2026-10-26: лист A4 с сеткой этикеток «как на сайте» — N в ряд, M рядов, книжная/альбомная, заголовок листа, размеры шрифтов
/// названия и цены, зачёркнутая старая цена, ПЛУ, описание. Штрихкод рисует тот же BarcodeLabelService.DrawLinearBlock, что и этикетки
/// и ценники (EAN/Code 128, целые точки принтера). Один и тот же <see cref="DrawCell"/> рисует предпросмотр и печать.
/// Прежние PriceTagService.PrintBatchA4 / PrintBatchA4CustomTemplate не менялись.</summary>
public static class A4SheetService
{
    public const double MarginMm = 8;
    public const double GapMm = 1.5;
    public const double HeaderMm = 7;
    private const float WorldDpi = 203f; // раскладка считается в точках 203 dpi, как у всех этикеток (BarcodeLabelService.Dpi)

    public const string CustomPreset = "custom";

    private static SheetFormat Full(string key, int cols, int rows, double w, double h) =>
        new(key, cols, rows, w, h, Math.Round((297 - rows * h) / 2, 2), Math.Round((210 - cols * w) / 2, 2), w, h);

    /// <summary>Готовые форматы листов (книжный A4, ячейки впритык). Какие листы у клиентов — заранее неизвестно, список легко расширить.</summary>
    public static readonly IReadOnlyList<SheetFormat> Formats = new[]
    {
        Full("s24", 3, 8, 70, 37),
        Full("s21", 3, 7, 70, 42.3),
        Full("s40", 4, 10, 52.5, 29.7),
        Full("s16", 2, 8, 105, 37.125),
        Full("s14", 2, 7, 105, 297.0 / 7),
        Full("s12", 2, 6, 105, 49.5),
        Full("s8", 2, 4, 105, 74.25),
        Full("s4", 2, 2, 105, 148.5),
        Full("s2", 1, 2, 210, 148.5),
        new SheetFormat("s65", 5, 13, 38.1, 21.2, 10.7, 4.7, 40.6, 21.2),
        new SheetFormat("s48", 4, 12, 45.7, 21.2, 21.3, 9.7, 48.3, 21.2),
    };

    public static SheetFormat? FindFormat(string? key) =>
        string.IsNullOrEmpty(key) ? null : Formats.FirstOrDefault(f => string.Equals(f.Key, key, StringComparison.Ordinal));

    /// <summary>Сколько ячеек первого листа пропустить («Начать с ячейки №»).</summary>
    public static int SkipCells(A4SheetOptions o) => Math.Clamp(o.StartCell - 1, 0, Math.Max(GetGeometry(o).PerPage - 1, 0));

    /// <param name="printable">2026-11-28 (принтер Epson A4: снизу непечатное поле 14 мм): поля принтера. Обычная сетка (не готовый формат и не «Свой»)
    /// отступает от края не меньше поля принтера + 0,5 мм — ряды и столбцы ужимаются в печатную область, нижний ряд не уходит в поле. Поля не больше 7,5 мм
    /// (почти все принтеры) или null — раскладка прежняя. Готовые форматы и «Свой» привязаны к вырубке бумаги и не двигаются (см. <see cref="CellsOutsidePrintable"/>).</param>
    public static SheetGeometry GetGeometry(A4SheetOptions o, PrinterMargins? printable = null)
    {
        var offX = Math.Clamp(o.OffsetXmm, -10, 10);
        var offY = Math.Clamp(o.OffsetYmm, -10, 10);
        if (FindFormat(o.Preset) is { } fmt)
            return new SheetGeometry(210, 297, fmt.CellW, fmt.CellH, fmt.TopMm + offY, fmt.Columns, fmt.Rows, false, 0, fmt.LeftMm + offX, fmt.PitchX, fmt.PitchY);
        if (o.Preset == CustomPreset)
        {
            var cw = Math.Clamp(o.CellWmm, 5, 297);
            var ch = Math.Clamp(o.CellHmm, 5, 297);
            var pw = o.Landscape ? 297 : 210;
            var ph = o.Landscape ? 210 : 297;
            var left = Math.Clamp(o.MarginLeftMm, 0, 100) + offX;
            var top = Math.Clamp(o.MarginTopMm, 0, 100) + offY;
            var px = Math.Clamp(o.PitchXmm, 5, 297);
            var py = Math.Clamp(o.PitchYmm, 5, 297);
            // 2026-11-27 (фото владельца: поле 10 мм + 3 ячейки по 70 мм на листе 210 мм — третий столбец уходил за край и резался): ячейки, которые не
            // помещаются на лист целиком, не печатаются (в окне предупреждение — CustomGridOverflows); сетка сдвигом не «чинится», чтобы не разъехаться с вырубкой.
            var colsFit = left + cw > pw + FitTolMm ? 1 : 1 + (int)Math.Floor((pw + FitTolMm - left - cw) / px);
            var rowsFit = top + ch > ph + FitTolMm ? 1 : 1 + (int)Math.Floor((ph + FitTolMm - top - ch) / py);
            return new SheetGeometry(pw, ph, cw, ch, top, Math.Min(Math.Clamp(o.Columns, 1, 10), Math.Max(colsFit, 1)),
                Math.Min(Math.Clamp(o.Rows, 1, 30), Math.Max(rowsFit, 1)), false, 0, left, px, py);
        }
        var landscape = o.Landscape;
        var pageW = landscape ? 297.0 : 210.0;
        var pageH = landscape ? 210.0 : 297.0;
        var cols = Math.Clamp(o.Columns, 1, 10);
        var rows = Math.Clamp(o.Rows, 1, 30);
        var hasHeader = !string.IsNullOrWhiteSpace(o.Title);
        var headerH = hasHeader ? HeaderMm : 0;
        var pm = printable ?? default;
        double M(double printer) => Math.Max(MarginMm, double.IsFinite(printer) && printer > 0 ? Math.Min(printer, 40) + 0.5 : 0);
        var (mL, mT, mR, mB) = (M(pm.LeftMm), M(pm.TopMm), M(pm.RightMm), M(pm.BottomMm));
        var usableW = pageW - mL - mR;
        var usableH = pageH - mT - mB - headerH;
        var cellW = Math.Max((usableW - GapMm * (cols - 1)) / cols, 5);
        var cellH = Math.Max((usableH - GapMm * (rows - 1)) / rows, 5);
        return new SheetGeometry(pageW, pageH, cellW, cellH, mT + headerH + offY, cols, rows, hasHeader, headerH, mL + offX, HeaderTopMm: mT);
    }

    /// <summary>2026-11-28: заходят ли ячейки листа (готовый формат, «Свой» или сдвиг) в непечатное поле принтера — там часть этикетки не напечатается.</summary>
    public static bool CellsOutsidePrintable(SheetGeometry geo, PrinterMargins? printable)
    {
        if (printable is not { } pm)
            return false;
        const double tol = 0.3;
        var left = geo.GridLeftMm;
        var top = geo.GridTopMm;
        var right = geo.GridLeftMm + (geo.Columns - 1) * geo.StepX + geo.CellWmm;
        var bottom = geo.GridTopMm + (geo.Rows - 1) * geo.StepY + geo.CellHmm;
        return left < pm.LeftMm - tol || top < pm.TopMm - tol || right > geo.PageWmm - pm.RightMm + tol || bottom > geo.PageHmm - pm.BottomMm + tol;
    }

    /// <summary>2026-11-28: поля принтера из параметров страницы задания (сотые доли дюйма → мм); не прочитались — null.</summary>
    public static PrinterMargins? MarginsOf(PageSettings ps)
    {
        try
        {
            var area = ps.PrintableArea; // уже в ориентации страницы (при альбомной .NET меняет оси местами)
            var paper = ps.PaperSize; // всегда книжная
            double w = paper.Width, h = paper.Height, l = area.Left, t = area.Top, aw = area.Width, ah = area.Height;
            if (ps.Landscape)
                (w, h) = (h, w);
            const double k = 0.254;
            return new PrinterMargins(l * k, t * k, Math.Max(0, (w - l - aw) * k), Math.Max(0, (h - t - ah) * k));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"A4 sheet: printer margins not read: {ex.GetType().Name}", "WARNING");
            return null;
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, PrinterMargins?> MarginsCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>2026-11-28: поля принтера для листа A4 (для предпросмотра — тот же расчёт, что при печати). Медленно (драйвер) — вызывать не в окне, результат помнится.</summary>
    public static PrinterMargins? ReadPrinterMargins(string? printerName, bool landscape)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(printerName))
            return null;
        return MarginsCache.GetOrAdd(printerName + "|" + landscape, _ =>
        {
            try
            {
                using var doc = new PrintDocument();
                doc.PrinterSettings.PrinterName = printerName;
                if (!doc.PrinterSettings.IsValid)
                    return null;
                doc.DefaultPageSettings.PaperSize = ResolveA4Paper(doc, 827, 1169);
                doc.DefaultPageSettings.Landscape = landscape;
                return MarginsOf(doc.DefaultPageSettings);
            }
            catch (Exception ex)
            {
                PosLogger.Log($"A4 sheet: printer margins not read: {ex.GetType().Name}", "WARNING");
                return null;
            }
        });
    }

    private const double FitTolMm = 0.5;

    /// <summary>2026-11-27: «Свой формат» — заданные колонки/строки не помещаются на лист целиком (лишние не печатаются).</summary>
    public static bool CustomGridOverflows(A4SheetOptions o)
    {
        if (o.Preset != CustomPreset)
            return false;
        var g = GetGeometry(o);
        return g.Columns < Math.Clamp(o.Columns, 1, 10) || g.Rows < Math.Clamp(o.Rows, 1, 30);
    }

    /// <summary>2026-11-27: какие стороны рамки рисует ячейка <paramref name="slot"/> листа. Без промежутка между ячейками общую границу рисует одна
    /// (сосед справа/снизу есть — свою правую/нижнюю сторону не рисуем), иначе внутренние линии вдвое толще внешних.</summary>
    internal static FrameSides FrameSidesFor(SheetGeometry geo, int slot, int firstLabel, int labelCount)
    {
        var sides = FrameSides.All;
        var idx = firstLabel + slot;
        if (geo.StepX <= geo.CellWmm + 0.05 && slot % geo.Columns < geo.Columns - 1 && idx + 1 < labelCount)
            sides &= ~FrameSides.Right;
        if (geo.StepY <= geo.CellHmm + 0.05 && slot / geo.Columns < geo.Rows - 1 && idx + geo.Columns < labelCount)
            sides &= ~FrameSides.Bottom;
        return sides;
    }

    /// <summary>2026-11-27: автоподбор шрифта ценника — масштаб названия (с ПЛУ и описанием) и цены (со старой ценой и значком).</summary>
    internal readonly record struct FitScales(double Name, double Price);

    /// <summary>2026-11-27: автоподбор шрифта ценника. Название — до <see cref="MaxNameLines"/> строк целиком, цена в ширину, всё вместе по высоте ячейки.
    /// Сначала уменьшается только название (до 55 %, цена как задал владелец); не помогло — уменьшаются оба (не меньше 40 %). Шрифт, который помещается,
    /// не трогаем.</summary>
    internal const int MaxNameLines = 3;
    /// <summary>Минимальная высота штрихкода с цифрами при автоподборе, мм (меньше сканер читает плохо).</summary>
    internal const double MinBarMm = 8;
    internal const double MinFitScale = 0.4;
    private const double NameOnlyFloor = 0.55;

    internal static FitScales FitScale(Func<double, double, bool> fits)
    {
        for (var kn = 1.0; kn >= NameOnlyFloor - 1e-9; kn *= 0.95)
            if (fits(kn, 1))
                return new FitScales(kn, 1);
        var s = 0.95;
        while (s > MinFitScale && !fits(Math.Max(NameOnlyFloor * s, 0.3), s))
            s *= 0.95;
        s = Math.Max(s, MinFitScale);
        return new FitScales(Math.Max(NameOnlyFloor * s, 0.3), s);
    }

    /// <summary>Каждая копия — отдельная этикетка в сетке.</summary>
    public static List<A4SheetItem> Expand(IReadOnlyList<A4SheetItem> items)
    {
        var list = new List<A4SheetItem>();
        foreach (var it in items)
            for (var i = 0; i < Math.Clamp(it.Copies, 1, 99); i++)
                list.Add(it);
        return list;
    }

    public static int LabelCount(IReadOnlyList<A4SheetItem> items) => items.Sum(i => Math.Clamp(i.Copies, 1, 99));

    public static int PageCount(int labels, A4SheetOptions o)
    {
        if (labels == 0)
            return 0;
        var per = GetGeometry(o).PerPage;
        return (labels + SkipCells(o) + per - 1) / per; // 2026-11-01 (П-6): пропущенные ячейки первого листа занимают место
    }

    private static float Px(double mm) => (float)(mm / 25.4 * WorldDpi);

    private static Font MakeFont(A4TextStyle s, double scale = 1, bool strike = false)
    {
        var style = FontStyle.Regular;
        if (s.Bold) style |= FontStyle.Bold;
        if (s.Italic) style |= FontStyle.Italic;
        if (s.Underline) style |= FontStyle.Underline;
        if (strike) style |= FontStyle.Strikeout;
        var px = (float)Math.Max(Math.Clamp(s.SizePt, 4, 96) * scale * WorldDpi / 72.0, 4);
        return new Font("Arial", px, style, GraphicsUnit.Pixel);
    }

    /// <summary>2026-11-27: во сколько раз уменьшить шрифты ценника, чтобы он вместился в ячейку (1 — вмещается как есть). GDI+.</summary>
    internal static FitScales FitCellScale(A4SheetItem it, A4SheetOptions o, double cellWmm, double cellHmm)
    {
        var W = Px(cellWmm);
        var H = Px(cellHmm);
        var pad = Px(o.ContentPadMm);
        var innerW = Math.Max(W - 2 * pad, 4);
        var innerH = Math.Max(H - 2 * pad, 4);
        var gap = Px(0.8);
        using var scratch = new Bitmap(1, 1);
        using var mg = Graphics.FromImage(scratch);
        mg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        using var single = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
        using var wrapAll = new StringFormat { Alignment = StringAlignment.Center };
        var data = it.Data;
        var showName = o.ShowName && !string.IsNullOrWhiteSpace(data.ProductName);
        var code = data.Barcode?.Trim();
        var showBar = o.ShowBarcode && !string.IsNullOrWhiteSpace(code);
        var pluText = o.ShowPlu && !string.IsNullOrWhiteSpace(it.Plu) ? Tr.T("ПЛУ", "ПЛУ", "PLU", "PLU", "PLU") + " " + it.Plu!.Trim() : null;
        var desc = o.ShowDescription && !string.IsNullOrWhiteSpace(it.Description) ? it.Description!.Trim() : null;
        var showPrice = o.ShowPrice && !string.IsNullOrWhiteSpace(data.PriceText);
        var oldText = showPrice && o.ShowDiscount && !string.IsNullOrWhiteSpace(data.OldPriceText) ? data.OldPriceText : null;
        var gap0 = gap;
        var blocks0 = (showName ? 1 : 0) + (showBar ? 1 : 0) + (pluText != null ? 1 : 0) + (desc != null ? 1 : 0) + (showPrice ? 1 : 0);
        bool Fits(double kn, double kp)
        {
            using var nf = MakeFont(o.Name, kn);
            using var pf = MakeFont(o.Price, kp);
            using var of = MakeFont(o.OldPrice ?? new A4TextStyle { SizePt = 12, Bold = false }, kp, strike: true);
            using var plf = MakeFont(o.Plu ?? new A4TextStyle { SizePt = 12, Bold = true }, kn);
            using var df = MakeFont(o.Description ?? new A4TextStyle { SizePt = 10, Bold = false }, kn);
            float h = 0;
            if (showName)
            {
                var sz = mg.MeasureString(data.ProductName, nf, (int)innerW, wrapAll);
                if (sz.Height > nf.GetHeight(mg) * (MaxNameLines + 0.05f))
                    return false;
                h += sz.Height + 1;
            }
            if (pluText != null)
            {
                var m = mg.MeasureString(pluText, plf, 100000, single);
                if (m.Width > innerW)
                    return false;
                h += m.Height;
            }
            if (desc != null)
                h += Math.Min(mg.MeasureString(desc, df, (int)innerW, wrapAll).Height, df.GetHeight(mg) * 2.05f) + 1;
            if (showPrice)
            {
                var m = mg.MeasureString(data.PriceText, pf, 100000, single);
                if (m.Width > innerW)
                    return false;
                h += m.Height;
                if (oldText != null)
                {
                    var mo = mg.MeasureString(oldText, of, 100000, single);
                    if (mo.Width > innerW * 0.6f)
                        return false;
                    h += mo.Height;
                }
            }
            var bar = showBar ? Math.Min(Px(LabelAutoLayout.PxToMm(Math.Clamp(o.BarcodeHeightPx, 8, 300))), Px(MinBarMm)) : 0f;
            return h + bar + gap0 * Math.Max(blocks0 - 1, 0) <= innerH + 0.5f;
        }
        return FitScale(Fits);
    }

    /// <summary>Рисует одну этикетку в мировых координатах g (точки 203 dpi, начало — левый верхний угол ячейки).</summary>
    public static void DrawCell(Graphics g, A4SheetItem it, A4SheetOptions o, double cellWmm, double cellHmm, FrameSides sides = FrameSides.All)
    {
        var W = Px(cellWmm);
        var H = Px(cellHmm);
        var pad = Px(o.ContentPadMm); // 2026-11-27: с рамкой текст и штрихкод не касаются её
        var innerW = Math.Max(W - 2 * pad, 4);
        var innerH = Math.Max(H - 2 * pad, 4);
        var gap = Px(0.8);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        // Размеры текста считаются на «чистой» поверхности без масштаба: MeasureString на g учитывает ScaleTransform (на 600 dpi принтера высота цены
        // выходила втрое больше, и цена уезжала за край этикетки).
        using var scratch = new Bitmap(1, 1);
        using var mg = Graphics.FromImage(scratch);
        mg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;

        if (o.Frame)
            LabelFrameSpec.From(o).DrawGdi(g, W, H, sides); // 2026-11-27: рамка ценника — внутри ячейки, вместо пунктира реза
        else if (o.CutLines)
        {
            using var pen = new Pen(Color.FromArgb(170, 170, 170), 1f) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(pen, 0.5f, 0.5f, W - 1, H - 1);
        }

        using var center = new StringFormat(StringFormatFlags.LineLimit) { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisWord };
        // Одна строка (цена, ПЛУ): без LineLimit — иначе при высоте ровно в строку GDI+ на некоторых разрешениях (600 dpi принтера) ничего не рисует.
        using var single = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
        var data = it.Data;

        // Блоки сверху вниз: название, штрихкод, ПЛУ, описание, цена (старая зачёркнутая — над новой).
        var badgeText = o.ShowDiscount && !string.IsNullOrWhiteSpace(data.DiscountText) ? data.DiscountText!.Trim() : null;

        var showName = o.ShowName && !string.IsNullOrWhiteSpace(data.ProductName);
        var code = data.Barcode?.Trim();
        var showBar = o.ShowBarcode && !string.IsNullOrWhiteSpace(code);
        var pluText = o.ShowPlu && !string.IsNullOrWhiteSpace(it.Plu) ? Tr.T("ПЛУ", "ПЛУ", "PLU", "PLU", "PLU") + " " + it.Plu!.Trim() : null;
        var desc = o.ShowDescription && !string.IsNullOrWhiteSpace(it.Description) ? it.Description!.Trim() : null;
        var showPrice = o.ShowPrice && !string.IsNullOrWhiteSpace(data.PriceText);
        var oldText = showPrice && o.ShowDiscount && !string.IsNullOrWhiteSpace(data.OldPriceText) ? data.OldPriceText : null;

        // 2026-11-27: автоподбор шрифта (см. FitScale) — название целиком (до 3 строк), цена не обрезается, всё вмещается в ячейку по высоте.
        using var wrapAll = new StringFormat { Alignment = StringAlignment.Center };
        var k = FitCellScale(it, o, cellWmm, cellHmm);
        using var nameFont = MakeFont(o.Name, k.Name);
        using var priceFont = MakeFont(o.Price, k.Price);
        using var oldFont = MakeFont(o.OldPrice ?? new A4TextStyle { SizePt = 12, Bold = false }, k.Price, strike: true); // 2026-11-01 (П-8): стиль старой цены, ПЛУ и описания — из настроек листа
        using var smallBold = MakeFont(o.Plu ?? new A4TextStyle { SizePt = 12, Bold = true }, k.Name);
        using var descFont = MakeFont(o.Description ?? new A4TextStyle { SizePt = 10, Bold = false }, k.Name);
        using var badgeFont = MakeFont(new A4TextStyle { SizePt = 9, Bold = true }, k.Price);

        var hName = 0f; var hPlu = 0f; var hDesc = 0f; var hPrice = 0f; var hOld = 0f;
        if (showName)
        {
            var line = nameFont.GetHeight(mg);
            var sz = mg.MeasureString(data.ProductName, nameFont, (int)innerW, wrapAll);
            hName = Math.Min(sz.Height, line * (MaxNameLines + 0.05f)) + 1;
        }
        if (pluText != null) hPlu = mg.MeasureString(pluText, smallBold, (int)innerW, single).Height;
        if (desc != null)
        {
            var line = descFont.GetHeight(mg);
            hDesc = Math.Min(mg.MeasureString(desc, descFont, (int)innerW, wrapAll).Height, line * 2.05f) + 1;
        }
        if (showPrice)
        {
            hPrice = mg.MeasureString(data.PriceText, priceFont, (int)innerW, single).Height;
            if (oldText != null) hOld = mg.MeasureString(oldText, oldFont, (int)innerW, single).Height;
        }

        var blocks = (showName ? 1 : 0) + (showBar ? 1 : 0) + (pluText != null ? 1 : 0) + (desc != null ? 1 : 0) + (showPrice ? 1 : 0);
        var gaps = gap * Math.Max(blocks - 1, 0);
        var others = hName + hPlu + hDesc + hPrice + hOld;
        var hBar = 0f;
        if (showBar)
        {
            var wanted = Px(LabelAutoLayout.PxToMm(Math.Clamp(o.BarcodeHeightPx, 8, 300)));
            var room = innerH - others - gaps;
            hBar = Math.Min(wanted, Math.Max(room, Px(5)));
        }
        var total = others + hBar + gaps;
        var y = pad + Math.Max(0, (innerH - total) / 2f);

        if (showName)
        {
            g.DrawString(data.ProductName, nameFont, Brushes.Black, new RectangleF(pad, y, innerW, hName), center);
            y += hName + gap;
        }
        if (showBar)
        {
            var rect = new RectangleF(pad, y, innerW, hBar);
            var digitsH = Math.Min(rect.Height * 0.28f, 30f); // 2026-11-27: цифры под штрихами были мелкие (≈1,6 мм), стали ≈3 мм
            BarcodeLabelService.DrawLinearBlock(g, rect, new RectangleF(0, 0, W, H), code, LabelBarcodeFormat.Auto, 2,
                digitsH, Math.Clamp(digitsH * 0.62f, 6f, 18f));
            y += hBar + gap;
        }
        if (pluText != null)
        {
            g.DrawString(pluText, smallBold, Brushes.Black, new RectangleF(pad, y, innerW, hPlu + 1), single);
            y += hPlu + gap;
        }
        if (desc != null)
        {
            using var gray = new SolidBrush(Color.FromArgb(90, 90, 90));
            g.DrawString(desc, descFont, gray, new RectangleF(pad, y, innerW, hDesc), center);
            y += hDesc + gap;
        }
        if (showPrice)
        {
            if (oldText != null)
            {
                using var gray = new SolidBrush(Color.FromArgb(90, 90, 90));
                // 2026-11-01 (П-8): значок «−N%» — чёрная плашка с белым текстом справа в строке старой цены; рисуется картинкой, поэтому печатается всегда.
                var badgeW = 0f;
                if (badgeText != null)
                {
                    var bs = mg.MeasureString(badgeText, badgeFont);
                    badgeW = Math.Min(bs.Width + Px(1.6f), innerW * 0.45f);
                    var bh = Math.Min(Math.Max(bs.Height, hOld), hOld + Px(1));
                    var br = new RectangleF(pad + innerW - badgeW, y, badgeW, bh);
                    g.FillRectangle(Brushes.Black, br);
                    using var badgeFmt = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(badgeText, badgeFont, Brushes.White, br, badgeFmt);
                    badgeW += Px(1);
                }
                g.DrawString(oldText, oldFont, gray, new RectangleF(pad, y, innerW - badgeW, hOld + 1), single);
                y += hOld;
            }
            g.DrawString(data.PriceText, priceFont, Brushes.Black, new RectangleF(pad, y, innerW, hPrice + 1), single);
        }
    }

    /// <summary>Картинка одной этикетки в разрешении <paramref name="dpi"/> (для печати на принтере).</summary>
    internal static Bitmap RenderCell(A4SheetItem it, A4SheetOptions o, SheetGeometry geo, int dpi, FrameSides sides = FrameSides.All)
    {
        var bmp = new Bitmap(Math.Max((int)Math.Round(geo.CellWmm / 25.4 * dpi), 10), Math.Max((int)Math.Round(geo.CellHmm / 25.4 * dpi), 10));
        BarcodeLabelService.PinTextDpi(bmp); // 2026-11-08: цифры под штрихкодом (шрифт в пунктах) не зависят от масштаба экрана
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.White);
        g.ScaleTransform(dpi / WorldDpi, dpi / WorldDpi);
        DrawCell(g, it, o, geo.CellWmm, geo.CellHmm, sides);
        return bmp;
    }

    private static void DrawHeader(Graphics g, string title, double widthMm)
    {
        using var font = MakeFont(new A4TextStyle { SizePt = 11, Bold = true });
        using var f = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        g.DrawString(title.Trim(), font, Brushes.Black, new RectangleF(0, 0, Px(widthMm), Px(HeaderMm)), f);
    }

    /// <summary>Предпросмотр одного листа (номер с нуля) — целая страница в разрешении <paramref name="dpi"/>.</summary>
    public static Bitmap RenderPage(IReadOnlyList<A4SheetItem> expanded, int pageIndex, A4SheetOptions o, int dpi = 110, PrinterMargins? printable = null)
    {
        var geo = GetGeometry(o, printable); // 2026-11-28: с полями выбранного принтера — как при печати
        var bmp = new Bitmap((int)Math.Round(geo.PageWmm / 25.4 * dpi), (int)Math.Round(geo.PageHmm / 25.4 * dpi));
        BarcodeLabelService.PinTextDpi(bmp); // 2026-11-08: предпросмотр = печать при любом масштабе экрана
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.White);
        var scale = dpi / WorldDpi;
        if (geo.HasHeader)
        {
            var state = g.Save();
            g.ScaleTransform(scale, scale);
            g.TranslateTransform(Px(geo.GridLeftMm), Px(geo.HeaderTopMm));
            DrawHeader(g, o.Title, geo.PageWmm - 2 * MarginMm);
            g.Restore(state);
        }
        var skip = SkipCells(o);
        var start = Math.Max(pageIndex, 0) * geo.PerPage - skip;
        for (var i = 0; i < geo.PerPage && start + i < expanded.Count; i++)
        {
            var col = i % geo.Columns;
            var row = i / geo.Columns;
            var state = g.Save();
            g.ScaleTransform(scale, scale);
            g.TranslateTransform(Px(geo.GridLeftMm + col * geo.StepX), Px(geo.GridTopMm + row * geo.StepY));
            if (start + i < 0)
            {
                // 2026-11-01 (П-6): пропущенная ячейка («Начать с ячейки №») — серый пунктир, на печать не идёт.
                using var skipPen = new Pen(Color.FromArgb(190, 190, 190), 1f) { DashStyle = DashStyle.Dash };
                g.DrawRectangle(skipPen, 0.5f, 0.5f, Px(geo.CellWmm) - 1, Px(geo.CellHmm) - 1);
            }
            else
                DrawCell(g, expanded[start + i], o, geo.CellWmm, geo.CellHmm, FrameSidesFor(geo, i, start, expanded.Count));
            g.Restore(state);
        }
        return bmp;
    }

    /// <summary>Документ печати листов A4 (спулер Windows). Каждая этикетка рисуется картинкой в разрешении принтера и кладётся точка-в-точку
    /// (как у PriceTagService.CreateA4GridDocument). Вынесен отдельно, чтобы стенд прогнал ровно этот путь в картинку без настоящей печати.
    /// <paramref name="printerName"/> пустое — принтер по умолчанию (только для проверки).</summary>
    public static PrintDocument? CreateDocument(IReadOnlyList<A4SheetItem> items, A4SheetOptions o, string? printerName)
    {
        var expanded = Expand(items);
        if (expanded.Count == 0)
            return null;
        var geo = GetGeometry(o);
        var pageIndex = 0;
        var doc = new PrintDocument();
        if (!string.IsNullOrWhiteSpace(printerName))
            doc.PrinterSettings.PrinterName = printerName;
        doc.DefaultPageSettings.PaperSize = ResolveA4Paper(doc, 827, 1169);
        doc.DefaultPageSettings.Landscape = o.Landscape && FindFormat(o.Preset) is null;
        doc.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
        var skip = SkipCells(o);
        var marginsRead = false;
        (float X, float Y) hard = default;
        doc.PrintPage += (_, e) =>
        {
            var g = e.Graphics!;
            var dpi = BarcodeLabelService.RenderDpiFor(g.DpiX);
            if (!marginsRead)
            {
                // 2026-11-28 (Epson A4: снизу непечатное поле 14 мм — нижний ряд обычной сетки срезался): поля принтера — один раз на задание; обычная сетка
                // ужимается в печатную область (число ячеек на листе то же — нумерация листов не меняется). Готовые форматы и «Свой» — как раньше.
                marginsRead = true;
                hard = BarcodeLabelService.HardMargins(e); // 2026-11-08: ячейки от края листа (вырубка самоклеящейся бумаги), а не от печатной области
                if (MarginsOf(e.PageSettings) is { } pm)
                {
                    var fitted = GetGeometry(o, pm);
                    if (fitted.PerPage == geo.PerPage)
                        geo = fitted;
                    if (CellsOutsidePrintable(geo, pm))
                        PosLogger.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "A4 sheet: cells reach the printer's unprintable margins (L{0:0.#} T{1:0.#} R{2:0.#} B{3:0.#} mm) — edge labels may be cut.",
                            pm.LeftMm, pm.TopMm, pm.RightMm, pm.BottomMm), "WARNING");
                }
            }
            var (hx, hy) = hard;
            if (geo.HasHeader)
            {
                var hw = geo.PageWmm - 2 * MarginMm;
                using var hb = new Bitmap(Math.Max((int)Math.Round(hw / 25.4 * dpi), 10), Math.Max((int)Math.Round(HeaderMm / 25.4 * dpi), 10));
                using (var hg = Graphics.FromImage(hb))
                {
                    hg.Clear(Color.White);
                    hg.ScaleTransform(dpi / WorldDpi, dpi / WorldDpi);
                    DrawHeader(hg, o.Title, hw);
                }
                BarcodeLabelService.DrawOnPrinterPage(g, hb, geo.GridLeftMm, geo.HeaderTopMm, dpi, hx, hy);
            }
            var start = pageIndex * geo.PerPage - skip; // 2026-11-01 (П-6): «Начать с ячейки №» — первые ячейки первого листа пустые
            for (var i = 0; i < geo.PerPage && start + i < expanded.Count; i++)
            {
                if (start + i < 0)
                    continue;
                var col = i % geo.Columns;
                var row = i / geo.Columns;
                using var cell = RenderCell(expanded[start + i], o, geo, dpi, FrameSidesFor(geo, i, start, expanded.Count));
                BarcodeLabelService.DrawOnPrinterPage(g, cell, geo.GridLeftMm + col * geo.StepX, geo.GridTopMm + row * geo.StepY, dpi, hx, hy);
            }
            pageIndex++;
            e.HasMorePages = pageIndex * geo.PerPage - skip < expanded.Count;
        };
        return doc;
    }

    /// <summary>2026-11-01 (проверка массовой печати, С-10): настоящий формат A4 из списка бумаги принтера (PaperKind.A4); если драйвер его не
    /// отдаёт — прежний свой размер A4 в сотых долях дюйма. Свой размер часть драйверов не принимает и берёт Letter.</summary>
    internal static PaperSize ResolveA4Paper(PrintDocument doc, int widthHundredthInch, int heightHundredthInch)
    {
        try
        {
            foreach (PaperSize size in doc.PrinterSettings.PaperSizes)
                if (size.Kind == PaperKind.A4)
                    return size;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"A4 paper size list not read: {ex.GetType().Name}", "WARNING");
        }
        return new PaperSize("A4", widthHundredthInch, heightHundredthInch);
    }

    /// <summary>Linux/macOS: листы в PDF и на очередь CUPS (<c>CUPS:имя</c>). На Android A4-принтера нет — Failed.</summary>
    private static LabelPrintResult PrintViaCups(IReadOnlyList<A4SheetItem> items, A4SheetOptions o, string printerName)
    {
        try
        {
            if (!CupsPrintService.IsAvailable)
                return LabelPrintResult.Failed;
            if (Expand(items).Count == 0)
                return LabelPrintResult.Failed;
            var pdf = A4SheetSkia.CreatePdf(items, o);
            return CupsPrintService.PrintPdf(printerName, pdf, 1, "NurCRM labels");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"A4 sheet print (CUPS) failed: {ex}", "ERROR");
            return LabelPrintResult.Failed;
        }
    }

    /// <summary>Печать листов на выбранный принтер Windows.</summary>
    public static LabelPrintResult Print(IReadOnlyList<A4SheetItem> items, A4SheetOptions o, string printerName)
    {
        // 2026-11-06 (В18, АЛ-5): на Linux/macOS — PDF листов (Skia) и печать через CUPS (lp); спулера Windows и System.Drawing там нет.
        if (!OperatingSystem.IsWindows())
            return PrintViaCups(items, o, printerName);
        try
        {
            if (!RawPrinterHelper.GetInstalledPrinterNames().Any(p => string.Equals(p, printerName, StringComparison.OrdinalIgnoreCase)))
            {
                PosLogger.Log($"A4 sheet print: printer not found '{printerName}'", "WARNING");
                return LabelPrintResult.PrinterNotFound;
            }
            using var doc = CreateDocument(items, o, printerName);
            if (doc is null)
                return LabelPrintResult.Failed;
            doc.Print();
            return LabelPrintResult.Success;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"A4 sheet print failed: {ex}", "ERROR");
            return LabelPrintResult.Failed;
        }
    }
}
