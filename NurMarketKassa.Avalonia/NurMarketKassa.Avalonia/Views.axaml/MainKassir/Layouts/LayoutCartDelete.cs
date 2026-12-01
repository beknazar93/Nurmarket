using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.ViewModels.Main;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir.Layouts;

/// <summary>2026-11-06: В6 Д4-04 — удаление строки чека в раскладках «Карточки», «Минимал», «Таблица», «Профи» и «1С»
/// двумя нажатиями, как в основном виде (BasketPanelView.CartDelete_Click): первое нажатие превращает кнопку в красное «Удалить?»
/// на 3 с, второе удаляет (коды доступа, причина и журнал — как раньше, в RemoveCommand). Промах пальцем или мышью по соседней
/// кнопке больше не убирает товар. «Взвод» держим по строке чека (ссылка + время), а не по кнопке: кнопки строк переиспользуются.</summary>
internal static class LayoutCartDelete
{
    private static readonly TimeSpan ArmWindow = TimeSpan.FromSeconds(3);

    private static CartLineItemVm? _armedLine;
    private static DateTime _armedUtc;
    private static Button? _armedButton;
    private static int _armSerial;
    private static object? _originalContent;
    private static double _originalWidth;
    private static double _originalMinWidth;

    /// <summary>Нужно ли второе нажатие считать подтверждением (та же строка, не позже 3 с).</summary>
    internal static bool IsConfirmed(object? armedLine, DateTime armedUtc, object? line, DateTime nowUtc) =>
        IsSameLine(armedLine, line) && nowUtc - armedUtc < ArmWindow;

    /// <summary>2026-11-29 (жалоба «товар долго лежит в корзине — в редких случаях трудно удалить»): та же строка чека — тот же объект ИЛИ тот же ItemId. Между первым и вторым нажатием
    /// чек мог пересобраться (ответ сервера по акциям, лимит остатка, скан): строка получала НОВЫЙ объект CartLineItemVm, сравнение по ссылке не совпадало, и второе нажатие
    /// снова только «взводило» кнопку — удалить не получалось. ItemId строки (line-…) при пересборке не меняется.</summary>
    internal static bool IsSameLine(object? armed, object? line)
    {
        if (armed is null || line is null)
            return false;
        if (ReferenceEquals(armed, line))
            return true;
        return armed is CartLineItemVm a && line is CartLineItemVm b && !string.IsNullOrEmpty(a.ItemId) && string.Equals(a.ItemId, b.ItemId, StringComparison.Ordinal);
    }

    /// <summary>2026-11-29: текст для кассира и строка журнала, когда нажатие на «удалить» пришлось на занятую команду (открыто окно причины/кода, прошлое удаление ещё идёт).</summary>
    internal static void NotifyRemoveBusy(CartLineItemVm line) => line.RemoveBusyNotice?.Invoke();

    private static void Disarm()
    {
        if (_armedButton is not null)
        {
            _armedButton.Content = _originalContent;
            _armedButton.Width = _originalWidth;
            _armedButton.MinWidth = _originalMinWidth;
        }
        _armedLine = null;
        _armedButton = null;
        _originalContent = null;
    }

    /// <summary>Обработчик Click кнопки «удалить» в строке чека (DataContext кнопки — CartLineItemVm).</summary>
    internal static void OnClick(object? sender)
    {
        if (sender is not Button { DataContext: CartLineItemVm line } btn)
            return;
        if (!IsConfirmed(_armedLine, _armedUtc, line, DateTime.UtcNow))
        {
            Disarm();
            _armedLine = line;
            _armedUtc = DateTime.UtcNow;
            var armSerial = ++_armSerial;
            _armedButton = btn;
            _originalContent = btn.Content;
            _originalWidth = btn.Width;
            _originalMinWidth = btn.MinWidth;
            var minWidth = double.IsNaN(btn.Width) ? btn.MinWidth : Math.Max(btn.Width, btn.MinWidth);
            // Кнопка с фиксированной шириной значка растёт под слово «Удалить?»; красная «плашка» — внутри кнопки, чтобы не зависеть от стилей раскладки.
            btn.Content = new Border
            {
                Background = ResolveBrush(btn, "BrushDanger", Brushes.Firebrick),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 0),
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Child = new TextBlock
                {
                    Text = Tr.T("Удалить?", "Өчүрөбү?", "Delete?", "Silinsin mi?", "O'chirilsinmi?"),
                    Foreground = Brushes.White,
                    FontSize = 13,
                    FontWeight = FontWeight.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            };
            btn.Width = double.NaN;
            btn.MinWidth = minWidth;
            // 2026-11-29: таймер снимает только СВОЙ взвод — таймер прежнего взвода этой же строки не должен снять новый раньше 3 с.
            DispatcherTimer.RunOnce(() =>
            {
                if (_armSerial == armSerial)
                    Disarm();
            }, ArmWindow);
            return;
        }
        Disarm();
        if (line.RemoveCommand?.CanExecute(line) == true)
            line.RemoveCommand.Execute(line);
        else
            NotifyRemoveBusy(line); // 2026-11-29: раньше — молчание; теперь кассир видит «подождите», а в журнале строка [CART]
    }

    private static IBrush ResolveBrush(Control host, string key, IBrush fallback) =>
        host.TryFindResource(key, host.ActualThemeVariant, out var res) && res is IBrush b ? b : fallback;
}
