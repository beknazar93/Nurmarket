using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Path = Avalonia.Controls.Shapes.Path;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Views.Settings;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-10-18, редизайн программы владельца, этап О2 (макет design/NurMarket-design «OwnerNav»). Меню — две колонки:
/// • тёмная колонка групп (76): значок и полная подпись группы, выбранная — жёлтым; внизу «Тема», «Выйти» и пользователь;
/// • колонка пунктов выбранной группы (232): компания и тариф, пункты от 44 точек (выбранный — светло-жёлтый с полосой),
///   счётчики (красный — просрочено, серо-синий — ждёт), поиск «Найти раздел · Ctrl+K» внизу — по всем группам.
/// Группы и пункты, права, тариф и скрытые разделы — те же (BuildNavigation): группа, где всё скрыто, не показывается.
/// «««» сворачивает колонку пунктов (остаётся тёмная колонка; запоминается — UserPreferences.OwnerSidebarCollapsed, прежняя
/// настройка «меню только значками»). На экране до 1366 точек колонка сворачивается сама, когда открыт раздел (не «Сводка»).
/// В свёрнутом виде нажатие на группу раскрывает колонку с её пунктами; выбор пункта сворачивает её снова. Раздел — отдельное
/// окно поверх SectionHost, поэтому колонка не «наплывает» на него, а сдвигает (SyncSectionBounds после смены ширины).
/// Сворачивание групп заголовком (UserPreferences.OwnerNavCollapsedGroups, 2026-10-06) больше не используется — в колонке
/// пунктов одна группа за раз; поле настроек оставлено, чтобы не трогать файл настроек.</summary>
public partial class OwnerShellWindow
{
    // 2026-11-01 (ThinkPad): 76 → 84 вместе с кнопкой группы 72 → 80 в OwnerShellWindow.axaml — «Управление» помещается целиком.
    private const double NavRailWidth = 84;
    private const double NavItemsWidth = 232;

    /// <summary>Шире этого (точек, без запаса развёрнутого окна) колонка пунктов сама не сворачивается.</summary>
    private const double NavAutoCollapseWidth = 1366;

    private sealed record NavGroup(string Key, string Title, Button? Rail, Ellipse? Dot, TextBlock Caption);

    private readonly List<NavGroup> _navGroups = new();

    /// <summary>Группа, чьи пункты показаны в колонке пунктов (выбрана в тёмной колонке или группа открытого раздела).</summary>
    private string? _navGroup;

    /// <summary>Колонка свёрнута, но владелец нажал группу (или Ctrl+K) — колонка раскрыта до выбора пункта.</summary>
    private bool _navPeek;

    private bool? _navOpenApplied;

    /// <summary>Значки групп в тёмной колонке — из тех же значков меню.</summary>
    private static string NavGroupIconKey(string group) => group switch
    {
        "home" => "HomeIcon",
        "products" => "WarehouseIcon",
        "sales" => "SalesIcon",
        "reports" => "FinanceIcon",
        "site" => "SiteSettingsIcon",
        "clients" => "RailClientsIcon",
        "manage" => "SettingsIcon",
        "help" => "HelpIcon",
        "more" => "BurgerIcon", // 2026-12-19: «Ещё» меню «Основное» (OwnerMenuMode)
        _ => "HomeIcon",
    };

    /// <summary>До 1366 точек, когда открыт раздел, колонка пунктов сворачивается сама (раздел получает место).</summary>
    private bool NavAutoCollapse
    {
        get
        {
            // 2026-10-18: сама колонка сворачивается только в новом виде (у бургера и старого вида своя разметка).
            // 2026-11-21 (жалоба «при каждом нажатии меняет размер»): раньше колонка сворачивалась, только когда открыт раздел (_activeSection != null),
            // и раскрывалась нажатием на группу, а выбор пункта сворачивал её снова — каждый клик менял ширину меню и области раздела.
            // Теперь решение зависит только от ширины окна: переход между разделами и пунктами ширину не трогает.
            if (_phoneLayout || MenuStyle != OwnerMenuStyles.New)
                return false;
            // 2026-11-01: ширина — в точках содержимого (с учётом «Масштаба интерфейса»: при 80 % окно 1366 вмещает ~1700 точек макета).
            var width = (Bounds.Width - OffScreenMargin.Left - OffScreenMargin.Right) / _shellScale;
            return width > 0 && width <= NavAutoCollapseWidth;
        }
    }

    // 2026-10-19: у «Вкладок» колонка пунктов раскрывается только для поиска (_navPeek); OwnerSidebarCollapsed не читается.
    private bool NavItemsOpen =>
        _phoneLayout || BurgerMenu || _navPeek || (!TabsMenu && !(UserPreferences.Instance.OwnerSidebarCollapsed || NavAutoCollapse));

    /// <summary>Ширина меню и видимость колонки пунктов. Ширина SectionHost меняется — раздел сдвигается (SyncSectionBounds).</summary>
    private void ApplySidebarLayout()
    {
        // 2026-10-18, вид меню на выбор: «Бургер ☰» и «Старое» — своя разметка (OwnerShellWindow.MenuStyle.cs).
        if (ApplyOtherMenuLayout())
            return;
        var open = NavItemsOpen;
        // 2026-11-29: на малом/квадратном/книжном/сенсорном экране раскрытая колонка пунктов — выдвижное меню поверх раздела (NavDrawer), ширина раздела не меняется.
        var drawer = WantNavDrawer;
        NavItemsColumn.IsVisible = open;
        if (!_phoneLayout)
            RootGrid.ColumnDefinitions[0].Width = new GridLength(open && !drawer ? NavRailWidth + NavItemsWidth : NavRailWidth);
        ApplyNavDrawer(drawer);
        // 2026-10-19, «Вкладки»: вместо «»» — 🔍 поиска раздела (колонку пунктов сворачивать/разворачивать не нужно).
        // 2026-11-06, жалоба клиента («слева кнопки перемещаются после нажатия»): место под «»» занято всегда, а не только пока колонка
        // пунктов свёрнута — иначе нажатие на группу (колонка раскрылась) убирало кнопку, высота верха менялась на ~44, плотность меню
        // пересчитывалась и значки прыгали. Когда колонка раскрыта, кнопка лишь прозрачна, не нажимается и не берёт фокус.
        var expandShown = OwnerRailTopSlot.ButtonShown(open, _phoneLayout, TabsMenu);
        ExpandNavButton.IsVisible = OwnerRailTopSlot.ReservesSpace(_phoneLayout, TabsMenu);
        ExpandNavButton.Opacity = expandShown ? 1 : 0;
        ExpandNavButton.IsHitTestVisible = expandShown;
        ExpandNavButton.IsTabStop = expandShown;
        RailSearchButton.IsVisible = TabsMenu && !_phoneLayout;
        ApplyPhoneColumns();
        // 2026-11-01: «»» вверху колонки появляется/исчезает — высота верхней части меняется, плотность пересчитать.
        ApplyRailDensity();
        if (_navOpenApplied != open)
        {
            _navOpenApplied = open;
            Dispatcher.UIThread.Post(SyncSectionBounds, DispatcherPriority.Loaded);
        }
    }

    /// <summary>Окно стало уже/шире 1366 — колонка пунктов сворачивается или раскрывается сама.</summary>
    private void OnShellSizeChangedForNav()
    {
        // 2026-11-29: и когда окно перешло между «выдвижным» и обычным режимом при уже раскрытой колонке (поворот экрана, перенос на другой монитор).
        if (_navOpenApplied != NavItemsOpen || _navDrawerOn != WantNavDrawer)
            ApplySidebarLayout();
        ApplyExpandButtonLook();
        ApplyRailDensity();
    }

    // ------------------------------------------------------------------ выдвижное меню (2026-11-29)

    /// <summary>2026-11-29, решение владельца («а квадратные как?», часть 2 адаптации): на малом экране (1024×768, 1024×600, 1100×700), квадратном
    /// (1280×1024, 1280×960 — 4:3/5:4), книжном (768×1024) и сенсорном колонка пунктов не сдвигает раздел, а выезжает поверх него с затемнением: раздел
    /// сохраняет всю ширину, а выбор пункта, нажатие мимо меню, Esc и «««» меню закрывают. Тёмная колонка групп остаётся на месте всегда.
    /// На широких мониторах без сенсора (1366×768, 1600×900 — <see cref="ScreenProfile.IsDefault"/>) и выше 1366 точек — всё как раньше.
    /// Решение — по профилю экрана (<see cref="ScreenProfile"/>), в настройки ничего не пишется.</summary>
    private bool NavDrawer
    {
        get
        {
            if (!NavAutoCollapse)
                return false;
            var p = NurMarketKassa.AvaloniaHost.Services.ScreenProfile.Current(this);
            return p.IsSmall || p.IsTouchMode || p.Shape is NurMarketKassa.AvaloniaHost.Services.ScreenShape.Square or NurMarketKassa.AvaloniaHost.Services.ScreenShape.Portrait;
        }
    }

    /// <summary>Колонка пунктов раскрыта нажатием (группа, «»», Ctrl+K) на экране выдвижного меню.</summary>
    private bool WantNavDrawer => !_phoneLayout && _navPeek && NavItemsOpen && NavDrawer;

    private bool _navDrawerOn;

    /// <summary>Меню выехало (true) или вернулось в колонку (false). Окно раздела лежит поверх окна программы — на время меню оно спрятано,
    /// а в SectionHost виден его снимок (как у вида «Бургер ☰»).</summary>
    private void ApplyNavDrawer(bool on)
    {
        if (on == _navDrawerOn)
            return;
        _navDrawerOn = on;
        Grid.SetColumnSpan(NavSidebar, on ? 2 : 1);
        NavSidebar.HorizontalAlignment = on ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        NavSidebar.Width = on ? NavRailWidth + NavItemsWidth : double.NaN;
        NavSidebar.ZIndex = on ? 31 : 0;
        NavSidebar.BoxShadow = on ? BoxShadows.Parse("8 0 32 0 #47000000") : default;
        if (on)
            UseBrush(NavSidebar, Border.BackgroundProperty, "BrushPanel");
        else
            NavSidebar.ClearValue(Border.BackgroundProperty);
        BurgerScrim.IsVisible = on;
        PosLogger.Log($"Owner app: выдвижное меню {(on ? "открыто" : "закрыто")} ({NurMarketKassa.AvaloniaHost.Services.ScreenProfile.Current(this)}).", "UI");
        if (on)
        {
            TakeSectionSnapshot();
            return;
        }
        if (_activeSection is { } section && !section.Window.IsVisible && !_navDrawerClosingForNav)
        {
            SyncSectionBounds();
            section.Window.Show(this);
        }
        ClearSectionSnapshot();
    }

    private bool _navDrawerClosingForNav;

    /// <summary>Выбор пункта (из ShowSection): меню закрывается, окно нужного раздела покажет сам ShowSection.</summary>
    private void CloseNavDrawerForNavigation()
    {
        if (!_navDrawerOn)
            return;
        _navPeek = false;
        _navDrawerClosingForNav = true;
        try
        {
            ApplySidebarLayout();
        }
        finally
        {
            _navDrawerClosingForNav = false;
        }
    }

    /// <summary>Нажатие мимо меню, Esc: закрыть и вернуть раздел.</summary>
    private bool CloseNavDrawer()
    {
        if (!_navDrawerOn)
            return false;
        _navPeek = false;
        ApplySidebarLayout();
        return true;
    }

    /// <summary>2026-11-29: «»» вверху тёмной колонки на экране выдвижного меню — значок ☰ «Меню»; в режиме касания цель 44 (как в кассе, TouchFit).</summary>
    private void ApplyExpandButtonLook()
    {
        var drawer = NavDrawer;
        if (ExpandNavButton.Content is Path icon && this.TryFindResource(drawer ? "BurgerIcon" : "ExpandNavIcon", out var data) && data is Geometry geometry)
            icon.Data = geometry;
        var touch = NurMarketKassa.AvaloniaHost.Services.ScreenProfile.Current(this).IsTouchMode;
        ExpandNavButton.Height = touch ? NurMarketKassa.AvaloniaHost.Services.ScreenProfile.TouchTarget : 40;
        var tip = drawer
            ? Tr.T("Меню: пункты группы (закрыть — нажатие мимо меню или Esc)", "Меню: топтун пункттары (жабуу — менюнун сыртына басуу же Esc)",
                "Menu: items of the group (close — tap outside the menu or Esc)", "Menü: grubun öğeleri (kapatmak için menünün dışına dokunun veya Esc)",
                "Menyu: guruh bandlari (yopish — menyudan tashqariga bosish yoki Esc)")
            : Tr.T("Развернуть колонку пунктов", "Пункттар тилкесин ачуу", "Expand the items column", "Öğe sütununu genişlet", "Bandlar ustunini yoyish");
        ToolTip.SetTip(ExpandNavButton, tip);
        AutomationProperties.SetName(ExpandNavButton, tip);
    }

    private string? _railDensity;
    private bool _railDensityPending;

    /// <summary>2026-11-01: во сколько раз сейчас увеличено/уменьшено всё окно («Масштаб интерфейса», UiScaleHelper). Размеры
    /// элементов (Bounds) — в точках макета; размер окна и положение встроенного раздела на экране — в реальных точках.</summary>
    private double _shellScale = 1.0;

    /// <summary>2026-11-01, жалоба владельца (ThinkPad): «Масштаб интерфейса» не действовал на программу владельца — окно не имело
    /// LayoutTransformControl (его были только у кассы и у окна настроек). Масштаб = min(выбор владельца, что помещается на экран;
    /// не мельче 80 % «под экран»). «Родной» размер макета 1180×640: на 1366×768, 1280×720 и 1920×1080 при 125–150 % масштаб остаётся
    /// 100 % (там меню подстраивается плотностью, см. ApplyRailDensity), мельче — уменьшается. Ползунок (50–200 %) действует сразу.</summary>
    internal void RefreshUiScale() =>
        // 2026-11-28 (Tovi TQ8 1024×768): «родная» ширина 1180 → 980 (ScreenClasses.OwnerDesignWidth) — на экране 1024 масштаб 100 %, а не 90 %.
        // 2026-11-29 (решение владельца «масштаб 100 % вместо 90 %»): «под экран» программа владельца не уменьшается (пол 100 %) — на 1024×768 при 125 %, 768×1024 и 1280×1024 при 125 %
        // место даёт выдвижное меню (NavDrawer). Сохранённый выбор «Масштаба интерфейса» не трогается и действует как раньше (80–90 % — значит 80–90 %).
        NurMarketKassa.AvaloniaHost.Services.UiScaleHelper.Apply(UiScaleTransform, NurMarketKassa.AvaloniaHost.Services.ScreenClasses.OwnerDesignWidth, NurMarketKassa.AvaloniaHost.Services.ScreenClasses.OwnerDesignHeight,
            NurMarketKassa.AvaloniaHost.Services.UiScaleHelper.OwnerFitFloor);

    /// <summary>UiScaleHelper применил масштаб (сам или после смены экрана/DPI): пересчитать всё, что зависит от размера.</summary>
    private void OnShellScaleApplied(LayoutTransformControl root, double scale)
    {
        if (!ReferenceEquals(root, UiScaleTransform) || Math.Abs(scale - _shellScale) < 0.001)
            return;
        _shellScale = scale;
        foreach (var section in _sections)
            ApplySectionScale(section.Window);
        Dispatcher.UIThread.Post(() =>
        {
            OnShellSizeChangedForNav();
            SyncSectionBounds();
        }, DispatcherPriority.Loaded);
    }

    private const string SectionScaleName = "OwnerSectionScale";

    /// <summary>2026-11-01, ThinkPad: «Масштаб интерфейса» должен действовать и на разделы (Склад, Продажи, Клиенты, Финансы…) — это
    /// отдельные встроенные окна. Не правя десятки окон, при встраивании (PrepareEmbeddedWindow) их содержимое оборачивается в общий
    /// LayoutTransformControl с тем же масштабом, что у окна владельца. Окно раздела имеет реальный размер области × масштаб
    /// (SyncSectionBounds), содержимое получает ровно область в точках макета. Окно, у которого содержимое не Control, не трогаем.</summary>
    private static void WrapSectionForScale(Window window)
    {
        if (OperatingSystem.IsAndroid() || window.Content is not Control content || content is LayoutTransformControl { Name: SectionScaleName })
            return;
        window.Content = null;
        // 2026-11-11 (видео «у.mp4»): обёртка явно растягивается на всё окно раздела — не центрируется и не сжимается по желаемому размеру содержимого.
        // 2026-11-11 (живая проверка Склада, Д-1/Д-3 и «пульсация» у.mp4): LayoutTransformControl раскладывает ребёнка по его ЖЕЛАЕМОМУ размеру в обеих осях, как только желаемая высота или ширина
        // не меньше места (ему хватает, чтобы желаемая высота вкладки превысила окно) — тогда блок вкладок встаёт по центру и по ширине вкладки с активным содержимым («прыгает» вбок, сужается).
        // SectionFitHost сообщает обёртке желаемый размер не больше выданного места — раскладка по желаемому размеру больше не включается.
        window.Content = new LayoutTransformControl { Name = SectionScaleName, Child = new SectionFitHost { Child = content }, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
    }

    private void ApplySectionScale(Window window)
    {
        if (window.Content is not LayoutTransformControl { Name: SectionScaleName } wrap)
            return;
        wrap.LayoutTransform = Math.Abs(_shellScale - 1.0) < 0.001 ? null : new ScaleTransform(_shellScale, _shellScale);
    }

    /// <summary>2026-11-01: подключение масштаба (из конструктора): ползунок «Масштаб интерфейса» применяется сразу, пока его тянут.</summary>
    private void AttachUiScale()
    {
        Action preferenceChanged = RefreshUiScale; // сразу, в потоке интерфейса: подпись в настройках читает уже применённый масштаб
        NurMarketKassa.AvaloniaHost.Services.UiScaleHelper.ScaleApplied += OnShellScaleApplied;
        NurMarketKassa.AvaloniaHost.Services.UiScaleHelper.PreferenceChanged += preferenceChanged;
        Closed += (_, _) =>
        {
            NurMarketKassa.AvaloniaHost.Services.UiScaleHelper.ScaleApplied -= OnShellScaleApplied;
            NurMarketKassa.AvaloniaHost.Services.UiScaleHelper.PreferenceChanged -= preferenceChanged;
        };
        NavRail.SizeChanged += (_, _) => ApplyRailDensity();
        RefreshUiScale();
        // 2026-11-11 (жалоба «частое сворачивание — программа наполовину, кривые кнопки»): после разворачивания (серия сворачиваний —
        // один раз, через 150 мс) — перерисовка окна, раскладка меню по настоящей ширине и раздел ровно на своё место.
        NurMarketKassa.AvaloniaHost.Services.WindowRestoreGuard.Attach(this, OnShellRestored);
    }

    /// <summary>2026-11-11: окно развёрнуто из свёрнутого и размер уже настоящий (WindowRestoreGuard).</summary>
    private void OnShellRestored()
    {
        UpdateWindowChrome();
        OnShellSizeChangedForNav();
        SyncSectionBounds();
        // 2026-11-12 (аудит Д-16): ещё один подбор плотности меню после того, как раскладка устоялась (первый шёл по размеру колонки в момент разворачивания).
        Dispatcher.UIThread.Post(ApplyRailDensity, DispatcherPriority.Background);
    }

    /// <summary>2026-10-18, ревью О2: при 1366×768 и масштабе 125 % окно ~580 точек в высоту — «Управление» и «Помощь» уходили
    /// под низ тёмной колонки. Ниже 720 точек колонка плотнее (меньше отступы, логотип меньше), ниже 620 — только значки
    /// (подпись — во всплывающей подсказке, для диктора — AutomationProperties.Name, он задан всегда). Прокрутка — запасной вариант.
    /// 2026-11-01 (ThinkPad): пороги по высоте окна не учитывали «»» вверху, перенос подписей и масштаб — внизу «Помощь/Тема/Вид/Выйти»
    /// налезали друг на друга. Теперь плотность подбирается по ИЗМЕРЕННОЙ высоте: от обычной к более плотной (обычная → плотная →
    /// «tight» → только значки → без логотипа; профиль остаётся всегда) берётся первая, при которой логотип, группы и нижний блок помещаются
    /// в колонку. Если не помещается и последняя ступень — группы прокручиваются, а верх и низ остаются на месте.</summary>
    private void ApplyRailDensity()
    {
        if (_railDensityPending)
            return;
        _railDensityPending = true;
        // После разметки: измерение нужно на готовых размерах колонки.
        Dispatcher.UIThread.Post(() =>
        {
            _railDensityPending = false;
            try
            {
                ApplyRailDensityCore();
            }
            catch (Exception ex)
            {
                PosLogger.Log($"Owner app: плотность меню не подобрана: {ex.Message}", "WARNING");
            }
        }, DispatcherPriority.Loaded);
    }

    private static readonly string[] RailDensities = { "normal", "dense", "tight", "icons", "micro" };

    /// <summary>2026-12-07 (волна B, аудит 06.12 п. 6): в сенсорной теме подписи под значками не пропадают — последняя ступень «microLabels» (без логотипа, подписи остаются);
    /// если и так не помещается — группы прокручиваются (запасной вариант), а не теряют подписи.</summary>
    private static readonly string[] RailDensitiesTouch = { "normal", "dense", "tight", "microLabels" };

    /// <summary>Сенсорная тема: высота элемента темы ≥ 48 («Сенсорная» и свои темы на её основе) — как ReceiveTouchMin в «Приёме товара»; признак берётся из ресурсов, а не из настроек, чтобы совпадать с тем, что видит кассир.</summary>
    private bool TouchThemeSelected =>
        this.TryFindResource("AppControlHeight", ActualThemeVariant, out var h) && h is double height && height >= 48;

    private void ApplyRailDensityCore()
    {
        if (_phoneLayout)
        {
            SetRailDensity("normal");
            return;
        }
        var available = NavRail.Bounds.Height;
        var width = NavRail.Bounds.Width;
        if (available <= 0 || width <= 0)
        {
            // Колонка не показана (старый вид, бургер закрыт) или ещё не размечена — прежняя ступень, подсказки всё равно ставим.
            if (_railDensity == null)
                SetRailDensity("normal");
            return;
        }

        var ladder = TouchThemeSelected ? RailDensitiesTouch : RailDensities;
        var chosen = ladder[^1];
        foreach (var density in ladder)
        {
            SetRailDensity(density);
            // 2026-11-12 (аудит Д-16): без сброса кэш измерения мог вернуть высоту, посчитанную при ПРЕЖНЕЙ ступени, — после сворачивания выбиралась лишняя «только значки» (логотип 36→88, список 572→435).
            NavRailDock.InvalidateMeasure();
            NavRailDock.Measure(new Size(width, double.PositiveInfinity));
            if (NavRailDock.DesiredSize.Height <= available + 0.5)
            {
                chosen = density;
                break;
            }
        }
        if (_railDensity != chosen)
            SetRailDensity(chosen);
        // Измеряли с «бесконечной» высотой — пусть разметка заново измерит колонку по её настоящему размеру.
        NavRailDock.InvalidateMeasure();
        NavRailDock.InvalidateArrange();
    }

    private void SetRailDensity(string density)
    {
        if (density == _railDensity)
            return;
        _railDensity = density;
        var normal = density == "normal";
        var icons = density is "icons" or "micro";
        var micro = density is "micro" or "microLabels"; // 2026-12-07: «microLabels» — как «micro», но с подписями (сенсорная тема)
        NavRail.Classes.Set("dense", !normal);
        NavRail.Classes.Set("tight", density == "tight");
        NavRail.Classes.Set("iconsOnly", icons);
        RailPanel.Spacing = normal ? 4 : density == "dense" ? 3 : 1;
        LogoImage.Width = LogoImage.Height = normal ? 44 : 36;
        LogoImage.IsVisible = !micro;
        LogoGrid.Margin = normal ? new Thickness(0, 16, 0, 10) : new Thickness(0, 10, 0, 6);
        RailBottom.Margin = normal ? new Thickness(0, 6, 0, 14) : new Thickness(0, 4, 0, 8);
        AvatarBadge.Width = AvatarBadge.Height = normal ? 40 : 32;
        AvatarBadge.CornerRadius = new CornerRadius(normal ? 20 : 16);
        AvatarBadge.Margin = normal ? new Thickness(0, 6, 0, 0) : new Thickness(0, 2, 0, 0);
        // 2026-11-01, регрессия Р-8 (окно 1024×600): профиль («КБ») пропадал. Теперь он не скрывается ни на одной ступени — самая
        // плотная ступень убирает только логотип и сжимает отступы; если и так мало места, прокручиваются группы.
        AvatarBadge.IsVisible = true;
        if (micro)
        {
            LogoGrid.Margin = new Thickness(0, 4, 0, 4);
            RailBottom.Margin = new Thickness(0, 2, 0, 4);
            AvatarBadge.Margin = default;
        }
        // 2026-11-01: полное название группы — во всплывающей подсказке всегда (подпись теперь не переносится, а обрезается многоточием).
        foreach (var group in _navGroups)
        {
            if (group.Rail is { } rail)
                ToolTip.SetTip(rail, group.Title);
        }
        // У «Темы» и «Выйти» подсказка есть всегда (ApplyTexts); имя для диктора — тоже.
    }

    private void Collapse_Click(object? sender, RoutedEventArgs e)
    {
        // 2026-10-04, телефон: «««» в меню — закрыть меню на весь экран (OwnerShellWindow.Phone.cs).
        if (_phoneLayout)
        {
            SetPhoneMenu(false);
            return;
        }
        // 2026-10-18: в виде «Бургер ☰» «««» закрывает выехавшее меню.
        if (BurgerMenu)
        {
            SetBurgerOpen(false);
            return;
        }
        if (_navPeek || TabsMenu)
        {
            // Колонка была раскрыта нажатием на группу — просто свернуть обратно.
            // 2026-10-19: у «Вкладок» колонка — только поиск: ✕ закрывает её, настройку OwnerSidebarCollapsed не трогает.
            _navPeek = false;
        }
        else
        {
            var prefs = UserPreferences.Instance;
            prefs.OwnerSidebarCollapsed = true;
            prefs.SaveToDisk();
        }
        ApplySidebarLayout();
    }

    private void ExpandNav_Click(object? sender, RoutedEventArgs e)
    {
        var prefs = UserPreferences.Instance;
        if (prefs.OwnerSidebarCollapsed)
        {
            prefs.OwnerSidebarCollapsed = false;
            prefs.SaveToDisk();
        }
        // Свёрнута сама (до 1366 и открыт раздел) — раскрыть до выбора пункта.
        if (!NavItemsOpen)
            _navPeek = true;
        ApplySidebarLayout();
    }

    /// <summary>Нажатие на группу в тёмной колонке: показать её пункты (раздел не открывается).</summary>
    private void SelectNavGroup(string key)
    {
        // 2026-10-19, «Вкладки»: группа сразу открывает свою последнюю (или первую) вкладку (OwnerShellWindow.Tabs.cs).
        if (TabsMenu)
        {
            OpenTabsGroup(key);
            return;
        }
        if (!_phoneLayout)
        {
            // 2026-11-21: раскрытая колонка остаётся раскрытой (повторное нажатие на ту же группу её не сворачивает) — свернуть можно только «««».
            if (!NavItemsOpen)
                _navPeek = true;
        }
        _navGroup = key;
        _navFavoritesMode = false; // 2026-12-04: выбрана группа — показываем её пункты, а не «Избранное»
        if (!string.IsNullOrEmpty(NavSearchText.Text))
            NavSearchText.Text = "";
        ApplySidebarLayout();
        ApplyNavFilter();
    }

    private string? GroupOfKey(string key) => _navEntries.FirstOrDefault(x => x.Key == key)?.GroupKey;

    /// <summary>Группа появляется с первым видимым пунктом: подпись в колонке пунктов (видна при поиске) и кнопка в тёмной
    /// колонке. «Система» (выйти на рабочий стол) — без кнопки: «Выйти» внизу тёмной колонки, пункт находится поиском.</summary>
    private void AddNavGroup(string key, string title)
    {
        var caption = new TextBlock { Text = title, Classes = { "navCaption" }, IsVisible = false };
        // 2026-10-18: в старом виде над пунктами — заголовок группы, который её сворачивает (OwnerShellWindow.MenuStyle.cs).
        NavPanel.Children.Add(OldMenu ? OldNavGroupHeader(key, title) : caption);
        Button? rail = null;
        Ellipse? dot = null;
        if (key != "system")
        {
            var icon = new Path { Classes = { "railIcon" } };
            if (this.TryFindResource(NavGroupIconKey(key), out var resource) && resource is Geometry geometry)
                icon.Data = geometry;
            var stack = new StackPanel { Spacing = 3 };
            stack.Children.Add(icon);
            // 2026-12-23 (аудит владельца №7, п. 9): ky/tr/uz-подписи («Mahsulotlar», «Bosh sahifa») — две строки по пробелу и уменьшение целиком, без «…»
            stack.Children.Add(new Viewbox
            {
                Classes = { "railLabelFit" },
                Child = new TextBlock { Text = NurMarketKassa.Services.OwnerReportRules.RailLabelText(title), Classes = { "railLabel" } },
            });
            // Точка у значка: в группе есть счётчик (красная — просрочено) — видно и при свёрнутой колонке пунктов.
            dot = new Ellipse
            {
                Width = 8, Height = 8, IsVisible = false, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 0, 16, 0),
            };
            var content = new Panel();
            content.Children.Add(stack);
            content.Children.Add(dot);
            rail = new Button { Classes = { "railGroup" }, Content = content };
            AutomationProperties.SetName(rail, title);
            rail.Click += (_, _) => SelectNavGroup(key);
            RailPanel.Children.Add(rail);
        }
        _navGroups.Add(new NavGroup(key, title, rail, dot, caption));
    }

    /// <summary>Пункт колонки пунктов: подпись (переносится, не обрезается) и, у «Заказов с сайта» и «Проката», счётчик справа.</summary>
    private Button NavItemButton(string key, string text, out Border? badge)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(12, 10, 10, 10) };
        grid.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        badge = null;
        if (key is "siteorders" or "rentals")
        {
            var count = new NurMarketKassa.AvaloniaHost.Controls.ThemedText("NurFontMicro") { FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, Classes = { "num" } };
            badge = new Border { Child = count, IsVisible = false, IsHitTestVisible = false, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            SetNavBadgeTone(badge, urgent: false);
            Grid.SetColumn(badge, 1);
            grid.Children.Add(badge);
        }
        var content = new Panel();
        content.Children.Add(new Border { Classes = { "navBar" } });
        content.Children.Add(grid);
        var button = new Button { Content = content, Classes = { "nav" } };
        AutomationProperties.SetName(button, text);
        return button;
    }

    /// <summary>Счётчик у пункта: красный — просрочено, серо-синий (второстепенный текст темы) — ждёт внимания.</summary>
    private void SetNavBadgeTone(Border badge, bool urgent)
    {
        badge.Tag = urgent ? "urgent" : null;
        // 2026-10-18: старый вид — число на плашке (красной — просрочено, акцент — ждёт), как в выпуске 1.17.58.
        if (badge.Classes.Contains("navBadge"))
        {
            UseBrush(badge, Border.BackgroundProperty, urgent ? "BrushDangerFill" : "BrushAccent"); // 2026-11-01 (Д-05): белый на BrushDanger в тёмной 3,6:1 → DangerFill 4,8:1
            if (badge.Child is TextBlock pill)
            {
                if (urgent)
                    pill.Foreground = Brushes.White;
                else
                    UseBrush(pill, TextBlock.ForegroundProperty, "BrushAccentForeground");
            }
        }
        else if (badge.Child is TextBlock text)
            UseBrush(text, TextBlock.ForegroundProperty, urgent ? "BrushDanger" : "BrushTextMuted");
        UpdateRailDots();
    }

    /// <summary>Точки у групп тёмной колонки — по видимым счётчикам пунктов группы.</summary>
    private void UpdateRailDots()
    {
        foreach (var group in _navGroups)
        {
            if (group.Dot is not { } dot)
                continue;
            var badges = _navEntries
                .Where(x => x.GroupKey == group.Key)
                .Select(x => (x.Key == "siteorders" ? _siteOrdersBadge : x.Key == "rentals" ? _rentalsBadge : null))
                .Where(b => b is { IsVisible: true })
                .ToList();
            dot.IsVisible = badges.Count > 0;
            UseBrush(dot, Shape.FillProperty, badges.Any(b => Equals(b!.Tag, "urgent")) ? "BrushDanger" : "OwnerRailFg");
        }
        // 2026-10-19, «Вкладки»: числа у вкладок «Заказы с сайта» и «Прокат» — те же, что у пунктов.
        UpdateTabsBar();
    }

    // ------------------------------------------------------------------ цвета тёмной колонки

    private string? _railBrushKey;
    private bool _railBrushPending;

    private void QueueRailBrushes()
    {
        if (_railBrushPending)
            return;
        _railBrushPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _railBrushPending = false;
            ApplyRailBrushes();
        }, DispatcherPriority.Background);
    }

    private Color ThemeColor(string key, string fallback) =>
        Application.Current?.TryFindResource(key, ActualThemeVariant, out var value) == true && value is ISolidColorBrush brush
            ? brush.Color
            : Color.Parse(fallback);

    /// <summary>Цвета тёмной колонки из темы, без своих цветов у каждой темы: светлые темы — цвет текста темы (#0B2A3C у
    /// NurMarket, тёмно-синий у «Классической»), тёмные — темнее фона окна. Выбранная группа — акцент темы на 16 % заливке,
    /// а если акцент на колонке плохо читается (контраст меньше 3:1) — сплошной акцент с его цветом текста.</summary>
    private void ApplyRailBrushes()
    {
        var text = ThemeColor("BrushText", "#0B2A3C");
        var window = ThemeColor("BrushWindow", "#111827");
        var accent = ThemeColor("BrushAccent", "#FFD600");
        var accentFg = ThemeColor("BrushAccentForeground", "#0B2A3C");

        var bg = Luminance(text) < 0.3 ? text : Mix(window, Colors.Black, 0.3);
        if (Luminance(bg) > 0.08)
            bg = Mix(bg, Colors.Black, 0.5);
        bg = Color.FromRgb(bg.R, bg.G, bg.B);
        var fg = Mix(Colors.White, bg, 0.78);
        Color activeBg, activeFg;
        // 2026-10-18, ревью О2: контраст — против заливки выбранной группы (16 % акцента поверх колонки) и с порогом 4,5:1
        // (подпись 10,5 — мелкий текст).
        if (ContrastRatio(accent, Mix(accent, bg, 0.16)) >= 4.5)
        {
            activeBg = Color.FromArgb(0x29, accent.R, accent.G, accent.B);
            activeFg = accent;
        }
        else
        {
            activeBg = accent;
            activeFg = accentFg;
        }

        // 2026-10-18, вид «Бургер ☰»: затемнение под выехавшим меню — в тёмной теме чёрное плотнее, в светлой — тёмно-синее.
        var scrim = Luminance(window) < 0.2 ? Color.FromArgb(0xA6, 0, 0, 0) : Color.FromArgb(0x73, 0x0B, 0x1A, 0x26);
        var key = $"{bg}|{fg}|{activeBg}|{activeFg}|{scrim}";
        if (key == _railBrushKey)
            return;
        _railBrushKey = key;
        Resources["OwnerRailBg"] = new SolidColorBrush(bg);
        Resources["OwnerRailFg"] = new SolidColorBrush(fg);
        Resources["OwnerRailHoverBg"] = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
        Resources["OwnerRailHoverFg"] = new SolidColorBrush(Colors.White);
        Resources["OwnerRailActiveBg"] = new SolidColorBrush(activeBg);
        Resources["OwnerRailActiveFg"] = new SolidColorBrush(activeFg);
        Resources["OwnerRailAvatarBg"] = new SolidColorBrush(Colors.White);
        Resources["OwnerRailAvatarFg"] = new SolidColorBrush(bg);
        Resources["OwnerScrim"] = new SolidColorBrush(scrim);
    }

    private static Color Mix(Color a, Color b, double share) => Color.FromRgb(
        (byte)Math.Round(a.R * share + b.R * (1 - share)),
        (byte)Math.Round(a.G * share + b.G * (1 - share)),
        (byte)Math.Round(a.B * share + b.B * (1 - share)));

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    private static double ContrastRatio(Color a, Color b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }
}

/// <summary>2026-11-11: содержимое раздела внутри обёртки масштаба (<see cref="OwnerShellWindow"/>.WrapSectionForScale): желаемый размер не больше выданного (по обеим осям),
/// ребёнок раскладывается на выданное место и перед раскладкой измеряется заново по нему.
/// 2026-11-12 (аудит Л-14): раньше содержимое, которое не помещалось (1024×600 при масштабе 110 %: «Склад → Приёмка» шире области), молча обрезалось —
/// кнопки справа и снизу были недостижимы. Теперь внутри лежит ScrollViewer (полосы — только когда не помещается): ребёнка меряют по выданному месту, а если ему нужно больше
/// (минимальные ширины и высоты), он раскладывается на нужный размер и прокручивается. Когда места хватает — всё как раньше (на всё место, без полос).
/// Свойство Child — содержимое раздела (скрывает Decorator.Child, где теперь лежит ScrollViewer).</summary>
public sealed class SectionFitHost : Avalonia.Controls.Decorator
{
    private readonly OverflowFill _fill = new();

    public SectionFitHost()
    {
        ClipToBounds = true;
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = _fill,
        };
        _fill.Scroll = scroll;
        base.Child = scroll;
    }

    /// <summary>Содержимое раздела.</summary>
    public new Control? Child
    {
        get => _fill.Child;
        set => _fill.Child = value;
    }

    protected override Avalonia.Size MeasureOverride(Avalonia.Size availableSize)
    {
        if (base.Child is not Control scroll)
            return default;
        _fill.Viewport = availableSize;
        scroll.Measure(availableSize);
        return new Avalonia.Size(Math.Min(scroll.DesiredSize.Width, availableSize.Width), Math.Min(scroll.DesiredSize.Height, availableSize.Height));
    }

    protected override Avalonia.Size ArrangeOverride(Avalonia.Size finalSize)
    {
        base.Child?.Arrange(new Avalonia.Rect(finalSize));
        return finalSize;
    }

    /// <summary>Внутренность ScrollViewer: ребёнок мерится по размеру области (а не по бесконечному), раскладывается на максимум из нужного и выданного.</summary>
    private sealed class OverflowFill : Avalonia.Controls.Decorator
    {
        private Avalonia.Size _viewport = new(double.PositiveInfinity, double.PositiveInfinity);

        /// <summary>Свой ScrollViewer (для ширины вертикальной полосы).</summary>
        public ScrollViewer? Scroll { get; set; }

        private double _narrowWidth = double.NaN;
        private bool _overflowed;

        /// <summary>2026-12-23 (аудит владельца №5, п. 1): в сенсорном режиме вертикальная полоса всегда видна и занимает 12 px (AllowAutoHide=False).
        /// Раздел, который прокручивается по высоте, мерился на всю ширину — и вдобавок появлялась горизонтальная прокрутка на эти 12 px
        /// («Продажи и финансы» 1024×640: нужно 940, есть 928). Возвращает ширину, которую полоса отнимает, или 0, если она лежит поверх содержимого.</summary>
        private double ReservedVerticalBar()
        {
            if (Scroll is not { AllowAutoHide: false } sv)
                return 0;
            var bar = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(sv)
                .OfType<Avalonia.Controls.Primitives.ScrollBar>()
                .FirstOrDefault(b => b.TemplatedParent == sv && b.Orientation == Orientation.Vertical);
            return bar is null ? 0 : Math.Max(bar.MinWidth, bar.Bounds.Width);
        }

        // 2026-11-19: при смене области ребёнок обязан измеряться заново — раньше свойство было простым и кэш измерения Avalonia (то же ограничение — пропуск) оставлял раскладку по прежней, большей области:
        // раздел «Весы» на окне 1024 держал ширину 1270 и вкладки уходили за правый край (ScalesOwnerFullSet 1024×600).
        public Avalonia.Size Viewport
        {
            get => _viewport;
            set
            {
                if (_viewport == value)
                    return;
                _viewport = value;
                InvalidateMeasure();
            }
        }

        protected override Avalonia.Size MeasureOverride(Avalonia.Size availableSize)
        {
            if (Child is null)
                return default;
            // 2026-12-23: в сенсорном режиме вертикальная полоса занимает место — если раздел не помещается по высоте, мерим его уже на ширину полосы
            // (иначе лишняя горизонтальная прокрутка на 12 px). Решение «узко/широко» помнится с прошлого замера: двойной замер в каждом проходе
            // (сначала широко, потом узко) гонял раскладку по кругу, Avalonia отбрасывала «зациклившиеся» элементы и подпись плитки оставалась старой высоты.
            var bar = double.IsInfinity(Viewport.Width) ? 0 : ReservedVerticalBar();
            Avalonia.Size MeasureAt(bool narrow)
            {
                var size = narrow ? new Avalonia.Size(Math.Max(0, Viewport.Width - bar), Viewport.Height) : Viewport;
                _narrowWidth = narrow ? size.Width : double.NaN;
                Child.Measure(size);
                var m = Child.DesiredSize;
                // 2026-11-13: DesiredSize в Avalonia обрезается до выданного места, а минимальные ширина/высота ребёнка срабатывают только при раскладке (и тогда он
                // вставал по центру с отрицательным смещением); поэтому нужный размер = максимум из желаемого и MinWidth/MinHeight — полосы прокрутки появляются по-настоящему
                if (Child is Avalonia.Layout.Layoutable layoutable)
                    m = new Avalonia.Size(Math.Max(m.Width, layoutable.MinWidth), Math.Max(m.Height, layoutable.MinHeight));
                return m;
            }
            var narrowNow = bar > 0 && _overflowed;
            var d = MeasureAt(narrowNow);
            var overflow = bar > 0 && d.Height > Viewport.Height + 0.5 && d.Width <= Viewport.Width + 0.5;
            if (bar > 0 && overflow != narrowNow)
            {
                _overflowed = overflow;
                d = MeasureAt(overflow);
            }
            // не больше «бесконечности»: если область не конечна (измерение без предела), берём желаемый размер как есть
            return new Avalonia.Size(d.Width, d.Height);
        }

        protected override Avalonia.Size ArrangeOverride(Avalonia.Size finalSize)
        {
            if (Child is null)
                return finalSize;
            // 2026-11-19: при масштабе 0,9 Viewport (из Measure) и finalSize (после округления раскладки) расходятся на ~1 px (1304,0000000000002 и 1305).
            // Перемер ребёнка по такому «дрожащему» размеру менял его желаемую высоту (плитки склада 95 ↔ 89), и это бесконечно инвалидировало Measure:
            // 10 проходов раскладки без Arrange, KpiTileGrid.Bounds = 0. Расхождение < 2 px — мерим по тому же Viewport, что и в Measure; заметно другой размер — по finalSize.
            static bool Near(double a, double b) => !double.IsInfinity(a) && !double.IsInfinity(b) && Math.Abs(a - b) < 2;
            // 2026-12-23: мерили уже на ширину полосы, а полоса в этом проходе ещё не показана (finalSize шире) — мерим и раскладываем по той же узкой ширине, без скачка 940 ↔ 928
            if (!double.IsNaN(_narrowWidth) && finalSize.Width > _narrowWidth && Near(finalSize.Width, Viewport.Width))
                finalSize = new Avalonia.Size(_narrowWidth, finalSize.Height);
            Child.Measure(Near(finalSize.Width, Viewport.Width) && Near(finalSize.Height, Viewport.Height) ? Viewport : finalSize);
            Child.Arrange(new Avalonia.Rect(finalSize));
            return finalSize;
        }
    }
}
