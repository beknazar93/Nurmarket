using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Views.Controls;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>Что окну «Мясной отдел» нужно загрузить: период, каталог, «мясные» категории и право видеть закупку.</summary>
public sealed record MeatLoadRequest(DateTime From, DateTime To, IReadOnlyList<MeatProductInfo> Products, IReadOnlyCollection<string> Categories, bool CanSeePurchase);

/// <summary>Зависимости окна «Мясной отдел» — всё, что снаружи окна (настройки модуля, права, загрузка, окно наборов), подставляется. В программе — настоящие (<see cref="MeatCounterWindow.Open"/>), в проверках — подставные.</summary>
/// <param name="ModuleOn">Модуль «Мясной отдел» подключён. Нет — окно только объясняет, как подключить, цифр нет.</param>
/// <param name="CanSeePurchase">Есть право видеть закупочные цены. Нет — закупка, себестоимость и прибыль скрыты.</param>
/// <param name="OpenSets">Окно «Наборы» кассовой части модуля; null — не подключено.</param>
/// <param name="ListSets">Список наборов для вкладки «Наборы» (название и число товаров); null — список не показывается. Обновляется, когда наборы записаны (<see cref="MeatSets.Changed"/>).</param>
/// <param name="LoadCarcassReport">2026-12-22: вкладка «По тушам» (туши с частями за период); null — вкладки нет.</param>
/// <param name="LoadCarcassDays">2026-12-22: «По дням» вкладки «По тушам» (с, по, номера туш, право видеть закупку, прогресс «N из M» — 2026-12-23); null — блока «По дням» нет.</param>
public sealed record MeatCounterOptions(
    Func<bool> ModuleOn,
    Func<bool> CanSeePurchase,
    IMeatSettingsStore Settings,
    Func<IReadOnlyList<MeatProductInfo>> Catalog,
    Func<MeatLoadRequest, CancellationToken, Task<MeatReportInput>> Load,
    Func<DateTime> Today,
    Action<Window>? OpenSets,
    MeatCarcassUi? Carcass = null,
    Func<IReadOnlyList<MeatSetSummary>>? ListSets = null,
    Func<DateTime, DateTime, CancellationToken, Task<MeatCarcassReportInput>>? LoadCarcassReport = null,
    Func<DateTime, DateTime, IReadOnlyCollection<string>, bool, IProgress<(int Done, int Total)>?, CancellationToken, Task<MeatCarcassDays>>? LoadCarcassDays = null);

/// <summary>2026-12-20: строка списка наборов на вкладке «Наборы» — название и число товаров (только чтение).</summary>
public sealed record MeatSetSummary(string Name, int ProductCount);

/// <summary>2026-12-20 (ответ Умара 19.12): что окну нужно, чтобы закрывать и удалять туши. Не задано (null) — кнопок нет вообще. Всё снаружи подставляется, как и остальное в <see cref="MeatCounterOptions"/>.</summary>
/// <param name="CanManage">Есть право закрывать и удалять туши (владелец, админ или can_edit_purchase_documents). Нет — кнопок нет.</param>
/// <param name="Online">Есть связь с сервером. Нет — кнопки есть, но неактивны, с подсказкой «Нужна связь с сервером».</param>
/// <param name="Close">Закрыть тушу: id, списать остаток (write_off_rest).</param>
/// <param name="Delete">Удалить тушу.</param>
/// <param name="RefreshList">Перечитать список туш для выбора в чеке (ServerCarcasses.RefreshAsync). null — не нужно.</param>
/// <param name="OpenRevision">Открыть «Склад → Ревизия»; false — не получилось. null — кнопки «Открыть ревизию» нет.</param>
/// <param name="Ask">Вопрос с двумя кнопками (владелец окна, заголовок, текст, подпись «да», подпись «нет», опасное действие); null — настоящее окно подтверждения.</param>
/// <param name="Tell">Сообщение об ошибке (владелец окна, заголовок, текст); null — настоящее окно сообщения.</param>
public sealed record MeatCarcassUi(
    Func<bool> CanManage,
    Func<bool> Online,
    Func<string, bool, CancellationToken, Task<MeatCarcassOutcome>> Close,
    Func<string, CancellationToken, Task<MeatCarcassOutcome>> Delete,
    Func<Task>? RefreshList = null,
    Func<bool>? OpenRevision = null,
    Func<Window, string, string, string, string?, bool, Task<bool>>? Ask = null,
    Func<Window, string, string, Task>? Tell = null);

/// <summary>
/// 2026-12-20 (ТЗ «Мясной отдел», М4/М5, решение владельца «делай модуль через оркестр»): окно «Мясной отдел» программы владельца — три вкладки.
/// «Отчёт» — период (Сегодня / Вчера / Неделя / Месяц / Свой), блок «Мясо» (продано кг, чеков, средний чек, остаток кг и по себестоимости), «Что продаётся лучше», блок «Туши» (цифры сервера как есть) и схема разделки выбранной туши.
/// «Наборы» — список наборов (название, число товаров) и вход в их редактор. «Настройки» — какие категории «мясные» (с предложением, но без молчаливого выбора), кнопки суммы для окна взвешивания и показ полосы «Окупаемость» в кассе.
/// Закупка, себестоимость и прибыль — только с правом видеть закупку. Размеры шрифтов — из шкалы темы (ThemedText), цвета и радиусы — токены темы; широкие ряды переносятся (WrapPanel), окно листается вниз, вбок не листается.
/// </summary>
public sealed partial class MeatCounterWindow : Window, IOwnerSectionReload
{
    private readonly MeatCounterOptions _o;
    private readonly CancellationTokenSource _closing = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _reportTab = new();
    private readonly TabItem _setsTab = new();
    private readonly TabItem _settingsTab = new();
    private readonly TabItem _carcassTab = new();

    /// <summary>2026-12-26: стиль вкладок «ownerTabs» (как в SalesWindow.axaml) — 13 pt, SemiBold, отступы 14×8; невыбранная — BrushTextSoft.</summary>
    internal static Styles OwnerTabsStyle()
    {
        var item = new Style(x => x.OfType<TabControl>().Class("ownerTabs").Descendant().OfType<TabItem>());
        item.Setters.Add(new Setter(TemplatedControl.FontSizeProperty, 13d));
        item.Setters.Add(new Setter(TemplatedControl.FontWeightProperty, FontWeight.SemiBold));
        item.Setters.Add(new Setter(TemplatedControl.PaddingProperty, new Avalonia.Thickness(14, 8)));
        item.Setters.Add(new Setter(Layoutable.MarginProperty, new Avalonia.Thickness(0, 0, 6, 0)));
        item.Setters.Add(new Setter(TemplatedControl.ForegroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("BrushTextSoft")));
        var hot = new Style(x => x.OfType<TabControl>().Class("ownerTabs").Descendant().OfType<TabItem>().Class(":selected"));
        hot.Setters.Add(new Setter(TemplatedControl.ForegroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("BrushText")));
        var over = new Style(x => x.OfType<TabControl>().Class("ownerTabs").Descendant().OfType<TabItem>().Class(":pointerover"));
        over.Setters.Add(new Setter(TemplatedControl.ForegroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("BrushText")));
        return new Styles { item, over, hot };
    }

    /// <summary>Для проверок: текст/состояние можно найти по этим вкладкам.</summary>
    public int SelectedTab
    {
        get => _tabs.SelectedIndex;
        set => _tabs.SelectedIndex = value;
    }

    public MeatCounterWindow(MeatCounterOptions options)
    {
        _o = options;
        Title = Tr.T("Мясной отдел", "Эт бөлүмү", "Meat counter", "Et reyonu", "Go'sht bo'limi");
        // 2026-12-20: было 1100×720 — шире и выше рабочей области экрана 1024×768; теперь 960×660 и при показе окно ещё подгоняется под рабочую область своего экрана (FitToScreen).
        Width = 960;
        Height = 660;
        MinWidth = 720;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("BrushWindowBackdrop"));
        EscapeKey.Attach(this);
        Closed += (_, _) =>
        {
            _closing.Cancel();
            _loadCts?.Cancel();
            _cLoadCts?.Cancel();
            _animTimer?.Stop();
        };

        if (!_o.ModuleOn())
        {
            Content = BuildLocked();
            return;
        }

        _reportTab.Header = Tr.T("Отчёт", "Отчёт", "Report", "Rapor", "Hisobot");
        _setsTab.Header = Tr.T("Наборы", "Топтомдор", "Sets", "Setler", "To'plamlar");
        _settingsTab.Header = Tr.T("Настройки", "Жөндөөлөр", "Settings", "Ayarlar", "Sozlamalar");
        foreach (var tab in new[] { _reportTab, _setsTab, _settingsTab })
            tab.MinHeight = 48;
        // 2026-12-26 (живая проверка): вкладки были крупными тонкими вкладками Fluent по умолчанию — теперь как вкладки остальных разделов владельца (ownerTabs в «Продажах»/«Финансах»):
        //   13 pt, полужирные, приглушённый цвет у невыбранных.
        _tabs.Classes.Add("ownerTabs");
        _tabs.Styles.Add(OwnerTabsStyle());
        _reportTab.Content = Scroll(BuildReport());
        _setsTab.Content = Scroll(BuildSets());
        _settingsTab.Content = Scroll(BuildSettings());
        _tabs.Items.Add(_reportTab);
        _tabs.Items.Add(_setsTab);
        _tabs.Items.Add(_settingsTab);
        // 2026-12-22 (ТЗ «Туши по описанию владельца», п. 9): вкладка «По тушам» — последней, чтобы номера прежних вкладок не сдвинулись
        if (_o.LoadCarcassReport is not null)
        {
            _carcassTab.Header = Tr.T("По тушам", "Союштар боюнча", "By carcass", "Karkaslara göre", "Tushalar bo'yicha");
            _carcassTab.MinHeight = 48;
            _carcassTab.Content = Scroll(BuildCarcassReport());
            _tabs.Items.Add(_carcassTab);
            _tabs.SelectionChanged += async (_, _) =>
            {
                if (ReferenceEquals(_tabs.SelectedItem, _carcassTab) && !_cLoadedOnce)
                    await LoadCarcassReportAsync().ConfigureAwait(true);
            };
        }

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(20, 14, 20, 12) };
        var head = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 0, 8) };
        head.Children.Add(Strong(new ThemedText("NurFontTitle") { Text = Title, TextWrapping = TextWrapping.Wrap }));
        head.Children.Add(Soft(new ThemedText("NurFontCaption")
        {
            TextWrapping = TextWrapping.Wrap,
            Text = Tr.T("Сколько мяса продано и осталось, что продаётся лучше, сколько дали туши и куда ушёл вес при разделке.",
                "Канча эт сатылды жана калды, эмне жакшы сатылат, союштар канча берди жана союуда салмак кайда кетти.",
                "How much meat was sold and is left, what sells best, what the carcasses yielded and where the weight went when cutting.",
                "Ne kadar et satıldı ve kaldı, en çok ne satılıyor, karkaslar ne kadar verdi ve parçalamada ağırlık nereye gitti.",
                "Qancha go'sht sotildi va qoldi, nima yaxshi sotiladi, tushalar qancha berdi va bo'laklashda og'irlik qayoqqa ketdi."),
        }));
        root.Children.Add(head);
        Grid.SetRow(_tabs, 1);
        root.Children.Add(_tabs);
        Content = root;

        Opened += async (_, _) =>
        {
            FitToScreen();
            await LoadAsync().ConfigureAwait(true);
        };
    }

    /// <summary>2026-12-20: окно не больше рабочей области своего экрана (в DIP: пиксели области делим на масштаб Windows) — на 1024×768 (и 125 % масштабе) оно целиком на экране. Экран неизвестен — размер не трогаем.</summary>
    private void FitToScreen()
    {
        try
        {
            var screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
            if (screen is null)
                return;
            var scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
            var maxW = screen.WorkingArea.Width / scale - 24;
            var maxH = screen.WorkingArea.Height / scale - 60;
            if (maxW < 320 || maxH < 240)
                return;
            MinWidth = Math.Min(MinWidth, maxW);
            MinHeight = Math.Min(MinHeight, maxH);
            Width = Math.Min(Width, maxW);
            Height = Math.Min(Height, maxH);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"«Мясной отдел»: размер окна по экрану не подогнан ({ex.GetType().Name}).", "WARNING");
        }
    }

    // ------------------------------------------------------------------ общая разметка

    private static ScrollViewer Scroll(Control content) => new()
    {
        Content = content,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
    };

    private static T Soft<T>(T c) where T : TextBlock
    {
        c.Bind(TextBlock.ForegroundProperty, c.GetResourceObservable("BrushTextSoft"));
        return c;
    }

    private static T Strong<T>(T c) where T : TextBlock
    {
        c.FontWeight = FontWeight.Bold;
        c.Bind(TextBlock.ForegroundProperty, c.GetResourceObservable("BrushText"));
        return c;
    }

    private static ThemedText Body(string text)
    {
        var t = new ThemedText("NurFontBody") { Text = text, TextWrapping = TextWrapping.Wrap };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("BrushText"));
        return t;
    }

    private static void PanelLook(Border b)
    {
        b.Bind(Border.BackgroundProperty, b.GetResourceObservable("BrushPanel"));
        b.Bind(Border.BorderBrushProperty, b.GetResourceObservable("BrushBorder"));
        b.Bind(Border.CornerRadiusProperty, b.GetResourceObservable("NurRadiusCard"));
        b.BorderThickness = new Thickness(1);
    }

    /// <summary>Карточка раздела: заголовок и содержимое.</summary>
    private static Border Card(string title, Control body, string? hint = null)
    {
        var box = new StackPanel { Spacing = 8 };
        box.Children.Add(Strong(new ThemedText("NurFontSubtitle") { Text = title, TextWrapping = TextWrapping.Wrap }));
        if (hint is not null)
            box.Children.Add(Soft(new ThemedText("NurFontCaption") { Text = hint, TextWrapping = TextWrapping.Wrap }));
        box.Children.Add(body);
        var card = new Border { Padding = new Thickness(14, 12), Child = box };
        PanelLook(card);
        return card;
    }

    private static Button ActionButton(string text, bool primary)
    {
        var b = new Button { Content = text, MinHeight = 48, Padding = new Thickness(16, 0), VerticalContentAlignment = VerticalAlignment.Center };
        b.Classes.Add(primary ? "sec-primary" : "sec-outline");
        return b;
    }

    /// <summary>Подписанная ячейка (подпись мелко, значение — основным шрифтом); ряды таких ячеек лежат в WrapPanel и на узком окне переносятся.</summary>
    private static StackPanel Cell(string caption, string value, double minWidth = 150)
    {
        var cell = new StackPanel { Spacing = 1, MinWidth = minWidth, Margin = new Thickness(0, 0, 16, 8) };
        cell.Children.Add(Soft(new ThemedText("NurFontCaption") { Text = caption, TextWrapping = TextWrapping.Wrap }));
        cell.Children.Add(Body(value));
        return cell;
    }

    private Control BuildLocked()
    {
        var box = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 560, Margin = new Thickness(24) };
        box.Children.Add(Strong(new ThemedText("NurFontTitle") { Text = Title, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center }));
        var note = Soft(new ThemedText("NurFontBody")
        {
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Text = Tr.T("Модуль «Мясной отдел» не подключён. Подключите его в Маркетплейсе — здесь появятся отчёт по мясу, наборы и настройки кнопок суммы и веса.",
                "«Эт бөлүмү» модулу кошулган эмес. Аны Маркетплейстен кошсоңуз — бул жерде эт боюнча отчёт, топтомдор жана сумма менен салмактын баскычтарынын жөндөөлөрү пайда болот.",
                "The “Meat counter” module is not connected. Connect it in the Marketplace — the meat report, sets and the sum and weight button settings will appear here.",
                "«Et reyonu» modülü bağlı değil. Pazar yerinden bağlayın — et raporu, setler ve tutar ile ağırlık düğmesi ayarları burada görünecek.",
                "«Go'sht bo'limi» moduli ulanmagan. Uni Marketpleysdan ulang — bu yerda go'sht hisoboti, to'plamlar va summa hamda vazn tugmalari sozlamalari paydo bo'ladi."),
        });
        note.Name = "LockedNote";
        box.Children.Add(note);
        // 2026-12-24 (проверка малых экранов): экран без модуля только объяснял «подключите в Маркетплейсе» — без кнопки владелец искал Маркетплейс в меню сам.
        // Кнопка открывает Маркетплейс сразу на карточке «Мясной отдел» (в программе владельца; права — как у пункта меню).
        var connect = ActionButton(Tr.T("Открыть в Маркетплейсе", "Маркетплейсте ачуу", "Open in Marketplace", "Pazar yerinde aç", "Marketpleysda ochish"), primary: true);
        connect.Name = "LockedConnect";
        connect.HorizontalAlignment = HorizontalAlignment.Center;
        connect.Click += (_, _) =>
        {
            var shell = (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows.OfType<OwnerShellWindow>().FirstOrDefault();
            if (shell is null)
                return;
            shell.OpenMarketplaceItem(NurMarketKassa.AvaloniaHost.Services.MarketplaceFeatureCards.MeatCounter);
        };
        box.Children.Add(connect);
        return Scroll(box);
    }

    // ------------------------------------------------------------------ открытие

    /// <summary>Открыть окно (одно на программу). Меню владельца показывает пункт только при <c>MeatCounterFeature.IsAvailable</c>.</summary>
    public static void Open(Window? owner, MeatCounterOptions options)
    {
        const string key = "MeatCounterWindow";
        if (WindowSingleton.TryActivate(key))
            return;
        var window = new MeatCounterWindow(options);
#if !NURANDROID
        if (owner is not null && ModalWindowManager.IsOpenModal(owner))
            ModalWindowManager.Track(window);
#endif
        if (owner != null)
            window.Show(owner);
        else
            window.Show();
        WindowSingleton.Register(key, window);
    }
}
