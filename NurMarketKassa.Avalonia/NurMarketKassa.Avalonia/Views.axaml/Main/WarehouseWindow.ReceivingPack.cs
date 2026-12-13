using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Models;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-11-11 (владелец: «упаковку тоже сделай СВЕРХУ, если поместится!»): «Склад → Приёмка» — способ приёмки на верхней панели рядом с «Наценка для всех» и «Сразу к скану»:
/// «Приём: [В штуках | Упаковками | Поштучная продажа] [Ко всем строкам] [шт в упак.]». Если сегменты не помещаются — одна кнопка «Приём: … ▾» (окно с тремя пунктами)
/// на той же панели, а на узком окне, где панель уходит в ряд кнопок (ApplyReceivingCompactLayout), — в ряду «Поставщик» (2026-11-12, аудит Д-4: отдельный ряд кнопки отнимал у таблицы
/// 52 px — на 1024×600 оставалось 1,5 строки). Панель по высоте не растёт.
/// Сам переключатель и надписи — в ReceivingPackBar (общий с «Закупки → Приём товара»); здесь только размещение и подключение к списку строк.</summary>
public partial class WarehouseWindow
{
    /// <summary>Запас справа от панели, который нужен подсказке «Как работает…» (она сжимается до «…», но не до нуля).</summary>
    private const double ReceivingHintMinWidth = 80;

    /// <summary>Гистерезис: из кнопки обратно в сегменты — только когда места на этот запас больше, чем нужно (на самом пороге вид не мигает).</summary>
    private const double ReceivingPackHysteresis = 60;

    private ReceivingPackBar? _rcvPackBar;

    /// <summary>Подключение (из InitReceivingKeys): переключатель на верхней панели, способ по умолчанию — новым строкам, «Ко всем строкам».</summary>
    private void InitReceivingPackBar()
    {
        var bar = _rcvPackBar = new ReceivingPackBar(
            lines: () =>
            {
                CommitReceivingEdit();
                return _viewModel.ReceivingLines.ToList();
            },
            confirm: (message, ok) => PosConfirmDialog.ShowModalAsync(this,
                Tr.T("Способ приёмки", "Кабыл алуу ыкмасы", "How to receive", "Kabul yolu", "Qabul usuli"), message, ok,
                Tr.T("Отмена", "Жокко чыгаруу", "Cancel", "İptal", "Bekor qilish"), PosConfirmAccent.Primary),
            notify: (text, _) => _viewModel.ShowReceivingInfo(text),
            changed: RefreshReceivingSummary,
            focusScan: () => ReceivingScanBox.Focus(),
            makeButton: text =>
            {
                var button = new Button { Content = text, Focusable = false };
                button.Classes.Add("SecondaryButton");
                return button;
            });
        var apply = bar.ApplyToNew;
        _viewModel.NewLineDefaults = apply;
        bar.ActiveProbe = ReceivingScanBox; // 2026-12-11: F4 работает и при скрытой панели «Параметры» — пока приёмка на экране
        bar.AttachScanBox(ReceivingScanBox); // 2026-11-12 (Л-9): метка «УПАКОВКАМИ» у поля скана, пока способ не «В штуках»
        // 2026-11-12 (Л-9, решение владельца): приход поставлен в очередь («Оприходовать») — способ возвращается «В штуках». IsReceivingPosting включается ровно после постановки в очередь.
        void OnVmChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(_viewModel.IsReceivingPosting) && _viewModel.IsReceivingPosting)
                bar.ResetAfterPosting();
        }
        _viewModel.PropertyChanged += OnVmChanged;
        Closed += (_, _) =>
        {
            if (_viewModel.NewLineDefaults == apply)
                _viewModel.NewLineDefaults = null; // окно закрыто — модель не держит переключатель закрытого окна
            _viewModel.PropertyChanged -= OnVmChanged;
        };

        // 2026-12-11: переключатель способа приёма живёт в панели «Параметры ▾» (WarehouseWindow.ReceivingParams.cs); сюда он попадает при её создании.
        void Later() => Dispatcher.UIThread.Post(UpdateReceivingPackPlacement, DispatcherPriority.Background);
        ReceivingToolsWrap.SizeChanged += (_, _) => Later();
        Later();
        InitReceivingEmptyFit();
    }

    /// <summary>Каким видом показать переключатель. 2026-12-11: он лежит в раскрывающейся панели «Параметры»; панель на экране — сегменты, если они помещаются в её ширину (измеренная, надписи ky/uz длиннее),
    /// иначе кнопка «Приём: … ▾». Панель скрыта — вид не трогаем (она не измеряется).</summary>
    private void UpdateReceivingPackPlacement()
    {
        if (_rcvPackBar is not { } bar || _rcvParamsPanel is not { IsVisible: true } panel)
            return;
        bar.NoteWideMeasured();
        var wide = bar.WideWidth <= 0 || panel.Bounds.Width - 26 >= bar.WideWidth + (bar.IsWide ? 0 : ReceivingPackHysteresis);
        bar.ShowWide(wide);
    }

    // ------------------------------------------------------------------ пустая таблица (Д-15)

    private bool _rcvEmptyFitting;

    /// <summary>2026-11-12 (аудит Д-15): пояснение пустой таблицы («Отсканируйте первый товар…») на низком окне обрезалось справа и снизу, подсказка клавиш — пополам. Теперь по высоте ячейки
    /// показывается столько, сколько помещается ЦЕЛИКОМ: значок + заголовок + пояснение → без значка → один заголовок → ничего. Перенос по ширине — у самого текста (поля 16 + 16).
    /// Видимостью самой панели по-прежнему управляет «пусто / не пусто» (WarehouseWindow.O9.cs) — здесь только её содержимое.</summary>
    private void InitReceivingEmptyFit()
    {
        ReceivingCards.SizeChanged += (_, _) => FitReceivingEmptyState(); // 2026-11-21: вместо скрытой таблицы — список карточек
        ReceivingEmptyState.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
                Dispatcher.UIThread.Post(FitReceivingEmptyState, DispatcherPriority.Background);
        };
        Dispatcher.UIThread.Post(FitReceivingEmptyState, DispatcherPriority.Background);
    }

    private void FitReceivingEmptyState()
    {
        if (_rcvEmptyFitting || !ReceivingEmptyState.IsVisible || ReceivingCards.Bounds.Height < 1)
            return;
        _rcvEmptyFitting = true;
        try
        {
            var available = ReceivingCards.Bounds.Height - 6;
            var width = Math.Max(120, Math.Min(540, ReceivingCards.Bounds.Width - 32));
            var icon = ReceivingEmptyState.Children[0];
            ReceivingEmptyState.Width = width;
            // (значок, заголовок, пояснение, поле сверху)
            (bool Icon, bool Title, bool Hint, double Top)[] steps = { (true, true, true, 40), (false, true, true, 8), (false, true, false, 8), (false, false, false, 0) };
            foreach (var step in steps)
            {
                icon.IsVisible = step.Icon;
                ReceivingEmptyTitle.IsVisible = step.Title;
                ReceivingEmptyHint.IsVisible = step.Hint;
                ReceivingEmptyState.Margin = new Thickness(16, step.Top, 16, 6);
                ReceivingEmptyState.Measure(new Size(width, double.PositiveInfinity));
                if (!step.Title || ReceivingEmptyState.DesiredSize.Height <= available)
                    break;
            }
        }
        finally
        {
            _rcvEmptyFitting = false;
        }
    }
}
