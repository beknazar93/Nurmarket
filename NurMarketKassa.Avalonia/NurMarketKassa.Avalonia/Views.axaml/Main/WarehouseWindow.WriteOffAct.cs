using System;
using System.Linq;
using Avalonia.Interactivity;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-04 (1.18.2, задача 2): кнопка «Акт из нескольких товаров» на вкладке «Списание» — окно <see cref="WriteOffActWindow"/>.</summary>
public partial class WarehouseWindow
{
    private async void WriteOffAct_Click(object? sender, RoutedEventArgs e)
    {
        if (!EnsureCanEditProducts())
            return;
        // Товар, уже выбранный на вкладке, — сразу первой строкой акта.
        var chosen = _viewModel.WriteOffSelectedId is { Length: > 0 } id ? ProductActions.Find(id) : null;
        var window = new WriteOffActWindow(chosen, _viewModel.WriteOffQuantity);
        await window.ShowDialog(this).ConfigureAwait(true);
        if (chosen is not null && window.PostedIds.Contains(chosen.Id, StringComparer.OrdinalIgnoreCase))
            _viewModel.ResetWriteOffAfterAct(); // выбранный товар ушёл в акте — второй раз его «Списать» не должно
    }
}
