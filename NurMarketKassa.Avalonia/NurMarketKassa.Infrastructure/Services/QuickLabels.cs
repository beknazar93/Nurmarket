using System.Text.Json;
using System.Text.Json.Serialization;
using NurMarketKassa.Models.Pos;

#nullable enable

namespace NurMarketKassa.Services;

/// <summary>2026-11-27 (владелец, фото программы Umag, страница «Печать»: «Видишь в Умаге как? Так же сделай»): вид «Быстрая печать» во вкладке «Ценники и штрихкоды».
/// Переключатель «Этикетка / Ценник»: у каждого вида свои настройки (<see cref="QuickLabelProfile"/>). Ценник — рамка, цена, штрихкод, доп. штрихкод, название магазина,
/// размер шрифта и размер в мм. Всё необязательно: нет поля в сохранённых настройках — значение по умолчанию.</summary>
public enum QuickLabelKind { Tag = 0, Label = 1 }

/// <summary>Общая настройка одного вида («Общая настройка ценника» у Умага). Шрифт 0 — «по размеру»: подбирается от размера этикетки (<see cref="QuickLabelPlan.DefaultFontSize"/>).</summary>
public sealed class QuickLabelProfile
{
    public bool Frame { get; set; }
    public bool Price { get; set; } = true;
    public bool Barcode { get; set; } = true;
    /// <summary>«Доп. штрихкод»: у товара с дополнительными штрихкодами (упаковка, размер) на каждый доп. код печатается своя этикетка.</summary>
    public bool ExtraBarcode { get; set; }
    /// <summary>Название магазина мелко сверху (UserPreferences.StoreName).</summary>
    public bool Store { get; set; }
    /// <summary>2026-12-04 (владелец: «добавь возможность добавить плу весовых товаров в штрих коды и ценники»): крупный «ПЛУ» снизу у весовых товаров.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Plu { get; set; }
    /// <summary>2026-12-04: весовым с PLU вместо штрихкода карточки печатается внутренний код ценника (<see cref="Core.Application.PluShelfBarcode"/>); в карточку не пишется.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PluBarcode { get; set; }
    /// <summary>Размер шрифта названия и цены, пункты; 0 — по размеру этикетки.</summary>
    public double FontSize { get; set; }
    public double WidthMm { get; set; } = 57;
    public double HeightMm { get; set; } = 38;

    public QuickLabelProfile Clone() => (QuickLabelProfile)MemberwiseClone();

    /// <summary>Значения в допустимых границах (битый файл, ручная правка).</summary>
    public void Normalize()
    {
        WidthMm = double.IsFinite(WidthMm) ? Math.Clamp(WidthMm, QuickLabelPlan.MinWidthMm, QuickLabelPlan.MaxWidthMm) : 57;
        HeightMm = double.IsFinite(HeightMm) ? Math.Clamp(HeightMm, QuickLabelPlan.MinHeightMm, QuickLabelPlan.MaxHeightMm) : 38;
        FontSize = double.IsFinite(FontSize) && FontSize > 0 ? Math.Clamp(FontSize, QuickLabelPlan.MinFontSize, QuickLabelPlan.MaxFontSize) : 0;
    }
}

/// <summary>Настройки «Быстрой печати»: выбранный вид и два профиля. Хранятся в UserPreferences.QuickLabelsJson (общее для магазина — SettingsCloudSync).</summary>
public sealed class QuickLabelSettings
{
    public const int MaxJsonBytes = 8 * 1024;

    public QuickLabelKind Kind { get; set; } = QuickLabelKind.Tag;

    /// <summary>2026-12-07 (владелец: «где единый редактор? где шаблоны!»): чем печатает кнопка «Печать». <see cref="TemplateWork"/> — рабочий шаблон единого редактора;
    /// <see cref="TemplateQuick"/> — быстрая раскладка по галочкам (один из шаблонов); «preset:{id}» — готовый шаблон; «mine:{имя}» — из «Моих шаблонов». Поля нет в старых настройках
    /// (null) — печать как раньше, по галочкам; в файл пишется только после выбора шаблона.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TemplateId { get; set; }

    public const string TemplateWork = "work";
    public const string TemplateQuick = "quick";

    /// <summary>Выбранный шаблон: всегда непустой (нет в настройках — «quick»).</summary>
    [JsonIgnore]
    public string Template => string.IsNullOrWhiteSpace(TemplateId) ? TemplateQuick : TemplateId!;

    /// <summary>Печать по галочкам (общая настройка ценника/этикетки), а не по шаблону редактора.</summary>
    [JsonIgnore]
    public bool UsesQuickLayout => Template == TemplateQuick;

    public QuickLabelProfile Tag { get; set; } = DefaultTag();
    public QuickLabelProfile Label { get; set; } = DefaultLabel();

    [JsonIgnore]
    public QuickLabelProfile Active => Kind == QuickLabelKind.Tag ? Tag : Label;

    /// <summary>Ценник как у Умага: рамка, цена, штрихкод, название магазина сверху; 57×38 мм.</summary>
    public static QuickLabelProfile DefaultTag() => new() { Frame = true, Price = true, Barcode = true, Store = true, WidthMm = 57, HeightMm = 38 };

    /// <summary>Этикетка: штрихкод и название, без цены и рамки; 40×30 мм.</summary>
    public static QuickLabelProfile DefaultLabel() => new() { Frame = false, Price = false, Barcode = true, Store = false, WidthMm = 40, HeightMm = 30 };

    public static QuickLabelSettings CreateDefault() => new() { TemplateId = LabelTemplateStore.Exists ? TemplateWork : null }; // 2026-12-07: у кого есть шаблон редактора — печатается он; иначе прежний вид

    public void Normalize()
    {
        Kind = Kind == QuickLabelKind.Label ? QuickLabelKind.Label : QuickLabelKind.Tag;
        Tag ??= DefaultTag();
        Label ??= DefaultLabel();
        Tag.Normalize();
        Label.Normalize();
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>Разбор сохранённого JSON; пусто/битый/слишком большой — настройки по умолчанию.</summary>
    public static QuickLabelSettings Parse(string? json)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(json) && System.Text.Encoding.UTF8.GetByteCount(json) <= MaxJsonBytes
                && JsonSerializer.Deserialize<QuickLabelSettings>(json, Json) is { } s)
            {
                s.Normalize();
                return s;
            }
        }
        catch (JsonException)
        {
        }
        return CreateDefault();
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);
}

/// <summary>Чтение и запись настроек «Быстрой печати» в UserPreferences (по образцу LabelDesignsJson: файл настроек + SettingsCloudSync).</summary>
public static class QuickLabelSettingsStore
{
    public static QuickLabelSettings Load() => QuickLabelSettings.Parse(UserPreferences.Instance.QuickLabelsJson);

    public static void Save(QuickLabelSettings settings)
    {
        try
        {
            settings.Normalize();
            var json = settings.ToJson();
            if (json == UserPreferences.Instance.QuickLabelsJson)
                return;
            UserPreferences.Instance.QuickLabelsJson = json;
            UserPreferences.Instance.SaveToDisk();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Quick label settings save failed: {ex.GetType().Name}", "WARNING");
        }
    }
}

/// <summary>Позиция списка «Быстрой печати»: товар, конкретный штрихкод (null — основной) и число копий.</summary>
public sealed class QuickEntry
{
    public QuickEntry(CatalogProductTileVm product, string? code, int copies)
    {
        Product = product;
        Code = string.IsNullOrWhiteSpace(code) ? null : code.Trim();
        Copies = Math.Clamp(copies, 1, QuickLabelPlan.MaxCopies);
    }

    public CatalogProductTileVm Product { get; }
    public string? Code { get; }
    public int Copies { get; set; }
}

/// <summary>Список «Добавление товаров»: одна строка на товар и штрихкод; повторное добавление прибавляет копии (не больше 99).</summary>
public sealed class QuickLabelList
{
    private readonly List<QuickEntry> _items = new();

    public IReadOnlyList<QuickEntry> Items => _items;

    public int TotalCopies => _items.Sum(i => i.Copies);

    public QuickEntry Add(CatalogProductTileVm product, string? code, int copies)
    {
        var existing = _items.FirstOrDefault(i => string.Equals(i.Product.Id, product.Id, StringComparison.Ordinal)
            && string.Equals(i.Code ?? "", string.IsNullOrWhiteSpace(code) ? "" : code.Trim(), StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.Copies = Math.Clamp(existing.Copies + Math.Max(copies, 1), 1, QuickLabelPlan.MaxCopies);
            return existing;
        }
        var entry = new QuickEntry(product, code, copies);
        _items.Add(entry);
        return entry;
    }

    public bool Remove(QuickEntry entry) => _items.Remove(entry);

    public void Clear() => _items.Clear();
}

/// <summary>Результат «Массового добавления»: найденные позиции и коды, которых в каталоге нет.</summary>
public sealed record QuickBulkResult(IReadOnlyList<QuickEntry> Found, IReadOnlyList<string> Unknown);

/// <summary>Расчёт «Быстрой печати» без интерфейса: шаблон этикетки по настройкам (галочки → элементы сцены, размер, шрифт), разбор штрихкодов массового добавления,
/// позиции для печати. Тот же шаблон идёт и в предпросмотр, и в печать — картинка внизу экрана ровно та, что выйдет на ленту.</summary>
public static class QuickLabelPlan
{
    public const int MaxCopies = 99;
    public const double MinWidthMm = 15, MaxWidthMm = 150, MinHeightMm = 10, MaxHeightMm = 150;
    public const double MinFontSize = 6, MaxFontSize = 30;

    /// <summary>Размеры по умолчанию (мм): 57×38 (как у Умага), 58×40, 40×30, 60×40, 30×20. Свой размер — любые числа в границах.</summary>
    public static readonly (double W, double H)[] SizePresets = { (57, 38), (58, 40), (40, 30), (60, 40), (30, 20) };

    private const double PtMm = 25.4 / 72.0;

    /// <summary>Номер размера в <see cref="SizePresets"/>; -1 — «свой размер».</summary>
    public static int PresetIndex(double w, double h)
    {
        for (var i = 0; i < SizePresets.Length; i++)
            if (Math.Abs(SizePresets[i].W - w) < 0.05 && Math.Abs(SizePresets[i].H - h) < 0.05)
                return i;
        return -1;
    }

    /// <summary>Шрифт «по размеру»: 57×38 — 14 пт, 40×30 — 10, 30×20 — 7 (на этикетке Xprinter название и цена крупные, как на фото владельца).</summary>
    public static double DefaultFontSize(double widthMm, double heightMm) =>
        Math.Clamp(Math.Round(Math.Sqrt(Math.Max(widthMm, 1) * Math.Max(heightMm, 1)) / 3.3), MinFontSize, MaxFontSize);

    /// <summary>Размер шрифта, который реально пойдёт в шаблон (выбранный или «по размеру»).</summary>
    public static double EffectiveFontSize(QuickLabelProfile p) => p.FontSize > 0 ? p.FontSize : DefaultFontSize(p.WidthMm, p.HeightMm);

    /// <summary>Шаблон этикетки по настройкам. От <paramref name="basis"/> берутся только технические поля (шрифт, тип штрихкода, валюта, толщина штриха); свои элементы редактора
    /// и их раскладка не переносятся — вид задают галочки. Сам <paramref name="basis"/> не меняется.</summary>
    public static LabelTemplate BuildTemplate(QuickLabelProfile profile, LabelTemplate? basis = null)
    {
        var p = profile.Clone();
        p.Normalize();
        var t = (basis ?? LabelTemplate.CreateDefault()).Clone();
        t.Extras = new();
        t.Item = null;
        t.SkuCustomText = null;
        t.WidthMm = p.WidthMm;
        t.HeightMm = p.HeightMm;
        t.Frame = p.Frame;
        t.FrameThicknessMm = LabelFrameSpec.DefaultThicknessMm;
        t.FrameRadiusMm = 0;
        t.FrameInsetMm = 0;
        t.FrameGray = false;
        t.FrameDashed = false;
        t.BarcodeShowDigits = true;
        t.Barcode.Enabled = p.Barcode;
        t.ProductName.Enabled = true;
        t.Price.Enabled = p.Price;
        t.StoreName.Enabled = p.Store;
        t.Sku.Enabled = false;
        t.Unit.Enabled = false;
        t.PluBand = p.Plu; // 2026-12-04
        t.Variant = new LabelElementLayout { Enabled = false };
        var size = EffectiveFontSize(p);
        var storeSize = Math.Clamp(Math.Round(size * 0.6, 1), 5, 10);
        t.FontSizePx = 0;
        t.ProductName.FontSizePx = size;
        t.ProductName.Bold = true;
        t.Price.FontSizePx = size;
        t.Price.Bold = true;
        t.StoreName.FontSizePx = storeSize;
        Layout(t, size, storeSize);
        return t;
    }

    /// <summary>2026-12-07 (владелец: «где единый редактор? где шаблоны!»): шаблон кнопки «Печать» по выбору <see cref="QuickLabelSettings.Template"/>. «quick» — раскладка по галочкам
    /// (<see cref="BuildTemplate"/>); «work» — рабочий шаблон единого редактора (<paramref name="work"/>); «preset:{id}» — готовый; «mine:{имя}» — из «Моих шаблонов».
    /// Шаблон не найден (удалён, переименован) — рабочий. «ПЛУ крупно» остаётся настройкой «Печати» и включает полосу ПЛУ у любого шаблона. Исходные шаблоны не меняются.</summary>
    public static LabelTemplate BuildTemplateFor(QuickLabelSettings settings, LabelTemplate? work)
    {
        if (settings.UsesQuickLayout)
            return BuildTemplate(settings.Active, work);
        var t = ResolveTemplate(settings.Template, work, out _);
        t.Item = null;
        if (settings.Active.Plu)
            t.PluBand = true;
        return t;
    }

    /// <summary>Шаблон по идентификатору выбора (копия) и его название для подписей; неизвестный идентификатор — рабочий шаблон.</summary>
    public static LabelTemplate ResolveTemplate(string id, LabelTemplate? work, out string name)
    {
        if (id.StartsWith("preset:", StringComparison.Ordinal) && LabelDesignPresets.ById(id["preset:".Length..]) is { } preset)
        {
            name = preset.Name();
            return preset.Build();
        }
        if (id.StartsWith("mine:", StringComparison.Ordinal))
        {
            var mine = id["mine:".Length..];
            if (LabelDesignLibrary.Shared.FirstOrDefault(p => string.Equals(p.Name, mine, StringComparison.CurrentCultureIgnoreCase)) is { Template: { } tpl } found)
            {
                name = found.Name;
                return tpl.Clone();
            }
        }
        name = WorkTemplateName;
        return (work ?? LabelTemplate.CreateDefault()).Clone();
    }

    /// <summary>Название рабочего шаблона в списке выбора.</summary>
    public static string WorkTemplateName => Tr.T("Рабочий шаблон (из редактора)", "Иштөөчү шаблон (редактордон)", "Working template (from the editor)", "Çalışan şablon (düzenleyiciden)", "Ishchi shablon (muharrirdan)");

    /// <summary>Сверху вниз как на этикетке Xprinter: магазин (мелко), штрихкод с цифрами, название (до двух строк), цена. Выключенное места не занимает; лишнее место
    /// делится между блоками поровну — набор стоит по центру. Рамка отодвигает содержимое от края.</summary>
    private static void Layout(LabelTemplate t, double size, double storeSize)
    {
        var margin = t.Frame ? Math.Max(1.2, LabelFrameSpec.From(t).KeepOutMm) : 1.2;
        const double gap = 0.6;
        var innerW = Math.Max(5, t.WidthMm - 2 * margin);
        var innerH = Math.Max(5, t.HeightMm - 2 * margin);
        var hasStore = t.StoreName.Enabled;
        var hasBar = t.Barcode.Enabled;
        var hasPrice = t.Price.Enabled;

        var hStore = hasStore ? Math.Max(2.2, storeSize * PtMm * 1.25) : 0;
        var hPrice = hasPrice ? size * PtMm * 1.3 : 0;
        var lines = t.HeightMm >= 28 ? 2 : 1;
        var hName = lines * size * PtMm * 1.2 + 0.4;
        var blocks = (hasStore ? 1 : 0) + (hasBar ? 1 : 0) + 1 + (hasPrice ? 1 : 0);
        var gaps = gap * (blocks - 1);
        double hBar = 0;
        if (hasBar)
        {
            const double minBar = 6;
            if (innerH - hStore - hPrice - hName - gaps < minBar && lines == 2)
            {
                lines = 1; // не хватает места — название в одну строку, штрихкоду остаётся высота
                hName = size * PtMm * 1.2 + 0.4;
            }
            hBar = Math.Clamp(innerH - hStore - hPrice - hName - gaps, 0, Math.Max(minBar, innerH * 0.45));
            if (hBar < minBar)
                hBar = minBar;
        }
        var sum = hStore + hBar + hName + hPrice + gaps;
        if (sum > innerH)
        {
            var k = (innerH - gaps) / Math.Max(sum - gaps, 0.1);
            hStore *= k; hBar *= k; hName *= k; hPrice *= k; // блоки сжимаются, текст по рамке обрезается; предупреждение — BarcodeLabelService.HasTextOverflow
            sum = innerH;
        }
        var space = Math.Max(0, innerH - sum) / (blocks + 1);
        var y = margin + space;

        void Place(LabelElementLayout e, double height)
        {
            e.XMm = Math.Round(margin, 2);
            e.YMm = Math.Round(y, 2);
            e.WidthMm = Math.Round(Math.Max(innerW, 1), 2);
            e.HeightMm = Math.Round(Math.Max(height, 1), 2);
            y += height + gap + space;
        }

        if (hasStore) Place(t.StoreName, hStore);
        if (hasBar) Place(t.Barcode, hBar);
        Place(t.ProductName, hName);
        if (hasPrice) Place(t.Price, hPrice);
    }

    // ------------------------------------------------------------------ «Массовое добавление»

    private static readonly char[] CodeSeparators = { ' ', '\t', '\r', '\n', ',', ';', ' ' };

    /// <summary>Штрихкоды из вставленного текста: разделители — пробел, перенос строки, запятая, точка с запятой, табуляция. Мусор (управляющие символы) убирается;
    /// один и тот же код несколько раз — это «столько копий» (порядок первого появления сохраняется).</summary>
    public static List<(string Code, int Count)> ParseBarcodes(string? text)
    {
        var result = new List<(string Code, int Count)>();
        if (string.IsNullOrWhiteSpace(text))
            return result;
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split(CodeSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            var code = new string(raw.Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (code.Length == 0)
                continue;
            if (index.TryGetValue(code, out var at))
                result[at] = (result[at].Code, result[at].Count + 1);
            else
            {
                index[code] = result.Count;
                result.Add((code, 1));
            }
        }
        return result;
    }

    /// <summary>Коды → позиции списка. <paramref name="lookup"/> возвращает товар и точный код (код размера/доп. штрихкода) или null — «не найден». Копий — <paramref name="copiesPerProduct"/>
    /// на каждое вхождение кода.</summary>
    public static QuickBulkResult ResolveBarcodes(IEnumerable<(string Code, int Count)> codes, Func<string, (CatalogProductTileVm Product, string? Code)?> lookup, int copiesPerProduct)
    {
        var found = new List<QuickEntry>();
        var unknown = new List<string>();
        var per = Math.Clamp(copiesPerProduct, 1, MaxCopies);
        foreach (var (code, count) in codes)
        {
            (CatalogProductTileVm Product, string? Code)? hit = null;
            try { hit = lookup(code); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { hit = null; }
            if (hit is not { } h)
            {
                unknown.Add(code);
                continue;
            }
            found.Add(new QuickEntry(h.Product, h.Code ?? code, per * Math.Max(count, 1)));
        }
        return new QuickBulkResult(found, unknown);
    }

    /// <summary>Сообщение о ненайденных кодах: первые пять, остальные числом.</summary>
    public static string UnknownMessage(IReadOnlyList<string> unknown)
    {
        if (unknown.Count == 0)
            return "";
        var shown = string.Join(", ", unknown.Take(5));
        var more = unknown.Count > 5 ? $" … +{unknown.Count - 5}" : "";
        var n = unknown.Count;
        return Tr.T($"Не найдено в каталоге ({n}): {shown}{more}", $"Каталогто табылган жок ({n}): {shown}{more}",
            $"Not found in the catalog ({n}): {shown}{more}", $"Katalogda bulunamadı ({n}): {shown}{more}", $"Katalogda topilmadi ({n}): {shown}{more}");
    }

    // ------------------------------------------------------------------ позиции для печати

    /// <summary>Позиции для печати. Код задан (скан доп. штрихкода, из приёмки) — печатается он. Иначе основной штрихкод товара (у товара без основного — первый доп.);
    /// «Доп. штрихкод» — плюс отдельная этикетка на каждый дополнительный код (упаковка, не размеры одежды). Товар без штрихкода печатается без кода.</summary>
    /// <param name="pluBarcode">2026-12-04: «Штрихкод по ПЛУ» — весовому товару вместо основного (или отсутствующего) штрихкода печатается код ценника
    /// (<see cref="PluLabels.ShelfBarcode"/>). Выбранный дополнительный штрихкод (упаковка) не подменяется; печатать нельзя (повтор PLU) — код прежний.</param>
    public static List<BarcodePrintItem> BuildItems(IEnumerable<QuickEntry> entries, bool includeExtra, bool pluBarcode = false)
    {
        var result = new List<BarcodePrintItem>();
        foreach (var e in entries)
        {
            var copies = Math.Clamp(e.Copies, 1, MaxCopies);
            var choices = BarcodePrintCatalog.Choices(e.Product);
            BarcodeChoice? primary = null;
            if (e.Code is not null)
                primary = choices.FirstOrDefault(c => string.Equals(c.Code, e.Code, StringComparison.OrdinalIgnoreCase));
            primary ??= e.Code is null ? choices.FirstOrDefault(c => c.IsMain) ?? choices.FirstOrDefault() : null;
            if (pluBarcode && (e.Code is null || primary is { IsMain: true }) && PluLabels.ShelfBarcode(e.Product, CatalogCacheService.Products, out _) is { } shelfCode)
            {
                result.Add(new BarcodePrintItem(e.Product, shelfCode, copies)); // 2026-12-04: код ценника по PLU
                continue;
            }
            if (primary is null && e.Code is not null)
            {
                result.Add(new BarcodePrintItem(e.Product, e.Code, copies)); // код не из карточки (скан, весовой) — как есть
                continue;
            }
            result.Add(primary is null
                ? new BarcodePrintItem(e.Product, null, copies)
                : new BarcodePrintItem(e.Product, primary.Code, copies, primary.IsMain ? null : primary.VariantName, primary.IsMain ? 0 : primary.Quantity, primary.Price));
            if (!includeExtra || e.Code is not null)
                continue;
            foreach (var c in choices)
            {
                if (c.IsMain || c.IsSize || ReferenceEquals(c, primary))
                    continue;
                result.Add(new BarcodePrintItem(e.Product, c.Code, copies, c.VariantName, c.Quantity, c.Price));
            }
        }
        return result;
    }

    /// <summary>Подписи размеров для списка: «57 × 38 мм».</summary>
    public static string SizeText(double w, double h) => $"{w:0.#} × {h:0.#}";
}
