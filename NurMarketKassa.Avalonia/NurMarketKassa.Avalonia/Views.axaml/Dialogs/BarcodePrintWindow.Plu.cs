using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

// 2026-12-04 (владелец: «добавь возможность добавить плу весовых товаров в штрих коды и ценники»): ПЛУ в окне «Печать штрихкодов и ценников».
public partial class BarcodePrintView
{
    /// <summary>Галочки «ПЛУ крупно» (настройка шаблона этикетки) и «Штрихкод по ПЛУ» (настройка этого окна). Обе выключены, пока не включат.</summary>
    private (CheckBox Band, CheckBox Barcode) BuildPluChecks()
    {
        var band = Check(T("ПЛУ крупно (весовые)", "ПЛУ чоң (салмактуулар)", "Large PLU (weighed)", "Büyük PLU (tartılı)", "Katta PLU (tortiladigan)"), _template.PluBand);
        band.Name = "LabelPluBand";
        ToolTip.SetTip(band, T("Крупный номер ПЛУ внизу этикетки весового товара. Штучные товары и товары без ПЛУ печатаются как раньше.",
            "Салмактуу товардын этикеткасынын ылдыйында чоң ПЛУ номери. Даана жана ПЛУсуз товарлар мурункудай басылат.",
            "A large PLU number at the bottom of a weighed product label. Piece goods and products without a PLU print as before.",
            "Tartılı ürün etiketinin altında büyük PLU numarası. Adetli ve PLU'suz ürünler eskisi gibi basılır.",
            "Tortiladigan mahsulot yorlig'i pastida katta PLU raqami. Donali va PLU siz mahsulotlar avvalgidek chop etiladi."));
        var barcode = Check(T("Штрихкод по ПЛУ (весовые)", "ПЛУ боюнча штрих-код (салмактуулар)", "PLU barcode (weighed)", "PLU barkodu (tartılı)", "PLU shtrix-kodi (tortiladigan)"), _settings.PluBarcode);
        barcode.Name = "LabelPluBarcode";
        ToolTip.SetTip(barcode, T("Весовым товарам с ПЛУ печатается внутренний штрихкод кассы (29 + ПЛУ + 00000): при сканировании касса находит товар и спрашивает вес. В карточку товара код не записывается.",
            "ПЛУсу бар салмактуу товарларга кассанын ички штрих-коду басылат (29 + ПЛУ + 00000): сканерлегенде касса товарды таап, салмагын сурайт. Код товардын карточкасына жазылбайт.",
            "Weighed products with a PLU get the register's internal barcode (29 + PLU + 00000): when scanned, the register finds the product and asks for the weight. The code is not written to the product card.",
            "PLU'lu tartılı ürünlere kasanın dahili barkodu basılır (29 + PLU + 00000): okutulunca kasa ürünü bulur ve ağırlığı sorar. Kod ürün kartına yazılmaz.",
            "PLU li tortiladigan mahsulotlarga kassaning ichki shtrix-kodi chop etiladi (29 + PLU + 00000): skanerlanganda kassa mahsulotni topadi va vaznini so'raydi. Kod mahsulot kartochkasiga yozilmaydi."));
        return (band, barcode);
    }

    /// <summary>Галочки видны, когда в каталоге есть весовые товары с ПЛУ (или настройка уже включена) — в остальных магазинах окно прежнее.</summary>
    private void UpdatePluUi()
    {
        var any = PluLabels.AnyIn(CatalogCacheService.Products);
        _showPlu.IsVisible = any || _template.PluBand;
        _pluBarcode.IsVisible = any || _settings.PluBarcode;
    }

    private void PluBarcodeChanged()
    {
        if (_init)
            return;
        _settings.PluBarcode = _pluBarcode.IsChecked == true;
        BarcodePrintSettingsStore.Save(_settings);
        // Список кодов карточки изменился (код по ПЛУ встаёт первым) — выбор кода у весовых начинается заново; без кода печатать нечего — выбор снимается.
        foreach (var p in CatalogCacheService.Products)
        {
            if (PluLabels.PluFor(p) is null || !_sel.TryGetValue(p.Id, out var st))
                continue;
            st.BarcodeIndex = 0;
            if (st.Selected && !IsPrintable(p))
                SetSelected(st, false);
        }
        _problemCache.Clear();
        RenderPage();
        UpdateSelectionUi();
        SchedulePreview();
        if (PluProblem(CatalogCacheService.Products) is { } problem)
            SetStatus(problem);
    }

    /// <summary>Штрихкоды товара для выбора и печати: с «Штрихкодом по ПЛУ» у весового товара первым идёт код ценника.</summary>
    private List<BarcodeChoice> ChoicesOf(CatalogProductTileVm p) => BarcodePrintCatalog.Choices(p, _settings.PluBarcode);

    private bool HasCode(CatalogProductTileVm p) =>
        BarcodePrintCatalog.HasPrintableCode(p) || _settings.PluBarcode && PluLabels.ShelfBarcode(p, CatalogCacheService.Products, out _) != null;

    private static string PluNote(CatalogProductTileVm p) => "(" + PluLabels.Caption(p.Plu ?? 0) + ")";

    /// <summary>Почему кому-то из <paramref name="products"/> «Штрихкод по ПЛУ» не печатается (повтор ПЛУ и т. п.); null — настройка выключена или всё в порядке.</summary>
    private string? PluProblem(IEnumerable<CatalogProductTileVm> products)
    {
        if (!_settings.PluBarcode)
            return null;
        foreach (var p in products.Where(x => PluLabels.PluFor(x) != null).Take(500))
        {
            PluLabels.ShelfBarcode(p, CatalogCacheService.Products, out var problem);
            if (problem != null)
                return problem;
        }
        return null;
    }
}
