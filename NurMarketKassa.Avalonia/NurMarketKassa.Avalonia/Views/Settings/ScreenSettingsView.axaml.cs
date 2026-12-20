using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

public partial class ScreenSettingsView : UserControl
{
    /// <summary>Id == null represents "Авто (первая активная касса)".</summary>
    public sealed record CashboxOption(string? Id, string Name)
    {
        public override string ToString() => Name;
    }

    // Слайдер с Minimum="50" force-коэрсит значение по умолчанию (0) до 50 синхронно во время
    // InitializeComponent() — до того, как тело конструктора успело бы выставить флаг, поэтому
    // он выставлен по умолчанию инициализатором поля (см. тот же приём и объяснение в
    // ThemeSettingsDialog.axaml.cs для FontSizeSlider).
    private bool _suppressUiScaleChange = true;

    /// <summary>2026-11-05 (аудит №3, В4-10): подпись пункта «Авто» собирается при каждом обращении, а список касс пересобирается при смене языка
    /// (раньше после переключения на узбекский в списке оставался турецкий «Otomatik (ilk aktif kasa)»).</summary>
    private static string AutoCashboxText =>
        Tr.T("Авто (первая активная касса)", "Авто (биринчи активдүү касса)", "Auto (first active till)", "Otomatik (ilk aktif kasa)", "Avto (birinchi faol kassa)");

    private void ApplyOwnKeyboardTexts()
    {
        OwnKeyboardTitle.Text = Tr.T("Своя экранная клавиатура", "Программанын өз экрандык клавиатурасы", "The program's own on-screen keyboard", "Programın kendi ekran klavyesi", "Dasturning o'z ekran klaviaturasi");
        OwnKeyboardDesc.Text = Tr.T("Вместо клавиатуры Windows: русский, кыргызский (ө, ү, ң), английский и цифры, крупные клавиши, не закрывает поле ввода. Открывается касанием поля или кнопкой «Клавиатура».",
            "Windows клавиатурасынын ордуна: орус, кыргыз (ө, ү, ң), англис жана цифралар, чоң баскычтар, жазуу талаасын жаппайт. Талааны тийгенде же «Клавиатура» баскычы менен ачылат.",
            "Instead of the Windows keyboard: Russian, Kyrgyz (ө, ү, ң), English and digits, large keys, never covers the input field. Opens by touching a field or with the “Keyboard” button.",
            "Windows klavyesi yerine: Rusça, Kırgızca (ө, ү, ң), İngilizce ve rakamlar, büyük tuşlar, giriş alanını kapatmaz. Alana dokununca veya «Klavye» düğmesiyle açılır.",
            "Windows klaviaturasi o'rniga: rus, qirg'iz (ө, ү, ң), ingliz va raqamlar, katta tugmalar, kiritish maydonini yopmaydi. Maydonga tegilganda yoki «Klaviatura» tugmasi bilan ochiladi.");
    }

    private void OnLanguageChangedCashboxes()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            ApplyOwnKeyboardTexts();
            if (CashboxCombo.ItemsSource is not IEnumerable<CashboxOption> current)
                return;
            var selectedId = (CashboxCombo.SelectedItem as CashboxOption)?.Id;
            var list = current.Select(o => o.Id is null ? new CashboxOption(null, AutoCashboxText) : o).ToList();
            CashboxCombo.ItemsSource = list;
            CashboxCombo.SelectedItem = list.FirstOrDefault(o => o.Id == selectedId) ?? list[0];
        });
    }

    public event EventHandler? SaveRequested;

    /// <summary>Раздельно от SaveRequested — масштаб применяется мгновенно при перетаскивании
    /// ползунка (не только по кнопке "Сохранить"), см. UiScaleSlider_ValueChanged. Хозяин этого
    /// UserControl (PosSettingsWindow) подписывается на это, чтобы масштабировать и себя тоже,
    /// не только MainWindow за собой.</summary>
    public event EventHandler? UiScaleChanged;

    /// <summary>2026-10-05, владелец: «в настройках сделай скрытие вкладок, чтобы клиент мог скрыть ненужные функции».
    /// Карточка «Разделы меню»: переключатель у каждого раздела (SectionVisibility); выключил — раздел пропал из меню.</summary>
    private void BuildSectionsCard()
    {
        // 2026-11-11 (Д-5): переключатели разделов действуют сразу — в проверку «несохранённых» не входят.
        var card = new Border { Classes = { "SettingsCard", NurMarketKassa.AvaloniaHost.Views.PosSettingsWindow.ImmediateSettingClass }, Padding = new Avalonia.Thickness(14) };
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new ThemedText("NurFontBody")
        {
            Text = Tr.T("Разделы меню", "Менюнун бөлүмдөрү", "Menu sections", "Menü bölümleri", "Menyu bo'limlari"),
            Classes = { "SettingsCardTitle" }, 
        });
        // 2026-12-19 (решение владельца «меню „Основное“ делай»; «Разделы меню» — одно место настройки состава меню): переключатель режима —
        // «Основное» (12 главных пунктов, остальное в группе «Ещё») / «Всё меню». Только в программе владельца; доступен на любом тарифе,
        // в отличие от переключателей отдельных разделов ниже (платная функция).
        if (AppMode.IsOwner)
        {
            var modeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Avalonia.Thickness(0, 0, 0, 6) };
            var modeCheck = new CheckBox { Classes = { "ToggleSwitch" }, IsChecked = OwnerMenuMode.IsBasic, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            modeCheck.IsCheckedChanged += (_, _) => OwnerMenuMode.Set(modeCheck.IsChecked == true);
            var modeLabel = Tr.T("Основное меню: 12 главных пунктов, остальные — в группе «Ещё» (выключено — «Всё меню»)",
                "Негизги меню: 12 башкы пункт, калгандары — «Дагы» тобунда (өчүрүлгөндө — «Бүт меню»)",
                "Basic menu: 12 main items, the rest under “More” (off — “Full menu”)",
                "Temel menü: 12 ana öğe, diğerleri «Daha fazla» grubunda (kapalıysa — «Tüm menü»)",
                "Asosiy menyu: 12 ta asosiy band, qolganlari «Yana» guruhida (o'chirilsa — «Butun menyu»)");
            var modeText = new TextBlock
            {
                Text = modeLabel, FontSize = 13, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Avalonia.Thickness(8, 0, 0, 0),
            };
            Grid.SetColumn(modeText, 1);
            modeText.Bind(TextBlock.ForegroundProperty, modeText.GetResourceObservable("BrushText"));
            Avalonia.Automation.AutomationProperties.SetName(modeCheck, modeLabel);
            modeRow.Children.Add(modeCheck);
            modeRow.Children.Add(modeText);
            stack.Children.Add(modeRow);
        }
        var hint = new TextBlock
        {
            Text = Tr.T("Выключите разделы, которыми не пользуетесь, — они пропадут из меню. Включить обратно можно здесь же. Доступ по тарифу и правам сотрудников не меняется.",
                "Колдонбогон бөлүмдөрдү өчүрүңүз — алар менюдан жоголот. Кайра ушул жерден күйгүзсө болот. Тариф жана кызматкерлердин укуктары боюнча мүмкүнчүлүк өзгөрбөйт.",
                "Turn off the sections you don't use — they disappear from the menu. You can turn them back on here. Access by plan and staff rights doesn't change.",
                "Kullanmadığınız bölümleri kapatın — menüden kaybolurlar. Buradan geri açabilirsiniz. Tarife ve personel yetkilerine göre erişim değişmez.",
                "Foydalanmaydigan bo'limlarni o'chiring — ular menyudan yo'qoladi. Shu yerdan qayta yoqish mumkin. Tarif va xodimlar huquqlari bo'yicha kirish o'zgarmaydi."),
            FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };
        hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("BrushTextSoft"));
        stack.Children.Add(hint);
        // 2026-12-19: карточка видна владельцу всегда (там режим меню), а список разделов и подсказки — по прежнему правилу (CardAvailable, см. UpdateRows).
        // 2026-12-13 (аудит 13.12, Н-2): без покупки «Разделов меню» карточка видна, только если есть скрытое до схемы «Старт»; тогда можно лишь вернуть пункт в меню.
        var lockedHint = new TextBlock
        {
            Text = Tr.T("Разделы меню — платная функция. Скрытые раньше пункты можно вернуть в меню здесь; скрывать новые — после подключения.",
                "Менюнун бөлүмдөрү — акы төлөнүүчү функция. Мурун жашырылган пункттарды ушул жерден менюга кайтарса болот; жаңыларын жашыруу — туташтыргандан кийин.",
                "Menu sections is a paid feature. Items hidden earlier can be put back in the menu here; hiding new ones needs the module.",
                "Menü bölümleri ücretli bir özelliktir. Daha önce gizlenen öğeleri buradan menüye geri alabilirsiniz; yenilerini gizlemek için modül gerekir.",
                "Menyu bo'limlari — pullik funksiya. Avval yashirilgan bandlarni shu yerda menyuga qaytarish mumkin; yangilarini yashirish uchun modul kerak."),
            FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false,
        };
        lockedHint.Bind(TextBlock.ForegroundProperty, lockedHint.GetResourceObservable("BrushTextSoft"));
        stack.Children.Add(lockedHint);
        var switches = new List<(string Key, CheckBox Check)>();
        var wrap = new WrapPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
        void UpdateRows()
        {
            lockedHint.IsVisible = SectionVisibility.CardAvailable && !PaidTools.IsOpen(PaidTool.MenuSections);
            hint.IsVisible = SectionVisibility.CardAvailable;
            wrap.IsVisible = SectionVisibility.CardAvailable;
            foreach (var (rowKey, rowCheck) in switches)
                rowCheck.IsEnabled = SectionVisibility.CanChange(rowKey);
        }
        foreach (var (key, title) in SectionVisibility.Catalog)
        {
            // 2026-10-19: длинная подпись («Продажи и финансы — часть «Продажи»», ky/uz) наезжала на соседний переключатель —
            // строка в своей ширине 250, подпись переносится (было StackPanel: текст выходил за 250).
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Width = 250, Margin = new Avalonia.Thickness(0, 0, 12, 6) };
            var check = new CheckBox { Classes = { "ToggleSwitch" }, IsChecked = !SectionVisibility.IsHidden(key), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            check.IsCheckedChanged += (_, _) =>
            {
                SectionVisibility.Set(key, check.IsChecked != true);
                UpdateRows(); // 2026-12-13 (Н-2): вернули пункт — без покупки его снова скрыть нельзя
            };
            switches.Add((key, check));
            row.Children.Add(check);
            var label = new TextBlock
            {
                Text = title, FontSize = 13, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Avalonia.Thickness(8, 0, 0, 0),
            };
            Grid.SetColumn(label, 1);
            Avalonia.Automation.AutomationProperties.SetName(check, title);
            label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable("BrushText"));
            row.Children.Add(label);
            wrap.Children.Add(row);
        }
        stack.Children.Add(wrap);
        card.Child = stack;
        CardList.Children.Add(card);
        // 2026-12-11 (решение владельца): на «Старте», «Мини» и «Своё» «Разделы меню» — платно (PaidTool.MenuSections); до покупки карточки нет, после подключения появляется сама.
        // Сохранённые скрытые разделы, скрытые во время пробы, при этом не действуют (SectionVisibility.IsHidden), чтобы пункт не остался скрытым без возможности вернуть.
        // 2026-12-13 (Н-2): скрытые ДО схемы продолжают действовать — для них карточка видна и без покупки, но только «показать» (SectionVisibility.CardAvailable).
        card.IsVisible = AppMode.IsOwner || SectionVisibility.CardAvailable;
        UpdateRows();
        Action refresh = () => Avalonia.Threading.Dispatcher.UIThread.Post(() => { card.IsVisible = AppMode.IsOwner || SectionVisibility.CardAvailable; UpdateRows(); });
        AttachedToVisualTree += (_, _) => { FuncModules.Changed += refresh; card.IsVisible = AppMode.IsOwner || SectionVisibility.CardAvailable; UpdateRows(); };
        DetachedFromVisualTree += (_, _) => FuncModules.Changed -= refresh;
    }

    /// <summary>2026-10-18: «Вид меню» программы владельца (новое / бургер ☰ / старое) — те же карточки, что в окне кнопки «Вид»
    /// внизу меню (OwnerMenuStylePicker); нажатие меняет меню сразу.</summary>
    /// 2026-10-19: та же карточка — в кассе для меню ☰ (catalog = KassaMenuStyles.Catalog, «Старое» / «Новое»).
    private void BuildOwnerMenuStyleCard(MenuStyleCatalog? catalog = null)
    {
        var kassa = catalog is not null;
        var card = new Border { Classes = { "SettingsCard", NurMarketKassa.AvaloniaHost.Views.PosSettingsWindow.ImmediateSettingClass }, Padding = new Avalonia.Thickness(14) }; // 2026-11-11 (Д-5): меняется сразу
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(new ThemedText("NurFontBody")
        {
            Text = Tr.T("Вид меню", "Менюнун көрүнүшү", "Menu layout", "Menü görünümü", "Menyu ko'rinishi"),
            Classes = { "SettingsCardTitle" }, 
        });
        var hint = new TextBlock
        {
            Text = kassa
                ? Tr.T("Как выглядит меню ☰ кассы. Меняется сразу; пункты и права — те же.",
                    "Кассанын ☰ менюсу кандай көрүнөт. Дароо өзгөрөт; пункттар жана укуктар ошол эле.",
                    "How the till's ☰ menu looks. Changes right away; items and rights stay the same.",
                    "Kasanın ☰ menüsünün görünümü. Hemen değişir; öğeler ve yetkiler aynı kalır.",
                    "Kassaning ☰ menyusi qanday ko'rinadi. Darhol o'zgaradi; bandlar va huquqlar o'sha-o'sha.")
                : Tr.T("Как показывать разделы слева. Меняется сразу, открытый раздел остаётся.",
                "Бөлүмдөрдү сол жакта кантип көрсөтүү. Дароо өзгөрөт, ачык бөлүм калат.",
                "How the sections are shown on the left. Changes right away; the open section stays.",
                "Bölümlerin solda nasıl gösterileceği. Hemen değişir, açık bölüm kalır.",
                "Bo'limlarni chapda qanday ko'rsatish. Darhol o'zgaradi, ochiq bo'lim qoladi."),
            FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };
        hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("BrushTextSoft"));
        stack.Children.Add(hint);
        stack.Children.Add(new OwnerMenuStylePicker { Margin = new Avalonia.Thickness(0, 8, 0, 0), Catalog = catalog ?? OwnerMenuStyles.Catalog });
        card.Child = stack;
        CardList.Children.Add(card);
    }

    public ScreenSettingsView()
    {
        InitializeComponent();
        // 2026-12-03: своя экранная клавиатура — подписи на 5 языках из кода
        ApplyOwnKeyboardTexts();
        OwnKeyboardRow.IsVisible = !OperatingSystem.IsAndroid();
        // 2026-11-11 (Д-5, живой показ 1.17.85): переключатели и ползунки, которые применяются и сохраняются сразу (без «Сохранить»), — не повод
        // спрашивать при закрытии «Есть несохранённые изменения» (PosSettingsWindow.SnapshotEditable их пропускает).
        foreach (var immediate in new Control[] { QuickProductsCheck, UpsellCheck, NoBarcodeFirstCheck, GroupByCategoryCheck, PayDockBottomCheck, UiScaleSlider, TileSizeSlider, CompactAutoRadio, CompactOnRadio, CompactOffRadio, TouchModeAutoRadio, TouchModeOnRadio, TouchModeOffRadio })
            immediate.Classes.Add(NurMarketKassa.AvaloniaHost.Views.PosSettingsWindow.ImmediateSettingClass);
        // 2026-11-05 (В4-10): пункт «Авто» списка касс следует за языком программы.
        AttachedToVisualTree += (_, _) =>
        {
            Tr.LanguageChanged -= OnLanguageChangedCashboxes;
            Tr.LanguageChanged += OnLanguageChangedCashboxes;
        };
        DetachedFromVisualTree += (_, _) => Tr.LanguageChanged -= OnLanguageChangedCashboxes;
        // 2026-10-05, снимок владельца с телефона: на Android видны пункты только для Windows — «Полноэкранный
        // режим», «Настоящий полноэкранный режим (панель задач Windows)», «Запускать вместе с Windows».
        // На Android касса и так во весь экран, а автозапуска у неё нет — строки скрыты.
        if (OperatingSystem.IsAndroid())
        {
            foreach (var check in new Control[] { FullscreenCheck, TrueFullscreenCheck, AutostartCheck })
            {
                if (check.Parent is Control row)
                    row.IsVisible = false;
            }
        }
        // 2026-10-18, владелец: «вид меню на выбор» — в программе владельца карточки трёх видов меню перед «Разделами меню».
        if (AppMode.IsOwner)
            BuildOwnerMenuStyleCard();
        else
            BuildOwnerMenuStyleCard(KassaMenuStyles.Catalog); // 2026-10-19: вид меню ☰ кассы (старое / новое)
        BuildSectionsCard();
        BuildGraphicsRows(); // 2026-11-11: «Размытие фона под окнами» и «Режим отрисовки» в группе «Производительность»
        // 2026-12-04 (отзывы клиентов): «Простая касса» — только в кассе Windows/Linux; в конце страницы, чтобы привычные пункты не сдвинулись.
        if (!AppMode.IsOwner && !OperatingSystem.IsAndroid())
            CardList.Children.Add(new SimpleKassaSettingsCard());
        // 2026-10-22 (аудит 1.17.59, П-Г): карточка «Оплата долга» и «Предоплата при продаже в долг» переехали во вкладку «Операции» (OperationsSettingsView).
        CashboxCombo.ItemsSource =new[] { new CashboxOption(null, AutoCashboxText) };
        CashboxCombo.SelectedIndex = 0;

        _suppressUiScaleChange = true;
        UiScaleSlider.Value = UserPreferences.Instance.UiScalePercent;
        UpdateUiScaleValueText(UserPreferences.Instance.UiScalePercent);
        TileSizeSlider.Value = UserPreferences.Instance.CatalogTileScalePercent;
        TileSizeValueText.Text = $"{UserPreferences.Instance.CatalogTileScalePercent:F0}%";
        // 2026-10-04: компактный вид для маленьких экранов — текущий выбор (по умолчанию «Авто»).
        var compactMode = UserPreferences.Instance.CompactLayoutMode;
        CompactOnRadio.IsChecked = compactMode == "on";
        CompactOffRadio.IsChecked = compactMode == "off";
        CompactAutoRadio.IsChecked = compactMode is not ("on" or "off");
        // 2026-11-29: «Сенсорный режим» — подписи (5 языков) и текущий выбор; на Android (всегда палец) строки нет.
        TouchModeTitle.Text = TouchModeTitleText;
        TouchModeDesc.Text = TouchModeHintText;
        TouchModeAutoRadio.Content = Tr.T("Авто", "Авто", "Auto", "Otomatik", "Avto");
        TouchModeOnRadio.Content = Tr.T("Включён", "Күйүк", "On", "Açık", "Yoqilgan");
        TouchModeOffRadio.Content = Tr.T("Выключен", "Өчүк", "Off", "Kapalı", "O'chirilgan");
        var touchMode = UserPreferences.ResolveTouchMode(UserPreferences.Instance.TouchMode);
        TouchModeOnRadio.IsChecked = touchMode == "on";
        TouchModeOffRadio.IsChecked = touchMode == "off";
        TouchModeAutoRadio.IsChecked = touchMode == "auto";
        if (OperatingSystem.IsAndroid())
            TouchModeRow.IsVisible = false;
        _suppressUiScaleChange = false;
        QuickProductsCheck.IsChecked = UserPreferences.Instance.ShowQuickProducts;
        NoBarcodeFirstCheck.IsChecked = UserPreferences.Instance.CatalogNoBarcodeFirst; // 2026-11-21
        // 2026-11-27: «Разделять каталог по категориям» (по умолчанию включено; действует, если у товаров есть хотя бы две категории).
        GroupByCategoryText.Text = GroupByCategoryTitle;
        GroupByCategoryDesc.Text = GroupByCategoryHint;
        GroupByCategoryCheck.IsChecked = UserPreferences.Instance.CatalogGroupByCategory;
        // 2026-10-27, аудит владельца Б-1: «Быстрые товары в пустом чеке» — личная привычка кассира, она хранится у каждого пользователя в
        // его программе и в программу владельца не доходит. В программе владельца чека нет — переключатель только вводил в заблуждение, скрыт.
        if (AppMode.IsOwner && QuickProductsCheck.Parent is Control quickRow)
            quickRow.IsVisible = false;
        UpsellCheck.IsChecked = UserPreferences.Instance.UpsellEnabled;
        // 2026-10-27: «Окно оплаты прижимать к низу» — свой файл payment_dialog_position.json; на Android и в программе владельца окна оплаты-панели нет.
        PayDockText.Text = Tr.T("Окно оплаты прижимать к низу", "Төлөм терезесин ылдыйга жакындатуу", "Snap the payment window to the bottom",
            "Ödeme penceresini alta yapıştır", "To'lov oynasini pastga yopishtirish");
        PayDockDesc.Text = Tr.T("Выключено — окно оплаты стоит по центру кассы, слева от чека.",
            "Өчүк — төлөм терезеси кассанын ортосунда, чектин сол жагында турат.",
            "Off — the payment window is centered over the register, left of the receipt.",
            "Kapalı — ödeme penceresi kasanın ortasında, fişin solunda durur.",
            "O'chiq — to'lov oynasi kassaning o'rtasida, chekning chap tomonida turadi.");
        if (OperatingSystem.IsAndroid() || AppMode.IsOwner)
            PayDockRow.IsVisible = false;
        else
        {
            _suppressPayDock = true;
            PayDockBottomCheck.IsChecked = PaymentDockPlacement.ReadBottomMode();
            _suppressPayDock = false;
            // 2026-10-30: «модалка не двигается!!!» — окно оплаты двигается за шапку и помнит место; кнопка возвращает обычное.
            PayDockResetButton.Content = Tr.T("Вернуть как было", "Мурункудай кайтаруу", "Restore the default", "Eskisine döndür", "Avvalgidek qaytarish"); // 2026-12-04 (настройки, этап 1, А6): одно слово для всех сбросов
            PayDockResetButton.IsEnabled = PaymentDockPlacement.ReadOffset() != (0, 0);
        }

        // Выбор вида кассы (карточки с миниатюрами) — общий элемент KassaLayoutPicker
        // (2026-09-28, он же в Маркетплейсе → «Виды кассы»); язык и тему он отслеживает сам.
        AttachedToVisualTree += (_, _) =>
        {
            // Окно настроек подгоняется под экран уже после конструктора — подпись с реальным
            // масштабом обновляем, когда страница оказалась на экране.
            UpdateUiScaleValueText(UiScaleSlider.Value);
        };
    }

    // ---- 2026-11-11 (решение владельца): размытие фона под окнами и режим отрисовки Windows ----

    private CheckBox? _blurCheck;
    private TextBlock? _blurDesc;
    private TextBlock? _renderNote;
    private TextBlock? _lowPerfNote; // 2026-11-21: «применится после перезапуска» — только для программной отрисовки
    private Button? _renderResetButton;
    private RadioButton? _renderAutoRadio;
    private bool _suppressGfx;

    /// <summary>Переключатель «Размытие фона под окнами» (для тестов и окна настроек).</summary>
    public CheckBox? BlurCheck => _blurCheck;

    /// <summary>Пункт «Режим отрисовки» показан (только Windows).</summary>
    public Control? RenderModeBlock { get; private set; }

    private static TextBlock GfxText(string name, string text, double size, string brush, bool wrap = true)
    {
        var tb = new TextBlock
        {
            Name = name, Text = text, FontSize = size, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            TextWrapping = wrap ? Avalonia.Media.TextWrapping.Wrap : Avalonia.Media.TextWrapping.NoWrap,
        };
        tb.Bind(TextBlock.ForegroundProperty, tb.GetResourceObservable(brush));
        return tb;
    }

    /// <summary>Строки в группе «Производительность» сразу после «Режима слабого устройства»: размытие (сразу, без «Сохранить») и режим
    /// отрисовки Windows (сохраняется сразу, действует после перезапуска).</summary>
    private void BuildGraphicsRows()
    {
        if (LowPerformanceModeCheck.Parent is not Control lowRow || lowRow.Parent is not Panel perfStack)
            return;
        var index = perfStack.Children.IndexOf(lowRow) + 1;
        var prefs = UserPreferences.Instance;

        // 2026-11-21 (просьба владельца «при включении режима слабого ПК не обязательно перезаходить»): переключатель действует сразу, без «Сохранить»:
        // анимации, затемнение, тема, обои, опросы — на лету (LowPerformanceLive); только программная отрисовка — после перезапуска (строка ниже).
        lowRow.Classes.Add(NurMarketKassa.AvaloniaHost.Views.PosSettingsWindow.ImmediateSettingClass);
        _lowPerfNote = GfxText("GfxLowPerfNote", "", 12, "BrushTextSoft");
        _lowPerfNote.MaxWidth = 480;
        _lowPerfNote.IsVisible = false;
        perfStack.Children.Insert(index++, _lowPerfNote);
        LowPerformanceModeCheck.IsCheckedChanged += (_, _) =>
        {
            if (!_suppressGfx)
                UserPreferences.SetLowPerformanceMode(LowPerformanceModeCheck.IsChecked == true);
            UpdateGraphicsRows();
        };

        // Размытие фона под окнами.
        var blurRow = new Grid { Name = "GfxBlurRow", ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        // 2026-11-11 (Д-5): применяется сразу — окно настроек не спрашивает про «несохранённые изменения» после этого переключателя.
        blurRow.Classes.Add(NurMarketKassa.AvaloniaHost.Views.PosSettingsWindow.ImmediateSettingClass);
        var blurText = new StackPanel();
        var blurTitle = GfxText("GfxBlurTitle", Tr.T("Размытие фона под окнами (для мощных ПК)", "Терезелердин астындагы фонду бүдөмүктөтүү (күчтүү ПК үчүн)",
            "Blur the background under windows (for powerful PCs)", "Pencerelerin altındaki arka planı bulanıklaştır (güçlü PC'ler için)",
            "Oynalar ostidagi fonni xiralashtirish (kuchli kompyuterlar uchun)"), 13, "BrushText");
        _blurDesc = GfxText("GfxBlurDesc", "", 12, "BrushTextSoft");
        _blurDesc.MaxWidth = 360;
        blurText.Children.Add(blurTitle);
        blurText.Children.Add(_blurDesc);
        blurRow.Children.Add(blurText);
        _blurCheck = new CheckBox { Name = "GfxBlurCheck", Classes = { "ToggleSwitch" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        Avalonia.Automation.AutomationProperties.SetName(_blurCheck, blurTitle.Text ?? "");
        Grid.SetColumn(_blurCheck, 1);
        blurRow.Children.Add(_blurCheck);
        _blurCheck.IsCheckedChanged += (_, _) =>
        {
            if (!_suppressGfx && _blurCheck.IsEnabled)
                UserPreferences.SetModalBackgroundBlur(_blurCheck.IsChecked == true);
        };
        perfStack.Children.Insert(index++, blurRow);

        // Режим отрисовки — только Windows.
        if (RenderModeSettings.IsAvailableHere)
        {
            var block = new StackPanel { Name = "GfxRenderBlock", Spacing = 4 };
            block.Classes.Add(NurMarketKassa.AvaloniaHost.Views.PosSettingsWindow.ImmediateSettingClass); // 2026-11-11 (Д-5): сохраняется сразу
            block.Children.Add(GfxText("GfxRenderTitle", Tr.T("Режим отрисовки", "Сүрөт тартуу режими", "Rendering mode", "Çizim modu", "Chizish rejimi"), 13, "BrushText"));
            var desc = GfxText("GfxRenderDesc", Tr.T(
                "Меняйте, только если после сворачивания окно показывается наполовину или кнопки кривые. «Совместимый» — без DirectComposition, «Программный» — без видеокарты (медленнее).",
                "Терезени кичирейтип кайра ачканда ал жарымы гана көрүнсө же баскычтар кыйшык болсо гана өзгөртүңүз. «Шайкеш» — DirectComposition'сыз, «Программалык» — видеокартасыз (жайыраак).",
                "Change it only if, after minimizing, the window shows only half or the buttons look broken. “Compatible” works without DirectComposition, “Software” without the graphics card (slower).",
                "Yalnızca simge durumuna küçülttükten sonra pencere yarım görünüyorsa veya düğmeler bozuksa değiştirin. “Uyumlu” DirectComposition olmadan, “Yazılımsal” ekran kartı olmadan çalışır (daha yavaş).",
                "Faqat oyna yig'ib qo'yilgandan keyin yarmi ko'rinsa yoki tugmalar qiyshiq bo'lsa o'zgartiring. «Mos» — DirectComposition'siz, «Dasturiy» — videokartasiz (sekinroq)."), 12, "BrushTextSoft");
            desc.MaxWidth = 480;
            block.Children.Add(desc);

            var current = RenderModeSettings.Normalize(prefs.WindowsRenderMode);
            var wrap = new WrapPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Margin = new Avalonia.Thickness(0, 4, 0, 0) };
            RadioButton Radio(string name, string mode, string text)
            {
                var r = new RadioButton
                {
                    Name = name, GroupName = "GfxRenderMode", Classes = { "ClickPill" }, Content = text, Tag = mode,
                    Margin = new Avalonia.Thickness(0, 0, 8, 8), IsChecked = current == mode,
                };
                r.IsCheckedChanged += (_, _) =>
                {
                    if (_suppressGfx || r.IsChecked != true)
                        return;
                    SetRenderMode(mode);
                };
                wrap.Children.Add(r);
                return r;
            }
            _renderAutoRadio = Radio("GfxRenderAuto", RenderModeSettings.Auto,
                Tr.T("Авто (как сейчас)", "Авто (азыркыдай)", "Auto (as now)", "Otomatik (şimdiki gibi)", "Avto (hozirgidek)"));
            Radio("GfxRenderCompat", RenderModeSettings.Compatible, RenderModeSettings.Title(RenderModeSettings.Compatible));
            Radio("GfxRenderSoftware", RenderModeSettings.Software,
                Tr.T("Программный (без видеокарты)", "Программалык (видеокартасыз)", "Software (no graphics card)", "Yazılımsal (ekran kartı olmadan)", "Dasturiy (videokartasiz)"));
            block.Children.Add(wrap);

            _renderNote = GfxText("GfxRenderNote", "", 12, "BrushTextSoft");
            _renderNote.MaxWidth = 480;
            block.Children.Add(_renderNote);
            _renderResetButton = new Button
            {
                Name = "GfxRenderReset", Classes = { "SecondaryButton" }, Padding = new Avalonia.Thickness(10, 4), FontSize = 12,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                Content = Tr.T("Вернуть как было", "Мурункудай кайтаруу", "Restore the default", "Eskisine döndür", "Avvalgidek qaytarish"),
            };
            _renderResetButton.Click += (_, _) =>
            {
                if (_renderAutoRadio is not null)
                    _renderAutoRadio.IsChecked = true; // → SetRenderMode(Auto)
            };
            block.Children.Add(_renderResetButton);
            RenderModeBlock = block;
            perfStack.Children.Insert(index, block);
        }

        UpdateGraphicsRows();
    }

    private void SetRenderMode(string mode)
    {
        var prefs = UserPreferences.Instance;
        mode = RenderModeSettings.Normalize(mode);
        if (RenderModeSettings.Normalize(prefs.WindowsRenderMode) != mode)
        {
            prefs.WindowsRenderMode = mode;
            prefs.SaveToDisk();
            PosLogger.Log($"Режим отрисовки выбран: {mode} (применится после перезапуска).", "SETTINGS");
        }
        UpdateGraphicsRows();
    }

    /// <summary>«Режим слабого устройства» выключает размытие (переключатель неактивен с пояснением); подпись режима отрисовки — что будет после перезапуска.</summary>
    private void UpdateGraphicsRows()
    {
        var prefs = UserPreferences.Instance;
        var low = LowPerformanceModeCheck.IsChecked == true;
        if (_lowPerfNote is not null)
        {
            // 2026-11-21: честная строка только для той части, что на лету не меняется — способ отрисовки (GPU ↔ программная) выбирается при запуске.
            var restart = RenderModeSettings.LowPerformanceRestartNeeded(low);
            _lowPerfNote.IsVisible = restart;
            _lowPerfNote.Text = ""; // 2026-12-02: «Лёгкий интерфейс» применяется сразу целиком (отрисовку не трогает) — строки «после перезапуска» нет
        }
        if (_blurCheck is not null && _blurDesc is not null)
        {
            _suppressGfx = true;
            _blurCheck.IsEnabled = !low;
            _blurCheck.IsChecked = !low && prefs.ModalBackgroundBlur;
            _suppressGfx = false;
            _blurDesc.Text = low
                ? Tr.T("В «Лёгком интерфейсе» размытие выключено.", "«Жеңил интерфейсте» бүдөмүктөтүү өчүк.",
                    "Blur is off in “Light interface”.", "“Hafif arayüz”de bulanıklaştırma kapalı.", "«Yengil interfeys»da xiralashtirish o'chiq.")
                : Tr.T("Красиво, но на слабой видеокарте окна открываются медленнее. Включается сразу.",
                    "Кооз, бирок алсыз видеокартада терезелер жайыраак ачылат. Дароо күйөт.",
                    "Looks nice, but windows open slower on a weak graphics card. Takes effect right away.",
                    "Güzel görünür ama zayıf ekran kartında pencereler daha yavaş açılır. Hemen etkili olur.",
                    "Chiroyli, lekin zaif videokartada oynalar sekinroq ochiladi. Darhol yoqiladi.");
        }
        if (_renderNote is not null)
        {
            var chosen = RenderModeSettings.Normalize(prefs.WindowsRenderMode);
            var text = Tr.T("Применится после перезапуска программы.", "Программа кайра ачылгандан кийин күчүнө кирет.", "Takes effect after the program restarts.",
                "Program yeniden başlatıldıktan sonra geçerli olur.", "Dastur qayta ishga tushgandan keyin kuchga kiradi.");
            // 2026-12-02: «Лёгкий интерфейс» отрисовку не меняет — строки про «программную отрисовку при включённом режиме» больше нет.
            _renderNote.Text = text;
            if (_renderResetButton is not null)
                _renderResetButton.IsEnabled = chosen != RenderModeSettings.Auto;
        }
    }

    private void QuickProductsCheck_Changed(object? sender, RoutedEventArgs e) =>
        UserPreferences.SetShowQuickProducts(QuickProductsCheck.IsChecked == true);

    /// <summary>2026-11-21: «Сначала товары без штрихкода» — сразу, без «Сохранить»; каталог пересортировывается.</summary>
    private void NoBarcodeFirstCheck_Changed(object? sender, RoutedEventArgs e) =>
        UserPreferences.SetCatalogNoBarcodeFirst(NoBarcodeFirstCheck.IsChecked == true);

    /// <summary>2026-11-27: «Разделять каталог по категориям» — сразу, без «Сохранить»; каталог перестраивается группами (линия и заголовок категории).</summary>
    private void GroupByCategoryCheck_Changed(object? sender, RoutedEventArgs e) =>
        UserPreferences.SetCatalogGroupByCategory(GroupByCategoryCheck.IsChecked == true);

    internal static string GroupByCategoryTitle => Tr.T("Разделять каталог по категориям", "Каталогду категориялар боюнча бөлүү", "Split the catalog by category",
        "Kataloğu kategorilere ayır", "Katalogni toifalar bo'yicha ajratish");

    internal static string GroupByCategoryHint => Tr.T(
        "Товары идут группами: над каждой категорией — линия и название с числом товаров. При поиске порядок по совпадению, без групп.",
        "Товарлар топ-топ болуп турат: ар бир категориянын үстүндө сызык жана товарлардын саны менен аталышы. Издөөдө топтор жок, дал келүү боюнча.",
        "Products are shown in groups: a line and the category name with the number of products above each group. Search results keep the match order, without groups.",
        "Ürünler gruplar hâlinde gösterilir: her kategorinin üstünde bir çizgi ve ürün sayısıyla adı. Aramada gruplar olmadan eşleşme sırası kullanılır.",
        "Mahsulotlar guruhlab ko'rsatiladi: har bir toifa ustida chiziq va mahsulotlar soni bilan nomi. Qidiruvda guruhlarsiz, moslik bo'yicha.");

    /// <summary>2026-10-01: подсказки допродажи — сразу, без «Сохранить».</summary>
    private void UpsellCheck_Changed(object? sender, RoutedEventArgs e) =>
        UserPreferences.SetUpsellEnabled(UpsellCheck.IsChecked == true);

    private bool _suppressPayDock;

    /// <summary>2026-10-27: положение окна оплаты — сразу, без «Сохранить»; действует с ближайшего открытия окна оплаты.</summary>
    private void PayDockBottomCheck_Changed(object? sender, RoutedEventArgs e)
    {
        if (_suppressPayDock)
            return;
        PaymentDockPlacement.WriteBottomMode(PayDockBottomCheck.IsChecked == true);
        PayDockResetButton.IsEnabled = false; // 2026-10-30: смена режима стирает и смещение от перетаскивания
    }

    private void PayDockResetButton_Click(object? sender, RoutedEventArgs e)
    {
        PaymentDockPlacement.ResetOffset();
        PayDockResetButton.IsEnabled = false;
    }

    private void Save_Click(object? sender, RoutedEventArgs e) =>
        SaveRequested?.Invoke(this, EventArgs.Empty);

    public double UiScalePercent => UiScaleSlider.Value;

    /// <summary>Ползунок — это выбор кассира, а на экране может стоять меньше: масштаб никогда
    /// не выходит за то, что помещается на экран (см. UiScaleHelper.ComputeScale). Раньше здесь
    /// показывалось только значение ползунка — «100%» при реальных 78% на 1024×768, и было не
    /// понять, почему касса вдруг выросла или почему ползунок «не работает».</summary>
    private void UpdateUiScaleValueText(double percent)
    {
        var text = $"{percent:F0}%";
        var actual = TryGetAppliedUiScalePercent();
        if (actual is { } applied && Math.Abs(applied - percent) >= 0.5)
        {
            text = Tr.T(
                $"{percent:F0}% (на этом экране {applied:F0}%)",
                $"{percent:F0}% (бул экранда {applied:F0}%)",
                $"{percent:F0}% ({applied:F0}% on this screen)",
                $"{percent:F0}% (bu ekranda {applied:F0}%)",
                $"{percent:F0}% (bu ekranda {applied:F0}%)");
        }

        UiScaleValueText.Text = text;
    }

    /// <summary>Реально применённый масштаб: у кассы, если она открыта, иначе (программа
    /// владельца) — у самого окна настроек.</summary>
    private double? TryGetAppliedUiScalePercent()
    {
        try
        {
            // 2026-11-01: настройки встроены в программу владельца — масштаб стоит на её окне (Owner), а не на самих настройках.
            return UiScaleHelper.GetAppliedPercent(App.GetRequiredService<MainWindowHostBridge>().Window)
                   ?? UiScaleHelper.GetAppliedPercent((TopLevel.GetTopLevel(this) as Window)?.Owner as Control)
                   ?? UiScaleHelper.GetAppliedPercent(TopLevel.GetTopLevel(this) as Control);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private CancellationTokenSource? _uiScaleSaveDebounceCts;

    private void UiScaleSlider_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressUiScaleChange)
        {
            UpdateUiScaleValueText(e.NewValue);
            return;
        }

        // Живое применение сразу при перетаскивании ползунка (та же схема, что уже
        // используется для GlassOpacitySlider/LiquidGlassToggle в MarketplaceView) —
        // не нужно ждать "Сохранить", чтобы увидеть эффект. Само масштабирование —
        // дешёвая операция (просто ScaleTransform), но запись на диск на каждый
        // промежуточный тик перетаскивания ползунка (десятки раз в секунду) грузила
        // диск/UI-поток на слабых устройствах — SaveToDisk откладываем до остановки.
        UserPreferences.Instance.UiScalePercent = e.NewValue;
        App.GetRequiredService<MainWindowHostBridge>().Window?.RefreshUiScale();
        UiScaleHelper.NotifyPreferenceChanged(); // 2026-11-01: и программа владельца (у неё нет MainWindow)
        UiScaleChanged?.Invoke(this, EventArgs.Empty);
        // После применения — чтобы подпись показала, что реально получилось на этом экране.
        UpdateUiScaleValueText(e.NewValue);
        ScheduleUiScaleSaveDebounce();
    }

    /// <summary>2026-10-04: компактный вид «Классики» (Авто / Всегда / Выключен) — сразу, без
    /// «Сохранить», как масштаб: касса перестраивается и пересчитывает масштаб (MainWindow.RefreshUiScale).
    /// Пишется только выбор владельца; у кого его нет, остаётся «Авто».</summary>
    private void CompactLayoutRadio_Changed(object? sender, RoutedEventArgs e)
    {
        if (_suppressUiScaleChange || sender is not RadioButton { IsChecked: true } radio)
            return;

        var mode = ReferenceEquals(radio, CompactOnRadio) ? "on"
            : ReferenceEquals(radio, CompactOffRadio) ? "off"
            : "auto";
        if (UserPreferences.Instance.CompactLayoutMode == mode)
            return;

        UserPreferences.Instance.CompactLayoutMode = mode;
        App.GetRequiredService<MainWindowHostBridge>().Window?.RefreshUiScale();
        UiScaleHelper.NotifyPreferenceChanged(); // 2026-11-01: и программа владельца
        UiScaleChanged?.Invoke(this, EventArgs.Empty);
        UpdateUiScaleValueText(UiScaleSlider.Value);
        ScheduleUiScaleSaveDebounce();
    }

    /// <summary>2026-11-29: «Сенсорный режим» (Авто / Включён / Выключен) — сразу, без «Сохранить»: окна кассы подхватывают выбор без перезапуска (TouchFit.Reapply по событию).
    /// Пишется только явный выбор; «Авто» — как было до настройки.</summary>
    private void TouchModeRadio_Changed(object? sender, RoutedEventArgs e)
    {
        if (_suppressUiScaleChange || sender is not RadioButton { IsChecked: true } radio)
            return;
        var mode = ReferenceEquals(radio, TouchModeOnRadio) ? "on"
            : ReferenceEquals(radio, TouchModeOffRadio) ? "off"
            : "auto";
        UserPreferences.SetTouchMode(mode); // сохраняет и сообщает окнам (TouchFit.Reapply, ScreenProfile.RefreshAll)
    }

    internal static string TouchModeTitleText => Tr.T("Сенсорный режим", "Сенсордук режим", "Touch mode", "Dokunmatik mod", "Sensorli rejim");

    internal static string TouchModeHintText => Tr.T(
        "Крупные кнопки, прокрутка и экранная клавиатура под палец. «Авто» — касса сама понимает, что экран сенсорный. Если Windows видит сенсорный экран или моноблок как мышь — выберите «Включён»; «Выключен» убирает крупные кнопки. Действует сразу.",
        "Манжага ыңгайлуу чоң баскычтар, жылдыруу жана экрандагы баскычтоп. «Авто» — касса экрандын сенсордук экенин өзү түшүнөт. Windows сенсордук экранды же моноблокту чычкан катары көрсө — «Күйүк» тандаңыз; «Өчүк» чоң баскычтарды алып салат. Дароо иштейт.",
        "Large buttons, scrolling and the on-screen keyboard for fingers. “Auto” — the till works out by itself that the screen is touch. If Windows sees a touch screen or all-in-one as a mouse, choose “On”; “Off” removes the large buttons. Takes effect right away.",
        "Parmak için büyük düğmeler, kaydırma ve ekran klavyesi. «Otomatik» — kasa ekranın dokunmatik olduğunu kendisi anlar. Windows dokunmatik ekranı veya hepsi bir arada bilgisayarı fare olarak görüyorsa «Açık» seçin; «Kapalı» büyük düğmeleri kaldırır. Hemen etkili olur.",
        "Barmoq uchun katta tugmalar, aylantirish va ekran klaviaturasi. «Avto» — kassa ekran sensorli ekanini o'zi tushunadi. Windows sensorli ekran yoki monoblokni sichqoncha deb ko'rsa — «Yoqilgan»ni tanlang; «O'chirilgan» katta tugmalarni olib tashlaydi. Darhol ishlaydi.");

    /// <summary>Размер карточек применяется сразу, пока тянут ползунок, — как и масштаб.</summary>
    private void TileSizeSlider_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        TileSizeValueText.Text = $"{e.NewValue:F0}%";
        if (_suppressUiScaleChange)
            return;

        UserPreferences.Instance.CatalogTileScalePercent = e.NewValue;
        AccentThemeService.ApplyCatalogTileSize();
        ScheduleUiScaleSaveDebounce();
    }

    private void ScheduleUiScaleSaveDebounce()
    {
        var cts = new CancellationTokenSource();
        _uiScaleSaveDebounceCts?.Cancel();
        _uiScaleSaveDebounceCts = cts;
        _ = RunDebouncedUiScaleSaveAsync(cts);
    }

    private async Task RunDebouncedUiScaleSaveAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(250, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!cts.IsCancellationRequested)
            UserPreferences.Instance.SaveToDisk();
    }

    /// <summary>Выбранная касса: null означает "Авто".</summary>
    public CashboxOption SelectedCashbox =>
        CashboxCombo.SelectedItem as CashboxOption ?? new CashboxOption(null, AutoCashboxText);

    /// <summary>Ставит текущее сохранённое значение как выбранное (после первой загрузки списка
    /// список содержит только "Авто" — выбор синхронизируется повторно после RefreshCashboxes_Click).</summary>
    public void PreselectCashbox(string? id, string? name)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            CashboxCombo.SelectedIndex = 0;
            return;
        }

        if (CashboxCombo.ItemsSource is IEnumerable<CashboxOption> options)
        {
            var match = options.FirstOrDefault(o => o.Id == id);
            if (match is not null)
            {
                CashboxCombo.SelectedItem = match;
                return;
            }
        }

        // Список ещё не загружен с сервера — показываем сохранённое имя как временный пункт,
        // чтобы не выглядело как "сброшено на Авто" пока кассир не нажмёт "Обновить".
        var placeholder = new CashboxOption(id, name ?? id);
        CashboxCombo.ItemsSource = new[] { new CashboxOption(null, AutoCashboxText), placeholder };
        CashboxCombo.SelectedItem = placeholder;
    }

    private async void RefreshCashboxes_Click(object? sender, RoutedEventArgs e)
    {
        RefreshCashboxesButton.IsEnabled = false;
        try
        {
            var previousId = SelectedCashbox.Id;
            var raw = await App.ShiftApi.ConstructionCashboxesListAsync().ConfigureAwait(true);
            var boxes = CartDisplayHelper.ListCashboxes(raw);

            var options = new List<CashboxOption> { new(null, AutoCashboxText) };
            options.AddRange(boxes.Select(b =>
                new CashboxOption(b.Id, b.IsActive ? b.DisplayName : $"{b.DisplayName} " + Tr.T("(неактивна)", "(активдүү эмес)", "(inactive)", "(etkin değil)", "(faol emas)"))));

            CashboxCombo.ItemsSource = options;
            CashboxCombo.SelectedItem = options.FirstOrDefault(o => o.Id == previousId) ?? options[0];
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Cashbox list refresh failed: {ex.Message}", "SETTINGS");
        }
        finally
        {
            RefreshCashboxesButton.IsEnabled = true;
        }
    }
}
