using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-07 (владелец: «добавь сверху как в складе весовые штучные итд» на вкладке «Штрихкоды»): те же два ряда фильтров, что сверху «Склада» —
/// «Единица продажи» (Весовые / Штучные / Поштучно из упаковки) и «Наличие» (Заканчивается / Нет в наличии). Правила и подписи — <see cref="ProductListFilters"/>
/// (общие со складом, не копия). Повторное нажатие на выбранный пункт снимает фильтр.</summary>
public sealed class ProductKindFilterBar : UserControl
{
    private readonly Dictionary<string, Button> _unit = new();
    private readonly Dictionary<string, Button> _stock = new();

    /// <summary>Выбранная «Единица продажи»: all / weight / piece / piecepackage.</summary>
    public string SaleUnit { get; private set; } = ProductListFilters.All;

    /// <summary>Выбранное «Наличие»: all / low / out.</summary>
    public string Stock { get; private set; } = ProductListFilters.All;

    /// <summary>Выбран хотя бы один фильтр.</summary>
    public bool IsActive => !ProductListFilters.IsAll(SaleUnit) || !ProductListFilters.IsAll(Stock);

    /// <summary>Фильтр изменили руками (программный <see cref="Reset"/> событие не вызывает).</summary>
    public event Action? Changed;

    /// <param name="idPrefix">Префикс имён кнопок для проверок: {префикс}Unit_weight, {префикс}Stock_low.</param>
    /// <param name="compact">Одна строка: подписи слева от рядов, кнопки 40 px (вкладка «Штрихкоды» — высота списка там на счету).</param>
    public ProductKindFilterBar(string idPrefix = "Kind", bool compact = false)
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        wrap.Children.Add(Group(ProductListFilters.SaleUnitCaption, ProductListFilters.SaleUnitKeys, ProductListFilters.SaleUnitText, _unit, idPrefix + "Unit_", true, compact));
        wrap.Children.Add(Group(ProductListFilters.StockCaption, ProductListFilters.StockKeys, ProductListFilters.StockText, _stock, idPrefix + "Stock_", false, compact));
        Content = wrap;
        Sync();
    }

    private Control Group(string caption, string[] keys, Func<string, string> text, Dictionary<string, Button> map, string namePrefix, bool isUnit, bool compact)
    {
        // Подпись над рядом, а пункты — в WrapPanel: на узкой карточке («Печать» на 1024 px, «Поштучно из упаковки» на 5 языках) ряд переносится, а не уходит за край.
        var label = new ThemedText("NurFontCaption") { Text = caption, FontWeight = FontWeight.SemiBold, Margin = new Thickness(2, 0, 0, 2) };
        label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable("BrushTextSoft"));
        var items = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var key in keys)
        {
            var k = key;
            var b = UiKit.Seg(text(k), false);
            b.MinHeight = compact ? 40 : 44; // 2026-12-07: compact — одна строка
            b.Margin = new Thickness(0, 0, 2, compact ? 0 : 2);
            b.Name = namePrefix + k;
            b.Click += (_, _) => Pick(isUnit, k);
            map[k] = b;
            items.Children.Add(b);
        }
        var segment = UiKit.Segment(items);
        AutomationProperties.SetName(segment, caption);
        segment.HorizontalAlignment = HorizontalAlignment.Left;
        if (compact)
        {
            label.Margin = new Thickness(2, 0, 6, 0);
            label.VerticalAlignment = VerticalAlignment.Center;
            return new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 0), Children = { label, segment } };
        }
        return new StackPanel { Margin = new Thickness(0, 0, 14, 6), Children = { label, segment } };
    }

    private void Pick(bool isUnit, string key)
    {
        if (isUnit)
            SaleUnit = SaleUnit == key ? ProductListFilters.All : key;
        else
            Stock = Stock == key ? ProductListFilters.All : key;
        Sync();
        Changed?.Invoke();
    }

    /// <summary>Выбрать фильтры из кода (для проверок и восстановления); событие <see cref="Changed"/> вызывается.</summary>
    public void Set(string saleUnit, string stock)
    {
        SaleUnit = saleUnit;
        Stock = stock;
        Sync();
        Changed?.Invoke();
    }

    /// <summary>Снять оба фильтра без события.</summary>
    public void Reset()
    {
        SaleUnit = Stock = ProductListFilters.All;
        Sync();
    }

    /// <summary>Кнопка пункта «Единицы продажи» (для проверок).</summary>
    public Button UnitButton(string key) => _unit[key];

    /// <summary>Кнопка пункта «Наличия» (для проверок).</summary>
    public Button StockButton(string key) => _stock[key];

    private void Sync()
    {
        foreach (var (key, b) in _unit)
            UiKit.SetActive(b, key == SaleUnit);
        foreach (var (key, b) in _stock)
            UiKit.SetActive(b, key == Stock);
    }
}
