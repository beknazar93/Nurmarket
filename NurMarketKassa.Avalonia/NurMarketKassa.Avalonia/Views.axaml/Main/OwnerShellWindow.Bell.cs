using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Core.Contracts;
using NurMarketKassa.Services;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>2026-12-03 (задача D, владелец: «колокольчик уведомлений, чтобы туда выходили уведомления об окончании срока годности и о количестве товаров на складе»).
/// Колокольчик — в полосе кнопок окна (виден в «Сводке», в разделах и у вида «Вкладки»), число — непрочитанные; панель по нажатию: просрочено, срок за 7 и 30 дней
/// (по партиям, где сервер их отдаёт), «в минусе», «нет в наличии», «заканчивается». Нажатие на уведомление открывает товар на «Складе», на «Открыть на складе» —
/// фильтр. В «Требует внимания» сводки — три числа «Сроки / Заканчивается / Нет в наличии». Расчёт — <see cref="StockNotificationCenter"/> по каталогу в памяти и
/// справочнику сроков <see cref="ProductExpiryIndex"/> (кеш 5 минут; колокольчик сам спрашивает при открытии программы, панели и раз в 15 минут).</summary>
public partial class OwnerShellWindow
{
    /// <summary>Сколько строк одной группы показать в панели (остальные — «Ещё N — на складе»): тысячи строк не строим.</summary>
    internal const int NoticeRowsPerGroup = 15;

    private const double BellWidth = 46;

    /// <summary>Сколько колокольчик занимает в шапке (скрыт — нисколько).</summary>
    private double BellRoom => _bellButton is { IsVisible: true } && !TabsMenu ? BellWidth : 0;

    private StockNotificationCenter? _noticeCenter;
    private StockNoticeSnapshot _noticeSnapshot = StockNoticeSnapshot.Empty;
    private Button? _bellButton;
    private Border? _bellBadge;
    private TextBlock? _bellCount;
    private Flyout? _bellFlyout;
    private DockPanel? _noticePanel;
    private TextBlock? _noticeTitle;
    private Button? _noticeReadAll;
    private TextBlock? _noticeStatus;
    private StackPanel? _noticeList;
    private readonly Button?[] _attnChips = new Button?[3];

    private void AttachNotifications()
    {
        var icon = new Avalonia.Controls.Shapes.Path
        {
            Classes = { "btnIcon" },
            Data = Geometry.Parse("M12,3 A6,6 0 0 0 6,9 V14 L4,17 H20 L18,14 V9 A6,6 0 0 0 12,3 Z M10,20 A2,2 0 0 0 14,20"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _bellCount = new NurMarketKassa.AvaloniaHost.Controls.ThemedText("NurFontMicro") { FontWeight = FontWeight.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _bellBadge = new Border
        {
            Name = "NotificationsBadge",
            Child = _bellCount,
            MinWidth = 18,
            Height = 18,
            Padding = new Thickness(4, 0),
            CornerRadius = new CornerRadius(9),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 3, 1, 0),
            IsHitTestVisible = false,
            IsVisible = false,
        };
        UseBrush(_bellBadge, Border.BackgroundProperty, "BrushDanger");
        _noticeTitle = new ThemedText("NurFontSubtitle") { FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        UseBrush(_noticeTitle, TextBlock.ForegroundProperty, "BrushText", this);
        _bellFlyout = new Flyout { Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedRight };
        _bellFlyout.Opening += (_, _) =>
        {
            EnsureNoticePanel();
            RecalcNotifications();
            RenderNoticePanel();
            _ = RefreshNoticeExpiryAsync();
        };
        _bellButton = new Button
        {
            Name = "NotificationsBell",
            Classes = { "iconBtn" },
            Content = new Panel { Width = 44, Height = 44, Children = { icon, _bellBadge } },
            Flyout = _bellFlyout,
            Margin = new Thickness(0, 0, 2, 0),
            IsVisible = false,
        };
        CaptionButtons.Children.Insert(0, _bellButton);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };
        timer.Tick += (_, _) =>
        {
            if (SyncCenter.IsQuiet() || ServerOutageMonitor.IsOutage)
                RecalcNotifications(); // в простое и без связи сервер не спрашиваем: пересчёт по тому, что есть (день мог смениться)
            else
                _ = RefreshNoticeExpiryAsync();
        };
        void OnAccess() => Dispatcher.UIThread.Post(RecalcNotifications);
        void OnLanguage() => Dispatcher.UIThread.Post(ShowNoticeState);
        PermissionRecheck.PermissionsChanged += OnAccess;
        Tr.LanguageChanged += OnLanguage;
        Opened += (_, _) =>
        {
            timer.Start();
            RecalcNotifications();
            _ = RefreshNoticeExpiryAsync();
        };
        Closed += (_, _) =>
        {
            timer.Stop();
            _bellFlyout.Hide();
            PermissionRecheck.PermissionsChanged -= OnAccess;
            Tr.LanguageChanged -= OnLanguage;
        };
    }

    /// <summary>Остатки и сроки видит тот, кому открыт «Склад» (то же право, что у пункта меню).</summary>
    private static bool CanSeeNotices()
    {
        try
        {
            return App.GetRequiredService<IPermissionService>().HasPermission(PosPermissions.ViewProducts);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Уведомления склада: права не прочитаны ({ex.Message}).", "WARNING");
            return false;
        }
    }

    private async Task RefreshNoticeExpiryAsync()
    {
        if (_loggingOut || !CanSeeNotices())
            return;
        try
        {
            await ProductExpiryIndex.RefreshAsync(false, _cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Уведомления склада: сроки годности не обновлены ({ex.Message}).", "WARNING");
        }
        if (_loggingOut)
            return;
        RecalcNotifications();
        RenderAttention();
    }

    /// <summary>Пересчёт по каталогу в памяти и известным срокам; запросов к серверу нет.</summary>
    private void RecalcNotifications()
    {
        if (_loggingOut || _bellButton is null)
            return;
        try
        {
            _noticeCenter ??= new StockNotificationCenter();
            _noticeSnapshot = _noticeCenter.Refresh(CatalogCacheService.Products.ToArray(),
                ProductExpiryIndex.IsLoaded ? ProductExpiryIndex.Rows : null, ProductExpiryIndex.LoadedAtUtc, ServerClock.Today); // 2026-12-24 (аудит владельца №15, п. 6): сроки годности — по дню сервера
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"Уведомления склада не пересчитаны ({ex.Message}).", "WARNING");
        }
        ShowNoticeState();
    }

    /// <summary>Значок колокольчика, три числа в «Требует внимания» и открытая панель — по последнему расчёту.</summary>
    private void ShowNoticeState()
    {
        if (_bellButton is null || _bellBadge is null || _bellCount is null)
            return;
        var visible = CanSeeNotices();
        var visibilityChanged = _bellButton.IsVisible != visible;
        _bellButton.IsVisible = visible;
        var unread = _noticeSnapshot.Unread;
        _bellBadge.IsVisible = unread > 0;
        _bellCount.Text = unread > 99 ? "99+" : unread.ToString();
        var name = unread > 0
            ? Tr.T($"Уведомления: непрочитанных {unread}", $"Билдирмелер: окулбаганы {unread}", $"Notifications: {unread} unread", $"Bildirimler: {unread} okunmamış", $"Bildirishnomalar: {unread} ta o'qilmagan")
            : Tr.T("Уведомления: сроки годности и остатки", "Билдирмелер: жарактуулук мөөнөттөрү жана калдыктар", "Notifications: expiry and stock", "Bildirimler: son kullanma ve stok", "Bildirishnomalar: muddatlar va qoldiqlar");
        ToolTip.SetTip(_bellButton, name);
        Avalonia.Automation.AutomationProperties.SetName(_bellButton, name);
        ShowAttentionSummary(visible);
        if (visibilityChanged)
            FitHeaderTools();
        if (_bellFlyout is { IsOpen: true })
            RenderNoticePanel();
    }

    /// <summary>«Требует внимания»: «Сроки: N · Заканчивается: M · Нет в наличии: K» — нажатие открывает «Склад» с этим фильтром.</summary>
    private void ShowAttentionSummary(bool visible)
    {
        if (AttentionSummary is null)
            return;
        AttentionSummary.IsVisible = visible;
        if (!visible)
            return;
        var s = _noticeSnapshot;
        var c = s.Counts;
        var expiry = s.ExpiryLoaded ? c.ExpiryProducts.ToString("N0", UiCulture) : "—";
        var low = s.StockLoaded ? c.Low.ToString("N0", UiCulture) : "—";
        var none = s.StockLoaded ? c.OutOfStock.ToString("N0", UiCulture) : "—";
        var expired = s.Notices.Any(n => n.Kind == StockNoticeKind.Expired);
        SetAttentionChip(0, "AttnChipExpiry", StockNoticeKind.Expired, "expiry",
            Tr.T($"Сроки: {expiry}", $"Мөөнөттөр: {expiry}", $"Expiry: {expiry}", $"SKT: {expiry}", $"Muddatlar: {expiry}"),
            expired ? "BrushDanger" : c.ExpiryProducts > 0 ? "BrushWarning" : "BrushBorderStrong",
            Tr.T("Просроченные товары и те, чей срок кончается в ближайшие 30 дней", "Мөөнөтү өткөн жана 30 күндө бүтө турган товарлар", "Expired products and those expiring within 30 days",
                "Süresi geçmiş ve 30 gün içinde dolacak ürünler", "Muddati o'tgan va 30 kunda tugaydigan mahsulotlar"));
        SetAttentionChip(1, "AttnChipLow", StockNoticeKind.Low, "low",
            Tr.T($"Заканчивается: {low}", $"Түгөнүп баратат: {low}", $"Running low: {low}", $"Azalan: {low}", $"Tugayapti: {low}"),
            c.Low > 0 ? "BrushWarning" : "BrushBorderStrong",
            Tr.T("Остаток больше нуля и не выше «Минимального остатка» товара", "Калдык нөлдөн көп жана товардын «Минималдуу калдыгынан» жогору эмес",
                "Stock above zero and at or below the product's minimum", "Stok sıfırın üstünde ve ürünün asgari miktarında veya altında", "Qoldiq noldan katta va mahsulotning minimal qoldig'idan oshmaydi"));
        SetAttentionChip(2, "AttnChipOut", StockNoticeKind.OutOfStock, "out",
            Tr.T($"Нет в наличии: {none}", $"Калдыкта жок: {none}", $"Out of stock: {none}", $"Stokta yok: {none}", $"Mavjud emas: {none}"),
            c.OutOfStock > 0 ? "BrushDanger" : "BrushBorderStrong",
            Tr.T("Остаток ноль или меньше нуля", "Калдык нөл же нөлдөн аз", "Stock is zero or below", "Stok sıfır veya altında", "Qoldiq nol yoki undan kam"));
    }

    private void SetAttentionChip(int index, string name, StockNoticeKind kind, string filter, string text, string dotKey, string tip)
    {
        if (_attnChips[index] is not { } chip)
        {
            var dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
            var label = new NurMarketKassa.AvaloniaHost.Controls.ThemedText("NurFontSmall") { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            UseBrush(label, TextBlock.ForegroundProperty, "BrushText");
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto"), Children = { dot, label } };
            label.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(label, 1);
            chip = _attnChips[index] = new Button { Name = name, Classes = { "attnRow" }, Content = row, MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 8, 8) };
            chip.Click += (_, _) => OpenNoticeInWarehouse(kind, null);
            AttentionSummary.Children.Add(chip);
        }
        var grid = (Grid)chip.Content!;
        var ellipse = (Ellipse)grid.Children[0];
        if (!Equals(ellipse.Tag, dotKey))
        {
            ellipse.Tag = dotKey;
            UseBrush(ellipse, Shape.FillProperty, dotKey);
        }
        ((TextBlock)grid.Children[1]).Text = text;
        chip.Tag = filter;
        ToolTip.SetTip(chip, tip);
        Avalonia.Automation.AutomationProperties.SetName(chip, text);
    }

    private void EnsureNoticePanel()
    {
        if (_noticePanel is not null || _bellFlyout is null || _noticeTitle is null)
            return;
        // Шапка панели: заголовок и «Прочитать все» в своих колонках, подпись «на какое время» — отдельной строкой (ничего не налезает на ky/uz).
        _noticeReadAll = new Button { Name = "NotificationsReadAll", Classes = { "link" }, MinHeight = 40, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        _noticeReadAll.Click += (_, _) =>
        {
            if (_noticeCenter is null)
                return;
            _noticeSnapshot = _noticeCenter.MarkAllRead();
            ShowNoticeState();
        };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        head.Children.Add(_noticeTitle);
        Grid.SetColumn(_noticeReadAll, 1);
        head.Children.Add(_noticeReadAll);
        _noticeStatus = new ThemedText("NurFontCaption") { Name = "NotificationsStatus", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
        UseBrush(_noticeStatus, TextBlock.ForegroundProperty, "BrushTextSoft", this);
        _noticeList = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 4, 0) };
        _noticePanel = new DockPanel { Name = "NotificationsPanel" };
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(_noticeStatus, Dock.Top);
        _noticePanel.Children.Add(head);
        _noticePanel.Children.Add(_noticeStatus);
        _noticePanel.Children.Add(new ScrollViewer { Content = _noticeList, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _bellFlyout.Content = _noticePanel;
    }

    private void RenderNoticePanel()
    {
        if (_noticePanel is null || _noticeList is null || _noticeTitle is null || _noticeStatus is null || _noticeReadAll is null)
            return;
        var s = _noticeSnapshot;
        // Поля окошка Flyout — по 16 с каждой стороны и не шире 456: панель помещается и в 1024×600, и на телефоне.
        _noticePanel.Width = Math.Clamp(Bounds.Width - 56, 260, 420);
        _noticePanel.MaxHeight = Math.Max(240, Math.Min(640, Bounds.Height - 140));
        _noticeTitle.Text = Tr.T("Уведомления", "Билдирмелер", "Notifications", "Bildirimler", "Bildirishnomalar");
        _noticeReadAll.Content = Tr.T("Прочитать все", "Баарын окуу", "Mark all read", "Tümünü okundu say", "Barchasini o'qish");
        _noticeReadAll.IsEnabled = s.Unread > 0;
        _noticeStatus.Text = NoticeStatusText(s);
        _noticeList.Children.Clear();
        foreach (var group in s.Notices.GroupBy(n => n.Kind).OrderBy(g => g.Key))
        {
            var items = group.OrderBy(n => s.IsRead(n) ? 1 : 0).ToList(); // непрочитанные — первыми, внутри — прежний порядок
            _noticeList.Children.Add(NoticeGroupHeader(group.Key, items.Count));
            foreach (var notice in items.Take(NoticeRowsPerGroup))
                _noticeList.Children.Add(NoticeRow(notice, s.IsRead(notice)));
            if (items.Count > NoticeRowsPerGroup)
            {
                var rest = items.Count - NoticeRowsPerGroup;
                _noticeList.Children.Add(NoticeText(Tr.T($"Ещё {rest} — на «Складе»", $"Дагы {rest} — «Кампада»", $"{rest} more — in Warehouse", $"{rest} tane daha — Depoda", $"Yana {rest} ta — Omborda"), 12.5, "BrushTextSoft"));
            }
        }
        if (s.Notices.Count == 0)
            _noticeList.Children.Add(NoticeText(
                s.StockLoaded && s.ExpiryLoaded
                    ? Tr.T("Уведомлений нет: сроки и остатки в порядке.", "Билдирме жок: мөөнөттөр жана калдыктар жайында.", "No notifications: expiry and stock are fine.", "Bildirim yok: son kullanma ve stok yolunda.", "Bildirishnoma yo'q: muddatlar va qoldiqlar joyida.")
                    : Tr.T("Данные ещё не получены.", "Маалымат азырынча алына элек.", "No data yet.", "Henüz veri yok.", "Ma'lumot hali olinmagan."),
                14, "BrushTextSoft"));
    }

    private string NoticeStatusText(StockNoticeSnapshot s)
    {
        static string At(DateTime utc) => utc.ToLocalTime().ToString("dd.MM HH:mm");
        var stock = !s.StockLoaded
            ? Tr.T("остатки ещё не загружены", "калдыктар жүктөлө элек", "stock not loaded yet", "stok henüz yüklenmedi", "qoldiqlar hali yuklanmagan")
            : CatalogCacheService.LastSyncTime is { } synced
                ? Tr.T($"остатки на {At(synced)}", $"калдыктар {At(synced)} боюнча", $"stock as of {At(synced)}", $"stok {At(synced)} itibarıyla", $"qoldiqlar {At(synced)} holatiga")
                : Tr.T("остатки из сохранённого каталога", "калдыктар сакталган каталогдон", "stock from the saved catalog", "stok kayıtlı katalogdan", "qoldiqlar saqlangan katalogdan");
        var expiry = s.ExpiryAtUtc is { } at
            ? Tr.T($"сроки на {At(at)}", $"мөөнөттөр {At(at)} боюнча", $"expiry as of {At(at)}", $"son kullanma {At(at)} itibarıyla", $"muddatlar {At(at)} holatiga")
            : Tr.T("сроки ещё не получены", "мөөнөттөр азырынча алына элек", "expiry not received yet", "son kullanma henüz alınmadı", "muddatlar hali olinmagan");
        var offline = _offline || ServerOutageMonitor.IsOutage || OfflineModeHelper.SellLocally || SessionExpiryMonitor.IsExpired;
        var text = char.ToUpper(stock[0]) + stock[1..] + " · " + expiry;
        return offline ? Tr.T("Нет связи с сервером. ", "Сервер менен байланыш жок. ", "No server connection. ", "Sunucu bağlantısı yok. ", "Server bilan aloqa yo'q. ") + text : text;
    }

    private TextBlock NoticeText(string text, double size, string brush)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 2, 0, 2) };
        UseBrush(block, TextBlock.ForegroundProperty, brush);
        return block;
    }

    private Control NoticeGroupHeader(StockNoticeKind kind, int count)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 6, 0, 0) };
        var title = new ThemedText("NurFontBody") { Text = $"{StockNotifications.KindTitle(kind)} · {count.ToString("N0", UiCulture)}", FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        UseBrush(title, TextBlock.ForegroundProperty, "BrushText");
        grid.Children.Add(title);
        var open = new Button { Name = "NoticeGroupOpen", Classes = { "link" }, MinHeight = 40, Margin = new Thickness(8, 0, 0, 0), Tag = kind, Content = Tr.T("Открыть ›", "Ачуу ›", "Open ›", "Aç ›", "Ochish ›") };
        Avalonia.Automation.AutomationProperties.SetName(open, StockNotifications.KindTitle(kind) + " — " + Tr.T("открыть на складе", "кампадан ачуу", "open in warehouse", "depoda aç", "omborda ochish"));
        open.Click += (_, _) => OpenNoticeInWarehouse(kind, null);
        Grid.SetColumn(open, 1);
        grid.Children.Add(open);
        return grid;
    }

    private Control NoticeRow(StockNotice notice, bool read)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 10, 0), Opacity = read ? 0 : 1 };
        UseBrush(dot, Shape.FillProperty, notice.Kind is StockNoticeKind.Expired or StockNoticeKind.Negative or StockNoticeKind.OutOfStock ? "BrushDanger" : "BrushWarning");
        grid.Children.Add(dot);
        var texts = new StackPanel { Spacing = 2 };
        var head = new ThemedText("NurFontBody") { Text = notice.Title, FontWeight = read ? FontWeight.Normal : FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
        UseBrush(head, TextBlock.ForegroundProperty, "BrushText");
        var sub = new ThemedText("NurFontCaption") { Text = StockNotifications.Details(notice), TextWrapping = TextWrapping.Wrap };
        UseBrush(sub, TextBlock.ForegroundProperty, "BrushTextSoft");
        texts.Children.Add(head);
        texts.Children.Add(sub);
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        var button = new Button { Name = "NoticeRow", Classes = { "attnRow" }, Content = grid, Tag = notice, MinHeight = 44, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        Avalonia.Automation.AutomationProperties.SetName(button, notice.Title + " — " + sub.Text);
        button.Click += (_, _) =>
        {
            if (_noticeCenter is not null)
                _noticeSnapshot = _noticeCenter.MarkRead([notice]);
            OpenNoticeInWarehouse(notice.Kind, notice.ProductId);
            ShowNoticeState();
        };
        return button;
    }

    /// <summary>«Склад» — тем же пунктом меню (права проверяет он): с товаром в поиске или с фильтром наличия / «Срок годности».</summary>
    private void OpenNoticeInWarehouse(StockNoticeKind kind, string? productId)
    {
        _bellFlyout?.Hide();
        if (!_navButtons.TryGetValue("warehouse", out var nav))
            return;
        nav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (_activeSection is not { Key: "warehouse", Window: WarehouseWindow warehouse })
            return;
        if (productId is not null && CatalogCacheService.FindProductById(productId) is { } product && warehouse.SelectNavTab("products"))
        {
            warehouse.ShowProduct(product);
            return;
        }
        warehouse.ApplyNavFilterWhenReady(NoticeWarehouseFilter(kind));
    }

    /// <summary>Фильтр «Склада» для группы: сроки — «Срок годности», «заканчивается» — он же, «нет в наличии» и «в минусе» — «Нет в наличии» (остаток ноль и меньше).</summary>
    internal static string NoticeWarehouseFilter(StockNoticeKind kind) => kind switch
    {
        StockNoticeKind.Low => "low",
        StockNoticeKind.OutOfStock or StockNoticeKind.Negative => "out",
        _ => "expiry",
    };
}
