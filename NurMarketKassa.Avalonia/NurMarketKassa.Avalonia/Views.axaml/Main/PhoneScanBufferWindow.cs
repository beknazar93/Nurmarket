using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NurMarketKassa.AvaloniaHost.Controls;
using NurMarketKassa.AvaloniaHost.Services;
using NurMarketKassa.Models.Pos;
using NurMarketKassa.Services;
using NurMarketKassa.Services.PhoneLink;

namespace NurMarketKassa.AvaloniaHost.Views;

/// <summary>Что получилось при переносе накопленного: что ушло (убрать из накопителя), что осталось и почему.</summary>
public sealed record PhoneScanMove(IReadOnlyList<(string Code, int Count)> Moved, int Left, string? Problem = null)
{
    public static PhoneScanMove Nothing(string problem) => new(Array.Empty<(string, int)>(), 0, problem);
}

/// <summary>2026-12-04 («накопитель сканов с телефона»): включить накопитель, посмотреть накопленное, убрать лишнее и перенести разом туда,
/// откуда окно открыто (приёмка, инвентаризация, чек). Без «куда» (из настроек) — только включение и список.</summary>
public sealed class PhoneScanBufferWindow : Window
{
    private static string T(string ru, string ky, string en, string tr, string uz) => Tr.T(ru, ky, en, tr, uz);

    private readonly PhoneScanBuffer _buffer;
    private readonly Func<IReadOnlyList<PhoneScanItem>, Task<PhoneScanMove>>? _transfer;
    private readonly CheckBox _collect = new() { Name = "PhoneBufferCollect", MinHeight = 40 };
    private readonly TextBlock _summary = new ThemedText("NurFontBody") { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _message = new() { Name = "PhoneBufferMessage", FontSize = 13, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly StackPanel _rows = new() { Spacing = 4 };
    private readonly Button _clear;
    private readonly Button? _move;
    private bool _clearAsked;
    private bool _moving;

    public PhoneScanBufferWindow(PhoneScanBuffer buffer, string? moveText = null, Func<IReadOnlyList<PhoneScanItem>, Task<PhoneScanMove>>? transfer = null)
    {
        _buffer = buffer;
        _transfer = transfer;
        Title = T("Накопитель сканов с телефона", "Телефондон скан топтогуч", "Phone scan collector", "Telefon okutma biriktirici", "Telefondan skan to'plagich");
        SectionCards.AsModal(this, 560);

        _collect.Content = new ThemedText("NurFontBody")
        {
            Text = T("Копить сканы с телефона (в чек не добавлять)", "Телефон сканын топтоо (чекке кошпоо)", "Collect phone scans (do not add to the receipt)",
                "Telefon okutmalarını biriktir (fişe ekleme)", "Telefon skanlarini to'plash (chekka qo'shmaslik)"),
            TextWrapping = TextWrapping.Wrap,
        };
        Avalonia.Automation.AutomationProperties.SetName(_collect, ((TextBlock)_collect.Content).Text);
        _collect.IsChecked = buffer.Collecting;
        _collect.IsCheckedChanged += (_, _) => _buffer.Collecting = _collect.IsChecked == true;
        var hint = Soft(T("Включите, обойдите зал с телефоном, потом перенесите всё разом. После перезапуска кассы накопитель выключается, накопленное остаётся.",
            "Күйгүзүп, телефон менен залды кыдырыңыз, анан баарын бир жолу которуңуз. Касса кайра иштетилгенде топтогуч өчөт, топтолгону калат.",
            "Turn it on, walk the shop floor with the phone, then transfer everything at once. After a restart the collector is off, collected scans remain.",
            "Açın, telefonla reyonu dolaşın, sonra hepsini birden aktarın. Yeniden başlatınca biriktirici kapanır, birikenler kalır.",
            "Yoqing, telefon bilan zalni aylaning, keyin hammasini birdan ko'chiring. Qayta ishga tushirilganda to'plagich o'chadi, to'plangani qoladi."));
        // 2026-12-04 (живая проверка): окно есть и в программе владельца — она переносит накопленное кассой этого компьютера. Телефоны принимает только касса,
        // поэтому тумблера «копить» и предупреждения про выключенный приём здесь нет.
        var till = PhoneLinkHost.ScannerAllowed;
        _collect.IsVisible = till;
        if (!till)
            hint.Text = T("Здесь то, что накопила касса на этом компьютере. Телефоны подключаются и накопитель включается в кассе.",
                "Бул жерде ушул компьютердеги кассанын топтогону. Телефондор кассада туташат, топтогуч да ошол жерде күйөт.",
                "This is what the till on this computer has collected. Phones are connected and the collector is turned on in the till.",
                "Burada bu bilgisayardaki kasanın biriktirdikleri var. Telefonlar kasada bağlanır, biriktirici de orada açılır.",
                "Bu yerda shu kompyuterdagi kassa to'plagan skanlar. Telefonlar kassada ulanadi, to'plagich ham o'sha yerda yoqiladi.");
        var off = Soft(T("Приём с телефонов сейчас выключен или ещё не запущен: Настройки → Печать → «Телефоны».", "Телефондон кабыл алуу азыр өчүк же иштей элек: Жөндөөлөр → Басуу → «Телефондор».",
            "Receiving from phones is off or not started yet: Settings → Printing → “Phones”.", "Telefondan alım kapalı veya henüz başlamadı: Ayarlar → Yazdırma → «Telefonlar».",
            "Telefondan qabul o'chiq yoki hali ishga tushmagan: Sozlamalar → Chop etish → «Telefonlar»."));
        off.IsVisible = till && !PhoneLinkHost.IsListening;

        _clear = SectionCards.Secondary(ClearText(false));
        _clear.Name = "PhoneBufferClear";
        _clear.Click += (_, _) =>
        {
            if (!_clearAsked)
            {
                _clearAsked = true;
                _clear.Content = ClearText(true);
                Avalonia.Automation.AutomationProperties.SetName(_clear, ClearText(true));
                return;
            }
            Guarded(() => _buffer.Clear());
            Refresh();
        };
        var close = SectionCards.Cancel(T("Закрыть", "Жабуу", "Close", "Kapat", "Yopish"));
        close.Name = "PhoneBufferClose";
        close.Click += (_, _) => Close();
        var buttons = new List<Button> { _clear, close };
        if (transfer is not null && moveText is not null)
        {
            _move = SectionCards.Primary(moveText);
            _move.Name = "PhoneBufferMove";
            _move.Click += async (_, _) => await MoveAsync().ConfigureAwait(true);
            buttons.Add(_move);
        }
        // Три кнопки с длинными подписями (по-кыргызски) переносятся, а не налезают.
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var b in buttons)
        {
            b.Margin = new Thickness(12, 6, 0, 0);
            footer.Children.Add(b);
        }

        Bind(_summary, TextBlock.ForegroundProperty, "BrushText");
        // 2026-12-04: список не выше 240 — на 768 px по высоте окно не получает вторую прокрутку поверх списка.
        var body = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                _collect, hint, off, _summary,
                new ScrollViewer { Content = _rows, MaxHeight = 240, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
                _message,
            },
        };
        Content = SectionCards.Shell(Title!, null, body, footer);

        Action changed = () => Dispatcher.UIThread.Post(Refresh);
        _buffer.Changed += changed;
        Closed += (_, _) => _buffer.Changed -= changed;
        Refresh();
    }

    private static string ClearText(bool sure) => sure
        ? T("Точно очистить?", "Чын эле тазалайбызбы?", "Really clear?", "Gerçekten temizle?", "Rostdan tozalansinmi?")
        : T("Очистить", "Тазалоо", "Clear", "Temizle", "Tozalash");

    private static void Bind(AvaloniaObject target, AvaloniaProperty property, string key)
    {
        if (target is StyledElement el)
            target.Bind(property, el.GetResourceObservable(key));
    }

    private static TextBlock Soft(string text)
    {
        var t = new ThemedText("NurFontCaption") { Text = text, TextWrapping = TextWrapping.Wrap };
        Bind(t, TextBlock.ForegroundProperty, "BrushTextSoft");
        return t;
    }

    private void Refresh()
    {
        var items = _buffer.Items;
        if (_collect.IsChecked != _buffer.Collecting)
            _collect.IsChecked = _buffer.Collecting;
        var total = items.Sum(i => i.Count);
        _summary.Text = items.Count == 0
            ? T("Пока ничего не накоплено.", "Азырынча эч нерсе топтолгон жок.", "Nothing collected yet.", "Henüz bir şey birikmedi.", "Hozircha hech narsa to'planmadi.")
            : T($"Накоплено: кодов {items.Count} · сканов {total}", $"Топтолду: коддор {items.Count} · скандар {total}", $"Collected: codes {items.Count} · scans {total}",
                $"Biriken: kod {items.Count} · okutma {total}", $"To'plandi: kodlar {items.Count} · skanlar {total}");
        _rows.Children.Clear();
        foreach (var item in items.Take(200))
            _rows.Children.Add(Row(item));
        if (items.Count > 200)
            _rows.Children.Add(Soft(T($"…и ещё {items.Count - 200}", $"…жана дагы {items.Count - 200}", $"…and {items.Count - 200} more", $"…ve {items.Count - 200} tane daha", $"…va yana {items.Count - 200}")));
        _clear.IsEnabled = items.Count > 0 && !_moving;
        if (items.Count == 0 || !_clearAsked)
        {
            _clearAsked = false;
            _clear.Content = ClearText(false);
            Avalonia.Automation.AutomationProperties.SetName(_clear, ClearText(false));
        }
        if (_move is not null)
            _move.IsEnabled = items.Count > 0 && !_moving;
    }

    private Control Row(PhoneScanItem item)
    {
        var known = item.Name.Length > 0 ? item.Name : ProductCodeLookup.FindLocal(item.Code, allowWeightLabel: true)?.Product.Title ?? "";
        var name = new TextBlock
        {
            Text = known.Length > 0 ? known : T("Код без названия", "Аталышы жок код", "Code without a name", "Adsız kod", "Nomsiz kod"),
            FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Bind(name, TextBlock.ForegroundProperty, known.Length > 0 ? "BrushText" : "BrushDanger");
        var code = Soft(item.Code);
        code.TextWrapping = TextWrapping.NoWrap;
        code.TextTrimming = TextTrimming.CharacterEllipsis;
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name, code } };
        var count = new TextBlock { Text = "× " + item.Count, FontSize = 15, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0) };
        count.Classes.Add("num");
        Bind(count, TextBlock.ForegroundProperty, "BrushText");
        var remove = new Button
        {
            Content = "✕", Tag = "phone-buffer-remove", Width = 44, Height = 44, MinHeight = 44, Padding = new Thickness(0), CornerRadius = new CornerRadius(8),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        Bind(remove, Button.ForegroundProperty, "BrushTextSoft");
        Avalonia.Automation.AutomationProperties.SetName(remove, T("Убрать из накопителя: ", "Топтогучтан алып салуу: ", "Remove from collector: ", "Biriktiriciden çıkar: ", "To'plagichdan olib tashlash: ") + name.Text);
        remove.Click += (_, _) => Guarded(() => _buffer.Remove(new[] { (item.Code, item.Count) }));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Children = { text, count, remove } };
        Grid.SetColumn(count, 1);
        Grid.SetColumn(remove, 2);
        return grid;
    }

    private async Task MoveAsync()
    {
        if (_moving || _transfer is null)
            return;
        // 2026-12-04: переносит только одна программа за раз (касса и владелец видят один накопитель) — иначе одни и те же сканы попали бы в обе.
        using var transfer = _buffer.TryBeginTransfer();
        if (transfer is null)
        {
            Show(BusyText());
            return;
        }
        var items = _buffer.Items; // свежее с диска: перенесённое другой программой уже убрано
        if (items.Count == 0)
        {
            Refresh();
            return;
        }
        _moving = true;
        Refresh();
        _message.IsVisible = false;
        try
        {
            // Переносим в порядке сканирования: старые — первыми.
            var result = await _transfer(items.Reverse().ToList()).ConfigureAwait(true);
            if (result.Moved.Count > 0 && !_buffer.Remove(result.Moved))
            {
                Show(T("Перенесено, но накопитель не записался на диск. Повторно не переносите — уберите перенесённое кнопкой «✕» или «Очистить».",
                    "Которулду, бирок топтогуч дискке жазылган жок. Кайра которбоңуз — которулганды «✕» же «Тазалоо» менен алып салыңыз.",
                    "Transferred, but the collector could not be saved. Do not transfer again — remove the transferred items with “✕” or “Clear”.",
                    "Aktarıldı ama biriktirici diske yazılamadı. Tekrar aktarmayın — aktarılanları «✕» veya «Temizle» ile kaldırın.",
                    "Ko'chirildi, lekin to'plagich diskka yozilmadi. Qayta ko'chirmang — ko'chirilganlarni «✕» yoki «Tozalash» bilan olib tashlang."));
                return;
            }
            if (result.Problem is null && result.Left == 0)
            {
                Close();
                return;
            }
            Show(result.Problem ?? T($"Перенесено кодов: {result.Moved.Count}. Остались в накопителе (не найдены): {result.Left}.",
                $"Которулган коддор: {result.Moved.Count}. Топтогучта калды (табылган жок): {result.Left}.", $"Codes transferred: {result.Moved.Count}. Left in the collector (not found): {result.Left}.",
                $"Aktarılan kod: {result.Moved.Count}. Biriktiricide kalan (bulunamadı): {result.Left}.", $"Ko'chirilgan kodlar: {result.Moved.Count}. To'plagichda qoldi (topilmadi): {result.Left}."));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PosLogger.Log($"PHONELINK: перенос накопленного не удался ({ex.Message}).", "WARNING");
            Show(T("Перенести не удалось: ", "Которуу мүмкүн болгон жок: ", "Transfer failed: ", "Aktarılamadı: ", "Ko'chirib bo'lmadi: ") + ServerOutageMonitor.UserText(ex));
        }
        finally
        {
            _moving = false;
            Refresh();
        }
    }

    private static string BusyText() => T("Накопленное сейчас переносит другая программа на этом компьютере (касса или владельца). Повторите через минуту.",
        "Топтолгонду азыр ушул компьютердеги башка программа (касса же ээсиники) которуп жатат. Бир мүнөттөн кийин кайталаңыз.",
        "Another program on this computer (the till or the owner app) is transferring the collected scans. Try again in a minute.",
        "Birikenleri şu anda bu bilgisayardaki başka bir program (kasa veya sahip uygulaması) aktarıyor. Bir dakika sonra tekrar deneyin.",
        "To'planganini hozir shu kompyuterdagi boshqa dastur (kassa yoki egasiniki) ko'chirmoqda. Bir daqiqadan keyin qayta urinib ko'ring.");

    /// <summary>2026-12-04: убрать из накопителя можно, только пока его никто не переносит.</summary>
    private void Guarded(Func<bool> change)
    {
        if (_moving)
            return;
        using var transfer = _buffer.TryBeginTransfer();
        if (transfer is null)
        {
            Show(BusyText());
            return;
        }
        _message.IsVisible = false;
        if (!change())
            Show(T("Накопитель не записался на диск — повторите.", "Топтогуч дискке жазылган жок — кайталаңыз.", "The collector could not be saved — try again.",
                "Biriktirici diske yazılamadı — tekrar deneyin.", "To'plagich diskka yozilmadi — qayta urinib ko'ring."));
    }

    private void Show(string text)
    {
        _message.Text = text;
        Bind(_message, TextBlock.ForegroundProperty, "BrushDanger");
        _message.IsVisible = true;
    }

    /// <summary>Показывать ли вход в накопитель на странице: приём с телефонов открыт, накопитель включён или в нём что-то есть.
    /// 2026-12-04: в программе владельца вход есть, когда касса этого компьютера накопила сканы (приёма с телефонов там нет).</summary>
    internal static bool EntryVisible() => !OperatingSystem.IsAndroid() && ((PhoneLinkHost.ScannerAllowed && PhoneLinkHost.IsListening) || PhoneScanBuffer.Default.Collecting || PhoneScanBuffer.Default.Total > 0);

    internal static string EntryText()
    {
        var n = PhoneScanBuffer.Default.Total;
        return T("С телефона", "Телефондон", "From phone", "Telefondan", "Telefondan") + (n > 0 ? $" ({n})" : "");
    }

    /// <summary>Кнопка «С телефона (N)» на странице: видимость и число следят за накопителем, пока кнопка на экране.</summary>
    internal static void WatchEntry(Button button)
    {
        button.Focusable = false; // Enter сканера не должен нажимать кнопку
        ToolTip.SetTip(button, T("Накопитель сканов с телефона: обойти зал с телефоном и перенести всё разом.", "Телефон скан топтогучу: залды телефон менен кыдырып, баарын бир жолу которуу.",
            "Phone scan collector: walk the floor with the phone and transfer everything at once.", "Telefon okutma biriktirici: reyonu telefonla dolaşıp hepsini birden aktarın.",
            "Telefon skan to'plagichi: zalni telefon bilan aylanib, hammasini birdan ko'chiring."));
        void Sync()
        {
            button.IsVisible = EntryVisible();
            button.Content = EntryText();
            Avalonia.Automation.AutomationProperties.SetName(button, EntryText());
        }
        PhoneScanBuffer? watched = null;
        Action changed = () => Dispatcher.UIThread.Post(Sync);
        button.AttachedToVisualTree += (_, _) =>
        {
            if (watched is not null)
                watched.Changed -= changed;
            watched = PhoneScanBuffer.Default;
            watched.Changed += changed;
            Sync();
        };
        button.DetachedFromVisualTree += (_, _) =>
        {
            if (watched is not null)
                watched.Changed -= changed;
            watched = null;
        };
        Sync();
    }

    /// <summary>Открыть накопитель поверх <paramref name="owner"/>.</summary>
    internal static Task OpenAsync(Window? owner, string? moveText = null, Func<IReadOnlyList<PhoneScanItem>, Task<PhoneScanMove>>? transfer = null) =>
        !NurMarketKassa.AvaloniaHost.Services.FuncRightGate.Allow(owner, NurMarketKassa.Services.FuncRights.UsePhoneScanner) ? Task.CompletedTask : // 2026-12-07
        NurMarketKassa.AvaloniaHost.Views.Dialogs.PosDialogHost.ShowAsync(new PhoneScanBufferWindow(PhoneScanBuffer.Default, moveText, transfer), owner);

    /// <summary>Товар по накопленному коду: этот компьютер (и штрихкод упаковки), затем весовая этикетка (вес одного скана), затем сервер.
    /// <paramref name="serverDown"/> выставляется, когда сервер не ответил, — дальше его не спрашиваем (перенос не должен тянуться минутами).</summary>
    internal static async Task<(CatalogProductTileVm? Tile, double? Weight, bool ServerDown)> ResolveAsync(string code, bool serverDown)
    {
        var local = ProductCodeLookup.FindLocal(code, allowWeightLabel: false)?.Product
                    ?? (ProductSaleUnits.FindByBarcode(code) is { } unit ? ProductActions.Find(unit.ProductId) : null);
        if (local is not null)
            return (local, null, serverDown);
        if (!serverDown)
        {
            var server = await ProductCodeLookup.FindOnServerAsync(code).ConfigureAwait(true);
            if (server.Hit?.Product is { } found)
                return (found, null, false);
            serverDown = server.Unavailable;
        }
        return ProductCodeLookup.FindWeightLabel(code) is { Product: { } weighed, Quantity: > 0 } label ? (weighed, label.Quantity, serverDown) : (null, null, serverDown);
    }
}
