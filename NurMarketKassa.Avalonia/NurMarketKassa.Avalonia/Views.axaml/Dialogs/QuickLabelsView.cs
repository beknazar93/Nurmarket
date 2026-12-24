using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-11-27 (владелец, фото программы Umag, страница «Печать»: «Видишь в Умаге как? Так же сделай»): «Быстрая печать» — режим по умолчанию вкладки «Ценники и штрихкоды».
/// Сверху кнопка «Печать» и переключатель «Этикетка / Ценник»; слева «Общая настройка ценника» (рамка, цена, штрихкод, доп. штрихкод, название магазина сверху, размер шрифта,
/// размер в мм); справа «Добавление товаров» (поиск по названию и штрихкоду, «Массовое добавление» списком штрихкодов, копии на товар); внизу живой предпросмотр — та же сцена
/// этикетки, что уходит на принтер (LabelSceneRenderer / BarcodeLabelService), поэтому что видно, то и напечатается. Расчёт (шаблон по галочкам, разбор штрихкодов, позиции) —
/// <see cref="QuickLabelPlan"/> (Infrastructure, с тестами); настройки — UserPreferences.QuickLabelsJson. Прежний полный функционал (карточки, A4, генерация, редактор, шаблоны) — в
/// режимах «Подробная печать», «Редактор», «Шаблоны» той же вкладки; кнопка «Расширенный редактор» открывает режим «Редактор».</summary>
public sealed class QuickLabelsView : UserControl
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private const double PxPerMm = 4.5;
    private const int PreviewCount = 4;
    private const int ShelfPreviewCount = 2; // в окне «Ценники на полки» — один ряд, чтобы помещался без прокрутки
    private const double WideWidth = 940;

    private QuickLabelSettings _settings = QuickLabelSettingsStore.Load();
    private readonly QuickLabelList _list = new();
    private LabelTemplate _basis = LabelTemplateStore.Load();
    private bool _init = true;
    private bool _busy;
    private bool _printersLoaded;
    private bool _wide;
    private readonly List<Bitmap> _bitmaps = new();
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };

    // шапка
    private readonly Button _printButton, _a4Button, _editorButton, _tagButton, _labelButton, _printerRefresh;
    private readonly ComboBox _printerCombo;
    // общая настройка
    private readonly TextBlock _settingsTitle;
    private readonly CheckBox _frame, _price, _barcode, _extra, _store;
    private readonly CheckBox _plu, _pluBarcode; // 2026-12-04: «ПЛУ крупно» и «Штрихкод по ПЛУ» весовых товаров
    private readonly TextBlock _frameText, _storeText;
    private readonly Slider _fontSlider;
    private readonly TextBlock _fontValue, _sizeCaption;
    private readonly Button _fontAuto;
    private readonly ComboBox _sizeCombo;
    private readonly NumericUpDown _widthBox, _heightBox;
    // добавление товаров
    private readonly TextBox _search, _bulk;
    private readonly StackPanel _results;
    private readonly NumericUpDown _copiesBox;
    private readonly Button _bulkAdd, _clear;
    private readonly TextBlock _listTitle, _listEmpty;
    private readonly StackPanel _listRows;
    // предпросмотр и состояние
    private readonly WrapPanel _previewStrip;
    private readonly TextBlock _previewCaption, _previewWarn, _status;
    private readonly Grid _cards;
    private readonly StackPanel _leftColumn = new();
    private readonly Border _settingsCard, _addCard, _previewCard;
    private readonly ScrollViewer _scroll;

    /// <summary>Кнопка «Расширенный редактор»: во вкладке переключает на режим «Редактор».</summary>
    public Action? OpenEditorRequested { get; set; }

    /// <summary>2026-12-07: «Расширенный редактор» при выбранном готовом шаблоне или шаблоне из «Моих» — открыть в редакторе именно его (копия и название).</summary>
    public Action<LabelTemplate, string>? EditTemplateRequested { get; set; }

    // 2026-12-03 (задача владельца «Ценники на полки»): тот же вид в отдельном окне — всегда «Ценник», вместо поиска и массового добавления свой отбор товаров.
    private readonly bool _shelf;
    private QuickLabelKind _keptKind;
    private string? _keptTemplate; // 2026-12-07: в «Ценниках на полки» шаблон всегда «по галочкам», выбранный в «Печати» остаётся прежним
    private readonly ComboBox _templateCombo;
    private readonly List<string> _templateIds = new();
    private readonly Control _templateGroup;
    private readonly TextBlock _templateHint;
    private readonly Control _kindSegment, _fontCaption, _fontRow, _sizeRow;
    private readonly StackPanel _addPanel;

    // 2026-12-07 (владелец: «добавь сверху как в складе весовые штучные итд»): фильтры «Единица продажи» и «Наличие» над поиском (в «Ценниках на полки» свои — в ShelfTagPicker).
    private readonly ProductKindFilterBar _kind = new("Quick");
    private const int AddAllLimit = 1000;

    /// <summary>Фильтры «Единица продажи» и «Наличие» (для проверок).</summary>
    public ProductKindFilterBar KindFilter => _kind;

    /// <summary>Товары, ценники которых отправлены на печать (термопринтер или A4).</summary>
    public event Action<IReadOnlyList<CatalogProductTileVm>>? Printed;

    public QuickLabelsView() : this(null)
    {
    }

    /// <summary><paramref name="shelfPicker"/> — отбор товаров окна «Ценники на полки»; null — обычная «Печать».</summary>
    internal QuickLabelsView(Control? shelfPicker)
    {
        _shelf = shelfPicker is not null;
        if (_shelf)
        {
            _keptKind = _settings.Kind;
            _keptTemplate = _settings.TemplateId;
            _settings.TemplateId = QuickLabelSettings.TemplateQuick; // 2026-12-07
            _settings.Kind = QuickLabelKind.Tag; // выбранный в «Печати» вид не меняется (см. FlushSave)
        }
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        FontFamily = new FontFamily("Segoe UI, Inter, Noto Sans");
        ClipToBounds = true;
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<ComboBox>()) { Setters = { new Avalonia.Styling.Setter(MinHeightProperty, 44.0) } });
        Styles.Add(new Avalonia.Styling.Style(x => x.OfType<NumericUpDown>()) { Setters = { new Avalonia.Styling.Setter(MinHeightProperty, 44.0) } });

        // ---- шапка: «Печать», A4, принтер | Этикетка / Ценник | Расширенный редактор
        _printButton = new Button { Height = 46, MinWidth = 140, Padding = new Thickness(20, 0), FontWeight = FontWeight.Bold, FontSize = 14.5, Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        _printButton.Classes.Add("sec-primary");
        _printButton.Content = Icon("printer-outline", T("Печать", "Басуу", "Print", "Yazdır", "Chop etish"));
        Mark(_printButton, "QuickPrintButton", T("Печать", "Басуу", "Print", "Yazdır", "Chop etish"));
        _printButton.Click += async (_, _) => await PrintAsync().ConfigureAwait(true);
        _a4Button = Ghost(T("Печать на A4", "A4 басуу", "Print on A4", "A4'e yazdır", "A4 ga chop etish"));
        Mark(_a4Button, "QuickA4Button", null);
        _a4Button.Click += async (_, _) => await OpenA4Async().ConfigureAwait(true);
        _printerCombo = new ComboBox { MinWidth = 200, MaxWidth = 300, PlaceholderText = T("Выбрать принтер…", "Принтерди тандоо…", "Choose a printer…", "Yazıcı seç…", "Printerni tanlash…") };
        Mark(_printerCombo, "QuickPrinterCombo", T("Принтер", "Принтер", "Printer", "Yazıcı", "Printer"));
        _printerCombo.SelectionChanged += (_, _) => PrinterChanged();
        _printerRefresh = Ghost("↻");
        _printerRefresh.MinWidth = 52;
        Mark(_printerRefresh, "QuickPrinterRefresh", T("Обновить список принтеров", "Принтерлердин тизмесин жаңыртуу", "Refresh the printer list", "Yazıcı listesini yenile", "Printerlar ro'yxatini yangilash"));
        _printerRefresh.Click += (_, _) => _ = LoadPrintersAsync();
        _labelButton = UiKit.Seg(KindText(QuickLabelKind.Label), false);
        _tagButton = UiKit.Seg(KindText(QuickLabelKind.Tag), true);
        _labelButton.MinHeight = _tagButton.MinHeight = 44;
        _labelButton.Name = "QuickKindLabel";
        _tagButton.Name = "QuickKindTag";
        _labelButton.Click += (_, _) => SetKind(QuickLabelKind.Label);
        _tagButton.Click += (_, _) => SetKind(QuickLabelKind.Tag);
        var kindSegment = UiKit.Segment(new StackPanel { Orientation = Orientation.Horizontal, Children = { _labelButton, _tagButton } });
        _kindSegment = kindSegment;
        // 2026-12-07 (владелец: «почему массовая печать открывает другое и другой редактор! где единый редактор? где шаблоны!»): «Печать» печатает выбранный шаблон — рабочий из
        // единого редактора, готовый, из «Моих шаблонов» или «Быстрый» (раскладка по галочкам — один из шаблонов).
        _templateCombo = new ComboBox { MinWidth = 240, MaxWidth = 340 };
        Mark(_templateCombo, "QuickTemplateCombo", T("Шаблон печати", "Басуу шаблону", "Print template", "Yazdırma şablonu", "Chop etish shabloni"));
        _templateCombo.SelectionChanged += (_, _) => TemplateChosen();
        var templateCaption = Caption(T("Шаблон", "Шаблон", "Template", "Şablon", "Shablon"));
        templateCaption.VerticalAlignment = VerticalAlignment.Center;
        templateCaption.Margin = new Thickness(0, 0, 8, 0);
        _templateGroup = new StackPanel { Orientation = Orientation.Horizontal, Children = { templateCaption, _templateCombo } };
        _editorButton = Ghost(T("Расширенный редактор", "Өркүндөтүлгөн редактор", "Advanced editor", "Gelişmiş düzenleyici", "Kengaytirilgan muharrir"));
        Mark(_editorButton, "QuickEditorButton", null);
        ToolTip.SetTip(_editorButton, T("Полный редактор этикетки: свои надписи, старая цена, скидка, логотип, шаблоны", "Этикетканын толук редактору: өз жазуулар, эски баа, арзандатуу, логотип, шаблондор",
            "The full label editor: your own captions, old price, discount, logo, templates", "Tam etiket düzenleyici: kendi yazılarınız, eski fiyat, indirim, logo, şablonlar", "Yorliqning to'liq muharriri: o'z yozuvlaringiz, eski narx, chegirma, logotip, shablonlar"));
        _editorButton.Click += (_, _) => OpenEditor();
        var header = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        foreach (var c in new Control[] { _printButton, _a4Button, _printerCombo, _printerRefresh, _templateGroup, kindSegment, _editorButton })
        {
            c.Margin = new Thickness(0, 0, 8, 8);
            c.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(c);
        }

        // ---- «Общая настройка ценника»
        _settingsTitle = Title("");
        _frameText = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 260 };
        _storeText = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 260 };
        _frame = Check(_frameText, "QuickFrame");
        _price = Check(new TextBlock { Text = T("Цена", "Баасы", "Price", "Fiyat", "Narx") }, "QuickPrice");
        _barcode = Check(new TextBlock { Text = T("Штрихкод", "Штрих-код", "Barcode", "Barkod", "Shtrix-kod") }, "QuickBarcode");
        _extra = Check(new TextBlock { Text = T("Доп. штрихкод", "Кошумча штрих-код", "Extra barcode", "Ek barkod", "Qo'shimcha shtrix-kod") }, "QuickExtraBarcode");
        ToolTip.SetTip(_extra, T("Если у товара есть дополнительные штрихкоды (упаковка, коробка) — на каждый из них печатается своя этикетка.", "Товарда кошумча штрих-коддор (таңгак, куту) болсо — алардын ар бирине өзүнчө этикетка басылат.",
            "If a product has extra barcodes (pack, box), a separate label is printed for each of them.", "Ürünün ek barkodları (paket, koli) varsa, her biri için ayrı etiket basılır.", "Mahsulotda qo'shimcha shtrix-kodlar (qadoq, quti) bo'lsa, ularning har biriga alohida yorliq chop etiladi."));
        _store = Check(_storeText, "QuickStore");
        // 2026-12-04 (владелец: «добавь возможность добавить плу весовых товаров в штрих коды и ценники»): обе выключены, видны при весовых товарах с ПЛУ.
        _plu = Check(new TextBlock { Text = T("ПЛУ крупно (весовые)", "ПЛУ чоң (салмактуулар)", "Large PLU (weighed)", "Büyük PLU (tartılı)", "Katta PLU (tortiladigan)"), TextWrapping = TextWrapping.Wrap, MaxWidth = 260 }, "QuickPlu");
        ToolTip.SetTip(_plu, T("Крупный номер ПЛУ внизу у весовых товаров. Штучные товары и товары без ПЛУ печатаются как раньше.",
            "Салмактуу товарларда ылдыйда чоң ПЛУ номери. Даана жана ПЛУсуз товарлар мурункудай басылат.",
            "A large PLU number at the bottom for weighed products. Piece goods and products without a PLU print as before.",
            "Tartılı ürünlerde altta büyük PLU numarası. Adetli ve PLU'suz ürünler eskisi gibi basılır.",
            "Tortiladigan mahsulotlarda pastda katta PLU raqami. Donali va PLU siz mahsulotlar avvalgidek chop etiladi."));
        _pluBarcode = Check(new TextBlock { Text = T("Штрихкод по ПЛУ (весовые)", "ПЛУ боюнча штрих-код (салмактуулар)", "PLU barcode (weighed)", "PLU barkodu (tartılı)", "PLU shtrix-kodi (tortiladigan)"), TextWrapping = TextWrapping.Wrap, MaxWidth = 260 }, "QuickPluBarcode");
        ToolTip.SetTip(_pluBarcode, T("Весовым товарам с ПЛУ печатается внутренний штрихкод кассы (29 + ПЛУ + 00000): при сканировании касса находит товар и спрашивает вес. В карточку товара код не записывается.",
            "ПЛУсу бар салмактуу товарларга кассанын ички штрих-коду басылат (29 + ПЛУ + 00000): сканерлегенде касса товарды таап, салмагын сурайт. Код товардын карточкасына жазылбайт.",
            "Weighed products with a PLU get the register's internal barcode (29 + PLU + 00000): when scanned, the register finds the product and asks for the weight. The code is not written to the product card.",
            "PLU'lu tartılı ürünlere kasanın dahili barkodu basılır (29 + PLU + 00000): okutulunca kasa ürünü bulur ve ağırlığı sorar. Kod ürün kartına yazılmaz.",
            "PLU li tortiladigan mahsulotlarga kassaning ichki shtrix-kodi chop etiladi (29 + PLU + 00000): skanerlanganda kassa mahsulotni topadi va vaznini so'raydi. Kod mahsulot kartochkasiga yozilmaydi."));
        foreach (var c in new[] { _frame, _price, _barcode, _extra, _store, _plu, _pluBarcode })
            c.IsCheckedChanged += (_, _) => FlagsChanged();
        var checks = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var c in new[] { _frame, _price, _barcode, _extra, _store, _plu, _pluBarcode })
        {
            c.Margin = new Thickness(0, 0, 16, 0);
            checks.Children.Add(c);
        }

        _fontSlider = new Slider { Minimum = QuickLabelPlan.MinFontSize, Maximum = QuickLabelPlan.MaxFontSize, TickFrequency = 1, IsSnapToTickEnabled = true, MinHeight = 44, VerticalAlignment = VerticalAlignment.Center, MinWidth = 140 };
        Mark(_fontSlider, "QuickFontSlider", T("Размер шрифта названия и цены", "Аталыштын жана баанын шрифт өлчөмү", "Name and price font size", "Ad ve fiyat yazı boyutu", "Nom va narx shrifti o'lchami"));
        _fontSlider.PropertyChanged += (_, e) => { if (e.Property == RangeBase.ValueProperty) FontChanged(); };
        _fontValue = new TextBlock { FontSize = 13.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, MinWidth = 52, TextAlignment = TextAlignment.Center };
        Soft(_fontValue, false);
        _fontAuto = Ghost(T("По размеру", "Өлчөмү боюнча", "Auto", "Boyuta göre", "O'lchamga qarab"));
        Mark(_fontAuto, "QuickFontAuto", null);
        ToolTip.SetTip(_fontAuto, T("Подобрать размер шрифта по размеру этикетки", "Шрифт өлчөмүн этикетканын өлчөмү боюнча тандоо", "Pick the font size by the label size", "Yazı boyutunu etiket boyutuna göre seç", "Shrift o'lchamini yorliq o'lchamiga qarab tanlash"));
        _fontAuto.Click += (_, _) => { _settings.Active.FontSize = 0; SyncFont(); Changed(); };
        var fontRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        fontRow.Children.Add(_fontSlider);
        Grid.SetColumn(_fontValue, 1);
        fontRow.Children.Add(_fontValue);
        _fontAuto.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(_fontAuto, 2);
        fontRow.Children.Add(_fontAuto);

        _sizeCaption = Caption("");
        _sizeCombo = new ComboBox { MinWidth = 150 };
        foreach (var (w, h) in QuickLabelPlan.SizePresets)
            _sizeCombo.Items.Add(QuickLabelPlan.SizeText(w, h) + " " + T("мм", "мм", "mm", "mm", "mm"));
        _sizeCombo.Items.Add(T("Свой размер", "Жеке өлчөм", "Custom size", "Özel boyut", "Maxsus o'lcham"));
        Mark(_sizeCombo, "QuickSizeCombo", T("Размер", "Өлчөм", "Size", "Boyut", "O'lcham"));
        _sizeCombo.SelectionChanged += (_, _) => SizePresetChanged();
        _widthBox = Num((decimal)QuickLabelPlan.MinWidthMm, (decimal)QuickLabelPlan.MaxWidthMm);
        _heightBox = Num((decimal)QuickLabelPlan.MinHeightMm, (decimal)QuickLabelPlan.MaxHeightMm);
        Mark(_widthBox, "QuickWidth", T("Ширина, мм", "Туурасы, мм", "Width, mm", "Genişlik, mm", "Eni, mm"));
        Mark(_heightBox, "QuickHeight", T("Высота, мм", "Бийиктиги, мм", "Height, mm", "Yükseklik, mm", "Balandligi, mm"));
        _widthBox.ValueChanged += (_, _) => CustomSizeChanged();
        _heightBox.ValueChanged += (_, _) => CustomSizeChanged();
        var sizeRow = new WrapPanel { Orientation = Orientation.Horizontal };
        _sizeCombo.Margin = new Thickness(0, 0, 10, 6);
        sizeRow.Children.Add(_sizeCombo);
        var sizeNums = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 0, 6), Children = { _widthBox, new TextBlock { Text = "×", VerticalAlignment = VerticalAlignment.Center, FontSize = 15 }, _heightBox } };
        sizeRow.Children.Add(sizeNums);

        var fontCaption = Caption(T("Размер шрифта названия и цены", "Аталыштын жана баанын шрифт өлчөмү", "Name and price font size", "Ad ve fiyat yazı boyutu", "Nom va narx shrifti o'lchami"));
        _fontCaption = fontCaption;
        _fontRow = fontRow;
        _sizeRow = sizeRow;
        _templateHint = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        Soft(_templateHint, false);
        _settingsCard = Card(new StackPanel { Spacing = 6, Children = { _settingsTitle, _templateHint, checks, fontCaption, fontRow, _sizeCaption, sizeRow } });

        // ---- «Добавление товаров»
        _search = new TextBox
        {
            Watermark = T("Поиск по названию и штрихкоду", "Аталышы жана штрих-коду боюнча издөө", "Search by name and barcode", "Ad ve barkoda göre ara", "Nomi va shtrix-kodi bo'yicha qidirish"),
            MinHeight = 44, CornerRadius = new CornerRadius(10), FontSize = 14, VerticalContentAlignment = VerticalAlignment.Center,
            InnerLeftContent = SoftIcon("magnify", 16, new Thickness(10, 0, 4, 0)),
        };
        Mark(_search, "QuickSearch", (string)_search.Watermark!);
        _search.InnerRightContent = new NurMarketKassa.AvaloniaHost.Controls.CameraScanButton(_search, size: 36); // 2026-12-13: камера — в поле поиска/скана (код + Enter)
        _search.TextChanged += (_, _) => { _searchTimer.Stop(); _searchTimer.Start(); };
        _search.KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Enter)
                return;
            e.Handled = true;
            AddFromSearchBox();
        };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); ShowResults(); };
        _results = new StackPanel { Spacing = 4, IsVisible = false };
        var bulkCaption = Caption(T("Массовое добавление", "Көп кошуу", "Bulk add", "Toplu ekleme", "Ommaviy qo'shish"));
        _bulk = new TextBox
        {
            Watermark = T("Отсканируйте или введите штрихкоды", "Штрих-коддорду сканерлеңиз же киргизиңиз", "Scan or enter barcodes", "Barkodları okutun veya girin", "Shtrix-kodlarni skanerlang yoki kiriting"),
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 84, MaxHeight = 140, CornerRadius = new CornerRadius(10), FontSize = 14,
        };
        Mark(_bulk, "QuickBulk", (string)_bulk.Watermark!);
        ToolTip.SetTip(_bulk, T("Коды — через пробел, запятую или с новой строки. Один и тот же код несколько раз — столько копий.", "Коддор — боштук, үтүр же жаңы сап менен. Бир эле код бир нече жолу — ошончо көчүрмө.",
            "Codes separated by a space, comma or new line. The same code several times means that many copies.", "Kodlar boşluk, virgül veya yeni satırla ayrılır. Aynı kod birkaç kez yazılırsa o kadar kopya basılır.", "Kodlar bo'sh joy, vergul yoki yangi qator bilan. Bir xil kod bir necha marta — shuncha nusxa."));
        _copiesBox = new NumericUpDown { Minimum = 1, Maximum = QuickLabelPlan.MaxCopies, Value = 1, Increment = 1, FormatString = "0", Width = 118, MinHeight = 44 };
        Mark(_copiesBox, "QuickCopies", T("Копий на товар", "Ар бир товарга көчүрмө", "Copies per product", "Ürün başına kopya", "Har bir mahsulotga nusxa"));
        _bulkAdd = new Button { MinHeight = 44, MinWidth = 120, Padding = new Thickness(18, 0), FontWeight = FontWeight.SemiBold, Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Content = T("Добавить", "Кошуу", "Add", "Ekle", "Qo'shish") };
        _bulkAdd.Classes.Add("sec-primary");
        Mark(_bulkAdd, "QuickBulkAdd", T("Добавить", "Кошуу", "Add", "Ekle", "Qo'shish"));
        _bulkAdd.Click += (_, _) => BulkAdd(_bulk.Text);
        var bulkRow = new WrapPanel { Orientation = Orientation.Horizontal };
        var copiesCaption = Caption(T("Копий на товар", "Ар бир товарга көчүрмө", "Copies per product", "Ürün başına kopya", "Har bir mahsulotga nusxa"));
        copiesCaption.VerticalAlignment = VerticalAlignment.Center;
        copiesCaption.Margin = new Thickness(0, 0, 8, 6);
        _copiesBox.Margin = new Thickness(0, 0, 12, 6);
        _bulkAdd.Margin = new Thickness(0, 0, 0, 6);
        bulkRow.Children.Add(copiesCaption);
        bulkRow.Children.Add(_copiesBox);
        bulkRow.Children.Add(_bulkAdd);
        // 2026-12-13: «подряд» — каждый код с камеры сразу добавляется копиями в список (как строка в «Массовом добавлении»).
        bulkRow.Children.Add(new NurMarketKassa.AvaloniaHost.Controls.CameraScanButton(null, continuous: true, size: 44) { SinkOverride = code => BulkAdd(code), Margin = new Thickness(8, 0, 0, 6) });
        _listTitle = new ThemedText("NurFontBody") { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        Bind(_listTitle, TextBlock.ForegroundProperty, "BrushText");
        _clear = Ghost(T("Очистить", "Тазалоо", "Clear", "Temizle", "Tozalash"));
        Mark(_clear, "QuickClear", null);
        _clear.Click += (_, _) => { _list.Clear(); ListChanged(); };
        var listHead = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 4, 0, 0) };
        listHead.Children.Add(_listTitle);
        _clear.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(_clear, 1);
        listHead.Children.Add(_clear);
        _listEmpty = new TextBlock
        {
            FontSize = 13, TextWrapping = TextWrapping.Wrap,
            Text = T("Список пуст. Найдите товар или вставьте штрихкоды — внизу показан образец этикетки.", "Тизме бош. Товарды издеңиз же штрих-коддорду коюңуз — төмөндө этикетканын үлгүсү көрсөтүлөт.",
                "The list is empty. Find a product or paste barcodes — a sample label is shown below.", "Liste boş. Bir ürün bulun veya barkodları yapıştırın — aşağıda örnek etiket gösterilir.", "Ro'yxat bo'sh. Mahsulotni toping yoki shtrix-kodlarni qo'ying — pastda yorliq namunasi ko'rsatiladi."),
        };
        Soft(_listEmpty, true);
        _listRows = new StackPanel { Spacing = 4 };
        var listScroll = new ScrollViewer { Content = _listRows, MaxHeight = 240, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _addPanel = new StackPanel
        {
            Spacing = 6,
            Children = { Title(T("Добавление товаров", "Товар кошуу", "Add products", "Ürün ekleme", "Mahsulot qo'shish")), _kind, _search, _results, bulkCaption, _bulk, bulkRow, listHead, _listEmpty, listScroll },
        };
        _kind.Changed += () => { _searchTimer.Stop(); ShowResults(); };
        if (shelfPicker is not null)
        {
            _kind.IsVisible = false; // 2026-12-07: у «Ценников на полки» свои фильтры в отборе товаров
            _search.IsVisible = bulkCaption.IsVisible = _bulk.IsVisible = _bulkAdd.IsVisible = false;
            kindSegment.IsVisible = _editorButton.IsVisible = _templateGroup.IsVisible = false;
            _addPanel.Children.Insert(1, shelfPicker);
            _listEmpty.Text = T("Список пуст. Отметьте товары выше или отсканируйте штрихкод.", "Тизме бош. Жогорудан товарларды тандаңыз же штрих-кодду сканерлеңиз.",
                "The list is empty. Pick products above or scan a barcode.", "Liste boş. Yukarıdan ürün seçin veya barkod okutun.", "Ro'yxat bo'sh. Yuqoridan mahsulot tanlang yoki shtrix-kodni skanerlang.");
        }
        _addCard = Card(_addPanel);

        // ---- предпросмотр
        _previewStrip = new WrapPanel { Orientation = Orientation.Horizontal };
        _previewCaption = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
        Soft(_previewCaption, false);
        _previewWarn = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        Bind(_previewWarn, TextBlock.ForegroundProperty, "BrushWarning");
        _previewCard = Card(new StackPanel { Spacing = _shelf ? 2 : 6, Children = { Title(T("Предпросмотр", "Алдын ала көрүү", "Preview", "Önizleme", "Oldindan ko'rish")), _previewStrip, _previewCaption, _previewWarn } });
        if (_shelf)
            _previewCard.Padding = new Thickness(14, 6); // 2026-12-03: плотнее, чтобы помещался и на экране 1024×768

        _cards = new Grid();
        _status = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 8, 0, 0) };
        Bind(_status, TextBlock.ForegroundProperty, "BrushText");
        AutomationProperties.SetAutomationId(_status, "QuickStatus");
        _scroll = new ScrollViewer
        {
            Content = new StackPanel { Margin = new Thickness(0, 0, 12, 0), Children = { _cards, _status } }, // 2026-11-27: справа поле под полосу прокрутки — она не лежит на кнопках
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        root.Children.Add(header);
        Grid.SetRow(_scroll, 1);
        root.Children.Add(_scroll);
        Content = root;

        _previewTimer.Tick += (_, _) => RefreshPreview();
        _saveTimer.Tick += (_, _) => FlushSave();
        SizeChanged += (_, e) => { if (e.WidthChanged) ApplyLayout(e.NewSize.Width); };
        if (_shelf)
        {
            _scroll.SizeChanged += (_, _) => FitShelfPreview();
            _settingsCard.SizeChanged += (_, _) => FitShelfPreview();
            _previewCard.SizeChanged += (_, _) => FitShelfPreview();
        }
        AttachedToVisualTree += (_, _) =>
        {
            _basis = LabelTemplateStore.Load();
            if (!_printersLoaded)
                _ = LoadPrintersAsync();
            ApplyLayout(Bounds.Width > 0 ? Bounds.Width : 1000);
            RefreshPreview();
        };
        DetachedFromVisualTree += (_, _) => FlushSave();
        ApplyLayout(1000);
        SyncFromSettings();
        ListChanged();
        _init = false;
    }

    // ------------------------------------------------------------------ состояние для проверок и вкладки

    /// <summary>2026-12-04: окно печати из накладной — кнопки «Расширенный редактор» в нём нет (редактор — режим вкладки склада).</summary>
    internal void HideEditorButton() => _editorButton.IsVisible = false;

    /// <summary>Настройки (рабочая копия; сохраняются сами).</summary>
    public QuickLabelSettings Settings => _settings;

    /// <summary>Список «Добавление товаров».</summary>
    public IReadOnlyList<QuickEntry> Entries => _list.Items;

    /// <summary>Строка состояния (последнее сообщение).</summary>
    public string StatusText => _status.Text ?? "";

    /// <summary>Сколько картинок сейчас в предпросмотре.</summary>
    public int PreviewImages => _previewStrip.Children.Count;

    public Panel PreviewStrip => _previewStrip;
    public Button PrintButton => _printButton;
    public Button A4Button => _a4Button;
    public TextBox SearchBox => _search;
    public TextBox BulkBox => _bulk;
    public bool PreviewWarningShown => _previewWarn.IsVisible;

    /// <summary>Применить сохранённые настройки заново (вкладку показали снова: настройки могли прийти с другого компьютера магазина).</summary>
    public void Refresh()
    {
        if (_saveTimer.IsEnabled)
            return; // свои правки ещё не записаны — не затираем
        _settings = QuickLabelSettingsStore.Load();
        if (_shelf)
        {
            _keptKind = _settings.Kind;
            _keptTemplate = _settings.TemplateId;
            _settings.TemplateId = QuickLabelSettings.TemplateQuick;
            _settings.Kind = QuickLabelKind.Tag;
        }
        _basis = LabelTemplateStore.Load();
        SyncFromSettings();
        RefreshPreview();
    }

    // ------------------------------------------------------------------ настройки

    private static string KindText(QuickLabelKind kind) => kind == QuickLabelKind.Tag
        ? T("Ценник", "Баа белгиси", "Price tag", "Fiyat etiketi", "Narx yorlig'i")
        : T("Этикетка", "Этикетка", "Label", "Etiket", "Yorliq");

    public void SetKind(QuickLabelKind kind)
    {
        if (_settings.Kind == kind && !_init)
        {
            SyncFromSettings();
            return;
        }
        _settings.Kind = kind;
        SyncFromSettings();
        Changed();
    }

    private void SyncFromSettings()
    {
        var was = _init;
        _init = true;
        try
        {
            var p = _settings.Active;
            var tag = _settings.Kind == QuickLabelKind.Tag;
            UiKit.SetActive(_tagButton, tag);
            UiKit.SetActive(_labelButton, !tag);
            _tagButton.Classes.Set("active", tag);
            _labelButton.Classes.Set("active", !tag);
            _settingsTitle.Text = tag
                ? T("Общая настройка ценника", "Баа белгисин жалпы жөндөө", "General price tag settings", "Genel fiyat etiketi ayarı", "Narx yorlig'ining umumiy sozlamasi")
                : T("Общая настройка этикетки", "Этикетканы жалпы жөндөө", "General label settings", "Genel etiket ayarı", "Yorliqning umumiy sozlamasi");
            _frameText.Text = tag
                ? T("Рамка вокруг ценника", "Баа белгисин курчаган рамка", "Frame around the price tag", "Fiyat etiketi çerçevesi", "Narx yorlig'i atrofida ramka")
                : T("Рамка вокруг этикетки", "Этикетканы курчаган рамка", "Frame around the label", "Etiket çerçevesi", "Yorliq atrofida ramka");
            _sizeCaption.Text = tag
                ? T("Размер ценника, мм", "Баа белгисинин өлчөмү, мм", "Price tag size, mm", "Fiyat etiketi boyutu, mm", "Narx yorlig'i o'lchami, mm")
                : T("Размер этикетки, мм", "Этикетка өлчөмү, мм", "Label size, mm", "Etiket boyutu, mm", "Yorliq o'lchami, mm");
            var store = (UserPreferences.Instance.StoreName ?? "").Trim();
            _storeText.Text = T("Название магазина сверху", "Дүкөндүн аталышы жогоруда", "Store name at the top", "Üstte mağaza adı", "Tepada do'kon nomi") + (store.Length > 0 ? $" ({store})" : "");
            _store.IsEnabled = store.Length > 0;
            if (store.Length == 0)
                ToolTip.SetTip(_store, T("Название магазина не задано в настройках.", "Дүкөндүн аталышы жөндөөлөрдө көрсөтүлгөн эмес.", "The store name is not set in the settings.", "Mağaza adı ayarlarda belirtilmemiş.", "Do'kon nomi sozlamalarda ko'rsatilmagan."));
            _frame.IsChecked = p.Frame;
            _price.IsChecked = p.Price;
            _barcode.IsChecked = p.Barcode;
            _extra.IsChecked = p.ExtraBarcode;
            _store.IsChecked = p.Store && store.Length > 0;
            _plu.IsChecked = p.Plu; // 2026-12-04
            _pluBarcode.IsChecked = p.PluBarcode;
            _pluBarcode.IsEnabled = p.Barcode;
            UpdatePluUi();
            SyncTemplateUi();
            SyncFont();
            _widthBox.Value = (decimal)p.WidthMm;
            _heightBox.Value = (decimal)p.HeightMm;
            var preset = QuickLabelPlan.PresetIndex(p.WidthMm, p.HeightMm);
            _sizeCombo.SelectedIndex = preset >= 0 ? preset : QuickLabelPlan.SizePresets.Length;
        }
        finally
        {
            _init = was;
        }
    }

    // ------------------------------------------------------------------ шаблон печати (2026-12-07)

    private void FillTemplates()
    {
        var items = new List<(string Id, string Text)>();
        void Add(string id, string text) => items.Add((id, text));
        Add(QuickLabelSettings.TemplateWork, QuickLabelPlan.WorkTemplateName);
        Add(QuickLabelSettings.TemplateQuick, T("Быстрая: по галочкам", "Тез: белгилер боюнча", "Quick: by ticks", "Hızlı: işaretlere göre", "Tezkor: belgilar bo'yicha"));
        foreach (var p in LabelDesignPresets.All)
            Add("preset:" + p.Id, p.Name());
        foreach (var m in LabelDesignLibrary.Shared)
            Add("mine:" + m.Name, T("Мой: ", "Менин: ", "Mine: ", "Benim: ", "Mening: ") + m.Name);
        // 2026-12-07: список не изменился — не трогаем: очистка во время выбора (SelectionChanged) роняла Avalonia (ArgumentOutOfRange).
        if (items.Select(i => i.Id).SequenceEqual(_templateIds) && items.Select(i => i.Text).SequenceEqual(_templateCombo.Items.OfType<string>()))
            return;
        _templateIds.Clear();
        _templateCombo.Items.Clear();
        foreach (var (id, text) in items)
        {
            _templateIds.Add(id);
            _templateCombo.Items.Add(text);
        }
    }

    /// <summary>Выбранный шаблон — в списке; галочки, размер и шрифт показываются только у «Быстрой» (у остальных их задаёт сам шаблон).</summary>
    private void SyncTemplateUi(bool refill = true)
    {
        if (_shelf)
            return;
        var was = _init;
        _init = true;
        try
        {
            if (refill) // из самого выбора список не перестраиваем
                FillTemplates();
            var at = _templateIds.IndexOf(_settings.Template);
            _templateCombo.SelectedIndex = at >= 0 ? at : 0; // шаблон удалён или переименован — рабочий (так его и печатает QuickLabelPlan)
            var quick = _settings.UsesQuickLayout;
            _kindSegment.IsVisible = quick;
            _frame.IsVisible = _price.IsVisible = _barcode.IsVisible = _store.IsVisible = quick;
            _fontCaption.IsVisible = _fontRow.IsVisible = _sizeCaption.IsVisible = _sizeRow.IsVisible = quick;
            _templateHint.IsVisible = !quick;
            if (!quick)
            {
                QuickLabelPlan.ResolveTemplate(_settings.Template, _basis, out var name);
                _settingsTitle.Text = T("Печать по шаблону", "Шаблон боюнча басуу", "Printing by template", "Şablonla yazdırma", "Shablon bo'yicha chop etish");
                _templateHint.Text = T($"Размер, шрифты и расположение берутся из шаблона «{name}». Изменить их — «Расширенный редактор».",
                    $"Өлчөм, шрифттер жана жайгашуу «{name}» шаблонунан алынат. Өзгөртүү үчүн — «Өркүндөтүлгөн редактор».",
                    $"Size, fonts and layout come from the template “{name}”. To change them, use the “Advanced editor”.",
                    $"Boyut, yazı tipleri ve yerleşim «{name}» şablonundan alınır. Değiştirmek için «Gelişmiş düzenleyici».",
                    $"O'lcham, shriftlar va joylashuv «{name}» shablonidan olinadi. O'zgartirish uchun — «Kengaytirilgan muharrir».");
            }
        }
        finally
        {
            _init = was;
        }
    }

    private void TemplateChosen()
    {
        if (_init || _templateCombo.SelectedIndex < 0 || _templateCombo.SelectedIndex >= _templateIds.Count)
            return;
        var id = _templateIds[_templateCombo.SelectedIndex];
        if (id == _settings.Template)
            return;
        _settings.TemplateId = id;
        SyncTemplateUi(refill: false);
        Changed();
    }

    /// <summary>«Расширенный редактор»: у готового шаблона и шаблона из «Моих» открывается он сам, иначе — рабочий шаблон редактора.</summary>
    private void OpenEditor()
    {
        if (!_settings.UsesQuickLayout && _settings.Template != QuickLabelSettings.TemplateWork && EditTemplateRequested is { } edit)
        {
            var template = QuickLabelPlan.ResolveTemplate(_settings.Template, _basis, out var name);
            edit(template, name);
            return;
        }
        OpenEditorRequested?.Invoke();
    }

    private void SyncFont()
    {
        var was = _init;
        _init = true;
        try
        {
            var p = _settings.Active;
            var size = QuickLabelPlan.EffectiveFontSize(p);
            _fontSlider.Value = size;
            _fontValue.Text = size.ToString("0", CultureInfo.CurrentCulture) + " " + T("пт", "пт", "pt", "pt", "pt");
            _fontAuto.IsEnabled = p.FontSize > 0;
        }
        finally
        {
            _init = was;
        }
    }

    private void FlagsChanged()
    {
        if (_init)
            return;
        var p = _settings.Active;
        p.Frame = _frame.IsChecked == true;
        p.Price = _price.IsChecked == true;
        p.Barcode = _barcode.IsChecked == true;
        p.ExtraBarcode = _extra.IsChecked == true;
        p.Store = _store.IsChecked == true;
        var pluBarcodeWas = p.PluBarcode;
        p.Plu = _plu.IsChecked == true; // 2026-12-04
        p.PluBarcode = _pluBarcode.IsChecked == true;
        _pluBarcode.IsEnabled = p.Barcode;
        Changed();
        if (pluBarcodeWas != p.PluBarcode)
            ListChanged(); // подписи кодов в списке
    }

    /// <summary>2026-12-04: настройки ПЛУ видны, когда в каталоге есть весовые товары с ПЛУ (или уже включены) — в остальных магазинах вид прежний.</summary>
    private void UpdatePluUi()
    {
        var p = _settings.Active;
        var any = PluLabels.AnyIn(CatalogCacheService.Products);
        _plu.IsVisible = any || p.Plu;
        _pluBarcode.IsVisible = any || p.PluBarcode;
    }

    private void FontChanged()
    {
        if (_init)
            return;
        var p = _settings.Active;
        var value = Math.Round(_fontSlider.Value);
        if (Math.Abs(value - QuickLabelPlan.EffectiveFontSize(p)) < 0.5)
            return;
        p.FontSize = value;
        SyncFont();
        Changed();
    }

    private void SizePresetChanged()
    {
        if (_init || _sizeCombo.SelectedIndex < 0)
            return;
        if (_sizeCombo.SelectedIndex < QuickLabelPlan.SizePresets.Length)
        {
            var (w, h) = QuickLabelPlan.SizePresets[_sizeCombo.SelectedIndex];
            var p = _settings.Active;
            p.WidthMm = w;
            p.HeightMm = h;
            _init = true;
            _widthBox.Value = (decimal)w;
            _heightBox.Value = (decimal)h;
            _init = false;
            SyncFont(); // шрифт «по размеру» пересчитался
        }
        Changed();
    }

    private void CustomSizeChanged()
    {
        if (_init || _widthBox.Value is not { } w || _heightBox.Value is not { } h)
            return;
        var p = _settings.Active;
        p.WidthMm = (double)w;
        p.HeightMm = (double)h;
        p.Normalize();
        var preset = QuickLabelPlan.PresetIndex(p.WidthMm, p.HeightMm);
        _init = true;
        _sizeCombo.SelectedIndex = preset >= 0 ? preset : QuickLabelPlan.SizePresets.Length;
        _init = false;
        SyncFont();
        Changed();
    }

    private void Changed()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
        SchedulePreview();
    }

    /// <summary>Записать отложенные правки настроек сейчас (перед открытием «Ценников на полки»).</summary>
    internal void Flush()
    {
        if (_saveTimer.IsEnabled)
            FlushSave();
    }

    private void FlushSave()
    {
        _saveTimer.Stop();
        if (!_shelf)
        {
            QuickLabelSettingsStore.Save(_settings);
            return;
        }
        // 2026-12-03: из «Ценников на полки» сохраняются только настройки самого ценника; вид, выбранный в «Печати», остаётся прежним.
        var stored = QuickLabelSettingsStore.Load();
        _keptKind = stored.Kind;
        _keptTemplate = stored.TemplateId; // 2026-12-07: выбранный в «Печати» шаблон тоже не меняется
        _settings.Kind = _keptKind;
        _settings.TemplateId = _keptTemplate;
        QuickLabelSettingsStore.Save(_settings);
        _settings.Kind = QuickLabelKind.Tag;
        _settings.TemplateId = QuickLabelSettings.TemplateQuick;
    }

    // ------------------------------------------------------------------ добавление товаров

    private int DefaultCopies => (int)Math.Clamp(_copiesBox.Value ?? 1, 1, QuickLabelPlan.MaxCopies);

    /// <summary>Добавить товар в список (повторное добавление прибавляет копии).</summary>
    public void AddProduct(CatalogProductTileVm product, string? code = null, int copies = 0)
    {
        _list.Add(product, code, copies > 0 ? copies : DefaultCopies);
        ListChanged();
    }

    /// <summary>Позиции из приёмки и склада (товар, штрихкод, копии; копии ≤ 0 — «по умолчанию»). Возвращает пояснение (товаров нет в каталоге), если есть.</summary>
    public string? AddItems(IReadOnlyList<(string ProductId, string? Barcode, int Copies)> items)
    {
        var byId = new Dictionary<string, CatalogProductTileVm>(StringComparer.Ordinal);
        foreach (var p in CatalogCacheService.Products)
            byId[p.Id] = p;
        int missing = 0, capped = 0;
        foreach (var it in items)
        {
            if (!byId.TryGetValue(it.ProductId ?? "", out var product))
            {
                missing++;
                continue;
            }
            var code = string.IsNullOrWhiteSpace(it.Barcode) || string.Equals(it.Barcode.Trim(), product.Barcode?.Trim(), StringComparison.OrdinalIgnoreCase) ? null : it.Barcode.Trim();
            if (it.Copies > QuickLabelPlan.MaxCopies)
                capped++;
            _list.Add(product, code, it.Copies > 0 ? it.Copies : DefaultCopies);
        }
        ListChanged();
        var notes = new List<string>();
        if (missing > 0)
            notes.Add(T($"{missing} товаров нет в каталоге кассы — обновите Склад.", $"{missing} товар кассанын каталогунда жок — Кампаны жаңыртыңыз.", $"{missing} products are not in the register catalog — refresh the Warehouse.", $"{missing} ürün kasa kataloğunda yok — Depoyu yenileyin.", $"{missing} ta mahsulot kassa katalogida yo'q — Omborni yangilang."));
        if (capped > 0)
            notes.Add(T($"У {capped} товаров копий больше 99 — напечатано по 99.", $"{capped} товарда көчүрмө 99дан көп — 99дан басылат.", $"{capped} products need more than 99 copies — 99 each will be printed.", $"{capped} üründe 99'dan fazla kopya var — 99'ar basılacak.", $"{capped} ta mahsulotda nusxa 99 dan ko'p — 99 tadan chop etiladi."));
        var note = notes.Count == 0 ? null : string.Join(" ", notes);
        if (note != null)
            SetStatus(note);
        return note;
    }

    /// <summary>Массовое добавление: штрихкоды через пробел, запятую или с новой строки; ненайденные — в сообщении.</summary>
    public QuickBulkResult BulkAdd(string? text)
    {
        var codes = QuickLabelPlan.ParseBarcodes(text);
        var result = QuickLabelPlan.ResolveBarcodes(codes, LookupCode, DefaultCopies);
        foreach (var e in result.Found)
            _list.Add(e.Product, e.Code, e.Copies);
        ListChanged();
        if (codes.Count == 0)
            SetStatus(T("Введите или отсканируйте штрихкоды.", "Штрих-коддорду киргизиңиз же сканерлеңиз.", "Enter or scan barcodes.", "Barkodları girin veya okutun.", "Shtrix-kodlarni kiriting yoki skanerlang."));
        else
        {
            var msg = T($"Добавлено товаров: {result.Found.Count}.", $"Товар кошулду: {result.Found.Count}.", $"Products added: {result.Found.Count}.", $"Eklenen ürün: {result.Found.Count}.", $"Qo'shilgan mahsulotlar: {result.Found.Count}.");
            if (result.Unknown.Count > 0)
                msg += " " + QuickLabelPlan.UnknownMessage(result.Unknown);
            SetStatus(msg);
        }
        if (result.Unknown.Count == 0)
            _bulk.Text = "";
        else
            _bulk.Text = string.Join(Environment.NewLine, result.Unknown); // в поле остаются только не найденные — их можно поправить и добавить снова
        return result;
    }

    /// <summary>Товар по коду: основной, дополнительный, штрихкод размера, артикул (как ищет касса). Точный код возвращается, если он не основной.</summary>
    internal static (CatalogProductTileVm Product, string? Code)? LookupCode(string code)
    {
        var hit = ProductCodeLookup.FindLocal(code, allowWeightLabel: false);
        if (hit is null)
            return null;
        if (hit.Variant?.Barcode is { Length: > 0 } variantCode)
            return (hit.Product, variantCode.Trim());
        var choice = BarcodePrintCatalog.Choices(hit.Product).FirstOrDefault(c => string.Equals(c.Code, ProductCodeLookup.Normalize(code), StringComparison.OrdinalIgnoreCase));
        return (hit.Product, choice is { IsMain: false } ? choice.Code : null);
    }

    private void AddFromSearchBox()
    {
        var text = (_search.Text ?? "").Trim();
        if (text.Length == 0)
            return;
        // скан штрихкода (цифры + Enter): добавляем точный товар; иначе — первый из найденных по названию
        if (text.Length >= 6 && text.All(char.IsAsciiDigit) && LookupCode(text) is { } exact)
        {
            _list.Add(exact.Product, exact.Code, DefaultCopies);
            AfterAdded(exact.Product);
            return;
        }
        var first = BarcodePrintCatalog.Search(CatalogCacheService.Products, text, BarcodeFilter.All, null, _kind.SaleUnit, _kind.Stock).FirstOrDefault();
        if (first is null)
        {
            SetStatus(T($"Не найден: {text}", $"Табылган жок: {text}", $"Not found: {text}", $"Bulunamadı: {text}", $"Topilmadi: {text}"));
            return;
        }
        _list.Add(first, null, DefaultCopies);
        AfterAdded(first);
    }

    private void AfterAdded(CatalogProductTileVm product)
    {
        _search.Text = "";
        _results.Children.Clear();
        _results.IsVisible = false;
        ListChanged();
        SetStatus("＋ " + product.Title);
    }

    private void ShowResults()
    {
        _results.Children.Clear();
        var text = (_search.Text ?? "").Trim();
        var byKind = _kind.IsActive && !_shelf; // 2026-12-07: выбран фильтр — список виден и без поискового слова
        if (text.Length == 0 && !byKind)
        {
            _results.IsVisible = false;
            return;
        }
        var found = BarcodePrintCatalog.Search(CatalogCacheService.Products, text, BarcodeFilter.All, null, _kind.SaleUnit, _kind.Stock);
        foreach (var p in found.Take(6))
        {
            var product = p;
            var name = new TextBlock { Text = p.Title, FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var code = new TextBlock { Text = string.IsNullOrWhiteSpace(p.Barcode) ? T("нет штрихкода", "штрих-код жок", "no barcode", "barkod yok", "shtrix-kod yo'q") : p.Barcode, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            Soft(code, !BarcodePrintCatalog.HasPrintableCode(p));
            var price = new ThemedText("NurFontCaption") { Text = BarcodePrintCatalog.LabelPriceText(p.PriceLine), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var left = new StackPanel { Children = { name, code } };
            row.Children.Add(left);
            Grid.SetColumn(price, 1);
            row.Children.Add(price);
            var b = new Button { Content = row, MinHeight = 44, Padding = new Thickness(10, 4), HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8), Focusable = false };
            b.Classes.Add("sec-outline");
            AutomationProperties.SetName(b, p.Title);
            b.Click += (_, _) => { _list.Add(product, null, DefaultCopies); AfterAdded(product); };
            _results.Children.Add(b);
        }
        if (found.Count == 0)
        {
            var what = text.Length > 0 ? text : T("по выбранному фильтру", "тандалган чыпка боюнча", "for the chosen filter", "seçilen filtre için", "tanlangan filtr bo'yicha");
            var none = new TextBlock { Text = T($"Ничего не найдено: {what}", $"Эч нерсе табылган жок: {what}", $"Nothing found: {what}", $"Hiçbir şey bulunamadı: {what}", $"Hech narsa topilmadi: {what}"), FontSize = 13, TextWrapping = TextWrapping.Wrap };
            Soft(none, true);
            _results.Children.Add(none);
        }
        else if (byKind)
        {
            // 2026-12-07: по фильтру найдено много — показаны первые, «Добавить все» кладёт в список весь найденный набор (не больше 1000).
            var total = found.Count;
            var note = new ThemedText("NurFontCaption")
            {
                TextWrapping = TextWrapping.Wrap,
                Text = total > 6
                    ? T($"Найдено {total}, показаны первые 6.", $"{total} табылды, биринчи 6 көрсөтүлдү.", $"{total} found, first 6 shown.", $"{total} bulundu, ilk 6 gösteriliyor.", $"{total} ta topildi, birinchi 6 tasi ko'rsatildi.")
                    : T($"Найдено {total}.", $"{total} табылды.", $"{total} found.", $"{total} bulundu.", $"{total} ta topildi."),
            };
            Soft(note, false);
            _results.Children.Add(note);
            var addAll = Ghost(T($"Добавить все ({total})", $"Баарын кошуу ({total})", $"Add all ({total})", $"Tümünü ekle ({total})", $"Hammasini qo'shish ({total})"));
            Mark(addAll, "QuickAddFound", null);
            addAll.IsEnabled = total <= AddAllLimit;
            if (total > AddAllLimit)
                ToolTip.SetTip(addAll, T($"Не больше {AddAllLimit} за раз — уточните поиск или фильтр.", $"Бир жолуда {AddAllLimit}ден көп эмес — издөөнү же чыпканы тактаңыз.", $"No more than {AddAllLimit} at a time — narrow the search or the filter.", $"Bir seferde en fazla {AddAllLimit} — aramayı veya filtreyi daraltın.", $"Bir safarda {AddAllLimit} tadan ko'p emas — qidiruv yoki filtrni aniqlashtiring."));
            var ids = found.Select(p => (p.Id, (string?)null, 0)).ToList();
            addAll.Click += (_, _) =>
            {
                AddItems(ids);
                _results.Children.Clear();
                _results.IsVisible = false;
            };
            _results.Children.Add(addAll);
        }
        _results.IsVisible = true;
    }

    private void ListChanged()
    {
        _listRows.Children.Clear();
        foreach (var entry in _list.Items)
            _listRows.Children.Add(BuildRow(entry));
        var has = _list.Items.Count > 0;
        _listEmpty.IsVisible = !has;
        _clear.IsVisible = has;
        _listTitle.IsVisible = has;
        _listTitle.Text = T($"В печать: {_list.Items.Count} товаров, этикеток: {_list.TotalCopies}", $"Басууга: {_list.Items.Count} товар, этикетка: {_list.TotalCopies}",
            $"To print: {_list.Items.Count} products, {_list.TotalCopies} labels", $"Yazdırılacak: {_list.Items.Count} ürün, {_list.TotalCopies} etiket", $"Chopga: {_list.Items.Count} ta mahsulot, {_list.TotalCopies} ta yorliq");
        if (!_init)
            SchedulePreview();
    }

    private Control BuildRow(QuickEntry entry)
    {
        var p = entry.Product;
        var noCode = string.IsNullOrWhiteSpace(entry.Code) && !BarcodePrintCatalog.HasPrintableCode(p);
        var name = new TextBlock { Text = p.Title, FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        Bind(name, TextBlock.ForegroundProperty, "BrushText");
        ToolTip.SetTip(name, p.Title);
        // 2026-12-04: «Штрихкод по ПЛУ» — в строке тот код, который напечатается.
        var shelfCode = _settings.Active.PluBarcode && _settings.Active.Barcode && (entry.Code is null || string.Equals(entry.Code, p.Barcode?.Trim(), StringComparison.OrdinalIgnoreCase))
            ? PluLabels.ShelfBarcode(p, CatalogCacheService.Products, out _)
            : null;
        if (shelfCode != null)
            noCode = false;
        var codeText = shelfCode != null ? PluLabels.Caption(p.Plu ?? 0) + " · " + shelfCode
            : noCode ? T("нет штрихкода", "штрих-код жок", "no barcode", "barkod yok", "shtrix-kod yo'q") : entry.Code ?? p.Barcode ?? "";
        var code = new TextBlock { Text = codeText, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        if (noCode)
            Bind(code, TextBlock.ForegroundProperty, "BrushWarning");
        else
            Soft(code, false);
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, code } };
        var copies = new NumericUpDown { Minimum = 1, Maximum = QuickLabelPlan.MaxCopies, Value = entry.Copies, Increment = 1, FormatString = "0", Width = 118, MinHeight = 44, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(copies, T("Копий", "Көчүрмө", "Copies", "Kopya", "Nusxa"));
        copies.ValueChanged += (_, _) =>
        {
            if (copies.Value is not { } v)
                return;
            entry.Copies = (int)Math.Clamp(v, 1, QuickLabelPlan.MaxCopies);
            _listTitle.Text = T($"В печать: {_list.Items.Count} товаров, этикеток: {_list.TotalCopies}", $"Басууга: {_list.Items.Count} товар, этикетка: {_list.TotalCopies}",
                $"To print: {_list.Items.Count} products, {_list.TotalCopies} labels", $"Yazdırılacak: {_list.Items.Count} ürün, {_list.TotalCopies} etiket", $"Chopga: {_list.Items.Count} ta mahsulot, {_list.TotalCopies} ta yorliq");
        };
        var remove = new Button { Content = "✕", MinWidth = 44, MinHeight = 44, Padding = new Thickness(0), CornerRadius = new CornerRadius(10), Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        remove.Classes.Add("sec-outline");
        AutomationProperties.SetName(remove, T("Убрать из списка", "Тизмеден алып салуу", "Remove from the list", "Listeden kaldır", "Ro'yxatdan olib tashlash"));
        remove.Click += (_, _) => { _list.Remove(entry); ListChanged(); };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        grid.Children.Add(left);
        copies.Margin = new Thickness(8, 0, 6, 0);
        Grid.SetColumn(copies, 1);
        grid.Children.Add(copies);
        Grid.SetColumn(remove, 2);
        grid.Children.Add(remove);
        var border = new Border { Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = grid };
        Bind(border, Border.BorderBrushProperty, "BrushBorder");
        return border;
    }

    // ------------------------------------------------------------------ предпросмотр

    private void SchedulePreview()
    {
        _previewTimer.Stop();
        _previewTimer.Start();
    }

    /// <summary>Позиции для печати по списку и настройкам («Доп. штрихкод» добавляет этикетки на дополнительные коды).</summary>
    public List<BarcodePrintItem> BuildPrintItems() => QuickLabelPlan.BuildItems(_list.Items, _settings.Active.ExtraBarcode, _settings.Active.PluBarcode && _settings.Active.Barcode);

    /// <summary>Шаблон этикетки по текущим настройкам — тот же, что уходит на принтер.</summary>
    public LabelTemplate BuildTemplate() => QuickLabelPlan.BuildTemplateFor(_settings, _basis); // 2026-12-07: по выбранному шаблону (раскладка по галочкам — один из них)

    /// <summary>Перерисовать ряд предпросмотра: первые товары списка (или образец). Картинка строится тем же сервисом, что и печать.</summary>
    public void RefreshPreview()
    {
        _previewTimer.Stop();
        try
        {
            var template = BuildTemplate();
            var items = BuildPrintItems().Take(_shelf ? ShelfPreviewCount : PreviewCount).ToList();
            var sample = items.Count == 0;
            if (sample)
            {
                // 2026-12-04: включён ПЛУ — образец весовой с ПЛУ 12, иначе настройку на образце не видно.
                var p = _settings.Active;
                var pluSample = p.Plu || p.PluBarcode;
                var code = p.PluBarcode ? Core.Application.PluShelfBarcode.Build(12) ?? "4870145004807" : "4870145004807";
                items.Add(new BarcodePrintItem(new CatalogProductTileVm("sample", T("Образец товара", "Товардын үлгүсү", "Sample product", "Örnek ürün", "Mahsulot namunasi"), "85.00 сом", pluSample) { Barcode = code, Plu = pluSample ? 12 : null }, code, 1));
            }
            var store = UserPreferences.Instance.StoreName;
            var made = new List<Bitmap>();
            var warn = false;
            var strip = new List<Control>();
            foreach (var it in items)
            {
                var (price, data) = BarcodePrintCatalog.LabelFor(it, template);
                var tpl = template.Clone();
                tpl.Item = data;
                var bmp = LabelSceneRenderer.LabelPreview(it.Product.Title, it.Barcode ?? "", price, tpl, it.Product.Article, it.Product.Unit, store, it.VariantText);
                made.Add(bmp);
                warn |= BarcodeLabelService.HasTextOverflow(it.Product.Title, price, tpl, it.Product.Article, it.Product.Unit, store, it.VariantText);
                var image = new Image { Source = bmp, Stretch = Stretch.Uniform, Width = template.WidthMm * PxPerMm, Height = template.HeightMm * PxPerMm };
                var frame = new Border { Background = Brushes.White, Child = image, Margin = new Thickness(0, 0, 10, 10), BoxShadow = BoxShadows.Parse("0 2 8 0 #22000000") };
                AutomationProperties.SetName(frame, it.Product.Title);
                strip.Add(frame);
            }
            _previewStrip.Children.Clear();
            foreach (var c in strip)
                _previewStrip.Children.Add(c);
            foreach (var old in _bitmaps)
                old.Dispose();
            _bitmaps.Clear();
            _bitmaps.AddRange(made);
            _previewCaption.Text = T($"{QuickLabelPlan.SizeText(template.WidthMm, template.HeightMm)} мм · как выйдет на принтере" + (sample ? " · образец" : ""),
                $"{QuickLabelPlan.SizeText(template.WidthMm, template.HeightMm)} мм · принтерде ушундай чыгат" + (sample ? " · үлгү" : ""),
                $"{QuickLabelPlan.SizeText(template.WidthMm, template.HeightMm)} mm · as it will print" + (sample ? " · sample" : ""),
                $"{QuickLabelPlan.SizeText(template.WidthMm, template.HeightMm)} mm · yazıcıda böyle çıkar" + (sample ? " · örnek" : ""),
                $"{QuickLabelPlan.SizeText(template.WidthMm, template.HeightMm)} mm · printerda shunday chiqadi" + (sample ? " · namuna" : ""));
            if (_shelf)
                Dispatcher.UIThread.Post(FitShelfPreview, DispatcherPriority.Loaded);
            var warning = warn
                ? T("Текст не помещается в этикетку — уменьшите шрифт или выберите размер больше.", "Текст этикеткага батпайт — шрифтти кичирейтиңиз же чоңураак өлчөм тандаңыз.",
                    "The text does not fit the label — reduce the font or choose a bigger size.", "Metin etikete sığmıyor — yazı boyutunu küçültün veya daha büyük boyut seçin.", "Matn yorliqqa sig'masligi — shriftni kichraytiring yoki kattaroq o'lcham tanlang.")
                : "";
            // 2026-12-04: «Штрихкод по ПЛУ» кому-то не напечатается (повтор ПЛУ и т. п.) — причина под предпросмотром.
            if (PluProblem() is { } pluProblem)
                warning = warning.Length == 0 ? pluProblem : warning + " " + pluProblem;
            _previewWarn.IsVisible = warning.Length > 0;
            _previewWarn.Text = warning;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Quick labels: preview failed: {ex}", "WARNING");
        }
    }

    private string? PluProblem()
    {
        if (!_settings.Active.PluBarcode || !_settings.Active.Barcode)
            return null;
        foreach (var entry in _list.Items.Take(500))
        {
            PluLabels.ShelfBarcode(entry.Product, CatalogCacheService.Products, out var problem);
            if (problem != null)
                return problem;
        }
        return null;
    }

    // ------------------------------------------------------------------ раскладка

    /// <summary>Широкое окно: «Настройка» слева, «Добавление» справа, предпросмотр внизу на всю ширину. Узкое (800×600): всё в столбик, предпросмотр сразу под настройками — виден при правках.</summary>
    private void ApplyLayout(double width)
    {
        var wide = width >= WideWidth;
        if (wide == _wide && _cards.RowDefinitions.Count > 0)
            return;
        _wide = wide;
        _cards.Children.Clear();
        _leftColumn.Children.Clear();
        // 2026-12-03 (живая проверка 1.18.2): в «Ценниках на полки» предпросмотр стоял под высокой карточкой добавления и уходил ниже окна —
        // там он в левой колонке сразу под настройками, а добавление товаров справа.
        if (wide && _shelf)
        {
            _leftColumn.Children.Add(_settingsCard);
            _leftColumn.Children.Add(_previewCard);
            _cards.Children.Add(_leftColumn);
            _cards.Children.Add(_addCard);
        }
        else
            _cards.Children.AddRange(new Control[] { _settingsCard, _addCard, _previewCard });
        foreach (var c in new Control[] { _settingsCard, _addCard, _previewCard })
        {
            Grid.SetRow(c, 0);
            Grid.SetColumn(c, 0);
            Grid.SetColumnSpan(c, 1);
        }
        if (wide && _shelf)
        {
            _cards.ColumnDefinitions = new ColumnDefinitions("*,*");
            _cards.RowDefinitions = new RowDefinitions("Auto");
            Grid.SetColumn(_addCard, 1);
        }
        else if (wide)
        {
            _cards.ColumnDefinitions = new ColumnDefinitions("*,*");
            _cards.RowDefinitions = new RowDefinitions("Auto,Auto");
            Grid.SetColumn(_addCard, 1);
            Grid.SetRow(_previewCard, 1);
            Grid.SetColumnSpan(_previewCard, 2);
        }
        else
        {
            _cards.ColumnDefinitions = new ColumnDefinitions("*");
            _cards.RowDefinitions = new RowDefinitions("Auto,Auto,Auto");
            Grid.SetRow(_previewCard, 1);
            Grid.SetRow(_addCard, 2);
        }
    }

    /// <summary>2026-12-03: окно «Ценники на полки» — картинки предпросмотра уменьшаются так, чтобы карточка помещалась без прокрутки (не меньше 90 точек по высоте).</summary>
    private void FitShelfPreview()
    {
        if (!_shelf || _scroll.Bounds.Height <= 0 || _previewStrip.Bounds.Width <= 0 || _previewStrip.Children.Count == 0)
            return;
        var template = BuildTemplate();
        var chrome = _previewCard.Bounds.Height - _previewStrip.Bounds.Height;
        var free = _scroll.Bounds.Height - _settingsCard.Bounds.Height - _settingsCard.Margin.Bottom - chrome - 10;
        var scale = Math.Min(PxPerMm, Math.Min(free / template.HeightMm, (_previewStrip.Bounds.Width / ShelfPreviewCount - 10) / template.WidthMm));
        scale = Math.Max(scale, Math.Min(PxPerMm, 90 / template.HeightMm));
        foreach (var image in _previewStrip.Children.OfType<Border>().Select(b => b.Child).OfType<Image>())
        {
            if (Math.Abs(image.Height - template.HeightMm * scale) < 0.5)
                continue;
            image.Width = template.WidthMm * scale;
            image.Height = template.HeightMm * scale;
        }
    }

    // ------------------------------------------------------------------ принтер и печать

    private void PrinterChanged()
    {
        if (_init || _printerCombo.SelectedItem is not DiscoveredPrinter p || p.IsVirtual || LabelPrinterSelector.IsSameAsReceiptPrinter(p.DevicePath))
            return; // как в «Подробной печати»: принтер чеков и виртуальные не запоминаем
        UserPreferences.Instance.LabelPrinterDevicePath = p.DevicePath;
        UserPreferences.Instance.SaveToDisk();
    }

    private async System.Threading.Tasks.Task LoadPrintersAsync()
    {
        IReadOnlyList<DiscoveredPrinter> list;
        try
        {
            list = await System.Threading.Tasks.Task.Run(() => BarcodePrintView.PrinterListOverride?.Invoke() ?? LabelPrinterSelector.GetChoices()).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Quick labels: printer enumeration failed: {ex.GetType().Name}", "WARNING");
            list = Array.Empty<DiscoveredPrinter>();
        }
        var keep = (_printerCombo.SelectedItem as DiscoveredPrinter)?.DevicePath ?? UserPreferences.Instance.LabelPrinterDevicePath;
        var was = _init;
        _init = true;
        _printerCombo.ItemsSource = list.ToList();
        _printerCombo.SelectedItem = list.FirstOrDefault(p => string.Equals(p.DevicePath, keep, StringComparison.OrdinalIgnoreCase));
        _init = was;
        _printersLoaded = true;
    }

    private void SetStatus(string text) => _status.Text = text;

    private bool NeedItems(out List<BarcodePrintItem> items)
    {
        items = BuildPrintItems();
        if (items.Count > 0)
            return true;
        SetStatus(T("Добавьте хотя бы один товар: найдите его или вставьте штрихкоды.", "Жок дегенде бир товар кошуңуз: издеңиз же штрих-коддорду коюңуз.", "Add at least one product: search for it or paste barcodes.", "En az bir ürün ekleyin: arayın veya barkodları yapıştırın.", "Kamida bitta mahsulot qo'shing: qidiring yoki shtrix-kodlarni qo'ying."));
        return false;
    }

    /// <summary>«Печать» на термопринтер этикеток: тот же шаблон, что в предпросмотре.</summary>
    public async System.Threading.Tasks.Task PrintAsync()
    {
        if (_busy || !NeedItems(out var items))
            return;
        if (!BarcodePrintAccess.IsAllowed())
        {
            SetStatus(BarcodePrintAccess.DeniedText);
            return;
        }
        if (!LabelPrinterSelector.PrintingSupported)
        {
            SetStatus(LabelPrinterSelector.UnsupportedText);
            return;
        }
        if (_printerCombo.SelectedItem is null && !_printersLoaded)
        {
            SetStatus(T("Ищу принтеры… повторите печать через секунду.", "Принтерлер изделүүдө… бир секунддан кийин кайра басыңыз.", "Looking for printers… try printing again in a second.", "Yazıcılar aranıyor… bir saniye sonra tekrar deneyin.", "Printerlar qidirilmoqda… bir soniyadan keyin qayta urinib ko'ring."));
            return;
        }
        if (_printerCombo.SelectedItem is not DiscoveredPrinter printer)
        {
            SetStatus(LabelPrinterSelector.MissingHint());
            return;
        }
        FlushSave();
        var template = BuildTemplate();
        var total = items.Sum(i => i.Copies);
        if (total > LabelPrinterSelector.BigBatchLabels)
        {
            var question = LabelPrinterSelector.BigBatchQuestion(total, template.HeightMm, UserPreferences.Instance.LabelGapMm, 0, printer.Label);
            var ok = BarcodePrintView.ConfirmOverride != null
                ? await BarcodePrintView.ConfirmOverride(question).ConfigureAwait(true)
                : await PosConfirmDialog.ShowModalAsync(TopLevel.GetTopLevel(this) as Window, T("Большая печать", "Чоң басуу", "Large print job", "Büyük baskı", "Katta chop etish"), question,
                    T($"Напечатать {total}", $"{total} басуу", $"Print {total}", $"{total} yazdır", $"{total} ta chop etish"), T("Отмена", "Жок", "Cancel", "İptal", "Bekor qilish")).ConfigureAwait(true);
            if (!ok)
                return;
        }
        _busy = true;
        _printButton.IsEnabled = _a4Button.IsEnabled = false;
        SetStatus(T($"Печать… (товаров: {items.Count})", $"Басып жатат… (товар: {items.Count})", $"Printing… ({items.Count} products)", $"Yazdırılıyor… ({items.Count} ürün)", $"Chop etilmoqda… ({items.Count} ta mahsulot)"));
        var store = UserPreferences.Instance.StoreName;
        var print = BarcodePrintView.ThermalPrintOverride ?? BarcodeLabelService.Print;
        int done = 0, labels = 0;
        var last = LabelPrintResult.Success;
        string? stoppedAt = null;
        try
        {
            await System.Threading.Tasks.Task.Run(() =>
            {
                foreach (var it in items)
                {
                    var (price, data) = BarcodePrintCatalog.LabelFor(it, template);
                    var itemTemplate = template.Clone();
                    itemTemplate.Item = data;
                    var request = new LabelPrintRequest(it.Product.Title, it.Barcode ?? "", price, it.Copies, printer.DevicePath, itemTemplate, it.Product.Article, it.Product.Unit, store, it.VariantText, $"{Guid.NewGuid():N}");
                    last = print(request);
                    if (last != LabelPrintResult.Success)
                    {
                        stoppedAt = it.Product.Title;
                        break;
                    }
                    done++;
                    labels += it.Copies;
                }
            }).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Quick labels: print failed: {ex}", "ERROR");
            last = LabelPrintResult.Failed;
        }
        finally
        {
            _busy = false;
            _printButton.IsEnabled = _a4Button.IsEnabled = true;
        }
        if (labels > 0)
            LabelPrinterSelector.LogSent(printer, printer.DevicePath, labels);
        if (done > 0)
            Printed?.Invoke(items.Take(done).Select(i => i.Product).ToList());
        var noCode = items.Count(i => string.IsNullOrWhiteSpace(i.Barcode));
        var noCodeNote = noCode > 0 && _settings.Active.Barcode
            ? " " + T($"У {noCode} товаров нет штрихкода — этикетка напечатана без него.", $"{noCode} товарда штрих-код жок — этикетка аныз басылды.", $"{noCode} products have no barcode — the label was printed without it.", $"{noCode} ürünün barkodu yok — etiket barkodsuz basıldı.", $"{noCode} ta mahsulotda shtrix-kod yo'q — yorliq usiz chop etildi.")
            : "";
        SetStatus(last switch
        {
            LabelPrintResult.Success => T($"Готово — отправлено на печать {labels} этикеток.", $"Даяр — {labels} этикетка басууга жөнөтүлдү.", $"Done — {labels} labels sent to the printer.", $"Tamamlandı — {labels} etiket yazdırmaya gönderildi.", $"Tayyor — {labels} ta yorliq chop etishga yuborildi.") + " " + LabelPrinterSelector.SentText(printer.Label) + "." + noCodeNote,
            LabelPrintResult.PrinterNotFound => BarcodeLabelService.UsbNotFoundOr(T("Принтер не найден — обновите список принтеров.", "Принтер табылган жок — принтерлердин тизмесин жаңыртыңыз.", "Printer not found — refresh the printer list.", "Yazıcı bulunamadı — yazıcı listesini yenileyin.", "Printer topilmadi — printerlar ro'yxatini yangilang.")),
            LabelPrintResult.PartiallySent => T($"Напечатано {done} из {items.Count} товаров ({labels} этикеток); на «{stoppedAt}» — не всё. ", $"{done}/{items.Count} товар басылды ({labels} этикетка); «{stoppedAt}» боюнча баары эмес. ", $"Printed {done} of {items.Count} products ({labels} labels); not everything for “{stoppedAt}”. ", $"{done}/{items.Count} ürün basıldı ({labels} etiket); «{stoppedAt}» için hepsi değil. ", $"{done}/{items.Count} mahsulot chop etildi ({labels} ta yorliq); «{stoppedAt}» bo'yicha hammasi emas. ") + LabelPrinterSelector.PartialText(),
            _ => T($"Ошибка печати: напечатано {done} из {items.Count} товаров ({labels} этикеток), остановились на «{stoppedAt}». Подробности в журнале приложения.", $"Басуу катасы: {done}/{items.Count} товар басылды ({labels} этикетка), «{stoppedAt}» боюнча токтоду. Толук маалымат колдонмонун журналында.", $"Printing error: {done} of {items.Count} products printed ({labels} labels), stopped at “{stoppedAt}”. See the app log.", $"Yazdırma hatası: {done}/{items.Count} ürün basıldı ({labels} etiket), «{stoppedAt}» üründe durdu. Ayrıntılar uygulama günlüğünde.", $"Chop etishda xato: {done}/{items.Count} mahsulot chop etildi ({labels} ta yorliq), «{stoppedAt}» da to'xtadi. Batafsil ma'lumot ilova jurnalida."),
        });
        // 2026-11-28 (фото владельца: ценник в углу большого листа): драйвер печатал на бумаге не того размера — подсказка, что поправить.
        if (labels > 0 && BarcodeLabelService.PageMismatchFor(printer.DevicePath) is { } mismatch)
            SetStatus(_status.Text + " " + BarcodeLabelService.PageMismatchText(mismatch));
    }

    /// <summary>«Печать на A4»: лист со всеми позициями списка (окно листа — прежнее, со своими настройками сетки).</summary>
    public async System.Threading.Tasks.Task OpenA4Async()
    {
        if (_busy || !NeedItems(out var items))
            return;
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;
        FlushSave();
        var settings = BarcodePrintSettingsStore.Load();
        settings.A4Copies = 1; // копии позиций задаёт список, общий множитель листа — один
        var window = new BarcodeA4SheetWindow(items, items.Select(i => (int?)i.Copies).ToList(), settings, UserPreferences.Instance.StoreName);
        await window.ShowDialog(owner).ConfigureAwait(true);
        if (!string.IsNullOrEmpty(window.ResultMessage))
            SetStatus(window.ResultMessage);
        if (window.Sent)
            Printed?.Invoke(items.Select(i => i.Product).ToList());
    }

    // ------------------------------------------------------------------ мелкие помощники построения

    private static void Mark(Control control, string name, string? automationName)
    {
        control.Name = name;
        if (automationName != null)
            AutomationProperties.SetName(control, automationName);
    }

    private static void Bind(AvaloniaObject target, AvaloniaProperty property, string key)
    {
        if (target is Control c)
            c.Bind(property, c.GetResourceObservable(key));
    }

    private static void Soft(TextBlock text, bool warn) => Bind(text, TextBlock.ForegroundProperty, warn ? "BrushWarning" : "BrushTextSoft");

    private static TextBlock Title(string text)
    {
        var t = new ThemedText("NurFontSubtitle") { Text = text, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 2) };
        Bind(t, TextBlock.ForegroundProperty, "BrushText");
        return t;
    }

    private static TextBlock Caption(string text)
    {
        var t = new ThemedText("NurFontCaption") { Text = text, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        Bind(t, TextBlock.ForegroundProperty, "BrushTextSoft");
        return t;
    }

    private static Border Card(Control child)
    {
        var card = new Border { Padding = new Thickness(14, 10), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 10, 10), Child = child };
        Bind(card, Border.BackgroundProperty, "BrushPanel");
        Bind(card, Border.BorderBrushProperty, "BrushBorder");
        return card;
    }

    private static CheckBox Check(TextBlock content, string name)
    {
        var c = new CheckBox { Content = content, MinHeight = 44, VerticalAlignment = VerticalAlignment.Center };
        c.Name = name;
        AutomationProperties.SetName(c, content.Text ?? name);
        return c;
    }

    private static NumericUpDown Num(decimal min, decimal max) => new() { Minimum = min, Maximum = max, Increment = 1, FormatString = "0.#", Width = 118, MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Left };

    private static Button Ghost(string text)
    {
        var b = new Button
        {
            Content = text, MinHeight = 44, Padding = new Thickness(14, 0), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), FontSize = 13.5,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Focusable = false,
        };
        b.Classes.Add("sec-outline");
        return b;
    }

    private static object Icon(string key, string text)
    {
        var icon = MarketplaceIcons.Icon(key, 16);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { icon, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } } };
    }

    private static Control SoftIcon(string key, double size, Thickness margin)
    {
        var icon = MarketplaceIcons.Icon(key, size);
        icon.Margin = margin;
        Bind(icon, TemplatedControl.ForegroundProperty, "BrushTextSoft");
        return icon;
    }
}
