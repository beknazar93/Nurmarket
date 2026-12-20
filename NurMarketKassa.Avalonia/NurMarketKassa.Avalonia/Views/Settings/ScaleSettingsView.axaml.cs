using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Settings;

/// <summary>Настройки → Весы.
///
/// 2026-09-28, редизайн по просьбе владельца («сделай нормальными настройки отправки на весы»):
/// раньше здесь одной лентой шли COM-весы, «Сетевые весы» (поля ШТРИХ-ПРИНТ и четыре кнопки
/// подряд), доп. весы, табло и «PLU на весах Штрих-М» с выбором модели и дублем кнопок — владелец
/// ввёл адрес TM-30F в поля ШТРИХ-ПРИНТ. Теперь четыре раздела: «Весы на кассе» (COM, доп. весы),
/// «Весы с этикетками» (список весов, у каждых свои марка, адрес и категории; настройка одних весов —
/// окно LabelScaleEditWindow; ниже — «вес или сумма в штрихкоде» по префиксам), «Штрих-код: вес /
/// сумма» (ScaleBarcodeSetupPanel: правила, мастер «Настроить по этикетке») и «Табло цены». Поля
/// COM-весов и табло по-прежнему читает и сохраняет PosSettingsWindow по своим x:Name.</summary>
public partial class ScaleSettingsView : UserControl
{
    public event EventHandler? SaveRequested;

    /// <summary>Раздел, открытый в прошлый раз (до закрытия кассы): владелец настраивает весы
    /// в несколько заходов и возвращается туда же. -1 — ещё не открывали.</summary>
    private static int _lastSection = -1;

    public ScaleSettingsView()
    {
        InitializeComponent();
        SunmiCard.ExternalCard = PoleDisplayCard; // 2026-12-12: на Sunmi COM-табло свёрнуто под кнопкой «Внешнее табло по COM/USB»
        // 2026-11-27 (живой проход, H): вкладки переключались только мышью (подписка на Click) — диктор/UI Automation (выбор вкладки) и клавиатура не
        // меняли раздел. Теперь раздел следует за IsChecked, а стрелки ←/→ (и Home/End) на вкладках переходят к соседней видимой вкладке.
        foreach (var tab in SectionTabs)
            tab.IsCheckedChanged += (s, _) =>
            {
                if (s is RadioButton { IsChecked: true } rb && TabIndexOf(rb) is var i && i != _lastSection)
                    ShowSection(i);
            };
        SectionTabsGrid.AddHandler(KeyDownEvent, SectionTabs_KeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // 2026-11-19 (живой обход «Настройки → Весы»): окно настроек прячет «Сохранить» страницы (её заменяет закреплённая внизу окна) —
        // карточка SaveBlock оставалась пустой полосой под содержимым. Видна, только если в ней есть кнопка или надпись.
        SaveButton.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) UpdateSaveBlockVisibility(); };
        SaveStatusText.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) UpdateSaveBlockVisibility(); };
        // 2026-12-04 (Б6): правила по префиксам — только во вкладке «Штрих-код»; у этикеточных весов — их сводка.
        BarcodePanel.RulesChanged += RefreshBarcodeSummary;
        // 2026-10-05, снимок владельца с телефона: в четыре вкладки в ряд «Весы с этикетками» рвалось
        // посреди слова («этикеткам / и»). Телефон — вкладки в два ряда (см. ArrangeSectionTabs).
        NarrowLayout.Attach(this, 520, narrow =>
        {
            _narrowTabs = narrow;
            ArrangeSectionTabs();
        });
    }

    private bool _narrowTabs;

    /// <summary>2026-11-11, запрос владельца «убрать пункт весов из кассы и поставить на владелец»: страница стоит в разделе программы
    /// владельца «Товары → Весы» (ScalesSectionWindow). 2026-11-20: теперь это страница «Настройки → Весы» программы владельца (PosSettingsWindow ставит OwnerSectionMode; окна ScalesSectionWindow больше нет). 2026-11-11 (запрос «добавь и весы в программу владельца КАК В КАССЕ»): здесь ПОЛНЫЙ набор —
    /// «Весы на кассе» (COM), «Весы с этикетками», «Штрих-код: вес / сумма» и «Табло цены».
    /// 2026-11-12, решение владельца (аудит, пакет 3): в программе владельца ТОЛЬКО две вкладки — «Весы с этикетками» и «Штрих-код: вес / сумма»
    /// (настройка и отправка товаров на весы). «Весы на кассе» (COM) и «Табло цены» остались только в кассе: COM-порты держит касса, а настройки,
    /// сохранённые в программе владельца, на кассу не влияли (аудит Л-11…Л-13). Выставляется до показа.</summary>
    public bool OwnerSectionMode { get; set; }

    private int _ownerSection = -1;

    /// <summary>2026-11-12, решение владельца («где настройки весов в кассе и в программе владельца?! оставь их»; отменяет 11.11 «убрать из кассы»):
    /// «Весы с этикетками» (список весов, «Настройки весов Rongta/TM/Штрих», отправка товаров, проверка связи) — и в кассе, и в программе владельца.</summary>
    // 2026-11-29 (решение владельца: «из кассы убери настройки и отправки на весы»): в кассе вкладки нет. 2026-12-04 (этап 4): на «Старте», «Мини» и «Своё» она снова в кассе — у кого весы куплены или идёт льгота (TariffGate.ScalesInKassa).
    // 2026-12-04 (решение владельца): в кассе вкладка — только вошедшему владельцу или администратору (TariffGate.ScalesSetupHere); кассиру её нет.
    private bool LabelScalesHere => OwnerSectionMode || NurMarketKassa.Services.TariffGate.ScalesSetupHere;

    // 2026-12-16 (решение владельца: «весы на кассу в маркетплейс или в тарифе Стандарт»): в кассе владельцу и администратору на платном тарифе без модуля «Этикетки и весы» вкладка «Весы с этикетками»
    // остаётся в ряду и ведёт на плитку модуля в Маркетплейсе (вместо пустой страницы или ошибки). Куплено — открывается сама страница (LabelScalesHere). Кассиру и «Стандарту» вкладка-ссылка не нужна.
    private bool LabelScalesTeaser => !OwnerSectionMode && !LabelScalesHere && NurMarketKassa.Services.TariffGate.ScalesPlanForKassa && NurMarketKassa.Services.EmployeeAccessGate.CurrentUserIsOwnerOrAdmin();

    private bool _teaserBusy; // 2026-12-16: вкладку выбрали → IsCheckedChanged и Click оба доходят до ShowSection(1) — Маркетплейс открываем один раз

    /// <summary>2026-11-12: «Штрих-код: вес / сумма» — и в кассе (как в 1.17.85), и в программе владельца (правила едут через облако ScaleBarcodeRulesSync).</summary>
    private bool BarcodeRulesHere => true;

    /// <summary>Вкладки разделов: на компьютере — одним рядом (2–4), на телефоне — по две в ряд.</summary>
    private void ArrangeSectionTabs()
    {
        var count = (TabWeighingButton.IsVisible ? 1 : 0) + (TabLabelButton.IsVisible ? 1 : 0) + (TabBarcodeButton.IsVisible ? 1 : 0) + (TabDisplayButton.IsVisible ? 1 : 0);
        SectionTabsGrid.Columns = _narrowTabs ? 2 : count;
        SectionTabsGrid.Rows = _narrowTabs ? (count + 1) / 2 : 1;
    }

    private static string L(string ru, string ky, string en, string tr, string uz) => NurMarketKassa.AvaloniaHost.Views.Dialogs.ScaleUi.OwnerPath(Tr.T(ru, ky, en, tr, uz)); // 2026-11-11: в программе владельца путь «Товары → Весы»

    private IBrush Brush(string key, IBrush fallback) =>
        Application.Current?.TryFindResource(key, ActualThemeVariant, out var value) == true && value is IBrush brush
            ? brush
            : fallback;

    private void ScaleSettingsView_Loaded(object? sender, RoutedEventArgs e)
    {
        RefreshPluCardVisibility();
        BuildScaleList();
    }

    /// <summary>Раздел «Весы с этикетками» скрыт целиком на тарифе «Старт», пока доп. услуга не
    /// куплена (см. TariffGate.CanUseScales) — вызывается и при повторном открытии окна настроек на
    /// случай, если кассир только что купил её в Маркетплейсе (тот же приём, что и
    /// RefreshPaidFeatureVisibility в WarehouseWindow).</summary>
    /// <summary>2026-11-19: SaveBlock — не у владельца и только когда в нём что-то видно (кнопка или надпись «Сохранено…»).</summary>
    private void UpdateSaveBlockVisibility() =>
        SaveBlock.IsVisible = !OwnerSectionMode && (SaveButton.IsVisible || !string.IsNullOrEmpty(SaveStatusText.Text));

    public void RefreshPluCardVisibility()
    {
        // 2026-11-30 (задача I): вкладка «Весы с этикетками» видна всегда (в программе владельца) — без подключённого дополнения в ней плашка «Подключить», а проверка стоит на входе в окно «Весы» и
        // на кнопках «Отправить товары» (ScalesGate); раньше вкладка и вся страница прятались, и «Штрих-код: вес / сумма» в программе владельца пропадал вместе с ней.
        var allowed = LabelScalesHere;
        TabLabelButton.IsVisible = allowed || LabelScalesTeaser; // 2026-12-16: без модуля — вкладка-ссылка на плитку Маркетплейса
        // 2026-11-12: в кассе все вкладки, как в 1.17.85. В программе владельца «Весы на кассе» и «Табло цены» убраны (решение владельца).
        TabWeighingButton.IsVisible = !OwnerSectionMode;
        TabDisplayButton.IsVisible = !OwnerSectionMode;
        TabBarcodeButton.IsVisible = BarcodeRulesHere;
        HeaderCard.IsVisible = !OwnerSectionMode;
        UpdateSaveBlockVisibility(); // 2026-11-12: у владельца сохранять нечего — у вкладок свои кнопки («Настроить…», запись правил)
        ArrangeSectionTabs();
        // Первый заход: весы у кассы не включены, а этикеточные доступны — открываем их (там же
        // «вес или сумма в штрихкоде»); иначе — весы на кассе.
        if (OwnerSectionMode)
        {
            // 2026-11-11: программа владельца открывается на «Весах с этикетками» (главное здесь); дальше — вкладка, выбранная на ЭТОЙ странице
            // (общий _lastSection кассы не трогаем: он статический и тянул бы вкладку из другого окна).
            if (_ownerSection is not (1 or 2) || (!allowed && _ownerSection == 1))
                _ownerSection = allowed ? 1 : 2;
            _lastSection = _ownerSection;
        }
        else
        {
            if (_lastSection < 0)
                _lastSection = allowed && !UserPreferences.Instance.ScaleEnabled ? 1 : 0;
            if ((!allowed && _lastSection == 1) || (!BarcodeRulesHere && _lastSection == 2))
                _lastSection = 0;
        }
        ShowSection(_lastSection);
    }

    /// <summary>2026-12-04 (этап 4): в кассе набор купленного изменился — вкладка «Весы с этикетками» появляется или прячется; ничего не изменилось — страницу не трогаем.</summary>
    public void RefreshKassaScalesTab()
    {
        if (!OwnerSectionMode && (TabLabelButton.IsVisible != (LabelScalesHere || LabelScalesTeaser) || PluCard.IsVisible && !LabelScalesHere)) // 2026-12-16: вкладка-ссылка остаётся, а страница весов без модуля закрывается
            RefreshPluCardVisibility();
    }

    private void SectionTab_Click(object? sender, RoutedEventArgs e)
    {
        var index = sender == TabLabelButton ? 1
            : sender == TabBarcodeButton ? 2
            : sender == TabDisplayButton ? 3
            : 0;
        if (index != _lastSection) // 2026-11-27 (H): обычно раздел уже переключил IsCheckedChanged — второй раз список весов не строим
            ShowSection(index);
    }

    private RadioButton[] SectionTabs => new[] { TabWeighingButton, TabLabelButton, TabBarcodeButton, TabDisplayButton };

    private int TabIndexOf(RadioButton tab) => Array.IndexOf(SectionTabs, tab) is var i and >= 0 ? i : 0;

    /// <summary>2026-11-27 (H): ←/→/Home/End на вкладках — соседняя/крайняя видимая вкладка (фокус и раздел).</summary>
    private void SectionTabs_KeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key is not (Avalonia.Input.Key.Left or Avalonia.Input.Key.Right or Avalonia.Input.Key.Home or Avalonia.Input.Key.End))
            return;
        var visible = SectionTabs.Where(t => t.IsVisible && !(t == TabLabelButton && LabelScalesTeaser)).ToList(); // 2026-12-16: вкладка-ссылка на Маркетплейс стрелками не выбирается
        if (visible.Count == 0)
            return;
        var current = visible.FindIndex(t => t.IsChecked == true);
        var next = e.Key switch
        {
            Avalonia.Input.Key.Home => 0,
            Avalonia.Input.Key.End => visible.Count - 1,
            Avalonia.Input.Key.Left => Math.Max(0, current - 1),
            _ => Math.Min(visible.Count - 1, current + 1),
        };
        e.Handled = true;
        ShowSection(TabIndexOf(visible[next]));
        visible[next].Focus(Avalonia.Input.NavigationMethod.Directional);
    }

    /// <summary>Показывает один раздел страницы.</summary>
    public void ShowSection(int index)
    {
        if (OwnerSectionMode && index is 0 or 3)
            index = 1; // 2026-11-12: у владельца вкладок «Весы на кассе» и «Табло цены» нет
        if (index == 1 && LabelScalesTeaser)
        {
            // 2026-12-16: модуль не подключён — ведём на его плитку в Маркетплейсе, текущий раздел страницы остаётся
            if (!_teaserBusy)
            {
                _teaserBusy = true;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => _teaserBusy = false, Avalonia.Threading.DispatcherPriority.Background);
                NurMarketKassa.AvaloniaHost.Services.ScalesGate.OpenMarketplace();
            }
            index = _lastSection is 0 or 2 or 3 ? _lastSection : 0;
        }
        if (index == 1 && !LabelScalesHere)
            index = OwnerSectionMode ? 2 : 0;
        if (index == 2 && !BarcodeRulesHere)
            index = 0; // 2026-11-12: сейчас правила штрихкода есть везде (запасной переход)
        _lastSection = index;
        if (OwnerSectionMode)
            _ownerSection = index;
        TabWeighingButton.IsChecked = index == 0;
        TabLabelButton.IsChecked = index == 1;
        TabBarcodeButton.IsChecked = index == 2;
        TabDisplayButton.IsChecked = index == 3;
        WeighingSection.IsVisible = index == 0;
        PluCard.IsVisible = index == 1;
        BarcodeSection.IsVisible = index == 2;
        DisplaySection.IsVisible = index == 3;
        if (index == 1)
        {
            BuildScaleList();
            RefreshBarcodeSummary();
        }
        if (index == 2)
            BarcodePanel.Refresh();
        PageScroll.Offset = new Vector(0, 0);
    }

    // ------------------------------------------------------------------ сводка штрихкода

    private void BarcodeSetup_Click(object? sender, RoutedEventArgs e) => ShowSection(2);

    /// <summary>2026-12-04 (настройки, этап 1, Б6): «Штрих-код: вес — 20 · сумма — 25» и «Настроить» → вкладка «Штрих-код: вес / сумма».</summary>
    private void RefreshBarcodeSummary()
    {
        var prefixes = ScaleBarcodeRules.PrefixesInUse();
        var parts = new List<string>();
        void Add(string word, Func<string, bool> pick)
        {
            var found = prefixes.Where(pick).ToList();
            if (found.Count > 0)
                parts.Add(word + " — " + string.Join(", ", found));
        }
        Add(L("вес", "салмак", "weight", "ağırlık", "vazn"), p => !ScaleBarcodeRules.AsksOnScan(p) && ScaleBarcodeRules.Effective(p) == NurMarketKassa.Core.Domain.WeightBarcodeValueKind.Weight);
        Add(L("сумма", "сумма", "amount", "tutar", "summa"), p => !ScaleBarcodeRules.AsksOnScan(p) && ScaleBarcodeRules.Effective(p) == NurMarketKassa.Core.Domain.WeightBarcodeValueKind.Amount);
        Add(L("касса спросит", "касса сурайт", "the till will ask", "kasa soracak", "kassa so‘raydi"), ScaleBarcodeRules.AsksOnScan);
        BarcodeSummaryText.Text = L("Штрих-код этикеток: ", "Этикетканын штрих-коду: ", "Label barcode: ", "Etiket barkodu: ", "Yorliq shtrix-kodi: ") + string.Join(" · ", parts);
        BarcodeSetupButton.Content = L("Настроить →", "Жөндөө →", "Set up →", "Ayarla →", "Sozlash →");
    }

    // ------------------------------------------------------------------ список весов

    /// <summary>Строки «весы в магазине»: название, марка, адрес, категории, связь, кнопки.</summary>
    public void BuildScaleList()
    {
        ScaleListHost.Children.Clear();
        RefreshScalesNotice();
        RefreshOwnerCopyCard();
        var canDelete = LabelScaleStore.All.Count > 1;
        foreach (var profile in LabelScaleStore.All)
            ScaleListHost.Children.Add(BuildScaleRow(profile, canDelete));
    }

    private Border? _scalesNotice;

    /// <summary>2026-11-30 (задача I, решение владельца): плашка над списком весов — идёт льгота («Весы станут платными — подключите дополнение до дд.мм») или дополнение не подключено
    /// («Весы — отдельное дополнение для тарифа «X»»), с кнопкой «Подключить» (Маркетплейс → плитка «Весы»). На «Стандарте» и при подключённом дополнении плашки нет.</summary>
    private void RefreshScalesNotice()
    {
        if (_scalesNotice is not null)
        {
            PluCard.Children.Remove(_scalesNotice);
            _scalesNotice = null;
        }
        if (!LabelScalesHere || NurMarketKassa.AvaloniaHost.Services.ScalesGate.NoticeText() is not { } text)
            return;
        NurMarketKassa.AvaloniaHost.Services.ScalesGate.WarmCatalog();
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = Brush("BrushText", Brushes.Black), Name = "ScalesNoticeText" };
        var connect = RowButton(L("Подключить", "Туташтыруу", "Connect", "Bağla", "Ulash"), true);
        connect.Name = "ScalesNoticeConnect";
        connect.HorizontalAlignment = HorizontalAlignment.Left;
        connect.Click += (_, _) => NurMarketKassa.AvaloniaHost.Services.ScalesGate.ConnectInMarketplace();
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(label);
        panel.Children.Add(connect);
        _scalesNotice = new Border { Padding = new Thickness(16), Child = panel, Name = "ScalesNotice" };
        _scalesNotice.Classes.Add("SettingsCard");
        PluCard.Children.Insert(0, _scalesNotice);
    }

    private Border? _ownerCopyCard;

    /// <summary>2026-12-04 (этап 4): в кассе («Старт», «Мини», «Своё») — копия настроек весов из программы владельца этого компьютера, только по кнопке (OwnerScalesCopy).
    /// Нечего копировать, другая компания или это сама программа владельца — карточки нет.</summary>
    private void RefreshOwnerCopyCard()
    {
        if (_ownerCopyCard is not null)
        {
            PluCard.Children.Remove(_ownerCopyCard);
            _ownerCopyCard = null;
        }
        if (OwnerSectionMode || !NurMarketKassa.AvaloniaHost.Services.OwnerScalesCopy.Available)
            return;
        var label = new TextBlock { Text = NurMarketKassa.AvaloniaHost.Services.OwnerScalesCopy.CardText, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = Brush("BrushText", Brushes.Black), Name = "OwnerScalesCopyText" };
        var copy = RowButton(NurMarketKassa.AvaloniaHost.Services.OwnerScalesCopy.ButtonText, false);
        copy.Name = "OwnerScalesCopyButton";
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        copy.Click += async (_, _) =>
        {
            if (await NurMarketKassa.AvaloniaHost.Services.OwnerScalesCopy.RunAsync(TopLevel.GetTopLevel(this) as Window).ConfigureAwait(true))
            {
                BuildScaleList();
                RefreshBarcodeSummary();
            }
        };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(label);
        panel.Children.Add(copy);
        _ownerCopyCard = new Border { Padding = new Thickness(16), Child = panel, Name = "OwnerScalesCopyCard" };
        _ownerCopyCard.Classes.Add("SettingsCard");
        PluCard.Children.Insert(_scalesNotice is null ? 0 : 1, _ownerCopyCard);
    }

    private Control BuildScaleRow(LabelScaleProfile profile, bool canDelete)
    {
        var isActive = profile.Id == LabelScaleStore.Active.Id;
        var badge = new Border
        {
            Width = 42,
            Height = 42,
            CornerRadius = new CornerRadius(21),
            // 2026-10-19, этап О7: кружок с буквой марки — нейтральный (был жёлтый).
            Background = Brush("BrushPanelSoft", Brushes.LightGray),
            BorderBrush = Brush("BrushBorderStrong", Brushes.Gray),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = profile.Brand switch { "rongta" => "R", "tm" => "TM", "ai" => "AI", "shtrikhpc" => "РС", "massak" => "МК", "cas" => "CAS", _ => "Ш" },
                FontWeight = FontWeight.Bold,
                Foreground = Brush("BrushText", Brushes.Black),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var texts = new StackPanel { Spacing = 2 };
        texts.Children.Add(new ThemedText("NurFontBody")
        {
            Text = profile.Name + "  ·  " + ScaleUi.LabelBrandTitle(profile.Brand),
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush("BrushText", Brushes.Black),
            TextWrapping = TextWrapping.Wrap,
        });
        texts.Children.Add(Line(ProfileAddress(profile), "BrushText"));
        texts.Children.Add(Line(profile.Categories.Count == 0
            ? L("Товары: все весовые (или отмеченные вручную)", "Товарлар: бардык салмактуулар (же кол менен белгиленгендер)", "Goods: all weighed (or ticked by hand)", "Ürünler: tüm tartılılar (veya elle işaretlenenler)", "Tovarlar: barcha vaznlilar (yoki qo‘lda belgilanganlar)")
            : L("Категории: ", "Категориялар: ", "Categories: ", "Kategoriler: ", "Kategoriyalar: ") + string.Join(", ", profile.Categories), "BrushTextSoft"));
        // 2026-11-06: у РС-200 вместо IP — путь общей папки, подсказка про адрес сети ей не нужна
        if (profile.Brand == ScaleUi.BrandShtrikhPc)
        {
            if (isActive)
                texts.Children.Add(Line(ScaleUi.LastCheckText(profile.Brand), "BrushTextSoft"));
        }
        else if (profile.Brand != ScaleUi.BrandAi)
        {
            var (level, ipText) = ScaleUi.CheckScaleIp(profile.Ip);
            if (level is ScaleIpLevel.Warning or ScaleIpLevel.Error)
                texts.Children.Add(Line("⚠ " + ipText, "BrushWarning"));
            else if (isActive)
                texts.Children.Add(Line(ScaleUi.LastCheckText(profile.Brand), "BrushTextSoft"));
        }

        // 2026-11-13: после записи типа штрихкода в весы Rongta — плашка в строке: что проверить на весах или запасной путь, если весы не ответили по 5001.
        if (profile.Brand == ScaleUi.BrandRongta && isActive && RongtaBarcodeTypeWriter.LastOutcome is { } written)
            texts.Children.Add(Line(written.Ok ? "ℹ " + RongtaBarcodeTypeWriter.CheckHint(written.Type) : "⚠ " + RongtaBarcodeTypeWriter.NoReplyHint(written.Type), written.Ok ? "BrushText" : "BrushWarning"));

        var setup = RowButton(L("Настроить…", "Жөндөө…", "Configure…", "Ayarla…", "Sozlash…"), false);
        setup.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner)
                return;
            await ScaleUi.OpenLabelScaleSetupAsync(owner, profile).ConfigureAwait(true);
            BuildScaleList();
            RefreshBarcodeSummary();
        };
        var send = RowButton(profile.Brand == ScaleUi.BrandAi
            ? L("Подготовить файл", "Файл даярдоо", "Prepare the file", "Dosyayı hazırla", "Faylni tayyorlash")
            : L("Отправить товары", "Товарларды жөнөтүү", "Send goods", "Ürünleri gönder", "Tovarlarni yuborish"), true);
        send.Click += (_, _) =>
        {
            // 2026-11-30 (задача I): «Весы» — отдельное дополнение на «Старте», «Мини» и «Своё»: проверка входа до выбора весов и открытия окна.
            var owner = TopLevel.GetTopLevel(this) as Window;
            if (!NurMarketKassa.AvaloniaHost.Services.ScalesGate.EnsureAvailable(owner))
                return;
            LabelScaleStore.Activate(profile);
            NurMarketKassa.AvaloniaHost.Views.Dialogs.ScaleUi.ShowScalesWindow(owner);
            BuildScaleList();
        };
        var buttons = new WrapPanel { Margin = new Thickness(54, 8, -8, -8) };
        buttons.Children.Add(setup);
        buttons.Children.Add(send);
        // 2026-09-30 (владелец): «Инструкция подключения» у каждых весов — пошаговый план с GIF для марки.
        var guide = RowButton(L("Инструкция подключения", "Туташтыруу нускамасы", "Connection guide", "Bağlantı kılavuzu", "Ulanish yo‘riqnomasi"), false);
        guide.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window owner)
                await new NurMarketKassa.AvaloniaHost.Views.Dialogs.ScaleGuideWindow(profile.Brand).ShowDialog(owner).ConfigureAwait(true);
        };
        buttons.Children.Add(guide);
        if (canDelete)
        {
            var delete = RowButton(L("Удалить", "Өчүрүү", "Delete", "Sil", "O‘chirish"), false);
            delete.Click += async (_, _) =>
            {
                if (TopLevel.GetTopLevel(this) is not Window owner)
                    return;
                var ok = await PosDialogHost.ShowAsync(new PosConfirmDialog(
                    L("Удалить весы?", "Таразаны өчүрөсүзбү?", "Delete the scale?", "Tartı silinsin mi?", "Tarozi o‘chirilsinmi?"),
                    L($"«{profile.Name}» уберутся из списка кассы. На самих весах ничего не изменится.",
                      $"«{profile.Name}» кассанын тизмесинен алынат. Таразанын өзүндө эч нерсе өзгөрбөйт.",
                      $"“{profile.Name}” will be removed from the till's list. Nothing changes on the scale itself.",
                      $"«{profile.Name}» kasanın listesinden kaldırılır. Tartının kendisinde hiçbir şey değişmez.",
                      $"«{profile.Name}» kassa ro‘yxatidan olib tashlanadi. Tarozining o‘zida hech narsa o‘zgarmaydi."),
                    // 2026-10-22 (модалки, пакет 3): глагол на красной кнопке вместо «Продолжить».
                    confirmText: L("Удалить весы", "Таразаны өчүрүү", "Delete scale", "Tartıyı sil", "Tarozini o‘chirish"),
                    accent: PosConfirmAccent.Danger), owner).ConfigureAwait(true) == true;
                if (!ok)
                    return;
                var wasShtrikhPc = profile.Brand == "shtrikhpc";
                LabelScaleStore.Delete(profile.Id);
                // 2026-11-06 (Б2-Н, живой тест Этапа 2): удалили последние РС-200 — папку обмена и логин сбрасываем, раскладку штрихкода и правило префикса — по вопросу кассиру.
                if (wasShtrikhPc && !LabelScaleStore.All.Any(s => s.Brand == "shtrikhpc"))
                {
                    try
                    {
                        await ScaleBarcodeRules.OfferShtrikhPcResetAsync(question => PosDialogs.ConfirmYesNoModalAsync(owner, question, null,
                            Tr.T("Вернуть", "Кайтаруу", "Return", "Geri döndür", "Qaytarish"), Tr.T("Оставить", "Калтыруу", "Keep", "Bırak", "Qoldirish"))).ConfigureAwait(true);
                    }
                    catch (Exception ex)
                    {
                        PosLogger.Log($"Весы Штрих РС-200: сброс настроек после удаления не выполнен ({ex.Message}).", "SCALES");
                    }
                }
                BuildScaleList();
            };
            buttons.Children.Add(delete);
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        grid.Children.Add(badge);
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        Grid.SetRow(buttons, 1);
        Grid.SetColumnSpan(buttons, 2);
        grid.Children.Add(buttons);

        return new Border
        {
            Background = Brush("BrushSurfaceSubtle", Brushes.WhiteSmoke),
            // 2026-10-19, этап О7: выбранные весы — рамка цветом текста (тёмно-синяя), как всё «выбрано»; была жёлтая.
            BorderBrush = Brush(isActive ? "BrushText" : "BrushBorder", Brushes.LightGray),
            BorderThickness = new Thickness(isActive ? 2 : 1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10),
            Child = grid,
        };
    }

    private TextBlock Line(string text, string brushKey) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = Brush(brushKey, Brushes.Gray),
        TextWrapping = TextWrapping.Wrap,
    };

    // 2026-10-18, этап О3 (правило аудита 1): кнопки строки весов — обводкой (sec-outline): синяя «Отправить товары →»
    // (btn-primary) и серые залитые убраны; главная жёлтая на экране одна — «+ Добавить весы». Параметр primary оставлен.
    private static Button RowButton(string text, bool primary) => new()
    {
        Content = text,
        Classes = { "sec-outline" },
        MinHeight = 40, // 2026-11-06: В6 цель нажатия 40 (было 38)
        Padding = new Thickness(14, 0),
        MinWidth = 110,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 8, 8),
    };

    /// <summary>«192.168.0.150:4001 · напрямую по сети» для весов из списка (не только выбранных).</summary>
    private static string ProfileAddress(LabelScaleProfile p)
    {
        if (p.Brand == ScaleUi.BrandAi)
            return L("файл для программы весов", "тараза программасы үчүн файл", "file for the scale's software", "tartı programı için dosya", "tarozi dasturi uchun fayl");
        if (p.Brand == ScaleUi.BrandCas && !NurMarketKassa.Services.Hardware.CasScaleSettings.Current.IsNetwork)
            return NurMarketKassa.Services.Hardware.CasScaleSettings.ModelTitle(NurMarketKassa.Services.Hardware.CasScaleSettings.Current.Model) + " · " + L("файл для CL-Works", "CL-Works үчүн файл", "file for CL-Works", "CL-Works için dosya", "CL-Works uchun fayl"); // 2026-11-13
        if (p.Brand == ScaleUi.BrandShtrikhPc)
            return (string.IsNullOrWhiteSpace(p.Ip)
                       ? L("папка обмена не задана", "алмашуу папкасы коюлган эмес", "exchange folder not set", "alışveriş klasörü ayarlanmamış", "almashuv papkasi belgilanmagan")
                       : p.Ip) + " · "
                   + L("файлом через общую папку весов", "таразанын жалпы папкасы аркылуу файл менен", "as a file via the scale's shared folder", "tartının paylaşımlı klasörü üzerinden dosyayla", "tarozining umumiy papkasi orqali fayl bilan");
        var address = string.IsNullOrWhiteSpace(p.Ip)
            ? L("адрес не задан", "дарек коюлган эмес", "address not set", "adres girilmemiş", "manzil kiritilmagan")
            // 2026-09-30: Rongta «напрямую» работает через порт 4001, а не 5001 из профиля.
            : $"{p.Ip}:{(p.Brand == "rongta" && p.RongtaSource == "lan" ? NurMarketKassa.Services.Hardware.DahuaTmProtocol.DefaultPort : p.Port)}";
        var route = p.Brand switch
        {
            "rongta" when p.RongtaSource == "lan" => L("напрямую по сети", "тармак аркылуу түз", "directly over the network", "doğrudan ağ üzerinden", "to‘g‘ridan-to‘g‘ri tarmoq orqali"),
            "rongta" => p.RongtaSource == "server"
                ? L("свой сервер кассы", "кассанын өз сервери", "till's own server", "kasanın kendi sunucusu", "kassaning o‘z serveri")
                : L("через сайт и RLS1000", "сайт жана RLS1000 аркылуу", "via the website and RLS1000", "site ve RLS1000 üzerinden", "sayt va RLS1000 orqali"),
            "cas" => L("напрямую по сети (не проверено на весах)", "тармак аркылуу түз (таразада текшерилген эмес)", "directly over the network (not verified on a scale)", "doğrudan ağ üzerinden (tartıda doğrulanmadı)", "to‘g‘ridan-to‘g‘ri tarmoq orqali (tarozida tekshirilmagan)"), // 2026-11-13
            "tm" or "massak" => L("напрямую по сети", "тармак аркылуу түз", "directly over the network", "doğrudan ağ üzerinden", "to‘g‘ridan-to‘g‘ri tarmoq orqali"), // 2026-11-13: и Масса-К
            _ => p.ShtrikhDirect
                ? L("напрямую по сети", "тармак аркылуу түз", "directly over the network", "doğrudan ağ üzerinden", "to‘g‘ridan-to‘g‘ri tarmoq orqali")
                : L("через сервер NurCRM", "NurCRM сервери аркылуу", "via the NurCRM server", "NurCRM sunucusu üzerinden", "NurCRM serveri orqali"),
        };
        return address + " · " + route;
    }

    private async void AddScale_Click(object? sender, RoutedEventArgs e)
    {
        // 2026-12-12 (решение владельца): на «Старте» одни весы бесплатны, второе и следующие — модуль «Этикетки и весы» (окно платной функции «Несколько весов»).
        if (!NurMarketKassa.AvaloniaHost.Services.ScalesGate.EnsureCanAddScale(TopLevel.GetTopLevel(this) as Window))
            return;
        var profile = LabelScaleStore.Add();
        BuildScaleList();
        if (TopLevel.GetTopLevel(this) is Window owner)
        {
            // Новые весы сразу в окно настроек: адрес и марку всё равно вводить.
            await ScaleUi.OpenLabelScaleSetupAsync(owner, profile).ConfigureAwait(true);
            BuildScaleList();
        }
    }

    /// <summary>Перечитывает весы (после окон, которые их меняют).</summary>
    public void LoadScaleBrand() => BuildScaleList();

    /// <summary>Заполняет раздел этикеточных весов. Вызывается вместе с остальной загрузкой
    /// настроек экрана (PosSettingsWindow).</summary>
    public void LoadLanScaleSettings()
    {
        BuildScaleList();
        RefreshBarcodeSummary();
        BarcodePanel.Refresh();
    }

    private void Save_Click(object? sender, RoutedEventArgs e) =>
        SaveRequested?.Invoke(this, EventArgs.Empty);
}
