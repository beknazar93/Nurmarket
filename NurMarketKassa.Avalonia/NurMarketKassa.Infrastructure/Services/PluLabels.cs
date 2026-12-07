using System.Globalization;
using NurMarketKassa.Core.Application;
using NurMarketKassa.Models.Pos;

#nullable enable

namespace NurMarketKassa.Services;

/// <summary>2026-12-04 (просьба владельца: «добавь возможность добавить плу весовых товаров в штрих коды и ценники»): всё про PLU на этикетках и ценниках кассы
/// в одном месте — подпись «ПЛУ 12», внутренний штрихкод ценника (<see cref="PluShelfBarcode"/>), поиск товара по нему и полоса «ПЛУ» внизу этикетки.
/// Только для ВЕСОВЫХ товаров с PLU: штучным и товарам без PLU ничего не добавляется. В карточку товара (сервер, база кассы) ничего не записывается —
/// код ценника существует только на напечатанной бумаге.</summary>
public static class PluLabels
{
    /// <summary>PLU весового товара; null — товар штучный или PLU не задан.</summary>
    public static int? PluFor(CatalogProductTileVm? product) => product is { MustWeigh: true, Plu: > 0 and var plu } ? plu : null;

    /// <summary>«ПЛУ 12» — как на листе A4.</summary>
    public static string Caption(int plu) => Tr.T("ПЛУ", "ПЛУ", "PLU", "PLU", "PLU") + " " + plu.ToString(CultureInfo.InvariantCulture);

    /// <summary>Есть ли в каталоге хоть один весовой товар с PLU (без этого настройки PLU в окнах печати не показываются).</summary>
    public static bool AnyIn(IReadOnlyList<CatalogProductTileVm> catalog)
    {
        for (var i = 0; i < catalog.Count; i++)
            if (PluFor(catalog[i]) is not null)
                return true;
        return false;
    }

    /// <summary>Весовой товар с этим PLU. null — такого нет ИЛИ их несколько (<paramref name="ambiguous"/>): угадывать, какой из них на ценнике, нельзя.</summary>
    public static CatalogProductTileVm? FindWeighed(int plu, IReadOnlyList<CatalogProductTileVm> catalog, out bool ambiguous)
    {
        ambiguous = false;
        CatalogProductTileVm? found = null;
        for (var i = 0; i < catalog.Count; i++)
        {
            var p = catalog[i];
            if (PluFor(p) != plu)
                continue;
            if (found is not null && !string.Equals(found.Id, p.Id, StringComparison.OrdinalIgnoreCase))
            {
                ambiguous = true;
                return null;
            }
            found = p;
        }
        return found;
    }

    /// <summary>Штрихкод ценника для весового товара. null — не весовой/без PLU (<paramref name="problem"/> = null) или печатать нельзя (причина в <paramref name="problem"/>):
    /// PLU повторяется у нескольких товаров, не помещается в код, префикс занят весами или такой код уже есть у товара как настоящий штрихкод.</summary>
    public static string? ShelfBarcode(CatalogProductTileVm product, IReadOnlyList<CatalogProductTileVm> catalog, out string? problem)
    {
        problem = null;
        if (PluFor(product) is not { } plu)
            return null;
        if (!PluShelfBarcode.PrefixAvailable)
        {
            problem = Tr.T($"Префикс {PluShelfBarcode.Prefix} занят настройкой весов — штрихкод по PLU не печатается.", $"{PluShelfBarcode.Prefix} префикси тараза жөндөөсүндө колдонулууда — PLU боюнча штрих-код басылбайт.",
                $"Prefix {PluShelfBarcode.Prefix} is used by the scale settings — the PLU barcode is not printed.", $"{PluShelfBarcode.Prefix} öneki tartı ayarlarında kullanılıyor — PLU barkodu basılmaz.",
                $"{PluShelfBarcode.Prefix} prefiksi tarozi sozlamasida band — PLU shtrix-kodi chop etilmaydi.");
            return null;
        }
        if (PluShelfBarcode.Build(plu) is not { } code)
        {
            problem = Tr.T($"{Caption(plu)} больше {PluShelfBarcode.MaxPlu} — штрихкод по PLU не печатается.", $"{Caption(plu)} {PluShelfBarcode.MaxPlu} санынан чоң — PLU боюнча штрих-код басылбайт.",
                $"{Caption(plu)} is above {PluShelfBarcode.MaxPlu} — the PLU barcode is not printed.", $"{Caption(plu)}, {PluShelfBarcode.MaxPlu} üzerinde — PLU barkodu basılmaz.",
                $"{Caption(plu)} {PluShelfBarcode.MaxPlu} dan katta — PLU shtrix-kodi chop etilmaydi.");
            return null;
        }
        var holder = FindWeighed(plu, catalog, out var ambiguous);
        if (ambiguous || holder is not null && !string.Equals(holder.Id, product.Id, StringComparison.OrdinalIgnoreCase))
        {
            problem = Duplicate(plu);
            return null;
        }
        // Настоящий штрихкод товара (или доп., упаковки, размера) важнее: касса по такому коду откроет его, а не весовой товар.
        if (IsRealBarcode(code, catalog))
        {
            problem = Tr.T($"Код {code} уже записан у товара как штрихкод — штрихкод по PLU не печатается.", $"{code} коду товарда штрих-код катары жазылган — PLU боюнча штрих-код басылбайт.",
                $"Code {code} is already a product barcode — the PLU barcode is not printed.", $"{code} kodu zaten bir ürün barkodu — PLU barkodu basılmaz.",
                $"{code} kodi allaqachon mahsulot shtrix-kodi — PLU shtrix-kodi chop etilmaydi.");
            return null;
        }
        return code;
    }

    /// <summary>«PLU N у нескольких весовых товаров».</summary>
    public static string Duplicate(int plu) => Tr.T($"{Caption(plu)} стоит у нескольких весовых товаров — исправьте PLU в карточках.",
        $"{Caption(plu)} бир нече салмактуу товарда турат — карточкалардагы PLUну оңдоңуз.",
        $"{Caption(plu)} is set on several weighed products — fix the PLU in the product cards.",
        $"{Caption(plu)} birden fazla tartılı üründe — ürün kartlarında PLU'yu düzeltin.",
        $"{Caption(plu)} bir nechta tortiladigan mahsulotda turibdi — kartochkalardagi PLU ni tuzating.");

    private static bool IsRealBarcode(string code, IReadOnlyList<CatalogProductTileVm> catalog)
    {
        for (var i = 0; i < catalog.Count; i++)
        {
            var p = catalog[i];
            if (string.Equals(p.Barcode?.Trim(), code, StringComparison.Ordinal))
                return true;
            if (p.AlternateBarcodeVariants is { Count: > 0 } alt)
                foreach (var v in alt)
                    if (string.Equals(v.Barcode?.Trim(), code, StringComparison.Ordinal))
                        return true;
        }
        return VariantBarcodeIndex.Contains(code) || ProductSaleUnits.FindByBarcode(code) is not null;
    }

    /// <summary>Шаблон для этикетки одного товара из карточки (окно «Этикетка», печать одной кнопкой): весовому с PLU добавляются данные для «ПЛУ»,
    /// остальным — тот же шаблон без изменений. Переданный шаблон не меняется.</summary>
    public static LabelTemplate ForProduct(LabelTemplate template, CatalogProductTileVm product)
    {
        if (PluFor(product) is not { } plu)
            return template;
        var copy = template.Clone();
        copy.Item = (copy.Item ?? new LabelItemData()) with { Plu = plu };
        return copy;
    }

    // ------------------------------------------------------------------ полоса «ПЛУ» на этикетке

    /// <summary>Высота полосы «ПЛУ» внизу этикетки, мм: около четверти высоты — число читается с расстояния.</summary>
    public static double BandHeightMm(double labelHeightMm) => Math.Min(Math.Clamp(labelHeightMm * 0.24, 5.0, 14.0), labelHeightMm * 0.4);

    /// <summary>Этикетка с крупной полосой «ПЛУ» внизу: все элементы шаблона сжимаются по высоте и освобождают место, поэтому ничего не накладывается.
    /// Галочка «ПЛУ крупно» выключена, у товара нет PLU (штучный) или в шаблоне уже стоит свой элемент «ПЛУ» — возвращается тот же шаблон без изменений.
    /// Переданный шаблон не меняется.</summary>
    public static LabelTemplate WithBand(LabelTemplate template)
    {
        if (!template.PluBand || template.Item?.Plu is not > 0 || (template.Extras ?? new()).Any(e => e.Enabled && e.Kind == LabelExtraKind.Plu))
            return template;
        var t = template.Clone();
        var inset = t.Frame ? LabelFrameSpec.From(t).KeepOutMm : 0;
        var band = BandHeightMm(t.HeightMm);
        if (t.PluBandFontPx > 0) // 2026-12-07: свой кегль «ПЛУ» — полоса растёт под него (1 пункт ≈ 0,2 мм высоты строки), но не больше 45 % этикетки
            band = Math.Min(Math.Max(band, t.PluBandFontPx * 0.2), t.HeightMm * 0.45);
        var scale = Math.Clamp((t.HeightMm - band - inset) / t.HeightMm, 0.4, 1.0);

        void Squeeze(LabelElementLayout? e)
        {
            if (e is null)
                return;
            // Ручной кегль уменьшается вместе с блоком, иначе предпросмотр ругался бы «текст не помещается».
            var font = e.FontSizePx ?? t.FontSizePx;
            if (font > 0)
                e.FontSizePx = font * scale;
            e.YMm *= scale;
            e.HeightMm *= scale;
        }

        foreach (var e in new[] { t.Barcode, t.ProductName, t.Price, t.Sku, t.Unit, t.StoreName, t.Variant })
            Squeeze(e);
        foreach (var e in t.Extras)
            Squeeze(e);
        var side = Math.Max(inset, 1.0);
        t.Extras.Add(new LabelCustomElement
        {
            Id = "plu-band", Kind = LabelExtraKind.Plu, Enabled = true, Bold = true, FontSizePx = t.PluBandFontPx,
            XMm = side, YMm = t.HeightMm - band - inset, WidthMm = Math.Max(t.WidthMm - 2 * side, 4), HeightMm = band,
        });
        return t;
    }
}
