using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.PhoneLink;

namespace NurMarketKassa.AvaloniaHost.Views.MainKassir;

// 2026-12-04 («накопитель сканов с телефона»): пока накопитель включён или в нём что-то есть, под шапкой кассы — тонкая полоса с «Открыть» / «Выключить».
// Из неё накопленное переносится в чек: каждый код встаёт в очередь сканов столько раз, сколько его пикали. Накопитель пуст и выключен — полосы нет, вид прежний.
public partial class MainWindow
{
    private Border? _phoneBufferBar;
    private TextBlock? _phoneBufferText;
    private Button? _phoneBufferOff;

    private void InitPhoneBufferBar()
    {
        if (_phoneBufferBar is not null || KassaHeaderBar.Parent is not DockPanel host)
            return;
        var text = new TextBlock { FontSize = 13, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable("BrushText"));
        var open = BufferBarButton("PhoneBufferBarOpen", PhoneT("Открыть", "Ачуу", "Open", "Aç", "Ochish"));
        open.Click += async (_, _) => await OpenPhoneBufferAsync().ConfigureAwait(true);
        var off = BufferBarButton("PhoneBufferBarOff", PhoneT("Выключить", "Өчүрүү", "Turn off", "Kapat", "O'chirish"));
        off.Click += (_, _) => PhoneScanBuffer.Default.Collecting = false;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(12, 0, 0, 0), Children = { open, off } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { text, buttons } };
        Grid.SetColumn(buttons, 1);
        var bar = new Border { Name = "PhoneBufferBar", Padding = new Thickness(12, 4), BorderThickness = new Thickness(0, 0, 0, 1), IsVisible = false, Child = grid };
        bar.Bind(Border.BackgroundProperty, bar.GetResourceObservable("BrushWarningSoft"));
        bar.Bind(Border.BorderBrushProperty, bar.GetResourceObservable("BrushBorder"));
        DockPanel.SetDock(bar, Dock.Bottom);
        host.Children.Insert(host.Children.IndexOf(KassaHeaderBar), bar);
        (_phoneBufferBar, _phoneBufferText, _phoneBufferOff) = (bar, text, off);

        var buffer = PhoneScanBuffer.Default;
        Action changed = () => Dispatcher.UIThread.Post(SyncPhoneBufferBar);
        buffer.Changed += changed;
        Closed += (_, _) => buffer.Changed -= changed;
        SyncPhoneBufferBar();
    }

    private static Button BufferBarButton(string name, string caption)
    {
        var b = new Button { Name = name, Content = caption, MinHeight = 40, Padding = new Thickness(14, 4), Focusable = false, VerticalContentAlignment = VerticalAlignment.Center };
        b.Classes.Add("main-ghost");
        Avalonia.Automation.AutomationProperties.SetName(b, caption);
        return b;
    }

    private void SyncPhoneBufferBar()
    {
        if (_phoneBufferBar is null)
            return;
        var buffer = PhoneScanBuffer.Default;
        var items = buffer.Items;
        var total = items.Sum(i => i.Count);
        _phoneBufferBar.IsVisible = buffer.Collecting || items.Count > 0;
        _phoneBufferOff!.IsVisible = buffer.Collecting;
        _phoneBufferText!.Text = buffer.Collecting
            ? PhoneT($"Сканы с телефона копятся (в чек не идут): кодов {items.Count} · сканов {total}", $"Телефон сканы топтолуп жатат (чекке кошулбайт): коддор {items.Count} · скандар {total}",
                $"Phone scans are collected (not added to the receipt): codes {items.Count} · scans {total}", $"Telefon okutmaları biriktiriliyor (fişe eklenmez): kod {items.Count} · okutma {total}",
                $"Telefon skanlari to'planmoqda (chekka qo'shilmaydi): kodlar {items.Count} · skanlar {total}")
            : PhoneT($"В накопителе телефона: кодов {items.Count} · сканов {total}", $"Телефон топтогучунда: коддор {items.Count} · скандар {total}",
                $"In the phone collector: codes {items.Count} · scans {total}", $"Telefon biriktiricide: kod {items.Count} · okutma {total}",
                $"Telefon to'plagichida: kodlar {items.Count} · skanlar {total}");
    }

    // 2026-12-24 (аудит кассы №14, п. 7): вызывается из async void (кнопка полосы и меню «Чеки с телефона») — ошибку открытия окна ловим здесь:
    // в журнал и понятное сообщение кассиру (как NavigateReceiptHistory), отмена — молча. Раньше исключение уходило из async void и роняло кассу.
    private async Task OpenPhoneBufferAsync()
    {
        try
        {
            await PhoneScanBufferWindow.OpenAsync(this,
                PhoneT("Перенести в чек", "Чекке которуу", "Transfer to receipt", "Fişe aktar", "Chekka ko'chirish"), items => Task.FromResult(TakePhoneScansToReceipt(items))).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Накопитель сканов с телефона не открылся: {ex}", "WARNING");
            _prompts.ShowWarning(PhoneT("Не удалось открыть накопитель сканов: ", "Скан топтогучун ачуу мүмкүн болгон жок: ", "Could not open the scan collector: ",
                "Okutma biriktirici açılamadı: ", "Skan to'plagichini ochib bo'lmadi: ") + ServerOutageMonitor.UserText(ex));
        }
    }

    /// <summary>В чек — как скан на кассе (та же очередь), столько раз, сколько пикали. Незнакомые кассе коды остаются в накопителе.</summary>
    internal PhoneScanMove TakePhoneScansToReceipt(IReadOnlyList<PhoneScanItem> items)
    {
        if (string.IsNullOrWhiteSpace(PosApp.ActiveShiftId))
            return PhoneScanMove.Nothing(PhoneT("Смена не открыта — откройте смену и перенесите ещё раз.", "Смена ачылган эмес — сменаны ачып, кайра которуңуз.",
                "The shift is not open — open it and transfer again.", "Vardiya açık değil — açıp tekrar aktarın.", "Smena ochilmagan — smenani ochib, qayta ko'chiring."));
        if (_viewModel.Basket.IsScanQueueHeld)
            return PhoneScanMove.Nothing(PhoneT("Идёт оплата — перенесите после неё.", "Төлөм жүрүп жатат — андан кийин которуңуз.", "Payment in progress — transfer after it.",
                "Ödeme sürüyor — sonra aktarın.", "To'lov ketmoqda — undan keyin ko'chiring."));
        var moved = new List<(string, int)>();
        foreach (var item in items)
        {
            if (ProductCodeLookup.FindLocal(item.Code) is null && ProductSaleUnits.FindByBarcode(item.Code) is null)
                continue;
            for (var i = 0; i < item.Count; i++)
                _viewModel.Basket.EnqueueBarcode(item.Code);
            moved.Add((item.Code, item.Count));
        }
        PosLogger.Log($"PHONELINK: из накопителя в чек перенесено кодов {moved.Count}.", "PHONELINK");
        return new PhoneScanMove(moved, items.Count - moved.Count);
    }
}
