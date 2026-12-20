// 2026-12-18 (волна 2 аудита): вынесено из MainWindow.axaml.cs без изменений — раскладка окна: режимы, масштаб, шапка, обои, портрет и режим телефона, разделитель колонок
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Converters;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.AvaloniaHost.Views.Main.Controls;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Models;
using NurMarketKassa.Services;
using ApiThrottle = NurMarketKassa.Services.Api.ApiThrottle; // 2026-10-30: «Сервер занят» (429), общий щит запросов
using NurMarketKassa.Services.Hardware;
using NurMarketKassa.Ui.Shared;
using NurMarketKassa.ViewModels.Main;
using NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir;

public partial class MainWindow
{
    /// <summary>Раскладка главного экрана кассы (Настройки → Экран → "Макет", см.
    /// UserPreferences.MainLayoutMode) — "standard" (обычная, каталог+корзина) или "onec"
    /// (альтернативная, в стиле 1С "Рабочее место кассира"). Шапка и боковое меню общие для
    /// обеих раскладок и не участвуют в переключении. Вызывается при загрузке окна и заново из
    /// ScreenSettingsView сразу при выборе макета — см. App.ApplyMainLayoutMode.</summary>
    internal void RefreshLayoutMode()
    {
        // 2026-09-28: раскладок стало шесть (см. KassaLayouts). «Классика» и «1С» объявлены в
        // разметке окна, остальные создаются здесь при выборе и живут, пока выбраны.
        // 2026-12-04: «Простая касса» включается отдельной настройкой поверх выбранного вида (после выключения он вернётся).
        var simple = SimpleKassaOn;
        var mode = simple ? SimpleKassaLayoutId : KassaLayouts.Normalize(UserPreferences.Instance.MainLayoutMode);
        var isOneC = mode == KassaLayouts.OneC;
        var isAlternative = simple || KassaLayouts.IsAlternative(mode);

        if (!isAlternative)
        {
            _altLayout = null;
            _altLayoutId = "";
        }
        else if (_altLayout is null || _altLayoutId != mode)
        {
            _altLayout = simple ? new SimpleKassaView() : KassaLayouts.CreateView(mode);
            _altLayoutId = mode;
            if (_altLayout is not null)
                _altLayout.DataContext = _viewModel;
        }

        if (!ReferenceEquals(AltLayoutHost.Content, _altLayout))
            AltLayoutHost.Content = _altLayout;

        MainContentGrid.IsVisible = !isOneC && !isAlternative;
        if (isOneC && OneCLayout.Children.Count == 0)
            OneCLayout.Children.Add(new OneCLayoutView()); // 2026-12-10: вид «1С» создаётся при первом показе (раньше строился в разметке окна при каждом запуске)
        OneCLayout.IsVisible = isOneC;
        AltLayoutHost.IsVisible = isAlternative && _altLayout is not null;
        (_altLayout as SimpleKassaView)?.Rebuild(); // 2026-12-04: набор кнопок могли изменить в настройках
        RefreshSimpleKassaMenuItem();

        // Раскладку переключили на ходу — фокус мог остаться в спрятанной, возвращаем его сканеру.
        // При первом показе окна (и повторном выборе той же раскладки) фокус не трогаем — как раньше.
        // «1С» ставит фокус в своё поле сканера сама.
        var switched = _shownLayoutMode is not null && _shownLayoutMode != mode;
        _shownLayoutMode = mode;
        if (switched && !isOneC)
            Dispatcher.UIThread.Post(RestoreScannerFocus, DispatcherPriority.Background);

        // 2026-10-04: компактный вид и его масштаб есть только у «Классики» — при смене вида
        // кассы пересчитываем масштаб (см. RefreshUiScale).
        if (switched)
            RefreshUiScale();
    }

    private Control? _altLayout;
    private string? _shownLayoutMode;

    /// <summary>Масштаб интерфейса кассы (Настройки → Экран → "Масштаб", 50–200%, см.
    /// UserPreferences.UiScalePercent) — через LayoutTransformControl.LayoutTransform, а НЕ
    /// голый RenderTransform на самом Grid: LayoutTransformControl пересчитывает и раскладку,
    /// и hit-testing под новым масштабом, поэтому клики попадают туда, куда реально указывает
    /// курсор на увеличенном/уменьшённом интерфейсе. Вызывается при загрузке окна и заново из
    /// PosSettingsWindow/ScreenSettingsView сразу при перетаскивании ползунка и после
    /// "Сохранить" — см. MainWindowHostBridge.Window.</summary>
    internal void RefreshUiScale()
    {
        // 2026-10-04, редизайн под маленькие экраны и сенсорные моноблоки: у «Классики» есть
        // компактный вид (класс "compact" у окна — стили в MainWindow, CatalogPanelView и
        // BasketPanelView). Он включается сам, когда обычный вид не помещается на экран, и масштаб
        // тогда считается от компактного размера 1000×660 — на 1024×768 и 1366×768 касса остаётся
        // в 100% вместо 78–84%, кнопки не мельчают. Остальные виды кассы под компактный размер не
        // рассчитаны — у них всё по-прежнему (1280×840, без класса).
        if (SimpleKassaOn)
        {
            // 2026-12-04: «Простая касса» рассчитана на 1000×660 — на 1024×768 остаётся в 100 %, кнопки не мельчают.
            UiScaleHelper.Apply(UiScaleTransform, CompactDesignWidth, CompactDesignHeight);
            SetCompactLayout(false);
        }
        else if (KassaLayouts.Normalize(UserPreferences.Instance.MainLayoutMode) == KassaLayouts.Standard)
        {
            UiScaleHelper.ApplyAdaptive(UiScaleTransform, 1280, 840,
                new UiScaleHelper.CompactLayoutPolicy(CompactDesignWidth, CompactDesignHeight, SetCompactLayout));
        }
        else
        {
            UiScaleHelper.Apply(UiScaleTransform, 1280, 840);
            SetCompactLayout(false);
        }
    }

    /// <summary>2026-10-04: «родной» размер компактного вида «Классики» — помещается на 1024×768
    /// (рабочая область 1024×728 минус запас UiScaleHelper) без уменьшения.</summary>
    private const double CompactDesignWidth = 1000;
    private const double CompactDesignHeight = 660;

    /// <summary>2026-10-23 (аудит, круг 5): в окне 1024 при большом экране "compact" не включался (он — по рабочей области), и
    /// «Касса: N сом» обрезалась. Класс окна "headernarrow" — по ширине шапки: включается при &lt; 1250, выключается при &gt;= 1270 (на стенде полная шапка со статусом целиком помещается с ~1255)
    /// (зазор — чтобы не мигало на границе). Прячет подписи кнопок, «Экран/Тема/Горячие» (они в «⋯») и режим сети.</summary>
    /// <summary>2026-10-30: минимумы колонок каталога (470) и чека (490) — не больше того, что помещается в окне: если места меньше 968, обе
    /// сужаются пропорционально (каталог не уже 200, чек не уже 260); внутри панелей остаётся прокрутка. Только для широкого (не вертикального и не телефонного) вида.</summary>
    private void FitColumnMinimums()
    {
        if (_portraitLayout || _phoneMode)
            return;
        var width = MainContentGrid.Bounds.Width;
        if (width <= 0)
            return;
        var catalogMin = this.FindResource("CatalogMinimumWidth") is double c ? c : 470;
        var cartMin = this.FindResource("CartMinimumWidth") is double k ? k : 490;
        var room = width - 8;
        if (catalogMin + cartMin > room)
        {
            var ratio = room / (catalogMin + cartMin);
            catalogMin = Math.Max(200, Math.Floor(catalogMin * ratio));
            cartMin = Math.Max(260, Math.Floor(room - catalogMin));
        }
        if (Math.Abs(CatalogColumn.MinWidth - catalogMin) > 0.5)
            CatalogColumn.MinWidth = catalogMin;
        if (Math.Abs(CartColumn.MinWidth - cartMin) > 0.5)
            CartColumn.MinWidth = cartMin;
    }

    /// <summary>2026-11-01 (Д-07): низкое окно (&lt; 640, с запасом 20 против мигания на границе) — класс "shortscreen".</summary>
    private void UpdateShortScreen()
    {
        var h = Bounds.Height;
        if (h <= 0)
            return;
        // 2026-12-10 (аудит Android, п. 6.2): на Android-терминале и альбомном планшете (каталог и чек рядом; Sunmi T2 Mini 1366×768 и FHD — окно ≈ 700 после системных панелей)
        // чек делится высотой с блоком кнопок — порог 800: плотный чек и на 1280×720 точек видно больше строк. Это ещё и не даёт классу мигать от экранной клавиатуры
        // (она ниже порога и так, класс остаётся включённым). Телефон и вкладки — как были (640).
        var limit = DeviceForm.AndroidLayout && !DeviceForm.HandheldUsesTabs(h > Bounds.Width) ? 800.0 : 640.0; // 2026-12-11: AndroidLayout — и в снимках UI-тестов
        var shortScreen = Classes.Contains("shortscreen") ? h < limit + 20 : h < limit;
        if (Classes.Contains("shortscreen") != shortScreen)
            Classes.Set("shortscreen", shortScreen);
    }

    private double _headerOverflowAt;
    private double _headerTinyAt;

    /// <summary>2026-10-30: ширина, которую шапке нужно в обычном виде (сумма желаемых размеров трёх блоков и отступы).</summary>
    private double HeaderContentWidth()
    {
        if (KassaHeaderBar.Child is not Grid grid)
            return 0;
        double sum = KassaHeaderBar.Padding.Left + KassaHeaderBar.Padding.Right;
        foreach (var child in grid.Children)
            sum += child.IsVisible ? child.DesiredSize.Width : 0;
        return sum;
    }

    private void UpdateHeaderNarrow()
    {
        var width = KassaHeaderBar.Bounds.Width;
        if (width <= 0)
            return;
        var narrow = Classes.Contains("headernarrow") ? width < 1270 : width < 1250;
        // 2026-10-30, баг владельца («Закрыть смену» обрезана справа): если шапка в обычном виде не помещается в своей ширине
        // (содержимое шире окна при любой ширине ≥ 1250) — включаем узкий вид (значки без подписей, «⋯»); выключаем, когда ширина
        // заметно больше той, на которой не хватило места.
        var wasNarrow = Classes.Contains("headernarrow");
        if (!narrow && !wasNarrow && HeaderContentWidth() > width + 1)
        {
            narrow = true;
            _headerOverflowAt = width;
        }
        else if (wasNarrow && !narrow && _headerOverflowAt > 0 && width < _headerOverflowAt + 60)
            narrow = true;
        if (Classes.Contains("headernarrow") != narrow)
            Classes.Set("headernarrow", narrow);
        // 2026-10-30 (приёмка 1.17.65, блокер 1): и в узком виде шапка может не поместиться (1024 при 150 % Windows) — второй шаг:
        // «Открыть/Закрыть смену» только значком (подпись — в подсказке), класс окна "headertiny". Возврат — с запасом (подписи ~160 точек).
        var tiny = Classes.Contains("headertiny");
        if (!narrow)
            tiny = false;
        else if (!tiny && Classes.Contains("headernarrow") && HeaderContentWidth() > width + 1)
        {
            tiny = true;
            _headerTinyAt = width;
        }
        else if (tiny && width >= _headerTinyAt + 170)
            tiny = false;
        if (Classes.Contains("headertiny") != tiny)
            Classes.Set("headertiny", tiny);
    }

    /// <summary>2026-10-04: включает/выключает компактный вид (класс окна "compact").</summary>
    private void SetCompactLayout(bool compact)
    {
        if (Classes.Contains("compact") == compact)
            return;
        Classes.Set("compact", compact);
        PosLogger.Log(compact ? "Компактный вид кассы включён (маленький экран)." : "Обычный вид кассы.", "UI");
    }

    /// <summary>Обои экрана кассира (Настройки → Кастомизация) — читает UserPreferences и
    /// применяет живьём: размытие через Avalonia BlurEffect на самом Image (размывается только
    /// статичная картинка обоев, а не живой снимок окна — тот подход был отвергнут раньше в
    /// этой сессии как хрупкий, здесь речь о принципиально другом случае). Вызывается при
    /// старте окна и заново из PosSettingsWindow/SettingsView после "Сохранить" — см.
    /// MainWindowHostBridge.Window.</summary>
    internal void RefreshBackgroundWallpaper()
    {
        var prefs = UserPreferences.Instance;
        var hasRealWallpaper = prefs.ApplyBackgroundToCashierScreen && !string.IsNullOrWhiteSpace(prefs.BackgroundImagePath);

        // 2026-12-02 («Лёгкий интерфейс»): обои (картинка + заливка поверх) — самое дорогое в отрисовке слабого ПК; в режиме не показываются (настройка обоев сохраняется).
        if (hasRealWallpaper && !prefs.LowPerformanceMode)
        {
            var bitmap = AssetPathToBitmapConverter.Instance.Convert(
                prefs.BackgroundImagePath, typeof(Bitmap), null, System.Globalization.CultureInfo.InvariantCulture) as Bitmap;
            if (bitmap is not null)
            {
                GlassAmbientLayer.IsVisible = false;

                BackgroundWallpaperImage.Source = bitmap;
                BackgroundWallpaperImage.IsVisible = true;
                // x:Name на самом BlurEffect не порождает именованное поле (генератор именует
                // только Control'ы) — достаём его через Image.Effect. Radius 0 уже "без
                // размытия" сам по себе — умножитель переводит проценты (0–100) в пиксели
                // размытия (0–24px).
                // На слабых устройствах (LowPerformanceMode) BlurEffect рендерится программно
                // и заметно грузит CPU — картинка обоев остаётся, просто без размытия.
                if (BackgroundWallpaperImage.Effect is BlurEffect blurEffect)
                    // 2026-12-11 (слабые моноблоки): окно реально рисуется на ЦП (Программный режим или «Авто» упал в него) — размытие обоев на ЦП самое дорогое; настройка пользователя не меняется, радиус только не применяется.
                    blurEffect.Radius = prefs.LowPerformanceMode || RenderInfo.IsSoftwareRendering() == true ? 0 : prefs.BackgroundBlurPercent / 100.0 * 24.0;

                var tint = prefs.DarkTheme ? Colors.Black : Colors.White;
                var alpha = (byte)Math.Clamp(Math.Round(prefs.BackgroundOpacity * 255), 0, 255);
                BackgroundTintOverlay.Background = new SolidColorBrush(new Color(alpha, tint.R, tint.G, tint.B));
                BackgroundTintOverlay.IsVisible = true;
                return;
            }
        }

        BackgroundWallpaperImage.IsVisible = false;
        BackgroundTintOverlay.IsVisible = false;

        // Своего фото нет (или отключено) — на теме "Жидкое стекло" включаем имитацию: мягкие
        // цветные пятна за настоящим блюром (тот же BlurEffect, что и у обоев выше), чтобы
        // тема не выглядела как просто плоский градиент карточек, а хоть немного напоминала
        // ожидаемый эффект живого стекла, без реального снимка экрана позади диалогов.
        // На LowPerformanceMode отключаем — 4 постоянных BlurEffect (radius 90-100) заметно
        // грузят слабые GPU/CPU, для которых этот режим и включается.
        // 2026-12-11 (слабые моноблоки): при отрисовке на ЦП эти 4 размытия не включаем и без «Лёгкого интерфейса» (настройка пользователя остаётся как есть).
        GlassAmbientLayer.IsVisible = prefs.LiquidGlassEnabled && !prefs.LowPerformanceMode && RenderInfo.IsSoftwareRendering() != true && string.Equals(
            prefs.AccentTheme, "glass", System.StringComparison.OrdinalIgnoreCase);
    }

    private bool _portraitLayout;

    /// <summary>2026-10-04, владелец (Android): «сделай как у других Android-программ», «адаптацию под все
    /// экраны». Экран больше не закреплён горизонтально; на вертикальном (телефон) каталог и чек — друг под
    /// другом на всю ширину, разделитель тянется вверх-вниз. Колонки сетки не трогаются (их ширины — сохранённая
    /// пропорция для горизонтального экрана), каталог и чек только растягиваются на все три колонки.</summary>
    private void ApplyPortraitLayout()
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 0 || h <= 0)
            return;
        var portrait = h > w * 1.05;
        // 2026-10-04, редизайн: вертикально и невысоко — телефон (и планшет 7"): два экрана «Товары» / «Чек».
        // 2026-10-04, владелец: «раздели каталог и корзину для всех мобильных устройств» — на телефоне и планшете
        // (DeviceForm) два экрана в любом положении. Кассовый терминал — рядом или каталог над чеком, как было.
        // 2026-12-10: планшет/терминал в альбомной (экран ≥ 900×540 dp) — каталог и чек рядом (DeviceForm.HandheldUsesTabs); телефон и книжное положение — вкладки.
        var phone = DeviceForm.HandheldUsesTabs(portrait) || (portrait && h < PhoneModeMaxHeight)
                    // 2026-11-28 (адаптация экранов, ScreenProfile): и узкий горизонтальный экран (≤ 800, 12" 800×600) — каталог и чек рядом не помещаются, вкладки «Товары / Чек».
                    || NurMarketKassa.AvaloniaHost.Services.ScreenProfile.Compute(w, h, 0, 0, 1, false).Arrangement == NurMarketKassa.AvaloniaHost.Services.ScreenArrangement.Tabs;
        if (portrait == _portraitLayout && phone == _phoneMode)
            return;
        _portraitLayout = portrait;
        _phoneMode = phone;
        Classes.Set("portrait", portrait);
        Classes.Set("phone", phone);
        UpdateHeaderCash(); // 2026-12-07: на вертикальном телефоне сумма кассы не показывается
        PhoneModeBar.IsVisible = phone;
        CatalogGridSplitter.IsVisible = !phone;

        if (phone)
        {
            MainContentGrid.RowDefinitions = new RowDefinitions("Auto,*");
            CatalogColumn.MinWidth = 0;
            CartColumn.MinWidth = 0;
            Grid.SetRow(PhoneModeBar, 0);
            Grid.SetColumnSpan(PhoneModeBar, 3);
            Grid.SetRow(CatalogPanel, 1);
            Grid.SetColumn(CatalogPanel, 0);
            Grid.SetColumnSpan(CatalogPanel, 3);
            Grid.SetRow(CartPanelView, 1);
            Grid.SetColumn(CartPanelView, 0);
            Grid.SetColumnSpan(CartPanelView, 3);
            ApplyPhoneScreen();
            PosLogger.Log($"Экран {w:0}×{h:0}: телефон — экраны «Товары» и «Чек».", "UI");
            return;
        }
        ApplyPhoneScreen();

        if (portrait)
        {
            MainContentGrid.RowDefinitions = new RowDefinitions("1.1*,8,*");
            CatalogColumn.MinWidth = 0;
            CartColumn.MinWidth = 0;
        }
        else
        {
            MainContentGrid.RowDefinitions = new RowDefinitions();
            CatalogColumn.MinWidth = this.FindResource("CatalogMinimumWidth") is double catalogMin ? catalogMin : 470;
            CartColumn.MinWidth = this.FindResource("CartMinimumWidth") is double cartMin ? cartMin : 490;
            FitColumnMinimums();
        }

        Grid.SetRow(CatalogPanel, 0);
        Grid.SetColumn(CatalogPanel, 0);
        Grid.SetColumnSpan(CatalogPanel, portrait ? 3 : 1);

        Grid.SetRow(CatalogGridSplitter, portrait ? 1 : 0);
        Grid.SetColumn(CatalogGridSplitter, portrait ? 0 : 1);
        Grid.SetColumnSpan(CatalogGridSplitter, portrait ? 3 : 1);
        CatalogGridSplitter.ResizeDirection = portrait ? GridResizeDirection.Rows : GridResizeDirection.Columns;
        CatalogGridSplitter.Width = portrait ? double.NaN : 8;
        CatalogGridSplitter.MinWidth = portrait ? 0 : 8;
        CatalogGridSplitter.MaxWidth = portrait ? double.PositiveInfinity : 8;
        CatalogGridSplitter.Height = portrait ? 8 : double.NaN;

        Grid.SetRow(CartPanelView, portrait ? 2 : 0);
        Grid.SetColumn(CartPanelView, portrait ? 0 : 2);
        Grid.SetColumnSpan(CartPanelView, portrait ? 3 : 1);
        PosLogger.Log($"Экран {w:0}×{h:0}: {(portrait ? "вертикальная раскладка (каталог над чеком)" : "горизонтальная раскладка")}.", "UI");
    }

    /// <summary>Ниже этой высоты (точки вида) вертикальный экран — телефонный: каталог и чек по очереди.</summary>
    private const double PhoneModeMaxHeight = 1000;

    private bool _phoneMode;
    private bool _phoneShowsCart;
    private bool _phoneBasketWatched;

    /// <summary>2026-10-04, телефон: какой из двух экранов виден. Вне телефонного режима видны оба.</summary>
    private void ApplyPhoneScreen()
    {
        if (_phoneMode && !_phoneBasketWatched)
        {
            // Чек оплачен или очищен — обратно к товарам (как в мобильных кассах).
            _phoneBasketWatched = true;
            _viewModel.Basket.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(BasketPanelViewModel.IsEmpty))
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_phoneMode && _phoneShowsCart && _viewModel.Basket.IsEmpty)
                            ShowPhoneScreen(cart: false);
                    });
            };
        }
        var showCart = _phoneMode && _phoneShowsCart;
        // 2026-10-05, «приятный переход»: экран, который появляется, проявляется за 0,15 с.
        if (_phoneMode && showCart && !CartPanelView.IsVisible)
            FadeIn(CartPanelView);
        else if (_phoneMode && !showCart && !CatalogPanel.IsVisible)
            FadeIn(CatalogPanel);
        CatalogPanel.IsVisible = !showCart;
        CartPanelView.IsVisible = !_phoneMode || showCart;
        PhoneCatalogTab.IsChecked = !showCart;
        PhoneCartTab.IsChecked = showCart;
        PhonePayButton.IsVisible = !showCart;
    }

    private static void FadeIn(Control control)
    {
        control.Transitions ??= new Avalonia.Animation.Transitions
        {
            new Avalonia.Animation.DoubleTransition
            {
                Property = OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(150),
                Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
            },
        };
        control.Opacity = 0;
        Dispatcher.UIThread.Post(() => control.Opacity = 1, DispatcherPriority.Background);
    }

    private void ShowPhoneScreen(bool cart)
    {
        _phoneShowsCart = cart;
        ApplyPhoneScreen();
    }

    private void PhoneCatalogTab_Click(object? sender, RoutedEventArgs e) => ShowPhoneScreen(cart: false);

    private void PhoneCartTab_Click(object? sender, RoutedEventArgs e) => ShowPhoneScreen(cart: true);

    private void OnCatalogGridSplitterPointerReleased(object? sender, PointerReleasedEventArgs e) =>
        LogGridSplitterColumnsIfChanged();

    private void OnCatalogColumnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ColumnDefinition.WidthProperty)
            LogGridSplitterColumnsIfChanged();
    }

    private void OnCartColumnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ColumnDefinition.WidthProperty)
            LogGridSplitterColumnsIfChanged();
    }

    private void LogGridSplitterColumnsIfChanged()
    {
        var catalogWidth = Math.Round(CatalogColumn.Width.Value);
        var cartWidth = Math.Round(CartColumn.Width.Value);
        if (Math.Abs(catalogWidth - _lastLoggedCatalogWidth) < 1 &&
            Math.Abs(cartWidth - _lastLoggedCartWidth) < 1)
            return;

        _lastLoggedCatalogWidth = catalogWidth;
        _lastLoggedCartWidth = cartWidth;
        ScheduleApplicationStateSave();
    }
}
