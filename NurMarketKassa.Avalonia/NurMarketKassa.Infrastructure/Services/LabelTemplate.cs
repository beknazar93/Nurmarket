namespace NurMarketKassa.Services;

/// <summary>Ручной выбор формата штрих-кода в редакторе этикеток. <see cref="Auto"/> — старое
/// поведение по умолчанию: формат определяется автоматически по длине кода
/// (см. BarcodeLabelService.DetectFormat).</summary>
public enum LabelBarcodeFormat { Auto = 0, Ean13 = 1, Code128 = 2, QrCode = 3 }

/// <summary>Позиция и размер одного элемента этикетки, в миллиметрах от левого верхнего угла.</summary>
public class LabelElementLayout
{
    public double XMm { get; set; }
    public double YMm { get; set; }
    public double WidthMm { get; set; }
    public double HeightMm { get; set; }

    /// <summary>Необязательные элементы (артикул/единица/магазин) по умолчанию выключены —
    /// показываются на этикетке и в редакторе только когда пользователь включит их.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Переопределение шрифта для этого конкретного элемента (2026-09-06, панель
    /// свойств по выбранному элементу). null — наследовать общий LabelTemplate.FontFamily,
    /// как было раньше единственным способом задать шрифт.</summary>
    public string? FontFamily { get; set; }

    /// <summary>null — наследовать общий LabelTemplate.FontSizePx.</summary>
    public double? FontSizePx { get; set; }

    // 2026-11-21 («Редактор ценников»): оформление текста элемента. Поля нет в старом файле — null/0 = вид прежний.
    /// <summary>Жирность: null — как раньше (цена и «Размер и цвет» жирные, остальное обычное).</summary>
    public bool? Bold { get; set; }

    public bool? Italic { get; set; }

    /// <summary>Выравнивание текста в блоке: 0 — слева, 1 — по центру, 2 — справа; null — по центру, как раньше.</summary>
    public int? Align { get; set; }

    /// <summary>Поворот блока по часовой: 0, 90, 180, 270. Рамка (X, Y, ширина, высота) — то, что видно на этикетке; текст внутри повёрнут.</summary>
    public int Rotation { get; set; }
}

/// <summary>Редактируемый пользователем шаблон этикетки: размер этикетки и раскладка элементов.</summary>
public sealed class LabelTemplate
{
    public double WidthMm { get; set; } = 40;
    public double HeightMm { get; set; } = 30;

    /// <summary>Шрифт всех текстовых элементов этикетки (штрих-код печатается моноширинным
    /// Consolas отдельно от этого выбора — см. BarcodeLabelService.DrawBarcodeElement).</summary>
    public string FontFamily { get; set; } = "Arial";

    /// <summary>Ручной размер шрифта в пикселях для всех текстовых элементов, кроме цифр под
    /// штрих-кодом (2026-09-05, по просьбе пользователя: "добавить возможность менять шрифт по
    /// пикселям"). 0 — старое поведение по умолчанию: размер подбирается автоматически под
    /// высоту блока (см. BarcodeLabelService.DrawTextElement). Ширина блока по-прежнему
    /// подрезает слишком крупный ручной размер — текст никогда не обрезается вместо уменьшения.</summary>
    public double FontSizePx { get; set; }

    public LabelElementLayout Barcode { get; set; } = new() { XMm = 2, YMm = 1, WidthMm = 36, HeightMm = 16 };
    public LabelElementLayout ProductName { get; set; } = new() { XMm = 2, YMm = 18, WidthMm = 36, HeightMm = 6 };
    public LabelElementLayout Price { get; set; } = new() { XMm = 2, YMm = 24.5, WidthMm = 36, HeightMm = 5 };

    // Необязательные элементы — выключены по умолчанию, чтобы не менять вид уже
    // существующих у пользователей шаблонов после обновления.
    public LabelElementLayout Sku { get; set; } = new() { XMm = 2, YMm = 0, WidthMm = 17, HeightMm = 3, Enabled = false };
    public LabelElementLayout Unit { get; set; } = new() { XMm = 21, YMm = 0, WidthMm = 17, HeightMm = 3, Enabled = false };
    public LabelElementLayout StoreName { get; set; } = new() { XMm = 2, YMm = 0, WidthMm = 36, HeightMm = 3, Enabled = false };

    /// <summary>2026-10-06, исследование «Кассы для одежды» (О-25): «Размер и цвет» — отдельной строкой этикетки.
    /// Выключен — размер и цвет дописываются к названию («Платье — 44, Красный»), чтобы на этикетке размера они
    /// были всегда.</summary>
    public LabelElementLayout Variant { get; set; } = new() { XMm = 2, YMm = 0, WidthMm = 36, HeightMm = 4, Enabled = false };

    /// <summary>Ручной выбор типа кодирования штрих-кода (2026-09-06). Auto воспроизводит
    /// прежнее поведение — формат подбирается по длине кода.</summary>
    public LabelBarcodeFormat BarcodeFormat { get; set; } = LabelBarcodeFormat.Auto;

    /// <summary>2026-10-26: «Толщина штриха» окна «Печать штрихкодов и ценников» — наибольшая ширина узкого штриха в точках
    /// принтера 203 dpi (1, 2, 3). 0 — как раньше: штрих максимально широкий, что помещается в блок. Старые шаблоны без этого поля читаются как 0.</summary>
    public int BarcodeModuleDots { get; set; }

    /// <summary>Строка цифр под штрих-кодом — раньше рисовалась всегда, теперь опциональна.</summary>
    public bool BarcodeShowDigits { get; set; } = true;

    /// <summary>"Плотность" штрих-кода — поле (quiet zone) в EncodingOptions.Margin у ZXing.
    /// Раньше было захардкожено значением 2.</summary>
    public int BarcodeMargin { get; set; } = 2;

    /// <summary>Валюта, подставляемая вместо суффикса во входящей строке цены. Раньше цена
    /// печаталась как есть, без возможности сменить валюту в самом шаблоне этикетки.</summary>
    public string PriceCurrencyText { get; set; } = "сом";

    /// <summary>Обрезать ".00"/",00" в конце цены.</summary>
    public bool PriceHideDecimals { get; set; }

    /// <summary>Если задано — печатается вместо реального артикула товара, переданного при
    /// генерации этикетки.</summary>
    public string? SkuCustomText { get; set; }

    /// <summary>2026-12-04 (владелец: «добавь возможность добавить плу весовых товаров в … ценники»): крупный «ПЛУ» полосой внизу этикетки весового товара
    /// (<see cref="PluLabels.WithBand"/>). Выключено по умолчанию и в файл не пишется — прежние шаблоны выглядят и сохраняются как раньше.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PluBand { get; set; }

    /// <summary>2026-12-07: свой кегль цифр под штрихкодом и числа «ПЛУ крупно»; 0 — авто (как раньше), в файл не пишется — прежние шаблоны не меняются.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public double BarcodeDigitsFontPx { get; set; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public double PluBandFontPx { get; set; }

    /// <summary>2026-11-19: «Рамка» (веб-редактор ценников) — тонкая рамка по контуру этикетки. Поля нет в старом файле — false, вид прежних шаблонов не меняется.</summary>
    public bool Frame { get; set; }

    // 2026-11-27 (владелец: «в ценники добавь возможность добавить рамку»): вид рамки (LabelFrameSpec). Полей нет в старом файле — толщина 0,3 мм,
    // чёрная, без скругления и отступа; рамка по-прежнему выключена, пока не включат «Рамку».
    public double FrameThicknessMm { get; set; } = LabelFrameSpec.DefaultThicknessMm;
    public double FrameRadiusMm { get; set; }
    /// <summary>Отступ рамки от края этикетки, мм (рамка не попадает под нож/край рулона).</summary>
    public double FrameInsetMm { get; set; }
    public bool FrameGray { get; set; }
    public bool FrameDashed { get; set; }

    /// <summary>2026-11-21 («Редактор ценников»): свои элементы поверх встроенных — произвольный текст, старая цена, скидка,
    /// бренд, дата печати, ячейка, линия, логотип. Пусто — этикетка как раньше.</summary>
    public List<LabelCustomElement> Extras { get; set; } = new();

    /// <summary>2026-11-21: данные текущего товара для своих элементов (бренд, старая цена, ячейка). В файле шаблона не хранится;
    /// печать и предпросмотр кладут сюда данные товара перед рисованием (см. <see cref="LabelExtras"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public LabelItemData? Item { get; set; }

    public static LabelTemplate CreateDefault() => new();

    public LabelTemplate Clone() => new()
    {
        WidthMm = WidthMm,
        HeightMm = HeightMm,
        FontFamily = FontFamily,
        FontSizePx = FontSizePx,
        Barcode = CloneLayout(Barcode),
        ProductName = CloneLayout(ProductName),
        Price = CloneLayout(Price),
        Sku = CloneLayout(Sku),
        Unit = CloneLayout(Unit),
        StoreName = CloneLayout(StoreName),
        Variant = CloneLayout(Variant ?? new LabelElementLayout { Enabled = false }),
        BarcodeFormat = BarcodeFormat,
        BarcodeShowDigits = BarcodeShowDigits,
        BarcodeModuleDots = BarcodeModuleDots,
        BarcodeMargin = BarcodeMargin,
        PriceCurrencyText = PriceCurrencyText,
        PriceHideDecimals = PriceHideDecimals,
        SkuCustomText = SkuCustomText,
        PluBand = PluBand,
        BarcodeDigitsFontPx = BarcodeDigitsFontPx,
        PluBandFontPx = PluBandFontPx,
        Frame = Frame,
        FrameThicknessMm = FrameThicknessMm,
        FrameRadiusMm = FrameRadiusMm,
        FrameInsetMm = FrameInsetMm,
        FrameGray = FrameGray,
        FrameDashed = FrameDashed,
        Extras = (Extras ?? new()).Select(e => e.CloneExtra()).ToList(),
        Item = Item,
    };

    private static LabelElementLayout CloneLayout(LabelElementLayout source) => new()
    {
        XMm = source.XMm,
        YMm = source.YMm,
        WidthMm = source.WidthMm,
        HeightMm = source.HeightMm,
        Enabled = source.Enabled,
        FontFamily = source.FontFamily,
        FontSizePx = source.FontSizePx,
        Bold = source.Bold,
        Italic = source.Italic,
        Align = source.Align,
        Rotation = source.Rotation,
    };

    /// <summary>Копия всех полей раскладки и оформления элемента (для «Шаблоны», «Применить к…»).</summary>
    internal static void CopyLayout(LabelElementLayout source, LabelElementLayout target)
    {
        target.XMm = source.XMm;
        target.YMm = source.YMm;
        target.WidthMm = source.WidthMm;
        target.HeightMm = source.HeightMm;
        target.Enabled = source.Enabled;
        target.FontFamily = source.FontFamily;
        target.FontSizePx = source.FontSizePx;
        target.Bold = source.Bold;
        target.Italic = source.Italic;
        target.Align = source.Align;
        target.Rotation = source.Rotation;
    }
}
