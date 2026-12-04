using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using NurMarketKassa.AvaloniaHost.Services;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NurMarketKassa.AvaloniaHost.Views.Main.Controls;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts;

/// <summary>Общая основа раскладок кассы (2026-09-28): «Табличная», «Карточки», «Минимал», «Профи».
///
/// Раскладка — только вид. Каталог, чек, оплата, смена и сканер — те же ViewModel, что у обычной
/// кассы (MainWindowViewModel.Catalog / Basket / SideMenu), бизнес-логика не копируется. Здесь —
/// то, что у всех раскладок одинаково:
/// • клавиатура каталога (<see cref="ICatalogKeyboardSurface"/>): окно кассы через неё двигает
///   рамку по плиткам стрелками, добавляет товар по Num +, убавляет по Num −, открывает поиск;
/// • кнопки меню «Ещё», у которых нет команды во ViewModel (копия чека, списание);
/// • «Наличные» / «Безнал» — то же «Оплатить», только окно оплаты открывается сразу на нужном способе.
///
/// Сканер раскладке не нужен: код ловит само окно кассы (IBarcodeInputService), пока фокус не
/// в текстовом поле, — поэтому никакое поле раскладки не забирает фокус при показе.</summary>
public class KassaLayoutBase : UserControl, ICatalogKeyboardSurface
{
    private readonly List<ListBox> _productLists = new();

    protected MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    /// <summary>Поле поиска товара раскладки (Ctrl+F, Esc его очищает — имя "ProductSearchBox").</summary>
    protected TextBox? SearchBox { get; set; }

    /// <summary>Подключает список плиток к клавиатуре кассы. Вызывать после InitializeComponent.</summary>
    protected void RegisterProductList(ListBox listBox)
    {
        _productLists.Add(listBox);
        CatalogKeyboardNavigation.Attach(listBox, () => Vm?.Catalog);
    }

    private ListBox? VisibleProductList => _productLists.FirstOrDefault(l => l.IsEffectivelyVisible);

    /// <summary>2026-10-19, К1 (доработка по снимку «Карточек»: справа пустая полоса ~110 px): плитки списка — на всю
    /// ширину ряда, как в «Классике» (CatalogPanelView.FitTilesToRowDesktop). Ширина плитки — ресурс LxTileWidth этой
    /// раскладки (разметка: Width="{DynamicResource LxTileWidth}"); столбцов — с округлением вверх от желаемой
    /// ширины, но плитка не уже 85 % желаемой и не уже 140. Только вид: список, команды и клавиатура прежние.</summary>
    protected void FitTilesToRow(ListBox listBox, double preferredWidth, double slotMargin)
    {
        Resources["LxTileWidth"] = preferredWidth;
        void Fit()
        {
            var scroller = listBox.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            var available = (scroller is { Viewport.Width: > 1 } ? scroller.Viewport.Width : listBox.Bounds.Width) - 2;
            if (available < preferredWidth + slotMargin)
                return;
            var minWidth = Math.Max(140, preferredWidth * 0.85);
            var columns = Math.Max(1, (int)Math.Ceiling(available / (preferredWidth + slotMargin)));
            while (columns > 1 && available / columns - slotMargin < minWidth)
                columns--;
            var width = Math.Floor(available / columns - slotMargin);
            if (Resources.TryGetValue("LxTileWidth", out var old) && old is double w && Math.Abs(w - width) < 0.5)
                return;
            Resources["LxTileWidth"] = width;
        }
        listBox.SizeChanged += (_, _) => Dispatcher.UIThread.Post(Fit, DispatcherPriority.Background);
    }

    public bool TryEnterCatalogNavigation()
    {
        if (!IsEffectivelyVisible || Vm?.Catalog is not { } catalog || VisibleProductList is not { } list)
            return false;
        return CatalogKeyboardNavigation.TryEnter(catalog, list);
    }

    public CatalogProductTileVm? HighlightedProduct =>
        CatalogKeyboardNavigation.GetHighlightedProduct(this, _productLists.ToArray());

    public bool TryAddHighlightedProduct()
    {
        if (Vm?.Catalog is not { } catalog || HighlightedProduct is not { } product)
            return false;
        if (catalog.SelectProductCommand.CanExecute(product))
            catalog.SelectProductCommand.Execute(product);
        return true;
    }

    public void FocusProductSearch()
    {
        if (SearchBox is null)
            return;
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    public bool ContainsFocus(Control? focused) =>
        _productLists.Any(list => CatalogKeyboardNavigation.IsWithin(focused, list));

    // ------------------------------------------------------------------ подсветка добавленной строки чека

    private System.Collections.ObjectModel.ObservableCollection<CartLineItemVm>? _hookedLines;

    protected KassaLayoutBase()
    {
        DataContextChanged += (_, _) => HookLines();
        AttachedToVisualTree += (_, _) => HookLines();
        DetachedFromVisualTree += (_, _) => UnhookLines();
        // 2026-11-28 (моноблок Tovi TQ8 1024×768): вид кассы узнаёт о тесном экране по своей фактической ширине/высоте — классы "lx-narrow" (ширина ≤ 1100)
        // и "lx-short" (высота ≤ 680). Настройки вида и темы не трогаются; стили видов (LayoutStyles и сами виды) по этим классам делают колонки уже, текст мельче.
        SizeChanged += (_, e) => UpdateNarrowClasses(e.NewSize);
        // 2026-11-28 (адаптация экранов): общий профиль экрана (ScreenProfile) — классы lx-square / lx-tall-square / lx-portrait / lx-tiny / lx-touch / lx-stacked / lx-tabs
        // и компоновка «каталог | чек» (рядом, друг над другом, вкладками). «lx-narrow» и «lx-short» по-прежнему ставит UpdateNarrowClasses (тюнинг 1024×768 не меняется).
        ScreenProfile.Track(this, OnScreenProfile, setClasses: false);
        // Компоновка зависит от окна целиком: окно сменило размер, а классы вида прежние — всё равно сверить.
        SizeChanged += (_, _) =>
        {
            if (Profile is { } p && TopLevel.GetTopLevel(this) is { ClientSize.Width: > 0 } top && ScreenProfile.Of(top).Arrangement != p.Arrangement)
                OnScreenProfile(ScreenProfile.Current(this));
        };
    }

    /// <summary>2026-11-28: текущий профиль экрана вида (ширина/высота — сам вид, форма — монитор окна).</summary>
    protected ScreenProfile? Profile { get; private set; }

    private void OnScreenProfile(ScreenProfile profile)
    {
        // Компоновка «каталог | чек» — по окну целиком (как «Классика»): вид без шапки окна на книжном 768×1024 ниже 1000 и ушёл бы во вкладки.
        if (TopLevel.GetTopLevel(this) is { ClientSize.Width: > 0 } top)
            profile = profile with { Arrangement = ScreenProfile.Of(top).Arrangement };
        Profile = profile;
        var want = profile.CssClasses;
        foreach (var c in ScreenProfile.AllClasses)
            if (c != "lx-narrow")
                Classes.Set(c, want.Contains(c));
        ApplySplit();
        Dispatcher.UIThread.Post(() => ApplyVerticalReserve(profile), DispatcherPriority.Loaded);
        OnProfileChanged(profile);
    }

    private readonly Dictionary<Button, double> _payMinHeight = new();

    /// <summary>2026-11-28: квадратный монитор с запасом высоты (1280×1024, 1280×960, 1152×864) — «Оплатить» вида выше (76): высота экрана используется под главную
    /// кнопку, а строки чека и так растягиваются. На других экранах — высота из разметки (запомненная).</summary>
    private void ApplyVerticalReserve(ScreenProfile profile)
    {
        if (Vm?.Basket?.PayCommand is not { } pay)
            return;
        foreach (var b in this.GetVisualDescendants().OfType<Button>().Where(b => ReferenceEquals(b.Command, pay) && !b.Classes.Contains("main-primary")))
        {
            if (!_payMinHeight.ContainsKey(b))
                _payMinHeight[b] = b.MinHeight;
            b.MinHeight = profile.IsTallSquare ? Math.Max(_payMinHeight[b], 76) : _payMinHeight[b];
        }
    }

    /// <summary>Вид узнал новый профиль экрана (после классов и компоновки).</summary>
    protected virtual void OnProfileChanged(ScreenProfile profile)
    {
    }

    private LayoutSplit? _split;

    /// <summary>2026-11-28: вид сообщает свою главную сетку «каталог | чек» — на книжном экране панели встают друг над другом, на узком (≤ 800) и низком книжном —
    /// вкладками с «Оплатить» и суммой в строке вкладок (см. <see cref="LayoutSplit"/>). На горизонтальном экране сетка — в точности как в разметке.</summary>
    protected void RegisterSplit(Grid grid, Control first, Control second, Func<string> firstLabel, Func<string> secondLabel, bool payInFirst = false, double firstRatio = 0.85)
    {
        _split = LayoutSplit.TryCreate(this, grid, first, second, firstLabel, secondLabel, payInFirst, firstRatio);
        ApplySplit();
    }

    /// <summary>Строка ресурса (5 языков) или запасной текст.</summary>
    protected string ResText(string key, string fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var v) && v is string s ? s : fallback;

    /// <summary>Главная сетка вида — «рядом», как в разметке (или вид её не сообщал).</summary>
    protected bool IsSplitHorizontal => _split is null || _split.Applied == ScreenArrangement.Horizontal;

    private void ApplySplit()
    {
        if (_split is null || Profile is not { } p)
            return;
        var was = _split.Applied;
        _split.Apply(p.Arrangement);
        if (was != ScreenArrangement.Horizontal && _split.Applied == ScreenArrangement.Horizontal)
            OnNarrowChanged(Classes.Contains("lx-narrow"), Classes.Contains("lx-short")); // вернули колонки разметки — тесный тюнинг заново
    }

    /// <summary>Только для тестов и журнала: применённая компоновка вида.</summary>
    public ScreenArrangement SplitArrangement => _split?.Applied ?? ScreenArrangement.Horizontal;

    /// <summary>Граница тесного вида: моноблок 1024×768 и ниже (совпадает с TouchFit.SmallMaxWidth).</summary>
    public const double NarrowWidth = 1100;
    public const double ShortHeight = 680;

    private void UpdateNarrowClasses(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0)
            return;
        // Запас 24 против мигания на границе при изменении размера окна на несколько точек.
        var narrow = Classes.Contains("lx-narrow") ? size.Width < NarrowWidth + 24 : size.Width <= NarrowWidth;
        var shortScreen = Classes.Contains("lx-short") ? size.Height < ShortHeight + 24 : size.Height <= ShortHeight;
        if (Classes.Contains("lx-narrow") != narrow)
            Classes.Set("lx-narrow", narrow);
        if (Classes.Contains("lx-short") != shortScreen)
            Classes.Set("lx-short", shortScreen);
        OnNarrowChanged(narrow, shortScreen);
    }

    /// <summary>Вид узнал, что окно стало тесным (или снова широким): переопределяют виды, которым мало стилей.</summary>
    protected virtual void OnNarrowChanged(bool narrow, bool shortScreen)
    {
    }

    private void HookLines()
    {
        UnhookLines();
        _hookedLines = Vm?.Basket?.Lines;
        if (_hookedLines is not null)
            _hookedLines.CollectionChanged += OnBasketLinesChanged;
    }

    private void UnhookLines()
    {
        if (_hookedLines is not null)
            _hookedLines.CollectionChanged -= OnBasketLinesChanged;
        _hookedLines = null;
    }

    private static readonly string[] CartRowClasses = { "cd-line", "mn-line", "pr-line", "tb-row", "sk-line" }; // 2026-12-04: + «Простая касса»

    /// <summary>2026-11-06: В6 Д4-06 — только что добавленную строку чека (новая позиция сверху) подсвечиваем на 0,7 с цветом
    /// BrushAccentSoft и прокручиваем к ней: при скане подряд видно, что товар пробился и какой. Как в основном виде
    /// (BasketPanelView.OnLinesChanged). Фон строки в этих видах задан только стилем, поэтому местное значение потом просто снимаем.</summary>
    private void OnBasketLinesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Add || e.NewStartingIndex != 0
            || e.NewItems is not { Count: > 0 } || e.NewItems[0] is not CartLineItemVm added)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            var row = this.GetVisualDescendants().OfType<Border>()
                .FirstOrDefault(b => ReferenceEquals(b.DataContext, added) && CartRowClasses.Any(c => b.Classes.Contains(c)));
            if (row is null)
                return;
            row.BringIntoView();
            if (this.TryFindResource("BrushAccentSoft", ActualThemeVariant, out var res) && res is Avalonia.Media.IBrush brush)
            {
                row.Background = brush;
                DispatcherTimer.RunOnce(() => row.ClearValue(Border.BackgroundProperty), TimeSpan.FromMilliseconds(700));
            }
        }, DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------ общие кнопки

    protected void PrintLastReceipt_Click(object? sender, RoutedEventArgs e) =>
        _ = BasketExtraActions.PrintLastReceiptAsync(sender as Control, Vm?.Basket);

    protected void WriteOff_Click(object? sender, RoutedEventArgs e) =>
        _ = BasketExtraActions.WriteOffAsync(this, Vm?.Basket);

    protected void Rental_Click(object? sender, RoutedEventArgs e) =>
        BasketExtraActions.Rental(Vm?.Basket);

    /// <summary>2026-11-12 (КТ2): «Списки к школе» — только в сфере «Канцтовары» (пункт скрыт привязкой ShowSchoolLists).</summary>
    protected void SchoolLists_Click(object? sender, RoutedEventArgs e) =>
        _ = NurMarketKassa.AvaloniaHost.Views.Dialogs.SchoolListLauncher.OpenAsync(this, Vm?.Basket);

    /// <summary>2026-11-12 (КТ3): «Счёт из этого чека» — только в сфере «Канцтовары».</summary>
    protected void InvoiceFromReceipt_Click(object? sender, RoutedEventArgs e) =>
        NurMarketKassa.AvaloniaHost.Views.InvoiceFromReceipt.Open(this, Vm?.Basket);

    /// <summary>Количество в строке чека применяется и при уходе из поля, не только по Enter —
    /// кассир часто сразу жмёт «Оплатить» (то же, что BasketPanelView в «Классике», 2026-09-28).</summary>
    protected void QuantityInput_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: NurMarketKassa.ViewModels.Main.CartLineItemVm line }
            && line.SetQuantityCommand?.CanExecute(line) == true)
            line.SetQuantityCommand.Execute(line);
    }

    /// <summary>2026-11-06: В6 Д4-04 — удаление строки чека двумя нажатиями («Удалить?» на 3 с), как в основном виде.</summary>
    protected void CartDelete_Click(object? sender, RoutedEventArgs e) => LayoutCartDelete.OnClick(sender);

    protected void PayCash_Click(object? sender, RoutedEventArgs e) => PayWith("cash");

    protected void PayCashless_Click(object? sender, RoutedEventArgs e) => PayWith("transfer");

    private void PayWith(string method)
    {
        if (Vm?.Basket is not { } basket || !basket.PayCommand.CanExecute(null))
            return;
        basket.PreferredPaymentMethod = method;
        basket.PayCommand.Execute(null);
    }

    /// <summary>2026-10-20, проверка фильтров: «Фильтр» есть и в раскладках (было только в «Классике») — то же окно; число на
    /// кнопке — сколько условий включено (Catalog.ActiveFilterCount), «✕» — сбросить.</summary>
    protected void OpenFilter_Click(object? sender, RoutedEventArgs e)
    {
        if (Vm?.Catalog is { } catalog)
            CatalogPanelView.OpenFilterFor(catalog, this);
    }

    protected void ResetFilter_Click(object? sender, RoutedEventArgs e) => Vm?.Catalog?.ResetAdvancedFilter();

    /// <summary>Вкладка каталога (Все / Весовые / Штучные / …) по номеру из Tag кнопки.</summary>
    protected void CatalogTab_Click(object? sender, RoutedEventArgs e)
    {
        if (Vm?.Catalog is { } catalog && sender is Control { Tag: string tag } && int.TryParse(tag, out var index))
            catalog.SelectedTabIndex = index;
    }
}
