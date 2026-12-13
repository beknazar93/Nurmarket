using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-11 (решение владельца): на «Старте» («Мини», «Своё») в окне «Склад» бесплатны только «Товары» (список, поиск, фильтры, создание и правка) и «Приёмка».
/// Остальное — платное и подключается из Маркетплейса: вкладки «Штрихкоды», «Ревизия», «Перемещение», «Аналитика», кнопки «Проверка магазина», «Массовая загрузка», «Дубли и варианты», «Архив»
/// и «Срок годности». Закрытое видно с замком (🔒); нажатие открывает окно «подключите» (<see cref="PaidToolGate"/>) с переходом к плитке «Склад Pro». «Стандарт» и программа владельца — без изменений.
/// Схема «инструмент → модуль» — <see cref="PaidTools"/>. 2026-12-12 (решение владельца, аудит 12.12): вкладка «Списание» бесплатна на всех тарифах; «Ревизия» остаётся платной.</summary>
public partial class WarehouseWindow
{
    private readonly Dictionary<TabItem, object?> _toolTabHeaders = new();
    private readonly Dictionary<Button, string> _toolButtonTexts = new();
    private TabItem? _lastOpenTab;
    private bool _toolsGuardBusy;
    private Button? _archiveButton;
    private Button? _mergeButton;
    private Action? _toolsChangedHandler;

    private void InitToolsLock()
    {
        // Первым из обработчиков выбора вкладки: закрытая вкладка не открывается, выбор возвращается на последнюю открытую (остальные обработчики смотрят на SelectedItem).
        WarehouseTabs.SelectionChanged += ToolsGuard_SelectionChanged;
        // Список модулей пришёл или изменился (подключили/отключили) — замки обновляются в открытом окне.
        _toolsChangedHandler = () => Dispatcher.UIThread.Post(() =>
        {
            RefreshPaidFeatureVisibility();
            ApplyToolLocks();
        });
        FuncModules.Changed += _toolsChangedHandler;
        Closed += (_, _) =>
        {
            if (_toolsChangedHandler is not null)
                FuncModules.Changed -= _toolsChangedHandler;
        };
        Opened += (_, _) => ApplyToolLocks();
    }

    /// <summary>2026-12-13 (аудит 13.12, п. 4): закрыто ли в окне инструмент. «Ревизия» на «Старте» без модуля закрывается, но начатая (открытая или с черновиком на диске) остаётся доступной
    /// до проведения или удаления черновика — иначе подсчёт на часы пропадал бы из виду; новую ревизию при этом начать нельзя (RevisionBeginAsync / RevisionRestartAsync проверяют сам замок).</summary>
    internal bool ToolLocked(PaidTool tool) =>
        PaidTools.IsLocked(tool) && !(tool == PaidTool.WhRevision && (_rev is not null || RevisionDraftExists()));

    private PaidTool? ToolOfTab(object? tab) =>
        ReferenceEquals(tab, RevisionTabItem) ? PaidTool.WhRevision
        : ReferenceEquals(tab, MovementsTabItem) ? PaidTool.WhMovements
        : ReferenceEquals(tab, AnalyticsTabItem) ? PaidTool.WhAnalytics
        : _barcodesTab is not null && ReferenceEquals(tab, _barcodesTab) ? PaidTool.WhBarcodes
        : null;

    private void ToolsGuard_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, WarehouseTabs) || _toolsGuardBusy)
            return;
        var selected = WarehouseTabs.SelectedItem as TabItem;
        if (selected is not null && ToolOfTab(selected) is { } tool && ToolLocked(tool))
        {
            _toolsGuardBusy = true;
            try { WarehouseTabs.SelectedItem = _lastOpenTab is { IsVisible: true } last && !ReferenceEquals(last, selected) ? last : ProductsTabItem; }
            finally { _toolsGuardBusy = false; }
            Dispatcher.UIThread.Post(() => PaidToolGate.Ensure(tool, this));
            return;
        }
        if (selected is not null)
            _lastOpenTab = selected;
    }

    /// <summary>Поставить или снять замки: вкладки, кнопки «Проверка магазина», «Массовая загрузка», «Дубли и варианты», «Архив», фильтр «Срок годности».</summary>
    private void ApplyToolLocks()
    {
        foreach (var tab in new[] { RevisionTabItem, MovementsTabItem, AnalyticsTabItem, _barcodesTab }) // 2026-12-12 (решение владельца): «Списание» бесплатно на всех тарифах
            if (tab is not null && ToolOfTab(tab) is { } tool)
                SetTabLock(tab, ToolLocked(tool), tool);
        SetButtonLock(_shopHealthButton, PaidTool.WhShopCheck);
        SetButtonLock(_archiveButton, PaidTool.WhArchive);
        SetButtonLock(_mergeButton, PaidTool.WhDuplicates);
        if (BulkImportButton.Parent is not null)
            SetButtonLock(BulkImportButton, PaidTool.WhBulkImport);
        ApplyReceivingParamsGates(); // 2026-12-11: «Накладная из файла», «Ценники» — скрыты на «Старте» без модуля
        if (_stockFilterButtons.TryGetValue("expiry", out var expiry) && expiry.Content is string expiryText)
            expiry.Content = PaidToolGate.WithLock(expiryText, PaidTools.IsLocked(PaidTool.WhExpiry));
        // 2026-12-11 (решение владельца: «не куплено — убрать совсем, без замков»): закрытое скрывается; после покупки появляется само.
        foreach (var tab in new[] { RevisionTabItem, MovementsTabItem, AnalyticsTabItem, _barcodesTab })
            if (tab is not null && ToolOfTab(tab) is { } tool)
                HideLocked(tab, ToolLocked(tool));
        HideLocked(_shopHealthButton, PaidTools.IsLocked(PaidTool.WhShopCheck));
        HideLocked(_archiveButton, PaidTools.IsLocked(PaidTool.WhArchive));
        HideLocked(_mergeButton, PaidTools.IsLocked(PaidTool.WhDuplicates));
        HideLocked(BulkImportButton, PaidTools.IsLocked(PaidTool.WhBulkImport));
        HideLocked(expiry, PaidTools.IsLocked(PaidTool.WhExpiry));
        // Выбранная вкладка стала скрытой — на «Товары».
        if (WarehouseTabs.SelectedItem is TabItem { IsVisible: false })
            WarehouseTabs.SelectedItem = ProductsTabItem;
    }

    private readonly HashSet<Control> _hiddenByTool = new();

    /// <summary>2026-12-11: скрыть закрытое; вернуть видимость только тому, что скрыли здесь (остальные правила видимости — права, филиалы — не трогаем).</summary>
    private void HideLocked(Control? control, bool locked)
    {
        if (control is null)
            return;
        if (locked)
        {
            if (control.IsVisible)
                _hiddenByTool.Add(control);
            control.IsVisible = false;
        }
        else if (_hiddenByTool.Remove(control))
            control.IsVisible = true;
    }

    private void SetTabLock(TabItem tab, bool locked, PaidTool tool)
    {
        if (!_toolTabHeaders.ContainsKey(tab))
        {
            if (!locked || tab.Header is null)
                return; // нечего менять: не закрыто или заголовок ещё не готов
            _toolTabHeaders[tab] = tab.Header;
        }
        var original = _toolTabHeaders[tab];
        var marked = tab.Header is StackPanel { Tag: "toollock" };
        if (locked == marked)
            return;
        if (locked)
        {
            tab.Header = null;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Tag = "toollock" };
            panel.Children.Add(new TextBlock { Text = PaidToolGate.LockMark, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(original is Control control ? control : new TextBlock { Text = original?.ToString(), VerticalAlignment = VerticalAlignment.Center });
            tab.Header = panel;
            Avalonia.Automation.AutomationProperties.SetName(tab, PaidToolGate.LockMark + " " + PaidTools.Name(tool));
        }
        else
        {
            if (tab.Header is StackPanel { Tag: "toollock" } panel)
                panel.Children.Clear();
            tab.Header = original;
            Avalonia.Automation.AutomationProperties.SetName(tab, null);
        }
    }

    private void SetButtonLock(Button? button, PaidTool tool)
    {
        if (button is null)
            return;
        var locked = PaidTools.IsLocked(tool);
        if (!_toolButtonTexts.TryGetValue(button, out var original))
        {
            if (!locked || button.Content is not string text)
                return;
            _toolButtonTexts[button] = original = text;
        }
        var shown = PaidToolGate.WithLock(original, locked);
        if (!Equals(button.Content, shown))
            button.Content = shown;
    }
}
