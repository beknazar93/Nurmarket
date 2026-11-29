using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-11-27 (жалоба владельца: «в списании после добавления товара по ошибке нельзя удалить и очистить»): «Склад → Списание» —
/// «✕ Убрать» у выбранного товара (кнопка недоступна, пока товара нет), «↶ Вернуть», клавиши Del (убрать) и Ctrl+Z (вернуть) вне полей ввода,
/// подпись про клавиши. Само убирание — WarehouseViewModel.ClearWriteOffSelection / UndoClearWriteOffSelection; проведённые списания не трогаются.</summary>
public partial class WarehouseWindow
{
    public static string WriteOffKeysHintText => Tr.T(
        "Выбрали не тот товар? «✕» или Del — убрать, «↶» или Ctrl+Z — вернуть.",
        "Туура эмес товар тандалдыбы? «✕» же Del — алып салуу, «↶» же Ctrl+Z — кайтаруу.",
        "Picked the wrong product? “✕” or Del — remove, “↶” or Ctrl+Z — bring it back.",
        "Yanlış ürünü mü seçtiniz? «✕» veya Del — kaldır, «↶» veya Ctrl+Z — geri al.",
        "Noto'g'ri mahsulot tanlandimi? «✕» yoki Del — olib tashlash, «↶» yoki Ctrl+Z — qaytarish.");

    private void InitWriteOffClear()
    {
        var removeTip = Tr.T("Убрать товар (Del)", "Товарды алып салуу (Del)", "Remove the product (Del)", "Ürünü kaldır (Del)", "Mahsulotni olib tashlash (Del)");
        var undoTip = Tr.T("Вернуть товар (Ctrl+Z)", "Товарды кайтаруу (Ctrl+Z)", "Bring the product back (Ctrl+Z)", "Ürünü geri al (Ctrl+Z)", "Mahsulotni qaytarish (Ctrl+Z)");
        ToolTip.SetTip(WriteOffClearButton, removeTip);
        ToolTip.SetTip(WriteOffUndoButton, undoTip);
        Avalonia.Automation.AutomationProperties.SetName(WriteOffClearButton, removeTip);
        Avalonia.Automation.AutomationProperties.SetName(WriteOffUndoButton, undoTip);
        WriteOffKeysHint.Text = WriteOffKeysHintText;
        // На окно, а не на содержимое вкладки: после клика по подсказке поиска (она исчезает) фокуса нет совсем, и клавиша приходит окну, минуя вкладку.
        AddHandler(KeyDownEvent, WriteOffHotKey, RoutingStrategies.Tunnel);
    }

    /// <summary>Del — убрать товар, Ctrl+Z — вернуть; в текстовых полях эти клавиши работают как обычно (правка текста).</summary>
    private void WriteOffHotKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || !ReferenceEquals(WarehouseTabs.SelectedItem, WriteOffTabItem))
            return;
        // Del — только вне полей ввода (в поле он правит текст). Ctrl+Z — вне полей и в ПУСТОМ поле поиска (после «убрать» курсор стоит там).
        var focused = FocusManager?.GetFocusedElement() as TextBox;
        if (e.Key == Key.Delete && focused is not null)
            return;
        if (e.Key == Key.Z && focused is not null && !(ReferenceEquals(focused, WriteOffSearchBox) && string.IsNullOrEmpty(focused.Text)))
            return;
        if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None && _viewModel.ClearWriteOffSelection())
        {
            e.Handled = true;
            Dispatcher.UIThread.Post(() => WriteOffSearchBox.Focus());
        }
        else if (e.Key == Key.Z && e.KeyModifiers.HasFlag(KeyModifiers.Control) && _viewModel.UndoClearWriteOffSelection())
            e.Handled = true;
    }
}
