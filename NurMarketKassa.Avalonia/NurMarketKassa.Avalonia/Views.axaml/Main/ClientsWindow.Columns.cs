using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-26 (аудит владельца, п. 8): «Колонки ▾» у списка клиентов — тот же общий механизм, что у «Склада» и «Закупок» (<see cref="OwnerColumnsMenu"/>,
/// owner-columns.json). Прятать можно «Телефон», «Бонусы» и «Добавлен»; имя клиента и долг — всегда. Только в программе владельца (касса — без изменений).
/// Шапка и строки — одни колонки: спрятанная колонка получает нулевую ширину, её ячейки скрываются.</summary>
public partial class ClientsWindow
{
    public const string ClientsColumnsKey = "clients.list";
    private static readonly string[] ClientColumnKeys = ["name", "phone", "debt", "bonus", "added"];
    private static readonly string[] ClientColumnWidths = ["2.3*", "1.4*", "1.1*", "0.9*", "0.9*"];
    private Button? _clientsColumnsButton;

    /// <summary>Кнопка «Колонки ▾» (для проверок).</summary>
    public Button? ClientsColumnsButton => _clientsColumnsButton;

    private void InitClientsColumns()
    {
        if (!AppMode.IsOwner || _clientsColumnsButton is not null)
            return;
        var button = OwnerColumnsMenu.Create(this, "ClientsColumns",
            Tr.T("Выбрать колонки списка клиентов", "Кардарлар тизмесинин мамычаларын тандоо", "Choose the client list columns",
                "Müşteri listesinin sütunlarını seç", "Mijozlar ro'yxati ustunlarini tanlash"),
            () => ClientsColumnsKey,
            HideableClientColumns,
            ApplyClientColumns);
        button.VerticalAlignment = VerticalAlignment.Center;
        // на вкладке «Документы» списка клиентов нет — и кнопки тоже (вместе с поиском и фильтрами)
        button.Bind(IsVisibleProperty, ClientsFilterRow.GetObservable(IsVisibleProperty));
        ClientsActions.Children.Insert(0, button);
        _clientsColumnsButton = button;
        ApplyClientColumns();
        // 2026-12-27 (OwnerSectionsSmallScreensUiTests, 800×800 ky): «Колонки ▾» расширили правую группу кнопок — подсказке между вкладками и кнопками оставалась колонка
        // в одну букву, строка вытягивалась на всю высоту окна, а список клиентов получал высоту 0 (вместе с «Повторить» блока ошибки). Узко — подсказка отдельной строкой ниже.
        ClientsTopRow.SizeChanged += (_, _) => PlaceClientsHint();
    }

    /// <summary>Подсказке меньше этой ширины между вкладками и кнопками — она уходит второй строкой на всю ширину.</summary>
    private const double ClientsHintMinWidth = 240;

    private void PlaceClientsHint()
    {
        var used = (ClientsTabs.IsVisible ? ClientsTabs.DesiredSize.Width : 0) + (ClientsActions.IsVisible ? ClientsActions.DesiredSize.Width : 0);
        var narrow = ClientsTopRow.Bounds.Width - used < ClientsHintMinWidth;
        if (narrow == (Grid.GetRow(ClientsHint) == 1))
            return;
        Grid.SetRow(ClientsHint, narrow ? 1 : 0);
        Grid.SetColumn(ClientsHint, narrow ? 0 : 1);
        Grid.SetColumnSpan(ClientsHint, narrow ? 3 : 1);
        ClientsHint.Margin = narrow ? new Thickness(0, 8, 0, 0) : new Thickness(0, 0, 16, 0);
    }

    private IEnumerable<(string Key, string Title)> HideableClientColumns()
    {
        foreach (var col in new[] { 1, 3, 4 })
            yield return (ClientColumnKeys[col], ClientsHeadGrid.Children.OfType<TextBlock>().FirstOrDefault(t => Grid.GetColumn(t) == col)?.Text ?? ClientColumnKeys[col]);
    }

    private bool ClientColumnShown(int col) =>
        col == 2 ? TariffGate.CanUseDebts // 2026-12-28: без пакета долгов ячейки «Долг» не включаем — они перебивали привязку и налезали на телефон
        : _clientsColumnsButton is null || col is 0 || !OwnerColumnPrefs.IsHidden(ClientsColumnsKey, ClientColumnKeys[col]);

    /// <summary>2026-12-28: колонка «Долг» без пакета долгов остаётся по ширине — в неё растянут телефон (ColumnSpan); убирается вместе с телефоном.</summary>
    private bool ClientColumnTakesRoom(int col) => ClientColumnShown(col) || (col == 2 && ClientColumnShown(1));

    private void ApplyClientGrid(Grid grid)
    {
        if (grid.ColumnDefinitions.Count != ClientColumnWidths.Length)
            return;
        var widths = string.Join(",", Enumerable.Range(0, ClientColumnWidths.Length).Select(i => ClientColumnTakesRoom(i) ? ClientColumnWidths[i] : "0"));
        grid.ColumnDefinitions = new ColumnDefinitions(widths);
        foreach (var child in grid.Children)
            child.IsVisible = ClientColumnShown(Grid.GetColumn(child));
    }

    /// <summary>Шапка и уже созданные строки (строки, созданные позже, — в <see cref="ClientRowGrid_Loaded"/>).</summary>
    private void ApplyClientColumns()
    {
        ApplyClientGrid(ClientsHeadGrid);
        foreach (var grid in ClientsList.GetVisualDescendants().OfType<Grid>().Where(g => g.Parent is Button b && b.Classes.Contains("client-row")).ToList())
            ApplyClientGrid(grid);
    }

    private void ClientRowGrid_Loaded(object? sender, RoutedEventArgs e)
    {
        if (_clientsColumnsButton is not null && sender is Grid grid)
            ApplyClientGrid(grid);
    }
}
