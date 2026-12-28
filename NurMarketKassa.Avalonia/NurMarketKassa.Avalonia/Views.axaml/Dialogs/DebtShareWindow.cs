using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Services;
using NurMarketKassa.Services.Api;

namespace NurMarketKassa.AvaloniaHost.Views.Dialogs;

/// <summary>2026-12-28: один чек долга в окне «Поделиться долгом». SaleId пуст — долг без чека; Known = false — точный остаток не получен.</summary>
public sealed record DebtShareRow(string SaleId, DebtShareText.Receipt Receipt, bool Known = true);

/// <summary>2026-12-28: данные окна. Complete = false — часть долгов не получена, «Общий долг» предлагать нельзя.</summary>
public sealed record DebtShareData(IReadOnlyList<DebtShareRow> Rows, bool Complete, string Language, bool Refused);

/// <summary>2026-12-28, владелец: «Добавь возможность поделиться долгом клиента с должником… выбрать 1 чек долга или несколько или общую».
/// Слева — «Общий долг» и чеки с флажками, справа — предпросмотр текста на языке клиента. Само ничего не отправляет: WhatsApp и Telegram
/// открываются с готовым текстом, «Отправить» нажимает человек.</summary>
public sealed class DebtShareWindow : Window
{
    private readonly string _clientId;
    private readonly string _name;
    private readonly string? _phone;
    private readonly Func<CancellationToken, Task<DebtShareData>> _load;
    private readonly Func<string, CancellationToken, Task<JsonElement>> _sale;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, IReadOnlyList<DebtShareText.Item>> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _itemsRequested = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _itemsThrottle = new(3);
    private readonly List<(DebtShareRow Row, CheckBox Box)> _boxes = new();

    private readonly CheckBox _general = new() { Name = "DebtShareGeneral", MinHeight = 44 };
    private readonly StackPanel _list = new() { Spacing = 2 };
    private readonly SelectableTextBlock _preview = new() { Name = "DebtSharePreview", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _note = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _hint = new ThemedText("NurFontCaption") { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _all;
    private readonly Button _whatsApp;
    private readonly Button _telegram;
    private readonly Button _copy;
    private readonly Button _share;

    private DebtShareData? _data;
    private bool _syncing;

    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    public DebtShareWindow() : this("", "", null)
    {
    }

    public DebtShareWindow(string clientId, string name, string? phone,
        Func<CancellationToken, Task<DebtShareData>>? load = null, Func<string, CancellationToken, Task<JsonElement>>? sale = null)
    {
        _clientId = clientId ?? "";
        _name = name ?? "";
        _phone = phone;
        _load = load ?? (ct => LoadAsync(_clientId, ct));
        _sale = sale ?? ((id, ct) => App.GetRequiredService<ISalesApiService>().PosSaleGetAsync(id, ct));

        Title = T("Поделиться долгом", "Карызды бөлүшүү", "Share the debt", "Borcu paylaş", "Qarzni ulashish");
        if (_name.Length > 0)
            Title += " — " + _name;
        Width = 920;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        Bind(BackgroundProperty, this.GetResourceObservable("DialogWindowBackground"));
        Bind(TransparencyLevelHintProperty, this.GetResourceObservable("DialogTransparencyHint"));

        _general.Content = RowContent(T("Общий долг", "Жалпы карыз", "Total debt", "Toplam borç", "Umumiy qarz"), "");
        _general.IsCheckedChanged += General_Changed;

        _all = SecondaryButton("DebtShareAll", T("Выбрать все", "Баарын тандоо", "Select all", "Tümünü seç", "Hammasini tanlash"));
        _all.HorizontalAlignment = HorizontalAlignment.Stretch;
        _all.HorizontalContentAlignment = HorizontalAlignment.Center;
        _all.Click += async (_, _) =>
        {
            SelectAll();
            await LoadItemsAsync().ConfigureAwait(true);
        };

        var left = new DockPanel();
        var top = new StackPanel { Spacing = 6, Children = { _general, _all } };
        DockPanel.SetDock(top, Dock.Top);
        left.Children.Add(top);
        left.Children.Add(new ScrollViewer { Content = _list, Margin = new Thickness(0, 8, 0, 0) });

        var caption = Soft(new ThemedText("NurFontCaption")
        {
            Text = T("Текст сообщения", "Билдирүүнүн тексти", "Message text", "Mesaj metni", "Xabar matni"),
            FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 6),
        });
        ThemedText.Font(_preview, "NurFontBody");
        _preview.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("BrushText"));
        var paper = new Border
        {
            Padding = new Thickness(12), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            Child = new ScrollViewer { Content = _preview },
        };
        paper.Bind(Border.BorderBrushProperty, this.GetResourceObservable("BrushBorder"));
        paper.Bind(Border.BackgroundProperty, this.GetResourceObservable("BrushSurfaceSubtle"));
        var right = new DockPanel();
        DockPanel.SetDock(caption, Dock.Top);
        DockPanel.SetDock(_note, Dock.Bottom);
        right.Children.Add(caption);
        right.Children.Add(_note);
        right.Children.Add(paper);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("360,16,*"), Children = { left, right } };
        Grid.SetColumn(right, 2);

        var close = new Button { Content = T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"), IsCancel = true };
        close.Classes.Add("modal-cancel");
        close.Click += (_, _) => Close();
        _copy = SecondaryButton("DebtShareCopy", T("Копировать", "Көчүрүү", "Copy", "Kopyala", "Nusxalash"));
        _copy.Click += async (_, _) => await CopyAsync().ConfigureAwait(true);
        _share = SecondaryButton("DebtShareSystem", T("Поделиться…", "Бөлүшүү…", "Share…", "Paylaş…", "Ulashish…"));
        _share.IsVisible = PlatformLauncher.CanShareText; // системное окно «Поделиться» есть только на Android
        _share.Click += async (_, _) => await SendAsync("WhatsApp / Telegram", () => PlatformLauncher.ShareText(FullText)).ConfigureAwait(true);
        _telegram = SecondaryButton("DebtShareTelegram", "Telegram");
        _telegram.Click += async (_, _) => await SendAsync("Telegram", () => PlatformLauncher.OpenUrl(TelegramUrl(LinkText))).ConfigureAwait(true);
        _whatsApp = new Button { Name = "DebtShareWhatsApp", Content = "WhatsApp", IsDefault = false };
        _whatsApp.Classes.Add("modal-primary");
        ToolTip.SetShowOnDisabled(_whatsApp, true);
        _whatsApp.Click += async (_, _) => await SendAsync("WhatsApp", () => PlatformLauncher.OpenUrl(DebtWhatsAppLink.BuildUrl(_phone, LinkText))).ConfigureAwait(true);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { close, _copy, _share, _telegram, _whatsApp } };
        Soft(_hint);
        Soft(_note);
        if (DebtWhatsAppLink.NormalizePhone(phone) is null)
        {
            var reason = DebtWhatsAppButton.DisabledReason(_clientId.Length > 0, phone);
            _hint.Text = string.IsNullOrWhiteSpace(phone)
                ? T("WhatsApp: у клиента нет телефона.", "WhatsApp: кардардын телефону жок.", "WhatsApp: the customer has no phone.", "WhatsApp: müşterinin telefonu yok.", "WhatsApp: mijozning telefoni yo'q.")
                : T("WhatsApp: номер клиента не похож на телефонный.", "WhatsApp: кардардын номери телефонго окшобойт.", "WhatsApp: the number doesn't look like a phone.", "WhatsApp: numara telefona benzemiyor.", "WhatsApp: raqam telefonga o'xshamaydi.");
            ToolTip.SetTip(_whatsApp, reason);
        }

        _hintBase = _hint.Text ?? ""; // 2026-12-29 (живая проверка): «Скопировано» не должно оставаться после смены выбора чеков
        Content = new ModalShell
        {
            Margin = new Thickness(16), Title = Title, Footer = buttons, Hint = _hint, ScreenHeightShare = 1.0,
            ContentScroll = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = body,
        };

        UpdatePreview();
        Opened += async (_, _) =>
        {
            this.FitToScreen();
            await FillAsync().ConfigureAwait(true);
        };
        Closed += (_, _) => _cts.Cancel();
    }

    /// <summary>Полный текст — в предпросмотре, «Копировать» и системном «Поделиться».</summary>
    internal string FullText => BuildRequest() is { } r ? DebtShareText.Build(r, _data!.Language) : "";

    /// <summary>Текст для ссылки WhatsApp / Telegram — при большом объёме сокращённый.</summary>
    internal string LinkText => BuildRequest() is { } r ? DebtShareText.BuildForLink(r, _data!.Language) : "";

    internal static string TelegramUrl(string text) => "https://t.me/share/url?url=&text=" + Uri.EscapeDataString(text);

    /// <summary>Долги клиента тем же разбором, что у окон оплаты («Оплата долга»): чеки с точным остатком по сделкам и долг без чека.</summary>
    private static async Task<DebtShareData> LoadAsync(string clientId, CancellationToken ct)
    {
        var salesApi = App.GetRequiredService<ISalesApiService>();
        var raw = await salesApi.PosDebtSalesWithReturnedAsync(clientId, ct).ConfigureAwait(true);
        var rows = await PayDebtDialog.LoadDebtRowsAsync(salesApi, clientId, raw, ct).ConfigureAwait(true);
        var complete = true;
        rows.AddRange(await PayDebtDialog.LoadNoSaleDebtRowsAsync(clientId, rows, ct, () => complete = false).ConfigureAwait(true));
        var (lang, refused) = await DebtWhatsAppButton.LoadMessagePrefsAsync(clientId).ConfigureAwait(true);
        return new DebtShareData(ToShareRows(rows, raw), complete, lang, refused);
    }

    /// <summary>Строки «Оплаты долга» → чеки сообщения. «Сумма» — total чека из списка сервера; у чека с частичным возвратом её не показываем
    /// (разница с остатком не равна «оплачено»).</summary>
    internal static List<DebtShareRow> ToShareRows(IReadOnlyList<DebtSaleRow> rows, IReadOnlyList<JsonElement> raw)
    {
        var sales = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var sale in raw)
            if (sale.ValueKind == JsonValueKind.Object && sale.TryGetProperty("id", out var id))
                sales[id.ToString()] = sale;
        var result = new List<DebtShareRow>();
        foreach (var row in rows.OrderByDescending(r => r.CreatedAt))
        {
            if (!row.RemainingUnknown && row.Amount <= 0.005)
                continue; // погашен
            decimal? total = null;
            IReadOnlyList<DebtShareText.Item>? items = null;
            var found = sales.TryGetValue(row.Id, out var sale);
            if (row.IsNoSale)
                total = row.OriginalAmount > 0 ? QuantityRules.RoundMoney(QuantityRules.ToMoneyDecimal(row.OriginalAmount)) : null;
            else if (found && !(sale.TryGetProperty("status", out var status) && status.ToString() == "partially_returned"))
            {
                if (sale.TryGetProperty("total", out var t) && decimal.TryParse(t.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                    total = parsed;
            }
            if (found && DebtShareText.ParseItems(sale) is { Count: > 0 } parsedItems)
                items = parsedItems;
            var date = row.CreatedAt == default ? (DateTime?)null : row.CreatedAt.LocalDateTime;
            result.Add(new DebtShareRow(row.IsNoSale ? "" : row.Id,
                new DebtShareText.Receipt(row.Number, date, total, row.AmountMoney, row.IsNoSale, items), !row.RemainingUnknown));
        }
        return result;
    }

    private async Task FillAsync()
    {
        _preview.Text = T("Загружаем долги…", "Карыздар жүктөлүүдө…", "Loading debts…", "Borçlar yükleniyor…", "Qarzlar yuklanmoqda…");
        try
        {
            _data = await _load(_cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Долги, «Поделиться»: долги клиента не получены ({ex.GetType().Name}: {ex.Message}).", "WARNING");
            _preview.Text = T("Долги не загрузились. Проверьте связь, закройте окно и откройте снова.", "Карыздар жүктөлгөн жок. Байланышты текшерип, терезени жаап кайра ачыңыз.",
                "Debts didn't load. Check the connection, close the window and open it again.", "Borçlar yüklenemedi. Bağlantıyı kontrol edip pencereyi kapatıp yeniden açın.",
                "Qarzlar yuklanmadi. Aloqani tekshiring, oynani yopib qayta oching.");
            return;
        }

        _boxes.Clear();
        _list.Children.Clear();
        foreach (var row in _data.Rows)
        {
            var r = row.Receipt;
            var title = r.NoSale ? T("Долг без чека", "Чексиз карыз", "Debt without a receipt", "Fişsiz borç", "Cheksiz qarz")
                : r.Number.Length > 0 ? T("Чек", "Чек", "Receipt", "Fiş", "Chek") + " №" + r.Number : T("Чек", "Чек", "Receipt", "Fiş", "Chek");
            if (r.Date is { } date)
                title += " · " + date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
            var sum = row.Known
                ? T("остаток ", "калдык ", "left ", "kalan ", "qoldiq ") + MoneyText.Som(r.Left)
                : T("остаток уточняется", "калдык такталууда", "balance being checked", "bakiye kontrol ediliyor", "qoldiq aniqlanmoqda");
            var box = new CheckBox { Content = RowContent(title, sum), MinHeight = 44, IsEnabled = row.Known };
            box.IsCheckedChanged += async (sender, e) =>
            {
                Receipt_Changed(sender, e);
                await LoadItemsAsync().ConfigureAwait(true);
            };
            _boxes.Add((row, box));
            _list.Children.Add(box);
        }

        var generalAllowed = _data.Complete && _data.Rows.Count > 0 && _data.Rows.All(r => r.Known);
        _general.IsEnabled = generalAllowed;
        _general.Content = RowContent(T("Общий долг", "Жалпы карыз", "Total debt", "Toplam borç", "Umumiy qarz"),
            generalAllowed ? MoneyText.Som(_data.Rows.Sum(r => r.Receipt.Left))
            : _data.Rows.Count == 0 ? T("долгов нет", "карыз жок", "no debts", "borç yok", "qarz yo'q")
            : T("не все суммы получены", "суммалардын баары алынган жок", "not all amounts received", "tutarların hepsi alınamadı", "barcha summalar olinmadi"));
        _general.IsChecked = generalAllowed;
        UpdatePreview();
    }

    private void General_Changed(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_syncing)
            return;
        if (_general.IsChecked == true)
        {
            _syncing = true;
            foreach (var (_, box) in _boxes)
                box.IsChecked = false;
            _syncing = false;
        }
        UpdatePreview();
    }

    private void Receipt_Changed(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_syncing)
            return;
        if (sender is CheckBox { IsChecked: true })
        {
            _syncing = true;
            _general.IsChecked = false;
            _syncing = false;
        }
        UpdatePreview();
    }

    private void SelectAll()
    {
        _syncing = true;
        _general.IsChecked = false;
        foreach (var (row, box) in _boxes)
            box.IsChecked = row.Known;
        _syncing = false;
        UpdatePreview();
    }

    /// <summary>Позиций в списке чеков нет — берём из карточки выбранного чека (по три запроса сразу). Не получилось — сообщение без позиций.</summary>
    private Task LoadItemsAsync() => Task.WhenAll(_boxes
        .Where(b => b.Box.IsChecked == true && b.Row.SaleId.Length > 0 && b.Row.Receipt.Items is null && _itemsRequested.Add(b.Row.SaleId))
        .Select(async b =>
        {
            var id = b.Row.SaleId;
            try
            {
                await _itemsThrottle.WaitAsync(_cts.Token).ConfigureAwait(true);
                try
                {
                    _items[id] = DebtShareText.ParseItems(await _sale(id, _cts.Token).ConfigureAwait(true));
                }
                finally
                {
                    _itemsThrottle.Release();
                }
                UpdatePreview();
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _itemsRequested.Remove(id);
                PosLogger.Log($"Долги, «Поделиться»: позиции чека не получены ({ex.GetType().Name}).", "WARNING");
            }
        }).ToList());

    private DebtShareText.Request? BuildRequest()
    {
        if (_data is null)
            return null;
        var shop = CompanyInfoService.ShopDisplayName();
        if (_general.IsChecked == true)
        {
            // Дата «долг с» — без строк «на проверку», если есть другие (они в сумму входят, как у сервера).
            var dated = _data.Rows.Where(r => r.Receipt.Date is not null).Select(r => r.Receipt.Date!.Value).ToList();
            return new DebtShareText.Request(_name, shop, true, _data.Rows.Sum(r => r.Receipt.Left), dated.Count > 0 ? dated.Min() : null);
        }
        var receipts = _boxes.Where(b => b.Box.IsChecked == true)
            .Select(b => b.Row.Receipt.Items is null && _items.TryGetValue(b.Row.SaleId, out var items) ? b.Row.Receipt with { Items = items } : b.Row.Receipt)
            .ToList();
        return receipts.Count == 0 ? null : new DebtShareText.Request(_name, shop, false, Receipts: receipts);
    }

    private string _hintBase = "";

    private void UpdatePreview()
    {
        _hint.Text = _hintBase;
        var text = FullText;
        var ready = text.Length > 0;
        if (ready)
            _preview.Text = text;
        else if (_data is not null)
            _preview.Text = _data.Rows.Count == 0
                ? T("У клиента нет долга.", "Кардардын карызы жок.", "The customer has no debt.", "Müşterinin borcu yok.", "Mijozning qarzi yo'q.")
                : T("Отметьте чеки или «Общий долг».", "Чектерди же «Жалпы карыз» белгилеңиз.", "Tick receipts or “Total debt”.", "Fişleri veya «Toplam borç» seçin.", "Cheklarni yoki «Umumiy qarz»ni belgilang.");
        var shortened = ready && LinkText != text;
        _note.IsVisible = shortened;
        if (shortened)
        {
            _note.Text = T("Текст длинный: в WhatsApp и Telegram уйдёт сокращённый, «Копировать» берёт полный.", "Текст узун: WhatsApp менен Telegram'га кыскартылганы кетет, «Көчүрүү» толугун алат.",
                "The text is long: WhatsApp and Telegram get a shortened one, “Copy” takes it in full.", "Metin uzun: WhatsApp ve Telegram'a kısaltılmışı gider, «Kopyala» tamamını alır.",
                "Matn uzun: WhatsApp va Telegram'ga qisqartirilgani ketadi, «Nusxalash» to'liq oladi.");
        }
        _all.IsEnabled = _boxes.Any(b => b.Row.Known);
        _copy.IsEnabled = ready;
        _share.IsEnabled = ready;
        _telegram.IsEnabled = ready;
        _whatsApp.IsEnabled = ready && DebtWhatsAppLink.NormalizePhone(_phone) is not null;
    }

    private async Task CopyAsync()
    {
        try
        {
            if (FullText is { Length: > 0 } text && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text).ConfigureAwait(true);
                _hint.Text = T("Скопировано — вставьте в любой мессенджер.", "Көчүрүлдү — каалаган мессенджерге чаптаңыз.", "Copied — paste it into any messenger.",
                    "Kopyalandı — herhangi bir mesajlaşma uygulamasına yapıştırın.", "Nusxalandi — istalgan messenjerga qo'ying.");
            }
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Долги, «Поделиться»: не скопировалось ({ex.Message}).", "WARNING");
        }
    }

    /// <summary>Открыть мессенджер с готовым текстом; при отказе клиента от сообщений — сначала предупреждение.</summary>
    private async Task SendAsync(string channel, Func<bool> open)
    {
        try
        {
            if (_data is null || FullText.Length == 0)
                return;
            if (_data.Refused && !await DebtWhatsAppButton.ConfirmRefusalAsync(this, _name, channel).ConfigureAwait(true))
                return;
            if (open())
            {
                PosLogger.Log($"Долги, «Поделиться»: открыт {channel} (язык {_data.Language}).", "INFO");
                return;
            }
            PosDialogs.Warning(this, T("Не удалось открыть приложение. Нажмите «Копировать» и вставьте текст сами.", "Колдонмону ачуу мүмкүн болгон жок. «Көчүрүү» басып, текстти өзүңүз чаптаңыз.",
                    "Could not open the app. Press “Copy” and paste the text yourself.", "Uygulama açılamadı. «Kopyala»ya basıp metni kendiniz yapıştırın.",
                    "Ilovani ochib bo'lmadi. «Nusxalash»ni bosib, matnni o'zingiz qo'ying."),
                T("Ошибка", "Ката", "Error", "Hata", "Xato"));
        }
        catch (Exception ex)
        {
            PosLogger.Log($"Долги, «Поделиться»: {channel} не открылся ({ex.GetType().Name}: {ex.Message}).", "WARNING");
        }
    }

    private static StackPanel RowContent(string title, string detail)
    {
        var panel = new StackPanel { Spacing = 1 };
        panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (detail.Length > 0)
            panel.Children.Add(new ThemedText("NurFontCaption") { Text = detail, TextWrapping = TextWrapping.Wrap });
        return panel;
    }

    private static Button SecondaryButton(string name, string text)
    {
        var button = new Button { Name = name, Content = text };
        button.Classes.Add("modal-cancel");
        return button;
    }

    private TextBlock Soft(TextBlock block)
    {
        block.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("BrushTextSoft"));
        return block;
    }
}
