using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

// 2026-12-17 (сфера «Аптека»): в карточке товара сферы «Аптека» — блок «Лекарство»: МНН (действующее вещество), форма, дозировка, производитель, «Только по рецепту».
// Поля хранятся на сервере в свободных атрибутах товара (inn, drug_form, drug_dose, drug_maker, rx_required — см. PharmacyInfo), схему локальной базы не меняем.
// Блок виден только в этой сфере; в запрос попадает только то, что владелец менял (у нового товара — что заполнено); чужие атрибуты сервера не трогаются (склейка в CatalogApiService.UpdateProductAsync).
// Вкладка «Упаковка» — блок «Продажа блистером и упаковкой»: база товара — таблетка, блистер и упаковка — единицы продажи sale_units (sale_units_input, множитель factor 10 / 30). packages_input аптека не использует:
// сервер округляет долю пачки до 3 знаков и копит ошибку (30 таблеток по 0,033 = 0,99).
// Место под справочник лекарств (Госреестр КР / ЭБД): когда сервер пришлёт признак drug_reference (PharmacyProfile.DrugReferenceAvailable), поиск по справочнику встанет над полем МНН; без признака ничего не показывается.
public partial class ProductEditDialog
{
    private TextBox _phInn = null!, _phForm = null!, _phDose = null!, _phMaker = null!;
    private CheckBox _phRx = null!;
    private PharmacyInfo? _phBase;      // что известно о карточке с сервера (исходные значения)
    private string _phOrigAttrs = "";
    private bool _phTouched;            // владелец менял блок — подстановка из карточки сервера его не затирает
    private TextBox _phBlisterQty = null!, _phBlisterPrice = null!, _phPackQty = null!, _phPackPrice = null!;
    private PharmacySaleUnits.Draft _phPackOrig = PharmacySaleUnits.Draft.Empty; // что было в карточке при открытии (для «менял ли владелец»)
    private bool _phPackTouched;

    /// <summary>Общая «пачка» окна в аптеке не показывается — вместо неё блок продажи блистером и упаковкой.</summary>
    public bool ShowGenericPack => !IsQuickAddMode && !PharmacyProfile.IsActive;

    private bool PharmacyVisible => PharmacyProfile.IsActive && PharmacyBlock.IsVisible;

    private void InitPharmacyBlock(CatalogProductTileVm? existing)
    {
        if (!PharmacyProfile.IsActive)
            return;
        PharmacyBlock.IsVisible = true;

        var panel = PharmacyBlock;
        var head = new ThemedText("NurFontSubtitle") { Text = Tr.T("Лекарство", "Дары", "Medicine", "İlaç", "Dori"), FontWeight = FontWeight.Bold }; // 2026-12-17: размер — токен темы, не число
        head.Bind(TextBlock.ForegroundProperty, head.GetResourceObservable("BrushText"));
        panel.Children.Add(head);

        panel.Children.Add(Label(Tr.T("МНН (действующее вещество)", "МНН (таасир этүүчү зат)", "INN (active substance)", "Etken madde (INN)", "MNN (ta'sir etuvchi modda)")));
        _phInn = new TextBox
        {
            MaxLength = PharmacyInfo.MaxValueLength,
            Watermark = Tr.T("Например: парацетамол", "Мисалы: парацетамол", "E.g. paracetamol", "Örn: parasetamol", "Masalan: paratsetamol"),
        };
        _phInn.TextChanged += (_, _) => _phTouched = true;
        panel.Children.Add(_phInn);

        panel.Children.Add(Label(Tr.T("Форма выпуска", "Чыгаруу формасы", "Dosage form", "İlaç formu", "Chiqarish shakli")));
        _phForm = new TextBox
        {
            MaxLength = PharmacyInfo.MaxValueLength,
            Watermark = Tr.T("Выберите ниже или впишите", "Төмөндөн тандаңыз же жазыңыз", "Pick below or type", "Aşağıdan seçin veya yazın", "Pastdan tanlang yoki yozing"),
        };
        _phForm.TextChanged += (_, _) => _phTouched = true;
        panel.Children.Add(_phForm);
        var chips = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var form in PharmacyProfile.Forms)
        {
            var name = form.Get();
            var chip = PharmacyChip(name);
            chip.Click += (_, _) => { _phTouched = true; _phForm.Text = name; };
            chips.Children.Add(chip);
        }
        panel.Children.Add(chips);

        panel.Children.Add(Label(Tr.T("Дозировка", "Дозасы", "Dosage", "Doz", "Doza")));
        _phDose = new TextBox
        {
            MaxLength = PharmacyInfo.MaxValueLength, HorizontalAlignment = HorizontalAlignment.Left, Width = 220,
            Watermark = Tr.T("500 мг", "500 мг", "500 mg", "500 mg", "500 mg"),
        };
        _phDose.TextChanged += (_, _) => _phTouched = true;
        panel.Children.Add(_phDose);

        panel.Children.Add(Label(Tr.T("Производитель", "Өндүрүүчү", "Manufacturer", "Üretici", "Ishlab chiqaruvchi")));
        _phMaker = new TextBox { MaxLength = PharmacyInfo.MaxValueLength };
        _phMaker.TextChanged += (_, _) => _phTouched = true;
        panel.Children.Add(_phMaker);

        _phRx = new CheckBox { MinHeight = 40, Content = WrapText(PharmacyProfile.RxLabel) };
        _phRx.IsCheckedChanged += (_, _) => _phTouched = true;
        panel.Children.Add(_phRx);
        var rxHint = new ThemedText("NurFontCaption")
        {
            TextWrapping = TextWrapping.Wrap,
            Text = Tr.T("У рецептурного препарата на кассе появляется значок и напоминание «Проверьте рецепт».",
                "Рецепт боюнча дарыда кассада белги жана «Рецептти текшериңиз» эскертмеси чыгат.",
                "A prescription medicine gets a mark and a “Check the prescription” reminder at the till.",
                "Reçeteli ilaçta kasada işaret ve «Reçeteyi kontrol edin» hatırlatması çıkar.",
                "Retsept bo'yicha dori uchun kassada belgi va «Retseptni tekshiring» eslatmasi chiqadi."),
        };
        rxHint.Bind(TextBlock.ForegroundProperty, rxHint.GetResourceObservable("BrushTextSoft"));
        panel.Children.Add(rxHint);

        InitPharmacyPack(existing);

        _phBase = existing is null ? null : PharmacyMetaStore.Get(existing.Id)?.Clone();
        FillPharmacy(_phBase);
        RememberPharmacyOriginal();
    }

    private Button PharmacyChip(string text)
    {
        var chip = new Button
        {
            Content = text, Height = 40, MinHeight = 40, Margin = new Thickness(0, 0, 8, 6), Padding = new Thickness(14, 0),
            CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(1), FontWeight = FontWeight.SemiBold,
        };
        chip.Bind(Button.BackgroundProperty, chip.GetResourceObservable("BrushPanel"));
        chip.Bind(Button.BorderBrushProperty, chip.GetResourceObservable("BrushBorderStrong"));
        return chip;
    }

    private TextBox PharmacyNumberBox(string name, string? watermark = null)
    {
        var box = new TextBox { Name = name, MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Stretch, Watermark = watermark, MaxLength = 12 };
        box.Classes.Add("numField");
        box.TextChanged += (_, _) => _phPackTouched = true;
        return box;
    }

    /// <summary>Вкладка «Упаковка» в аптеке: «Таблеток в блистере / цена блистера», «Таблеток в упаковке / цена упаковки» + шаблоны. Базовая единица товара — таблетка; цена на вкладке «Основное» — за таблетку.</summary>
    private void InitPharmacyPack(CatalogProductTileVm? existing)
    {
        var panel = PharmacyPackBlock;
        panel.IsVisible = !IsQuickAddMode;
        var head = new ThemedText("NurFontSubtitle") { Text = PharmacyProfile.PackHead, FontWeight = FontWeight.Bold };
        head.Bind(TextBlock.ForegroundProperty, head.GetResourceObservable("BrushText"));
        panel.Children.Add(head);
        var hint = new ThemedText("NurFontCaption") { Text = PharmacyProfile.PackHint, TextWrapping = TextWrapping.Wrap };
        hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("BrushTextSoft"));
        panel.Children.Add(hint);

        var auto = Tr.T("авто", "авто", "auto", "oto", "avto");
        _phBlisterQty = PharmacyNumberBox("PhBlisterQty");
        _phBlisterPrice = PharmacyNumberBox("PhBlisterPrice", auto);
        _phPackQty = PharmacyNumberBox("PhPackQty");
        _phPackPrice = PharmacyNumberBox("PhPackPrice", auto);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto") };
        void Cell(Control c, int col, int row) { Grid.SetColumn(c, col); Grid.SetRow(c, row); grid.Children.Add(c); }
        var blisterLabelQty = Label(PharmacyProfile.BlisterQtyLabel);
        blisterLabelQty.Margin = new Thickness(0, 0, 0, 4);
        var blisterLabelPrice = Label(PharmacyProfile.BlisterPriceLabel);
        blisterLabelPrice.Margin = new Thickness(0, 0, 0, 4);
        Cell(blisterLabelQty, 0, 0);
        Cell(blisterLabelPrice, 2, 0);
        Cell(_phBlisterQty, 0, 1);
        Cell(_phBlisterPrice, 2, 1);
        var packLabelQty = Label(PharmacyProfile.PackQtyLabel);
        packLabelQty.Margin = new Thickness(0, 10, 0, 4);
        var packLabelPrice = Label(PharmacyProfile.PackPriceLabel);
        packLabelPrice.Margin = new Thickness(0, 10, 0, 4);
        Cell(packLabelQty, 0, 2);
        Cell(packLabelPrice, 2, 2);
        Cell(_phPackQty, 0, 3);
        Cell(_phPackPrice, 2, 3);
        panel.Children.Add(grid);

        var chips = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var (title, qty, blister) in PharmacyProfile.PackTemplates)
        {
            var chip = PharmacyChip(title.Get());
            chip.Click += (_, _) => { _phPackTouched = true; (blister ? _phBlisterQty : _phPackQty).Text = qty; };
            chips.Children.Add(chip);
        }
        panel.Children.Add(chips);
        var autoHint = new ThemedText("NurFontCaption") { Text = PharmacyProfile.PriceAutoHint, TextWrapping = TextWrapping.Wrap };
        autoHint.Bind(TextBlock.ForegroundProperty, autoHint.GetResourceObservable("BrushTextSoft"));
        panel.Children.Add(autoHint);

        FillPharmacyPack(existing is null ? PharmacySaleUnits.Draft.Empty : PharmacySaleUnits.Read(ProductSaleUnits.For(existing.Id)));
    }

    private static string? PackNumber(decimal? v) => v is > 0 ? v.Value.ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")) : null;

    private void FillPharmacyPack(PharmacySaleUnits.Draft d)
    {
        _phBlisterQty.Text = PackNumber(d.BlisterQty);
        _phBlisterPrice.Text = PackNumber(d.BlisterPrice);
        _phPackQty.Text = PackNumber(d.PackQty);
        _phPackPrice.Text = PackNumber(d.PackPrice);
        _phPackOrig = CurrentPharmacyPack();
        _phPackTouched = false;
    }

    private static decimal? ToDecimal(double? v, int digits) => v is { } x && x > 0 && !double.IsInfinity(x) && !double.IsNaN(x) && x < (double)ProductSaleUnits.MaxFactor * 1000 ? Math.Round((decimal)x, digits) : null;

    /// <summary>Значения блока «Продажа блистером и упаковкой» из полей окна (множитель — целое число таблеток, цена — до копейки).</summary>
    private PharmacySaleUnits.Draft CurrentPharmacyPack() => new(
        ToDecimal(TryParseNumber(_phPackQty.Text), 4), ToDecimal(TryParseNumber(_phPackPrice.Text), 2),
        ToDecimal(TryParseNumber(_phBlisterQty.Text), 4), ToDecimal(TryParseNumber(_phBlisterPrice.Text), 2));

    /// <summary>Текст ошибки блока (до записи), либо null. Проверяется только когда блок виден и в нём что-то менялось.</summary>
    private string? PharmacyPackError() => PharmacyVisible && (_existing is null || _phPackTouched) ? PharmacySaleUnits.Validate(CurrentPharmacyPack()) : null;

    private void FillPharmacy(PharmacyInfo? info)
    {
        _phInn.Text = info?.Inn ?? "";
        _phForm.Text = info?.Form ?? "";
        _phDose.Text = info?.Dose ?? "";
        _phMaker.Text = info?.Maker ?? "";
        _phRx.IsChecked = info?.Rx == true;
    }

    /// <summary>Данные блока из полей окна. «Без рецепта» (rx_required = 0) пишется, только если сервер уже хранил отметку; у нового товара без галочки отметки нет совсем.</summary>
    private PharmacyInfo BuildPharmacyInfo() => new()
    {
        Inn = (_phInn.Text ?? "").Trim(),
        Form = (_phForm.Text ?? "").Trim(),
        Dose = (_phDose.Text ?? "").Trim(),
        Maker = (_phMaker.Text ?? "").Trim(),
        Rx = _phRx.IsChecked == true ? true : _phBase?.Rx is not null ? false : null,
    };

    private static string PharmacySignature(PharmacyInfo info) => JsonSerializer.Serialize(info.BuildAttributes());

    private void RememberPharmacyOriginal()
    {
        _phOrigAttrs = PharmacySignature(BuildPharmacyInfo());
        _phTouched = false;
    }

    /// <summary>Карточка с сервера (после открытия окна): подставляем значения, пока владелец сам блок не трогал.</summary>
    private void ApplyPharmacyFromDetail(JsonElement card)
    {
        if (!PharmacyVisible || _phTouched || _existing is null)
            return;
        PharmacyMetaStore.Remember(_existing.Id, card);
        _phBase = PharmacyInfo.Parse(card)?.Clone();
        FillPharmacy(_phBase);
        RememberPharmacyOriginal(); // подстановка из карточки — не правка владельца
        if (!_phPackTouched)
        {
            ProductSaleUnits.Remember(_existing.Id, card); // единицы продажи (блистер, упаковка) из свежей карточки
            FillPharmacyPack(PharmacySaleUnits.Read(ProductSaleUnits.For(_existing.Id)));
        }
    }

    /// <summary>Атрибуты лекарства в запрос: у нового товара — что заполнено, у существующего — только если владелец менял. Не сфера «Аптека» — запрос не меняется.</summary>
    private void ApplyPharmacyRequest(ProductEditRequest request)
    {
        if (!PharmacyVisible)
            return;
        // Единицы продажи: у нового товара — если что-то заполнено; у существующего — только если владелец менял поля. Список уходит целиком, единицы с сайта (id, штрихкод, опт) переносятся как есть.
        var pack = CurrentPharmacyPack();
        if (_existing is null ? !pack.IsEmpty : pack != _phPackOrig)
        {
            var existingUnits = _existing is null ? Array.Empty<ProductSaleUnits.Unit>() : ProductSaleUnits.For(_existing.Id).ToArray();
            request.SaleUnitsInput = PharmacySaleUnits.BuildInput(existingUnits, pack);
        }
        var info = BuildPharmacyInfo();
        var attrs = info.BuildAttributes();
        if (_existing is null ? attrs.Count == 0 : string.Equals(PharmacySignature(info), _phOrigAttrs, StringComparison.Ordinal))
            return;
        request.Attributes = attrs;
        request.PharmacyAttributes = true;
    }

    /// <summary>После записи существующей карточки: запомнить значения блока до следующей загрузки каталога.</summary>
    private void RememberPharmacyAfterSave(string productId)
    {
        if (!PharmacyVisible)
            return;
        PharmacyMetaStore.Set(productId, BuildPharmacyInfo());
        PharmacyMetaStore.SaveIfDirty();
    }

    /// <summary>«Обновить» после конфликта версий: подставить свежие значения блока.</summary>
    private void ApplyPharmacyFresh(JsonElement fresh)
    {
        if (!PharmacyVisible || _existing is null)
            return;
        PharmacyMetaStore.Remember(_existing.Id, fresh);
        _phBase = PharmacyInfo.Parse(fresh)?.Clone();
        FillPharmacy(_phBase);
        RememberPharmacyOriginal();
        ProductSaleUnits.Remember(_existing.Id, fresh);
        FillPharmacyPack(PharmacySaleUnits.Read(ProductSaleUnits.For(_existing.Id)));
    }
}
