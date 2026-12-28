using Avalonia.Controls;
using Avalonia.Interactivity;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

public partial class PrintSettingsView : UserControl
{
    public event EventHandler? SaveRequested;

    /// <summary>2026-11-01: блоки «Сеть (LAN)» принтера чеков и принтера этикеток.</summary>
    public NetworkPrinterPanel ReceiptNetPanel { get; } = new(showUseButton: false);
    public NetworkPrinterPanel LabelNetPanel { get; } = new(showUseButton: true);

    /// <summary>2026-12-01: карточка «Отступы и QR чека».</summary>
    public ReceiptTapeSettingsCard TapeCard { get; } = new();

    /// <summary>2026-11-13: кнопки мастера/диагностики/драйвера для принтера чеков и принтера этикеток.</summary>
    public PrinterSetupBar ReceiptSetupBar { get; }
    public PrinterSetupBar LabelSetupBar { get; }

    /// <summary>2026-11-13: мастер «Подключить принтер» сохранил настройки — поля страницы надо перечитать.</summary>
    public event EventHandler<PrinterWizardResult>? PrinterWizardApplied;

    private TextBlock? _labelLockNote;

    /// <summary>2026-12-11 (решение владельца): принтер этикеток на «Старте», «Мини» и «Своё» — платно (PaidTool.LabelPrinter, модуль «Ценники, этикетки и весы»). Без покупки и без настроенного принтера карточки нет;
    /// уже настроенный принтер работает и остаётся виден, сверху плашка «подключите в Маркетплейсе». Печать этикеток эта проверка не останавливает.</summary>
    private void ApplyLabelPrinterLock()
    {
        var locked = NurMarketKassa.Services.PaidTools.IsLocked(NurMarketKassa.Services.PaidTool.LabelPrinter);
        // 2026-12-13 (аудит 13.12, С-1): «уже настроенный» — только настроенный ДО схемы «Старт» (снимок); принтер, добавленный во время пробы, после неё закрывается.
        var configured = !string.IsNullOrWhiteSpace(NurMarketKassa.Services.UserPreferences.Instance.LabelPrinterDevicePath) && NurMarketKassa.Services.StartSchemeGrandfather.LabelPrinter;
        LabelPrinterCard.IsVisible = !locked || configured;
        if (locked && configured)
        {
            _labelLockNote ??= new TextBlock { FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            _labelLockNote.Text = NurMarketKassa.Services.Tr.T("Принтер этикеток — платная функция: подключите её в Маркетплейсе. Уже настроенный принтер продолжает работать.",
                "Этикетка принтери — акы төлөнүүчү функция: аны Маркетплейстен туташтырыңыз. Мурда жөнгө салынган принтер иштей берет.",
                "The label printer is a paid feature: connect it in the Marketplace. The printer that is already set up keeps working.",
                "Etiket yazıcısı ücretli bir özelliktir: Marketplace'ten bağlayın. Önceden kurulmuş yazıcı çalışmaya devam eder.",
                "Yorliq printeri — pullik funksiya: uni Marketpleysdan ulang. Oldin sozlangan printer ishlashda davom etadi.");
            _labelLockNote.Bind(TextBlock.ForegroundProperty, _labelLockNote.GetResourceObservable("BrushWarning"));
            if (!LabelPrinterStack.Children.Contains(_labelLockNote))
                LabelPrinterStack.Children.Insert(1, _labelLockNote);
        }
        else if (_labelLockNote is not null)
            LabelPrinterStack.Children.Remove(_labelLockNote);
    }

    private void OnLabelModulesChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(ApplyLabelPrinterLock);

    public PrintSettingsView()
    {
        InitializeComponent();
        ApplyLabelPrinterLock();
        AttachedToVisualTree += (_, _) => { NurMarketKassa.Services.FuncModules.Changed += OnLabelModulesChanged; ApplyLabelPrinterLock(); };
        DetachedFromVisualTree += (_, _) => NurMarketKassa.Services.FuncModules.Changed -= OnLabelModulesChanged;
        // 2026-10-27, К-П3: карточка «Телефон как сканер» (только касса Windows/Linux, не программа владельца).
        // 2026-12-11 (решение владельца: на «Старте» не купленное в Настройках не показывается): телефон-сканер — модуль «Касса Плюс» (как «Проверка цены»).
        // 2026-12-13 (мобилка без интернета): в программе владельца карточка есть всегда (приём НОВЫХ товаров с телефона — не платный модуль, работает и на «Старте»); в кассе — как раньше.
        // 2026-12-13 (решение владельца): карточка есть всегда (и на «Старте»): приём товаров с телефона и «Подключить телефон» бесплатны; часть «телефон как сканер в чек» — только с «Касса Плюс»
        // (без покупки карточка про товары без интернета, накопителя сканов нет, сканы в чек не принимаются).
        if (NurMarketKassa.AvaloniaHost.Services.PhoneLinkHost.Supported)
            PhoneLinkHost.Content = new PhoneLinkSettingsView();
        // 2026-12-12 (владелец: «веб- и встроенная камера как сканер штрихкодов и QR-кодов»): карточка «Камера как сканер» — где показывать кнопку камеры (только Windows, где сканер камеры установлен).
        if (NurMarketKassa.AvaloniaHost.Services.CameraScan.IsAvailable && OperatingSystem.IsWindows() && PhoneLinkHost.Parent is Avalonia.Controls.Panel cameraCardPanel)
            cameraCardPanel.Children.Insert(cameraCardPanel.Children.IndexOf(PhoneLinkHost) + 1, new CameraScanSettingsCard());
        // 2026-10-20 (живой аудит кассы, К7): «Печатать чек после оплаты» включён, а в окне оплаты «Напечатать чек»
        // выключен — два переключателя путали. Подпись: этот — главный; окно оплаты помнит последний выбор кассира.
        PrintSwitchHint.Text = NurMarketKassa.Services.Tr.T(
            "Главный выключатель печати: без него чеки не печатаются. В окне оплаты «Напечатать чек» запоминает последний выбор кассира; включение здесь снова включает его. Чеки возврата и внесения/изъятия печатаются по этому выключателю.",
            "Басып чыгаруунун негизги которгучу: ансыз чек басылбайт. Төлөм терезесиндеги «Чекти басып чыгаруу» кассирдин акыркы тандоосун эстейт; бул жерден күйгүзүү аны кайра күйгүзөт. Кайтаруу жана акча салуу/алуу чектери ушул которгуч боюнча басылат.",
            "Main printing switch: without it no receipts are printed. “Print receipt” in the payment window remembers the cashier's last choice; turning this on turns it back on. Return and cash in/out receipts follow this switch.",
            "Ana yazdırma anahtarı: kapalıyken fiş yazdırılmaz. Ödeme penceresindeki «Fiş yazdır» kasiyerin son seçimini hatırlar; burada açmak onu da yeniden açar. İade ve para giriş/çıkış fişleri bu anahtara göre yazdırılır.",
            "Chop etishning asosiy kaliti: usiz chek chop etilmaydi. To'lov oynasidagi «Chekni chop etish» kassirning oxirgi tanlovini eslab qoladi; bu yerda yoqish uni qayta yoqadi. Qaytarish va kirim/chiqim cheklari shu kalit bo'yicha chop etiladi.");
        ReceiptNetHost.Content = ReceiptNetPanel;
        ReceiptTapeHost.Content = TapeCard;
        LabelNetHost.Content = LabelNetPanel;
        // 2026-11-13: мастер «Подключить принтер», «Принтер не печатает?», «Скачать драйвер Xprinter» (окно настроек обновляет поля по PrinterWizardApplied).
        ReceiptSetupBar = new PrinterSetupBar(NurMarketKassa.Services.PrinterSetup.PrinterRole.Receipt, () => ReceiptLptBox.Text);
        LabelSetupBar = new PrinterSetupBar(NurMarketKassa.Services.PrinterSetup.PrinterRole.Label,
            () => (LabelPrinterCombo.SelectedItem as NurMarketKassa.Services.DiscoveredPrinter)?.DevicePath is { Length: > 0 } p ? p : NurMarketKassa.Services.UserPreferences.Instance.LabelPrinterDevicePath);
        ReceiptSetupBar.Applied += (_, r) => PrinterWizardApplied?.Invoke(this, r);
        LabelSetupBar.Applied += (_, r) => PrinterWizardApplied?.Invoke(this, r);
        ReceiptSetupHost.Content = ReceiptSetupBar;
        LabelSetupHost.Content = LabelSetupBar;
        // 2026-11-01 (просьба владельца: два принтера разной модели одновременно): подписи карточки «Принтер этикеток и штрихкодов».
        LabelPrinterTitleText.Text = NurMarketKassa.Services.Tr.T(
            "Принтер этикеток и штрихкодов",
            "Этикетка жана штрих-код принтери",
            "Label and barcode printer",
            "Etiket ve barkod yazıcısı",
            "Yorliq va shtrix-kod printeri");
        LabelPrinterHintText.Text = NurMarketKassa.Services.Tr.T(
            "Штрихкоды, ценники и этикетки печатаются сразу на этот принтер — отдельно от принтера чеков. Оба принтера работают одновременно и не мешают друг другу.",
            "Штрих-коддор, баа белгилери жана этикеткалар түз ушул принтерге басылат — чек принтеринен өзүнчө. Эки принтер тең бир убакта иштеп, бири-бирине тоскоол болбойт.",
            "Barcodes, price tags and labels are printed straight to this printer, separately from the receipt printer. Both printers work at the same time and do not interfere.",
            "Barkodlar, fiyat etiketleri ve etiketler doğrudan bu yazıcıya basılır — fiş yazıcısından ayrı. İki yazıcı aynı anda çalışır ve birbirini engellemez.",
            "Shtrix-kodlar, narx yorliqlari va yorliqlar to'g'ridan-to'g'ri shu printerga chop etiladi — chek printeridan alohida. Ikkala printer bir vaqtda ishlaydi va bir-biriga xalaqit bermaydi.");
        // 2026-11-21 («Редактор чека»): блоки, порядок, шрифт и свой текст шапки/подвала — в отдельном окне с предпросмотром «как напечатает принтер».
        ReceiptEditorTitleText.Text = NurMarketKassa.Services.Tr.T("Редактор чека", "Чек редактору", "Receipt editor", "Fiş düzenleyici", "Chek muharriri");
        ReceiptEditorHintText.Text = NurMarketKassa.Services.Tr.T(
            "Какие блоки печатать и в каком порядке, шрифт и размер каждого блока, свой текст в шапке и подвале. Предпросмотр — как напечатает принтер (58 и 80 мм).",
            "Кайсы блоктор кандай тартипте басылат, ар бир блоктун шрифти жана өлчөмү, баш жана төмөн жагындагы өз тексти. Алдын ала көрүү — принтер кандай басат (58 жана 80 мм).",
            "Which blocks to print and in what order, font and size of each block, your own header and footer text. The preview shows what the printer will print (58 and 80 mm).",
            "Hangi bloklar hangi sırayla basılır, her bloğun yazısı ve boyutu, kendi üst ve alt metniniz. Önizleme yazıcının basacağı gibidir (58 ve 80 mm).",
            "Qaysi bloklar qanday tartibda chop etiladi, har bir blokning shrifti va o‘lchami, o‘z sarlavha va quyi matningiz. Oldindan ko‘rish — printer qanday chop etadi (58 va 80 mm).");
        // 2026-12-28 (XP-N160II): при печати через WinUSB советуем обычный драйвер принтера.
        WinUsbHintText.Text = NurMarketKassa.Services.Tr.T(
            "Если чек печатается с ошибками — поставьте обычный драйвер принтера вместо WinUSB.",
            "Эгер чек ката менен басылса — WinUSB ордуна принтердин кадимки драйверин орнотуңуз.",
            "If receipts print with errors, install the printer's regular driver instead of WinUSB.",
            "Fiş hatalı basılıyorsa WinUSB yerine yazıcının normal sürücüsünü kurun.",
            "Agar chek xato bilan chiqsa — WinUSB o'rniga printerning oddiy drayverini o'rnating.");
        ReceiptLptBox.TextChanged += (_, _) =>
            WinUsbHintText.IsVisible = NurMarketKassa.Services.WinUsbPrinterPort.IsWinUsbDevicePath(ReceiptLptBox.Text?.Trim());
        OpenReceiptEditorButton.Content = NurMarketKassa.Services.Tr.T("Открыть редактор", "Редакторду ачуу", "Open editor", "Düzenleyiciyi aç", "Muharrirni ochish");
        OpenReceiptEditorButton.Click += async (_, _) =>
        {
            // 2026-12-02: редактор открывается с отступами/QR из карточки «Отступы и QR чека» (с ещё не сохранёнными правками); сохранил — карточка показывает то же (одна правда).
            var window = new ReceiptEditorWindow(TapeCard.Look, TapeCard.Compact);
            if (TopLevel.GetTopLevel(this) is Window owner)
            {
                await window.ShowDialog(owner);
                if (window.Saved)
                {
                    TapeCard.SetLook(window.SavedLook);
                    TapeCard.Compact = window.SavedCompact; // 2026-12-04
                }
            }
            else
                window.Show();
        };
        BtnForgetLabelPrinter.Content = NurMarketKassa.Services.Tr.T("Забыть принтер", "Принтерди унутуу", "Forget printer", "Yazıcıyı unut", "Printerni unutish");
        LabelPrinterCombo.PlaceholderText = NurMarketKassa.Services.Tr.T(
            "Принтер этикеток не выбран", "Этикетка принтери тандалган эмес", "No label printer selected",
            "Etiket yazıcısı seçilmedi", "Yorliq printeri tanlanmagan");
    }

    private void Save_Click(object? sender, RoutedEventArgs e) =>
        SaveRequested?.Invoke(this, EventArgs.Empty);
}
