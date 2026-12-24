using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.AvaloniaHost.Views.Main.Controls;

/// <summary>
/// 2026-12-20 (ТЗ «Мясной отдел», М1 и М3): тонкая область над каталогом кассы — плитки «Наборы» («Для плова», «Для супа») и строка «Окупаемость» по открытым тушам сервера.
/// Модуль выключен — ничего не видно (контрол сворачивается). Наборы: нажатие открывает окно набора (<see cref="MeatSetLauncher"/>). Окупаемость: «На складе: N кг · закуплено X · продано Y» и индикатор Y/X;
/// суммы закупки — только с правом видеть закупочные цены (без права — килограммы), нет данных сервера — строки нет. Кнопка «✕» прячет строку только до перезапуска кассы (2026-12-20: раньше она
/// прятала полосу для всей компании навсегда); постоянно скрывает владелец — <see cref="MeatCounterSettings.PaybackHidden"/> в настройках модуля.
/// Собран в коде: цвета и шрифты — токены темы; кнопки ≥ 48 px в сенсорном режиме, с мышью строка 32 px (2026-12-20: иначе полоса съедала ~110 px над каталогом). Работает с <see cref="BasketPanelViewModel"/> через дерево (DataContext каталога не нужен — набор кладёт в чек окно кассы).
/// </summary>
public sealed class MeatCounterStrip : UserControl
{
    private readonly StackPanel _root = new() { Spacing = 4 };
    private readonly Func<bool> _canSeePurchase;
    private DispatcherTimer? _timer;
    private DispatcherTimer? _salesTimer;

    // 2026-12-20: «✕» кассира прячет строку только в памяти до перезапуска кассы (общая для всех полос); постоянное скрытие — настройка модуля. Запоминаем и её значение,
    // чтобы владелец, снова включив строку в настройках, увидел её и у кассира, нажавшего «✕».
    private static bool _hiddenThisSession;
    private static bool _lastPersistedHidden;

    /// <summary>Откуда взять корзину для «В корзину»: по умолчанию — ближайший MainWindowViewModel в дереве.</summary>
    public Func<BasketPanelViewModel?>? BasketProvider { get; set; }

    public MeatCounterStrip() : this(() => ReceivingMarkupDialog.CanEditSettings())
    {
    }

    /// <summary>Для проверок: право видеть закупку задаётся снаружи.</summary>
    public MeatCounterStrip(Func<bool> canSeePurchase)
    {
        _canSeePurchase = canSeePurchase;
        Content = _root;
        IsVisible = false;
        AttachedToVisualTree += (_, _) =>
        {
            MeatSets.Changed += OnChanged;
            MeatCounterSettings.Changed += OnSettingsChanged;
            MeatPaybackFeed.Updated += OnChanged;
            Tr.LanguageChanged += OnChanged;
            TariffGate.PacksChanged += OnChanged;
            UserPreferences.TouchModeChanged += OnChanged;
            PosDataEvents.SalesChanged += OnSalesChanged;
            _lastPersistedHidden = MeatCounterSettings.PaybackHidden;
            Rebuild();
            RefreshPayback();
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
            _timer.Tick += (_, _) => RefreshPayback();
            _timer.Start();
            // 2026-12-20: после оплаты чека цифры «продано» обновляем сразу (через 5 с — серверу нужно время провести чек; серия событий склеивается в один запрос), а не по 3-минутному кэшу
            _salesTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _salesTimer.Tick += (_, _) =>
            {
                _salesTimer?.Stop();
                if (IsPaybackHidden())
                    return;
                MeatPaybackFeed.Invalidate();
                RefreshPayback();
            };
        };
        DetachedFromVisualTree += (_, _) =>
        {
            MeatSets.Changed -= OnChanged;
            MeatCounterSettings.Changed -= OnSettingsChanged;
            MeatPaybackFeed.Updated -= OnChanged;
            Tr.LanguageChanged -= OnChanged;
            TariffGate.PacksChanged -= OnChanged;
            UserPreferences.TouchModeChanged -= OnChanged;
            PosDataEvents.SalesChanged -= OnSalesChanged;
            _timer?.Stop();
            _timer = null;
            _salesTimer?.Stop();
            _salesTimer = null;
        };
    }

    private void OnChanged()
    {
        if (Dispatcher.UIThread.CheckAccess())
            Rebuild();
        else
            Dispatcher.UIThread.Post(Rebuild);
    }

    // Настройки модуля изменились: если владелец поменял «скрыть полосу» — личное скрытие кассира сбрасывается, показываем то, что выбрал владелец.
    private void OnSettingsChanged()
    {
        var now = MeatCounterSettings.PaybackHidden;
        if (now != _lastPersistedHidden)
        {
            _lastPersistedHidden = now;
            _hiddenThisSession = false;
        }
        OnChanged();
    }

    // Чек оплачен/возврат/расход: событие приходит и из фоновых потоков, таймер заводим на UI-потоке.
    private void OnSalesChanged()
    {
        void Arm()
        {
            if (_salesTimer is null || IsPaybackHidden() || !MeatCounterFeature.IsAvailable)
                return;
            _salesTimer.Stop();
            _salesTimer.Start();
        }
        if (Dispatcher.UIThread.CheckAccess())
            Arm();
        else
            Dispatcher.UIThread.Post(Arm);
    }

    /// <summary>Только для тестов: забыть «✕» кассира (в программе сбрасывается лишь перезапуском).</summary>
    public static void ResetSessionForTests()
    {
        _hiddenThisSession = false;
        _lastPersistedHidden = false;
    }

    private static bool IsPaybackHidden() => _hiddenThisSession || MeatCounterSettings.PaybackHidden;

    private bool IsTouch() => TouchFit.IsActive(TopLevel.GetTopLevel(this) as Window);

    private void RefreshPayback()
    {
        if (!MeatCounterFeature.IsAvailable || IsPaybackHidden())
            return;
        MeatPaybackFeed.RefreshAsync().FireAndForget("Мясной отдел: полоса окупаемости");
    }

    /// <summary>Перестроить содержимое по текущему состоянию (модуль, наборы, цифры туш, настройка «скрыть»).</summary>
    public void Rebuild()
    {
        _root.Children.Clear();
        if (!MeatCounterFeature.IsAvailable)
        {
            IsVisible = false;
            return;
        }
        var sets = MeatSets.Load().Where(s => s.Lines.Count > 0).ToList();
        if (sets.Count > 0)
            _root.Children.Add(BuildSetsRow(sets));
        if (!IsPaybackHidden() && MeatPayback.Compute(MeatPaybackFeed.Cached, _canSeePurchase()) is { } payback)
            _root.Children.Add(BuildPaybackRow(payback));
        IsVisible = _root.Children.Count > 0;
    }

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private Control BuildSetsRow(IReadOnlyList<MeatSet> sets)
    {
        var touch = IsTouch(); // 2026-12-20: с мышью плитки 32 px, на сенсоре ≥ 48 px
        var rowHeight = touch ? 48d : 32d;
        var caption = new ThemedText("NurFontCaption") { Text = T("Наборы", "Топтомдор", "Sets", "Setler", "To'plamlar"), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold };
        caption.Bind(TextBlock.ForegroundProperty, caption.GetResourceObservable("BrushTextSoft"));
        var tiles = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var set in sets)
        {
            var id = set.Id;
            var button = new Button { MinHeight = rowHeight, MinWidth = 96, Padding = new Thickness(14, 0), Focusable = false };
            button.Classes.Add("main-outline");
            button.Content = new ThemedText("NurFontBody") { Text = set.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(button, T("Набор", "Топтом", "Set", "Set", "To'plam") + ": " + set.Name);
            ToolTip.SetTip(button, set.Name);
            button.Click += async (_, _) => await MeatSetLauncher.OpenSetAsync(this, BasketProvider?.Invoke() ?? FindBasket(), id).ConfigureAwait(true);
            tiles.Children.Add(button);
        }
        var scroll = new ScrollViewer
        {
            Content = tiles, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), MinHeight = rowHeight };
        caption.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(caption);
        Grid.SetColumn(scroll, 1);
        row.Children.Add(scroll);
        return row;
    }

    private BasketPanelViewModel? FindBasket()
    {
        for (StyledElement? e = this; e is not null; e = e.Parent as StyledElement)
        {
            if (e.DataContext is MainWindowViewModel main)
                return main.Basket;
            if (e.DataContext is BasketPanelViewModel basket)
                return basket;
        }
        return null;
    }

    private Control BuildPaybackRow(MeatPaybackState p)
    {
        var touch = IsTouch();
        var rowHeight = touch ? 48d : 32d; // 2026-12-20: «✕» на сенсоре не меньше 48 px, с мышью строка 32 px
        var text = PaybackText(p);
        var label = new ThemedText("NurFontCaption") { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
        label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable("BrushText"));
        ToolTip.SetTip(label, text);
        AutomationProperties.SetName(label, text);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), MinHeight = rowHeight };
        grid.Children.Add(label);
        if (p.HasMoney)
        {
            var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = (double)p.Ratio, Width = 96, Height = 8, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(bar, T("Окупаемость", "Өзүн актоо", "Payback", "Geri dönüş", "Qoplanish") + " " + MoneyText.Weight(p.Percent, "0") + "%");
            Grid.SetColumn(bar, 1);
            grid.Children.Add(bar);
        }
        var hide = new Button { Content = "✕", MinWidth = rowHeight, MinHeight = rowHeight, Padding = touch ? new Thickness(8, 4) : new Thickness(6, 0), Margin = new Thickness(4, 0, 0, 0), Focusable = false };
        hide.Classes.Add("main-ghost");
        // 2026-12-20: «✕» — цвета и скругление из токенов темы (приглушённый текст, прозрачный фон), а не серая кнопка по умолчанию, если стиль main-ghost не подключён
        hide.Background = Brushes.Transparent;
        hide.BorderThickness = new Thickness(0);
        hide.Bind(Button.ForegroundProperty, hide.GetResourceObservable("BrushTextSoft"));
        hide.Bind(Button.CornerRadiusProperty, hide.GetResourceObservable("NurRadiusItem"));
        var hideText = T("Скрыть полосу «Окупаемость» до перезапуска кассы", "«Өзүн актоо» тилкесин кассаны кайра иштетүүгө чейин жашыруу", "Hide the “Payback” strip until the till restarts", "«Geri dönüş» şeridini kasa yeniden başlayana kadar gizle", "«Qoplanish» chizig'ini kassa qayta ishga tushguncha yashirish");
        AutomationProperties.SetName(hide, hideText);
        ToolTip.SetTip(hide, hideText);
        hide.Click += (_, _) =>
        {
            // 2026-12-20: прячем только в памяти (до перезапуска кассы) и только на этом ПК: раньше «✕» любого кассира писал настройку и скрывал полосу всей компании навсегда
            _hiddenThisSession = true;
            Rebuild();
        };
        Grid.SetColumn(hide, 2);
        grid.Children.Add(hide);

        var box = new Border { Padding = new Thickness(10, 0, 4, 0), Child = grid };
        box.Bind(Border.CornerRadiusProperty, box.GetResourceObservable("NurRadiusItem"));
        box.Bind(Border.BackgroundProperty, box.GetResourceObservable("BrushPanelSoft"));
        return box;
    }

    /// <summary>Текст полосы. С деньгами: «Окупаемость: на складе 38,5 кг · закуплено 52 000 сом · продано 31 200 сом (60 %)»; есть расходы туш (разделка, доставка) — вместо «закуплено» «затраты» (закупка + расходы);
    /// сервер расходы не прислал — «(60 %, без учёта расходов)»; без права видеть закупку — килограммы. 2026-12-20: процент считается от затрат, а не от одной закупки.</summary>
    internal static string PaybackText(MeatPaybackState p)
    {
        var left = MoneyText.Weight(p.LeftKg);
        if (p.HasMoney)
        {
            var sold = MoneyText.SomWhole(p.SoldRevenue!.Value); // 2026-12-20: целые сомы без «,00», как в Сводке владельца
            var pct = MoneyText.Weight(p.Percent, "0");
            var withExpenses = p.ExpensesSum > 0m;
            var bought = MoneyText.SomWhole(withExpenses ? p.TotalCost : p.PurchaseSum!.Value);
            var note = p.ExpensesKnown ? "" : T(", без учёта расходов", ", чыгымдарды эсепке албаганда", ", excluding expenses", ", giderler hariç", ", xarajatlarsiz");
            return T($"Окупаемость: на складе {left} кг · {(withExpenses ? "затраты" : "закуплено")} {bought} · продано {sold} ({pct} %{note})",
                $"Өзүн актоо: кампада {left} кг · {(withExpenses ? "чыгым" : "сатылып алынды")} {bought} · сатылды {sold} ({pct} %{note})",
                $"Payback: in stock {left} kg · {(withExpenses ? "costs" : "bought")} {bought} · sold {sold} ({pct}%{note})",
                $"Geri dönüş: stokta {left} kg · {(withExpenses ? "maliyet" : "alınan")} {bought} · satılan {sold} (%{pct}{note})",
                $"Qoplanish: omborda {left} kg · {(withExpenses ? "xarajat" : "sotib olingan")} {bought} · sotilgan {sold} ({pct}%{note})");
        }
        var soldKg = MoneyText.Weight(p.SoldKg ?? 0m);
        return T($"Окупаемость: на складе {left} кг · продано {soldKg} кг", $"Өзүн актоо: кампада {left} кг · сатылды {soldKg} кг",
            $"Payback: in stock {left} kg · sold {soldKg} kg", $"Geri dönüş: stokta {left} kg · satılan {soldKg} kg", $"Qoplanish: omborda {left} kg · sotilgan {soldKg} kg");
    }
}
