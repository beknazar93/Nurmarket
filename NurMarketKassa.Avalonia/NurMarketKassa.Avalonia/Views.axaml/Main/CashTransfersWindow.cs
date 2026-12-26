using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.AvaloniaHost.Views.Dialogs;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Finance;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>Откуда окна переводов берут API (для проверок — заглушка).</summary>
public static class CashTransferLauncher
{
    /// <summary>Только для тестов: подставной API.</summary>
    public static ICashTransfersApi? ApiOverride { get; set; }

    public static ICashTransfersApi? Api() =>
        ApiOverride ?? (ServerLoyalty.ApiProvider?.Invoke() is { } api && !string.IsNullOrEmpty(api.AccessToken) ? new CashTransfersApi(api) : null);

    /// <summary>Открыть «Перевод денег»; не null — перевод проведён (или сервер вернул прежний по ключу) и его сумма.</summary>
    public static async Task<(CashTransferResult Result, decimal Amount, CashTransferRequest? Request)?> OpenTransferAsync(Window owner, CashTransferContext ctx) // 2026-12-26: + запрос (для журнала смены)
    {
        if (Api() is not { } api)
        {
            PosMessageBox.Show(owner, CashTransferText.Session, CashTransferText.Title, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return null;
        }
        var window = new CashTransferWindow(api, ctx);
        await PosDialogHost.ShowModalAsync(window, owner).ConfigureAwait(true);
        return window.Result is { } r ? (r, window.SentAmount, window.SentRequest) : null;
    }
}

/// <summary>
/// 2026-12-25 (модуль «Касса Плюс», признак finance_transfers): «Переводы между кассами» — история (GET construction/cashboxes/transfers/ с date_from/date_to/cashbox),
/// кнопка «Новый перевод» и у владельца/админа «Отменить» (POST …/void/ {reason}, обе стороны сразу). Смена уже закрыта (409 shift_closed) — «Сделать обратный перевод».
/// Суммы — как прислал сервер. Раздел программы владельца (рядом с «Прибыль и деньги») и окно из кассы; собрано в коде, помещается на 1024×600.
/// </summary>
public sealed class CashTransfersWindow : Window
{
    private readonly ICashTransfersApi? _api;
    private readonly bool _ownerOrAdmin;
    private readonly StackPanel _list = new() { Name = "TransfersList", Spacing = 8 };
    private readonly TextBlock _status = new ThemedText("NurFontSmall") { Name = "TransfersStatus", TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly ComboBox _cashbox = new() { Name = "TransfersCashbox", MinHeight = 44, MinWidth = 180, MaxWidth = 280 };
    private readonly Button[] _periods = [new(), new(), new()];
    private readonly Button _new = new() { Name = "TransfersNew", MinHeight = 44, Padding = new Thickness(16, 0) };
    private readonly Button _refresh = new() { Name = "TransfersRefresh", MinHeight = 44, MinWidth = 44, Padding = new Thickness(12, 0) };
    private readonly Button _close = new() { Name = "TransfersClose", MinHeight = 44, Padding = new Thickness(16, 0) };
    private readonly Border _voidPanel = new() { Name = "TransfersVoidPanel", BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(12), IsVisible = false };
    private readonly TextBlock _voidTitle = new ThemedText("NurFontBody") { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly TextBox _voidReason = new() { Name = "TransfersVoidReason", MinHeight = 44, MaxLength = 250 };
    private readonly Button _voidGo = new() { Name = "TransfersVoidGo", MinHeight = 44, Padding = new Thickness(14, 0) };
    private readonly Button _voidBack = new() { Name = "TransfersVoidBack", MinHeight = 44, Padding = new Thickness(14, 0) };
    private readonly Button _reverse = new() { Name = "TransfersReverse", MinHeight = 44, Padding = new Thickness(14, 0), IsVisible = false };
    private readonly CancellationTokenSource _closing = new();

    private List<CashTransferCashbox> _cashboxes = [];
    private List<CashTransfer> _rows = [];
    private CashTransfer? _voiding;
    private int _period = 1; // 0 — сегодня, 1 — неделя, 2 — месяц
    private bool _loading;
    private bool _filling;

    public CashTransfersWindow() : this(null, null)
    {
    }

    public CashTransfersWindow(ICashTransfersApi? api, bool? isOwnerOrAdmin)
    {
        _api = api ?? CashTransferLauncher.Api();
        _ownerOrAdmin = isOwnerOrAdmin ?? QuickReceiptAccess.IsOwnerOrAdmin;
        Title = CashTransferText.HistoryTitle;
        Width = 900;
        Height = 600;
        MinWidth = 640;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("BrushWindowBackdrop"));
        EscapeKey.Attach(this);
        Closed += (_, _) => _closing.Cancel();

        var title = new ThemedText("NurFontTitle") { Text = CashTransferText.HistoryTitle, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        _new.Content = CashTransferText.NewTransfer;
        _new.Classes.Add("sec-primary");
        _new.Click += (_, _) => NewTransferAsync(null).FireAndForget("переводы: новый");
        _refresh.Content = "⟳";
        _refresh.Classes.Add("sec-outline");
        ToolTip.SetTip(_refresh, Tr.T("Обновить", "Жаңыртуу", "Refresh", "Yenile", "Yangilash"));
        AutomationProperties.SetName(_refresh, Tr.T("Обновить", "Жаңыртуу", "Refresh", "Yenile", "Yangilash"));
        _refresh.Click += (_, _) => LoadAsync().FireAndForget("переводы: обновить");
        _close.Content = Tr.T("Назад", "Артка", "Back", "Geri", "Orqaga");
        _close.Classes.Add("sec-outline");
        _close.Click += (_, _) => Close();
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        foreach (var b in new[] { _new, _refresh, _close })
        {
            b.Margin = new Thickness(8, 0, 0, 6);
            actions.Children.Add(b);
        }
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 8) };
        header.Children.Add(title);
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);

        var names = new[] { CashTransferText.Today, CashTransferText.Week, CashTransferText.Month };
        var filters = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        for (var i = 0; i < _periods.Length; i++)
        {
            var index = i;
            _periods[i].Content = names[i];
            _periods[i].MinHeight = 44;
            _periods[i].Padding = new Thickness(14, 0);
            _periods[i].Margin = new Thickness(0, 0, 8, 6);
            _periods[i].Classes.Add("sec-outline");
            _periods[i].Click += (_, _) =>
            {
                _period = index;
                MarkPeriod();
                LoadAsync().FireAndForget("переводы: период");
            };
            filters.Children.Add(_periods[i]);
        }
        _cashbox.Margin = new Thickness(0, 0, 8, 6);
        AutomationProperties.SetName(_cashbox, Tr.T("Касса", "Касса", "Cash desk", "Kasa", "Kassa"));
        _cashbox.SelectionChanged += (_, _) => { if (!_filling) LoadAsync().FireAndForget("переводы: касса"); };
        filters.Children.Add(_cashbox);
        MarkPeriod();

        // Панель отмены: причина обязательна; при 409 shift_closed — «Сделать обратный перевод».
        _voidReason.Watermark = CashTransferText.VoidReasonPrompt;
        AutomationProperties.SetName(_voidReason, CashTransferText.VoidReasonPrompt);
        _voidGo.Content = CashTransferText.VoidButton;
        _voidGo.Classes.Add("sec-primary");
        _voidGo.Click += (_, _) => VoidAsync().FireAndForget("переводы: отмена");
        _voidBack.Content = CashTransferText.Close;
        _voidBack.Classes.Add("sec-outline");
        _voidBack.Click += (_, _) => HideVoid();
        _reverse.Content = CashTransferText.Reverse;
        _reverse.Classes.Add("sec-outline");
        _reverse.Click += (_, _) =>
        {
            if (_voiding is { } t)
                NewTransferAsync(new CashTransferRequest(t.ToId, t.FromId, t.Amount, CashTransferText.ReverseComment(t))).FireAndForget("переводы: обратный");
        };
        var voidButtons = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var b in new[] { _voidGo, _reverse, _voidBack })
        {
            b.Margin = new Thickness(0, 8, 8, 0);
            voidButtons.Children.Add(b);
        }
        _voidPanel.Child = new StackPanel { Spacing = 8, Children = { _voidTitle, _voidReason, voidButtons } };
        _voidPanel.Bind(Border.BackgroundProperty, _voidPanel.GetResourceObservable("BrushPanel"));
        _voidPanel.Bind(Border.BorderBrushProperty, _voidPanel.GetResourceObservable("BrushBorder"));
        _voidPanel.Margin = new Thickness(0, 0, 0, 8);

        _status.Margin = new Thickness(0, 0, 0, 8);
        var top = new StackPanel { Children = { header, filters, _voidPanel, _status } };
        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = _list };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(20, 14, 20, 16) };
        root.Children.Add(top);
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        Content = root;
        _new.IsEnabled = _api is not null && CashTransferFeature.IsAvailable;
        Opened += (_, _) => StartAsync().FireAndForget("переводы: открытие");
    }

    private void MarkPeriod()
    {
        for (var i = 0; i < _periods.Length; i++)
        {
            _periods[i].Classes.Set("sec-primary", i == _period);
            _periods[i].Classes.Set("sec-outline", i != _period);
        }
    }

    private void ShowStatus(string text, bool danger, bool success = false)
    {
        _status.Text = text;
        _status.IsVisible = text.Length > 0;
        _status.Bind(TextBlock.ForegroundProperty, _status.GetResourceObservable(success ? "BrushSuccess" : danger ? "BrushDangerOnSoft" : "BrushTextSoft"));
    }

    private async Task StartAsync()
    {
        if (_api is null)
        {
            ShowStatus(CashTransferText.Session, true);
            return;
        }
        try
        {
            _cashboxes = (await _api.CashboxesAsync(_closing.Token).ConfigureAwait(true)).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_closing.IsCancellationRequested)
        {
            PosLogger.Log($"Переводы: кассы не получены ({ex.GetType().Name}).", "WARNING");
        }
        _filling = true;
        _cashbox.ItemsSource = new[] { CashTransferText.AllCashboxes }.Concat(_cashboxes.Select(c => c.Name)).ToList();
        _cashbox.SelectedIndex = 0;
        _filling = false;
        await LoadAsync().ConfigureAwait(true);
    }

    private CashTransferFilter Filter()
    {
        var today = ServerClock.Today;
        var from = _period switch { 0 => today, 1 => today.AddDays(-6), _ => today.AddDays(-29) };
        var box = _cashbox.SelectedIndex > 0 && _cashbox.SelectedIndex - 1 < _cashboxes.Count ? _cashboxes[_cashbox.SelectedIndex - 1].Id : null;
        return new CashTransferFilter(from, today, box);
    }

    internal async Task LoadAsync()
    {
        if (_api is null || _loading)
            return;
        _loading = true;
        _refresh.IsEnabled = false;
        ShowStatus(CashTransferText.Loading, false);
        try
        {
            var page = await _api.ListAsync(Filter(), _closing.Token).ConfigureAwait(true);
            _rows = page.Rows.ToList();
            Render();
            ShowStatus(_rows.Count == 0 ? CashTransferText.Empty : page.HasMore ? CashTransferText.More : "", false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_closing.IsCancellationRequested)
        {
            PosLogger.Log($"Переводы: история не получена ({ex.GetType().Name}: {(ex as ApiException)?.StatusCode}).", "WARNING");
            ShowStatus(ex is ApiException { StatusCode: 403 } ? CashTransferText.NoRights : ServerOutageMonitor.UserText(ex), true);
        }
        finally
        {
            _loading = false;
            _refresh.IsEnabled = true;
        }
    }

    private void Render()
    {
        _list.Children.Clear();
        foreach (var t in _rows)
            _list.Children.Add(Row(t));
    }

    private Control Row(CashTransfer t)
    {
        var som = Tr.T("сом", "сом", "som", "som", "so'm");
        var from = t.FromName.Length > 0 ? t.FromName : _cashboxes.FirstOrDefault(c => c.Id == t.FromId)?.Name ?? "—";
        var to = t.ToName.Length > 0 ? t.ToName : _cashboxes.FirstOrDefault(c => c.Id == t.ToId)?.Name ?? "—";
        var main = new ThemedText("NurFontBody") { Text = $"{from} → {to}", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var amount = new ThemedText("NurFontSubtitle") { Text = MoneyText.Amount(t.Amount) + " " + som, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        if (t.IsVoided)
            amount.TextDecorations = TextDecorations.Strikethrough;
        var details = new List<string>();
        if (t.CreatedAt is { } d)
            details.Add(d.ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        if (t.Author.Length > 0)
            details.Add(StaffNames.Show(t.Author));
        if (t.Comment.Length > 0)
            details.Add(t.Comment);
        if (t.IsVoided)
            details.Add(CashTransferText.Voided + (t.VoidReason.Length > 0 ? ": " + t.VoidReason : ""));
        var sub = new ThemedText("NurFontCaption") { Text = string.Join(" · ", details), TextWrapping = TextWrapping.Wrap };
        sub.Bind(TextBlock.ForegroundProperty, sub.GetResourceObservable("BrushTextSoft"));
        var text = new StackPanel { Spacing = 2, Children = { main, sub } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        grid.Children.Add(text);
        Grid.SetColumn(amount, 1);
        grid.Children.Add(amount);
        if (CashTransferRules.CanVoid(_ownerOrAdmin, t))
        {
            var cancel = new Button { Content = CashTransferText.VoidButton, MinHeight = 44, Padding = new Thickness(14, 0), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Tag = "transfer-void" };
            cancel.Classes.Add("sec-outline");
            AutomationProperties.SetName(cancel, CashTransferText.VoidButton + " " + MoneyText.Amount(t.Amount));
            cancel.Click += (_, _) => ShowVoid(t);
            Grid.SetColumn(cancel, 2);
            grid.Children.Add(cancel);
        }
        var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10), Child = grid, Tag = "transfer-row" };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("BrushPanel"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("BrushBorder"));
        if (t.IsVoided)
            card.Opacity = 0.7;
        return card;
    }

    private void ShowVoid(CashTransfer t)
    {
        if (!_ownerOrAdmin)
        {
            ShowStatus(CashTransferText.NoVoidRights, true);
            return;
        }
        _voiding = t;
        _voidTitle.Text = CashTransferText.VoidButton + ": " + MoneyText.Amount(t.Amount) + " " + Tr.T("сом", "сом", "som", "som", "so'm")
                          + (t.FromName.Length > 0 && t.ToName.Length > 0 ? $" ({t.FromName} → {t.ToName})" : "");
        _voidReason.Text = "";
        _voidReason.IsEnabled = _voidGo.IsEnabled = true;
        _voidGo.IsVisible = true;
        _reverse.IsVisible = false;
        _voidPanel.IsVisible = true;
        _status.IsVisible = false;
        _voidReason.Focus();
    }

    private void HideVoid()
    {
        _voiding = null;
        _voidPanel.IsVisible = false;
    }

    private async Task VoidAsync()
    {
        if (_api is null || _voiding is not { } t || !_voidGo.IsEnabled)
            return;
        var reason = (_voidReason.Text ?? "").Trim();
        if (reason.Length == 0)
        {
            ShowStatus(CashTransferText.VoidReasonPrompt + " — " + Tr.T("обязательно.", "милдеттүү.", "required.", "zorunlu.", "majburiy."), true);
            return;
        }
        _voidGo.IsEnabled = false;
        _voidReason.IsEnabled = false;
        try
        {
            await _api.VoidAsync(t.Id, reason, _closing.Token).ConfigureAwait(true);
            HideVoid();
            await LoadAsync().ConfigureAwait(true);
            ShowStatus(CashTransferText.Voided1, false, success: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !_closing.IsCancellationRequested)
        {
            var e = CashTransferError.Classify(ex);
            PosLogger.Log($"Переводы: отмена не прошла ({e.Kind}).", "WARNING");
            ShowStatus(e.Kind == CashTransferErrorKind.NoRights ? CashTransferText.NoVoidRights : CashTransferText.ErrorText(e), true);
            if (e.Kind == CashTransferErrorKind.ShiftClosed)
            {
                _voidGo.IsVisible = false;
                _reverse.IsVisible = CashTransferFeature.IsAvailable && t.FromId.Length > 0 && t.ToId.Length > 0;
            }
            else
            {
                _voidGo.IsEnabled = true;
                _voidReason.IsEnabled = true;
            }
        }
    }

    private async Task NewTransferAsync(CashTransferRequest? prefill)
    {
        if (_api is null)
            return;
        var ctx = CashTransferContext.Current(prefill) with { IsOwnerOrAdmin = _ownerOrAdmin };
        var window = new CashTransferWindow(_api, ctx);
        await PosDialogHost.ShowModalAsync(window, this).ConfigureAwait(true);
        if (window.Result is not null)
        {
            HideVoid();
            await LoadAsync().ConfigureAwait(true);
        }
    }
}
