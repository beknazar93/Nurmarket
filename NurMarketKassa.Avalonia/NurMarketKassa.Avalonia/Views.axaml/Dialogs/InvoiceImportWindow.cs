using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Core.Application;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Avalonia.Threading;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using NurMarketKassa.Services.InvoiceImport;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-10-27, просьба владельца «загрузка электронных накладных» (Склад → Приёмка): окно предпросмотра накладной. Шапка — поставщик
/// (подобран по ИНН/названию из списка кассы, иначе выбрать или «＋»), номер и дата, предупреждение «Накладная уже загружалась»; таблица строк со
/// статусом («Найден», «Похожий — подтвердите», «Новый · из справочника», «Новый · заполнить», «Не распознан»), правка количества, закупки, наценки
/// и цены продажи (считает ReceivingLineVm), удаление строки; итог строк против итога из файла. «Добавить в приёмку» отдаёт строки вызывающему —
/// дальше обычная приёмка и «Оприходовать». Окно денег и остатков не проводит и в сеть не ходит.
/// Окно собрано в коде в ModalShell (как остальные диалоги), поля и кнопки ≥ 44 px, светлая/тёмная тема — ресурсами темы.</summary>
public sealed class InvoiceImportWindow : Window
{
    /// <summary>Что нужно окну от вызывающего.</summary>
    public sealed class Request
    {
        public required InvoicePlan Plan { get; init; }
        public string FileName { get; init; } = "";
        public string FileHash { get; init; } = "";
        public IReadOnlyList<PurchaseReceivingService.Supplier> Suppliers { get; init; } = [];
        public PurchaseReceivingService.Supplier? CurrentSupplier { get; init; }

        /// <summary>Штрихкоды, уже занятые в открытой приёмке (чтобы внутренний код не повторился).</summary>
        public Func<IEnumerable<string?>> TakenCodes { get; init; } = () => [];

        /// <summary>Создать поставщика (диалог «Новый поставщик»); null — недоступно (нет связи).</summary>
        // 2026-10-30: третий аргумент — поставщик из накладной (название, ИНН, номер) для предзаполнения формы «Новый поставщик».
        public Func<Window, IReadOnlyList<PurchaseReceivingService.Supplier>, SupplierResolve.Prefill, Task<PurchaseReceivingService.Supplier?>>? CreateSupplier { get; init; }

        /// <summary>Строка заголовков и столбцы можно поправить (Excel/CSV): вернуть новый план или null.</summary>
        public Func<Window, Task<InvoicePlan?>>? RemapColumns { get; init; }
    }

    /// <summary>Итог окна: строки для приёмки и выбранный поставщик.</summary>
    public sealed record Result(IReadOnlyList<ReceivingLineVm> Lines, PurchaseReceivingService.Supplier? Supplier, string Number, DateTime? Date, double Total, int Unrecognized,
        string FileInn = "", double? FileTotal = null, string FileSupplierName = "");

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private static string Money(double v) => v.ToString("N2", Ru);

    private readonly Request _req;
    private InvoicePlan _plan;
    private PurchaseReceivingService.Supplier? _supplier;
    private bool _supplierChosenByUser;

    private readonly Button _supplierButton = new() { MinHeight = 44, MinWidth = 200, HorizontalContentAlignment = HorizontalAlignment.Left };
    private readonly Button _newSupplierButton = new() { MinHeight = 44, MinWidth = 44, Content = "＋", FontSize = 20 };
    private readonly Border _supplierPanel = new() { IsVisible = false, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(4) };
    private readonly TextBox _supplierSearch = new() { MinHeight = 44, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ListBox _supplierList = new() { MaxHeight = 200 };
    private readonly TextBlock _supplierNote = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _numberBox = new() { MinHeight = 44, MinWidth = 120, MaxLength = 40, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _dateBox = new() { MinHeight = 44, MinWidth = 124, MaxLength = 30, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly CheckBox _withVat = new() { MinHeight = 44 };
    private readonly TextBox _markupBox = new() { Classes = { "digits" }, MinHeight = 44, MinWidth = 90, MaxLength = 6, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly RadioButton _genCode = new() { GroupName = "InvoiceNewCode", IsChecked = true, MinHeight = 44 };
    private readonly RadioButton _noCode = new() { GroupName = "InvoiceNewCode", MinHeight = 44 };
    private readonly Border _optionsRow = new();
    private readonly Button _optionsToggle = new() { MinHeight = 44 };
    private readonly Border _warningsBox = new() { IsVisible = false, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8) };
    private readonly TextBlock _warningsText = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
    private readonly Border _duplicateBox = new() { IsVisible = false, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8) };
    private readonly TextBlock _duplicateText = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly CheckBox _duplicateOverride = new() { MinHeight = 44 };
    private readonly CheckBox _riskOverride = new() { MinHeight = 44, IsVisible = false }; // 2026-10-27 (Ск-1/Ск-14): сумма не сошлась / валюта не сом — отметка «всё равно добавить»
    private readonly DataGrid _grid = new();
    private readonly TextBlock _summary = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap };
    private readonly Button _add;
    private readonly Button _columns = new() { MinHeight = 44 };
    // 2026-11-03: «Подобрать ИИ» — для строк «Новый» ИИ предлагает похожий товар склада (с подтверждением кассира).
    private readonly Button _aiPick = new() { MinHeight = 44 };
    private readonly TextBlock _aiNote = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private CancellationTokenSource? _aiCts;
    private InvoiceImportEntry? _duplicate;
    private DataGridColumn? _colName, _colBarcode, _colUnit;
    private bool _barcodeEditing;

    public Result? Chosen { get; private set; }

    public InvoiceImportWindow(Request req)
    {
        _req = req;
        _plan = req.Plan;
        Title = T("Загрузка накладной", "Накладнойду жүктөө", "Load an invoice", "Fatura yükleme", "Yuk xatini yuklash");
        SectionCards.AsModal(this, 1240);
        MinWidth = 640;

        _supplier = ChooseInitialSupplier();
        BuildTexts();
        _supplierList.ItemTemplate = new FuncDataTemplate<PurchaseReceivingService.Supplier>((s, _) =>
        {
            var tb = new TextBlock { Text = s?.Name ?? "", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0), FontSize = 13.5 };
            tb.Bind(TextBlock.ForegroundProperty, tb.GetResourceObservable("BrushText"));
            return tb;
        });
        _supplierList.Styles.Add(new Style(x => x.OfType<ListBoxItem>()) { Setters = { new Setter(MinHeightProperty, 44.0) } });
        BuildGrid();

        // ---- шапка: поставщик · номер · дата
        var header = new WrapPanel { Orientation = Orientation.Horizontal };
        void Add(Control c, double right = 10)
        {
            c.Margin = new Thickness(0, 0, right, 8);
            header.Children.Add(c);
        }
        Add(Caption(T("Поставщик", "Жеткирүүчү", "Supplier", "Tedarikçi", "Yetkazib beruvchi")), 6);
        Add(_supplierButton, 6);
        Add(_newSupplierButton, 18);
        Add(Caption("№"), 6);
        Add(_numberBox, 10);
        Add(_dateBox, 14);
        Add(_columns, 10);
        Add(_aiPick, 10);
        Add(_optionsToggle, 0);

        _supplierPanel.Bind(Border.BackgroundProperty, _supplierPanel.GetResourceObservable("BrushPanelSoft"));
        _supplierPanel.Bind(Border.BorderBrushProperty, _supplierPanel.GetResourceObservable("BrushBorder"));
        _supplierPanel.Child = new StackPanel { Spacing = 4, Children = { _supplierSearch, _supplierList } };
        _supplierPanel.HorizontalAlignment = HorizontalAlignment.Left;
        _supplierPanel.Width = 420;
        _supplierNote.Bind(TextBlock.ForegroundProperty, _supplierNote.GetResourceObservable("BrushTextSoft"));

        // ---- параметры (сворачиваются на низком экране)
        var options = new WrapPanel { Orientation = Orientation.Horizontal };
        void AddOpt(Control c)
        {
            c.Margin = new Thickness(0, 0, 18, 6);
            options.Children.Add(c);
        }
        AddOpt(_withVat);
        AddOpt(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { Caption(T("Наценка для новых, %", "Жаңыларга кошумча, %", "Markup for new items, %", "Yeni ürünler için kâr, %", "Yangilar uchun ustama, %")), _markupBox },
        });
        AddOpt(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children = { Caption(T("Новый товар без штрихкода:", "Штрих-коду жок жаңы товар:", "New item without a barcode:", "Barkodsuz yeni ürün:", "Shtrix-kodsiz yangi mahsulot:")), _genCode, _noCode },
        });
        _optionsRow.Child = options;

        // ---- плашки
        _warningsBox.Bind(Border.BackgroundProperty, _warningsBox.GetResourceObservable("BrushWarningSoft"));
        _warningsText.Bind(TextBlock.ForegroundProperty, _warningsText.GetResourceObservable("BrushText"));
        _warningsBox.Child = new StackPanel { Children = { new ScrollViewer { MaxHeight = 66, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Content = _warningsText }, _riskOverride } };
        _duplicateBox.Bind(Border.BackgroundProperty, _duplicateBox.GetResourceObservable("BrushDangerSoft"));
        _duplicateText.Bind(TextBlock.ForegroundProperty, _duplicateText.GetResourceObservable("BrushDangerOnSoft"));
        _duplicateBox.Child = new StackPanel { Children = { _duplicateText, _duplicateOverride } };

        _aiNote.Bind(TextBlock.ForegroundProperty, _aiNote.GetResourceObservable("BrushTextSoft"));
        var top = new StackPanel { Spacing = 2, Children = { header, _supplierPanel, _supplierNote, _aiNote, _optionsRow, _duplicateBox, _warningsBox } };
        _top = top;
        _grid.Margin = new Thickness(0, 6, 0, 0);
        _grid.MinHeight = 170;
        _grid.Height = 360;
        var rootGrid = new StackPanel { Children = { top, _grid } };

        // ---- низ окна
        var cancel = SectionCards.Cancel(T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"));
        cancel.MinHeight = 44;
        cancel.Click += (_, _) => Close();
        _add = SectionCards.Primary("", isDefault: false);
        _add.MinHeight = 44;
        _add.Click += (_, _) => Commit();
        _summary.Bind(TextBlock.ForegroundProperty, _summary.GetResourceObservable("BrushTextSoft"));

        var shell = SectionCards.Shell(Title, SubtitleText(), rootGrid, SectionCards.Buttons(cancel, _add), _summary);
        Content = shell;

        WireEvents();
        BindPlan();
        _optionsRow.IsVisible = !LowScreen();
        UpdateOptionsToggle();
        Opened += (_, _) => Dispatcher.UIThread.Post(Refit, DispatcherPriority.Loaded);
    }

    private StackPanel? _top;
    private bool _optionsUserOpened;

    /// <summary>Подогнать высоту таблицы под окно: карточка не выше 85 % экрана (ModalShell), таблице отдаётся остаток (не меньше 200, не больше 560);
    /// на низком экране (1024×600) параметры сворачиваются под «Параметры ▾». Вызывается при открытии; стенд зовёт после того, как поставил высоту окна.</summary>
    public void Refit()
    {
        if (Content is not ModalShell shell)
            return;
        var cap = double.IsInfinity(shell.MaxHeight) ? 760 : shell.MaxHeight;
        if (cap < 620)
        {
            // 1024×600: подзаголовок и параметры уступают место таблице (параметры открываются кнопкой «Параметры»).
            if (shell.Subtitle is not null)
                shell.Subtitle = null;
            if (_optionsRow.IsVisible && !_optionsUserOpened)
            {
                _optionsRow.IsVisible = false;
                UpdateOptionsToggle();
            }
            UpdateLayout();
        }
        var topHeight = _top?.Bounds.Height ?? 150;
        var chrome = 170; // шапка окна, подвал с кнопками, поля тени
        var natural = 40 + _plan.Rows.Count * 46 + 16;
        _grid.Height = Math.Clamp(Math.Min(natural, cap - topHeight - chrome), 190, 560);
    }

    // ------------------------------------------------------------------ тексты

    private string SubtitleText()
    {
        var d = _plan.Document;
        return T($"Файл «{_req.FileName}» · {d.Format} · строк: {d.Items.Count}. Ничего не оприходовано — строки сначала попадут в приёмку.",
            $"«{_req.FileName}» файлы · {d.Format} · саптар: {d.Items.Count}. Эч нерсе кирешеге алынган жок — саптар алгач кабыл алууга түшөт.",
            $"File “{_req.FileName}” · {d.Format} · lines: {d.Items.Count}. Nothing is received yet — lines go to the receiving list first.",
            $"«{_req.FileName}» dosyası · {d.Format} · satır: {d.Items.Count}. Henüz stoğa alınmadı — satırlar önce mal kabul listesine gider.",
            $"«{_req.FileName}» fayli · {d.Format} · qatorlar: {d.Items.Count}. Hali hech narsa kirim qilinmadi — qatorlar avval qabul ro'yxatiga tushadi.");
    }

    private void BuildTexts()
    {
        _supplierSearch.Watermark = T("Поиск по названию или телефону", "Аталышы же телефону боюнча издөө", "Search by name or phone", "Ad veya telefona göre ara", "Nomi yoki telefon bo'yicha qidirish");
        ToolTip.SetTip(_newSupplierButton, T("Новый поставщик", "Жаңы жеткирүүчү", "New supplier", "Yeni tedarikçi", "Yangi yetkazib beruvchi"));
        Avalonia.Automation.AutomationProperties.SetName(_newSupplierButton, T("Новый поставщик", "Жаңы жеткирүүчү", "New supplier", "Yeni tedarikçi", "Yangi yetkazib beruvchi"));
        _newSupplierButton.Classes.Add("modal-secondary");
        _supplierButton.Classes.Add("modal-secondary");
        _columns.Classes.Add("modal-secondary");
        _optionsToggle.Classes.Add("modal-ghost");
        _columns.Content = T("Столбцы…", "Мамычалар…", "Columns…", "Sütunlar…", "Ustunlar…");
        _columns.IsVisible = _req.RemapColumns is not null;
        _aiPick.Classes.Add("modal-secondary");
        UpdateAiButton();
        _numberBox.Text = _plan.Document.Header.Number;
        _dateBox.Text = _plan.Document.Header.Date?.ToString("dd.MM.yyyy", Ru) ?? "";
        _numberBox.Watermark = T("номер накладной", "накладной номери", "invoice number", "fatura numarası", "yuk xati raqami");
        ToolTip.SetTip(_numberBox, T("Номер накладной", "Накладнойдун номери", "Invoice number", "Fatura numarası", "Yuk xati raqami"));
        ToolTip.SetTip(_dateBox, T("Дата накладной", "Накладнойдун күнү", "Invoice date", "Fatura tarihi", "Yuk xati sanasi"));
        _dateBox.Watermark = T("дд.мм.гггг", "кк.аа.жжжж", "dd.mm.yyyy", "gg.aa.yyyy", "kk.oo.yyyy");
        _withVat.Content = T("Закупка с НДС", "НДС менен сатып алуу", "Purchase incl. VAT", "KDV'li alış", "QQS bilan xarid");
        _withVat.IsVisible = _plan.Document.AnyVat;
        _markupBox.Watermark = T("напр. 25", "мис. 25", "e.g. 25", "örn. 25", "masalan 25");
        _genCode.Content = T("присвоить код", "код ыйгаруу", "assign a code", "kod ata", "kod berish");
        _noCode.Content = T("оставить без кода", "кодсуз калтыруу", "leave without code", "kodsuz bırak", "kodsiz qoldirish");
        ToolTip.SetTip(_genCode, T("Внутренний штрихкод EAN-13 (не с 0 и 2) — товар можно будет сканировать и печатать ценник.",
            "Ички EAN-13 штрих-коду (0 жана 2 менен башталбайт) — товарды сканерлеп, баа белгисин басууга болот.",
            "An internal EAN-13 barcode (never starting with 0 or 2) — the item can be scanned and labelled.",
            "Dahili EAN-13 barkod (0 ve 2 ile başlamaz) — ürün okutulabilir ve etiketlenebilir.",
            "Ichki EAN-13 shtrix-kod (0 va 2 bilan boshlanmaydi) — mahsulotni skanerlash va narx yorlig'ini chop etish mumkin."));
        _duplicateOverride.Content = T("Всё равно загрузить эту накладную", "Баары бир ушул накладнойду жүктөө", "Load this invoice anyway", "Yine de bu faturayı yükle", "Baribir shu yuk xatini yuklash");
    }

    /// <summary>Заголовок колонки: длинное слово (кырг. «Сатып алуу») переносится, а не обрезается.</summary>
    private static TextBlock H(string text) => new()
    {
        Text = text, TextWrapping = text.Length > 9 ? TextWrapping.Wrap : TextWrapping.NoWrap, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, MaxHeight = 34,
    };

    private static TextBlock Caption(string text)
    {
        var t = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold, FontSize = 13 };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("BrushText"));
        return t;
    }

    private bool LowScreen()
    {
        try
        {
            var screen = DialogScreenFit.KassaScreen(this);
            return screen is not null && screen.WorkingArea.Height / Math.Max(0.5, screen.Scaling) < 760;
        }
        catch
        {
            return false;
        }
    }

    private void UpdateOptionsToggle()
    {
        _optionsToggle.Content = (_optionsRow.IsVisible ? "▴ " : "▾ ") + T("Параметры", "Параметрлер", "Options", "Seçenekler", "Parametrlar");
    }

    // ------------------------------------------------------------------ таблица

    private void BuildGrid()
    {
        _grid.AutoGenerateColumns = false;
        _grid.CanUserSortColumns = false;
        _grid.CanUserReorderColumns = false;
        _grid.RowHeight = 46;
        _grid.IsReadOnly = false;
        _grid.SelectionMode = DataGridSelectionMode.Single;
        _grid.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
        _grid.HeadersVisibility = DataGridHeadersVisibility.Column;
        _grid.HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        _grid.VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;

        // 2026-11-06 (В12, ЖП Н-13): таблица накладной была шире окна (сумма фиксированных столбцов 1012 px + название 180 > ширина окна 1240) — правая колонка обрезалась;
        // фиксированные столбцы сужены (сумма 924 px), название остаётся растяжимым.
        // 2026-11-07 (ТЗ «Порядковая нумерация товаров в накладной»): «№» — первая колонка, только чтение, 44 px; остальные фиксированные столбцы сужены на 44 px (Статус 210 → 190, Штрихкод 132 → 124, Ед. 72 → 64, Закупка 92 → 88, Нац. % 80 → 76), сумма по-прежнему 924 px.
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = H("№"), Width = new DataGridLength(44), IsReadOnly = true, CanUserSort = false,
            CellTemplate = new FuncDataTemplate<InvoicePlanRow>((_, _) =>
            {
                var tb = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 13, Focusable = false };
                tb.Bind(TextBlock.TextProperty, new Binding(nameof(InvoicePlanRow.No)));
                tb.Bind(TextBlock.ForegroundProperty, tb.GetResourceObservable("BrushTextSoft"));
                tb.DataContextChanged += (_, _) => Avalonia.Automation.AutomationProperties.SetName(tb, T("Позиция", "Позиция", "Item", "Kalem", "Pozitsiya") + " " + (tb.DataContext as InvoicePlanRow)?.No);
                return tb;
            }, supportsRecycling: false),
        });
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = H(T("Статус", "Статус", "Status", "Durum", "Holat")), Width = new DataGridLength(190), IsReadOnly = true,
            CellTemplate = new FuncDataTemplate<InvoicePlanRow>((_, _) => new StatusCell(r =>
            {
                _plan.Confirm(r); // 2026-11-03: через план — запоминает соответствие и склеивает с такой же строкой того же товара
                RefreshSummary();
            }, r =>
            {
                _plan.MakeNew(r);
                RefreshSummary();
            }, ShowPickMenu), supportsRecycling: false),
        });
        _colName = new DataGridTemplateColumn
        {
            Header = H(T("Наименование", "Аталышы", "Name", "Ad", "Nomi")), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 180,
            CellTemplate = new FuncDataTemplate<InvoicePlanRow>((_, _) => NameCell(), supportsRecycling: false),
            CellEditingTemplate = new FuncDataTemplate<InvoicePlanRow>((_, _) =>
            {
                var box = new TextBox { VerticalContentAlignment = VerticalAlignment.Center, MinHeight = 40 };
                box.Bind(TextBox.TextProperty, new Binding("Line.ProductName") { Mode = BindingMode.TwoWay });
                return box;
            }, supportsRecycling: false),
        };
        _grid.Columns.Add(_colName);
        _colBarcode = new DataGridTextColumn { Header = H(T("Штрихкод", "Штрих-код", "Barcode", "Barkod", "Shtrix-kod")), Width = new DataGridLength(124), Binding = new Binding("Line.Barcode") };
        _grid.Columns.Add(_colBarcode);
        // 2026-11-20 («при создании накладных штрихкоды тоже добавь»): «+N» — доп. штрихкоды строки (упаковка, второй код; XML с несколькими штрихкодами кладёт их сюда сам).
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = H(T("Доп. коды", "Кошумча код", "Extra codes", "Ek kodlar", "Qo'sh. kodlar")), Width = new DataGridLength(84), IsReadOnly = true,
            CellTemplate = new FuncDataTemplate<InvoicePlanRow>((row, _) => ExtrasCell(row), supportsRecycling: false),
        });
        _colUnit = new DataGridTextColumn { Header = H(T("Ед.", "Бир.", "Unit", "Birim", "Birlik")), Width = new DataGridLength(64), Binding = new Binding("Line.Unit") };
        _grid.Columns.Add(_colUnit);
        _grid.Columns.Add(new DataGridTextColumn { Header = H(T("Кол-во", "Саны", "Qty", "Miktar", "Soni")), Width = new DataGridLength(84), Binding = new Binding("Line.QuantityText") { Converter = WarehouseWindow.CommaDecimal } });
        _grid.Columns.Add(new DataGridTextColumn { Header = H(T("Закупка", "Сатып алуу", "Purchase", "Alış", "Xarid")), Width = new DataGridLength(88), Binding = new Binding("Line.PurchasePriceText") { Converter = WarehouseWindow.CommaDecimal } });
        _grid.Columns.Add(new DataGridTextColumn { Header = H(T("Нац. %", "Кош. %", "Markup %", "Kâr %", "Ust. %")), Width = new DataGridLength(76), Binding = new Binding("Line.MarkupText") { Converter = WarehouseWindow.CommaDecimal } });
        _grid.Columns.Add(new DataGridTextColumn { Header = H(T("Продажа", "Сатуу", "Sale", "Satış", "Sotuv")), Width = new DataGridLength(96), Binding = new Binding("Line.SalePriceText") { Converter = WarehouseWindow.CommaDecimal } });
        _grid.Columns.Add(new DataGridTextColumn { Header = H(T("Сумма", "Сумма", "Amount", "Tutar", "Summa")), Width = new DataGridLength(100), IsReadOnly = true, Binding = new Binding("Line.LineTotal") { StringFormat = "N2" } });
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "", Width = new DataGridLength(58), IsReadOnly = true,
            CellTemplate = new FuncDataTemplate<InvoicePlanRow>((_, _) => RemoveCell(), supportsRecycling: false),
        });

        // 2026-10-29: штрихкод в таблице накладной (правка у нового товара) — только цифры.
        NurMarketKassa.AvaloniaHost.Views.Controls.BarcodeInput.Attach(this, tb => _barcodeEditing && tb.GetVisualAncestors().Contains(_grid));
        _grid.BeginningEdit += (_, e) =>
        {
            _barcodeEditing = ReferenceEquals(e.Column, _colBarcode);
            _barcodeBefore = ReferenceEquals(e.Column, _colBarcode) && e.Row.DataContext is InvoicePlanRow editing ? editing.Line.Barcode : null;
            // Название, штрихкод и единицу правим только у новых товаров (у найденного они живут в карточке товара).
            if (e.Row.DataContext is InvoicePlanRow row && (ReferenceEquals(e.Column, _colName) || ReferenceEquals(e.Column, _colBarcode) || ReferenceEquals(e.Column, _colUnit)) && row.IsFound)
                e.Cancel = true;
        };
        _grid.CellEditEnded += (_, e) =>
        {
            if (e.Row?.DataContext is InvoicePlanRow planRow && ReferenceEquals(e.Column, _colBarcode) && e.EditAction == DataGridEditAction.Commit && _barcodeBefore is { } before)
                _ = ValidateBarcodeAsync(planRow, before); // 2026-11-20: формат 4–14 цифр, дубль в накладной, владелец в каталоге
            if (e.Row?.DataContext is InvoicePlanRow planRow2)
                planRow2.Line.CommitText(); // 2026-10-28 (ДЕНЬГИ): сырой набранный текст цены («100.», «100,6») → нормальный показ («100,60») по выходу из ячейки
            Dispatcher.UIThread.Post(RefreshSummary, DispatcherPriority.Background);
        };
    }

    /// <summary>Статус строки (цвет по ключу темы) и, у «похожего» товара, кнопки «✓ Это он» и «≠ Другой товар» прямо в ячейке: на узком окне
    /// таблица прокручивается вбок, а решение по строке остаётся на виду слева.</summary>
    private sealed class StatusCell : Grid
    {
        private InvoicePlanRow? _row;
        private readonly TextBlock _text = new ThemedText("NurFontCaption") { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
        private readonly Button _confirm;
        private readonly Button _other;
        private readonly Button _pick;

        public StatusCell(Action<InvoicePlanRow> onConfirm, Action<InvoicePlanRow> onOther, Action<InvoicePlanRow, Control> onPick)
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto");
            _confirm = Small("✓", T("Это он — подтвердить", "Ушул эле — ырастоо", "That's it — confirm", "Bu o — onayla", "Aynan shu — tasdiqlash"));
            _other = Small("≠", T("Это другой товар — создать новым", "Бул башка товар — жаңы кылып түзүү", "A different product — create as new", "Başka bir ürün — yeni olarak oluştur", "Boshqa mahsulot — yangi qilib yaratish"));
            // 2026-11-03: «▾» — другие похожие товары (до 5), «Новый товар», «Забыть соответствие», «Пропустить».
            _pick = Small("▾", T("Выбрать другой товар из похожих, новый товар или пропустить", "Окшоштордон башка товар тандоо, жаңы товар же өткөрүп жиберүү", "Pick another similar item, a new item, or skip",
                "Benzerlerden başka ürün seç, yeni ürün veya atla", "O'xshashlardan boshqa mahsulot tanlash, yangi mahsulot yoki o'tkazib yuborish"));
            _confirm.Click += (_, _) => { if (_row is not null) onConfirm(_row); };
            _other.Click += (_, _) => { if (_row is not null) onOther(_row); };
            _pick.Click += (_, _) => { if (_row is not null) onPick(_row, _pick); };
            SetColumn(_text, 0);
            SetColumn(_confirm, 1);
            SetColumn(_other, 2);
            SetColumn(_pick, 3);
            Children.Add(_text);
            Children.Add(_confirm);
            Children.Add(_other);
            Children.Add(_pick);
        }

        private static Button Small(string text, string tip)
        {
            var b = new Button { Content = text, Width = 44, Height = 44, MinWidth = 44, MinHeight = 44, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 2, 0), FontSize = 16 };
            b.Classes.Add("modal-secondary");
            ToolTip.SetTip(b, tip);
            Avalonia.Automation.AutomationProperties.SetName(b, tip);
            return b;
        }

        protected override void OnDataContextChanged(EventArgs e)
        {
            base.OnDataContextChanged(e);
            if (_row is not null)
                _row.PropertyChanged -= OnChanged;
            _row = DataContext as InvoicePlanRow;
            if (_row is not null)
                _row.PropertyChanged += OnChanged;
            Refresh();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            Refresh();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            if (_row is not null)
                _row.PropertyChanged -= OnChanged;
            _row = null;
        }

        private void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

        private void Refresh()
        {
            if (_row is null)
                return;
            _text.Text = _row.StatusText;
            _confirm.IsVisible = _row.NeedsConfirm;
            _other.IsVisible = _row.CanDecide;
            _pick.IsVisible = _row.CanPick;
            if (this.TryFindResource(_row.StatusBrushKey, ActualThemeVariant, out var brush) && brush is IBrush b)
                _text.Foreground = b;
        }
    }

    private static Control NameCell()
    {
        var main = new TextBlock { FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis };
        main.Bind(TextBlock.TextProperty, new Binding("Line.ProductName"));
        main.Bind(TextBlock.ForegroundProperty, main.GetResourceObservable("BrushText"));
        var sub = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        sub.Bind(TextBlock.TextProperty, new Binding("SubText"));
        sub.Bind(Visual.IsVisibleProperty, new Binding("HasSubText"));
        sub.Bind(TextBlock.ForegroundProperty, sub.GetResourceObservable("BrushTextSoft"));
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0), Spacing = 1, Children = { main, sub } };
        // Подсказка с полным текстом (название и замечания длинные).
        panel.Bind(ToolTip.TipProperty, new Binding("SubText"));
        return panel;
    }

    private string? _barcodeBefore;

    private IEnumerable<InvoiceCodeRow> PlanCodeRows() =>
        _plan.Rows.Select(r => new InvoiceCodeRow(r, r.Line.ProductName, r.IsFound ? r.Line.ProductId : null, r.Line.Barcode, r.Line.ExtraBarcodes.Select(v => v.Barcode).ToList()));

    /// <summary>2026-11-20: код новой строки поправили руками или сканером — тот же шаг, что в «Приёме товара»: формат, дубль внутри накладной, владелец в каталоге («Выбрать его» — строка становится этим
    /// товаром). Не принят — прежний код возвращается, причина — в строке сообщений.</summary>
    private async Task ValidateBarcodeAsync(InvoicePlanRow row, string before)
    {
        var typed = row.Line.Barcode;
        if (row.IsFound || string.Equals(InvoiceBarcodeRules.Clean(typed), before, StringComparison.OrdinalIgnoreCase))
            return;
        var ctx = new BarcodeRowContext(row, null, true, row.Line.ProductName, PlanCodeRows);
        var r = await InvoiceBarcodeKit.CommitAsync(this, ctx, typed).ConfigureAwait(true);
        switch (r.Kind)
        {
            case BarcodeCommitKind.Set or BarcodeCommitKind.Cleared:
                row.Line.Barcode = r.Code;
                break;
            case BarcodeCommitKind.UseOwner when r.Owner is { } owner:
                _plan.ChooseCandidate(row, new InvoiceCandidate(owner, 1.0), InvoiceMatchKind.Barcode);
                break;
            default:
                row.Line.Barcode = before;
                break;
        }
        _aiNote.IsVisible = r.Message.Length > 0;
        _aiNote.Text = r.Message;
        RefreshSummary();
    }

    /// <summary>«+N» строки: окно доп. штрихкодов (новый товар — список остаётся в строке и уйдёт в создание; товар склада — пишется на сервер).</summary>
    private Control ExtrasCell(InvoicePlanRow? row)
    {
        if (row is null)
            return new Border();
        var count = row.Line.IsNew ? row.Line.ExtraBarcodes.Count : ProductActions.Find(row.Line.ProductId)?.AlternateBarcodeVariants?.Count(v => !string.IsNullOrWhiteSpace(v.Barcode)) ?? 0;
        var b = new Button
        {
            Content = count > 0 ? "+" + count.ToString(CultureInfo.InvariantCulture) : "+", MinHeight = 36, MinWidth = 48, Padding = new Thickness(8, 0), FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        b.Classes.Add("sec-outline");
        var tip = InvoiceBarcodeKit.ExtrasFull;
        ToolTip.SetTip(b, tip);
        Avalonia.Automation.AutomationProperties.SetName(b, tip + " " + row.Line.ProductName);
        b.Click += async (_, _) =>
        {
            _grid.CommitEdit();
            var outcome = await InvoiceBarcodeKit.EditExtrasFlowAsync(this, row.Line.ProductName, row.Line.Barcode, row.Line.ProductId, row.Line.IsNew, row.Line.ExtraBarcodes, row, PlanCodeRows).ConfigureAwait(true);
            if (outcome is null)
                return;
            if (outcome.List is not null && row.Line.IsNew)
                row.Line.ExtraBarcodes = outcome.List;
            _aiNote.IsVisible = outcome.Message.Length > 0;
            _aiNote.Text = outcome.Message;
            var shown = row.Line.IsNew ? row.Line.ExtraBarcodes.Count : outcome.List?.Count ?? count;
            b.Content = shown > 0 ? "+" + shown.ToString(CultureInfo.InvariantCulture) : "+";
        };
        return b;
    }

    private Control RemoveCell()
    {
        var remove = new Button { Content = "✕", Width = 44, Height = 44, MinWidth = 44, MinHeight = 44, Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        remove.Classes.Add("modal-secondary");
        var tip = T("Убрать строку", "Сапты алып салуу", "Remove the line", "Satırı kaldır", "Qatorni olib tashlash");
        ToolTip.SetTip(remove, tip);
        Avalonia.Automation.AutomationProperties.SetName(remove, tip);
        remove.Click += (s, _) =>
        {
            if (s is Button { DataContext: InvoicePlanRow r })
            {
                _grid.CommitEdit();
                _plan.Rows.Remove(r);
                RefreshSummary();
                Dispatcher.UIThread.Post(Refit, DispatcherPriority.Background);
            }
        };
        return remove;
    }

    // ------------------------------------------------------------------ выбор другого товара и «Подобрать ИИ» (2026-11-03)

    private void ShowPickMenu(InvoicePlanRow row, Control anchor)
    {
        _grid.CommitEdit();
        var flyout = new MenuFlyout { Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedLeft };
        void AddItem(string header, Action act)
        {
            var item = new MenuItem { Header = header, MinHeight = 44 };
            item.Click += (_, _) => act();
            flyout.Items.Add(item);
        }
        var current = row.IsFound ? row.Match.Tile : null;
        foreach (var c in row.Alternatives.Where(c => !ReferenceEquals(c.Tile, current)))
        {
            var candidate = c;
            AddItem("≈ " + row.CandidateText(candidate), () =>
            {
                _plan.ChooseCandidate(row, candidate);
                RefreshSummary();
            });
        }
        if (row.IsFound && row.CanDecide)
            AddItem(T("Новый товар — это не он", "Жаңы товар — бул ал эмес", "New item — this is not it", "Yeni ürün — bu o değil", "Yangi mahsulot — bu u emas"), () =>
            {
                _plan.MakeNew(row);
                RefreshSummary();
            });
        if (row.Match.Kind == InvoiceMatchKind.Memory)
            AddItem(T("Забыть соответствие (поставщик)", "Дал келүүнү унутуу (жеткирүүчү)", "Forget this match (supplier)", "Eşleşmeyi unut (tedarikçi)", "Moslikni unutish (yetkazib beruvchi)"), () =>
            {
                _plan.ForgetMemory(row);
                RefreshSummary();
            });
        flyout.Items.Add(new Separator());
        AddItem(T("Пропустить строку (убрать)", "Сапты өткөрүп жиберүү (алып салуу)", "Skip the line (remove)", "Satırı atla (kaldır)", "Qatorni o'tkazib yuborish (olib tashlash)"), () =>
        {
            _plan.Rows.Remove(row);
            RefreshSummary();
            Dispatcher.UIThread.Post(Refit, DispatcherPriority.Background);
        });
        flyout.ShowAt(anchor);
    }

    private void UpdateAiButton()
    {
        var running = _aiCts is not null;
        var available = InvoiceAiPicker.IsAvailable(out var hint);
        _aiPick.Content = running ? T("Остановить ИИ", "ЖИни токтотуу", "Stop AI", "YZ'yi durdur", "SI ni to'xtatish") : T("Подобрать ИИ", "ЖИ менен тандоо", "Match with AI", "YZ ile eşleştir", "SI bilan tanlash");
        _aiPick.IsEnabled = available || running;
        ToolTip.SetTip(_aiPick, available
            ? T("ИИ предложит похожий товар склада для строк «Новый». Ничего не записывается без вашего подтверждения.", "ЖИ «Жаңы» саптар үчүн кампадан окшош товарды сунуштайт. Сиздин ырастооңузсуз эч нерсе жазылбайт.",
                "The AI suggests a similar stock item for “New” lines. Nothing is applied without your confirmation.", "YZ «Yeni» satırlar için benzer depo ürününü önerir. Onayınız olmadan hiçbir şey yazılmaz.",
                "SI «Yangi» qatorlar uchun omborda o'xshash mahsulotni taklif qiladi. Tasdiqlashingizsiz hech narsa yozilmaydi.")
            : hint);
        Avalonia.Automation.AutomationProperties.SetName(_aiPick, _aiPick.Content?.ToString());
    }

    private async Task RunAiPickAsync()
    {
        if (_aiCts is not null)
        {
            _aiCts.Cancel();
            return;
        }
        _grid.CommitEdit();
        var rows = InvoiceAiPicker.Eligible(_plan);
        if (rows.Count == 0)
        {
            _aiNote.Text = T("Нет строк «Новый», которые нужно подбирать.", "Подбирать керек «Жаңы» саптар жок.", "No “New” lines to match.", "Eşleştirilecek «Yeni» satır yok.", "Tanlash kerak bo'lgan «Yangi» qatorlar yo'q.");
            _aiNote.IsVisible = true;
            return;
        }
        var cts = _aiCts = new CancellationTokenSource();
        UpdateAiButton();
        _aiNote.IsVisible = true;
        _aiNote.Text = T($"ИИ подбирает: 0 из {rows.Count}…", $"ЖИ тандап жатат: 0 / {rows.Count}…", $"AI is matching: 0 of {rows.Count}…", $"YZ eşleştiriyor: 0 / {rows.Count}…", $"SI tanlayapti: 0 / {rows.Count}…");
        var plan = _plan;
        try
        {
            var result = await Task.Run(() => InvoiceAiPicker.RunAsync(plan, rows, (row, pick) => Dispatcher.UIThread.Post(() =>
            {
                // План мог смениться (сопоставление столбцов) или строку убрали — тогда ответ ИИ не применяем.
                if (!ReferenceEquals(plan, _plan) || pick is null || !plan.Rows.Contains(row) || !row.IsNew)
                    return;
                plan.ChooseCandidate(row, new InvoiceCandidate(pick.Tile, 0.7), InvoiceMatchKind.Ai, pick.Reason);
                RefreshSummary();
            }), (done, total) => Dispatcher.UIThread.Post(() =>
            {
                if (!cts.IsCancellationRequested)
                    _aiNote.Text = T($"ИИ подбирает: {done} из {total}…", $"ЖИ тандап жатат: {done} / {total}…", $"AI is matching: {done} of {total}…", $"YZ eşleştiriyor: {done} / {total}…", $"SI tanlayapti: {done} / {total}…");
            }), cts.Token)).ConfigureAwait(true);
            _aiNote.Text = cts.IsCancellationRequested
                ? T("Подбор ИИ остановлен.", "ЖИ тандоо токтотулду.", "AI matching stopped.", "YZ eşleştirmesi durduruldu.", "SI tanlashi to'xtatildi.")
                : result.Picked > 0
                    ? T($"ИИ предложил товар для {result.Picked} строк — проверьте и нажмите «✓» у каждой.", $"ЖИ {result.Picked} сап үчүн товар сунуштады — текшерип, ар биринде «✓» басыңыз.",
                        $"The AI suggested items for {result.Picked} lines — check each and press “✓”.", $"YZ {result.Picked} satır için ürün önerdi — her birini kontrol edip «✓» basın.", $"SI {result.Picked} qator uchun mahsulot taklif qildi — har birini tekshirib «✓» bosing.")
                    : result.NoAnswer > 0 && result.NoAnswer >= rows.Count
                        ? T("ИИ не ответил (нет связи или лимит) — повторите позже.", "ЖИ жооп берген жок (байланыш жок же лимит) — кийинчерээк кайталаңыз.", "The AI did not answer (no connection or limit) — try again later.",
                            "YZ yanıt vermedi (bağlantı yok veya limit) — daha sonra tekrar deneyin.", "SI javob bermadi (aloqa yo'q yoki limit) — keyinroq urinib ko'ring.")
                        : T("ИИ не нашёл подходящих товаров — строки остаются новыми.", "ЖИ ылайыктуу товар тапкан жок — саптар жаңы бойдон калат.", "The AI found no matching items — the lines stay new.",
                            "YZ uygun ürün bulamadı — satırlar yeni kalıyor.", "SI mos mahsulot topmadi — qatorlar yangi bo'lib qoladi.");
        }
        catch (Exception ex)
        {
            PosLogger.Log($"INVOICE_IMPORT: ИИ-подбор прерван: {ex.GetType().Name}.", "WARNING");
            _aiNote.Text = T("ИИ-подбор не удался — повторите позже.", "ЖИ тандоо ишке ашкан жок — кийинчерээк кайталаңыз.", "AI matching failed — try again later.", "YZ eşleştirmesi başarısız — daha sonra deneyin.", "SI tanlashi muvaffaqiyatsiz — keyinroq urinib ko'ring.");
        }
        finally
        {
            _aiCts = null;
            cts.Dispose();
            UpdateAiButton();
            RefreshSummary();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _aiCts?.Cancel();
        base.OnClosed(e);
    }

    // ------------------------------------------------------------------ события

    private void WireEvents()
    {
        _supplierButton.Click += (_, _) =>
        {
            _supplierPanel.IsVisible = !_supplierPanel.IsVisible;
            if (_supplierPanel.IsVisible)
            {
                FillSupplierList();
                _supplierSearch.Focus();
            }
        };
        _supplierSearch.TextChanged += (_, _) => FillSupplierList();
        _supplierList.SelectionChanged += (_, e) =>
        {
            if (_supplierListSync || _supplierList.SelectedItem is not PurchaseReceivingService.Supplier picked)
                return;
            _supplier = string.IsNullOrEmpty(picked.Id) ? null : picked;
            _supplierChosenByUser = true;
            _supplierPanel.IsVisible = false;
            UpdateSupplierView();
        };
        _newSupplierButton.Click += async (_, _) =>
        {
            if (_req.CreateSupplier is null)
                return;
            _newSupplierButton.IsEnabled = false;
            try
            {
                var header = _plan.Document.Header;
                var created = await _req.CreateSupplier(this, _req.Suppliers,
                    SupplierResolve.Prefill.From(header.SupplierName, header.SupplierInn, null, null, string.IsNullOrWhiteSpace(_numberBox.Text) ? header.Number : _numberBox.Text)).ConfigureAwait(true);
                if (created is not null)
                {
                    _supplier = created;
                    _supplierChosenByUser = true;
                    UpdateSupplierView();
                }
            }
            catch (Exception ex)
            {
                PosLogger.Log($"INVOICE_IMPORT: окно «Новый поставщик» не открылось: {ex.Message}", "WARNING");
            }
            finally
            {
                _newSupplierButton.IsEnabled = true;
            }
        };
        _numberBox.TextChanged += (_, _) => RefreshDuplicate();
        _dateBox.TextChanged += (_, _) => RefreshDuplicate();
        _duplicateOverride.IsCheckedChanged += (_, _) => RefreshSummary();
        _riskOverride.IsCheckedChanged += (_, _) => RefreshSummary();
        _withVat.IsCheckedChanged += (_, _) =>
        {
            _grid.CommitEdit();
            _plan.SetPricesWithVat(_withVat.IsChecked == true);
            RefreshSummary();
        };
        _markupBox.TextChanged += (_, _) =>
        {
            _grid.CommitEdit();
            _plan.SetDefaultMarkup(InvoiceText.TryParseNumber(_markupBox.Text, out var m) && m > 0 && m < 1000 ? m : null);
            RefreshSummary();
        };
        _genCode.IsCheckedChanged += (_, _) => _plan.SetGenerateBarcodes(_genCode.IsChecked == true);
        _optionsToggle.Click += (_, _) =>
        {
            _optionsRow.IsVisible = !_optionsRow.IsVisible;
            _optionsUserOpened = _optionsRow.IsVisible;
            UpdateOptionsToggle();
            Dispatcher.UIThread.Post(Refit, DispatcherPriority.Loaded);
        };
        _aiPick.Click += async (_, _) => await RunAiPickAsync().ConfigureAwait(true);
        _columns.Click += async (_, _) =>
        {
            if (_req.RemapColumns is null)
                return;
            _grid.CommitEdit();
            var next = await _req.RemapColumns(this).ConfigureAwait(true);
            if (next is null)
                return;
            _plan = next;
            _numberBox.Text = string.IsNullOrWhiteSpace(_numberBox.Text) ? _plan.Document.Header.Number : _numberBox.Text;
            BindPlan();
        };
    }

    private bool _supplierListSync;

    private void FillSupplierList()
    {
        var query = (_supplierSearch.Text ?? "").Trim();
        var digits = new string(query.Where(char.IsDigit).ToArray());
        var none = new PurchaseReceivingService.Supplier("", T("Без поставщика", "Жеткирүүчүсүз", "No supplier", "Tedarikçisiz", "Yetkazib beruvchisiz"));
        var items = new List<PurchaseReceivingService.Supplier> { none };
        items.AddRange(_req.Suppliers.Where(s => !string.IsNullOrEmpty(s.Id)
            && (query.Length == 0 || SearchMatch.Matches(query, s.Name) // 2026-10-29: единый поиск
                || (digits.Length >= 3 && new string((s.Phone ?? "").Where(char.IsDigit).ToArray()).Contains(digits, StringComparison.Ordinal))
                || (digits.Length >= 6 && (s.Inn ?? "").Contains(digits, StringComparison.Ordinal)))));
        _supplierListSync = true;
        try
        {
            _supplierList.ItemsSource = items;
            _supplierList.SelectedItem = null;
        }
        finally
        {
            _supplierListSync = false;
        }
    }

    // ------------------------------------------------------------------ поставщик

    private PurchaseReceivingService.Supplier? ChooseInitialSupplier()
    {
        var h = _plan.Document.Header;
        if (_req.Suppliers.Count > 0 && (h.SupplierName.Length > 0 || h.SupplierInn.Length > 0)
            && PurchaseReceivingService.MatchSupplier(_req.Suppliers, h.SupplierName, h.SupplierInn) is { } matched)
            return matched;
        // В накладной поставщика нет (или он не найден) — остаётся тот, что уже выбран в приёмке.
        return h.SupplierName.Length == 0 && h.SupplierInn.Length == 0 ? _req.CurrentSupplier : null;
    }

    private void UpdateSupplierView()
    {
        var h = _plan.Document.Header;
        ToolTip.SetTip(_supplierButton, null);
        _supplierButton.Content = new TextBlock
        {
            Text = _supplier?.Name ?? T("Выберите поставщика ▾", "Жеткирүүчүнү тандаңыз ▾", "Pick a supplier ▾", "Tedarikçi seçin ▾", "Yetkazib beruvchini tanlang ▾"),
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        };
        string note;
        if (_supplier is null && (h.SupplierName.Length > 0 || h.SupplierInn.Length > 0))
        {
            var who = h.SupplierName.Length > 0 ? $"«{h.SupplierName}»" : "";
            var inn = h.SupplierInn.Length > 0 ? " ИНН " + h.SupplierInn : "";
            note = T($"Поставщик из накладной — {who}{inn} — среди ваших не найден. Выберите из списка или нажмите ＋, чтобы создать нового. Можно и без поставщика.",
                $"Накладнойдогу жеткирүүчү — {who}{inn} — тизмеден табылган жок. Тизмеден тандаңыз же жаңысын түзүү үчүн ＋ басыңыз. Жеткирүүчүсүз да болот.",
                $"The invoice supplier — {who}{inn} — is not in your list. Pick one or press ＋ to create it. You can also continue without a supplier.",
                $"Faturadaki tedarikçi — {who}{inn} — listenizde yok. Listeden seçin ya da ＋ ile oluşturun. Tedarikçisiz de devam edebilirsiniz.",
                $"Yuk xatidagi yetkazib beruvchi — {who}{inn} — ro'yxatingizda yo'q. Ro'yxatdan tanlang yoki ＋ bilan yarating. Yetkazib beruvchisiz ham davom etish mumkin.");
        }
        else if (_supplier is not null && !_supplierChosenByUser && (h.SupplierName.Length > 0 || h.SupplierInn.Length > 0))
        {
            var byInn = h.SupplierInn.Length > 0 && string.Equals(new string((_supplier.Inn ?? "").Where(char.IsDigit).ToArray()), h.SupplierInn, StringComparison.Ordinal);
            // 2026-10-30: причина и процент уверенности подбора (SupplierResolve.Find): «по ИНН · 100 %», «по названию · 95 %».
            var why = SupplierResolve.Find(new[] { _supplier }, h.SupplierName, h.SupplierInn)?.Reason ?? "";
            note = byInn
                ? T("Поставщик подобран из накладной: ", "Жеткирүүчү накладнойдон табылды: ", "Supplier matched from the invoice: ", "Tedarikçi faturadan eşleşti: ", "Yetkazib beruvchi yuk xatidan topildi: ") + why
                : T("Поставщик подобран из накладной: ", "Жеткирүүчү накладнойдон табылды: ", "Supplier matched from the invoice: ", "Tedarikçi faturadan eşleşti: ", "Yetkazib beruvchi yuk xatidan topildi: ") + why
                  + T(" — проверьте", " — текшериңиз", " — please check", " — kontrol edin", " — tekshiring");
            if (byInn)
            {
                // коротко, чтобы не отнимать строку у таблицы на низком экране: подсказка — всплывающая у кнопки поставщика
                ToolTip.SetTip(_supplierButton, note);
                note = "";
            }
        }
        else
            note = "";
        _supplierNote.Text = note;
        _supplierNote.IsVisible = note.Length > 0;
        RefreshDuplicate();
    }

    // ------------------------------------------------------------------ план, дубль, итоги

    private void BindPlan()
    {
        _grid.ItemsSource = _plan.Rows;
        _withVat.IsVisible = _plan.Document.AnyVat;
        _withVat.IsChecked = _plan.PricesWithVat;
        _plan.ExternalCodes = _req.TakenCodes;
        _plan.SetGenerateBarcodes(_genCode.IsChecked == true);
        var warnings = _plan.Warnings;
        _warningsBox.IsVisible = warnings.Count > 0;
        _warningsText.Text = string.Join("\n", warnings.Select(w => "⚠ " + w));
        // 2026-10-27 (ревью Ск-1/Ск-14): сумма строк не сошлась с итогом файла (часть строк могла не прочитаться) или валюта не сом (цены не пересчитываются) —
        // «Добавить» доступно только после явной отметки; раньше это было только предупреждение, которое легко пропустить.
        var cur = _plan.Document.Header.Currency;
        var riskParts = new List<string>();
        if (_plan.TotalMismatch)
            riskParts.Add(T("сумма строк не совпала с итогом накладной — возможно, часть строк не прочитана", "саптардын суммасы накладнойдун жыйынтыгына дал келген жок — кээ бир саптар окулбай калышы мүмкүн",
                "the sum of lines does not match the invoice total — some lines may be unread", "satır toplamı fatura toplamıyla uyuşmuyor — bazı satırlar okunmamış olabilir", "qatorlar yig'indisi yuk xati jamiga mos kelmadi — ba'zi qatorlar o'qilmagan bo'lishi mumkin"));
        if (_plan.ForeignCurrency)
            riskParts.Add(T($"валюта накладной — {cur}, цены не пересчитываются в сомы", $"накладнойдун валютасы — {cur}, баалар сомго кайра эсептелбейт",
                $"the invoice currency is {cur}, prices are not converted to som", $"fatura para birimi {cur}, fiyatlar soma çevrilmez", $"yuk xati valyutasi — {cur}, narxlar so'mga o'tkazilmaydi"));
        _riskOverride.IsChecked = false;
        _riskOverride.IsVisible = riskParts.Count > 0;
        _riskOverride.Content = new ThemedText("NurFontCaption")
        {
            TextWrapping = TextWrapping.Wrap, 
            Text = T("Я проверил(а) файл: ", "Файлды текшердим: ", "I have checked the file: ", "Dosyayı kontrol ettim: ", "Faylni tekshirdim: ") + string.Join("; ", riskParts)
                   + T(" — всё равно добавить", " — баары бир кошуу", " — add anyway", " — yine de ekle", " — baribir qo'shish"),
        };
        if (Content is ModalShell shell && !(double.IsFinite(shell.MaxHeight) && shell.MaxHeight < 620))
            shell.Subtitle = SubtitleText();
        UpdateSupplierView();
        RefreshSummary();
    }

    private DateTime? ParsedDate => InvoiceText.ParseDate(_dateBox.Text);

    private void RefreshDuplicate()
    {
        // 2026-10-27 (ревью Ск-2): ключ дубля не зависит от поставщика в окне — номер, дата, ИНН и итог ИЗ ФАЙЛА (формула — в InvoiceImportRegistry).
        _duplicate = InvoiceImportRegistry.FindDuplicate(_req.FileHash, _numberBox.Text ?? "", ParsedDate,
            _plan.Document.Header.SupplierInn, InvoiceImportRegistry.FileTotalOf(_plan.Document.Header));
        _duplicateBox.IsVisible = _duplicate is not null;
        if (_duplicate is not null)
        {
            var when = _duplicate.LoadedAt.ToString("dd.MM.yyyy HH:mm", Ru);
            var who = _duplicate.SupplierName.Length > 0 ? _duplicate.SupplierName : "—";
            var state = _duplicate.Posted
                ? T("оприходована", "кирешеге алынган", "already received", "stoğa alınmış", "kirim qilingan")
                : T("лежит в приёмке (ещё не оприходована)", "кабыл алууда (кирешеге алына элек)", "is in the receiving list (not received yet)", "mal kabulde (henüz stoğa alınmadı)", "qabulda (hali kirim qilinmagan)");
            _duplicateText.Text = T($"Накладная с таким номером уже загружалась: {when} (№ {_duplicate.Number}, поставщик {who}, строк {_duplicate.Items}) — {state}. Повторная загрузка задвоит приход и долг поставщику.",
                $"Мындай номерлүү накладной мурун жүктөлгөн: {when} (№ {_duplicate.Number}, жеткирүүчү {who}, саптар {_duplicate.Items}) — {state}. Кайра жүктөө кирешени жана жеткирүүчүгө карызды эки эсе кылат.",
                $"An invoice with this number was already loaded on {when} (no. {_duplicate.Number}, supplier {who}, {_duplicate.Items} lines) — {state}. Loading it again would double the receipt and the supplier debt.",
                $"Bu numaralı fatura daha önce yüklendi: {when} (no {_duplicate.Number}, tedarikçi {who}, {_duplicate.Items} satır) — {state}. Tekrar yüklemek girişi ve tedarikçi borcunu ikiye katlar.",
                $"Bunday raqamli yuk xati avval yuklangan: {when} (№ {_duplicate.Number}, yetkazib beruvchi {who}, {_duplicate.Items} qator) — {state}. Qayta yuklash kirim va yetkazib beruvchiga qarzni ikki baravar qiladi.");
        }
        else
            _duplicateOverride.IsChecked = false;
        RefreshSummary();
    }

    private void RefreshSummary()
    {
        var totals = _plan.Totals();
        var unconfirmed = _plan.UnconfirmedCount;
        var unrecognized = _plan.UnrecognizedCount;
        var parts = new List<string>
        {
            T($"Строк: {totals.Included}", $"Саптар: {totals.Included}", $"Lines: {totals.Included}", $"Satır: {totals.Included}", $"Qatorlar: {totals.Included}"),
            T($"сумма закупки {Money(totals.LinesTotal)}", $"сатып алуу суммасы {Money(totals.LinesTotal)}", $"purchase total {Money(totals.LinesTotal)}", $"alış toplamı {Money(totals.LinesTotal)}", $"xarid summasi {Money(totals.LinesTotal)}"),
        };
        if (totals.FileTotal is { } ft)
            parts.Add(totals.Matches
                ? T($"в накладной {Money(ft)} — сходится", $"накладнойдо {Money(ft)} — дал келет", $"invoice says {Money(ft)} — matches", $"faturada {Money(ft)} — uyuşuyor", $"yuk xatida {Money(ft)} — mos")
                : T($"В НАКЛАДНОЙ {Money(ft)} — РАСХОЖДЕНИЕ {Money(totals.Difference)}", $"НАКЛАДНОЙДО {Money(ft)} — АЙЫРМА {Money(totals.Difference)}", $"INVOICE SAYS {Money(ft)} — DIFFERENCE {Money(totals.Difference)}",
                    $"FATURADA {Money(ft)} — FARK {Money(totals.Difference)}", $"YUK XATIDA {Money(ft)} — FARQ {Money(totals.Difference)}"));
        else
            parts.Add(T("итога цифрой в файле нет", "файлда сан менен жыйынтык жок", "no numeric total in the file", "dosyada rakamla toplam yok", "faylda raqamli jami yo'q"));
        if (unconfirmed > 0)
            parts.Add(T($"подтвердите похожие товары: {unconfirmed}", $"окшош товарларды ырастаңыз: {unconfirmed}", $"confirm similar items: {unconfirmed}", $"benzer ürünleri onaylayın: {unconfirmed}", $"o'xshash mahsulotlarni tasdiqlang: {unconfirmed}"));
        if (unrecognized > 0)
            parts.Add(T($"не распознано (не пойдут в приёмку): {unrecognized}", $"таанылган жок (кабыл алууга кирбейт): {unrecognized}", $"not recognized (will be skipped): {unrecognized}",
                $"tanınmadı (alınmayacak): {unrecognized}", $"tanilmadi (qabulga kirmaydi): {unrecognized}"));
        _summary.Text = string.Join(" · ", parts);
        _summary.Foreground = null;
        _summary.Bind(TextBlock.ForegroundProperty, _summary.GetResourceObservable(!totals.Matches || unconfirmed > 0 ? "BrushWarning" : "BrushTextSoft"));

        var blockedByDuplicate = _duplicate is not null && _duplicateOverride.IsChecked != true;
        var blockedByRisk = _riskOverride.IsVisible && _riskOverride.IsChecked != true;
        _add.IsEnabled = totals.Included > 0 && unconfirmed == 0 && !blockedByDuplicate && !blockedByRisk;
        _add.Content = T($"Добавить в приёмку ({totals.Included})", $"Кабыл алууга кошуу ({totals.Included})", $"Add to receiving ({totals.Included})", $"Mal kabule ekle ({totals.Included})", $"Qabulga qo'shish ({totals.Included})");
        Avalonia.Automation.AutomationProperties.SetName(_add, _add.Content?.ToString());
    }

    // ------------------------------------------------------------------ готово

    private void Commit()
    {
        _grid.CommitEdit();
        // 2026-10-27 (ревью Ск-4): правка количества/названия при CommitEdit могла вернуть «нераспознанную» похожую строку в список и снять готовность —
        // состояние кнопки пересчитываем сейчас, а не ждём отложенного RefreshSummary.
        RefreshSummary();
        if (!_add.IsEnabled || _plan.UnconfirmedCount > 0)
            return;
        var lines = _plan.ToReceivingLines(_req.TakenCodes());
        if (lines.Count == 0)
            return;
        _plan.CommitMemory(); // 2026-11-03: подтверждённые «похожие» запоминаются для этого поставщика
        var totals = _plan.Totals();
        var h = _plan.Document.Header;
        Chosen = new Result(lines, _supplier, (_numberBox.Text ?? "").Trim(), ParsedDate, totals.LinesTotal, _plan.UnrecognizedCount,
            h.SupplierInn, InvoiceImportRegistry.FileTotalOf(h), h.SupplierName);
        Close();
    }

    /// <summary>Поставщик, выбранный в окне (для проверки и снимков стенда).</summary>
    public PurchaseReceivingService.Supplier? SelectedSupplier => _supplier;

    /// <summary>Для стенда: окно собрано, показать выбранного поставщика и плашки.</summary>
    public void Prepare() => UpdateSupplierView();
}
