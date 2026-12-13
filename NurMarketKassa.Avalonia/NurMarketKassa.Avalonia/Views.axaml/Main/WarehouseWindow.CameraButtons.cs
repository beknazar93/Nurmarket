using Avalonia;
using Avalonia.Controls;
using CameraScanButton = NurMarketKassa.AvaloniaHost.Controls.CameraScanButton;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-13 (владелец: «кнопка „Сканировать камерой“ везде, где используется сканер штрихкодов»): кнопки камеры на вкладках склада.
/// Код с камеры уходит как скан сканера (CameraScan.InjectAsScan → OnBarcodeScanned), то есть туда, куда пошёл бы скан этой вкладки: «Товары» — поиск в списке,
/// «Приёмка» (кнопка в разметке), «Массовое добавление» — режим «подряд», «Ревизия» — строка пересчёта, «Списание» — выбор товара. Видимость — CameraScanUi.</summary>
public partial class WarehouseWindow
{
    /// <summary>Поле + кнопка камеры справа (одна строка). <paramref name="target"/> — вписать код в это поле и нажать Enter (иначе — как скан), <paramref name="continuous"/> — «подряд».</summary>
    internal static Grid WithCameraButton(Control field, double size = 40, TextBox? target = null, bool continuous = false)
    {
        var button = new CameraScanButton(target, continuous, size) { Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(button, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { field, button } };
    }

    private static IDisposable? PauseAskQtyOnRepeatScan()
    {
        var prev = NurMarketKassa.Services.UserPreferences.Instance.AskQtyOnRepeatScan;
        NurMarketKassa.Services.UserPreferences.Instance.AskQtyOnRepeatScan = false;
        return new Restore(() => NurMarketKassa.Services.UserPreferences.Instance.AskQtyOnRepeatScan = prev);
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    private void InitCameraButtons()
    {
        // «Товары»: у строки поиска есть свободная колонка 3 (между «Загрузить» и «＋ Товар»).
        var productsButton = new CameraScanButton(size: 44) { Name = "ProductsCameraButton", Margin = new Thickness(0, 0, 8, 0) };
        Grid.SetColumn(productsButton, 3);
        ProductsSearchRow.Children.Add(productsButton);

        // «Приёмка» (в неё объединено «Массовое добавление»): рядом с кнопкой камеры из разметки — «подряд»: окно камеры не закрывается, каждый код добавляется строкой приёмки.
        // На время сеанса вопрос «какое количество?» при повторном скане выключен — он оказался бы под окном камеры (настройка возвращается).
        var manyButton = new CameraScanButton(null, continuous: true, 44) { Name = "ReceivingCameraManyButton", Session = PauseAskQtyOnRepeatScan };
        if (ReceivingScanBox.Parent is Panel wrap)
            wrap.Children.Insert(Math.Min(wrap.Children.Count, wrap.Children.IndexOf(ReceivingScanBox) + 2), manyButton);

        // «Списание»: поле поиска товара — в одной строке с кнопкой.
        if (WriteOffSearchBox.Parent is Panel panel)
        {
            var index = panel.Children.IndexOf(WriteOffSearchBox);
            panel.Children.Remove(WriteOffSearchBox);
            panel.Children.Insert(index, WithCameraButton(WriteOffSearchBox, 44));
        }
    }
}
