using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir;

/// <summary>2026-12-03 (просьба владельца «Запомнить последний поиск»): оставленный в поиске кассы текст выделяется целиком — при выборе товара
/// и когда курсор возвращается в поле, — чтобы следующий набор или скан заменил его, а не дописался в конец. Только при включённой настройке.</summary>
public partial class MainWindow
{
    private string _searchBoxBeforeScan = "";
    private TextBox? _searchSelectOnRelease;

    private void InstallRememberedSearchSelection()
    {
        // поле поиска есть у всех видов кассы и называется одинаково — слушаем на окне
        AddHandler(GotFocusEvent, OnRememberedSearchGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        // щелчок мышью после фокуса ставит курсор в место щелчка — выделяем ещё раз, когда кнопку отпустили
        AddHandler(PointerReleasedEvent, OnRememberedSearchPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        _viewModel.Catalog.SearchKept += (_, _) =>
        {
            if (FocusManager?.GetFocusedElement() is TextBox { Name: "ProductSearchBox" } box)
                SelectWholeSearch(box);
        };
    }

    private void OnRememberedSearchGotFocus(object? sender, GotFocusEventArgs e)
    {
        if (!UserPreferences.Instance.RememberLastSearch || e.Source is not TextBox { Name: "ProductSearchBox" } box || string.IsNullOrEmpty(box.Text))
            return;
        _searchSelectOnRelease = e.NavigationMethod == NavigationMethod.Pointer ? box : null;
        SelectWholeSearch(box);
    }

    private void OnRememberedSearchPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var box = _searchSelectOnRelease;
        _searchSelectOnRelease = null;
        // протянули мышью по части текста — выделение кассира не трогаем
        if (box is not null && box.SelectionStart == box.SelectionEnd && e.Source is Avalonia.Visual v && (ReferenceEquals(v, box) || box.IsVisualAncestorOf(v)))
            SelectWholeSearch(box);
    }

    private static void SelectWholeSearch(TextBox box) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (box.IsFocused && !string.IsNullOrEmpty(box.Text))
                box.SelectAll();
        }, DispatcherPriority.Input);
}
