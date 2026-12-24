using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

public partial class LabelTemplateEditorDialog : Window
{
    private const double PxPerMm = 8.0;

    /// <summary>Общеупотребимые системные шрифты — все точно есть в Windows, не требуют
    /// проверки на наличие (GDI+ и так тихо подставит запасной, если имя не найдено).</summary>
    private static readonly string[] AvailableFontFamilies =
        { "Arial", "Consolas", "Segoe UI", "Calibri", "Times New Roman", "Verdana", "Tahoma" };

    // Подписи пресетов считаются на языке интерфейса при каждом обращении; сравниваются они
    // только между собой (список комбобокса строится из этого же массива).
    private static (double WidthMm, double HeightMm, string Label)[] SizePresets => new (double WidthMm, double HeightMm, string Label)[]
    {
        (39, 29, Tr.T("39×29 мм", "39×29 мм", "39×29 mm", "39×29 mm", "39×29 mm")),
        (58, 40, Tr.T("58×40 мм", "58×40 мм", "58×40 mm", "58×40 mm", "58×40 mm")),
        (40, 30, Tr.T("40×30 мм (по умолчанию)", "40×30 мм (демейки)", "40×30 mm (default)", "40×30 mm (varsayılan)", "40×30 mm (standart)")),
    };

    private static string CustomSizeLabel => Tr.T("Свой размер", "Жеке өлчөм", "Custom size", "Özel boyut", "Maxsus o'lcham");

    /// <summary>Подпись элемента на холсте и в заголовке панели свойств — те же слова, что на
    /// кнопках инструментов слева.</summary>
    private static string ElementLabel(LabelElementKind kind) => kind switch
    {
        LabelElementKind.Barcode => Tr.T("Штрих-код", "Штрих-код", "Barcode", "Barkod", "Shtrix-kod"),
        LabelElementKind.ProductName => Tr.T("Название", "Аталышы", "Name", "Ad", "Nomi"),
        LabelElementKind.Price => Tr.T("Цена", "Баасы", "Price", "Fiyat", "Narx"),
        LabelElementKind.Sku => Tr.T("Артикул", "Артикул", "SKU", "Stok kodu", "Artikul"),
        LabelElementKind.Unit => Tr.T("Ед. изм.", "Өлч. бирд.", "Unit", "Birim", "O'lchov birligi"),
        LabelElementKind.StoreName => Tr.T("Магазин", "Дүкөн", "Store", "Mağaza", "Do'kon"),
        LabelElementKind.Variant => Tr.T("Размер и цвет", "Өлчөм жана түс", "Size and colour", "Beden ve renk", "O'lcham va rang"),
        _ => "",
    };

    private static readonly string[] CurrencyPresets = { "сом", "$", "₽", "so'm", "₸", "₺" };

    /// <summary>Какой из 6 элементов этикетки сейчас выбран в левой панели инструментов —
    /// определяет, что показывает панель свойств справа (2026-09-06, редизайн по макету).</summary>
    // 2026-10-06 (О-25, магазин одежды): + «Размер и цвет».
    private enum LabelElementKind { Barcode, ProductName, Price, Sku, Unit, StoreName, Variant }

    /// <summary>2026-10-06 (О-25): образец размера и цвета для предпросмотра — только когда строка включена
    /// (выключенная строка дописывается к названию, а у продуктового магазина размеров нет).</summary>
    private string? SampleVariantText => _template.Variant is { Enabled: true } ? "44, " + Tr.T("Красный", "Кызыл", "Red", "Kırmızı", "Qizil") : null;

    private readonly LabelTemplate _template;
    private readonly string _sampleProductName;
    private readonly string _sampleBarcode;
    private readonly string? _samplePriceText;
    private readonly Action<LabelTemplate> _saveAction;
    /// <summary>2026-10-27 (аудит редакторов, Б-1): шаблон на момент открытия — «Сохранить» без правок ничего не пишет на диск.</summary>
    private readonly string _openedJson;
    /// <summary>2026-10-27 (Б-2): редактор ЭТИКЕТКИ (не ценника: у ценника есть titleOverride) — платный, открывается только с покупкой.</summary>
    private readonly bool _isLabelEditor;

    private readonly Dictionary<LabelElementKind, Border> _canvasBoxes = new();
    private readonly Dictionary<LabelElementKind, Button> _toolButtons = new();

    private LabelElementKind _selectedKind = LabelElementKind.ProductName;
    private double _zoom = 1.0;

    private Border? _dragTarget;
    private LabelElementLayout? _dragLayout;
    private Point _dragStartPointerCanvas;
    private double _dragStartXMm;
    private double _dragStartYMm;
    private double _dragStartWidthMm;
    private double _dragStartHeightMm;
    private bool _isResizing;

    private double Scale => PxPerMm * _zoom;

    public bool Saved { get; private set; }

    /// <summary>Parameterless ctor required by Avalonia XAML runtime loader / designer; им же редактор открывают из Склада и
    /// Маркетплейса.
    /// 2026-10-27 (аудит редакторов, Б-1): раньше брался <see cref="LabelTemplate.CreateDefault"/> — «Сохранить» затирало настоящий
    /// шаблон магазина шаблоном по умолчанию. Теперь открывается сохранённый шаблон (<see cref="LabelTemplateStore.Load"/>).</summary>
    public LabelTemplateEditorDialog()
        : this(LabelTemplateStore.Load(),
               Tr.T("Образец товара", "Товардын үлгүсү", "Sample product", "Örnek ürün", "Mahsulot namunasi"),
               "4870145004807",
               Tr.T("285 сом", "285 сом", "285 som", "285 som", "285 so'm"))
    {
    }

    public LabelTemplateEditorDialog(
        LabelTemplate template, string sampleProductName, string sampleBarcode, string? samplePriceText,
        Action<LabelTemplate>? saveAction = null, string? titleOverride = null)
    {
        _template = template.Clone();
        _openedJson = System.Text.Json.JsonSerializer.Serialize(_template);
        _isLabelEditor = string.IsNullOrWhiteSpace(titleOverride);
        _sampleProductName = sampleProductName;
        _sampleBarcode = string.IsNullOrWhiteSpace(sampleBarcode) ? "4870145004807" : sampleBarcode;
        _samplePriceText = samplePriceText;
        _saveAction = saveAction ?? LabelTemplateStore.Save;

        InitializeComponent();
        this.FitToScreen();

        if (!string.IsNullOrWhiteSpace(titleOverride))
            Title = titleOverride;

        // 2026-10-26: шаблон этикетки (не ценника) — можно сразу перейти к массовой печати этикеток и штрихкодов.
        BulkPrintButton.Content = Tr.T("Печать штрихкодов и ценников…", "Штрих-коддорду жана баа белгилерин басуу…", "Print barcodes and price tags…", "Barkod ve fiyat etiketi yazdır…", "Shtrix-kod va narx yorliqlarini chop etish…");
        BulkPrintButton.IsVisible = saveAction is null;
        // 2026-10-22 (модалки, пакет 3): видимая подпись у кнопок масштаба холста (раньше — только всплывающая подсказка).
        ZoomCaption.Text = Tr.T("Масштаб", "Масштаб", "Zoom", "Yakınlaştırma", "Masshtab");

        LabelWidthBox.Value = (decimal)_template.WidthMm;
        LabelHeightBox.Value = (decimal)_template.HeightMm;
        LabelWidthBox.ValueChanged += LabelSize_Changed;
        LabelHeightBox.ValueChanged += LabelSize_Changed;

        SizePresetCombo.ItemsSource = SizePresets.Select(p => p.Label).Append(CustomSizeLabel).ToArray();
        SizePresetCombo.SelectedItem = FindMatchingPresetLabel();
        SizePresetCombo.SelectionChanged += SizePresetCombo_SelectionChanged;

        BuildToolButtons();
        BuildCanvas();
        SelectElement(_selectedKind);
        RefreshPreview();
        InitPrinterCalibration();
    }

    // ------------------------------------------------------------------ калибровка принтера
    // 2026-10-01, владелец: «настройка штрихкодовой: пропускает наклейки и печатает не на том месте».
    // Значения — в UserPreferences (этот компьютер), действуют на этикетки и ценники; сохраняются
    // кнопкой «Сохранить» и перед пробной печатью.

    private static readonly (string Key, Func<string> Text)[] RawLanguages =
    {
        ("escpos", () => Tr.T("ESC/POS (как раньше)", "ESC/POS (мурункудай)", "ESC/POS (as before)", "ESC/POS (eskisi gibi)", "ESC/POS (avvalgidek)")),
        ("escpos_gap", () => Tr.T("ESC/POS + подача до зазора", "ESC/POS + боштукка чейин берүү", "ESC/POS + feed to gap", "ESC/POS + boşluğa kadar besleme", "ESC/POS + oraliqqacha surish")),
        ("tspl", () => Tr.T("TSPL (принтер этикеток)", "TSPL (этикетка принтери)", "TSPL (label printer)", "TSPL (etiket yazıcısı)", "TSPL (yorliq printeri)")),
    };

    private void InitPrinterCalibration()
    {
        var prefs = UserPreferences.Instance;
        LabelGapText.Text = Tr.T("Зазор между наклейками, мм", "Чаптамалардын ортосундагы боштук, мм", "Gap between labels, mm", "Etiketler arası boşluk, mm", "Yorliqlar orasidagi oraliq, mm");
        LabelOffsetXText.Text = Tr.T("Сдвиг вправо, мм", "Оңго жылдыруу, мм", "Shift right, mm", "Sağa kaydır, mm", "O'ngga surish, mm");
        LabelOffsetYText.Text = Tr.T("Сдвиг вниз, мм", "Төмөн жылдыруу, мм", "Shift down, mm", "Aşağı kaydır, mm", "Pastga surish, mm");
        LabelRawLangText.Text = Tr.T("Печать без драйвера (USB/COM)", "Драйверсиз басып чыгаруу (USB/COM)", "Printing without a driver (USB/COM)", "Sürücüsüz yazdırma (USB/COM)", "Drayversiz chop etish (USB/COM)");
        LabelPageFromTemplateCheck.Content = Tr.T("Размер страницы — по этикетке", "Барактын өлчөмү — этикетка боюнча", "Page size = label size", "Sayfa boyutu = etiket boyutu", "Sahifa o'lchami — yorliq bo'yicha");
        LabelCalibHint.Text = Tr.T(
            "Если принтер пропускает наклейки или печатает со сдвигом: 1) ширина и высота — как у наклейки на рулоне; 2) зазор — обычно 2–3 мм; 3) откалибруйте принтер (зажмите FEED до мигания); 4) сдвиг двигает картинку, минус — влево/вверх. Принтер без драйвера (Xprinter, TSC, Gprinter) — выберите TSPL.",
            "Принтер чаптамаларды өткөрүп жиберсе же жылып басса: 1) туурасы жана бийиктиги — рулондогу чаптамадай; 2) боштук — адатта 2–3 мм; 3) принтерди калибрлеңиз (FEED баскычын жымылдаганга чейин басып туруңуз); 4) жылдыруу сүрөттү жылдырат, минус — солго/өйдө. Драйверсиз принтер (Xprinter, TSC, Gprinter) — TSPL тандаңыз.",
            "If the printer skips labels or prints off-position: 1) width and height must match the label on the roll; 2) gap is usually 2–3 mm; 3) calibrate the printer (hold FEED until it blinks); 4) shift moves the image, minus = left/up. Printer without a driver (Xprinter, TSC, Gprinter) — choose TSPL.",
            "Yazıcı etiket atlıyor veya kaymış basıyorsa: 1) genişlik ve yükseklik rulodaki etiketle aynı olmalı; 2) boşluk genellikle 2–3 mm; 3) yazıcıyı kalibre edin (FEED'e yanıp sönene kadar basılı tutun); 4) kaydırma resmi taşır, eksi = sola/yukarı. Sürücüsüz yazıcı (Xprinter, TSC, Gprinter) — TSPL seçin.",
            "Printer yorliqlarni o'tkazib yuborsa yoki surilib chop etsa: 1) eni va bo'yi — rulondagi yorliq bilan bir xil; 2) oraliq — odatda 2–3 mm; 3) printerni kalibrlang (FEED tugmasini miltillaguncha bosib turing); 4) surish rasmni siljitadi, minus — chapga/yuqoriga. Drayversiz printer (Xprinter, TSC, Gprinter) — TSPL ni tanlang.");

        LabelGapBox.Value = (decimal)prefs.LabelGapMm;
        LabelOffsetXBox.Value = (decimal)prefs.LabelOffsetXMm;
        LabelOffsetYBox.Value = (decimal)prefs.LabelOffsetYMm;
        LabelPageFromTemplateCheck.IsChecked = prefs.LabelPageFromTemplate;
        LabelRawLangCombo.ItemsSource = RawLanguages.Select(l => l.Text()).ToArray();
        var index = Array.FindIndex(RawLanguages, l => l.Key == prefs.LabelRawLanguage);
        LabelRawLangCombo.SelectedIndex = index >= 0 ? index : 0;

        // 2026-11-01 (П-7): плотность, скорость, поворот, датчик (TSPL); «не задавать» по умолчанию — у настроенных принтеров ничего не меняется.
        var notSet = Tr.T("не задавать", "койбоо", "do not set", "ayarlama", "o'rnatmaslik");
        TsplDensityText.Text = Tr.T("Плотность (темнее / светлее)", "Тыгыздык (караңгыраак / ачыгыраак)", "Density (darker / lighter)", "Yoğunluk (koyu / açık)", "Zichlik (to'qroq / ochroq)");
        TsplSpeedText.Text = Tr.T("Скорость", "Ылдамдык", "Speed", "Hız", "Tezlik");
        TsplFlipText.Text = Tr.T("Перевернуть на 180°", "180° буруу", "Rotate by 180°", "180° döndür", "180° ga aylantirish");
        TsplSensorText.Text = Tr.T("Датчик", "Сенсор", "Sensor", "Sensör", "Sensor");
        TsplCalibrateButton.Content = Tr.T("Калибровать датчик", "Сенсорду калибрлөө", "Calibrate sensor", "Sensörü kalibre et", "Sensorni kalibrlash");
        TsplDensityCombo.ItemsSource = new[] { notSet }.Concat(Enumerable.Range(0, 16).Select(n => n.ToString())).ToArray();
        TsplDensityCombo.SelectedIndex = prefs.LabelTsplDensity is { } dn ? Math.Clamp(dn, 0, 15) + 1 : 0;
        TsplSpeedCombo.ItemsSource = new[] { notSet }.Concat(Enumerable.Range(2, 5).Select(n => n.ToString())).ToArray();
        TsplSpeedCombo.SelectedIndex = prefs.LabelTsplSpeed is { } sp ? Math.Clamp(sp, 2, 6) - 1 : 0;
        TsplFlipCombo.ItemsSource = new[] { notSet, Tr.T("нет (0)", "жок (0)", "no (0)", "hayır (0)", "yo'q (0)"), Tr.T("да, 180° (1)", "ооба, 180° (1)", "yes, 180° (1)", "evet, 180° (1)", "ha, 180° (1)") };
        TsplFlipCombo.SelectedIndex = prefs.LabelTsplFlip is { } fl ? (fl ? 2 : 1) : 0;
        TsplSensorCombo.ItemsSource = new[] { notSet, Tr.T("зазор между наклейками", "чаптамалардын ортосундагы боштук", "gap between labels", "etiketler arası boşluk", "yorliqlar orasidagi oraliq"), Tr.T("чёрная метка", "кара белги", "black mark", "siyah işaret", "qora belgi") };
        TsplSensorCombo.SelectedIndex = prefs.LabelTsplSensor switch { "gap" => 1, "bline" => 2, _ => 0 };
        LabelRawLangCombo.SelectionChanged += (_, _) => UpdateTsplVisibility();
        UpdateTsplVisibility();
    }

    private void UpdateTsplVisibility()
    {
        var i = LabelRawLangCombo.SelectedIndex;
        TsplPanel.IsVisible = i >= 0 && i < RawLanguages.Length && RawLanguages[i].Key == "tspl";
        TsplStatusText.IsVisible = TsplPanel.IsVisible && !string.IsNullOrEmpty(TsplStatusText.Text);
    }

    private async void TsplCalibrate_Click(object? sender, RoutedEventArgs e)
    {
        var printerPath = UserPreferences.Instance.LabelPrinterDevicePath;
        if (string.IsNullOrWhiteSpace(printerPath))
        {
            TsplStatusText.Text = LabelPrinterSelector.MissingHint();
            TsplStatusText.IsVisible = true;
            return;
        }
        SavePrinterCalibration();
        TsplCalibrateButton.IsEnabled = false;
        try
        {
            var result = await System.Threading.Tasks.Task.Run(() => BarcodeLabelService.CalibrateSensor(printerPath)).ConfigureAwait(true);
            TsplStatusText.Text = result == LabelPrintResult.Success
                ? Tr.T("Принтер протянет несколько этикеток и запомнит зазор (или метку).", "Принтер бир нече этикетканы тартып, боштукту (же белгини) эстеп калат.", "The printer will feed a few labels and remember the gap (or mark).", "Yazıcı birkaç etiket besleyip boşluğu (veya işareti) hatırlayacak.", "Printer bir nechta yorliqni tortib, oraliqni (yoki belgini) eslab qoladi.")
                : Tr.T("Калибровка не отправлена: нужен принтер на прямом подключении (USB/COM/LPT) с языком TSPL. Подробности в журнале.", "Калибровка жөнөтүлгөн жок: TSPL тилиндеги түз туташкан принтер (USB/COM/LPT) керек. Чоо-жайы журналда.", "Calibration was not sent: a directly connected printer (USB/COM/LPT) with the TSPL language is required. See the log.", "Kalibrasyon gönderilmedi: TSPL dilinde doğrudan bağlı bir yazıcı (USB/COM/LPT) gerekir. Ayrıntılar günlükte.", "Kalibrlash yuborilmadi: TSPL tilidagi to'g'ridan-to'g'ri ulangan printer (USB/COM/LPT) kerak. Tafsilotlar jurnalda.");
            TsplStatusText.IsVisible = true;
        }
        finally
        {
            TsplCalibrateButton.IsEnabled = true;
        }
    }

    private void SavePrinterCalibration()
    {
        var prefs = UserPreferences.Instance;
        prefs.LabelGapMm = Math.Clamp((double)(LabelGapBox.Value ?? 2m), 0, 20);
        prefs.LabelOffsetXMm = Math.Clamp((double)(LabelOffsetXBox.Value ?? 0m), -20, 20);
        prefs.LabelOffsetYMm = Math.Clamp((double)(LabelOffsetYBox.Value ?? 0m), -20, 20);
        prefs.LabelPageFromTemplate = LabelPageFromTemplateCheck.IsChecked != false;
        var i = LabelRawLangCombo.SelectedIndex;
        prefs.LabelRawLanguage = i >= 0 && i < RawLanguages.Length ? RawLanguages[i].Key : "escpos";
        // 2026-11-01 (П-7): 0 — «не задавать» (null)
        prefs.LabelTsplDensity = TsplDensityCombo.SelectedIndex > 0 ? TsplDensityCombo.SelectedIndex - 1 : null;
        prefs.LabelTsplSpeed = TsplSpeedCombo.SelectedIndex > 0 ? TsplSpeedCombo.SelectedIndex + 1 : null;
        prefs.LabelTsplFlip = TsplFlipCombo.SelectedIndex switch { 1 => false, 2 => true, _ => (bool?)null };
        prefs.LabelTsplSensor = TsplSensorCombo.SelectedIndex switch { 1 => "gap", 2 => "bline", _ => null };
        try
        {
            prefs.SaveToDisk();
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Label calibration not saved: {ex.Message}", "WARNING");
        }
    }

    private string FindMatchingPresetLabel()
    {
        foreach (var preset in SizePresets)
        {
            if (Math.Abs(preset.WidthMm - _template.WidthMm) < 0.01 && Math.Abs(preset.HeightMm - _template.HeightMm) < 0.01)
                return preset.Label;
        }
        return CustomSizeLabel;
    }

    private void SizePresetCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (SizePresetCombo.SelectedItem is not string label)
            return;
        var preset = SizePresets.FirstOrDefault(p => p.Label == label);
        if (preset.Label is null)
            return;

        LabelWidthBox.Value = (decimal)preset.WidthMm;
        LabelHeightBox.Value = (decimal)preset.HeightMm;
    }

    // ---------- Левая панель «Инструменты» ----------

    private void BuildToolButtons()
    {
        // 2026-09-07: подписи инструментов теперь на 5 языках (Tr.T), плюс маленькая иконка
        // слева от текста — раньше кнопки были голым текстом без визуальной опоры.
        var tools = new (LabelElementKind Kind, string Icon, string Label)[]
        {
            (LabelElementKind.ProductName, "\U0001F4DD",
                Tr.T("Название", "Аталышы", "Name", "Ad", "Nomi")),
            (LabelElementKind.Barcode, "▦",
                Tr.T("Штрих-код", "Штрих-код", "Barcode", "Barkod", "Shtrix-kod")),
            (LabelElementKind.Price, "\U0001F4B0",
                Tr.T("Цена", "Баасы", "Price", "Fiyat", "Narx")),
            (LabelElementKind.Unit, "⚖",
                Tr.T("Ед. изм.", "Өлч. бирд.", "Unit", "Birim", "O'lchov birligi")),
            (LabelElementKind.StoreName, "\U0001F3EA",
                Tr.T("Магазин", "Дүкөн", "Store", "Mağaza", "Do'kon")),
            (LabelElementKind.Sku, "\U0001F522",
                Tr.T("Артикул", "Артикул", "SKU", "Stok kodu", "Artikul")),
            (LabelElementKind.Variant, "\U0001F455",
                Tr.T("Размер и цвет", "Өлчөм жана түс", "Size and colour", "Beden ve renk", "O'lcham va rang")),
        };

        foreach (var (kind, icon, label) in tools)
        {
            // 2026-10-06: «Размер и цвет» — для одежды; в «Продуктах» инструмента нет (владелец: «не трогай продуктовый»).
            if (kind == LabelElementKind.Variant && !MarketSpheres.IsClothing && !_template.Variant.Enabled)
                continue;
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            content.Children.Add(new ThemedText("NurFontBody") { Text = icon, VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var button = new Button { Content = content, Classes = { "tool-item" } };
            Avalonia.Automation.AutomationProperties.SetName(button, label); // 2026-10-20, этап О9б: имя кнопки для доступности
            button.Click += (_, _) => SelectElement(kind);
            _toolButtons[kind] = button;
            ToolsPanel.Children.Add(button);
        }
    }

    private void SelectElement(LabelElementKind kind)
    {
        _selectedKind = kind;

        foreach (var (kind2, button) in _toolButtons)
            button.Classes.Set("selected", kind2 == kind);
        foreach (var (kind2, box) in _canvasBoxes)
            box.BorderBrush = kind2 == kind ? Brush.Parse("#2563EB") : Brush.Parse("#64748B");
        foreach (var (kind2, box) in _canvasBoxes)
            box.BorderThickness = new Thickness(kind2 == kind ? 2 : 1);

        BuildPropertiesPanel();
    }

    // ---------- Холст ----------

    private void BuildCanvas()
    {
        EditorCanvas.Children.Clear();
        _canvasBoxes.Clear();
        EditorCanvas.Width = _template.WidthMm * Scale;
        EditorCanvas.Height = _template.HeightMm * Scale;

        if (_template.Barcode.Enabled)
            AddElementBox(LabelElementKind.Barcode, _template.Barcode, ElementLabel(LabelElementKind.Barcode), "#FDE68A");
        // 2026-10-26: название и цену тоже можно выключить — печать только штрих-кода / только названия / только цены.
        if (_template.ProductName.Enabled)
            AddElementBox(LabelElementKind.ProductName, _template.ProductName, ElementLabel(LabelElementKind.ProductName), "#BFDBFE");
        if (_template.Price.Enabled)
            AddElementBox(LabelElementKind.Price, _template.Price, ElementLabel(LabelElementKind.Price), "#BBF7D0");

        if (_template.Sku.Enabled)
            AddElementBox(LabelElementKind.Sku, _template.Sku, ElementLabel(LabelElementKind.Sku), "#FBCFE8");
        if (_template.Unit.Enabled)
            AddElementBox(LabelElementKind.Unit, _template.Unit, ElementLabel(LabelElementKind.Unit), "#DDD6FE");
        if (_template.StoreName.Enabled)
            AddElementBox(LabelElementKind.StoreName, _template.StoreName, ElementLabel(LabelElementKind.StoreName), "#FED7AA");
        if (_template.Variant.Enabled)
            AddElementBox(LabelElementKind.Variant, _template.Variant, ElementLabel(LabelElementKind.Variant), "#FECACA");

        foreach (var (kind2, box) in _canvasBoxes)
        {
            box.BorderBrush = kind2 == _selectedKind ? Brush.Parse("#2563EB") : Brush.Parse("#64748B");
            box.BorderThickness = new Thickness(kind2 == _selectedKind ? 2 : 1);
        }
    }

    private void AddElementBox(LabelElementKind kind, LabelElementLayout layout, string label, string colorHex)
    {
        var box = CreateElementBox(layout, label, colorHex, kind);
        _canvasBoxes[kind] = box;
        EditorCanvas.Children.Add(box);
    }

    private Border CreateElementBox(LabelElementLayout layout, string label, string colorHex, LabelElementKind kind)
    {
        var grip = new Border
        {
            Width = 14,
            Height = 14,
            Background = Brush.Parse("#334155"),
            CornerRadius = new CornerRadius(3),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -4, -4),
            Cursor = new Cursor(StandardCursorType.BottomRightCorner),
        };

        var text = new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.Black,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            TextAlignment = Avalonia.Media.TextAlignment.Center,
        };

        var box = new Border
        {
            Background = Brush.Parse(colorHex),
            BorderBrush = Brush.Parse("#64748B"),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.SizeAll),
            Child = new Grid { Children = { text, grip } },
        };

        Canvas.SetLeft(box, layout.XMm * Scale);
        Canvas.SetTop(box, layout.YMm * Scale);
        box.Width = layout.WidthMm * Scale;
        box.Height = layout.HeightMm * Scale;

        box.PointerPressed += (_, e) =>
        {
            SelectElement(kind);
            if (e.Handled)
                return;
            StartDrag(box, layout, e, resize: false);
        };
        box.PointerMoved += (_, e) => OnPointerMoved(box, layout, e);
        box.PointerReleased += (_, _) => EndDrag();

        grip.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            SelectElement(kind);
            StartDrag(box, layout, e, resize: true);
        };
        grip.PointerMoved += (_, e) => OnPointerMoved(box, layout, e);
        grip.PointerReleased += (_, e) =>
        {
            e.Handled = true;
            EndDrag();
        };

        return box;
    }

    private void StartDrag(Border box, LabelElementLayout layout, PointerPressedEventArgs e, bool resize)
    {
        _dragTarget = box;
        _dragLayout = layout;
        _isResizing = resize;
        _dragStartPointerCanvas = e.GetPosition(EditorCanvas);
        _dragStartXMm = layout.XMm;
        _dragStartYMm = layout.YMm;
        _dragStartWidthMm = layout.WidthMm;
        _dragStartHeightMm = layout.HeightMm;
        e.Pointer.Capture(box);
    }

    private void OnPointerMoved(Border box, LabelElementLayout layout, PointerEventArgs e)
    {
        if (!ReferenceEquals(_dragTarget, box) || !ReferenceEquals(_dragLayout, layout))
            return;
        if (!e.GetCurrentPoint(EditorCanvas).Properties.IsLeftButtonPressed)
            return;

        var pos = e.GetPosition(EditorCanvas);
        var deltaXMm = (pos.X - _dragStartPointerCanvas.X) / Scale;
        var deltaYMm = (pos.Y - _dragStartPointerCanvas.Y) / Scale;

        if (_isResizing)
        {
            var maxWidth = Math.Max(4, _template.WidthMm - layout.XMm);
            var maxHeight = Math.Max(3, _template.HeightMm - layout.YMm);
            layout.WidthMm = Math.Clamp(_dragStartWidthMm + deltaXMm, 4, maxWidth);
            layout.HeightMm = Math.Clamp(_dragStartHeightMm + deltaYMm, 3, maxHeight);
            box.Width = layout.WidthMm * Scale;
            box.Height = layout.HeightMm * Scale;
        }
        else
        {
            layout.XMm = Math.Clamp(_dragStartXMm + deltaXMm, 0, Math.Max(0, _template.WidthMm - layout.WidthMm));
            layout.YMm = Math.Clamp(_dragStartYMm + deltaYMm, 0, Math.Max(0, _template.HeightMm - layout.HeightMm));
            Canvas.SetLeft(box, layout.XMm * Scale);
            Canvas.SetTop(box, layout.YMm * Scale);
        }
    }

    private void EndDrag()
    {
        if (_dragTarget is null)
            return;
        _dragTarget = null;
        _dragLayout = null;
        RefreshPreview();
    }

    private void LabelSize_Changed(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        // 2026-11-08 («этикетки не подходят по размеру»): элементы растягиваются вместе с этикеткой, а не остаются на прежних миллиметрах.
        LabelAutoLayout.ScaleToSize(_template,
            Math.Clamp((double)(LabelWidthBox.Value ?? 40m), 15, 150),
            Math.Clamp((double)(LabelHeightBox.Value ?? 30m), 10, 150));

        ClampLayout(_template.Barcode);
        ClampLayout(_template.ProductName);
        ClampLayout(_template.Price);
        ClampLayout(_template.Sku);
        ClampLayout(_template.Unit);
        ClampLayout(_template.StoreName);
        ClampLayout(_template.Variant);

        if (SizePresetCombo.SelectedItem is not string current || current != FindMatchingPresetLabel())
            SizePresetCombo.SelectedItem = FindMatchingPresetLabel();

        BuildCanvas();
        RefreshPreview();
    }

    private void ClampLayout(LabelElementLayout layout)
    {
        layout.WidthMm = Math.Min(layout.WidthMm, _template.WidthMm);
        layout.HeightMm = Math.Min(layout.HeightMm, _template.HeightMm);
        layout.XMm = Math.Clamp(layout.XMm, 0, Math.Max(0, _template.WidthMm - layout.WidthMm));
        layout.YMm = Math.Clamp(layout.YMm, 0, Math.Max(0, _template.HeightMm - layout.HeightMm));
    }

    // ---------- Правая панель «Свойства элемента» ----------

    private void BuildPropertiesPanel()
    {
        PropertiesPanel.Children.Clear();
        PropertiesHeader.Text = ElementLabel(_selectedKind);

        switch (_selectedKind)
        {
            case LabelElementKind.Barcode:
                BuildBarcodeProperties();
                break;
            case LabelElementKind.ProductName:
                AddVisibilityCheckbox(_template.ProductName);
                AddFontControls(_template.ProductName);
                break;
            case LabelElementKind.Price:
                AddVisibilityCheckbox(_template.Price);
                AddFontControls(_template.Price);
                BuildPriceProperties();
                break;
            case LabelElementKind.Sku:
                AddVisibilityCheckbox(_template.Sku);
                AddFontControls(_template.Sku);
                BuildSkuProperties();
                break;
            case LabelElementKind.Unit:
                AddVisibilityCheckbox(_template.Unit);
                AddFontControls(_template.Unit);
                break;
            case LabelElementKind.StoreName:
                AddVisibilityCheckbox(_template.StoreName);
                AddFontControls(_template.StoreName);
                break;
            case LabelElementKind.Variant:
                AddVisibilityCheckbox(_template.Variant);
                AddFontControls(_template.Variant);
                break;
        }
    }

    private void AddVisibilityCheckbox(LabelElementLayout element)
    {
        var check = new CheckBox { Content = Tr.T("Показывать на этикетке", "Этикеткада көрсөтүү", "Show on label", "Etikette göster", "Yorliqda ko'rsatish"), IsChecked = element.Enabled };
        check.Click += (_, _) =>
        {
            element.Enabled = check.IsChecked == true;
            // 2026-10-26: хотя бы один элемент должен остаться — иначе напечатается пустая этикетка.
            if (!element.Enabled && !AnyElementEnabled())
            {
                element.Enabled = true;
                check.IsChecked = true;
                return;
            }
            BuildCanvas();
            RefreshPreview();
        };
        PropertiesPanel.Children.Add(check);
    }

    private bool AnyElementEnabled() =>
        _template.Barcode.Enabled || _template.ProductName.Enabled || _template.Price.Enabled
        || _template.Sku.Enabled || _template.Unit.Enabled || _template.StoreName.Enabled || _template.Variant.Enabled;

    private void AddFontControls(LabelElementLayout element)
    {
        // 2026-10-20, этап О9б: подписи панели свойств — цветами темы (чёрный «Шрифт» пропадал в тёмной теме).
        var fontHeader = new TextBlock { Text = Tr.T("Шрифт", "Шрифт", "Font", "Yazı tipi", "Shrift"), FontWeight = FontWeight.SemiBold };
        fontHeader.Bind(TextBlock.ForegroundProperty, fontHeader.GetResourceObservable("BrushText"));
        PropertiesPanel.Children.Add(fontHeader);

        var fontCombo = new ComboBox { ItemsSource = AvailableFontFamilies, HorizontalAlignment = HorizontalAlignment.Stretch };
        fontCombo.SelectedItem = AvailableFontFamilies.Contains(element.FontFamily)
            ? element.FontFamily
            : (AvailableFontFamilies.Contains(_template.FontFamily) ? _template.FontFamily : AvailableFontFamilies[0]);
        fontCombo.SelectionChanged += (_, _) =>
        {
            if (fontCombo.SelectedItem is string family)
            {
                element.FontFamily = family;
                RefreshPreview();
            }
        };
        PropertiesPanel.Children.Add(fontCombo);

        var sizeLabel = new TextBlock { Text = Tr.T("Размер шрифта, px (0 — автоматически)", "Шрифттин өлчөмү, px (0 — автоматтык түрдө)", "Font size, px (0 = automatic)", "Yazı boyutu, px (0 — otomatik)", "Shrift o'lchami, px (0 — avtomatik)"), FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        sizeLabel.Bind(TextBlock.ForegroundProperty, sizeLabel.GetResourceObservable("BrushTextSoft"));
        PropertiesPanel.Children.Add(sizeLabel);

        var sizeBox = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 1000, // 2026-10-26: потолок 96 убран по просьбе владельца
            Increment = 1,
            FormatString = "0",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Value = (decimal)(element.FontSizePx ?? _template.FontSizePx),
        };
        sizeBox.ValueChanged += (_, _) =>
        {
            element.FontSizePx = (double)(sizeBox.Value ?? 0m);
            RefreshPreview();
        };
        PropertiesPanel.Children.Add(sizeBox);
    }

    private void BuildBarcodeProperties()
    {
        AddVisibilityCheckbox(_template.Barcode);

        var formatLabel = new TextBlock { Text = Tr.T("Тип кодирования", "Коддоо түрү", "Encoding type", "Kodlama türü", "Kodlash turi"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) };
        PropertiesPanel.Children.Add(formatLabel);

        var formatOptions = new (LabelBarcodeFormat Format, string Label)[]
        {
            (LabelBarcodeFormat.Auto, Tr.T("Авто (по длине кода)", "Авто (коддун узундугу боюнча)", "Auto (by code length)", "Otomatik (kod uzunluğuna göre)", "Avto (kod uzunligi bo'yicha)")),
            (LabelBarcodeFormat.Ean13, "EAN-13"),
            (LabelBarcodeFormat.Code128, "Code 128"),
            (LabelBarcodeFormat.QrCode, Tr.T("QR-код", "QR-код", "QR code", "QR kodu", "QR-kod")),
        };
        var formatCombo = new ComboBox { ItemsSource = formatOptions.Select(o => o.Label).ToArray(), HorizontalAlignment = HorizontalAlignment.Stretch };
        formatCombo.SelectedIndex = Array.FindIndex(formatOptions, o => o.Format == _template.BarcodeFormat);

        var digitsCheck = new CheckBox
        {
            Content = Tr.T("Показывать цифры кода", "Коддун сандарын көрсөтүү", "Show code digits", "Kod rakamlarını göster", "Kod raqamlarini ko'rsatish"),
            IsChecked = _template.BarcodeShowDigits,
            Margin = new Thickness(0, 6, 0, 0),
            IsVisible = _template.BarcodeFormat != LabelBarcodeFormat.QrCode,
        };
        digitsCheck.Click += (_, _) =>
        {
            _template.BarcodeShowDigits = digitsCheck.IsChecked == true;
            RefreshPreview();
        };

        formatCombo.SelectionChanged += (_, _) =>
        {
            if (formatCombo.SelectedIndex < 0)
                return;
            _template.BarcodeFormat = formatOptions[formatCombo.SelectedIndex].Format;
            digitsCheck.IsVisible = _template.BarcodeFormat != LabelBarcodeFormat.QrCode;
            RefreshPreview();
        };
        PropertiesPanel.Children.Add(formatCombo);
        PropertiesPanel.Children.Add(digitsCheck);

        var marginLabel = new TextBlock { Text = Tr.T("Плотность (поля), модулей", "Тыгыздык (четтер), модуль", "Margins (quiet zone), modules", "Kenar boşluğu (sessiz bölge), modül", "Zichlik (chetlar), modul"), FontSize = 12, Margin = new Thickness(0, 6, 0, 0) };
        PropertiesPanel.Children.Add(marginLabel);
        var marginBox = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 10,
            Increment = 1,
            FormatString = "0",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Value = _template.BarcodeMargin,
        };
        marginBox.ValueChanged += (_, _) =>
        {
            _template.BarcodeMargin = (int)(marginBox.Value ?? 2m);
            RefreshPreview();
        };
        PropertiesPanel.Children.Add(marginBox);
    }

    private void BuildPriceProperties()
    {
        var currencyLabel = new TextBlock { Text = Tr.T("Валюта", "Валюта", "Currency", "Para birimi", "Valyuta"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) };
        PropertiesPanel.Children.Add(currencyLabel);

        var currencyBox = new AutoCompleteBox
        {
            ItemsSource = CurrencyPresets,
            Text = _template.PriceCurrencyText,
            FilterMode = AutoCompleteFilterMode.None,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        currencyBox.TextChanged += (_, _) =>
        {
            _template.PriceCurrencyText = currencyBox.Text ?? "";
            RefreshPreview();
        };
        PropertiesPanel.Children.Add(currencyBox);

        var hideDecimalsCheck = new CheckBox
        {
            Content = Tr.T("Скрывать копейки/тыйын", "Тыйындарды жашыруу", "Hide tyiyn (cents)", "Kuruşları gizle", "Tiyinlarni yashirish"),
            IsChecked = _template.PriceHideDecimals,
            Margin = new Thickness(0, 6, 0, 0),
        };
        hideDecimalsCheck.Click += (_, _) =>
        {
            _template.PriceHideDecimals = hideDecimalsCheck.IsChecked == true;
            RefreshPreview();
        };
        PropertiesPanel.Children.Add(hideDecimalsCheck);
    }

    private void BuildSkuProperties()
    {
        var overrideLabel = new TextBlock { Text = Tr.T("Заменить текст (пусто — реальный артикул товара)", "Текстти алмаштыруу (бош болсо — товардын чыныгы артикулу)", "Replace text (empty = the product's actual SKU)", "Metni değiştir (boşsa ürünün gerçek stok kodu)", "Matnni almashtirish (bo'sh bo'lsa — mahsulotning haqiqiy artikuli)"), FontSize = 12, Margin = new Thickness(0, 6, 0, 0), TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        PropertiesPanel.Children.Add(overrideLabel);

        var overrideBox = new TextBox { Text = _template.SkuCustomText, HorizontalAlignment = HorizontalAlignment.Stretch };
        overrideBox.TextChanged += (_, _) =>
        {
            _template.SkuCustomText = string.IsNullOrWhiteSpace(overrideBox.Text) ? null : overrideBox.Text;
            RefreshPreview();
        };
        PropertiesPanel.Children.Add(overrideBox);
    }

    // ---------- Предпросмотр, масштаб, тестовая печать ----------

    private void RefreshPreview()
    {
        try
        {
            // 2026-10-29: Android/Linux — System.Drawing недоступен, картинку рисует Avalonia (LabelSceneRenderer).
            PreviewImage.Source = LabelSceneRenderer.LabelPreview(
                _sampleProductName, _sampleBarcode, _samplePriceText, _template,
                sku: "SKU-001", unit: "шт", storeName: UserPreferences.Instance.StoreName, variantText: SampleVariantText);
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Label template preview render failed: {ex}", "WARNING");
        }

        // Штрих-код, который нельзя напечатать как выбрано (не EAN, кириллица, не влезает),
        // раньше просто молча не печатался или печатался нечитаемым — теперь объясняем почему.
        var warning = BarcodeLabelService.DescribeBarcodeProblem(_sampleBarcode, _template);
        // 2026-10-27 (приёмка 26.10, Д-10): крупный ручной шрифт не помещается в блок — текст обрезается по блоку; предупреждаем жёлтой строкой.
        try
        {
            if (BarcodeLabelService.HasTextOverflow(_sampleProductName, _samplePriceText, _template,
                    sku: "SKU-001", unit: "шт", storeName: UserPreferences.Instance.StoreName, variantText: SampleVariantText))
            {
                var overflow = Tr.T("Текст не помещается в блок — увеличьте блок или уменьшите шрифт.", "Текст блокко батпайт — блокту чоңойтуңуз же шрифтти кичирейтиңиз.",
                    "The text does not fit its block — enlarge the block or reduce the font size.", "Metin bloğa sığmıyor — bloğu büyütün veya yazı boyutunu küçültün.",
                    "Matn blokka sig'mayapti — blokni kattalashtiring yoki shriftni kichraytiring.");
                warning = string.IsNullOrEmpty(warning) ? overflow : warning + "\n" + overflow;
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Label template overflow check failed: {ex.Message}", "DEBUG");
        }
        BarcodeWarningText.Text = warning ?? "";
        BarcodeWarningText.IsVisible = warning is not null;
    }

    private void ZoomIn_Click(object? sender, RoutedEventArgs e) => ChangeZoom(0.1);

    private void ZoomOut_Click(object? sender, RoutedEventArgs e) => ChangeZoom(-0.1);

    private void ChangeZoom(double delta)
    {
        _zoom = Math.Clamp(Math.Round(_zoom + delta, 1), 0.5, 2.0);
        ZoomLabel.Text = $"{(int)(_zoom * 100)}%";
        BuildCanvas();
    }

    private async void TestPrintButton_Click(object? sender, RoutedEventArgs e)
    {
        if (!BarcodePrintAccess.IsAllowed()) // 2026-11-01 (П-10)
        {
            StatusText.Text = BarcodePrintAccess.DeniedText;
            return;
        }
        var printerPath = UserPreferences.Instance.LabelPrinterDevicePath;
        if (string.IsNullOrWhiteSpace(printerPath))
        {
            StatusText.Text = LabelPrinterSelector.MissingHint(); // 2026-11-01: единая подсказка
            return;
        }

        SavePrinterCalibration();
        TestPrintButton.IsEnabled = false;
        StatusText.Text = Tr.T("Печать…", "Басып чыгарылууда…", "Printing…", "Yazdırılıyor…", "Chop etilmoqda…");
        try
        {
            var request = new LabelPrintRequest(
                _sampleProductName, _sampleBarcode, _samplePriceText, Copies: 1,
                PrinterName: printerPath, Template: _template,
                Sku: "SKU-001", Unit: "шт", StoreName: UserPreferences.Instance.StoreName, VariantText: SampleVariantText);

            var result = await System.Threading.Tasks.Task.Run(() => BarcodeLabelService.Print(request)).ConfigureAwait(true);
            StatusText.Text = result switch
            {
                LabelPrintResult.Success => LabelPrinterSelector.SentText(LabelPrinterSelector.DisplayName(printerPath)),
                LabelPrintResult.PrinterNotFound => BarcodeLabelService.UsbNotFoundOr(Tr.T("Принтер не найден — выберите его в окне печати этикетки.", "Принтер табылган жок — аны этикетка басып чыгаруу терезесинен тандаңыз.", "Printer not found — select it in the label print window.", "Yazıcı bulunamadı — etiket yazdırma penceresinden seçin.", "Printer topilmadi — uni yorliqni chop etish oynasida tanlang.")),
                _ => Tr.T("Ошибка печати. Подробности в журнале приложения.", "Басып чыгаруу катасы. Чоо-жайы колдонмонун журналында.", "Print error. See the app log for details.", "Yazdırma hatası. Ayrıntılar uygulama günlüğünde.", "Chop etish xatosi. Tafsilotlar dastur jurnalida."),
            };
        }
        finally
        {
            TestPrintButton.IsEnabled = true;
        }
    }

    // ---------- Сброс, сохранение ----------

    private void ResetButton_Click(object? sender, RoutedEventArgs e)
    {
        var defaults = LabelTemplate.CreateDefault();
        _template.WidthMm = defaults.WidthMm;
        _template.HeightMm = defaults.HeightMm;
        _template.FontFamily = defaults.FontFamily;
        _template.FontSizePx = defaults.FontSizePx;
        _template.BarcodeFormat = defaults.BarcodeFormat;
        _template.BarcodeShowDigits = defaults.BarcodeShowDigits;
        _template.BarcodeMargin = defaults.BarcodeMargin;
        _template.PriceCurrencyText = defaults.PriceCurrencyText;
        _template.PriceHideDecimals = defaults.PriceHideDecimals;
        _template.SkuCustomText = defaults.SkuCustomText;
        CopyLayout(defaults.Barcode, _template.Barcode);
        CopyLayout(defaults.ProductName, _template.ProductName);
        CopyLayout(defaults.Price, _template.Price);
        CopyLayout(defaults.Sku, _template.Sku);
        CopyLayout(defaults.Unit, _template.Unit);
        CopyLayout(defaults.StoreName, _template.StoreName);
        CopyLayout(defaults.Variant, _template.Variant);

        LabelWidthBox.Value = (decimal)_template.WidthMm;
        LabelHeightBox.Value = (decimal)_template.HeightMm;
        SizePresetCombo.SelectedItem = FindMatchingPresetLabel();
        _zoom = 1.0;
        ZoomLabel.Text = "100%";

        BuildCanvas();
        SelectElement(_selectedKind);
        RefreshPreview();
    }

    private static void CopyLayout(LabelElementLayout from, LabelElementLayout to)
    {
        to.XMm = from.XMm;
        to.YMm = from.YMm;
        to.WidthMm = from.WidthMm;
        to.HeightMm = from.HeightMm;
        to.Enabled = from.Enabled;
        to.FontFamily = from.FontFamily;
        to.FontSizePx = from.FontSizePx;
    }

    private void SaveButton_Click(object? sender, RoutedEventArgs e)
    {
        SavePrinterCalibration();
        SaveTemplateIfChanged();
        Saved = true;
        Close();
    }

    /// <summary>2026-10-27 (аудит редакторов, Б-1): без правок шаблон не перезаписывается (даже если окно когда-то открылось не с тем шаблоном).</summary>
    private void SaveTemplateIfChanged()
    {
        if (System.Text.Json.JsonSerializer.Serialize(_template) != _openedJson)
            _saveAction(_template);
    }

    /// <summary>2026-10-27 (аудит редакторов, Б-2): страховка — платный редактор этикеток не остаётся открытым без покупки,
    /// каким бы окном его ни открыли (проверка покупки — <see cref="PaidFeatureGate"/>).</summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_isLabelEditor && !PaidFeatureGate.IsUnlocked(PaidFeature.LabelEditor))
        {
            PosLogger.Log("Редактор этикеток открыт без покупки — окно закрыто.", "WARNING");
            Dispatcher.UIThread.Post(Close);
        }
    }

    private void CancelButton_Click(object? sender, RoutedEventArgs e) => Close();

    /// <summary>2026-10-26: сохраняет шаблон (как «Сохранить») и открывает окно «Печать штрихкодов и ценников» с ним.</summary>
    private async void BulkPrintButton_Click(object? sender, RoutedEventArgs e)
    {
        // 2026-10-27 (Б-2): массовая печать — отдельная покупка; проверяем ДО сохранения и закрытия редактора.
        if (!PaidFeatureGate.EnsureUnlocked(PaidFeature.BulkPriceTag, this))
            return;
        SavePrinterCalibration();
        SaveTemplateIfChanged();
        Saved = true;
        var owner = Owner as Window;
        Close();
        await BarcodePrintWindow.Open(owner).ConfigureAwait(true);
    }
}
