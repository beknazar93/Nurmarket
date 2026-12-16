using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts;

/// <summary>2026-11-28 (адаптация экранов, владелец: «а квадратные как?… сделай максимально адаптивным и удобным»): компоновка главной сетки вида кассы
/// «каталог | чек» по профилю экрана (<see cref="ScreenProfile.Arrangement"/>):
/// • Horizontal — сетка в точности как в разметке (большие мониторы — без изменений);
/// • Stacked — книжный экран (768×1024 и выше 1000): первая панель над второй на всю ширину;
/// • Tabs — узкий экран (≤ 800) и низкий книжный: панели по очереди, сверху вкладки «Товары / Чек (N)» и «Оплатить» с суммой (пока своя кнопка вида не видна).
/// Только вид: ячейки сетки и видимость панелей; ViewModel, команды и настройки не меняются, в user-settings.json ничего не пишется.
/// Прочие колонки (рейка «Профи») остаются, номера колонок у всех элементов прежние — колонки чека и зазора на это время нулевой ширины.</summary>
public sealed class LayoutSplit
{
    private readonly Control _owner;
    private readonly Grid _grid;
    private readonly Control _first;
    private readonly Control _second;
    private readonly Func<string> _firstLabel;
    private readonly Func<string> _secondLabel;
    private readonly bool _payInFirst;
    private readonly double _firstRatio;
    private readonly bool _stackInsteadOfTabs;
    private readonly bool _secondAuto;
    private readonly (GridLength Width, double Min, double Max)[] _columns;
    private readonly Dictionary<Control, (int Row, int Col, int RowSpan, int ColSpan)> _cells = new();
    private Border? _tabBar;
    private ToggleButton? _firstTab;
    private ToggleButton? _secondTab;
    private Button? _payButton;
    private bool _showSecond;
    private System.ComponentModel.INotifyPropertyChanged? _emptyHooked;

    /// <summary>Применённая компоновка (тесты и журнал).</summary>
    public ScreenArrangement Applied { get; private set; } = ScreenArrangement.Horizontal;

    private LayoutSplit(Control owner, Grid grid, Control first, Control second, Func<string> firstLabel, Func<string> secondLabel,
        bool payInFirst, double firstRatio, bool stackInsteadOfTabs, bool secondAuto)
    {
        _owner = owner;
        _grid = grid;
        _first = first;
        _second = second;
        _firstLabel = firstLabel;
        _secondLabel = secondLabel;
        _payInFirst = payInFirst;
        _firstRatio = firstRatio;
        _stackInsteadOfTabs = stackInsteadOfTabs;
        _secondAuto = secondAuto;
        _columns = grid.ColumnDefinitions.Select(c => (c.Width, c.MinWidth, c.MaxWidth)).ToArray();
        foreach (var child in grid.Children.OfType<Control>())
            _cells[child] = (Grid.GetRow(child), Grid.GetColumn(child), Grid.GetRowSpan(child), Grid.GetColumnSpan(child));
    }

    /// <summary>Сетка со строками (RowDefinitions) не перестраивается — null. <paramref name="stackInsteadOfTabs"/> — вместо вкладок тоже «друг над другом»
    /// (вторая панель — итоги с «Оплатить», «1С»); <paramref name="secondAuto"/> — вторая панель по своей высоте, первая — остальное.</summary>
    public static LayoutSplit? TryCreate(Control owner, Grid grid, Control first, Control second, Func<string> firstLabel, Func<string> secondLabel,
        bool payInFirst = false, double firstRatio = 1.1, bool stackInsteadOfTabs = false, bool secondAuto = false)
    {
        if (grid.RowDefinitions.Count > 0 || !grid.Children.Contains(first) || !grid.Children.Contains(second))
            return null;
        return new LayoutSplit(owner, grid, first, second, firstLabel, secondLabel, payInFirst, firstRatio, stackInsteadOfTabs, secondAuto);
    }

    public void Apply(ScreenArrangement mode)
    {
        if (_stackInsteadOfTabs && mode == ScreenArrangement.Tabs)
            mode = ScreenArrangement.Stacked;
        if (mode == Applied)
            return;
        var g = _grid;
        var firstCol = _cells[_first].Col;
        var secondCol = _cells[_second].Col;
        if (_tabBar is not null && mode != ScreenArrangement.Tabs)
            _tabBar.IsVisible = false;

        if (mode == ScreenArrangement.Horizontal)
        {
            g.ColumnDefinitions = new ColumnDefinitions();
            foreach (var (w, min, max) in _columns)
                g.ColumnDefinitions.Add(new ColumnDefinition(w) { MinWidth = min, MaxWidth = max });
            g.RowDefinitions = new RowDefinitions();
            foreach (var (child, cell) in _cells)
            {
                Grid.SetRow(child, cell.Row);
                Grid.SetColumn(child, cell.Col);
                Grid.SetRowSpan(child, cell.RowSpan);
                Grid.SetColumnSpan(child, cell.ColSpan);
            }
            _first.IsVisible = true;
            _second.IsVisible = true;
            Applied = mode;
            return;
        }

        // Колонки: первая панель — на всю ширину, колонки зазора и второй панели — нулевые; прочие колонки как были.
        g.ColumnDefinitions = new ColumnDefinitions();
        var lo = Math.Min(firstCol, secondCol);
        var hi = Math.Max(firstCol, secondCol);
        for (var i = 0; i < _columns.Length; i++)
        {
            if (i == lo)
                g.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 0 });
            else if (i > lo && i <= hi)
                g.ColumnDefinitions.Add(new ColumnDefinition(0, GridUnitType.Pixel) { MinWidth = 0, MaxWidth = 0 });
            else
            {
                var (w, min, max) = _columns[i];
                g.ColumnDefinitions.Add(new ColumnDefinition(w) { MinWidth = min, MaxWidth = max });
            }
        }

        var tabs = mode == ScreenArrangement.Tabs;
        var ratio = _firstRatio.ToString(System.Globalization.CultureInfo.InvariantCulture);
        g.RowDefinitions = tabs ? new RowDefinitions("Auto,*") : new RowDefinitions(_secondAuto ? "*,8,Auto" : $"{ratio}*,8,*");
        var rows = g.RowDefinitions.Count;
        foreach (var (child, cell) in _cells)
        {
            if (ReferenceEquals(child, _first) || ReferenceEquals(child, _second))
                continue;
            Grid.SetRow(child, 0);
            Grid.SetRowSpan(child, rows);
        }
        foreach (var panel in new[] { _first, _second })
        {
            Grid.SetColumn(panel, lo);
            Grid.SetColumnSpan(panel, 1);
            Grid.SetRowSpan(panel, 1);
        }
        if (tabs)
        {
            EnsureTabBar(lo);
            _tabBar!.IsVisible = true;
            Grid.SetRow(_first, 1);
            Grid.SetRow(_second, 1);
            Applied = mode;
            ShowTab(_showSecond);
        }
        else
        {
            Grid.SetRow(_first, 0);
            Grid.SetRow(_second, 2);
            _first.IsVisible = true;
            _second.IsVisible = true;
            Applied = mode;
        }
    }

    private static T Dyn<T>(T control, AvaloniaProperty property, string key) where T : Control
    {
        control[!property] = new DynamicResourceExtension(key);
        return control;
    }

    private void EnsureTabBar(int column)
    {
        if (_tabBar is null)
        {
            var first = new ToggleButton
            {
                Focusable = false, Classes = { "phone-tab" }, MinHeight = ScreenProfile.TouchTarget, HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new ThemedText("NurFontBody") { Text = _firstLabel(), FontWeight = FontWeight.SemiBold }, // 2026-12-16: размер шрифта — токен темы (число совпадает), см. FontSizeRatchetTests
            };
            var count = new TextBlock { FontSize = 12, FontWeight = FontWeight.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center };
            count[!TextBlock.TextProperty] = new Avalonia.Data.Binding("Basket.Lines.Count");
            var badge = Dyn(new Border { CornerRadius = new CornerRadius(10), MinWidth = 22, Padding = new Thickness(6, 1), VerticalAlignment = VerticalAlignment.Center, Child = count },
                Border.BackgroundProperty, "BrushDanger");
            badge[!Visual.IsVisibleProperty] = new Avalonia.Data.Binding("Basket.HasLines");
            var second = new ToggleButton
            {
                Focusable = false, Classes = { "phone-tab" }, MinHeight = ScreenProfile.TouchTarget, HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 6,
                    Children = { new ThemedText("NurFontBody") { Text = _secondLabel(), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }, badge },
                },
            };
            // PayButtonText уже содержит сумму («Оплатить 13 049,50 сом», с 05.11) — одна строка, без повтора суммы.
            var payText = new TextBlock { FontSize = 15, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            payText[!TextBlock.TextProperty] = new Avalonia.Data.Binding("Basket.PayButtonText");
            var pay = new Button
            {
                Focusable = false, Classes = { "main-primary" }, MinHeight = ScreenProfile.TouchTarget, Padding = new Thickness(14, 2),
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                Content = payText,
            };
            pay[!Button.CommandProperty] = new Avalonia.Data.Binding("Basket.PayCommand");
            first.Click += (_, _) => ShowTab(false);
            second.Click += (_, _) => ShowTab(true);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,6,*,6,Auto") };
            Grid.SetColumn(first, 0);
            Grid.SetColumn(second, 2);
            Grid.SetColumn(pay, 4);
            row.Children.Add(first);
            row.Children.Add(second);
            row.Children.Add(pay);
            var bar = new Border { Padding = new Thickness(8, 6), BorderThickness = new Thickness(0, 0, 0, 1), Child = row, Margin = new Thickness(0, 0, 0, 6) };
            Dyn(bar, Border.BackgroundProperty, "BrushCartSurface");
            Dyn(bar, Border.BorderBrushProperty, "BrushBorder");
            _tabBar = bar;
            _firstTab = first;
            _secondTab = second;
            _payButton = pay;
            _grid.Children.Add(bar);
            // Чек оплачен или очищен — обратно к первой панели (как «Классика» на телефоне).
            _owner.DataContextChanged += (_, _) => HookBasketEmpty();
            HookBasketEmpty();
        }
        Grid.SetRow(_tabBar, 0);
        Grid.SetColumn(_tabBar, column);
        Grid.SetColumnSpan(_tabBar, 1);
    }

    private void HookBasketEmpty()
    {
        if ((_owner.DataContext as MainWindowViewModel)?.Basket is not { } basket || ReferenceEquals(_emptyHooked, basket))
            return;
        _emptyHooked = basket;
        basket.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(BasketPanelViewModel.IsEmpty))
                return;
            Dispatcher.UIThread.Post(() =>
            {
                if (Applied == ScreenArrangement.Tabs && _showSecond && basket.IsEmpty)
                    ShowTab(false);
            });
        };
    }

    /// <summary>Вкладки: показать вторую (true) или первую панель.</summary>
    public void ShowTab(bool second)
    {
        _showSecond = second;
        if (Applied != ScreenArrangement.Tabs)
            return;
        _first.IsVisible = !second;
        _second.IsVisible = second;
        if (_firstTab is not null)
            _firstTab.IsChecked = !second;
        if (_secondTab is not null)
            _secondTab.IsChecked = second;
        // «Оплатить» в строке вкладок — пока своя кнопка вида не видна.
        if (_payButton is not null)
            _payButton.IsVisible = _payInFirst ? second : !second;
    }
}
